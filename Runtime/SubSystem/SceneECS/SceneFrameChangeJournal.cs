using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.SceneECS
{
    internal enum SceneDomainSyncDecision : byte
    {
        UpToDate = 0,
        IncrementalJournal = 1,
        FullReconcile = 2,
    }
    [Flags]
    internal enum SceneEntityChangeFlags : uint
    {
        None = 0u,
        Added = 1u << 0,
        Destroyed = 1u << 1,
        TransformChanged = 1u << 2,
        BoundsChanged = 1u << 3,
        PropertyChanged = 1u << 4,
        ArchetypeChanged = 1u << 5,
        ResourcesChanged = 1u << 6,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneEntityChange
    {
        public SceneEntity Entity;
        public EntityId UnityEntityId;
        public SceneEntityChangeFlags Flags;
        public SceneDomainMask DomainMask;

        public SceneEntityChange(
            SceneEntity entity,
            EntityId unityEntityId,
            SceneEntityChangeFlags flags,
            SceneDomainMask domainMask)
        {
            Entity = entity;
            UnityEntityId = unityEntityId;
            Flags = flags;
            DomainMask = domainMask;
        }
    }

    /// <summary>
    /// Zero-GC per-frame change journal shared between Main Thread structural ingestion (coalesced
    /// per entity) and parallel Burst transform fast-path writes (lock-free ParallelWriter append).
    /// Consumed by GPU-resident domain scenes (VividLightScene, VividPrimitiveScene, VSM) for O(Δ) updates.
    /// </summary>
    internal sealed class SceneFrameChangeJournal : IDisposable
    {
        private NativeList<SceneEntityChange> m_Changes;
        private NativeHashMap<EntityId, int> m_IndexByUnityId;
        private NativeHashMap<int, int> m_IndexByEntityIndex;
        private readonly uint[] m_DomainEpochs = new uint[32];
        private readonly uint[] m_DomainRevisions = new uint[32];
        private SceneDomainMask m_TouchedDomainsInCurrentWindow;
        private uint m_FrameNumber;
        private uint m_Revision = 1u;
        private bool m_Disposed;

        public SceneFrameChangeJournal(int initialCapacity = 128)
        {
            int capacity = Math.Max(16, initialCapacity);
            m_Changes = new NativeList<SceneEntityChange>(capacity, Allocator.Persistent);
            m_IndexByUnityId = new NativeHashMap<EntityId, int>(capacity, Allocator.Persistent);
            m_IndexByEntityIndex = new NativeHashMap<int, int>(capacity, Allocator.Persistent);
        }

        public int Count => m_Changes.IsCreated ? m_Changes.Length : 0;

        public uint FrameNumber => m_FrameNumber;

        public uint Revision => m_Revision;

        public NativeArray<SceneEntityChange> Changes =>
            m_Changes.IsCreated ? m_Changes.AsArray() : default;

        public NativeHashMap<EntityId, int>.ReadOnly IndexByUnityId =>
            m_IndexByUnityId.AsReadOnly();

        public SceneDomainMask TouchedDomainsInCurrentWindow => m_TouchedDomainsInCurrentWindow;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasDomainChanges(SceneDomainMask singleDomainBit) =>
            (m_TouchedDomainsInCurrentWindow & singleDomainBit) != 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetDomainEpoch(SceneDomainMask singleDomainBit)
        {
            uint mask = (uint)singleDomainBit;
            if (mask == 0u)
                return 0u;
            int bit = math.tzcnt(mask);
            return m_DomainEpochs[bit];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetDomainRevision(SceneDomainMask singleDomainBit)
        {
            uint mask = (uint)singleDomainBit;
            if (mask == 0u)
                return 0u;
            int bit = math.tzcnt(mask);
            return m_DomainRevisions[bit];
        }

        /// <summary>
        /// Decides in O(1) whether a domain GPU scene is already up to date, can consume
        /// the current journal incrementally in O(delta), or must perform a full ECS reconcile
        /// (e.g., after skipped frames, idle drains, or first attach to a populated world).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SceneDomainSyncDecision EvaluateDomainSync(
            SceneDomainMask singleDomainBit,
            uint lastConsumedEpoch,
            uint lastConsumedRevision)
        {
            uint currentRevision = GetDomainRevision(singleDomainBit);
            if (currentRevision == lastConsumedRevision)
                return SceneDomainSyncDecision.UpToDate;

            uint currentEpoch = GetDomainEpoch(singleDomainBit);
            if (HasDomainChanges(singleDomainBit)
                && (currentEpoch == lastConsumedEpoch
                    || currentEpoch == SceneVersionUtility.Next(lastConsumedEpoch)))
            {
                return SceneDomainSyncDecision.IncrementalJournal;
            }

            return SceneDomainSyncDecision.FullReconcile;
        }

        public void SetFrameNumber(uint frameNumber)
        {
            ThrowIfDisposed();
            m_FrameNumber = frameNumber;
        }

        public void Clear(uint frameNumber)
        {
            ThrowIfDisposed();
            m_FrameNumber = frameNumber;
            m_TouchedDomainsInCurrentWindow = SceneDomainMask.None;
            if (m_Changes.Length > 0)
            {
                m_Changes.Clear();
                m_IndexByUnityId.Clear();
                m_IndexByEntityIndex.Clear();
            }
        }

        /// <summary>
        /// Main-thread coalesced recording: repeated mutations to the same entity in the same
        /// ingestion window merge into a single journal entry with combined flags and domain mask.
        /// </summary>
        public void Record(
            SceneEntity entity,
            EntityId unityEntityId,
            SceneEntityChangeFlags flags,
            SceneDomainMask domainMask)
        {
            ThrowIfDisposed();
            if (flags == SceneEntityChangeFlags.None)
                return;

            bool hasUnityId = !unityEntityId.Equals(EntityId.None);
            int existingIndex = -1;
            if (hasUnityId && m_IndexByUnityId.TryGetValue(unityEntityId, out int idxByUnity))
                existingIndex = idxByUnity;
            else if (entity.IsValid && m_IndexByEntityIndex.TryGetValue(entity.Index, out int idxByEntity))
                existingIndex = idxByEntity;

            if (existingIndex >= 0 && existingIndex < m_Changes.Length)
            {
                SceneEntityChange existing = m_Changes[existingIndex];
                if (entity.IsValid)
                    existing.Entity = entity;
                if (hasUnityId)
                    existing.UnityEntityId = unityEntityId;
                existing.Flags |= flags;
                existing.DomainMask |= domainMask;
                m_Changes[existingIndex] = existing;
            }
            else
            {
                int newIndex = m_Changes.Length;
                m_Changes.Add(new SceneEntityChange(entity, unityEntityId, flags, domainMask));
                if (hasUnityId)
                    m_IndexByUnityId.TryAdd(unityEntityId, newIndex);
                if (entity.IsValid)
                    m_IndexByEntityIndex.TryAdd(entity.Index, newIndex);
            }

            MarkDomainsTouched(domainMask);
            m_Revision = SceneVersionUtility.Next(m_Revision);
        }

        /// <summary>
        /// Reserves contiguous unmanaged capacity before launching a Burst ParallelWriter job so
        /// worker threads can append transform changes lock-free via AddNoResize with 0 B GC.
        /// </summary>
        internal NativeList<SceneEntityChange>.ParallelWriter ReserveParallelAppendWriter(int additionalWorstCaseCount)
        {
            ThrowIfDisposed();
            if (additionalWorstCaseCount > 0)
            {
                int required = m_Changes.Length + additionalWorstCaseCount;
                if (m_Changes.Capacity < required)
                    m_Changes.SetCapacity(Math.Max(required, m_Changes.Capacity * 2));
            }

            return m_Changes.AsParallelWriter();
        }

        /// <summary>
        /// Finalizes a Burst parallel append batch by indexing newly appended entries, coalescing
        /// any overlap with earlier Phase A structural records, and advancing the journal revision.
        /// </summary>
        internal void CommitParallelAppends(int countBeforeParallelAppend)
        {
            ThrowIfDisposed();
            int currentCount = m_Changes.Length;
            if (currentCount <= countBeforeParallelAppend)
                return;

            int writeIndex = countBeforeParallelAppend;
            SceneDomainMask batchDomains = SceneDomainMask.None;
            for (int readIndex = countBeforeParallelAppend; readIndex < currentCount; readIndex++)
            {
                SceneEntityChange entry = m_Changes[readIndex];
                batchDomains |= entry.DomainMask;
                bool hasUnityId = !entry.UnityEntityId.Equals(EntityId.None);
                int existingIndex = -1;
                if (hasUnityId && m_IndexByUnityId.TryGetValue(entry.UnityEntityId, out int idxByUnity))
                    existingIndex = idxByUnity;
                else if (entry.Entity.IsValid && m_IndexByEntityIndex.TryGetValue(entry.Entity.Index, out int idxByEntity))
                    existingIndex = idxByEntity;

                if (existingIndex >= 0 && existingIndex < writeIndex)
                {
                    SceneEntityChange existing = m_Changes[existingIndex];
                    existing.Flags |= entry.Flags;
                    existing.DomainMask |= entry.DomainMask;
                    m_Changes[existingIndex] = existing;
                    continue;
                }

                if (writeIndex != readIndex)
                    m_Changes[writeIndex] = entry;

                if (hasUnityId)
                    m_IndexByUnityId.TryAdd(entry.UnityEntityId, writeIndex);
                if (entry.Entity.IsValid)
                    m_IndexByEntityIndex.TryAdd(entry.Entity.Index, writeIndex);
                writeIndex++;
            }

            if (writeIndex < currentCount)
                m_Changes.ResizeUninitialized(writeIndex);

            MarkDomainsTouched(batchDomains);
            m_Revision = SceneVersionUtility.Next(m_Revision);
        }

        private void MarkDomainsTouched(SceneDomainMask domainMask)
        {
            uint bits = (uint)domainMask;
            if (bits == 0u)
                return;

            uint newlyTouched = bits & ~(uint)m_TouchedDomainsInCurrentWindow;
            m_TouchedDomainsInCurrentWindow |= domainMask;

            while (bits != 0u)
            {
                int bit = math.tzcnt(bits);
                bits &= bits - 1u;
                m_DomainRevisions[bit] = SceneVersionUtility.Next(m_DomainRevisions[bit]);
                if ((newlyTouched & (1u << bit)) != 0u)
                    m_DomainEpochs[bit] = SceneVersionUtility.Next(m_DomainEpochs[bit]);
            }
        }

        internal void MarkRevisionDirty()
        {
            m_Revision = SceneVersionUtility.Next(m_Revision);
        }

        public void Dispose()
        {
            if (m_Disposed)
                return;

            if (m_Changes.IsCreated)
                m_Changes.Dispose();
            if (m_IndexByUnityId.IsCreated)
                m_IndexByUnityId.Dispose();
            if (m_IndexByEntityIndex.IsCreated)
                m_IndexByEntityIndex.Dispose();

            m_Changes = default;
            m_IndexByUnityId = default;
            m_IndexByEntityIndex = default;
            m_Disposed = true;
        }

        private void ThrowIfDisposed()
        {
            if (m_Disposed)
                throw new ObjectDisposedException(nameof(SceneFrameChangeJournal));
        }
    }
}
