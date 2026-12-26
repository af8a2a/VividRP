using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.PrimitiveScene
{
    internal sealed class VividPrimitiveScene : IDisposable
    {
        internal const uint InvalidIndex = uint.MaxValue;
        internal const int MaxPendingStaticShadowInvalidationBounds = 1024;
        // CPU shadow draw-set classification; does not change authoring Static or GPU layout.
        internal const VividPrimitiveFlags ShadowCacheStaticFlag = VividPrimitiveFlags.ShadowCacheStatic;
        internal const uint ShadowCacheFramesStaticThreshold = 100;
        internal uint FramesStaticThreshold { get; set; } = ShadowCacheFramesStaticThreshold;
        internal uint ShadowInvalidationEpoch { get; private set; }
        internal VividPrimitiveGpuTable<VirtualShadowMapInvalidationSource> ShadowInvalidationTable { get; } = new();
        internal VividPrimitiveGpuTable<VirtualShadowMapInvalidationSource> ExternalShadowInvalidationTable { get; } = new();
        private readonly VividVersionedSlotAllocator m_ExternalShadowSlots = new();
        private readonly Dictionary<ulong, VividPrimitiveHandle> m_ExternalShadowByEntityId = new(64);
        private readonly List<uint> m_LastShadowInvalidatedFrame = new();
        private readonly List<bool> m_PendingShadowCacheInvalidation = new();

        private static int s_NextSceneToken;

        private readonly VividVersionedSlotAllocator m_PrimitiveSlots = new();
        private readonly VividVersionedSlotAllocator m_GeometrySlots = new();
        private readonly VividVersionedSlotAllocator m_MaterialSlots = new();
        private readonly VividPrimitiveSectionRangeAllocator m_SectionRanges = new();
        private readonly Dictionary<EntityId, VividPrimitiveHandle> m_PrimitivesByEntityId = new(new EntityIdComparer());
        private readonly Dictionary<VividPrimitiveResourceKey, VividPrimitiveGeometryHandle> m_GeometriesByKey = new();
        private readonly Dictionary<VividPrimitiveResourceKey, VividPrimitiveMaterialHandle> m_MaterialsByKey = new();
        private readonly List<PrimitiveRecord> m_PrimitiveRecords = new();
        private readonly List<GeometryRecord> m_GeometryRecords = new();
        private readonly List<MaterialRecord> m_MaterialRecords = new();
        private readonly List<VividPrimitiveDrawSectionData> m_SectionUpdateScratch = new();
        private readonly HashSet<int> m_MovedPrimitiveSlots = new();
        private NativeList<VividPrimitiveCullRecord> m_ActiveCullRecords;
        private NativeList<int> m_PrimitiveSlotToActiveIndex;
        private NativeList<VividPrimitiveDrawSourceData> m_DrawSetSources;
        private NativeList<VividStaticShadowInvalidationBounds> m_PendingStaticShadowInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_PendingDynamicShadowInvalidationBounds;

        private int m_PreparedFrameIndex = int.MinValue;
        private int m_ActiveDrawSectionCount;
        private int m_ForceNoMotionPrimitiveCount;
        private int m_ChangedPrimitiveCount;
        private int m_FullResyncCount;
        private int m_LastUploadDirtyPageCount;
        private int m_LastUploadRangeCount;
        private long m_LastUploadBytes;
        private uint m_SceneRevision;
        private uint m_StaticShadowRevision;
        private bool m_StaticShadowInvalidationRequiresFullRefresh = true;
        private uint m_DynamicShadowRevision;
        private bool m_DynamicShadowInvalidationRequiresFullRefresh = true;
        private uint m_MainViewRendererBatchMask;
        private uint m_ShadowRendererBatchMask;
        private bool m_RendererBatchMasksDirty = true;
        private float3 m_WpoReferenceCameraPosWS;
        private bool m_HasWpoReferenceCameraPosWS;
        private float m_GlobalWpoDisableDistance;
        private bool m_IsDisposed;

        internal void SetWpoDisableReference(
            bool hasReferenceCameraPos,
            Vector3 referenceCameraPosWS,
            float globalWpoDisableDistance)
        {
            m_HasWpoReferenceCameraPosWS = hasReferenceCameraPos;
            m_WpoReferenceCameraPosWS = new float3(
                referenceCameraPosWS.x,
                referenceCameraPosWS.y,
                referenceCameraPosWS.z);
            m_GlobalWpoDisableDistance = float.IsFinite(globalWpoDisableDistance)
                ? Mathf.Max(0.0f, globalWpoDisableDistance)
                : 0.0f;
        }

        internal bool HasMeshletMotionThisFrame =>
            m_MovedPrimitiveSlots.Count > 0 || m_ForceNoMotionPrimitiveCount > 0;

        internal VividPrimitiveScene()
        {
            SceneToken = AllocateSceneToken();
            m_ActiveCullRecords = new NativeList<VividPrimitiveCullRecord>(16, Allocator.Persistent);
            m_PrimitiveSlotToActiveIndex = new NativeList<int>(16, Allocator.Persistent);
            m_DrawSetSources = new NativeList<VividPrimitiveDrawSourceData>(16, Allocator.Persistent);
            m_PendingStaticShadowInvalidationBounds =
                new NativeList<VividStaticShadowInvalidationBounds>(16, Allocator.Persistent);
            m_PendingDynamicShadowInvalidationBounds =
                new NativeList<VividStaticShadowInvalidationBounds>(16, Allocator.Persistent);
        }

        internal uint SceneToken { get; }

        internal NativeArray<VividPrimitiveCullRecord> ActiveCullRecords
        {
            get
            {
                ThrowIfDisposed();
                return m_ActiveCullRecords.AsArray();
            }
        }

        internal NativeArray<VividPrimitiveDrawSourceData> DrawSetSources
        {
            get
            {
                ThrowIfDisposed();
                return m_DrawSetSources.AsArray();
            }
        }

        internal uint SceneRevision
        {
            get
            {
                ThrowIfDisposed();
                return m_SceneRevision;
            }
        }

        internal uint StaticShadowRevision
        {
            get
            {
                ThrowIfDisposed();
                return m_StaticShadowRevision;
            }
        }

        internal NativeArray<VividStaticShadowInvalidationBounds> PendingStaticShadowInvalidationBounds
        {
            get
            {
                ThrowIfDisposed();
                return m_PendingStaticShadowInvalidationBounds.AsArray();
            }
        }

        internal bool StaticShadowInvalidationRequiresFullRefresh
        {
            get
            {
                ThrowIfDisposed();
                return m_StaticShadowInvalidationRequiresFullRefresh;
            }
        }

        internal uint DynamicShadowRevision => m_DynamicShadowRevision;
        internal NativeArray<VividStaticShadowInvalidationBounds> PendingDynamicShadowInvalidationBounds
            => m_PendingDynamicShadowInvalidationBounds.AsArray();
        internal bool DynamicShadowInvalidationRequiresFullRefresh => m_DynamicShadowInvalidationRequiresFullRefresh;

        internal bool IsMainViewRendererBatchActive(VividRendererListID batchKey)
        {
            ThrowIfDisposed();
            RebuildRendererBatchMasksIfNeeded();
            int index = (int) batchKey;
            return (uint) index < (uint) VividRendererListID.Count
                && (m_MainViewRendererBatchMask & (1u << index)) != 0u;
        }

        internal bool IsShadowRendererBatchActive(VividRendererListID batchKey)
        {
            ThrowIfDisposed();
            RebuildRendererBatchMasksIfNeeded();
            int index = (int) batchKey;
            return (uint) index < (uint) VividRendererListID.Count
                && (m_ShadowRendererBatchMask & (1u << index)) != 0u;
        }

        internal bool TryResolveLegacyMaterialIndexForDrawSection(
            uint absoluteDrawSectionIndex,
            out uint legacyMaterialIndex)
        {
            ThrowIfDisposed();
            legacyMaterialIndex = InvalidIndex;
            if (absoluteDrawSectionIndex >= (uint) DrawSectionTable.Count)
                return false;

            VividPrimitiveDrawSectionData section = DrawSectionTable[(int) absoluteDrawSectionIndex];
            if ((section.Flags & VividPrimitiveDrawSectionFlags.Valid) == 0
                || section.MaterialIndex >= (uint) MaterialTable.Count)
            {
                return false;
            }

            VividPrimitiveMaterialData material = MaterialTable[(int) section.MaterialIndex];
            if (material.Generation != section.MaterialGeneration
                || material.LegacyMaterialIndex == InvalidIndex)
            {
                return false;
            }

            legacyMaterialIndex = material.LegacyMaterialIndex;
            return true;
        }

        internal bool HasUnboundedDynamicShadowCasters(uint cameraCullingMask)
        {
            // Skinned bounds are not trusted by the shadow culler either. Bone
            // changes need not produce a transform/resource journal entry.
            for (int i = 0; i < m_ActiveCullRecords.Length; i++)
            {
                VividPrimitiveCullRecord record = m_ActiveCullRecords[i];
                if (IsDynamicShadowCaster(record.Flags, record.PassMask)
                    && (record.Flags & VividPrimitiveFlags.Skinned) != 0
                    && (record.CameraLayerMask & cameraCullingMask) != 0u)
                    return true;
            }
            return false;
        }

        internal bool TryGetWorldBounds(
            VividInstancePassMask requiredPassMask,
            uint cameraCullingMask,
            out Bounds worldBounds)
        {
            ThrowIfDisposed();
            worldBounds = default;
            if (requiredPassMask == VividInstancePassMask.None || cameraCullingMask == 0u)
                return false;

            bool hasBounds = false;
            for (int recordIndex = 0; recordIndex < m_ActiveCullRecords.Length; recordIndex++)
            {
                VividPrimitiveCullRecord record = m_ActiveCullRecords[recordIndex];
                if (!IsValid(record.Handle)
                    || (record.Flags & VividPrimitiveFlags.Valid) == 0
                    || (record.Flags & VividPrimitiveFlags.Disabled) != 0
                    || (record.PassMask & requiredPassMask) == 0
                    || (record.CameraLayerMask & cameraCullingMask) == 0u
                    || !math.all(math.isfinite(record.BoundsMin))
                    || !math.all(math.isfinite(record.BoundsMax))
                    || math.any(record.BoundsMax < record.BoundsMin))
                {
                    continue;
                }

                var minimum = new Vector3(
                    record.BoundsMin.x,
                    record.BoundsMin.y,
                    record.BoundsMin.z);
                var maximum = new Vector3(
                    record.BoundsMax.x,
                    record.BoundsMax.y,
                    record.BoundsMax.z);
                if (!hasBounds)
                {
                    worldBounds.SetMinMax(minimum, maximum);
                    hasBounds = true;
                    continue;
                }

                worldBounds.Encapsulate(minimum);
                worldBounds.Encapsulate(maximum);
            }

            return hasBounds;
        }

        internal VividPrimitiveGpuTable<VividPrimitiveData> PrimitiveTable { get; } = new();
        internal VividPrimitiveGpuTable<VividPrimitiveTransformData> TransformTable { get; } = new();
        internal VividPrimitiveGpuTable<VividPrimitivePreviousTransformData> PreviousTransformTable { get; } = new();
        internal VividPrimitiveGpuTable<VividPrimitiveDrawSectionData> DrawSectionTable { get; } = new();
        internal VividPrimitiveGpuTable<VividPrimitiveGeometryData> GeometryTable { get; } = new();
        internal VividPrimitiveGpuTable<VividPrimitiveMaterialData> MaterialTable { get; } = new();
        internal VividPrimitiveGpuTable<VividLegacyInstanceMappingData> LegacyInstanceMappingTable { get; } = new();

        internal VividPrimitiveHandle RegisterOrUpdate(in VividPrimitiveSourceDescriptor descriptor)
        {
            return RegisterOrUpdate(VividPrimitiveHandle.Invalid, descriptor);
        }

        internal VividPrimitiveHandle RegisterOrUpdate(
            VividPrimitiveHandle candidateHandle,
            in VividPrimitiveSourceDescriptor descriptor)
        {
            ThrowIfDisposed();
            if (descriptor.SourceEntityId.Equals(EntityId.None))
                throw new ArgumentException("PrimitiveScene requires a valid source EntityId.", nameof(descriptor));

            VividPrimitiveHandle handle = VividPrimitiveHandle.Invalid;
            if (IsValid(candidateHandle)
                && m_PrimitiveRecords[candidateHandle.Index].SourceEntityId.Equals(descriptor.SourceEntityId))
            {
                handle = candidateHandle;
            }
            else if (!m_PrimitivesByEntityId.TryGetValue(
                    descriptor.SourceEntityId,
                    out handle)
                || !IsValid(handle))
            {
                handle = Register(descriptor);
                m_ChangedPrimitiveCount++;
                m_RendererBatchMasksDirty = true;
                IncrementSceneRevision();
                if (IsStaticShadowCaster(PrimitiveTable[handle.Index].Flags, descriptor.PassMask))
                {
                    IncrementStaticShadowRevision();
                    RecordStaticShadowInvalidation(descriptor.WorldBounds);
                }
                if (IsDynamicShadowCaster(PrimitiveTable[handle.Index].Flags, descriptor.PassMask))
                    RecordDynamicShadowInvalidation(descriptor.WorldBounds);
                return handle;
            }

            VividPrimitiveData previousData = PrimitiveTable[handle.Index];
            bool wasStaticShadowCaster = IsStaticShadowCaster(
                previousData.Flags,
                (VividInstancePassMask) previousData.PassMask);
            if (Update(handle, descriptor))
            {
                // Source changes are synchronized before draw-set jobs are scheduled.
                SetShadowCacheStatic(handle.Index, false);
                m_LastShadowInvalidatedFrame[handle.Index] = (uint)Math.Max(m_PreparedFrameIndex, 0);
                m_PendingShadowCacheInvalidation[handle.Index] = false;
                UpdateShadowInvalidationSource(handle.Index);
                m_ChangedPrimitiveCount++;
                bool isStaticShadowCaster = IsStaticShadowCaster(
                    PrimitiveTable[handle.Index].Flags,
                    descriptor.PassMask);
                if (wasStaticShadowCaster || isStaticShadowCaster)
                {
                    IncrementStaticShadowRevision();
                    if (wasStaticShadowCaster)
                    {
                        RecordStaticShadowInvalidation(
                            previousData.WorldBoundsMin,
                            previousData.WorldBoundsMax);
                    }
                    if (isStaticShadowCaster
                        && (!wasStaticShadowCaster
                            || !BoundsAreEqual(
                                previousData.WorldBoundsMin,
                                previousData.WorldBoundsMax,
                                descriptor.WorldBounds)))
                    {
                        RecordStaticShadowInvalidation(descriptor.WorldBounds);
                    }
                }
                bool wasDynamic = IsDynamicShadowCaster(previousData.Flags, (VividInstancePassMask)previousData.PassMask);
                bool isDynamic = IsDynamicShadowCaster(PrimitiveTable[handle.Index].Flags, descriptor.PassMask);
                if (wasDynamic)
                    RecordDynamicShadowInvalidation(previousData.WorldBoundsMin, previousData.WorldBoundsMax);
                if (isDynamic && (!wasDynamic || !BoundsAreEqual(previousData.WorldBoundsMin,
                        previousData.WorldBoundsMax, descriptor.WorldBounds)))
                    RecordDynamicShadowInvalidation(descriptor.WorldBounds);
            }
            return handle;
        }

        /// <summary>
        /// Transform-only value-type fast path fed directly from SceneWorld Burst Transform Fast Path
        /// components (SceneWorldTransform, SceneMeshletInverseTransform, SceneWorldBounds).
        /// Updates TransformTable, PreviousTransformTable, PrimitiveTable bounds/winding, ActiveCullRecords,
        /// and shadow cache invalidation without rebuilding or comparing DrawSection descriptors.
        /// Returns false if the primitive is not yet registered in this scene (caller falls back to RegisterOrUpdate).
        /// </summary>
        internal bool UpdateTransformFromSceneEcs(
            EntityId sourceEntityId,
            VividPrimitiveHandle candidateHandle,
            in float4x4 objectToWorld,
            in float4x4 worldToObject,
            in float3 worldBoundsMin,
            in float3 worldBoundsMax,
            out VividPrimitiveHandle resolvedHandle)
        {
            ThrowIfDisposed();
            resolvedHandle = VividPrimitiveHandle.Invalid;
            if (sourceEntityId.Equals(EntityId.None))
                return false;

            VividPrimitiveHandle handle = VividPrimitiveHandle.Invalid;
            if (IsValid(candidateHandle)
                && m_PrimitiveRecords[candidateHandle.Index].SourceEntityId.Equals(sourceEntityId))
            {
                handle = candidateHandle;
            }
            else if (!m_PrimitivesByEntityId.TryGetValue(sourceEntityId, out handle) || !IsValid(handle))
            {
                return false;
            }

            resolvedHandle = handle;
            int slot = handle.Index;
            VividPrimitiveTransformData previousTransform = TransformTable[slot];
            bool transformChanged = !AreEqual(previousTransform.ObjectToWorldMatrix, objectToWorld)
                || !AreEqual(previousTransform.WorldToObjectMatrix, worldToObject);

            VividPrimitiveData previousData = PrimitiveTable[slot];
            VividPrimitiveData nextData = previousData;
            nextData.WorldBoundsMin = new float4(worldBoundsMin.x, worldBoundsMin.y, worldBoundsMin.z, 0.0f);
            nextData.WorldBoundsMax = new float4(worldBoundsMax.x, worldBoundsMax.y, worldBoundsMax.z, 0.0f);

            bool flipWinding = math.determinant(objectToWorld) < 0.0f;
            if (flipWinding)
                nextData.Flags |= VividPrimitiveFlags.FlipWindingOrder;
            else
                nextData.Flags &= ~VividPrimitiveFlags.FlipWindingOrder;

            bool boundsChanged = previousData.WorldBoundsMin.x != worldBoundsMin.x
                || previousData.WorldBoundsMin.y != worldBoundsMin.y
                || previousData.WorldBoundsMin.z != worldBoundsMin.z
                || previousData.WorldBoundsMax.x != worldBoundsMax.x
                || previousData.WorldBoundsMax.y != worldBoundsMax.y
                || previousData.WorldBoundsMax.z != worldBoundsMax.z;
            bool windingChanged = ((previousData.Flags ^ nextData.Flags) & VividPrimitiveFlags.FlipWindingOrder) != 0;

            if (!transformChanged && !boundsChanged && !windingChanged)
                return true;

            if (transformChanged)
            {
                if (m_MovedPrimitiveSlots.Add(slot))
                {
                    PreviousTransformTable.Set(slot, new VividPrimitivePreviousTransformData
                    {
                        PreviousObjectToWorldMatrix = previousTransform.ObjectToWorldMatrix,
                    });
                }

                TransformTable.Set(slot, new VividPrimitiveTransformData
                {
                    ObjectToWorldMatrix = objectToWorld,
                    WorldToObjectMatrix = worldToObject,
                });
            }

            bool wasStaticShadowCaster = IsStaticShadowCaster(
                previousData.Flags,
                (VividInstancePassMask) previousData.PassMask);
            bool wasDynamicShadowCaster = IsDynamicShadowCaster(
                previousData.Flags,
                (VividInstancePassMask) previousData.PassMask);

            bool wasShadowCacheStatic = (previousData.Flags & ShadowCacheStaticFlag) != 0;
            nextData.Flags &= ~ShadowCacheStaticFlag;

            if (windingChanged)
                m_RendererBatchMasksDirty = true;

            PrimitiveTable.Set(slot, nextData);

            if ((uint) slot < (uint) m_PrimitiveSlotToActiveIndex.Length)
            {
                int activeIndex = m_PrimitiveSlotToActiveIndex[slot];
                if ((uint) activeIndex < (uint) m_ActiveCullRecords.Length)
                {
                    VividPrimitiveCullRecord cull = m_ActiveCullRecords[activeIndex];
                    cull.BoundsMin = worldBoundsMin;
                    cull.BoundsMax = worldBoundsMax;
                    cull.Flags = nextData.Flags;
                    m_ActiveCullRecords[activeIndex] = cull;
                }
            }

            if (wasShadowCacheStatic)
                IncrementSceneRevision();

            m_LastShadowInvalidatedFrame[slot] = (uint) Math.Max(m_PreparedFrameIndex, 0);
            m_PendingShadowCacheInvalidation[slot] = false;
            UpdateShadowInvalidationSource(slot);
            m_ChangedPrimitiveCount++;

            var passMask = (VividInstancePassMask) nextData.PassMask;
            bool isStaticShadowCaster = IsStaticShadowCaster(nextData.Flags, passMask);
            if (wasStaticShadowCaster || isStaticShadowCaster)
            {
                IncrementStaticShadowRevision();
                if (wasStaticShadowCaster)
                {
                    RecordStaticShadowInvalidation(
                        previousData.WorldBoundsMin,
                        previousData.WorldBoundsMax);
                }
                if (isStaticShadowCaster && (!wasStaticShadowCaster || boundsChanged))
                {
                    RecordStaticShadowInvalidation(
                        nextData.WorldBoundsMin,
                        nextData.WorldBoundsMax);
                }
            }

            bool isDynamicShadowCaster = IsDynamicShadowCaster(nextData.Flags, passMask);
            if (wasDynamicShadowCaster)
                RecordDynamicShadowInvalidation(previousData.WorldBoundsMin, previousData.WorldBoundsMax);
            if (isDynamicShadowCaster && (!wasDynamicShadowCaster || boundsChanged))
                RecordDynamicShadowInvalidation(nextData.WorldBoundsMin, nextData.WorldBoundsMax);

            return true;
        }

        internal bool Remove(EntityId sourceEntityId)
        {
            ThrowIfDisposed();
            if (sourceEntityId.Equals(EntityId.None)
                || !m_PrimitivesByEntityId.TryGetValue(sourceEntityId, out VividPrimitiveHandle handle)
                || !IsValid(handle))
            {
                return false;
            }

            PrimitiveRecord record = m_PrimitiveRecords[handle.Index];
            VividPrimitiveData removedData = PrimitiveTable[handle.Index];
            bool removedStaticShadowCaster = IsStaticShadowCaster(
                removedData.Flags,
                (VividInstancePassMask) removedData.PassMask);
            ReleaseSections(record.DrawSectionOffset, record.DrawSectionCount);
            m_ActiveDrawSectionCount -= record.DrawSectionCount;
            m_PrimitivesByEntityId.Remove(sourceEntityId);
            m_MovedPrimitiveSlots.Remove(handle.Index);
            if ((removedData.Flags & VividPrimitiveFlags.ForceNoMotion) != 0)
                m_ForceNoMotionPrimitiveCount = Math.Max(0, m_ForceNoMotionPrimitiveCount - 1);
            RemoveCullRecord(handle);

            if (!m_PrimitiveSlots.Free(handle.Index, handle.Generation, out uint nextGeneration))
                return false;

            m_PrimitiveRecords[handle.Index] = default;
            PrimitiveTable.Set(handle.Index, new VividPrimitiveData
            {
                TransformIndex = (uint) handle.Index,
                DrawSectionOffset = InvalidIndex,
                Generation = nextGeneration,
                CustomDataAddress = InvalidIndex,
                PreviousTransformIndex = InvalidIndex,
            });
            ShadowInvalidationTable.Set(handle.Index, default);
            TransformTable.Set(handle.Index, default);
            PreviousTransformTable.Set(handle.Index, default);
            m_ChangedPrimitiveCount++;
            m_RendererBatchMasksDirty = true;
            IncrementSceneRevision();
            if (removedStaticShadowCaster)
            {
                IncrementStaticShadowRevision();
                RecordStaticShadowInvalidation(
                    removedData.WorldBoundsMin,
                    removedData.WorldBoundsMax);
            }
            if (IsDynamicShadowCaster(removedData.Flags, (VividInstancePassMask)removedData.PassMask))
                RecordDynamicShadowInvalidation(removedData.WorldBoundsMin, removedData.WorldBoundsMax);
            return true;
        }

        internal void InvalidateShadowCaster(EntityId sourceEntityId)
        {
            ThrowIfDisposed();
            if (sourceEntityId.Equals(EntityId.None)
                || !m_PrimitivesByEntityId.TryGetValue(sourceEntityId, out VividPrimitiveHandle handle)
                || !IsValid(handle))
            {
                return;
            }

            QueueShadowCacheInvalidation(handle.Index);
            VividPrimitiveData data = PrimitiveTable[handle.Index];
            if (IsDynamicShadowCaster(data.Flags, (VividInstancePassMask)data.PassMask))
                RecordDynamicShadowInvalidation(data.WorldBoundsMin, data.WorldBoundsMax);
            if (!IsStaticShadowCaster(data.Flags, (VividInstancePassMask)data.PassMask))
                return;

            IncrementStaticShadowRevision();
            RecordStaticShadowInvalidation(data.WorldBoundsMin, data.WorldBoundsMax);
        }

        internal void InvalidateAlphaTestShadowCasters(IReadOnlyList<bool> affectedMaterials = null)
        {
            ThrowIfDisposed();
            for (int recordIndex = 0; recordIndex < m_ActiveCullRecords.Length; recordIndex++)
            {
                VividPrimitiveCullRecord record = m_ActiveCullRecords[recordIndex];
                bool isStatic = IsStaticShadowCaster(record.Flags, record.PassMask);
                if (!isStatic && !IsDynamicShadowCaster(record.Flags, record.PassMask))
                    continue;

                for (int sectionIndex = 0; sectionIndex < record.DrawSectionCount; sectionIndex++)
                {
                    VividPrimitiveDrawSectionData section =
                        DrawSectionTable[(int)record.DrawSectionOffset + sectionIndex];
                    if ((section.Flags & VividPrimitiveDrawSectionFlags.Valid) == 0
                        || (MaterialTable[(int)section.MaterialIndex].RendererListID
                            & VividRendererListID.AlphaTest) == 0)
                    {
                        continue;
                    }

                    uint materialIndex = MaterialTable[(int)section.MaterialIndex].LegacyMaterialIndex;
                    if (affectedMaterials != null && materialIndex < (uint)affectedMaterials.Count
                        && !affectedMaterials[(int)materialIndex])
                        continue;

                    QueueShadowCacheInvalidation(record.Handle.Index);
                    if (isStatic)
                    {
                        IncrementStaticShadowRevision();
                        RecordStaticShadowInvalidation(new float4(record.BoundsMin, 0.0f), new float4(record.BoundsMax, 0.0f));
                    }
                    else
                        RecordDynamicShadowInvalidation(new float4(record.BoundsMin, 0.0f), new float4(record.BoundsMax, 0.0f));
                    break; // One bounds entry per primitive, even with several alpha sections.
                }
            }
        }

        internal void InvalidateAllShadows()
        {
            ThrowIfDisposed();
            ShadowInvalidationEpoch++;
            IncrementStaticShadowRevision();
            RequireFullStaticShadowInvalidation();
            IncrementDynamicShadowRevision();
            RequireFullDynamicShadowInvalidation();
        }

        internal void RequireFullStaticShadowInvalidation()
        {
            ThrowIfDisposed();
            m_PendingStaticShadowInvalidationBounds.Clear();
            m_StaticShadowInvalidationRequiresFullRefresh = true;
        }

        internal void AcknowledgeStaticShadowInvalidations(uint revision)
        {
            ThrowIfDisposed();
            if (revision != m_StaticShadowRevision)
                return;

            m_PendingStaticShadowInvalidationBounds.Clear();
            m_StaticShadowInvalidationRequiresFullRefresh = false;
        }

        internal void RequireFullDynamicShadowInvalidation()
        {
            m_PendingDynamicShadowInvalidationBounds.Clear();
            m_DynamicShadowInvalidationRequiresFullRefresh = true;
        }

        internal void AcknowledgeDynamicShadowInvalidations(uint revision)
        {
            if (revision != m_DynamicShadowRevision) return;
            m_PendingDynamicShadowInvalidationBounds.Clear();
            m_DynamicShadowInvalidationRequiresFullRefresh = false;
        }

        internal bool TryGetHandle(EntityId sourceEntityId, out VividPrimitiveHandle handle)
        {
            ThrowIfDisposed();
            handle = VividPrimitiveHandle.Invalid;
            return !sourceEntityId.Equals(EntityId.None)
                && m_PrimitivesByEntityId.TryGetValue(sourceEntityId, out handle)
                && IsValid(handle);
        }

        internal bool IsValid(VividPrimitiveHandle handle)
        {
            return !m_IsDisposed
                && handle.IsValid
                && handle.SceneToken == SceneToken
                && m_PrimitiveSlots.IsValid(handle.Index, handle.Generation);
        }

        internal void CollectSourceEntityIds(List<EntityId> destination)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            foreach (KeyValuePair<EntityId, VividPrimitiveHandle> primitive in m_PrimitivesByEntityId)
            {
                if (IsValid(primitive.Value))
                    destination.Add(primitive.Key);
            }
        }

        internal void BeginFrame(int frameIndex)
        {
            ThrowIfDisposed();
            if (m_PreparedFrameIndex == frameIndex)
                return;

            m_PreparedFrameIndex = frameIndex;
            m_ChangedPrimitiveCount = 0;
            m_LastUploadDirtyPageCount = 0;
            m_LastUploadRangeCount = 0;
            m_LastUploadBytes = 0L;

            foreach (int primitiveSlot in m_MovedPrimitiveSlots)
            {
                if (!m_PrimitiveSlots.IsAllocated(primitiveSlot))
                    continue;

                VividPrimitiveTransformData transformData = TransformTable[primitiveSlot];
                PreviousTransformTable.SetIfChanged(primitiveSlot, new VividPrimitivePreviousTransformData
                {
                    PreviousObjectToWorldMatrix = transformData.ObjectToWorldMatrix,
                });
            }
            m_MovedPrimitiveSlots.Clear();
            UpdateShadowCacheStates((uint)Math.Max(frameIndex, 0));
        }

        internal void RecordFullResync()
        {
            m_FullResyncCount++;
            m_RendererBatchMasksDirty = true;
            PrimitiveTable.MarkAllDirty();
            TransformTable.MarkAllDirty();
            PreviousTransformTable.MarkAllDirty();
            DrawSectionTable.MarkAllDirty();
            GeometryTable.MarkAllDirty();
            MaterialTable.MarkAllDirty();
            LegacyInstanceMappingTable.MarkAllDirty();
        }

        internal void InvalidateLegacyResourcePayloads()
        {
            m_RendererBatchMasksDirty = true;
            for (int index = 0; index < m_GeometryRecords.Count; index++)
            {
                GeometryRecord record = m_GeometryRecords[index];
                if (!record.Allocated)
                    continue;

                GeometryTable.SetIfChanged(index, CreateInvalidGeometryData(record.Handle.Generation));
            }

            for (int index = 0; index < m_MaterialRecords.Count; index++)
            {
                MaterialRecord record = m_MaterialRecords[index];
                if (!record.Allocated)
                    continue;

                MaterialTable.SetIfChanged(index, CreateInvalidMaterialData(record.Handle.Generation));
            }
        }

        internal bool UpdateGeometryPayload(
            VividPrimitiveResourceKey key,
            in VividInstanceData legacyInstanceData)
        {
            if (!TryGetGeometryHandle(key, out VividPrimitiveGeometryHandle handle))
                return false;

            if (GeometryTable.SetIfChanged(handle.Index, new VividPrimitiveGeometryData
            {
                Generation = handle.Generation,
                LegacyTopMeshLODStartIndex = legacyInstanceData.TopMeshLODStartIndex,
                LegacyTotalMeshLODCount = legacyInstanceData.TotalMeshLODCount,
                LegacyMeshLODLevelCount = legacyInstanceData.MeshLODLevelCount,
            }))
            {
                m_RendererBatchMasksDirty = true;
            }
            return true;
        }

        internal bool UpdateMaterialPayload(
            VividPrimitiveResourceKey key,
            uint legacyMaterialIndex,
            in VividMaterialData legacyMaterialData)
        {
            if (!TryGetMaterialHandle(key, out VividPrimitiveMaterialHandle handle))
                return false;

            if (MaterialTable.SetIfChanged(handle.Index, new VividPrimitiveMaterialData
            {
                Generation = handle.Generation,
                LegacyMaterialIndex = legacyMaterialIndex,
                RendererListID = legacyMaterialData.RendererListID,
                MaterialFlags = legacyMaterialData.MaterialFlags,
            }))
            {
                m_RendererBatchMasksDirty = true;
            }
            return true;
        }

        internal bool TryGetAbsoluteDrawSectionIndex(
            EntityId primitiveEntityId,
            int sourceSectionIndex,
            out VividPrimitiveHandle primitiveHandle,
            out int absoluteDrawSectionIndex)
        {
            primitiveHandle = VividPrimitiveHandle.Invalid;
            absoluteDrawSectionIndex = -1;
            if (!TryGetHandle(primitiveEntityId, out primitiveHandle))
                return false;

            PrimitiveRecord record = m_PrimitiveRecords[primitiveHandle.Index];
            for (int sectionOffset = 0; sectionOffset < record.DrawSectionCount; sectionOffset++)
            {
                int sectionIndex = record.DrawSectionOffset + sectionOffset;
                VividPrimitiveDrawSectionData sectionData = DrawSectionTable[sectionIndex];
                if ((sectionData.Flags & VividPrimitiveDrawSectionFlags.Valid) != 0
                    && sectionData.SourceSectionIndex == (uint) sourceSectionIndex)
                {
                    absoluteDrawSectionIndex = sectionIndex;
                    return true;
                }
            }

            return false;
        }

        internal void ResizeLegacyInstanceMappings(int count)
        {
            LegacyInstanceMappingTable.Resize(count);
        }

        internal void SetLegacyInstanceMapping(int index, in VividLegacyInstanceMappingData mapping)
        {
            LegacyInstanceMappingTable.Set(index, mapping);
        }

        internal void BeginDrawSetSourceRebuild()
        {
            ThrowIfDisposed();
            m_DrawSetSources.Clear();
            m_DrawSetSources.Resize(
                DrawSectionTable.Count,
                NativeArrayOptions.ClearMemory);
        }

        internal void SetDrawSetSource(
            int absoluteDrawSectionIndex,
            in VividPrimitiveDrawSourceData source)
        {
            ThrowIfDisposed();
            if ((uint) absoluteDrawSectionIndex >= (uint) m_DrawSetSources.Length)
                throw new ArgumentOutOfRangeException(nameof(absoluteDrawSectionIndex));

            m_DrawSetSources[absoluteDrawSectionIndex] = source;
        }

        internal bool IsDrawSectionRenderable(int absoluteDrawSectionIndex)
        {
            ThrowIfDisposed();
            if ((uint) absoluteDrawSectionIndex >= (uint) DrawSectionTable.Count)
                return false;

            VividPrimitiveDrawSectionData section = DrawSectionTable[absoluteDrawSectionIndex];
            return (section.Flags & VividPrimitiveDrawSectionFlags.Valid) != 0
                && section.GeometryIndex <= int.MaxValue
                && section.MaterialIndex <= int.MaxValue
                && m_GeometrySlots.IsValid((int) section.GeometryIndex, section.GeometryGeneration)
                && m_MaterialSlots.IsValid((int) section.MaterialIndex, section.MaterialGeneration);
        }

        internal VividPrimitiveSceneStats GetStats()
        {
            return new VividPrimitiveSceneStats(
                m_PrimitiveSlots.ActiveCount,
                m_PrimitiveSlots.SlotCount,
                m_PrimitiveSlots.FreeCount,
                m_ActiveDrawSectionCount,
                m_SectionRanges.HighWaterMark,
                m_GeometrySlots.ActiveCount,
                m_GeometrySlots.SlotCount,
                m_GeometrySlots.FreeCount,
                m_MaterialSlots.ActiveCount,
                m_MaterialSlots.SlotCount,
                m_MaterialSlots.FreeCount,
                m_SceneRevision,
                m_ChangedPrimitiveCount,
                m_FullResyncCount,
                m_LastUploadDirtyPageCount,
                m_LastUploadRangeCount,
                m_LastUploadBytes);
        }

        internal void SetLastUploadStats(int dirtyPageCount, int rangeCount, long byteCount)
        {
            m_LastUploadDirtyPageCount = Mathf.Max(0, dirtyPageCount);
            m_LastUploadRangeCount = Mathf.Max(0, rangeCount);
            m_LastUploadBytes = Math.Max(0L, byteCount);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            if (m_ActiveCullRecords.IsCreated)
                m_ActiveCullRecords.Dispose();
            if (m_PrimitiveSlotToActiveIndex.IsCreated)
                m_PrimitiveSlotToActiveIndex.Dispose();
            if (m_DrawSetSources.IsCreated)
                m_DrawSetSources.Dispose();
            if (m_PendingStaticShadowInvalidationBounds.IsCreated)
                m_PendingStaticShadowInvalidationBounds.Dispose();
            if (m_PendingDynamicShadowInvalidationBounds.IsCreated)
                m_PendingDynamicShadowInvalidationBounds.Dispose();
            m_ExternalShadowByEntityId.Clear();
            m_IsDisposed = true;
        }

        internal void UpsertExternalShadowInvalidationSource(
            ulong entityId,
            in Bounds worldBounds,
            uint cameraLayerMask,
            bool isStatic,
            bool isDeformable,
            bool isUnbounded,
            bool active)
        {
            ThrowIfDisposed();
            if (!m_ExternalShadowByEntityId.TryGetValue(entityId, out VividPrimitiveHandle handle)
                || !m_ExternalShadowSlots.IsValid(handle.Index, handle.Generation))
            {
                int slot = m_ExternalShadowSlots.Allocate(out uint generation);
                handle = new VividPrimitiveHandle(slot, generation, SceneToken);
                m_ExternalShadowByEntityId[entityId] = handle;
            }

            int idx = handle.Index;
            uint revision = idx < ExternalShadowInvalidationTable.Count
                ? ExternalShadowInvalidationTable[idx].State.x + 1u
                : 1u;
            uint flags = active ? VirtualShadowMapInvalidationSource.Active : 0u;
            if (isStatic) flags |= VirtualShadowMapInvalidationSource.Static;
            if (isDeformable) flags |= VirtualShadowMapInvalidationSource.Deformable;
            if (isUnbounded) flags |= VirtualShadowMapInvalidationSource.Unbounded;

            ExternalShadowInvalidationTable.Set(idx, new VirtualShadowMapInvalidationSource
            {
                BoundsMin = new float4(worldBounds.min, 0.0f),
                BoundsMax = new float4(worldBounds.max, 0.0f),
                State = new uint4(revision, handle.Generation, flags, cameraLayerMask),
            });
        }

        internal void RemoveExternalShadowInvalidationSource(ulong entityId)
        {
            ThrowIfDisposed();
            if (!m_ExternalShadowByEntityId.TryGetValue(entityId, out VividPrimitiveHandle handle))
                return;
            m_ExternalShadowByEntityId.Remove(entityId);
            if (m_ExternalShadowSlots.Free(handle.Index, handle.Generation, out _))
                ExternalShadowInvalidationTable.Set(handle.Index, default);
        }

        internal void ClearExternalShadowInvalidationSources()
        {
            ThrowIfDisposed();
            if (m_ExternalShadowByEntityId.Count == 0)
                return;
            foreach (var kv in m_ExternalShadowByEntityId)
            {
                if (m_ExternalShadowSlots.Free(kv.Value.Index, kv.Value.Generation, out _))
                    ExternalShadowInvalidationTable.Set(kv.Value.Index, default);
            }
            m_ExternalShadowByEntityId.Clear();
        }

        private VividPrimitiveHandle Register(in VividPrimitiveSourceDescriptor descriptor)
        {
            int primitiveSlot = m_PrimitiveSlots.Allocate(out uint generation);
            var handle = new VividPrimitiveHandle(primitiveSlot, generation, SceneToken);
            EnsureRecordCount(m_PrimitiveRecords, primitiveSlot + 1);

            int sectionCount = descriptor.DrawSections.Count;
            int sectionOffset = AllocateSections(handle, descriptor.DrawSections);
            ResolvePrimitiveWpoInfo(descriptor.DrawSections, out bool hasWpo, out float wpoDisableDistance);
            float4x4 objectToWorld = ToFloat4x4(descriptor.ObjectToWorldMatrix);
            bool activeWpo = hasWpo && IsWorldPositionOffsetActiveForBounds(
                descriptor.WorldBounds.min,
                descriptor.WorldBounds.max,
                objectToWorld.c3.xyz,
                wpoDisableDistance,
                currentlyStatic: false);
            m_ActiveDrawSectionCount += sectionCount;
            m_PrimitiveRecords[primitiveSlot] = new PrimitiveRecord(
                descriptor.SourceEntityId,
                handle,
                sectionOffset,
                sectionCount,
                hasWpo,
                wpoDisableDistance);
            m_PrimitivesByEntityId.Add(descriptor.SourceEntityId, handle);

            while (m_LastShadowInvalidatedFrame.Count <= primitiveSlot)
            {
                m_LastShadowInvalidatedFrame.Add(uint.MaxValue);
                m_PendingShadowCacheInvalidation.Add(false);
            }
            m_LastShadowInvalidatedFrame[primitiveSlot] = uint.MaxValue;
            m_PendingShadowCacheInvalidation[primitiveSlot] = false;
            var initialData = CreatePrimitiveData(descriptor, handle, sectionOffset, sectionCount);
            if ((descriptor.Flags & VividPrimitiveFlags.Skinned) == 0 && !activeWpo) initialData.Flags |= ShadowCacheStaticFlag;
            if ((initialData.Flags & VividPrimitiveFlags.ForceNoMotion) != 0)
                m_ForceNoMotionPrimitiveCount++;
            PrimitiveTable.Set(primitiveSlot, initialData);
            TransformTable.Set(primitiveSlot, new VividPrimitiveTransformData
            {
                ObjectToWorldMatrix = objectToWorld,
                WorldToObjectMatrix = ToFloat4x4(descriptor.WorldToObjectMatrix),
            });
            PreviousTransformTable.Set(primitiveSlot, new VividPrimitivePreviousTransformData
            {
                PreviousObjectToWorldMatrix = objectToWorld,
            });
            AddCullRecord(handle, descriptor, sectionOffset, sectionCount);
            UpdateShadowInvalidationSource(primitiveSlot);
            return handle;
        }

        private bool Update(VividPrimitiveHandle handle, in VividPrimitiveSourceDescriptor descriptor)
        {
            PrimitiveRecord record = m_PrimitiveRecords[handle.Index];
            bool sectionsChanged = !DoSectionsMatch(record, descriptor.DrawSections);
            if (sectionsChanged)
            {
                int newSectionCount = descriptor.DrawSections.Count;
                int newSectionOffset;
                if (newSectionCount == record.DrawSectionCount)
                {
                    newSectionOffset = record.DrawSectionOffset;
                    UpdateSectionsInPlace(handle, newSectionOffset, descriptor.DrawSections);
                }
                else
                {
                    newSectionOffset = AllocateSections(handle, descriptor.DrawSections);
                    ReleaseSections(record.DrawSectionOffset, record.DrawSectionCount);
                }
                m_ActiveDrawSectionCount += newSectionCount - record.DrawSectionCount;
                ResolvePrimitiveWpoInfo(descriptor.DrawSections, out bool hasWpo, out float wpoDisableDistance);
                record = new PrimitiveRecord(
                    descriptor.SourceEntityId,
                    handle,
                    newSectionOffset,
                    newSectionCount,
                    hasWpo,
                    wpoDisableDistance);
                m_PrimitiveRecords[handle.Index] = record;
                IncrementSceneRevision();
            }

            VividPrimitiveTransformData previousTransform = TransformTable[handle.Index];
            float4x4 objectToWorld = ToFloat4x4(descriptor.ObjectToWorldMatrix);
            float4x4 worldToObject = ToFloat4x4(descriptor.WorldToObjectMatrix);
            bool transformChanged = !AreEqual(previousTransform.ObjectToWorldMatrix, objectToWorld)
                || !AreEqual(previousTransform.WorldToObjectMatrix, worldToObject);
            if (transformChanged)
            {
                if (m_MovedPrimitiveSlots.Add(handle.Index))
                {
                    PreviousTransformTable.Set(handle.Index, new VividPrimitivePreviousTransformData
                    {
                        PreviousObjectToWorldMatrix = previousTransform.ObjectToWorldMatrix,
                    });
                }

                TransformTable.Set(handle.Index, new VividPrimitiveTransformData
                {
                    ObjectToWorldMatrix = objectToWorld,
                    WorldToObjectMatrix = worldToObject,
                });
            }

            var nextData = CreatePrimitiveData(descriptor, handle, record.DrawSectionOffset, record.DrawSectionCount);
            VividPrimitiveData currentData = PrimitiveTable[handle.Index];
            bool hadForceNoMotion = (currentData.Flags & VividPrimitiveFlags.ForceNoMotion) != 0;
            bool hasForceNoMotion = (nextData.Flags & VividPrimitiveFlags.ForceNoMotion) != 0;
            if (hadForceNoMotion != hasForceNoMotion)
                m_ForceNoMotionPrimitiveCount = Math.Max(0, m_ForceNoMotionPrimitiveCount + (hasForceNoMotion ? 1 : -1));
            bool preserveStaticWpo = !record.HasWorldPositionOffset
                || !IsWorldPositionOffsetActiveForBounds(
                    descriptor.WorldBounds.min,
                    descriptor.WorldBounds.max,
                    objectToWorld.c3.xyz,
                    record.WpoDisableDistance,
                    (currentData.Flags & ShadowCacheStaticFlag) != 0);
            if ((descriptor.Flags & VividPrimitiveFlags.Skinned) == 0 && preserveStaticWpo)
                nextData.Flags |= currentData.Flags & ShadowCacheStaticFlag;
            bool batchRelevantChanged = sectionsChanged
                || currentData.PassMask != nextData.PassMask
                || (currentData.Flags & ~ShadowCacheStaticFlag) != (nextData.Flags & ~ShadowCacheStaticFlag);
            if (batchRelevantChanged)
                m_RendererBatchMasksDirty = true;
            bool primitiveDataChanged = PrimitiveTable.SetIfChanged(handle.Index, nextData);
            bool cullRecordChanged = UpdateCullRecord(
                handle,
                descriptor,
                record.DrawSectionOffset,
                record.DrawSectionCount);
            return sectionsChanged || transformChanged || primitiveDataChanged || cullRecordChanged;
        }

        private int AllocateSections(
            VividPrimitiveHandle ownerHandle,
            IReadOnlyList<VividPrimitiveDrawSectionDescriptor> descriptors)
        {
            int count = descriptors.Count;
            if (count == 0)
                return 0;

            int sectionOffset = m_SectionRanges.Allocate(count);
            DrawSectionTable.Resize(m_SectionRanges.HighWaterMark);
            for (int sectionIndex = 0; sectionIndex < count; sectionIndex++)
            {
                DrawSectionTable.Set(
                    sectionOffset + sectionIndex,
                    CreateSectionData(ownerHandle, descriptors[sectionIndex]));
            }
            return sectionOffset;
        }

        private void UpdateSectionsInPlace(
            VividPrimitiveHandle ownerHandle,
            int sectionOffset,
            IReadOnlyList<VividPrimitiveDrawSectionDescriptor> descriptors)
        {
            m_SectionUpdateScratch.Clear();
            for (int index = 0; index < descriptors.Count; index++)
                m_SectionUpdateScratch.Add(CreateSectionData(ownerHandle, descriptors[index]));

            for (int index = 0; index < descriptors.Count; index++)
            {
                int absoluteIndex = sectionOffset + index;
                ReleaseSectionResources(DrawSectionTable[absoluteIndex]);
                DrawSectionTable.Set(absoluteIndex, m_SectionUpdateScratch[index]);
            }
            m_SectionUpdateScratch.Clear();
        }

        private VividPrimitiveDrawSectionData CreateSectionData(
            VividPrimitiveHandle ownerHandle,
            in VividPrimitiveDrawSectionDescriptor descriptor)
        {
            VividPrimitiveGeometryHandle geometryHandle = AcquireGeometry(descriptor.GeometryKey);
            VividPrimitiveMaterialHandle materialHandle = AcquireMaterial(descriptor.MaterialKey);
            Vector3 localMin = descriptor.LocalBounds.min;
            Vector3 localMax = descriptor.LocalBounds.max;
            return new VividPrimitiveDrawSectionData
            {
                GeometryIndex = geometryHandle.IsValid ? (uint) geometryHandle.Index : InvalidIndex,
                GeometryGeneration = geometryHandle.Generation,
                MaterialIndex = materialHandle.IsValid ? (uint) materialHandle.Index : InvalidIndex,
                MaterialGeneration = materialHandle.Generation,
                SourceSectionIndex = (uint) descriptor.SourceSectionIndex,
                Flags = descriptor.Flags,
                PrimitiveIndex = ownerHandle.IsValid ? (uint) ownerHandle.Index : InvalidIndex,
                PrimitiveGeneration = ownerHandle.Generation,
                LocalBoundsMin = new float4(localMin.x, localMin.y, localMin.z, descriptor.LODErrorScale),
                LocalBoundsMax = new float4(localMax.x, localMax.y, localMax.z, descriptor.WorldPositionOffsetPadding),
            };
        }

        private void ReleaseSections(int sectionOffset, int sectionCount)
        {
            if (sectionCount <= 0)
                return;

            for (int index = 0; index < sectionCount; index++)
            {
                int absoluteIndex = sectionOffset + index;
                VividPrimitiveDrawSectionData section = DrawSectionTable[absoluteIndex];
                ReleaseSectionResources(section);
                DrawSectionTable.Set(absoluteIndex, new VividPrimitiveDrawSectionData
                {
                    GeometryIndex = InvalidIndex,
                    MaterialIndex = InvalidIndex,
                    PrimitiveIndex = InvalidIndex,
                });
            }
            m_SectionRanges.Free(sectionOffset, sectionCount);
        }

        private void ReleaseSectionResources(in VividPrimitiveDrawSectionData section)
        {
            ReleaseGeometry(new VividPrimitiveGeometryHandle((int) section.GeometryIndex, section.GeometryGeneration));
            ReleaseMaterial(new VividPrimitiveMaterialHandle((int) section.MaterialIndex, section.MaterialGeneration));
        }

        private bool DoSectionsMatch(
            in PrimitiveRecord record,
            IReadOnlyList<VividPrimitiveDrawSectionDescriptor> descriptors)
        {
            if (record.DrawSectionCount != descriptors.Count)
                return false;

            for (int index = 0; index < record.DrawSectionCount; index++)
            {
                VividPrimitiveDrawSectionData section = DrawSectionTable[record.DrawSectionOffset + index];
                VividPrimitiveDrawSectionDescriptor descriptor = descriptors[index];
                Vector3 localMin = descriptor.LocalBounds.min;
                Vector3 localMax = descriptor.LocalBounds.max;
                if (section.SourceSectionIndex != (uint) descriptor.SourceSectionIndex
                    || section.Flags != descriptor.Flags
                    || section.PrimitiveIndex != (uint) record.Handle.Index
                    || section.PrimitiveGeneration != record.Handle.Generation
                    || section.LocalBoundsMin.x != localMin.x
                    || section.LocalBoundsMin.y != localMin.y
                    || section.LocalBoundsMin.z != localMin.z
                    || section.LocalBoundsMin.w != descriptor.LODErrorScale
                    || section.LocalBoundsMax.x != localMax.x
                    || section.LocalBoundsMax.y != localMax.y
                    || section.LocalBoundsMax.z != localMax.z
                    || section.LocalBoundsMax.w != descriptor.WorldPositionOffsetPadding
                    || !GeometryKeyMatches(section, descriptor.GeometryKey)
                    || !MaterialKeyMatches(section, descriptor.MaterialKey))
                {
                    return false;
                }
            }
            return true;
        }

        private VividPrimitiveGeometryHandle AcquireGeometry(VividPrimitiveResourceKey key)
        {
            if (!key.IsValid)
                return VividPrimitiveGeometryHandle.Invalid;

            if (m_GeometriesByKey.TryGetValue(key, out VividPrimitiveGeometryHandle handle)
                && m_GeometrySlots.IsValid(handle.Index, handle.Generation))
            {
                GeometryRecord record = m_GeometryRecords[handle.Index];
                record.ReferenceCount++;
                m_GeometryRecords[handle.Index] = record;
                return handle;
            }

            int slot = m_GeometrySlots.Allocate(out uint generation);
            handle = new VividPrimitiveGeometryHandle(slot, generation);
            EnsureRecordCount(m_GeometryRecords, slot + 1);
            m_GeometryRecords[slot] = new GeometryRecord(key, handle, 1, true);
            m_GeometriesByKey.Add(key, handle);
            GeometryTable.Set(slot, CreateInvalidGeometryData(generation));
            return handle;
        }

        private VividPrimitiveMaterialHandle AcquireMaterial(VividPrimitiveResourceKey key)
        {
            if (!key.IsValid)
                return VividPrimitiveMaterialHandle.Invalid;

            if (m_MaterialsByKey.TryGetValue(key, out VividPrimitiveMaterialHandle handle)
                && m_MaterialSlots.IsValid(handle.Index, handle.Generation))
            {
                MaterialRecord record = m_MaterialRecords[handle.Index];
                record.ReferenceCount++;
                m_MaterialRecords[handle.Index] = record;
                return handle;
            }

            int slot = m_MaterialSlots.Allocate(out uint generation);
            handle = new VividPrimitiveMaterialHandle(slot, generation);
            EnsureRecordCount(m_MaterialRecords, slot + 1);
            m_MaterialRecords[slot] = new MaterialRecord(key, handle, 1, true);
            m_MaterialsByKey.Add(key, handle);
            MaterialTable.Set(slot, CreateInvalidMaterialData(generation));
            return handle;
        }

        private void ReleaseGeometry(VividPrimitiveGeometryHandle handle)
        {
            if (!handle.IsValid || !m_GeometrySlots.IsValid(handle.Index, handle.Generation))
                return;

            GeometryRecord record = m_GeometryRecords[handle.Index];
            record.ReferenceCount--;
            if (record.ReferenceCount > 0)
            {
                m_GeometryRecords[handle.Index] = record;
                return;
            }

            m_GeometriesByKey.Remove(record.Key);
            m_GeometrySlots.Free(handle.Index, handle.Generation, out uint nextGeneration);
            m_GeometryRecords[handle.Index] = default;
            GeometryTable.Set(handle.Index, CreateInvalidGeometryData(nextGeneration));
        }

        private void ReleaseMaterial(VividPrimitiveMaterialHandle handle)
        {
            if (!handle.IsValid || !m_MaterialSlots.IsValid(handle.Index, handle.Generation))
                return;

            MaterialRecord record = m_MaterialRecords[handle.Index];
            record.ReferenceCount--;
            if (record.ReferenceCount > 0)
            {
                m_MaterialRecords[handle.Index] = record;
                return;
            }

            m_MaterialsByKey.Remove(record.Key);
            m_MaterialSlots.Free(handle.Index, handle.Generation, out uint nextGeneration);
            m_MaterialRecords[handle.Index] = default;
            MaterialTable.Set(handle.Index, CreateInvalidMaterialData(nextGeneration));
        }

        private bool TryGetGeometryHandle(
            VividPrimitiveResourceKey key,
            out VividPrimitiveGeometryHandle handle)
        {
            handle = VividPrimitiveGeometryHandle.Invalid;
            return key.IsValid
                && m_GeometriesByKey.TryGetValue(key, out handle)
                && m_GeometrySlots.IsValid(handle.Index, handle.Generation);
        }

        private bool TryGetMaterialHandle(
            VividPrimitiveResourceKey key,
            out VividPrimitiveMaterialHandle handle)
        {
            handle = VividPrimitiveMaterialHandle.Invalid;
            return key.IsValid
                && m_MaterialsByKey.TryGetValue(key, out handle)
                && m_MaterialSlots.IsValid(handle.Index, handle.Generation);
        }

        private bool GeometryKeyMatches(
            in VividPrimitiveDrawSectionData section,
            VividPrimitiveResourceKey key)
        {
            if (!key.IsValid)
                return section.GeometryIndex == InvalidIndex && section.GeometryGeneration == 0u;
            if (section.GeometryIndex > int.MaxValue)
                return false;

            var handle = new VividPrimitiveGeometryHandle((int) section.GeometryIndex, section.GeometryGeneration);
            return m_GeometrySlots.IsValid(handle.Index, handle.Generation)
                && m_GeometryRecords[handle.Index].Key.Equals(key);
        }

        private bool MaterialKeyMatches(
            in VividPrimitiveDrawSectionData section,
            VividPrimitiveResourceKey key)
        {
            if (!key.IsValid)
                return section.MaterialIndex == InvalidIndex && section.MaterialGeneration == 0u;
            if (section.MaterialIndex > int.MaxValue)
                return false;

            var handle = new VividPrimitiveMaterialHandle((int) section.MaterialIndex, section.MaterialGeneration);
            return m_MaterialSlots.IsValid(handle.Index, handle.Generation)
                && m_MaterialRecords[handle.Index].Key.Equals(key);
        }

        private void AddCullRecord(
            VividPrimitiveHandle handle,
            in VividPrimitiveSourceDescriptor descriptor,
            int sectionOffset,
            int sectionCount)
        {
            EnsureSlotToActiveIndexCount(handle.Index + 1);
            int activeIndex = m_ActiveCullRecords.Length;
            m_ActiveCullRecords.Add(CreateCullRecord(handle, descriptor, sectionOffset, sectionCount));
            m_PrimitiveSlotToActiveIndex[handle.Index] = activeIndex;
        }

        private bool UpdateCullRecord(
            VividPrimitiveHandle handle,
            in VividPrimitiveSourceDescriptor descriptor,
            int sectionOffset,
            int sectionCount)
        {
            if ((uint) handle.Index >= (uint) m_PrimitiveSlotToActiveIndex.Length)
                return false;

            int activeIndex = m_PrimitiveSlotToActiveIndex[handle.Index];
            if ((uint) activeIndex >= (uint) m_ActiveCullRecords.Length)
                return false;

            VividPrimitiveCullRecord updated = CreateCullRecord(
                handle,
                descriptor,
                sectionOffset,
                sectionCount);
            if (AreEqual(m_ActiveCullRecords[activeIndex], updated))
                return false;

            m_ActiveCullRecords[activeIndex] = updated;
            return true;
        }

        private void RemoveCullRecord(VividPrimitiveHandle handle)
        {
            if ((uint) handle.Index >= (uint) m_PrimitiveSlotToActiveIndex.Length)
                return;

            int activeIndex = m_PrimitiveSlotToActiveIndex[handle.Index];
            if ((uint) activeIndex >= (uint) m_ActiveCullRecords.Length)
                return;

            int lastIndex = m_ActiveCullRecords.Length - 1;
            VividPrimitiveCullRecord movedRecord = m_ActiveCullRecords[lastIndex];
            m_ActiveCullRecords.RemoveAtSwapBack(activeIndex);
            m_PrimitiveSlotToActiveIndex[handle.Index] = -1;
            if (activeIndex != lastIndex)
                m_PrimitiveSlotToActiveIndex[movedRecord.Handle.Index] = activeIndex;
        }

        private void EnsureSlotToActiveIndexCount(int count)
        {
            while (m_PrimitiveSlotToActiveIndex.Length < count)
                m_PrimitiveSlotToActiveIndex.Add(-1);
        }

        private VividPrimitiveCullRecord CreateCullRecord(
            VividPrimitiveHandle handle,
            in VividPrimitiveSourceDescriptor descriptor,
            int sectionOffset,
            int sectionCount)
        {
            Vector3 minimum = descriptor.WorldBounds.min;
            Vector3 maximum = descriptor.WorldBounds.max;
            return new VividPrimitiveCullRecord
            {
                Handle = handle,
                BoundsMin = new float3(minimum.x, minimum.y, minimum.z),
                BoundsMax = new float3(maximum.x, maximum.y, maximum.z),
                DrawSectionOffset = sectionCount > 0 ? (uint) sectionOffset : InvalidIndex,
                DrawSectionCount = (uint) sectionCount,
                PassMask = descriptor.PassMask,
                Flags = PrimitiveTable[handle.Index].Flags,
                CameraLayerMask = descriptor.CameraLayerMask,
            };
        }

        private static bool AreEqual(
            in VividPrimitiveCullRecord left,
            in VividPrimitiveCullRecord right)
        {
            return left.Handle.Equals(right.Handle)
                && math.all(left.BoundsMin == right.BoundsMin)
                && math.all(left.BoundsMax == right.BoundsMax)
                && left.DrawSectionOffset == right.DrawSectionOffset
                && left.DrawSectionCount == right.DrawSectionCount
                && left.PassMask == right.PassMask
                && left.Flags == right.Flags
                && left.CameraLayerMask == right.CameraLayerMask;
        }

        private static VividPrimitiveData CreatePrimitiveData(
            in VividPrimitiveSourceDescriptor descriptor,
            VividPrimitiveHandle handle,
            int sectionOffset,
            int sectionCount)
        {
            Vector3 minimum = descriptor.WorldBounds.min;
            Vector3 maximum = descriptor.WorldBounds.max;
            return new VividPrimitiveData
            {
                WorldBoundsMin = new float4(minimum.x, minimum.y, minimum.z, 0.0f),
                WorldBoundsMax = new float4(maximum.x, maximum.y, maximum.z, 0.0f),
                TransformIndex = (uint) handle.Index,
                DrawSectionOffset = sectionCount > 0 ? (uint) sectionOffset : InvalidIndex,
                DrawSectionCount = (uint) sectionCount,
                RenderingLayerMask = descriptor.RenderingLayerMask,
                PassMask = (uint) descriptor.PassMask,
                Flags = descriptor.Flags,
                Generation = handle.Generation,
                CustomDataAddress = InvalidIndex,
                ShaderUserValue = descriptor.ShaderUserValue,
                PreviousTransformIndex = (uint) handle.Index,
                CameraLayerMask = descriptor.CameraLayerMask,
                Padding0 = 0u,
            };
        }

        private static VividPrimitiveGeometryData CreateInvalidGeometryData(uint generation)
        {
            return new VividPrimitiveGeometryData
            {
                Generation = generation,
                LegacyTopMeshLODStartIndex = InvalidIndex,
                LegacyTotalMeshLODCount = 0u,
                LegacyMeshLODLevelCount = 0u,
            };
        }

        private static VividPrimitiveMaterialData CreateInvalidMaterialData(uint generation)
        {
            return new VividPrimitiveMaterialData
            {
                Generation = generation,
                LegacyMaterialIndex = InvalidIndex,
                RendererListID = VividRendererListID.Default,
                MaterialFlags = VividMaterialFlags.None,
            };
        }

        private void RebuildRendererBatchMasksIfNeeded()
        {
            if (!m_RendererBatchMasksDirty)
                return;

            uint mainMask = 0u;
            uint shadowMask = 0u;
            int recordCount = m_ActiveCullRecords.Length;
            int drawSectionCount = DrawSectionTable.Count;
            int geometryCount = GeometryTable.Count;
            int materialCount = MaterialTable.Count;

            for (int recordIndex = 0; recordIndex < recordCount; recordIndex++)
            {
                VividPrimitiveCullRecord record = m_ActiveCullRecords[recordIndex];
                if (!record.Handle.IsValid
                    || (record.Flags & VividPrimitiveFlags.Valid) == 0
                    || (record.Flags & VividPrimitiveFlags.Disabled) != 0
                    || record.DrawSectionCount == 0u
                    || record.DrawSectionOffset >= (uint) drawSectionCount)
                {
                    continue;
                }

                bool hasMain = (record.PassMask & VividInstancePassMask.Main) != 0;
                bool hasShadows = (record.PassMask & VividInstancePassMask.Shadows) != 0;
                if (!hasMain && !hasShadows)
                    continue;

                bool flipWinding = (record.Flags & VividPrimitiveFlags.FlipWindingOrder) != 0;
                bool twoSidedShadows = (record.Flags & VividPrimitiveFlags.TwoSidedShadows) != 0;
                int sectionStart = (int) record.DrawSectionOffset;
                int sectionEnd = Mathf.Min(drawSectionCount, sectionStart + (int) record.DrawSectionCount);

                for (int sectionIndex = sectionStart; sectionIndex < sectionEnd; sectionIndex++)
                {
                    VividPrimitiveDrawSectionData section = DrawSectionTable[sectionIndex];
                    if ((section.Flags & VividPrimitiveDrawSectionFlags.Valid) == 0
                        || section.GeometryIndex >= (uint) geometryCount
                        || section.MaterialIndex >= (uint) materialCount)
                    {
                        continue;
                    }

                    VividPrimitiveGeometryData geometry = GeometryTable[(int) section.GeometryIndex];
                    VividPrimitiveMaterialData material = MaterialTable[(int) section.MaterialIndex];
                    if (geometry.Generation != section.GeometryGeneration
                        || material.Generation != section.MaterialGeneration
                        || geometry.LegacyTopMeshLODStartIndex == InvalidIndex
                        || geometry.LegacyTotalMeshLODCount == 0u
                        || material.LegacyMaterialIndex == InvalidIndex)
                    {
                        continue;
                    }

                    VividRendererListID baseListId = material.RendererListID;
                    if (hasMain)
                    {
                        VividRendererListID mainListId = baseListId;
                        if (flipWinding && (mainListId & VividRendererListID.CullOff) == 0)
                            mainListId ^= VividRendererListID.CullFront;
                        if ((uint) mainListId < (uint) VividRendererListID.Count)
                            mainMask |= 1u << (int) mainListId;
                    }

                    if (hasShadows)
                    {
                        VividRendererListID shadowListId = baseListId;
                        if (twoSidedShadows)
                        {
                            shadowListId = (shadowListId & ~VividRendererListID.CullFront)
                                | VividRendererListID.CullOff;
                        }
                        else if (flipWinding && (shadowListId & VividRendererListID.CullOff) == 0)
                        {
                            shadowListId ^= VividRendererListID.CullFront;
                        }

                        if ((uint) shadowListId < (uint) VividRendererListID.Count)
                            shadowMask |= 1u << (int) shadowListId;
                    }
                }
            }

            m_MainViewRendererBatchMask = mainMask;
            m_ShadowRendererBatchMask = shadowMask;
            m_RendererBatchMasksDirty = false;
        }

        private void IncrementSceneRevision()
        {
            m_SceneRevision = m_SceneRevision == uint.MaxValue ? 1u : m_SceneRevision + 1u;
        }

        private void IncrementStaticShadowRevision()
        {
            m_StaticShadowRevision = m_StaticShadowRevision == uint.MaxValue
                ? 1u
                : m_StaticShadowRevision + 1u;
        }

        private void RecordStaticShadowInvalidation(Bounds worldBounds)
        {
            Vector3 minimum = worldBounds.min;
            Vector3 maximum = worldBounds.max;
            RecordStaticShadowInvalidation(
                new float4(minimum.x, minimum.y, minimum.z, 0.0f),
                new float4(maximum.x, maximum.y, maximum.z, 0.0f));
        }

        private void RecordStaticShadowInvalidation(float4 minimum, float4 maximum)
        {
            if (m_StaticShadowInvalidationRequiresFullRefresh)
                return;

            if (!math.all(math.isfinite(minimum.xyz))
                || !math.all(math.isfinite(maximum.xyz))
                || math.any(maximum.xyz < minimum.xyz)
                || m_PendingStaticShadowInvalidationBounds.Length
                    >= MaxPendingStaticShadowInvalidationBounds)
            {
                RequireFullStaticShadowInvalidation();
                return;
            }

            m_PendingStaticShadowInvalidationBounds.Add(
                new VividStaticShadowInvalidationBounds
                {
                    BoundsMin = minimum,
                    BoundsMax = maximum,
                });
        }

        private void IncrementDynamicShadowRevision()
            => m_DynamicShadowRevision = m_DynamicShadowRevision == uint.MaxValue ? 1u : m_DynamicShadowRevision + 1u;

        private void RecordDynamicShadowInvalidation(Bounds bounds)
            => RecordDynamicShadowInvalidation(new float4(bounds.min, 0), new float4(bounds.max, 0));

        private void RecordDynamicShadowInvalidation(float4 minimum, float4 maximum)
        {
            IncrementDynamicShadowRevision();
            if (m_DynamicShadowInvalidationRequiresFullRefresh) return;
            if (!math.all(math.isfinite(minimum.xyz)) || !math.all(math.isfinite(maximum.xyz))
                || math.any(maximum.xyz < minimum.xyz)
                || m_PendingDynamicShadowInvalidationBounds.Length >= MaxPendingStaticShadowInvalidationBounds)
            {
                RequireFullDynamicShadowInvalidation();
                return;
            }
            m_PendingDynamicShadowInvalidationBounds.Add(new VividStaticShadowInvalidationBounds
                { BoundsMin = minimum, BoundsMax = maximum });
        }

        private static bool IsDynamicShadowCaster(VividPrimitiveFlags flags, VividInstancePassMask passMask)
            => (flags & (VividPrimitiveFlags.Valid | VividPrimitiveFlags.Disabled | ShadowCacheStaticFlag))
                == VividPrimitiveFlags.Valid && (passMask & VividInstancePassMask.Shadows) != 0;

        private void UpdateShadowInvalidationSource(int slot)
        {
            var primitive = PrimitiveTable[slot];
            var cull = m_ActiveCullRecords[m_PrimitiveSlotToActiveIndex[slot]];
            uint revision = slot < ShadowInvalidationTable.Count ? ShadowInvalidationTable[slot].State.x + 1u : 1u;
            bool active = (primitive.Flags & (VividPrimitiveFlags.Valid | VividPrimitiveFlags.Disabled))
                == VividPrimitiveFlags.Valid && (cull.PassMask & VividInstancePassMask.Shadows) != 0;
            uint flags = active ? VirtualShadowMapInvalidationSource.Active : 0u;
            if ((primitive.Flags & ShadowCacheStaticFlag) != 0) flags |= VirtualShadowMapInvalidationSource.Static;
            // The meshlet bridge currently publishes sourceMesh.bounds, not a
            // conservative animated envelope. Do not silently trust it for skinning.
            if ((primitive.Flags & VividPrimitiveFlags.Skinned) != 0)
                flags |= VirtualShadowMapInvalidationSource.Deformable | VirtualShadowMapInvalidationSource.Unbounded;
            else if (IsWorldPositionOffsetActive(slot, cull, (primitive.Flags & ShadowCacheStaticFlag) != 0))
                flags |= VirtualShadowMapInvalidationSource.Deformable;
            ShadowInvalidationTable.Set(slot, new VirtualShadowMapInvalidationSource
            {
                BoundsMin = primitive.WorldBoundsMin, BoundsMax = primitive.WorldBoundsMax,
                State = new uint4(revision, primitive.Generation, flags, cull.CameraLayerMask)
            });
        }

        private void QueueShadowCacheInvalidation(int slot)
        {
            m_LastShadowInvalidatedFrame[slot] = (uint)Math.Max(m_PreparedFrameIndex, 0);
            m_PendingShadowCacheInvalidation[slot] = true;
            UpdateShadowInvalidationSource(slot);
        }

        private void SetShadowCacheStatic(int slot, bool isStatic)
        {
            var data = PrimitiveTable[slot];
            var flags = isStatic ? data.Flags | ShadowCacheStaticFlag : data.Flags & ~ShadowCacheStaticFlag;
            if (data.Flags == flags) return;
            data.Flags = flags;
            PrimitiveTable.Set(slot, data);
            int active = m_PrimitiveSlotToActiveIndex[slot];
            var cull = m_ActiveCullRecords[active];
            cull.Flags = flags;
            m_ActiveCullRecords[active] = cull;
            UpdateShadowInvalidationSource(slot);
            IncrementSceneRevision(); // Invalidate shadow draw-set query caches.
        }

        private void UpdateShadowCacheStates(uint frame)
        {
            for (int i = 0; i < m_ActiveCullRecords.Length; i++)
            {
                var cull = m_ActiveCullRecords[i];
                int slot = cull.Handle.Index;
                uint last = m_LastShadowInvalidatedFrame[slot];
                bool pending = m_PendingShadowCacheInvalidation[slot];
                uint age = frame >= last ? frame - last : uint.MaxValue;
                bool wasStatic = (cull.Flags & ShadowCacheStaticFlag) != 0;
                bool isDeformable = (cull.Flags & VividPrimitiveFlags.Skinned) != 0
                    || IsWorldPositionOffsetActive(slot, cull, wasStatic);
                bool wantStatic = !pending && !isDeformable && age > FramesStaticThreshold;
                m_PendingShadowCacheInvalidation[slot] = false;
                if (wantStatic == wasStatic) continue;
                SetShadowCacheStatic(slot, wantStatic);
                // A transition must remove old depth and produce into the new pool.
                if ((cull.PassMask & VividInstancePassMask.Shadows) != 0)
                {
                    IncrementStaticShadowRevision();
                    RecordStaticShadowInvalidation(new float4(cull.BoundsMin, 0), new float4(cull.BoundsMax, 0));
                    RecordDynamicShadowInvalidation(new float4(cull.BoundsMin, 0), new float4(cull.BoundsMax, 0));
                }
            }
        }

        private static bool BoundsAreEqual(
            float4 previousMinimum,
            float4 previousMaximum,
            Bounds currentBounds)
        {
            Vector3 currentMinimum = currentBounds.min;
            Vector3 currentMaximum = currentBounds.max;
            return previousMinimum.x == currentMinimum.x
                && previousMinimum.y == currentMinimum.y
                && previousMinimum.z == currentMinimum.z
                && previousMaximum.x == currentMaximum.x
                && previousMaximum.y == currentMaximum.y
                && previousMaximum.z == currentMaximum.z;
        }

        private static bool IsStaticShadowCaster(
            VividPrimitiveFlags flags,
            VividInstancePassMask passMask)
        {
            return (flags & ShadowCacheStaticFlag) != 0
                && (flags & (VividPrimitiveFlags.Valid | VividPrimitiveFlags.Disabled))
                    == VividPrimitiveFlags.Valid
                && (passMask & VividInstancePassMask.Shadows) != 0;
        }

        private static uint AllocateSceneToken()
        {
            uint token;
            do
            {
                token = unchecked((uint) Interlocked.Increment(ref s_NextSceneToken));
            }
            while (token == 0u);
            return token;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividPrimitiveScene));
        } 

        private static float4x4 ToFloat4x4(Matrix4x4 value)
        {
            return new float4x4(
                new float4(value.m00, value.m10, value.m20, value.m30),
                new float4(value.m01, value.m11, value.m21, value.m31),
                new float4(value.m02, value.m12, value.m22, value.m32),
                new float4(value.m03, value.m13, value.m23, value.m33));
        }

        private static bool AreEqual(float4x4 left, float4x4 right)
        {
            return math.all(left.c0 == right.c0)
                && math.all(left.c1 == right.c1)
                && math.all(left.c2 == right.c2)
                && math.all(left.c3 == right.c3);
        }

        private static void EnsureRecordCount<T>(List<T> records, int count)
        {
            while (records.Count < count)
                records.Add(default);
        }

        private static void ResolvePrimitiveWpoInfo(
            IReadOnlyList<VividPrimitiveDrawSectionDescriptor> descriptors,
            out bool hasWorldPositionOffset,
            out float wpoDisableDistance)
        {
            hasWorldPositionOffset = false;
            wpoDisableDistance = 0.0f;
            if (descriptors == null)
                return;

            bool hasUnboundedSection = false;
            float maxSectionDisableDistance = 0.0f;
            for (int i = 0; i < descriptors.Count; i++)
            {
                if (descriptors[i].WorldPositionOffsetPadding <= 0.0f)
                    continue;

                hasWorldPositionOffset = true;
                float sectionDist = descriptors[i].WorldPositionOffsetDisableDistance;
                if (!float.IsFinite(sectionDist) || sectionDist <= 0.0f)
                    hasUnboundedSection = true;
                else if (sectionDist > maxSectionDisableDistance)
                    maxSectionDisableDistance = sectionDist;
            }

            if (hasWorldPositionOffset && !hasUnboundedSection)
                wpoDisableDistance = maxSectionDisableDistance;
        }

        private bool IsWorldPositionOffsetActive(
            int slot,
            in VividPrimitiveCullRecord cull,
            bool currentlyStatic)
        {
            PrimitiveRecord record = m_PrimitiveRecords[slot];
            if (!record.HasWorldPositionOffset)
                return false;

            float3 pivotWS = TransformTable[slot].ObjectToWorldMatrix.c3.xyz;
            return IsWorldPositionOffsetActiveForBounds(
                cull.BoundsMin,
                cull.BoundsMax,
                pivotWS,
                record.WpoDisableDistance,
                currentlyStatic);
        }

        private bool IsWorldPositionOffsetActiveForBounds(
            float3 boundsMin,
            float3 boundsMax,
            float3 pivotWS,
            float sectionWpoDisableDistance,
            bool currentlyStatic)
        {
            float effectiveDisableDist =
                VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(
                    sectionWpoDisableDistance,
                    m_GlobalWpoDisableDistance);
            if (effectiveDisableDist <= 0.0f || !m_HasWpoReferenceCameraPosWS)
                return true;

            float3 center = (boundsMin + boundsMax) * 0.5f;
            float3 extent = math.max(boundsMax - boundsMin, float3.zero) * 0.5f;
            float3 delta = math.max(math.abs(m_WpoReferenceCameraPosWS - center) - extent, float3.zero);
            float aabbDistSq = math.lengthsq(delta);
            float pivotDistSq = math.lengthsq(m_WpoReferenceCameraPosWS - pivotWS);
            // Match GPU VividResolveEffectiveWpoPaddingWS min(aabbDist, pivotDist) 1.005x cutoff
            // when demoting back to dynamic, and require a 1.05x hysteresis margin before promoting
            // to static cache to prevent thrashing.
            float threshold = effectiveDisableDist * (currentlyStatic ? 1.005f : 1.05f);
            return math.min(aabbDistSq, pivotDistSq) < threshold * threshold;
        }

        private readonly struct PrimitiveRecord
        {
            internal PrimitiveRecord(
                EntityId sourceEntityId,
                VividPrimitiveHandle handle,
                int drawSectionOffset,
                int drawSectionCount,
                bool hasWorldPositionOffset,
                float wpoDisableDistance)
            {
                SourceEntityId = sourceEntityId;
                Handle = handle;
                DrawSectionOffset = drawSectionOffset;
                DrawSectionCount = drawSectionCount;
                HasWorldPositionOffset = hasWorldPositionOffset;
                WpoDisableDistance = wpoDisableDistance;
            }

            internal EntityId SourceEntityId { get; }
            internal VividPrimitiveHandle Handle { get; }
            internal int DrawSectionOffset { get; }
            internal int DrawSectionCount { get; }
            internal bool HasWorldPositionOffset { get; }
            internal float WpoDisableDistance { get; }
        }

        private struct GeometryRecord
        {
            internal GeometryRecord(
                VividPrimitiveResourceKey key,
                VividPrimitiveGeometryHandle handle,
                int referenceCount,
                bool allocated)
            {
                Key = key;
                Handle = handle;
                ReferenceCount = referenceCount;
                Allocated = allocated;
            }

            internal VividPrimitiveResourceKey Key;
            internal VividPrimitiveGeometryHandle Handle;
            internal int ReferenceCount;
            internal bool Allocated;
        }

        private struct MaterialRecord
        {
            internal MaterialRecord(
                VividPrimitiveResourceKey key,
                VividPrimitiveMaterialHandle handle,
                int referenceCount,
                bool allocated)
            {
                Key = key;
                Handle = handle;
                ReferenceCount = referenceCount;
                Allocated = allocated;
            }

            internal VividPrimitiveResourceKey Key;
            internal VividPrimitiveMaterialHandle Handle;
            internal int ReferenceCount;
            internal bool Allocated;
        }

        private sealed class EntityIdComparer : IEqualityComparer<EntityId>
        {
            public bool Equals(EntityId x, EntityId y)
            {
                return EntityId.ToULong(x) == EntityId.ToULong(y);
            }

            public int GetHashCode(EntityId obj)
            {
                return EntityId.ToULong(obj).GetHashCode();
            }
        }
    }
}
