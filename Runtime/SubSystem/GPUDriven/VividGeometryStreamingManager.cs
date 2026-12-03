using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Runtime.GPUDriven
{
    /// <summary>
    /// GPU-feedback driven MeshLOD residency streaming manager.
    /// Keeps root LOD 0 always resident for every registered meshlet asset (zero pop-in holes,
    /// matching VividRP's <c>StreamingLeafMask</c> watertight fallback contract) and promotes/evicts
    /// finer LOD pages asynchronously via <see cref="AsyncGPUReadback"/> under a configurable VRAM budget.
    /// Steady-state per-frame operations allocate zero managed memory.
    /// </summary>
    internal sealed class VividGeometryStreamingManager : IDisposable
    {
        internal const int DefaultMaxLevelChangesPerFrame = 16;

        internal struct AssetResidencyState
        {
            public EntityId AssetId;
            public uint ContentVersion;
            public int TotalLevelCount;
            public int ResidentLevelCount; // Always in [1, TotalLevelCount]
            public int LastRequestedLevel; // -1 if unseen, else [0, TotalLevelCount - 1]
            public int LastVisibleFrame;
            public int LastDemandAboveCurrentFrame;
            public long[] CumulativeBytesByLevel; // length == TotalLevelCount

            public readonly long CurrentResidentBytes =>
                CumulativeBytesByLevel != null && ResidentLevelCount > 0 && ResidentLevelCount <= CumulativeBytesByLevel.Length
                    ? CumulativeBytesByLevel[ResidentLevelCount - 1]
                    : 0L;

            public readonly long FullAssetBytes =>
                CumulativeBytesByLevel != null && CumulativeBytesByLevel.Length > 0
                    ? CumulativeBytesByLevel[CumulativeBytesByLevel.Length - 1]
                    : 0L;
        }

        private readonly List<AssetResidencyState> m_Assets = new(64);
        private readonly Dictionary<EntityId, int> m_AssetSlotById = new(64);
        private readonly List<int> m_ScratchCandidateSlots = new(64);
        private readonly Action<AsyncGPUReadbackRequest> m_OnReadbackComplete;

        private GraphicsBuffer m_FeedbackBuffer;
        private NativeArray<uint> m_ZeroUpload;
        private uint[] m_PendingFeedbackCopy = Array.Empty<uint>();
        private int m_PendingFeedbackCount;
        private bool m_HasCompletedFeedback;
        private bool m_HasInFlightReadback;
        private bool m_IsDisposed;

        public VividGeometryStreamingManager()
        {
            m_OnReadbackComplete = OnReadbackComplete;
            m_ZeroUpload = new NativeArray<uint>(1, Allocator.Persistent, NativeArrayOptions.ClearMemory);
        }

        public int AssetCount => m_Assets.Count;

        public uint ResidencyRevision { get; private set; } = 1u;

        public long TotalResidentBytes { get; private set; }

        public long TotalPotentialBytes { get; private set; }

        public GraphicsBuffer FeedbackBuffer => m_FeedbackBuffer;

        internal AssetResidencyState GetAssetState(int slot) => m_Assets[slot];

        public int RegisterOrGetAssetSlot(
            EntityId assetId,
            VividMeshletCollectionAsset collection,
            int frameIndex,
            bool startAtRootOnly)
        {
            ThrowIfDisposed();

            int totalLevels = Mathf.Max(1, collection != null ? collection.MeshLODLevelCount : 1);
            uint contentVersion = collection != null ? collection.ContentVersion : 0u;

            if (m_AssetSlotById.TryGetValue(assetId, out int existingSlot))
            {
                AssetResidencyState existing = m_Assets[existingSlot];
                if (existing.ContentVersion != contentVersion || existing.TotalLevelCount != totalLevels)
                {
                    long[] newCumulative = ComputeCumulativeBytesByLevel(collection, totalLevels);
                    TotalResidentBytes -= existing.CurrentResidentBytes;
                    TotalPotentialBytes -= existing.FullAssetBytes;

                    existing.ContentVersion = contentVersion;
                    existing.TotalLevelCount = totalLevels;
                    existing.CumulativeBytesByLevel = newCumulative;
                    existing.ResidentLevelCount = startAtRootOnly
                        ? Mathf.Clamp(existing.ResidentLevelCount, 1, totalLevels)
                        : totalLevels;
                    existing.LastRequestedLevel = Mathf.Min(existing.LastRequestedLevel, totalLevels - 1);
                    m_Assets[existingSlot] = existing;

                    TotalResidentBytes += existing.CurrentResidentBytes;
                    TotalPotentialBytes += existing.FullAssetBytes;
                }
                return existingSlot;
            }

            long[] cumulativeBytes = ComputeCumulativeBytesByLevel(collection, totalLevels);
            return RegisterOrGetAssetSlotInternal(
                assetId,
                contentVersion,
                totalLevels,
                cumulativeBytes,
                frameIndex,
                startAtRootOnly);
        }

        internal int RegisterAssetForTests(
            EntityId assetId,
            long[] cumulativeBytesByLevel,
            int frameIndex,
            bool startAtRootOnly = true)
        {
            ThrowIfDisposed();
            if (cumulativeBytesByLevel == null || cumulativeBytesByLevel.Length == 0)
                throw new ArgumentException("At least one LOD level byte estimate is required.", nameof(cumulativeBytesByLevel));

            return RegisterOrGetAssetSlotInternal(
                assetId,
                1u,
                cumulativeBytesByLevel.Length,
                cumulativeBytesByLevel,
                frameIndex,
                startAtRootOnly);
        }

        private int RegisterOrGetAssetSlotInternal(
            EntityId assetId,
            uint contentVersion,
            int totalLevels,
            long[] cumulativeBytes,
            int frameIndex,
            bool startAtRootOnly)
        {
            int slot = m_Assets.Count;
            int initialResident = startAtRootOnly ? 1 : totalLevels;
            var state = new AssetResidencyState
            {
                AssetId = assetId,
                ContentVersion = contentVersion,
                TotalLevelCount = totalLevels,
                ResidentLevelCount = initialResident,
                LastRequestedLevel = startAtRootOnly ? 0 : totalLevels - 1,
                LastVisibleFrame = frameIndex,
                LastDemandAboveCurrentFrame = frameIndex,
                CumulativeBytesByLevel = cumulativeBytes,
            };
            m_Assets.Add(state);
            m_AssetSlotById.Add(assetId, slot);
            TotalResidentBytes += state.CurrentResidentBytes;
            TotalPotentialBytes += state.FullAssetBytes;
            return slot;
        }

        public int GetResidentLevelCount(EntityId assetId, int fallbackTotalLevels)
        {
            if (m_AssetSlotById.TryGetValue(assetId, out int slot))
                return m_Assets[slot].ResidentLevelCount;
            return Mathf.Max(1, fallbackTotalLevels);
        }

        public bool TryGetAssetSlot(EntityId assetId, out int slot)
        {
            return m_AssetSlotById.TryGetValue(assetId, out slot);
        }

        /// <summary>
        /// Ensures all registered assets are promoted to full residency (used when streaming is turned off).
        /// </summary>
        public bool PromoteAllToFullResidency()
        {
            ThrowIfDisposed();
            bool changed = false;
            for (int i = 0; i < m_Assets.Count; i++)
            {
                AssetResidencyState state = m_Assets[i];
                if (state.ResidentLevelCount < state.TotalLevelCount)
                {
                    TotalResidentBytes -= state.CurrentResidentBytes;
                    state.ResidentLevelCount = state.TotalLevelCount;
                    TotalResidentBytes += state.CurrentResidentBytes;
                    m_Assets[i] = state;
                    changed = true;
                }
            }

            if (changed)
                IncrementResidencyRevision();

            return changed;
        }

        public void EnsureFeedbackBufferCapacity(int assetCount)
        {
            ThrowIfDisposed();
            int required = Mathf.Max(1, assetCount);
            if (m_FeedbackBuffer != null && m_FeedbackBuffer.IsValid() && m_FeedbackBuffer.count >= required)
                return;

            m_FeedbackBuffer?.Dispose();
            m_FeedbackBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, required, sizeof(uint))
            {
                name = "VividGPUDriven_GeometryStreamingFeedback",
            };

            if (!m_ZeroUpload.IsCreated || m_ZeroUpload.Length < required)
            {
                if (m_ZeroUpload.IsCreated)
                    m_ZeroUpload.Dispose();
                m_ZeroUpload = new NativeArray<uint>(required, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            }

            if (m_PendingFeedbackCopy.Length < required)
                m_PendingFeedbackCopy = new uint[required];
        }

        public void ClearFeedback(CommandBuffer cmd)
        {
            ThrowIfDisposed();
            if (cmd == null)
                return;

            EnsureFeedbackBufferCapacity(m_Assets.Count);
            cmd.SetBufferData(m_FeedbackBuffer, m_ZeroUpload, 0, 0, m_FeedbackBuffer.count);
        }

        public void ScheduleAsyncReadback(CommandBuffer cmd)
        {
            ThrowIfDisposed();
            if (cmd == null
                || m_HasInFlightReadback
                || m_Assets.Count == 0
                || m_FeedbackBuffer == null
                || !m_FeedbackBuffer.IsValid())
            {
                return;
            }

            m_HasInFlightReadback = true;
            cmd.RequestAsyncReadback(m_FeedbackBuffer, m_OnReadbackComplete);
        }

        public bool PollCompletedReadbackAndUpdate(
            int frameIndex,
            long budgetBytes,
            int evictionFrames,
            int maxLevelChangesPerFrame = DefaultMaxLevelChangesPerFrame)
        {
            ThrowIfDisposed();
            if (!m_HasCompletedFeedback)
                return false;

            m_HasCompletedFeedback = false;
            int count = Mathf.Min(m_PendingFeedbackCount, m_Assets.Count);
            if (count <= 0)
                return false;

            return ApplyFeedback(
                new ReadOnlySpan<uint>(m_PendingFeedbackCopy, 0, count),
                frameIndex,
                budgetBytes,
                evictionFrames,
                maxLevelChangesPerFrame);
        }

        /// <summary>
        /// Deterministic residency update from GPU feedback words:
        /// 0 = not selected/visible this frame; k &gt; 0 = GPU desired LOD level (k - 1).
        /// </summary>
        public bool ApplyFeedback(
            ReadOnlySpan<uint> gpuFeedback,
            int frameIndex,
            long budgetBytes,
            int evictionFrames,
            int maxLevelChangesPerFrame = DefaultMaxLevelChangesPerFrame)
        {
            ThrowIfDisposed();
            int assetCount = m_Assets.Count;
            if (assetCount == 0)
                return false;

            long clampedBudget = Math.Max(0L, budgetBytes);
            int clampedEvictionFrames = Math.Max(1, evictionFrames);
            int maxChanges = Math.Max(1, maxLevelChangesPerFrame);
            int feedbackLen = Math.Min(assetCount, gpuFeedback.Length);

            // 1. Update observed GPU demand & LRU timestamps.
            for (int i = 0; i < assetCount; i++)
            {
                AssetResidencyState state = m_Assets[i];
                uint rawWord = i < feedbackLen ? gpuFeedback[i] : 0u;
                if (rawWord > 0u)
                {
                    int desiredLevel = Mathf.Clamp((int)rawWord - 1, 0, state.TotalLevelCount - 1);
                    state.LastRequestedLevel = desiredLevel;
                    state.LastVisibleFrame = frameIndex;
                    if (desiredLevel + 1 >= state.ResidentLevelCount)
                        state.LastDemandAboveCurrentFrame = frameIndex;
                }
                else
                {
                    state.LastRequestedLevel = -1;
                }
                m_Assets[i] = state;
            }

            bool changed = false;
            int changesApplied = 0;

            // 2. Proactively evict cold or over-budget fine levels (never evict root LOD 0).
            while (TotalResidentBytes > clampedBudget && changesApplied < maxChanges)
            {
                int victimSlot = FindColdestEvictionVictim(frameIndex, preferExcessOverDemand: true);
                if (victimSlot < 0)
                    break;

                DemoteOneLevel(victimSlot);
                changed = true;
                changesApplied++;
            }

            // 3. Promote visible assets whose GPU feedback requested finer LOD levels.
            m_ScratchCandidateSlots.Clear();
            for (int i = 0; i < assetCount; i++)
            {
                AssetResidencyState state = m_Assets[i];
                int desiredLevelCount = state.LastRequestedLevel >= 0
                    ? Mathf.Clamp(state.LastRequestedLevel + 1, 1, state.TotalLevelCount)
                    : 1;
                if (desiredLevelCount > state.ResidentLevelCount)
                    m_ScratchCandidateSlots.Add(i);
            }

            // Prioritize coarsest assets first (largest refinement deficit) without allocating closures.
            for (int p = 0; p < m_ScratchCandidateSlots.Count && changesApplied < maxChanges; p++)
            {
                int bestIndex = p;
                int bestScore = ComputePromotionPriority(m_ScratchCandidateSlots[p]);
                for (int q = p + 1; q < m_ScratchCandidateSlots.Count; q++)
                {
                    int score = ComputePromotionPriority(m_ScratchCandidateSlots[q]);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIndex = q;
                    }
                }
                if (bestIndex != p)
                {
                    int tmp = m_ScratchCandidateSlots[p];
                    m_ScratchCandidateSlots[p] = m_ScratchCandidateSlots[bestIndex];
                    m_ScratchCandidateSlots[bestIndex] = tmp;
                }

                int slot = m_ScratchCandidateSlots[p];
                AssetResidencyState state = m_Assets[slot];
                long nextLevelDelta = GetNextLevelByteDelta(in state);

                // Make room by evicting strictly colder/unused assets if needed to stay within budget.
                while (TotalResidentBytes + nextLevelDelta > clampedBudget && changesApplied < maxChanges)
                {
                    int victimSlot = FindColdestEvictionVictim(frameIndex, preferExcessOverDemand: true, excludeSlot: slot);
                    if (victimSlot < 0)
                        break;

                    // Do not evict an actively-needed asset at the same frame to thrash against this promotion.
                    AssetResidencyState victim = m_Assets[victimSlot];
                    int victimDesired = victim.LastRequestedLevel >= 0 ? victim.LastRequestedLevel + 1 : 1;
                    if (victim.LastVisibleFrame == frameIndex && victim.ResidentLevelCount <= victimDesired)
                        break;

                    DemoteOneLevel(victimSlot);
                    changed = true;
                    changesApplied++;
                }

                if (TotalResidentBytes + nextLevelDelta <= clampedBudget)
                {
                    PromoteOneLevel(slot);
                    changed = true;
                    changesApplied++;
                }
            }

            // 4. Gentle idle hysteresis eviction for assets unused for >= evictionFrames.
            for (int i = 0; i < assetCount && changesApplied < maxChanges; i++)
            {
                AssetResidencyState state = m_Assets[i];
                if (state.ResidentLevelCount <= 1)
                    continue;

                int desiredLevelCount = state.LastRequestedLevel >= 0
                    ? Mathf.Clamp(state.LastRequestedLevel + 1, 1, state.TotalLevelCount)
                    : 1;
                bool idlePastWindow = (frameIndex - state.LastVisibleFrame) >= clampedEvictionFrames;
                bool overProvisionedPastWindow = state.ResidentLevelCount > desiredLevelCount
                    && (frameIndex - state.LastDemandAboveCurrentFrame) >= clampedEvictionFrames;
                if (idlePastWindow || overProvisionedPastWindow)
                {
                    DemoteOneLevel(i);
                    changed = true;
                    changesApplied++;
                }
            }

            if (changed)
                IncrementResidencyRevision();

            return changed;
        }

        public void Reset()
        {
            m_Assets.Clear();
            m_AssetSlotById.Clear();
            m_ScratchCandidateSlots.Clear();
            TotalResidentBytes = 0L;
            TotalPotentialBytes = 0L;
            m_HasCompletedFeedback = false;
            m_PendingFeedbackCount = 0;
            IncrementResidencyRevision();
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            m_HasInFlightReadback = false;
            m_HasCompletedFeedback = false;
            m_FeedbackBuffer?.Dispose();
            m_FeedbackBuffer = null;
            if (m_ZeroUpload.IsCreated)
                m_ZeroUpload.Dispose();
            m_Assets.Clear();
            m_AssetSlotById.Clear();
            m_ScratchCandidateSlots.Clear();
            m_PendingFeedbackCopy = Array.Empty<uint>();
            TotalResidentBytes = 0L;
            TotalPotentialBytes = 0L;
        }

        private void OnReadbackComplete(AsyncGPUReadbackRequest request)
        {
            m_HasInFlightReadback = false;
            if (m_IsDisposed || request.hasError)
                return;

            NativeArray<uint> data = request.GetData<uint>();
            int count = data.Length;
            if (count <= 0)
                return;

            if (m_PendingFeedbackCopy.Length < count)
                m_PendingFeedbackCopy = new uint[count];
            NativeArray<uint>.Copy(data, 0, m_PendingFeedbackCopy, 0, count);
            m_PendingFeedbackCount = count;
            m_HasCompletedFeedback = true;
        }

        private int ComputePromotionPriority(int slot)
        {
            AssetResidencyState state = m_Assets[slot];
            int desired = state.LastRequestedLevel >= 0 ? state.LastRequestedLevel + 1 : 1;
            int deficit = desired - state.ResidentLevelCount;
            // Prioritize larger deficit and coarser resident levels (root LOD 0 gets promoted first).
            return (deficit * 64) + Math.Max(0, 32 - state.ResidentLevelCount);
        }

        private int FindColdestEvictionVictim(int frameIndex, bool preferExcessOverDemand, int excludeSlot = -1)
        {
            int bestSlot = -1;
            bool bestIsExcess = false;
            int bestAge = int.MinValue;
            int bestLevel = -1;

            for (int i = 0; i < m_Assets.Count; i++)
            {
                if (i == excludeSlot)
                    continue;

                AssetResidencyState state = m_Assets[i];
                if (state.ResidentLevelCount <= 1)
                    continue;

                int desired = state.LastRequestedLevel >= 0 ? state.LastRequestedLevel + 1 : 1;
                bool isExcess = state.ResidentLevelCount > desired;
                int age = frameIndex - state.LastVisibleFrame;

                if (bestSlot < 0)
                {
                    bestSlot = i;
                    bestIsExcess = isExcess;
                    bestAge = age;
                    bestLevel = state.ResidentLevelCount;
                    continue;
                }

                if (preferExcessOverDemand && isExcess != bestIsExcess)
                {
                    if (isExcess)
                    {
                        bestSlot = i;
                        bestIsExcess = true;
                        bestAge = age;
                        bestLevel = state.ResidentLevelCount;
                    }
                    continue;
                }

                if (age > bestAge || (age == bestAge && state.ResidentLevelCount > bestLevel))
                {
                    bestSlot = i;
                    bestIsExcess = isExcess;
                    bestAge = age;
                    bestLevel = state.ResidentLevelCount;
                }
            }

            return bestSlot;
        }

        private void PromoteOneLevel(int slot)
        {
            AssetResidencyState state = m_Assets[slot];
            if (state.ResidentLevelCount >= state.TotalLevelCount)
                return;

            TotalResidentBytes -= state.CurrentResidentBytes;
            state.ResidentLevelCount++;
            TotalResidentBytes += state.CurrentResidentBytes;
            m_Assets[slot] = state;
        }

        private void DemoteOneLevel(int slot)
        {
            AssetResidencyState state = m_Assets[slot];
            if (state.ResidentLevelCount <= 1)
                return;

            TotalResidentBytes -= state.CurrentResidentBytes;
            state.ResidentLevelCount--;
            TotalResidentBytes += state.CurrentResidentBytes;
            m_Assets[slot] = state;
        }

        private static long GetNextLevelByteDelta(in AssetResidencyState state)
        {
            if (state.CumulativeBytesByLevel == null || state.ResidentLevelCount >= state.TotalLevelCount)
                return 0L;

            long current = state.CurrentResidentBytes;
            long next = state.CumulativeBytesByLevel[state.ResidentLevelCount];
            return Math.Max(0L, next - current);
        }

        private void IncrementResidencyRevision()
        {
            ResidencyRevision = ResidencyRevision == uint.MaxValue ? 1u : ResidencyRevision + 1u;
        }

        internal static long[] ComputeCumulativeBytesByLevel(VividMeshletCollectionAsset collection, int totalLevels)
        {
            int levels = Math.Max(1, totalLevels);
            var levelBytes = new long[levels];
            if (collection == null)
                return levelBytes;

            VividMeshLODNodePacked[] nodes = collection.MeshLODNodes;
            VividMeshlet[] meshlets = collection.Meshlets;
            if (nodes == null || nodes.Length == 0 || meshlets == null)
                return levelBytes;

            long nodeStride = UnsafeUtility.SizeOf<VividMeshLODNodePacked>();
            long meshletStride = UnsafeUtility.SizeOf<VividMeshlet>() + UnsafeUtility.SizeOf<VividMeshletPositionQuant>();
            long vertexStride = UnsafeUtility.SizeOf<VividMeshletVertex>() + UnsafeUtility.SizeOf<uint2>();

            for (int n = 0; n < nodes.Length; n++)
            {
                VividMeshLODNodePacked node = nodes[n];
                int lvl = Mathf.Clamp((int)node.LevelIndex, 0, levels - 1);
                levelBytes[lvl] += nodeStride;

                int mStart = (int)node.MeshletStartIndex;
                int mEnd = Math.Min(meshlets.Length, mStart + (int)node.MeshletCount);
                for (int m = mStart; m < mEnd; m++)
                {
                    VividMeshlet meshlet = meshlets[m];
                    levelBytes[lvl] += meshletStride
                        + (long)meshlet.VertexCount * vertexStride
                        + (long)meshlet.TriangleCount * 3L;
                }
            }

            long running = 0L;
            for (int l = 0; l < levels; l++)
            {
                running += levelBytes[l];
                levelBytes[l] = running;
            }

            return levelBytes;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividGeometryStreamingManager));
        }
    }
}
