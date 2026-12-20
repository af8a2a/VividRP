using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Runtime.SceneECS;
#if UNITY_EDITOR
using UnityEditor.SceneManagement;
#endif

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Authoritative GPU-resident light scene managing:
    /// 1) Zone A: Persistent scene local lights with sparse versioned VividLightHandles,
    ///    dirty-only GPU incremental upload (64B Cull + 128B Shading), and dense swap-back CPU culling records.
    /// 2) Zone B: First-class dynamic/transient local lights (particles, runtime flashes) sharing the same
    ///    GPU buffer address space without perturbing Zone A stable slots.
    /// 3) Scene-canonical directional lights.
    /// Zero managed heap allocation on steady-state frames.
    /// </summary>
    internal sealed class VividLightScene : IDisposable
    {
        public const int DefaultPersistentCapacity = 1024;
        public const int DefaultDynamicCapacity = 512;
        public const int MaxSupportedTotalLocalLights = 65535; // Fits 16-bit indices if ever needed.

        private enum LightDomain : byte
        {
            None = 0,
            Local = 1,
            Directional = 2,
        }

        private struct RegisteredLightEntry
        {
            public Light Light;
            public VividAdditionalLightData AdditionalData;
            public EntityId EntityId;
            public ulong EntityIdKey;
            public LightDomain Domain;
            public int LocalSlot;
            public uint LocalGeneration;
            public int DirectionalDenseIndex;
            public int SceneHandle;
            public bool IsPreviewScene;
            public bool IsActiveInDense;
            public float4x4 LastLocalToWorld;
            public bool Occupied;
        }

        private static readonly ProfilerMarker s_SyncFromSceneEcsMarker =
            new("VividRP.LightScene.SyncFromSceneECS");
        private static uint s_NextSceneToken = 1u;

        private readonly uint m_SceneToken;
        private readonly Dictionary<ulong, int> m_EntityIdToEntryIndex = new(256);
        private readonly Stack<int> m_FreeEntryIndices = new(64);
        private readonly Stack<int> m_FreePersistentSlots = new(DefaultPersistentCapacity);
        private readonly List<IVividDynamicLightProvider> m_DynamicProviders = new(8);

        private RegisteredLightEntry[] m_Entries;
        private int m_EntryHighWaterMark;
        private int m_RegisteredLightCount;

        private int m_PersistentCapacity;
        private int m_DynamicCapacity;
        private uint[] m_SlotGenerations;
        private int[] m_SlotToEntryIndex;
        private int[] m_DirectionalDenseToEntryIndex;

        private NativeArray<VividLocalLightCullGpuData> m_CullGpuMirror;
        private NativeArray<VividLocalLightShadingGpuData> m_ShadingGpuMirror;
        private NativeArray<VividLocalLightShadowMeta> m_ShadowMetaMirror;
        private NativeArray<int> m_SlotToDenseIndex;
        private NativeList<VividLocalLightCullRecord> m_DenseCullRecords;
        private NativeList<VividLocalLightCullRecord> m_CachedDynamicCullRecords;
        private NativeList<VividDirectionalLightRecord> m_ActiveDirectionalRecords;
        private NativeList<VividTransientLocalLightDesc> m_PendingTransientLights;

        private NativeBitArray m_PersistentDirtyBits;
        private NativeList<int> m_DirtyPersistentSlots;

        private int m_ActivePersistentLocalCount;
        private int m_ActiveDynamicLocalCount;
        private int m_HighestActivePersistentSlot = -1;
        private bool m_ForceFullPersistentUpload = true;
        private bool m_DynamicZoneDirty;
        private int m_PreviousActiveDynamicLocalCount;

        private uint m_SceneRevision = 1u;
        private uint m_LocalLightRevision = 1u;
        private uint m_DirectionalLightRevision = 1u;

        private int m_LastUploadRangeCount;
        private long m_LastUploadByteCount;
        private bool m_LastUploadUsedComputeScatter;
        private bool m_IsDisposed;

        public VividLightScene(
            int initialPersistentCapacity = DefaultPersistentCapacity,
            int initialDynamicCapacity = DefaultDynamicCapacity)
        {
            m_SceneToken = AllocateSceneToken();
            m_PersistentCapacity = Mathf.Clamp(
                Mathf.NextPowerOfTwo(Mathf.Max(64, initialPersistentCapacity)),
                64,
                MaxSupportedTotalLocalLights / 2);
            m_DynamicCapacity = Mathf.Clamp(
                Mathf.NextPowerOfTwo(Mathf.Max(64, initialDynamicCapacity)),
                64,
                MaxSupportedTotalLocalLights - m_PersistentCapacity);

            int totalCapacity = m_PersistentCapacity + m_DynamicCapacity;

            m_Entries = new RegisteredLightEntry[256];
            m_SlotGenerations = new uint[m_PersistentCapacity];
            m_SlotToEntryIndex = new int[m_PersistentCapacity];
            for (int i = 0; i < m_PersistentCapacity; i++)
                m_SlotToEntryIndex[i] = -1;
            for (int i = m_PersistentCapacity - 1; i >= 0; i--)
                m_FreePersistentSlots.Push(i);

            m_DirectionalDenseToEntryIndex = new int[8];

            m_CullGpuMirror = new NativeArray<VividLocalLightCullGpuData>(
                totalCapacity,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_ShadingGpuMirror = new NativeArray<VividLocalLightShadingGpuData>(
                totalCapacity,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_ShadowMetaMirror = new NativeArray<VividLocalLightShadowMeta>(
                m_PersistentCapacity,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_SlotToDenseIndex = new NativeArray<int>(
                m_PersistentCapacity,
                Allocator.Persistent,
                NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < m_PersistentCapacity; i++)
                m_SlotToDenseIndex[i] = -1;

            m_DenseCullRecords = new NativeList<VividLocalLightCullRecord>(256, Allocator.Persistent);
            m_CachedDynamicCullRecords = new NativeList<VividLocalLightCullRecord>(64, Allocator.Persistent);
            m_ActiveDirectionalRecords = new NativeList<VividDirectionalLightRecord>(8, Allocator.Persistent);
            m_PendingTransientLights = new NativeList<VividTransientLocalLightDesc>(64, Allocator.Persistent);
            m_PersistentDirtyBits = new NativeBitArray(m_PersistentCapacity, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            m_DirtyPersistentSlots = new NativeList<int>(128, Allocator.Persistent);
        }

        public uint SceneToken => m_SceneToken;
        public int PersistentCapacity => m_PersistentCapacity;
        public int DynamicCapacity => m_DynamicCapacity;
        public int TotalCapacity => m_PersistentCapacity + m_DynamicCapacity;
        public int DynamicBaseSlot => m_PersistentCapacity;
        public int RegisteredLightCount => m_RegisteredLightCount;
        public int ActivePersistentLocalCount => m_ActivePersistentLocalCount;
        public int ActiveDynamicLocalCount => m_ActiveDynamicLocalCount;
        public int ActiveTotalLocalCount => m_ActivePersistentLocalCount + m_ActiveDynamicLocalCount;
        public int ActiveDirectionalCount => m_ActiveDirectionalRecords.IsCreated ? m_ActiveDirectionalRecords.Length : 0;
        public int HighestActivePersistentSlot => m_HighestActivePersistentSlot;
        public int DirtyPersistentSlotCount => m_DirtyPersistentSlots.IsCreated ? m_DirtyPersistentSlots.Length : 0;
        public bool ForceFullPersistentUpload => m_ForceFullPersistentUpload;
        public bool DynamicZoneDirty => m_DynamicZoneDirty;
        public uint SceneRevision => m_SceneRevision;
        public uint LocalLightRevision => m_LocalLightRevision;
        public uint DirectionalLightRevision => m_DirectionalLightRevision;

        internal NativeArray<VividLocalLightCullGpuData> CullGpuMirror => m_CullGpuMirror;
        internal NativeArray<VividLocalLightShadingGpuData> ShadingGpuMirror => m_ShadingGpuMirror;
        internal NativeArray<VividLocalLightShadowMeta> ShadowMetaMirror => m_ShadowMetaMirror;
        internal NativeArray<VividLocalLightCullRecord> DenseCullRecords => m_DenseCullRecords.AsArray();
        internal NativeArray<VividDirectionalLightRecord> ActiveDirectionalRecords => m_ActiveDirectionalRecords.AsArray();
        internal NativeList<int> DirtyPersistentSlots => m_DirtyPersistentSlots;

        public VividLightSceneStats GetStats()
        {
            return new VividLightSceneStats(
                m_PersistentCapacity,
                m_DynamicCapacity,
                m_RegisteredLightCount,
                m_ActivePersistentLocalCount,
                m_ActiveDynamicLocalCount,
                ActiveDirectionalCount,
                m_HighestActivePersistentSlot,
                DirtyPersistentSlotCount,
                m_SceneRevision,
                m_LocalLightRevision,
                m_LastUploadRangeCount,
                m_LastUploadByteCount,
                m_LastUploadUsedComputeScatter);
        }

        internal void SetLastUploadStats(int rangeCount, long byteCount, bool usedComputeScatter)
        {
            m_LastUploadRangeCount = rangeCount;
            m_LastUploadByteCount = byteCount;
            m_LastUploadUsedComputeScatter = usedComputeScatter;
        }

        internal void ClearDirtyUploadState()
        {
            if (m_DirtyPersistentSlots.IsCreated && m_PersistentDirtyBits.IsCreated)
            {
                for (int i = 0; i < m_DirtyPersistentSlots.Length; i++)
                {
                    int slot = m_DirtyPersistentSlots[i];
                    if ((uint) slot < (uint) m_PersistentCapacity)
                        m_PersistentDirtyBits.Set(slot, false);
                }

                m_DirtyPersistentSlots.Clear();
            }

            m_ForceFullPersistentUpload = false;
            m_DynamicZoneDirty = false;
        }

        internal bool IsHandleValid(VividLightHandle handle)
        {
            if (m_IsDisposed
                || !handle.IsValid
                || handle.SceneToken != m_SceneToken
                || (uint) handle.Index >= (uint) m_PersistentCapacity)
            {
                return false;
            }

            return m_SlotToEntryIndex[handle.Index] >= 0
                && m_SlotGenerations[handle.Index] == handle.Generation;
        }

        internal bool TryGetHandle(EntityId lightEntityId, out VividLightHandle handle)
        {
            handle = VividLightHandle.Invalid;
            ulong key = EntityId.ToULong(lightEntityId);
            if (key == 0ul || !m_EntityIdToEntryIndex.TryGetValue(key, out int entryIndex))
                return false;

            ref readonly RegisteredLightEntry entry = ref m_Entries[entryIndex];
            if (!entry.Occupied || entry.Domain != LightDomain.Local || entry.LocalSlot < 0)
                return false;

            handle = new VividLightHandle(entry.LocalSlot, entry.LocalGeneration, m_SceneToken);
            return true;
        }

        internal bool TryGetLightByEntityId(ulong entityIdKey, out Light light)
        {
            light = null;
            if (entityIdKey == 0ul || !m_EntityIdToEntryIndex.TryGetValue(entityIdKey, out int entryIndex))
                return false;

            ref readonly RegisteredLightEntry entry = ref m_Entries[entryIndex];
            if (!entry.Occupied)
                return false;

            if (entry.Light != null)
            {
                light = entry.Light;
                return true;
            }

            if (!entry.EntityId.Equals(EntityId.None)
                && Resources.EntityIdToObject(entry.EntityId) is Light resolved
                && resolved != null)
            {
                light = resolved;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Consumes Light-domain changes from SceneWorld's SceneFrameChangeJournal and value-type
        /// ECS components with 0 B managed allocation and zero UnityEngine.Light interop.
        /// Automatically falls back to an unmanaged ECS chunk reconcile if intermediate epochs were skipped.
        /// </summary>
        internal bool SyncFromSceneEcs(
            SceneWorld world,
            VividLightEcsModule lightModule,
            ref int syncedWorldId,
            ref uint lastConsumedEpoch,
            ref uint lastConsumedRevision,
            Action beforeMutationBarrier = null)
        {
            ThrowIfDisposed();
            if (world == null || lightModule == null)
                return false;

            if (syncedWorldId != world.WorldId)
            {
                syncedWorldId = world.WorldId;
                lastConsumedEpoch = 0u;
                lastConsumedRevision = 0u;
            }

            SceneFrameChangeJournal journal = world.ChangeJournal;
            SceneDomainSyncDecision decision = journal.EvaluateDomainSync(
                SceneDomainMask.Light,
                lastConsumedEpoch,
                lastConsumedRevision);

            if (decision == SceneDomainSyncDecision.UpToDate)
                return false;

            using (s_SyncFromSceneEcsMarker.Auto())
            {
                beforeMutationBarrier?.Invoke();

                bool anyMutation = false;
                if (decision == SceneDomainSyncDecision.IncrementalJournal)
                {
                    NativeArray<SceneEntityChange> changes = journal.Changes;
                    for (int i = 0; i < changes.Length; i++)
                    {
                        SceneEntityChange change = changes[i];
                        if ((change.DomainMask & SceneDomainMask.Light) == 0)
                            continue;

                        if (change.UnityEntityId.Equals(EntityId.None))
                            continue;

                        if (!world.TryGetEntityByUnityId(change.UnityEntityId, out SceneEntity liveEntity))
                        {
                            if (RemoveLightByEntityId(change.UnityEntityId))
                                anyMutation = true;
                            continue;
                        }

                        const SceneEntityChangeFlags structuralOrPropertyFlags =
                            SceneEntityChangeFlags.Added
                            | SceneEntityChangeFlags.PropertyChanged
                            | SceneEntityChangeFlags.ArchetypeChanged
                            | SceneEntityChangeFlags.ResourcesChanged;

                        if ((change.Flags & structuralOrPropertyFlags) == 0
                            && (change.Flags & SceneEntityChangeFlags.TransformChanged) != 0)
                        {
                            if (ApplyTransformFromSceneEcs(world, liveEntity, change.UnityEntityId))
                                anyMutation = true;
                        }
                        else
                        {
                            if (UpsertFromSceneEcsEntity(world, liveEntity))
                                anyMutation = true;
                        }
                    }
                }
                else
                {
                    anyMutation = ReconcileFullFromSceneEcs(world, lightModule);
                }

                lastConsumedEpoch = journal.GetDomainEpoch(SceneDomainMask.Light);
                lastConsumedRevision = journal.GetDomainRevision(SceneDomainMask.Light);
                return anyMutation;
            }
        }

        internal void RegisterDynamicProvider(IVividDynamicLightProvider provider)
        {
            if (m_IsDisposed || provider == null)
                return;

            if (!m_DynamicProviders.Contains(provider))
                m_DynamicProviders.Add(provider);
        }

        internal void UnregisterDynamicProvider(IVividDynamicLightProvider provider)
        {
            if (provider != null)
                m_DynamicProviders.Remove(provider);
        }

        /// <summary>
        /// Zero-GC runtime transient local light emission into Zone B for the current frame.
        /// </summary>
        internal void EmitTransientLight(in VividTransientLocalLightDesc desc)
        {
            if (m_IsDisposed || !VividLocalLightPacker.IsLocalLightGeometricallyValid(desc.LightKind, desc.Range, desc.AreaSize))
                return;

            m_PendingTransientLights.Add(desc);
        }

        /// <summary>
        /// Adds or refreshes a UnityEngine.Light component (with optional VividAdditionalLightData).
        /// Handles creation, property edits, enable/disable, Baked/Realtime toggle, and Directional/Local domain transitions.
        /// </summary>
        internal void UpsertLight(Light light, VividAdditionalLightData additionalData = null)
        {
            ThrowIfDisposed();
            if (light == null)
                return;

            TruncateDynamicTailFromDenseRecords();

            EntityId entityId = light.GetEntityId();
            ulong key = EntityId.ToULong(entityId);
            if (key == 0ul)
                return;

            if (additionalData == null)
                light.TryGetComponent(out additionalData);

            int entryIndex = GetOrCreateEntry(entityId, key, light, additionalData);
            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];
            entry.Light = light;
            entry.AdditionalData = additionalData;

            Scene lightScene = light.gameObject.scene;
            entry.SceneHandle = GetSceneHandleKey(lightScene);
            entry.IsPreviewScene = IsScenePreview(lightScene);

            bool isActiveRealtime = light.enabled
                && light.gameObject.activeInHierarchy
                && light.lightmapBakeType != LightmapBakeType.Baked
                && light.intensity > 0.0f;

            if (!isActiveRealtime)
            {
                DeactivateEntry(ref entry);
                return;
            }

            if (light.type == LightType.Directional)
            {
                UpsertDirectionalEntry(entryIndex, ref entry, light, additionalData);
                return;
            }

            if (!VividLocalLightPacker.TryMapLocalLightKind(light.type, out VividLocalLightKind kind))
            {
                DeactivateEntry(ref entry);
                return;
            }

            float2 areaSize = ResolveAreaSize(light);
            if (!VividLocalLightPacker.IsLocalLightGeometricallyValid(kind, light.range, areaSize))
            {
                DeactivateEntry(ref entry);
                return;
            }

            UpsertLocalEntry(entryIndex, ref entry, light, additionalData, kind, areaSize);
        }

        /// <summary>
        /// Pure transform fast path driven by ObjectDispatcher TransformDispatchData (GlobalTRS).
        /// Skips managed Transform property reads and performs bit-equal short-circuiting.
        /// </summary>
        internal bool ApplyTransformMatrix(EntityId lightEntityId, Matrix4x4 localToWorldMatrix)
        {
            ThrowIfDisposed();
            ulong key = EntityId.ToULong(lightEntityId);
            if (key == 0ul || !m_EntityIdToEntryIndex.TryGetValue(key, out int entryIndex))
                return false;

            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];
            if (!entry.Occupied)
                return false;

            float4x4 ltw = localToWorldMatrix;
            if (AreMatricesBitEqual(in entry.LastLocalToWorld, in ltw))
                return false;

            entry.LastLocalToWorld = ltw;

            if (!entry.IsActiveInDense)
                return false;

            if (entry.Domain == LightDomain.Directional)
            {
                int dirIdx = entry.DirectionalDenseIndex;
                if ((uint) dirIdx < (uint) m_ActiveDirectionalRecords.Length)
                {
                    VividDirectionalLightRecord dirRec = m_ActiveDirectionalRecords[dirIdx];
                    float3 forwardWS = VividLocalLightPacker.NormalizeSafe(ltw.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
                    dirRec.gpuData.directionWS = -forwardWS;
                    m_ActiveDirectionalRecords[dirIdx] = dirRec;
                    BumpDirectionalRevision();
                    return true;
                }

                return false;
            }

            if (entry.Domain == LightDomain.Local && entry.LocalSlot >= 0)
            {
                TruncateDynamicTailFromDenseRecords();

                int slot = entry.LocalSlot;
                int denseIdx = m_SlotToDenseIndex[slot];
                if ((uint) denseIdx >= (uint) m_ActivePersistentLocalCount)
                    return false;

                VividLocalLightCullGpuData cullData = m_CullGpuMirror[slot];
                VividLocalLightShadingGpuData shadingData = m_ShadingGpuMirror[slot];
                VividLocalLightCullRecord cullRecord = m_DenseCullRecords[denseIdx];

                VividLocalLightPacker.UpdateTransformOnly(ltw, ref cullData, ref shadingData, ref cullRecord);

                m_CullGpuMirror[slot] = cullData;
                m_ShadingGpuMirror[slot] = shadingData;
                m_DenseCullRecords[denseIdx] = cullRecord;

                MarkPersistentSlotDirty(slot);
                BumpLocalRevision();
                return true;
            }

            return false;
        }

        internal bool RemoveLightByEntityId(EntityId lightEntityId)
        {
            ThrowIfDisposed();
            ulong key = EntityId.ToULong(lightEntityId);
            if (key == 0ul || !m_EntityIdToEntryIndex.TryGetValue(key, out int entryIndex))
                return false;

            TruncateDynamicTailFromDenseRecords();

            m_EntityIdToEntryIndex.Remove(key);
            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];

            if (entry.Domain == LightDomain.Directional)
                RemoveDirectionalDense(ref entry);

            if (entry.LocalSlot >= 0)
                ReleasePersistentLocalSlot(ref entry);

            entry = default;
            m_FreeEntryIndices.Push(entryIndex);
            m_RegisteredLightCount = math.max(0, m_RegisteredLightCount - 1);
            return true;
        }

        internal int RemoveLightsInScene(int sceneHandle)
        {
            ThrowIfDisposed();
            if (sceneHandle == 0 || m_RegisteredLightCount == 0)
                return 0;

            TruncateDynamicTailFromDenseRecords();
            int removed = 0;
            for (int i = 0; i < m_EntryHighWaterMark; i++)
            {
                ref RegisteredLightEntry entry = ref m_Entries[i];
                if (!entry.Occupied || entry.SceneHandle != sceneHandle)
                    continue;

                m_EntityIdToEntryIndex.Remove(entry.EntityIdKey);
                if (entry.Domain == LightDomain.Directional)
                    RemoveDirectionalDense(ref entry);
                if (entry.LocalSlot >= 0)
                    ReleasePersistentLocalSlot(ref entry);

                entry = default;
                m_FreeEntryIndices.Push(i);
                m_RegisteredLightCount = math.max(0, m_RegisteredLightCount - 1);
                removed++;
            }

            return removed;
        }

        /// <summary>
        /// Refreshes Zone B dynamic/transient local lights once per frame after Zone A updates complete.
        /// Appends Zone B culling records immediately after Zone A in DenseCullRecords.
        /// </summary>
        internal void SyncDynamicLights()
        {
            ThrowIfDisposed();
            TruncateDynamicTailFromDenseRecords();

            int transientCount = m_PendingTransientLights.IsCreated ? m_PendingTransientLights.Length : 0;
            int providerEstimated = 0;
            for (int i = 0; i < m_DynamicProviders.Count; i++)
            {
                IVividDynamicLightProvider provider = m_DynamicProviders[i];
                if (provider != null)
                    providerEstimated += math.max(0, provider.EstimatedLightCount);
            }

            int totalEstimated = transientCount + providerEstimated;
            if (totalEstimated == 0)
            {
                m_ActiveDynamicLocalCount = 0;
                if (m_CachedDynamicCullRecords.IsCreated)
                    m_CachedDynamicCullRecords.Clear();
                if (m_PreviousActiveDynamicLocalCount > 0)
                {
                    // Clear stale Zone B GPU active bits only on the transition from >0 to 0 if needed.
                    m_DynamicZoneDirty = true;
                    m_PreviousActiveDynamicLocalCount = 0;
                    BumpLocalRevision();
                }

                return;
            }

            EnsureDynamicCapacity(totalEstimated);
            int maxDynamicWritable = m_DynamicCapacity;
            int dynamicBaseSlot = m_PersistentCapacity;

            int requiredDenseCapacity = m_ActivePersistentLocalCount + math.min(totalEstimated, maxDynamicWritable);
            if (m_DenseCullRecords.Capacity < requiredDenseCapacity)
                m_DenseCullRecords.Capacity = Mathf.NextPowerOfTwo(math.max(64, requiredDenseCapacity));
            m_DenseCullRecords.ResizeUninitialized(requiredDenseCapacity);

            int written = 0;

            for (int i = 0; i < transientCount && written < maxDynamicWritable; i++)
            {
                int slot = dynamicBaseSlot + written;
                VividTransientLocalLightDesc desc = m_PendingTransientLights[i];
                VividLocalLightPacker.PackTransientLight(
                    slot,
                    in desc,
                    out VividLocalLightCullGpuData cullData,
                    out VividLocalLightShadingGpuData shadingData,
                    out VividLocalLightCullRecord cullRecord);

                m_CullGpuMirror[slot] = cullData;
                m_ShadingGpuMirror[slot] = shadingData;
                m_DenseCullRecords[m_ActivePersistentLocalCount + written] = cullRecord;
                written++;
            }

            m_PendingTransientLights.Clear();

            for (int i = 0; i < m_DynamicProviders.Count && written < maxDynamicWritable; i++)
            {
                IVividDynamicLightProvider provider = m_DynamicProviders[i];
                if (provider == null)
                    continue;

                int remaining = maxDynamicWritable - written;
                int providerBudget = math.min(math.max(0, provider.EstimatedLightCount), remaining);
                if (providerBudget <= 0)
                    continue;

                int slotStart = dynamicBaseSlot + written;
                int denseStart = m_ActivePersistentLocalCount + written;
                NativeSlice<VividLocalLightCullGpuData> cullSlice = new NativeSlice<VividLocalLightCullGpuData>(m_CullGpuMirror, slotStart, providerBudget);
                NativeSlice<VividLocalLightShadingGpuData> shadingSlice = new NativeSlice<VividLocalLightShadingGpuData>(m_ShadingGpuMirror, slotStart, providerBudget);
                NativeSlice<VividLocalLightCullRecord> recordSlice = new NativeSlice<VividLocalLightCullRecord>(m_DenseCullRecords.AsArray(), denseStart, providerBudget);

                int copied = math.clamp(provider.WriteDynamicLights(slotStart, cullSlice, shadingSlice, recordSlice), 0, providerBudget);
                written += copied;
            }

            m_DenseCullRecords.ResizeUninitialized(m_ActivePersistentLocalCount + written);
            m_ActiveDynamicLocalCount = written;
            CacheDynamicCullRecords(written);
            m_DynamicZoneDirty = written > 0 || m_PreviousActiveDynamicLocalCount > 0;
            m_PreviousActiveDynamicLocalCount = written;
            if (m_DynamicZoneDirty)
                BumpLocalRevision();
        }

        /// <summary>
        /// Re-attaches cached Zone B culling records if a mid-frame Zone A mutation truncated the dense tail
        /// between multiple cameras rendered in the same pipeline frame.
        /// </summary>
        internal void EnsureDynamicTailAppended()
        {
            ThrowIfDisposed();
            if (!m_CachedDynamicCullRecords.IsCreated || m_CachedDynamicCullRecords.Length == 0)
                return;

            int cachedCount = m_CachedDynamicCullRecords.Length;
            if (m_DenseCullRecords.Length == m_ActivePersistentLocalCount + cachedCount
                && m_ActiveDynamicLocalCount == cachedCount)
            {
                return;
            }

            int required = m_ActivePersistentLocalCount + cachedCount;
            if (m_DenseCullRecords.Capacity < required)
                m_DenseCullRecords.Capacity = Mathf.NextPowerOfTwo(math.max(64, required));

            m_DenseCullRecords.ResizeUninitialized(required);
            int dynamicBase = m_PersistentCapacity;
            for (int i = 0; i < cachedCount; i++)
            {
                VividLocalLightCullRecord rec = m_CachedDynamicCullRecords[i];
                rec.stableSlotIndex = dynamicBase + i;
                m_DenseCullRecords[m_ActivePersistentLocalCount + i] = rec;
            }

            m_ActiveDynamicLocalCount = cachedCount;
        }

        private void CacheDynamicCullRecords(int written)
        {
            if (!m_CachedDynamicCullRecords.IsCreated)
                return;

            if (m_CachedDynamicCullRecords.Capacity < written)
                m_CachedDynamicCullRecords.Capacity = Mathf.NextPowerOfTwo(math.max(64, written));

            m_CachedDynamicCullRecords.ResizeUninitialized(written);
            for (int i = 0; i < written; i++)
                m_CachedDynamicCullRecords[i] = m_DenseCullRecords[m_ActivePersistentLocalCount + i];
        }

        /// <summary>
        /// Synthetic Zone A local light upsert for headless tests and non-GameObject validation.
        /// Returns a versioned VividLightHandle.
        /// </summary>
        internal VividLightHandle UpsertSyntheticLocalLight(
            ulong entityIdKey,
            VividLocalLightKind kind,
            float3 positionWS,
            quaternion rotationWS,
            float range,
            float3 linearColor,
            bool active = true,
            bool castShadows = false,
            float shadowStrength = 1.0f,
            float spotAngleDegrees = 45.0f,
            float innerSpotAngleDegrees = 20.0f,
            float2 areaSize = default,
            int sceneHandle = 0,
            bool isPreviewScene = false,
            int cullingMask = -1)
        {
            ThrowIfDisposed();
            TruncateDynamicTailFromDenseRecords();

            if (entityIdKey == 0ul)
                throw new ArgumentOutOfRangeException(nameof(entityIdKey));

            int entryIndex;
            if (!m_EntityIdToEntryIndex.TryGetValue(entityIdKey, out entryIndex))
            {
                entryIndex = AllocateEntrySlot();
                m_Entries[entryIndex] = new RegisteredLightEntry
                {
                    EntityId = default,
                    EntityIdKey = entityIdKey,
                    Domain = LightDomain.None,
                    LocalSlot = -1,
                    DirectionalDenseIndex = -1,
                    Occupied = true,
                };
                m_EntityIdToEntryIndex.Add(entityIdKey, entryIndex);
                m_RegisteredLightCount++;
            }

            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];
            entry.SceneHandle = sceneHandle;
            entry.IsPreviewScene = isPreviewScene;

            if (!active || !VividLocalLightPacker.IsLocalLightGeometricallyValid(kind, range, areaSize))
            {
                DeactivateEntry(ref entry);
                return entry.LocalSlot >= 0
                    ? new VividLightHandle(entry.LocalSlot, entry.LocalGeneration, m_SceneToken)
                    : VividLightHandle.Invalid;
            }

            if (entry.Domain == LightDomain.Directional)
                RemoveDirectionalDense(ref entry);

            int slot = EnsurePersistentLocalSlot(entryIndex, ref entry);
            VividLocalLightPacker.ExtractBasisFromQuaternion(
                rotationWS,
                out float3 rightWS,
                out float3 upWS,
                out float3 forwardWS,
                out float4 normRot);
            entry.LastLocalToWorld = float4x4.TRS(positionWS, new quaternion(normRot), new float3(1.0f));

            VividLocalLightPacker.PackLocalLight(
                slot,
                entityIdKey,
                kind,
                positionWS,
                rightWS,
                upWS,
                forwardWS,
                normRot,
                range,
                linearColor,
                spotAngleDegrees,
                innerSpotAngleDegrees,
                areaSize,
                shapeRadius: 0.0f,
                barnDoorAngleDegrees: VividAdditionalLightData.DefaultBarnDoorAngle,
                barnDoorLength: VividAdditionalLightData.DefaultBarnDoorLength,
                shadowStrength: shadowStrength,
                castShadows: castShadows,
                affectVolumetric: true,
                volumetricDimmer: 1.0f,
                volumetricShadowDimmer: 1.0f,
                volumetricFadeDistance: VividAdditionalLightData.DefaultVolumetricFadeDistance,
                renderingLayerMask: uint.MaxValue,
                indirectMultiplier: 1.0f,
                sceneHandle: sceneHandle,
                cullingMask: cullingMask,
                isDynamicZone: false,
                isPreviewScene: isPreviewScene,
                out VividLocalLightCullGpuData cullData,
                out VividLocalLightShadingGpuData shadingData,
                out VividLocalLightCullRecord cullRecord,
                out VividLocalLightShadowMeta shadowMeta);

            WriteActiveLocalSlot(ref entry, slot, in cullData, in shadingData, in cullRecord, in shadowMeta);
            return new VividLightHandle(slot, entry.LocalGeneration, m_SceneToken);
        }

        internal bool RemoveSyntheticLight(ulong entityIdKey)
        {
            ThrowIfDisposed();
            if (entityIdKey == 0ul || !m_EntityIdToEntryIndex.TryGetValue(entityIdKey, out int entryIndex))
                return false;

            TruncateDynamicTailFromDenseRecords();

            m_EntityIdToEntryIndex.Remove(entityIdKey);
            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];
            if (entry.Domain == LightDomain.Directional)
                RemoveDirectionalDense(ref entry);
            if (entry.LocalSlot >= 0)
                ReleasePersistentLocalSlot(ref entry);

            entry = default;
            m_FreeEntryIndices.Push(entryIndex);
            m_RegisteredLightCount = math.max(0, m_RegisteredLightCount - 1);
            return true;
        }

        internal void ClearAll()
        {
            ThrowIfDisposed();
            m_EntityIdToEntryIndex.Clear();
            m_FreeEntryIndices.Clear();
            m_FreePersistentSlots.Clear();
            Array.Clear(m_Entries, 0, m_EntryHighWaterMark);
            m_EntryHighWaterMark = 0;
            m_RegisteredLightCount = 0;

            for (int i = 0; i < m_PersistentCapacity; i++)
            {
                m_SlotToEntryIndex[i] = -1;
                m_SlotToDenseIndex[i] = -1;
                m_SlotGenerations[i]++;
                if (m_SlotGenerations[i] == 0u)
                    m_SlotGenerations[i] = 1u;
            }

            for (int i = m_PersistentCapacity - 1; i >= 0; i--)
                m_FreePersistentSlots.Push(i);

            if (m_DenseCullRecords.IsCreated)
                m_DenseCullRecords.Clear();
            if (m_CachedDynamicCullRecords.IsCreated)
                m_CachedDynamicCullRecords.Clear();
            if (m_ActiveDirectionalRecords.IsCreated)
                m_ActiveDirectionalRecords.Clear();
            if (m_PendingTransientLights.IsCreated)
                m_PendingTransientLights.Clear();
            if (m_DirtyPersistentSlots.IsCreated)
                m_DirtyPersistentSlots.Clear();
            if (m_PersistentDirtyBits.IsCreated)
                m_PersistentDirtyBits.Clear();

            m_ActivePersistentLocalCount = 0;
            m_ActiveDynamicLocalCount = 0;
            m_PreviousActiveDynamicLocalCount = 0;
            m_HighestActivePersistentSlot = -1;
            m_ForceFullPersistentUpload = true;
            m_DynamicZoneDirty = false;
            BumpLocalRevision();
            BumpDirectionalRevision();
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            if (m_CullGpuMirror.IsCreated) m_CullGpuMirror.Dispose();
            if (m_ShadingGpuMirror.IsCreated) m_ShadingGpuMirror.Dispose();
            if (m_ShadowMetaMirror.IsCreated) m_ShadowMetaMirror.Dispose();
            if (m_SlotToDenseIndex.IsCreated) m_SlotToDenseIndex.Dispose();
            if (m_DenseCullRecords.IsCreated) m_DenseCullRecords.Dispose();
            if (m_CachedDynamicCullRecords.IsCreated) m_CachedDynamicCullRecords.Dispose();
            if (m_ActiveDirectionalRecords.IsCreated) m_ActiveDirectionalRecords.Dispose();
            if (m_PendingTransientLights.IsCreated) m_PendingTransientLights.Dispose();
            if (m_PersistentDirtyBits.IsCreated) m_PersistentDirtyBits.Dispose();
            if (m_DirtyPersistentSlots.IsCreated) m_DirtyPersistentSlots.Dispose();

            m_EntityIdToEntryIndex.Clear();
            m_FreeEntryIndices.Clear();
            m_FreePersistentSlots.Clear();
            m_DynamicProviders.Clear();
            m_Entries = Array.Empty<RegisteredLightEntry>();
            m_SlotGenerations = Array.Empty<uint>();
            m_SlotToEntryIndex = Array.Empty<int>();
            m_DirectionalDenseToEntryIndex = Array.Empty<int>();
        }

        private void UpsertLocalEntry(
            int entryIndex,
            ref RegisteredLightEntry entry,
            Light light,
            VividAdditionalLightData additionalData,
            VividLocalLightKind kind,
            float2 areaSize)
        {
            if (entry.Domain == LightDomain.Directional)
                RemoveDirectionalDense(ref entry);

            int slot = EnsurePersistentLocalSlot(entryIndex, ref entry);
            float4x4 ltw = light.transform.localToWorldMatrix;
            entry.LastLocalToWorld = ltw;

            VividLocalLightPacker.ExtractOrthonormalBasis(
                ltw,
                out float3 positionWS,
                out float3 rightWS,
                out float3 upWS,
                out float3 forwardWS,
                out float4 rotationWS);

            Color finalColor = VividLightRenderDatabase.EvaluateLightColor(light);
            float3 linearColor = new float3(finalColor.r, finalColor.g, finalColor.b);
            bool castShadows = light.shadows != LightShadows.None;
            float shadowStrength = castShadows ? light.shadowStrength : 0.0f;
            bool affectVolumetric = additionalData == null || additionalData.affectsVolumetric;
            float volDimmer = additionalData != null ? additionalData.volumetricDimmer : VividAdditionalLightData.DefaultVolumetricDimmer;
            float volShadowDimmer = additionalData != null ? additionalData.volumetricShadowDimmer : VividAdditionalLightData.DefaultVolumetricShadowDimmer;
            float volFade = additionalData != null ? additionalData.volumetricFadeDistance : VividAdditionalLightData.DefaultVolumetricFadeDistance;
            float barnDoorAngle = additionalData != null ? additionalData.barnDoorAngle : VividAdditionalLightData.DefaultBarnDoorAngle;
            float barnDoorLength = additionalData != null ? additionalData.barnDoorLength : VividAdditionalLightData.DefaultBarnDoorLength;

            VividLocalLightPacker.PackLocalLight(
                slot,
                entry.EntityIdKey,
                kind,
                positionWS,
                rightWS,
                upWS,
                forwardWS,
                rotationWS,
                light.range,
                linearColor,
                light.spotAngle,
                light.innerSpotAngle,
                areaSize,
                light.shapeRadius,
                barnDoorAngle,
                barnDoorLength,
                shadowStrength,
                castShadows,
                affectVolumetric,
                volDimmer,
                volShadowDimmer,
                volFade,
                (uint) light.renderingLayerMask,
                math.max(light.bounceIntensity, 0.0f),
                entry.SceneHandle,
                light.cullingMask,
                isDynamicZone: false,
                isPreviewScene: entry.IsPreviewScene,
                out VividLocalLightCullGpuData cullData,
                out VividLocalLightShadingGpuData shadingData,
                out VividLocalLightCullRecord cullRecord,
                out VividLocalLightShadowMeta shadowMeta);

            WriteActiveLocalSlot(ref entry, slot, in cullData, in shadingData, in cullRecord, in shadowMeta);
        }

        private void WriteActiveLocalSlot(
            ref RegisteredLightEntry entry,
            int slot,
            in VividLocalLightCullGpuData cullData,
            in VividLocalLightShadingGpuData shadingData,
            in VividLocalLightCullRecord cullRecord,
            in VividLocalLightShadowMeta shadowMeta)
        {
            entry.Domain = LightDomain.Local;
            m_CullGpuMirror[slot] = cullData;
            m_ShadingGpuMirror[slot] = shadingData;
            m_ShadowMetaMirror[slot] = shadowMeta;

            int denseIdx = m_SlotToDenseIndex[slot];
            if (denseIdx < 0)
            {
                denseIdx = m_ActivePersistentLocalCount;
                m_DenseCullRecords.Add(cullRecord);
                m_SlotToDenseIndex[slot] = denseIdx;
                m_ActivePersistentLocalCount++;
            }
            else
            {
                m_DenseCullRecords[denseIdx] = cullRecord;
            }

            entry.IsActiveInDense = true;
            if (slot > m_HighestActivePersistentSlot)
                m_HighestActivePersistentSlot = slot;

            MarkPersistentSlotDirty(slot);
            BumpLocalRevision();
        }

        private void UpsertDirectionalEntry(
            int entryIndex,
            ref RegisteredLightEntry entry,
            Light light,
            VividAdditionalLightData additionalData)
        {
            if (entry.LocalSlot >= 0)
                ReleasePersistentLocalSlot(ref entry);

            float4x4 ltw = light.transform.localToWorldMatrix;
            entry.LastLocalToWorld = ltw;
            float3 forwardWS = VividLocalLightPacker.NormalizeSafe(ltw.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
            Color finalColor = VividLightRenderDatabase.EvaluateLightColor(light);
            float3 linearColor = new float3(finalColor.r, finalColor.g, finalColor.b);
            bool castShadows = light.shadows != LightShadows.None;
            bool affectVolumetric = additionalData == null || additionalData.affectsVolumetric;
            bool interactsWithSky = additionalData == null || additionalData.interactsWithSky;
            float volDimmer = affectVolumetric
                ? math.clamp(additionalData != null ? additionalData.volumetricDimmer : VividAdditionalLightData.DefaultVolumetricDimmer, 0.0f, VividAdditionalLightData.MaxVolumetricDimmer)
                : 0.0f;
            float volShadowDimmer = affectVolumetric
                ? math.saturate(additionalData != null ? additionalData.volumetricShadowDimmer : VividAdditionalLightData.DefaultVolumetricShadowDimmer)
                : 0.0f;
            float volFade = math.max(additionalData != null ? additionalData.volumetricFadeDistance : VividAdditionalLightData.DefaultVolumetricFadeDistance, 0.0f);
            float angularDiameterRad = additionalData != null
                ? math.radians(math.clamp(additionalData.angularDiameter, 0.0f, 90.0f))
                : 0.0f;

            VividDirectionalLightFlags dirFlags = VividDirectionalLightFlags.Active;
            if (castShadows) dirFlags |= VividDirectionalLightFlags.CastShadows;
            if (affectVolumetric && volDimmer > 0.0f) dirFlags |= VividDirectionalLightFlags.AffectVolumetric;
            if (interactsWithSky) dirFlags |= VividDirectionalLightFlags.InteractsWithSky;
            if (entry.IsPreviewScene) dirFlags |= VividDirectionalLightFlags.IsPreviewScene;

            var record = new VividDirectionalLightRecord
            {
                lightEntityId = entry.EntityIdKey,
                sceneHandle = entry.SceneHandle,
                cullingMask = light.cullingMask,
                intensity = math.max(linearColor.x, math.max(linearColor.y, linearColor.z)),
                gpuData = new VividDirectionalLightGpuData
                {
                    directionWS = -forwardWS,
                    shadowStrength = castShadows ? math.saturate(light.shadowStrength) : 0.0f,
                    color = linearColor,
                    renderingLayerMask = (uint) light.renderingLayerMask,
                    volumetricDimmer = volDimmer,
                    volumetricShadowDimmer = volShadowDimmer,
                    volumetricFadeDistance = volFade,
                    affectVolumetric = (affectVolumetric && volDimmer > 0.0f) ? 1u : 0u,
                    angularDiameter = angularDiameterRad,
                    flags = (uint) dirFlags,
                    padding = float2.zero,
                },
            };

            WriteActiveDirectionalEntry(entryIndex, ref entry, in record);
        }

        private void WriteActiveDirectionalEntry(
            int entryIndex,
            ref RegisteredLightEntry entry,
            in VividDirectionalLightRecord record)
        {
            entry.Domain = LightDomain.Directional;
            if (entry.DirectionalDenseIndex < 0)
            {
                int dirIdx = m_ActiveDirectionalRecords.Length;
                m_ActiveDirectionalRecords.Add(record);
                if (dirIdx >= m_DirectionalDenseToEntryIndex.Length)
                    Array.Resize(ref m_DirectionalDenseToEntryIndex, math.max(8, m_DirectionalDenseToEntryIndex.Length * 2));
                m_DirectionalDenseToEntryIndex[dirIdx] = entryIndex;
                entry.DirectionalDenseIndex = dirIdx;
            }
            else
            {
                m_ActiveDirectionalRecords[entry.DirectionalDenseIndex] = record;
            }

            entry.IsActiveInDense = true;
            BumpDirectionalRevision();
        }

        private bool UpsertFromSceneEcsEntity(SceneWorld world, SceneEntity entity)
        {
            if (!world.TryGetComponent(entity, out SceneObjectMeta meta)
                || !world.TryGetComponent(entity, out SceneLightHeader header))
            {
                return false;
            }

            ulong key = EntityId.ToULong(meta.UnityEntityId);
            if (key == 0ul)
                return false;

            TruncateDynamicTailFromDenseRecords();

            int entryIndex = GetOrCreateEntry(meta.UnityEntityId, key, light: null, additionalData: null);
            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];
            entry.SceneHandle = meta.SceneHandle;
            entry.IsPreviewScene = header.IsPreviewScene != 0;
            if (world.TryGetComponent(entity, out SceneWorldTransform wt))
                entry.LastLocalToWorld = wt.LocalToWorld;

            if (header.Domain == SceneLightDomain.Local
                && world.TryGetComponent(entity, out SceneLocalLightCullComponent cullComp))
            {
                if (entry.Domain == LightDomain.Directional)
                    RemoveDirectionalDense(ref entry);

                int slot = EnsurePersistentLocalSlot(entryIndex, ref entry);
                VividLocalLightShadingGpuData shadingData = world.GetComponent<SceneLocalLightShadingComponent>(entity).Value;
                VividLocalLightCullRecord cullRecord = world.GetComponent<SceneLocalLightCullRecordComponent>(entity).Value;
                cullRecord.stableSlotIndex = slot;
                VividLocalLightShadowMeta shadowMeta = world.GetComponent<SceneLocalLightShadowMetaComponent>(entity).Value;

                WriteActiveLocalSlot(ref entry, slot, in cullComp.Value, in shadingData, in cullRecord, in shadowMeta);
                return true;
            }

            if (header.Domain == SceneLightDomain.Directional
                && world.TryGetComponent(entity, out SceneDirectionalLightComponent dirComp))
            {
                if (entry.LocalSlot >= 0)
                    ReleasePersistentLocalSlot(ref entry);

                WriteActiveDirectionalEntry(entryIndex, ref entry, in dirComp.Value);
                return true;
            }

            bool wasActive = entry.IsActiveInDense || entry.Domain != LightDomain.None;
            DeactivateEntry(ref entry);
            return wasActive;
        }

        private bool ApplyTransformFromSceneEcs(SceneWorld world, SceneEntity entity, EntityId unityEntityId)
        {
            ulong key = EntityId.ToULong(unityEntityId);
            if (key == 0ul || !m_EntityIdToEntryIndex.TryGetValue(key, out int entryIndex))
                return UpsertFromSceneEcsEntity(world, entity);

            ref RegisteredLightEntry entry = ref m_Entries[entryIndex];
            if (!entry.Occupied || !entry.IsActiveInDense)
                return UpsertFromSceneEcsEntity(world, entity);

            if (world.TryGetComponent(entity, out SceneWorldTransform wt))
                entry.LastLocalToWorld = wt.LocalToWorld;

            if (entry.Domain == LightDomain.Local
                && entry.LocalSlot >= 0
                && world.TryGetComponent(entity, out SceneLocalLightCullComponent cullComp))
            {
                TruncateDynamicTailFromDenseRecords();
                int slot = entry.LocalSlot;
                int denseIdx = m_SlotToDenseIndex[slot];
                if ((uint)denseIdx >= (uint)m_ActivePersistentLocalCount)
                    return UpsertFromSceneEcsEntity(world, entity);

                VividLocalLightShadingGpuData shadingData = world.GetComponent<SceneLocalLightShadingComponent>(entity).Value;
                VividLocalLightCullRecord cullRecord = world.GetComponent<SceneLocalLightCullRecordComponent>(entity).Value;
                cullRecord.stableSlotIndex = slot;

                m_CullGpuMirror[slot] = cullComp.Value;
                m_ShadingGpuMirror[slot] = shadingData;
                m_DenseCullRecords[denseIdx] = cullRecord;

                MarkPersistentSlotDirty(slot);
                BumpLocalRevision();
                return true;
            }

            if (entry.Domain == LightDomain.Directional
                && world.TryGetComponent(entity, out SceneDirectionalLightComponent dirComp))
            {
                int dirIdx = entry.DirectionalDenseIndex;
                if ((uint)dirIdx >= (uint)m_ActiveDirectionalRecords.Length)
                    return UpsertFromSceneEcsEntity(world, entity);

                m_ActiveDirectionalRecords[dirIdx] = dirComp.Value;
                BumpDirectionalRevision();
                return true;
            }

            return UpsertFromSceneEcsEntity(world, entity);
        }

        private bool ReconcileFullFromSceneEcs(SceneWorld world, VividLightEcsModule lightModule)
        {
            bool anyMutation = false;
            TruncateDynamicTailFromDenseRecords();

            // 1) Remove ECS-backed entries whose entity no longer exists in SceneWorld
            //    (preserves synthetic test entries where EntityId == EntityId.None).
            for (int i = 0; i < m_EntryHighWaterMark; i++)
            {
                ref RegisteredLightEntry entry = ref m_Entries[i];
                if (!entry.Occupied || entry.EntityId.Equals(EntityId.None))
                    continue;

                if (!world.TryGetEntityByUnityId(entry.EntityId, out _))
                {
                    m_EntityIdToEntryIndex.Remove(entry.EntityIdKey);
                    if (entry.Domain == LightDomain.Directional)
                        RemoveDirectionalDense(ref entry);
                    if (entry.LocalSlot >= 0)
                        ReleasePersistentLocalSlot(ref entry);

                    entry = default;
                    m_FreeEntryIndices.Push(i);
                    m_RegisteredLightCount = math.max(0, m_RegisteredLightCount - 1);
                    anyMutation = true;
                }
            }

            // 2) Reconcile all Light-domain archetypes directly from unmanaged ECS chunks.
            if (ReconcileArchetypeFromSceneEcs(world, lightModule.ActiveLocalArchetype))
                anyMutation = true;
            if (ReconcileArchetypeFromSceneEcs(world, lightModule.ActiveDirectionalArchetype))
                anyMutation = true;
            if (ReconcileArchetypeFromSceneEcs(world, lightModule.InactiveLightArchetype))
                anyMutation = true;

            return anyMutation;
        }

        private bool ReconcileArchetypeFromSceneEcs(SceneWorld world, SceneArchetype archetype)
        {
            if (!archetype.IsValid || archetype.WorldId != world.WorldId)
                return false;

            bool anyMutation = false;
            SceneArchetypeStorage storage = world.GetStorage(archetype);
            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                int count = chunk.Count;
                for (int row = 0; row < count; row++)
                {
                    if (UpsertFromSceneEcsEntity(world, chunk.GetEntity(row)))
                        anyMutation = true;
                }
            }

            return anyMutation;
        }

        private void DeactivateEntry(ref RegisteredLightEntry entry)
        {
            if (entry.Domain == LightDomain.Directional)
            {
                RemoveDirectionalDense(ref entry);
                entry.Domain = LightDomain.None;
                return;
            }

            if (entry.LocalSlot >= 0 && entry.IsActiveInDense)
            {
                int slot = entry.LocalSlot;
                RemoveFromPersistentDense(slot);
                entry.IsActiveInDense = false;

                // Keep persistent slot reserved (anti-thrashing) but clear GPU Active bit.
                VividLocalLightCullGpuData cullData = m_CullGpuMirror[slot];
                VividLocalLightShadingGpuData shadingData = m_ShadingGpuMirror[slot];
                cullData.typeAndFlags &= ~(uint) VividLocalLightFlags.Active;
                shadingData.typeAndFlags &= ~(uint) VividLocalLightFlags.Active;
                m_CullGpuMirror[slot] = cullData;
                m_ShadingGpuMirror[slot] = shadingData;
                MarkPersistentSlotDirty(slot);
                BumpLocalRevision();
            }
        }

        private void RemoveDirectionalDense(ref RegisteredLightEntry entry)
        {
            int dirIdx = entry.DirectionalDenseIndex;
            if (dirIdx < 0 || dirIdx >= m_ActiveDirectionalRecords.Length)
            {
                entry.DirectionalDenseIndex = -1;
                entry.IsActiveInDense = false;
                return;
            }

            int lastIdx = m_ActiveDirectionalRecords.Length - 1;
            if (dirIdx != lastIdx)
            {
                m_ActiveDirectionalRecords[dirIdx] = m_ActiveDirectionalRecords[lastIdx];
                int movedEntryIndex = m_DirectionalDenseToEntryIndex[lastIdx];
                m_DirectionalDenseToEntryIndex[dirIdx] = movedEntryIndex;
                m_Entries[movedEntryIndex].DirectionalDenseIndex = dirIdx;
            }

            m_ActiveDirectionalRecords.RemoveAt(lastIdx);
            entry.DirectionalDenseIndex = -1;
            entry.IsActiveInDense = false;
            BumpDirectionalRevision();
        }

        private int EnsurePersistentLocalSlot(int entryIndex, ref RegisteredLightEntry entry)
        {
            if (entry.LocalSlot >= 0)
                return entry.LocalSlot;

            if (m_FreePersistentSlots.Count == 0)
                GrowPersistentCapacity(m_PersistentCapacity * 2);

            int slot = m_FreePersistentSlots.Pop();
            uint gen = m_SlotGenerations[slot] + 1u;
            if (gen == 0u)
                gen = 1u;
            m_SlotGenerations[slot] = gen;
            m_SlotToEntryIndex[slot] = entryIndex;

            entry.LocalSlot = slot;
            entry.LocalGeneration = gen;
            return slot;
        }

        private void ReleasePersistentLocalSlot(ref RegisteredLightEntry entry)
        {
            int slot = entry.LocalSlot;
            if (slot < 0)
                return;

            if (entry.IsActiveInDense)
                RemoveFromPersistentDense(slot);

            m_SlotToEntryIndex[slot] = -1;
            m_SlotGenerations[slot]++;
            if (m_SlotGenerations[slot] == 0u)
                m_SlotGenerations[slot] = 1u;
            m_FreePersistentSlots.Push(slot);

            m_CullGpuMirror[slot] = default;
            m_ShadingGpuMirror[slot] = default;
            m_ShadowMetaMirror[slot] = default;
            MarkPersistentSlotDirty(slot);

            entry.LocalSlot = -1;
            entry.LocalGeneration = 0u;
            entry.IsActiveInDense = false;
            entry.Domain = LightDomain.None;

            if (slot == m_HighestActivePersistentSlot)
                RecomputeHighestActivePersistentSlot();

            BumpLocalRevision();
        }

        private void RemoveFromPersistentDense(int slot)
        {
            int denseIdx = m_SlotToDenseIndex[slot];
            if (denseIdx < 0 || denseIdx >= m_ActivePersistentLocalCount)
                return;

            int lastIdx = m_ActivePersistentLocalCount - 1;
            if (denseIdx != lastIdx)
            {
                VividLocalLightCullRecord moved = m_DenseCullRecords[lastIdx];
                m_DenseCullRecords[denseIdx] = moved;
                m_SlotToDenseIndex[moved.stableSlotIndex] = denseIdx;
            }

            m_DenseCullRecords.RemoveAt(lastIdx);
            m_SlotToDenseIndex[slot] = -1;
            m_ActivePersistentLocalCount--;
        }

        private void TruncateDynamicTailFromDenseRecords()
        {
            if (m_DenseCullRecords.IsCreated && m_DenseCullRecords.Length > m_ActivePersistentLocalCount)
                m_DenseCullRecords.ResizeUninitialized(m_ActivePersistentLocalCount);
            m_ActiveDynamicLocalCount = 0;
        }

        private void MarkPersistentSlotDirty(int slot)
        {
            if ((uint) slot >= (uint) m_PersistentCapacity)
                return;

            if (!m_PersistentDirtyBits.IsSet(slot))
            {
                m_PersistentDirtyBits.Set(slot, true);
                m_DirtyPersistentSlots.Add(slot);
            }
        }

        private void RecomputeHighestActivePersistentSlot()
        {
            int highest = -1;
            for (int i = m_PersistentCapacity - 1; i >= 0; i--)
            {
                if (m_SlotToEntryIndex[i] >= 0)
                {
                    highest = i;
                    break;
                }
            }

            m_HighestActivePersistentSlot = highest;
        }

        private int GetOrCreateEntry(EntityId entityId, ulong key, Light light, VividAdditionalLightData additionalData)
        {
            if (m_EntityIdToEntryIndex.TryGetValue(key, out int existingIndex))
                return existingIndex;

            int entryIndex = AllocateEntrySlot();
            m_Entries[entryIndex] = new RegisteredLightEntry
            {
                Light = light,
                AdditionalData = additionalData,
                EntityId = entityId,
                EntityIdKey = key,
                Domain = LightDomain.None,
                LocalSlot = -1,
                DirectionalDenseIndex = -1,
                Occupied = true,
            };
            m_EntityIdToEntryIndex.Add(key, entryIndex);
            m_RegisteredLightCount++;
            return entryIndex;
        }

        private int AllocateEntrySlot()
        {
            if (m_FreeEntryIndices.Count > 0)
                return m_FreeEntryIndices.Pop();

            int index = m_EntryHighWaterMark++;
            if (index >= m_Entries.Length)
                Array.Resize(ref m_Entries, math.max(64, m_Entries.Length * 2));
            return index;
        }

        private void GrowPersistentCapacity(int requestedCapacity)
        {
            int newPersistent = Mathf.Clamp(
                Mathf.NextPowerOfTwo(math.max(m_PersistentCapacity * 2, requestedCapacity)),
                m_PersistentCapacity,
                MaxSupportedTotalLocalLights - m_DynamicCapacity);
            if (newPersistent <= m_PersistentCapacity)
                throw new InvalidOperationException($"VividLightScene persistent capacity reached maximum ({m_PersistentCapacity}).");

            int oldPersistent = m_PersistentCapacity;
            int newTotal = newPersistent + m_DynamicCapacity;

            Array.Resize(ref m_SlotGenerations, newPersistent);
            Array.Resize(ref m_SlotToEntryIndex, newPersistent);
            for (int i = oldPersistent; i < newPersistent; i++)
                m_SlotToEntryIndex[i] = -1;
            for (int i = newPersistent - 1; i >= oldPersistent; i--)
                m_FreePersistentSlots.Push(i);

            var newCull = new NativeArray<VividLocalLightCullGpuData>(newTotal, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            NativeArray<VividLocalLightCullGpuData>.Copy(m_CullGpuMirror, 0, newCull, 0, oldPersistent);
            m_CullGpuMirror.Dispose();
            m_CullGpuMirror = newCull;

            var newShading = new NativeArray<VividLocalLightShadingGpuData>(newTotal, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            NativeArray<VividLocalLightShadingGpuData>.Copy(m_ShadingGpuMirror, 0, newShading, 0, oldPersistent);
            m_ShadingGpuMirror.Dispose();
            m_ShadingGpuMirror = newShading;

            var newShadowMeta = new NativeArray<VividLocalLightShadowMeta>(newPersistent, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            NativeArray<VividLocalLightShadowMeta>.Copy(m_ShadowMetaMirror, 0, newShadowMeta, 0, oldPersistent);
            m_ShadowMetaMirror.Dispose();
            m_ShadowMetaMirror = newShadowMeta;

            var newSlotToDense = new NativeArray<int>(newPersistent, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            NativeArray<int>.Copy(m_SlotToDenseIndex, 0, newSlotToDense, 0, oldPersistent);
            for (int i = oldPersistent; i < newPersistent; i++)
                newSlotToDense[i] = -1;
            m_SlotToDenseIndex.Dispose();
            m_SlotToDenseIndex = newSlotToDense;

            m_PersistentDirtyBits.Dispose();
            m_PersistentDirtyBits = new NativeBitArray(newPersistent, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            m_DirtyPersistentSlots.Clear();

            m_PersistentCapacity = newPersistent;
            m_ForceFullPersistentUpload = true;
            m_DynamicZoneDirty = true;
        }

        private void EnsureDynamicCapacity(int requiredDynamicCount)
        {
            if (requiredDynamicCount <= m_DynamicCapacity)
                return;

            int maxDynamic = math.max(64, MaxSupportedTotalLocalLights - m_PersistentCapacity);
            int newDynamic = Mathf.Clamp(Mathf.NextPowerOfTwo(requiredDynamicCount), m_DynamicCapacity, maxDynamic);
            if (newDynamic <= m_DynamicCapacity)
                return;

            int newTotal = m_PersistentCapacity + newDynamic;

            var newCull = new NativeArray<VividLocalLightCullGpuData>(newTotal, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            NativeArray<VividLocalLightCullGpuData>.Copy(m_CullGpuMirror, 0, newCull, 0, m_PersistentCapacity);
            m_CullGpuMirror.Dispose();
            m_CullGpuMirror = newCull;

            var newShading = new NativeArray<VividLocalLightShadingGpuData>(newTotal, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            NativeArray<VividLocalLightShadingGpuData>.Copy(m_ShadingGpuMirror, 0, newShading, 0, m_PersistentCapacity);
            m_ShadingGpuMirror.Dispose();
            m_ShadingGpuMirror = newShading;

            m_DynamicCapacity = newDynamic;
            m_ForceFullPersistentUpload = true;
            m_DynamicZoneDirty = true;
        }

        private void BumpLocalRevision()
        {
            m_LocalLightRevision = IncrementRevision(m_LocalLightRevision);
            m_SceneRevision = IncrementRevision(m_SceneRevision);
        }

        private void BumpDirectionalRevision()
        {
            m_DirectionalLightRevision = IncrementRevision(m_DirectionalLightRevision);
            m_SceneRevision = IncrementRevision(m_SceneRevision);
        }

        private static uint IncrementRevision(uint rev)
        {
            return rev == uint.MaxValue ? 1u : rev + 1u;
        }

        private static uint AllocateSceneToken()
        {
            uint token = s_NextSceneToken++;
            if (s_NextSceneToken == 0u)
                s_NextSceneToken = 1u;
            return token;
        }

        internal static int GetSceneHandleKey(Scene scene)
        {
            if (!scene.IsValid())
                return 0;

            ulong raw = scene.handle.GetRawData();
            int folded = unchecked((int) (raw ^ (raw >> 32)));
            return folded != 0 ? folded : 1;
        }

        private static bool IsScenePreview(Scene scene)
        {
#if UNITY_EDITOR
            return scene.IsValid() && EditorSceneManager.IsPreviewScene(scene);
#else
            return false;
#endif
        }

        private static float2 ResolveAreaSize(Light light)
        {
            return light.type switch
            {
                LightType.Box => new float2(math.max(light.areaSize.x, 0.0f), math.max(light.areaSize.y, 0.0f)),
                LightType.Rectangle => new float2(math.max(light.areaSize.x, 0.0f), math.max(light.areaSize.y, 0.0f)),
                LightType.Tube => new float2(math.max(light.areaSize.x, 0.0f), 0.0f),
                _ => float2.zero,
            };
        }

        private static bool AreMatricesBitEqual(in float4x4 a, in float4x4 b)
        {
            return math.all(math.asuint(a.c0) == math.asuint(b.c0))
                && math.all(math.asuint(a.c1) == math.asuint(b.c1))
                && math.all(math.asuint(a.c2) == math.asuint(b.c2))
                && math.all(math.asuint(a.c3) == math.asuint(b.c3));
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividLightScene));
        }
    }
}
