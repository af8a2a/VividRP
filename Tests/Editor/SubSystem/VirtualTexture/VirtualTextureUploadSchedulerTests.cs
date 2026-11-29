using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tests
{
    public sealed class VirtualTextureUploadSchedulerTests
    {
        private sealed class TestRuntimeProducer : IVTRuntimePageProducer
        {
            public string Name => nameof(TestRuntimeProducer);

            public void WritePage(in VirtualTextureSpaceDesc desc, in VTRequest request, Color32[] outputPixels)
            {
                for (int index = 0; index < outputPixels.Length; index++)
                {
                    outputPixels[index] = new Color32(
                        (byte)(32 + request.PageCoord.X * 32),
                        (byte)(64 + request.PageCoord.Y * 32),
                        (byte)(96 + request.PageCoord.Mip * 48),
                        255);
                }
            }
        }

        private sealed class StatusPageProducer :
            IVTPageProducer,
            IVTPrioritizedPageProducer,
            IVTPageRequestRetirement
        {
            internal StatusPageProducer(
                in VirtualTextureSpaceDesc desc,
                VTPageRequestStatus status,
                int producerPriority = 0)
            {
                VTProducerDesc baseDesc = VTProducerDesc.FromSpaceDesc(nameof(StatusPageProducer), desc);
                ProducerDesc = new VTProducerDesc(
                    baseDesc.Name,
                    baseDesc.TileSize,
                    baseDesc.BorderSize,
                    baseDesc.VirtualPageCountX,
                    baseDesc.VirtualPageCountY,
                    baseDesc.MipCount,
                    baseDesc.LayerCount,
                    baseDesc.Format,
                    baseDesc.SRGB,
                    baseDesc.FallbackColor,
                    producerPriority,
                    baseDesc.ContinuousUpdate,
                    baseDesc.PersistentLowestMip);
                Status = status;
            }

            public string Name => nameof(StatusPageProducer);

            public VTProducerDesc ProducerDesc { get; }

            internal VTPageRequestStatus Status { get; set; }

            internal int RequestCount { get; private set; }

            internal int ProduceCount { get; private set; }

            internal int GatherTaskCount { get; private set; }

            internal int CancelCount { get; private set; }

            internal int RetirementCount { get; private set; }

            internal int LastRetiredRequestCount { get; private set; } = -1;

            internal List<VirtualTexturePageCoord> RequestedCoords { get; } = new();

            internal List<VTRequestPriorityKey> RequestedPriorityKeys { get; } = new();

            public VTPageRequestStatus RequestPageData(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                VTRequestPriorityKey priorityKey = VTRequestPriorityKey.FromRequest(
                    request,
                    locked: false,
                    producerPriority: ProducerDesc.ProducerPriority);
                return RequestPageData(desc, request, priorityKey);
            }

            public VTPageRequestStatus RequestPageData(
                in VirtualTextureSpaceDesc desc,
                in VTRequest request,
                in VTRequestPriorityKey priorityKey)
            {
                RequestCount += 1;
                RequestedCoords.Add(request.PageCoord);
                RequestedPriorityKeys.Add(priorityKey);
                return Status;
            }

            public IVTPageUploadFinalizer ProducePageData(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                ProduceCount += 1;
                return new SolidColorFinalizer(request);
            }

            public void GatherTasks(List<IVTPageProducerTask> tasks)
            {
                GatherTaskCount += 1;
            }

            public void CancelRequest(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                CancelCount += 1;
            }

            public void RetireRequests(IReadOnlyList<VTRequest> liveRequests)
            {
                RetirementCount += 1;
                LastRetiredRequestCount = liveRequests?.Count ?? 0;
            }

            internal void ResetCounters()
            {
                RequestCount = 0;
                ProduceCount = 0;
                GatherTaskCount = 0;
                CancelCount = 0;
                RetirementCount = 0;
                LastRetiredRequestCount = -1;
                RequestedCoords.Clear();
                RequestedPriorityKeys.Clear();
            }
        }

        private sealed class SolidColorFinalizer : IVTPageFinalizer
        {
            private readonly VTRequest m_Request;

            internal SolidColorFinalizer(in VTRequest request)
            {
                m_Request = request;
            }

            public void FinalizeRender(CommandBuffer cmd)
            {
            }

            public void FinalizeUpload(Texture2DArray stagingTexture, int slice, Color32[] scratchPixels)
            {
                for (int index = 0; index < scratchPixels.Length; index++)
                {
                    scratchPixels[index] = new Color32(
                        (byte)(16 + m_Request.PageCoord.X * 32),
                        (byte)(32 + m_Request.PageCoord.Y * 32),
                        (byte)(48 + m_Request.PageCoord.Mip * 48),
                        255);
                }

                stagingTexture.SetPixels32(scratchPixels, slice, 0);
            }

            public void Dispose()
            {
            }
        }

        private sealed class RecordingCpuFinalizer : IVTPageFinalizer
        {
            internal int FinalizeRenderCount { get; private set; }

            internal int FinalizeUploadCount { get; private set; }

            internal bool IsDisposed { get; private set; }

            public void FinalizeRender(CommandBuffer cmd)
            {
                FinalizeRenderCount += 1;
            }

            public void FinalizeUpload(Texture2DArray stagingTexture, int slice, Color32[] scratchPixels)
            {
                FinalizeUploadCount += 1;
                for (int pixelIndex = 0; pixelIndex < scratchPixels.Length; pixelIndex++)
                    scratchPixels[pixelIndex] = new Color32(16, 32, 48, 255);
                stagingTexture.SetPixels32(scratchPixels, slice, 0);
            }

            public void Dispose()
            {
                IsDisposed = true;
            }
        }

        private sealed class RecordingGpuFinalizer : IVTGpuPageFinalizer
        {
            internal RecordingGpuFinalizer(int layerCount)
            {
                LayerCount = layerCount;
            }

            public int LayerCount { get; }

            internal int RecordCount { get; private set; }

            internal int BaseSlice { get; private set; } = -1;

            internal RenderTexture StagingTexture { get; private set; }

            internal bool IsDisposed { get; private set; }

            public void RecordGpuUpload(CommandBuffer cmd, RenderTexture stagingTexture, int baseSlice)
            {
                RecordCount += 1;
                BaseSlice = baseSlice;
                StagingTexture = stagingTexture;
            }

            public void Dispose()
            {
                IsDisposed = true;
            }
        }

        private sealed class RecordingFinalizerProducer : IVTPageProducer
        {
            private readonly System.Func<VirtualTexturePageCoord, bool> m_UseGpu;
            private readonly int m_GpuLayerCount;

            internal RecordingFinalizerProducer(
                in VirtualTextureSpaceDesc desc,
                System.Func<VirtualTexturePageCoord, bool> useGpu,
                int gpuLayerCount = 1)
            {
                ProducerDesc = VTProducerDesc.FromSpaceDesc(nameof(RecordingFinalizerProducer), desc);
                m_UseGpu = useGpu;
                m_GpuLayerCount = gpuLayerCount;
            }

            public string Name => nameof(RecordingFinalizerProducer);

            public VTProducerDesc ProducerDesc { get; }

            internal List<RecordingCpuFinalizer> CpuFinalizers { get; } = new();

            internal List<RecordingGpuFinalizer> GpuFinalizers { get; } = new();

            internal List<VirtualTexturePageCoord> ProducedCoords { get; } = new();

            public VTPageRequestStatus RequestPageData(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                return VTPageRequestStatus.Available;
            }

            public IVTPageUploadFinalizer ProducePageData(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                ProducedCoords.Add(request.PageCoord);
                if (m_UseGpu(request.PageCoord))
                {
                    var finalizer = new RecordingGpuFinalizer(m_GpuLayerCount);
                    GpuFinalizers.Add(finalizer);
                    return finalizer;
                }

                var cpuFinalizer = new RecordingCpuFinalizer();
                CpuFinalizers.Add(cpuFinalizer);
                return cpuFinalizer;
            }

            public void GatherTasks(List<IVTPageProducerTask> tasks)
            {
            }

            public void CancelRequest(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
            }

            internal void ResetRecords()
            {
                CpuFinalizers.Clear();
                GpuFinalizers.Clear();
                ProducedCoords.Clear();
            }
        }

        private sealed class ManualFenceHandle : IVTUploadFenceHandle
        {
            public bool IsPassed { get; set; }
        }

        private sealed class ManualFenceFactory : IVTUploadFenceFactory
        {
            public readonly List<ManualFenceHandle> Handles = new();

            public IVTUploadFenceHandle Create(CommandBuffer cmd)
            {
                var handle = new ManualFenceHandle();
                Handles.Add(handle);
                return handle;
            }
        }

        private ManualFenceFactory m_FenceFactory;

        [SetUp]
        public void SetUp()
        {
            m_FenceFactory = new ManualFenceFactory();
            VirtualTextureSystem.SetUploadFenceFactoryForTesting(m_FenceFactory);
        }

        [TearDown]
        public void TearDown()
        {
            VirtualTextureSystem.SetUploadFenceFactoryForTesting(null);
            VirtualTextureSystem.Deinitialize();
            m_FenceFactory = null;
        }

        [Test]
        public void Uploads_CommitOnlyAfterFencePasses()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(CreateDesc("FenceCommit"), new TestRuntimeProducer());

            IssueFeedback(spaceId, new VirtualTexturePageCoord(0, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                out VirtualTexturePageTableEntry pendingEntry), Is.True);
            Assert.That(pendingEntry.PendingUpload, Is.True);
            Assert.That(pendingEntry.Resident, Is.False);

            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));

            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(0));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                out VirtualTexturePageTableEntry residentEntry), Is.True);
            Assert.That(residentEntry.Resident, Is.True);
            Assert.That(residentEntry.PendingUpload, Is.False);
        }

        [Test]
        public void FlushRegion_CancelsOnlyUploadsInsideReleasedRegion()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("RegionCancel", maxUploadsPerFrame: 2);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, new TestRuntimeProducer());
            var releasedCoord = new VirtualTexturePageCoord(0, 0, 0);
            var retainedCoord = new VirtualTexturePageCoord(1, 0, 0);

            IssueFeedback(spaceId, releasedCoord, retainedCoord);

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));

            Assert.That(
                VirtualTextureSystem.FlushRegion(spaceId, 0, new RectInt(0, 0, 1, 1)),
                Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));

            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.Zero);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                releasedCoord,
                out VirtualTexturePageTableEntry releasedEntry), Is.True);
            Assert.That(releasedEntry.Resident, Is.False);
            Assert.That(releasedEntry.PendingUpload, Is.False);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                retainedCoord,
                out VirtualTexturePageTableEntry retainedEntry), Is.True);
            Assert.That(retainedEntry.Resident, Is.True);
            Assert.That(retainedEntry.PendingUpload, Is.False);
        }

        [Test]
        public void Uploads_StallCleanly_WhenBothBatchesAreInFlight()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(CreateDesc("DoubleBuffer"), new TestRuntimeProducer());

            IssueFeedback(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            IssueFeedback(spaceId, new VirtualTexturePageCoord(1, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));

            IssueFeedback(spaceId, new VirtualTexturePageCoord(2, 0, 0));
            UpdateOnce();

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(3));
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out IReadOnlyList<VirtualTextureUploadRequest> requests), Is.True);
            Assert.That(requests, Has.Count.EqualTo(3));
        }

        [Test]
        public void Uploads_DoNotRescheduleInFlightPage_WhenPendingPriorityIncreases()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(CreateDesc("PriorityUpdate"), new TestRuntimeProducer());
            var pageCoord = new VirtualTexturePageCoord(0, 0, 0);

            IssueFeedback(spaceId, pageCoord);

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out IReadOnlyList<VirtualTextureUploadRequest> initialRequests), Is.True);
            Assert.That(initialRequests, Has.Count.EqualTo(1));
            Assert.That(initialRequests[0].Priority, Is.EqualTo(1));

            IssueFeedback(spaceId, pageCoord, pageCoord);

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out IReadOnlyList<VirtualTextureUploadRequest> updatedRequests), Is.True);
            Assert.That(updatedRequests, Has.Count.EqualTo(1));
            Assert.That(updatedRequests[0].PageCoord, Is.EqualTo(pageCoord));
            Assert.That(updatedRequests[0].PhysicalPageId, Is.EqualTo(initialRequests[0].PhysicalPageId));
            Assert.That(updatedRequests[0].Generation, Is.EqualTo(initialRequests[0].Generation));
            Assert.That(updatedRequests[0].Priority, Is.EqualTo(2));

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.InFlightUploadBatchCount, Is.EqualTo(1));
            Assert.That(stats.DuplicateUploadCount, Is.EqualTo(1));
            Assert.That(stats.SkippedUploadCount, Is.EqualTo(1));
        }

        [Test]
        public void UploadOrder_ReusesCachedSortUntilPendingRevisionChanges()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "PendingOrderCache",
                maxUploadsPerFrame: 2);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Pending);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            var firstCoord = new VirtualTexturePageCoord(0, 0, 0);
            var secondCoord = new VirtualTexturePageCoord(1, 0, 0);

            IssueFeedback(spaceId, firstCoord, secondCoord);

            uint initialRevision = VirtualTextureSystem.GetPendingRequestRevisionForTesting(spaceId);
            int initialBuildCount = VirtualTextureSystem.GetPendingOrderCacheBuildCountForTesting(spaceId);
            int initialHitCount = VirtualTextureSystem.GetPendingOrderCacheHitCountForTesting(spaceId);
            Assert.That(initialRevision, Is.GreaterThan(0u));
            Assert.That(initialBuildCount, Is.EqualTo(1));

            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetPendingRequestRevisionForTesting(spaceId), Is.EqualTo(initialRevision));
            Assert.That(VirtualTextureSystem.GetPendingOrderCacheBuildCountForTesting(spaceId), Is.EqualTo(initialBuildCount));
            Assert.That(VirtualTextureSystem.GetPendingOrderCacheHitCountForTesting(spaceId), Is.EqualTo(initialHitCount + 1));

            IssueFeedback(spaceId, firstCoord, firstCoord);

            Assert.That(VirtualTextureSystem.GetPendingRequestRevisionForTesting(spaceId), Is.GreaterThan(initialRevision));
            Assert.That(VirtualTextureSystem.GetPendingOrderCacheBuildCountForTesting(spaceId), Is.EqualTo(initialBuildCount + 1));
        }

        [Test]
        public void UploadSpaceOrder_SkipsSortUntilPendingWorkExists()
        {
            VirtualTextureSpaceDesc firstDesc = CreateDesc("IdleUploadSpaceA");
            VirtualTextureSpaceDesc secondDesc = CreateDesc("IdleUploadSpaceB");
            var firstProducer = new StatusPageProducer(firstDesc, VTPageRequestStatus.Pending);
            var secondProducer = new StatusPageProducer(secondDesc, VTPageRequestStatus.Pending);
            int firstSpaceId = VirtualTextureSystem.RegisterAddressSpace(firstDesc, firstProducer);
            VirtualTextureSystem.RegisterAddressSpace(secondDesc, secondProducer);
            int initialSortCount = VirtualTextureSystem.GetUploadSpaceSortCountForTesting();

            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetUploadSpaceSortCountForTesting(), Is.EqualTo(initialSortCount));

            IssueFeedback(firstSpaceId, new VirtualTexturePageCoord(0, 0, 0));

            Assert.That(VirtualTextureSystem.GetUploadSpaceSortCountForTesting(), Is.EqualTo(initialSortCount + 1));
        }

        [Test]
        public void ProducerRetirement_RunsOnlyWhenLiveRequestRemovalRevisionChanges()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("RevisionGatedRetirement");
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Pending);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            var coord = new VirtualTexturePageCoord(0, 0, 0);
            producer.ResetCounters();

            UpdateOnce();

            Assert.That(producer.RetirementCount, Is.EqualTo(1));
            Assert.That(producer.LastRetiredRequestCount, Is.Zero);

            UpdateOnce();

            Assert.That(producer.RetirementCount, Is.EqualTo(1));

            // Adding a new pending request cannot retire existing producer tasks.
            IssueFeedback(spaceId, coord);

            Assert.That(producer.RetirementCount, Is.EqualTo(1));

            UpdateOnce();

            Assert.That(producer.RetirementCount, Is.EqualTo(1));

            // Priority bumps on an existing pending request also cannot retire tasks.
            IssueFeedback(spaceId, coord, coord);

            Assert.That(producer.RetirementCount, Is.EqualTo(1));

            UpdateOnce();

            Assert.That(producer.RetirementCount, Is.EqualTo(1));

            producer.Status = VTPageRequestStatus.Invalid;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.Zero);
            Assert.That(producer.RetirementCount, Is.EqualTo(1));
            int sortCountAfterPendingRemoval = VirtualTextureSystem.GetUploadSpaceSortCountForTesting();

            // Pending removal increments the retirement revision so producer tasks are retired once.
            UpdateOnce();

            Assert.That(producer.RetirementCount, Is.EqualTo(2));
            Assert.That(producer.LastRetiredRequestCount, Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetUploadSpaceSortCountForTesting(),
                Is.EqualTo(sortCountAfterPendingRemoval));

            UpdateOnce();

            Assert.That(producer.RetirementCount, Is.EqualTo(2));
            Assert.That(
                VirtualTextureSystem.GetUploadSpaceSortCountForTesting(),
                Is.EqualTo(sortCountAfterPendingRemoval));
        }

        [Test]
        public void UploadOrder_SchedulesHigherMipWeightedHitCountFirst()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "MipWeightedUploadOrder",
                maxUploadsPerFrame: 1);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();
            var fineCoord = new VirtualTexturePageCoord(0, 0, 0);
            var coarseCoord = new VirtualTexturePageCoord(0, 0, 1);

            IssueFeedback(spaceId, fineCoord, fineCoord, fineCoord, coarseCoord);

            Assert.That(producer.RequestedCoords, Has.Count.EqualTo(1));
            Assert.That(producer.RequestedCoords[0], Is.EqualTo(fineCoord));
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                spaceId,
                out IReadOnlyList<VirtualTextureUploadRequest> pendingRequests), Is.True);
            Assert.That(pendingRequests, Has.Count.EqualTo(1));
            Assert.That(pendingRequests[0].PageCoord, Is.EqualTo(fineCoord));
        }

        [TestCase(typeof(VTUploadScheduler), "QueuedUpload", "s_QueuedUploadComparison")]
        [TestCase(typeof(VTPageTableSpace), "PendingUploadSortEntry", "s_PendingUploadComparison")]
        [TestCase(typeof(VirtualTextureSystem), "ResidencyPriorityCandidate", "s_ResidencyPriorityCandidateComparison")]
        [TestCase(typeof(VirtualTextureSystem), "PrefetchPriorityCandidate", "s_PrefetchPriorityCandidateComparison")]
        public void UploadSort_DoesNotAllocate(System.Type schedulerType, string entryTypeName, string comparisonField)
        {
            var uploadType = schedulerType.GetNestedType(entryTypeName, System.Reflection.BindingFlags.NonPublic);
            var listType = typeof(List<>).MakeGenericType(uploadType);
            var uploads = (System.Collections.IList)System.Activator.CreateInstance(listType);
            for (int index = 0; index < 32; index++)
                uploads.Add(System.Activator.CreateInstance(uploadType));
            object comparison = schedulerType.GetField(comparisonField,
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            var sort = System.Linq.Expressions.Expression.Lambda<System.Action>(
                System.Linq.Expressions.Expression.Call(
                    System.Linq.Expressions.Expression.Constant(uploads, listType),
                    listType.GetMethod("Sort", new[] { comparison.GetType() }),
                    System.Linq.Expressions.Expression.Constant(comparison))).Compile();
            sort();

            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 256; iteration++)
                sort();
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void PendingUploadCandidateSort_DoesNotAllocate()
        {
            var comparison = (System.Comparison<VTPendingUploadCandidate>)typeof(VirtualTextureSystem)
                .GetField("s_PendingUploadCandidateComparison",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).GetValue(null);
            var candidates = new List<VTPendingUploadCandidate>(32);
            for (int index = 0; index < 32; index++)
                candidates.Add(new VTPendingUploadCandidate(null, default, false, 31 - index));
            candidates.Sort(comparison);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 256; iteration++)
                candidates.Sort(comparison);
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void CopyPendingPageTableUpdates_SortsSparseIndicesWithoutAllocating()
        {
            using var updater = new VTPageTableUpdater("SparseAllocationTest", 64);
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var indices = (List<int>)typeof(VTPageTableUpdater).GetField("m_UploadIndices", flags).GetValue(updater);
            indices.AddRange(new[] { 31, 5, 19 });
            typeof(VTPageTableUpdater).GetField("m_PageTableDirty", flags).SetValue(updater, true);
            var updates = new VTPageTableScatterUpdate[5];
            updater.CopyPendingUpdates(updates, 1, out _, out _);
            indices.Reverse();
            updater.CopyPendingUpdates(updates, 1, out _, out _);
            bool correct = true;
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 256; iteration++)
            {
                indices.Reverse();
                correct &= updater.CopyPendingUpdates(updates, 1, out _, out bool fullUpload) == 3;
                correct &= !fullUpload && updates[1].DestinationIndex == 5
                    && updates[2].DestinationIndex == 19 && updates[3].DestinationIndex == 31;
            }
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(correct, Is.True);
            Assert.That(allocated, Is.Zero);
        }

        [TestCase("MarkUploadDirty", "m_UploadIndices", "m_UploadMask")]
        [TestCase("MarkRecomputeDirty", "m_RecomputeIndices", "m_RecomputeMask")]
        public void PageTableDirtyIndices_FirstFullBurstAndReuseDoNotAllocate(
            string methodName, string indicesName, string maskName)
        {
            const int pageCount = 257;
            using var updater = new VTPageTableUpdater("DirtyIndicesAllocationTest", pageCount);
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var markDirty = (System.Action<int>)System.Delegate.CreateDelegate(
                typeof(System.Action<int>), updater, typeof(VTPageTableUpdater).GetMethod(methodName, flags));
            var indices = (List<int>)typeof(VTPageTableUpdater).GetField(indicesName, flags).GetValue(updater);
            var mask = (bool[])typeof(VTPageTableUpdater).GetField(maskName, flags).GetValue(updater);

            // Warm the method without warming capacity to the size of the measured burst.
            markDirty(0);
            markDirty(0);
            indices.Clear();
            System.Array.Clear(mask, 0, mask.Length);
            bool correct = true;
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 32; iteration++)
            {
                for (int index = pageCount - 1; index >= 0; index--)
                {
                    markDirty(index);
                    markDirty(index);
                }
                correct &= indices.Count == pageCount;
                for (int index = 0; index < pageCount; index++)
                    correct &= indices[index] == pageCount - 1 - index && mask[index];
                indices.Clear();
                System.Array.Clear(mask, 0, mask.Length);
            }
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(correct, Is.True);
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void EncodedStaging_PreparesBothBatchesAndReusesTexturesAfterCapacityGrowth()
        {
            using var scheduler = new VTUploadScheduler();
            var desc = CreateDesc("PreparedEncoded", maxUploadsPerFrame: 1);
            scheduler.PrepareEncodedUploads(desc);
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var pools = (System.Collections.IDictionary)typeof(VTUploadScheduler)
                .GetField("m_Pools", flags).GetValue(scheduler);
            object pool = null;
            foreach (System.Collections.DictionaryEntry pair in pools)
                pool = pair.Value;
            var batches = (System.Collections.IList)pool.GetType().GetField("m_Batches", flags).GetValue(pool);
            bool usesGpuBufferUpload = VTRuntimeBlockCompressor.IsGpuBufferUploadSupported(
                VTPhysicalPoolDesc.ResolveStorageFormat(desc.GraphicsFormat));
            var oldTextures = new Texture[batches.Count];
            for (int index = 0; index < batches.Count; index++)
            {
                if (usesGpuBufferUpload)
                {
                    var textures = (RenderTexture[])batches[index].GetType()
                        .GetField("m_EncodedGpuStagingTextures", flags).GetValue(batches[index]);
                    var buffers = (GraphicsBuffer[])batches[index].GetType()
                        .GetField("m_EncodedUploadBuffers", flags).GetValue(batches[index]);
                    Assert.That(textures[0], Is.Not.Null);
                    Assert.That(buffers[0], Is.Not.Null);
                    oldTextures[index] = textures[0];
                }
                else
                {
                    var textures = (Texture2DArray[])batches[index].GetType()
                        .GetField("m_EncodedStagingTextures", flags).GetValue(batches[index]);
                    Assert.That(textures[0], Is.Not.Null);
                    oldTextures[index] = textures[0];
                }
            }

            desc = CreateDesc("PreparedEncoded", maxUploadsPerFrame: 4);
            scheduler.PrepareEncodedUploads(desc);
            Assert.That(batches.Count, Is.EqualTo(2));
            for (int index = 0; index < batches.Count; index++)
            {
                if (usesGpuBufferUpload)
                {
                    var textures = (RenderTexture[])batches[index].GetType()
                        .GetField("m_EncodedGpuStagingTextures", flags).GetValue(batches[index]);
                    RenderTexture expected = textures[0];
                    Assert.That(expected, Is.Not.Null);
                    Assert.That(expected, Is.Not.SameAs(oldTextures[index]));
                    Assert.That(expected.volumeDepth, Is.EqualTo(4));
                    var getTexture = (System.Func<int, RenderTexture>)batches[index].GetType()
                        .GetMethod("GetEncodedGpuStagingTexture", flags)
                        .CreateDelegate(typeof(System.Func<int, RenderTexture>), batches[index]);
                    getTexture(0);
                    bool reused = true;
                    long before = System.GC.GetAllocatedBytesForCurrentThread();
                    for (int iteration = 0; iteration < 256; iteration++)
                        reused &= ReferenceEquals(getTexture(0), expected);
                    long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                    Assert.That(reused, Is.True);
                    Assert.That(allocated, Is.Zero);
                }
                else
                {
                    var textures = (Texture2DArray[])batches[index].GetType()
                        .GetField("m_EncodedStagingTextures", flags).GetValue(batches[index]);
                    Texture2DArray expected = textures[0];
                    Assert.That(expected, Is.Not.Null);
                    Assert.That(expected, Is.Not.SameAs(oldTextures[index]));
                    Assert.That(expected.depth, Is.EqualTo(4));
                    var getTexture = (System.Func<int, Texture2DArray>)batches[index].GetType()
                        .GetMethod("GetEncodedStagingTexture", flags)
                        .CreateDelegate(typeof(System.Func<int, Texture2DArray>), batches[index]);
                    getTexture(0);
                    bool reused = true;
                    long before = System.GC.GetAllocatedBytesForCurrentThread();
                    for (int iteration = 0; iteration < 256; iteration++)
                        reused &= ReferenceEquals(getTexture(0), expected);
                    long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                    Assert.That(reused, Is.True);
                    Assert.That(allocated, Is.Zero);
                }
            }
        }

        [Test]
        public void UploadPoolLayout_CacheMatchesOriginalKeysAcrossLayoutChanges()
        {
            using var scheduler = new VTUploadScheduler();
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var keyType = typeof(VTUploadScheduler).GetNestedType(
                "UploadPoolKey", System.Reflection.BindingFlags.NonPublic);
            var constructor = keyType.GetConstructors(flags)[0];
            var getKey = typeof(VTUploadScheduler).GetMethod("GetUploadPoolKey", flags);
            var descriptors = new List<VirtualTextureSpaceDesc>();
            // Each change affects either layout compatibility or only unrelated space settings.
            for (int variant = 0; variant < 8; variant++)
            {
                var layers = new[]
                {
                    new VTLayerDesc(VTLayerSemantic.BaseColor, GraphicsFormat.R8G8B8A8_UNorm,
                        variant == 1, new Color32(0, 0, 0, 255)),
                    new VTLayerDesc(variant == 2 ? VTLayerSemantic.Mask : VTLayerSemantic.Normal,
                        variant == 3 ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm,
                        false, new Color32((byte)variant, 0, 0, 255), variant == 4 ? 1 : 0),
                };
                if (variant == 5)
                    System.Array.Reverse(layers);
                var stack = new VTStackDesc(variant == 6 ? 8 : 4, 0, variant == 7 ? 8 : 4,
                    layers, 2, 16);
                descriptors.Add(new VirtualTextureSpaceDesc("Layout" + variant, 4, 4, 3, stack));
            }

            var cached = new object[descriptors.Count];
            var expected = new object[descriptors.Count];
            for (int index = 0; index < descriptors.Count; index++)
            {
                object[] args = { descriptors[index] };
                expected[index] = constructor.Invoke(args);
                cached[index] = getKey.Invoke(scheduler, args);
                Assert.That(cached[index], Is.EqualTo(expected[index]));
            }
            for (int left = 0; left < descriptors.Count; left++)
                for (int right = 0; right < descriptors.Count; right++)
                    Assert.That(cached[left].Equals(cached[right]),
                        Is.EqualTo(expected[left].Equals(expected[right])));

            var keys = (System.Collections.ICollection)typeof(VTUploadScheduler)
                .GetField("m_PoolKeys", flags).GetValue(scheduler);
            Assert.That(keys.Count, Is.EqualTo(7));
        }

        [Test]
        public void UploadPoolLayout_StableReservations_DoNotAllocate()
        {
            using var scheduler = new VTUploadScheduler();
            VirtualTextureSpaceDesc desc = CreateDesc("CachedUploadLayout");
            Assert.That(scheduler.TryReserveUpload(desc.SpaceName, desc), Is.True);
            scheduler.ReleaseUploadReservation(desc);

            bool reserved = true;
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int iteration = 0; iteration < 256; iteration++)
            {
                reserved &= scheduler.TryReserveUpload(desc.SpaceName, desc);
                scheduler.ReleaseUploadReservation(desc);
            }
            long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(reserved, Is.True);
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void Uploads_RespectFrameMemoryBudget_AndKeepPageTablePending()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("MemoryBudget");
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, new TestRuntimeProducer());
            var pageCoord = new VirtualTexturePageCoord(0, 0, 0);

            VirtualTextureSystem.SetUploadMemoryBudgetForTesting(1);
            IssueFeedback(spaceId, pageCoord);

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(0));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry pendingEntry), Is.True);
            Assert.That(pendingEntry.PendingUpload, Is.True);
            Assert.That(pendingEntry.Resident, Is.False);
            Assert.That(pendingEntry.Fallback, Is.True);

            VirtualTextureStats budgetStats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(budgetStats.SkippedUploadCount, Is.EqualTo(1));

            VirtualTextureSystem.SetUploadMemoryBudgetForTesting(int.MaxValue);
            UpdateOnce();

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(0));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry residentEntry), Is.True);
            Assert.That(residentEntry.Resident, Is.True);
            Assert.That(residentEntry.PendingUpload, Is.False);
        }

        [TestCase(false, TestName = "Uploads_ShareGlobalPageBudgetAcrossCameraUpdatesInSameFrame")]
        [TestCase(true, TestName = "Uploads_ShareGlobalByteBudgetAcrossCameraUpdatesInSameFrame")]
        public void Uploads_ShareGlobalBudgetAcrossCameraUpdatesInSameFrame(bool useByteBudget)
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                useByteBudget ? "MultiCameraByteBudget" : "MultiCameraPageBudget",
                maxUploadsPerFrame: 2,
                cachePageCount: 4);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();

            RunWithTwoCameras("VTBudgetCamera", (firstCamera, secondCamera, commandBuffer) =>
            {
                int uploadByteSize = desc.PhysicalPageSize * desc.PhysicalPageSize * 4;
                VirtualTextureSystem.SetUploadPageBudgetForTesting(useByteBudget ? 2 : 1);
                VirtualTextureSystem.SetUploadMemoryBudgetForTesting(
                    useByteBudget ? uploadByteSize : int.MaxValue);

                var firstCoord = new VirtualTexturePageCoord(0, 0, 0);
                var secondCoord = new VirtualTexturePageCoord(3, 3, 0);
                IssueFeedback(firstCamera, 73, commandBuffer, spaceId, firstCoord);

                Assert.That(producer.ProduceCount, Is.EqualTo(1));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));

                IssueFeedback(secondCamera, 73, commandBuffer, spaceId, secondCoord);

                Assert.That(producer.ProduceCount, Is.EqualTo(1));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
                Assert.That(
                    VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId),
                    Is.EqualTo(2));

                m_FenceFactory.Handles[0].IsPassed = true;
                IssueFeedback(secondCamera, 74, commandBuffer, spaceId, secondCoord);

                Assert.That(producer.ProduceCount, Is.EqualTo(2));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void Uploads_SharePerSpacePageBudgetAcrossCameraUpdatesInSameFrame()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "MultiCameraSpaceBudget",
                maxUploadsPerFrame: 1,
                cachePageCount: 4);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();

            RunWithTwoCameras("VTSpaceBudgetCamera", (firstCamera, secondCamera, commandBuffer) =>
            {
                VirtualTextureSystem.SetUploadPageBudgetForTesting(2);
                VirtualTextureSystem.SetUploadMemoryBudgetForTesting(int.MaxValue);

                IssueFeedback(
                    firstCamera,
                    73,
                    commandBuffer,
                    spaceId,
                    new VirtualTexturePageCoord(0, 0, 0));
                IssueFeedback(
                    secondCamera,
                    73,
                    commandBuffer,
                    spaceId,
                    new VirtualTexturePageCoord(3, 3, 0));

                Assert.That(producer.ProduceCount, Is.EqualTo(1));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
                Assert.That(
                    VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId),
                    Is.EqualTo(1));
            });
        }

        [Test]
        public void Uploads_UseRemainingGlobalBudgetAcrossCameraUpdatesInSameFrame()
        {
            VirtualTextureSpaceDesc firstDesc = CreateDesc(
                "MultiCameraRemainingBudgetA",
                maxUploadsPerFrame: 1,
                cachePageCount: 4);
            VirtualTextureSpaceDesc secondDesc = CreateDesc(
                "MultiCameraRemainingBudgetB",
                maxUploadsPerFrame: 1,
                cachePageCount: 4);
            var firstProducer = new StatusPageProducer(firstDesc, VTPageRequestStatus.Available);
            var secondProducer = new StatusPageProducer(secondDesc, VTPageRequestStatus.Available);
            int firstSpaceId = VirtualTextureSystem.RegisterAddressSpace(firstDesc, firstProducer);
            int secondSpaceId = VirtualTextureSystem.RegisterAddressSpace(secondDesc, secondProducer);
            firstProducer.ResetCounters();
            secondProducer.ResetCounters();

            RunWithTwoCameras("VTRemainingBudgetCamera", (firstCamera, secondCamera, commandBuffer) =>
            {
                VirtualTextureSystem.SetUploadPageBudgetForTesting(2);
                VirtualTextureSystem.SetUploadMemoryBudgetForTesting(int.MaxValue);

                IssueFeedback(
                    firstCamera,
                    73,
                    commandBuffer,
                    firstSpaceId,
                    new VirtualTexturePageCoord(0, 0, 0));
                IssueFeedback(
                    secondCamera,
                    73,
                    commandBuffer,
                    secondSpaceId,
                    new VirtualTexturePageCoord(0, 0, 0));

                Assert.That(firstProducer.ProduceCount, Is.EqualTo(1));
                Assert.That(secondProducer.ProduceCount, Is.EqualTo(1));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void Uploads_SharePerSpaceScheduleBudgetAcrossCameraUpdatesInSameFrame()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "MultiCameraSpaceScheduleBudget",
                maxUploadsPerFrame: 1,
                cachePageCount: 4);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();

            VirtualTextureSystem.SetUploadMemoryBudgetForTesting(1);
            IssueFeedback(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            IssueFeedback(spaceId, new VirtualTexturePageCoord(3, 3, 0));

            Assert.That(producer.ProduceCount, Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId),
                Is.EqualTo(2));

            RunWithTwoCameras("VTSpaceScheduleBudgetCamera", (firstCamera, secondCamera, commandBuffer) =>
            {
                VirtualTextureSystem.SetUploadPageBudgetForTesting(2);
                VirtualTextureSystem.SetUploadMemoryBudgetForTesting(int.MaxValue);

                IssueFeedback(firstCamera, 73, commandBuffer, spaceId);

                Assert.That(producer.ProduceCount, Is.EqualTo(1));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));

                IssueFeedback(secondCamera, 73, commandBuffer, spaceId);

                Assert.That(producer.ProduceCount, Is.EqualTo(1));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));

                m_FenceFactory.Handles[0].IsPassed = true;
                IssueFeedback(secondCamera, 74, commandBuffer, spaceId);

                Assert.That(producer.ProduceCount, Is.EqualTo(2));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void Uploads_AccountForEachPhysicalGroupStorageFormat()
        {
            VirtualTextureSpaceDesc desc = CreateLayeredUploadDesc("FormatAwareMemoryBudget");
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, new TestRuntimeProducer());
            var pageCoord = new VirtualTexturePageCoord(0, 0, 0);
            int physicalPixelCount = desc.PhysicalPageSize * desc.PhysicalPageSize;
            int legacyRgbaOnlyByteSize = physicalPixelCount * 4 * desc.StackDesc.LayerCount;
            int formatAwareByteSize = physicalPixelCount * (4 + 8);

            VirtualTextureSystem.SetUploadMemoryBudgetForTesting(legacyRgbaOnlyByteSize);
            IssueFeedback(spaceId, pageCoord);

            Assert.That(m_FenceFactory.Handles, Is.Empty);
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));

            VirtualTextureSystem.SetUploadMemoryBudgetForTesting(formatAwareByteSize);
            UpdateOnce();

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
        }

        [Test]
        public void Residency_UsesGlobalAllocationBudgetAcrossSpaces_AndKeepsHighestPriorityRequest()
        {
            VirtualTextureSpaceDesc lowDesc = CreateDesc("GlobalResidencyLow");
            VirtualTextureSpaceDesc highDesc = CreateDesc("GlobalResidencyHigh");
            var lowProducer = new StatusPageProducer(lowDesc, VTPageRequestStatus.Pending);
            var highProducer = new StatusPageProducer(highDesc, VTPageRequestStatus.Pending);
            int lowSpaceId = VirtualTextureSystem.RegisterAddressSpace(lowDesc, lowProducer);
            int highSpaceId = VirtualTextureSystem.RegisterAddressSpace(highDesc, highProducer);
            var lowCoord = new VirtualTexturePageCoord(0, 0, 0);
            var highCoord = new VirtualTexturePageCoord(1, 0, 0);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.SetResidencyAllocationBudgetForTesting(1);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.SceneView,
                    VirtualTextureFeedbackProcessor.EncodeKey(lowSpaceId, lowCoord));
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(highSpaceId, highCoord),
                    VirtualTextureFeedbackProcessor.EncodeKey(highSpaceId, highCoord));

                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(highSpaceId), Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(lowSpaceId), Is.EqualTo(0));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Residency_CanAllocateMorePagesThanTheUploadBudget()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "IndependentResidencyBudget",
                maxUploadsPerFrame: 1,
                cachePageCount: 4,
                maxResidencyAllocationsPerFrame: 2);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();

            VirtualTextureSystem.ConfigureBudgets(
                maxResidencyAllocationsPerFrame: 2,
                maxPrefetchAllocationsPerFrame: 0,
                maxPageUploadsPerFrame: 1,
                maxUploadBytesPerFrame: int.MaxValue);
            IssueFeedback(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0));

            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(producer.ProduceCount, Is.EqualTo(1));
            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
        }

        [Test]
        public void Uploads_CanDrainMorePendingPagesThanTheResidencyBudget()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "IndependentUploadBudget",
                maxUploadsPerFrame: 2,
                cachePageCount: 4,
                maxResidencyAllocationsPerFrame: 2);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Pending);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();

            VirtualTextureSystem.ConfigureBudgets(
                maxResidencyAllocationsPerFrame: 2,
                maxPrefetchAllocationsPerFrame: 0,
                maxPageUploadsPerFrame: 2,
                maxUploadBytesPerFrame: int.MaxValue);
            IssueFeedback(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0));

            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(producer.ProduceCount, Is.Zero);
            Assert.That(m_FenceFactory.Handles, Is.Empty);

            producer.Status = VTPageRequestStatus.Available;
            producer.ResetCounters();
            VirtualTextureSystem.ConfigureBudgets(
                maxResidencyAllocationsPerFrame: 1,
                maxPrefetchAllocationsPerFrame: 0,
                maxPageUploadsPerFrame: 2,
                maxUploadBytesPerFrame: int.MaxValue);
            UpdateOnce();

            Assert.That(producer.ProduceCount, Is.EqualTo(2));
            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
        }

        [Test]
        public void Uploads_MergeCandidatesAcrossSpaces_BeforeApplyingGlobalBackpressure()
        {
            VirtualTextureSpaceDesc lowDesc = CreateDesc("GlobalUploadLow");
            VirtualTextureSpaceDesc highDesc = CreateDesc("GlobalUploadHigh");
            var lowProducer = new StatusPageProducer(lowDesc, VTPageRequestStatus.Pending);
            var highProducer = new StatusPageProducer(highDesc, VTPageRequestStatus.Pending);
            int lowSpaceId = VirtualTextureSystem.RegisterAddressSpace(lowDesc, lowProducer);
            int highSpaceId = VirtualTextureSystem.RegisterAddressSpace(highDesc, highProducer);
            var lowCoord = new VirtualTexturePageCoord(0, 0, 0);
            var highCoord = new VirtualTexturePageCoord(1, 0, 0);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.SetUploadPageBudgetForTesting(2);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.SceneView,
                    VirtualTextureFeedbackProcessor.EncodeKey(lowSpaceId, lowCoord));
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(highSpaceId, highCoord),
                    VirtualTextureFeedbackProcessor.EncodeKey(highSpaceId, highCoord),
                    VirtualTextureFeedbackProcessor.EncodeKey(highSpaceId, highCoord));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(lowSpaceId), Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(highSpaceId), Is.EqualTo(1));

                lowProducer.Status = VTPageRequestStatus.Available;
                highProducer.Status = VTPageRequestStatus.Available;
                lowProducer.ResetCounters();
                highProducer.ResetCounters();
                VirtualTextureSystem.SetUploadPageBudgetForTesting(1);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(highProducer.ProduceCount, Is.EqualTo(1));
                Assert.That(lowProducer.ProduceCount, Is.EqualTo(0));
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void ResidencyAndUploads_UseProducerPriorityWhenViewAndPageScoresTie()
        {
            VirtualTextureSpaceDesc lowDesc = CreateDesc("ProducerPriorityLow");
            VirtualTextureSpaceDesc highDesc = CreateDesc("ProducerPriorityHigh");
            var lowProducer = new StatusPageProducer(
                lowDesc,
                VTPageRequestStatus.Available,
                producerPriority: 0);
            var highProducer = new StatusPageProducer(
                highDesc,
                VTPageRequestStatus.Available,
                producerPriority: 10);
            int lowSpaceId = VirtualTextureSystem.RegisterAddressSpace(lowDesc, lowProducer);
            int highSpaceId = VirtualTextureSystem.RegisterAddressSpace(highDesc, highProducer);
            var commandBuffer = new CommandBuffer();

            try
            {
                lowProducer.ResetCounters();
                highProducer.ResetCounters();
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 1,
                    maxPrefetchAllocationsPerFrame: 0,
                    maxPageUploadsPerFrame: 1,
                    maxUploadBytesPerFrame: int.MaxValue);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(
                        lowSpaceId,
                        new VirtualTexturePageCoord(0, 0, 0)),
                    VirtualTextureFeedbackProcessor.EncodeKey(
                        highSpaceId,
                        new VirtualTexturePageCoord(0, 0, 0)));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(highProducer.ProduceCount, Is.EqualTo(1));
                Assert.That(lowProducer.ProduceCount, Is.Zero);
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(highSpaceId), Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(lowSpaceId), Is.Zero);
                Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Uploads_FinalizeMultipleTilesInOneFrame_WhenBatchCapacityAllows()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("MultiFinalize", maxUploadsPerFrame: 3);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetCounters();

            IssueFeedback(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0),
                new VirtualTexturePageCoord(2, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(producer.RequestCount, Is.EqualTo(3));
            Assert.That(producer.ProduceCount, Is.EqualTo(3));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(3));
            Assert.That(VirtualTextureStatsRegistry.LastStats.InFlightUploadBatchCount, Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetCpuUploadStagingTextureCountForTesting(), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetGpuUploadStagingTextureCountForTesting(), Is.Zero);

            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(0));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(4));
        }

        [Test]
        public void Uploads_GpuOnlyBatch_RecordsOneDispatchPerPageAndDoesNotAllocateCpuScratch()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("GpuOnly", maxUploadsPerFrame: 2);
            var producer = new RecordingFinalizerProducer(desc, _ => true);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetRecords();

            IssueFeedback(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(producer.GpuFinalizers, Has.Count.EqualTo(2));
            Assert.That(producer.GpuFinalizers[0].RecordCount, Is.EqualTo(1));
            Assert.That(producer.GpuFinalizers[1].RecordCount, Is.EqualTo(1));
            Assert.That(
                new[] { producer.GpuFinalizers[0].BaseSlice, producer.GpuFinalizers[1].BaseSlice },
                Is.EquivalentTo(new[] { 0, 1 }));
            Assert.That(producer.GpuFinalizers[0].StagingTexture, Is.SameAs(producer.GpuFinalizers[1].StagingTexture));
            Assert.That(
                producer.GpuFinalizers[0].StagingTexture.graphicsFormat,
                Is.EqualTo(GraphicsFormat.R8G8B8A8_UNorm));
            Assert.That(producer.GpuFinalizers[0].IsDisposed, Is.True);
            Assert.That(producer.GpuFinalizers[1].IsDisposed, Is.True);
            Assert.That(VirtualTextureSystem.GetGpuUploadStagingTextureCountForTesting(), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetCpuUploadStagingTextureCountForTesting(), Is.Zero);
            Assert.That(VirtualTextureSystem.GetUploadScratchPixelCountForTesting(), Is.Zero);

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.GpuProducedPageCount, Is.EqualTo(2));
            Assert.That(stats.GpuDispatchCount, Is.EqualTo(2));
            Assert.That(stats.CpuProducedPageCount, Is.Zero);

            UpdateOnce();
            VirtualTextureStats resetStats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(resetStats.GpuProducedPageCount, Is.Zero);
            Assert.That(resetStats.GpuDispatchCount, Is.Zero);
            Assert.That(resetStats.CpuProducedPageCount, Is.Zero);
        }

        [Test]
        public void Uploads_MixedCpuAndGpuBatch_UsesPackedSlicesAndReportsBothProducerTypes()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("MixedCpuGpu", maxUploadsPerFrame: 2);
            var producer = new RecordingFinalizerProducer(desc, coord => coord.X == 1);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetRecords();

            IssueFeedback(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(producer.CpuFinalizers, Has.Count.EqualTo(1));
            Assert.That(producer.GpuFinalizers, Has.Count.EqualTo(1));
            Assert.That(producer.CpuFinalizers[0].FinalizeRenderCount, Is.EqualTo(1));
            Assert.That(producer.CpuFinalizers[0].FinalizeUploadCount, Is.EqualTo(1));
            Assert.That(producer.CpuFinalizers[0].IsDisposed, Is.True);
            Assert.That(producer.GpuFinalizers[0].RecordCount, Is.EqualTo(1));
            Assert.That(producer.GpuFinalizers[0].BaseSlice, Is.InRange(0, 1));
            Assert.That(producer.GpuFinalizers[0].IsDisposed, Is.True);
            Assert.That(VirtualTextureSystem.GetCpuUploadStagingTextureCountForTesting(), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetGpuUploadStagingTextureCountForTesting(), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetUploadScratchPixelCountForTesting(), Is.GreaterThan(0));

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.GpuProducedPageCount, Is.EqualTo(1));
            Assert.That(stats.GpuDispatchCount, Is.EqualTo(1));
            Assert.That(stats.CpuProducedPageCount, Is.EqualTo(1));
        }

        [Test]
        public void Uploads_GpuFinalizerWithWrongLayerCount_IsRejectedWithoutDispatchOrFence()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("WrongGpuLayerCount");
            var producer = new RecordingFinalizerProducer(desc, _ => true, gpuLayerCount: 2);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetRecords();

            IssueFeedback(spaceId, new VirtualTexturePageCoord(0, 0, 0));

            Assert.That(m_FenceFactory.Handles, Is.Empty);
            Assert.That(producer.GpuFinalizers, Has.Count.EqualTo(1));
            Assert.That(producer.GpuFinalizers[0].RecordCount, Is.Zero);
            Assert.That(producer.GpuFinalizers[0].IsDisposed, Is.True);
            Assert.That(VirtualTextureSystem.GetGpuUploadStagingTextureCountForTesting(), Is.Zero);
            Assert.That(VirtualTextureStatsRegistry.LastStats.SkippedUploadCount, Is.EqualTo(1));
        }

        [Test]
        public void FinalizeUploads_PrioritizesQosWithinSharedPool_WhenQueueExceedsBatchCapacity()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("QueuedUploadQos", maxUploadsPerFrame: 1);
            using var physicalPool = new VTPhysicalPool(
                "QueuedUploadQos",
                VTPhysicalPoolDesc.FromSpaceDesc(desc));
            using var scheduler = new VTUploadScheduler();
            using var commandBuffer = new CommandBuffer();
            var lowFinalizer = new RecordingCpuFinalizer();
            var highFinalizer = new RecordingCpuFinalizer();
            var lowRequest = new VTRequest(
                spaceId: 1,
                pageCoord: new VirtualTexturePageCoord(0, 0, 0),
                physicalPageId: 0,
                generation: 1,
                priority: 64,
                requestFrame: 1,
                cameraPriority: 0,
                isActiveView: false);
            var highRequest = new VTRequest(
                spaceId: 2,
                pageCoord: new VirtualTexturePageCoord(1, 0, 0),
                physicalPageId: 1,
                generation: 1,
                priority: 1,
                requestFrame: 1,
                cameraPriority: 0,
                isActiveView: true);

            scheduler.EnqueueReservedUpload(
                desc.SpaceName,
                desc,
                physicalPool,
                new VTPageUploadPayload(lowRequest, lowFinalizer),
                VTRequestPriorityKey.FromRequest(
                    lowRequest,
                    locked: false,
                    producerPriority: 0));
            scheduler.EnqueueReservedUpload(
                desc.SpaceName,
                desc,
                physicalPool,
                new VTPageUploadPayload(highRequest, highFinalizer),
                VTRequestPriorityKey.FromRequest(
                    highRequest,
                    locked: true,
                    producerPriority: 0));

            Assert.That(scheduler.FinalizeUploads(commandBuffer), Is.True);

            Assert.That(highFinalizer.FinalizeRenderCount, Is.EqualTo(1));
            Assert.That(highFinalizer.FinalizeUploadCount, Is.EqualTo(1));
            Assert.That(lowFinalizer.FinalizeRenderCount, Is.Zero);
            Assert.That(lowFinalizer.FinalizeUploadCount, Is.Zero);
            Assert.That(highFinalizer.IsDisposed, Is.True);
            Assert.That(lowFinalizer.IsDisposed, Is.True);
            Assert.That(scheduler.LastSkippedUploadCount, Is.EqualTo(1));
            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
        }

        [Test]
        public void QueueResident_IsIdempotentLockedAndPrioritizedAheadOfFeedback()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("LockedResidentPriority", maxUploadsPerFrame: 1);
            var producer = new RecordingFinalizerProducer(desc, _ => false);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            producer.ResetRecords();
            var lockedCoord = new VirtualTexturePageCoord(1, 0, 0);
            var feedbackCoord = new VirtualTexturePageCoord(0, 0, 0);

            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, lockedCoord, true, frameIndex: 1), Is.True);
            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, lockedCoord, true, frameIndex: 2), Is.True);
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                lockedCoord,
                out VirtualTexturePageTableEntry pendingEntry), Is.True);
            Assert.That(pendingEntry.PendingUpload, Is.True);
            Assert.That(pendingEntry.Resident, Is.False);
            Assert.That(pendingEntry.Locked, Is.True);

            IssueFeedback(spaceId, feedbackCoord);

            Assert.That(producer.ProducedCoords, Has.Count.EqualTo(1));
            Assert.That(producer.ProducedCoords[0], Is.EqualTo(lockedCoord));
            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
        }

        [Test]
        public void QueueResident_PromotesExistingFeedbackPendingRequestToLockedPriority()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "PromotePendingResident",
                maxUploadsPerFrame: 2);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Pending);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            var coord = new VirtualTexturePageCoord(0, 0, 0);
            var otherCoord = new VirtualTexturePageCoord(1, 0, 0);

            IssueFeedback(spaceId, coord, otherCoord);
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                spaceId,
                out IReadOnlyList<VirtualTextureUploadRequest> feedbackRequests), Is.True);
            Assert.That(feedbackRequests, Has.Count.EqualTo(2));
            Assert.That(
                feedbackRequests.Single(request => request.PageCoord.Equals(coord)).Priority,
                Is.LessThan(int.MaxValue));
            uint feedbackRevision = VirtualTextureSystem.GetPendingRequestRevisionForTesting(spaceId);
            int feedbackOrderBuildCount = VirtualTextureSystem.GetPendingOrderCacheBuildCountForTesting(spaceId);

            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, coord, true, frameIndex: 2), Is.True);

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                spaceId,
                out IReadOnlyList<VirtualTextureUploadRequest> lockedRequests), Is.True);
            Assert.That(lockedRequests, Has.Count.EqualTo(2));
            Assert.That(
                lockedRequests.Single(request => request.PageCoord.Equals(coord)).Priority,
                Is.EqualTo(int.MaxValue));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                coord,
                out VirtualTexturePageTableEntry pendingEntry), Is.True);
            Assert.That(pendingEntry.PendingUpload, Is.True);
            Assert.That(pendingEntry.Locked, Is.True);
            Assert.That(VirtualTextureSystem.GetPendingRequestRevisionForTesting(spaceId), Is.GreaterThan(feedbackRevision));

            producer.ResetCounters();
            UpdateOnce();

            Assert.That(
                VirtualTextureSystem.GetPendingOrderCacheBuildCountForTesting(spaceId),
                Is.EqualTo(feedbackOrderBuildCount + 1));
            Assert.That(producer.RequestedCoords, Is.Not.Empty);
            Assert.That(producer.RequestedCoords[0], Is.EqualTo(coord));
            Assert.That(producer.RequestedPriorityKeys[0].Locked, Is.True);
            Assert.That(producer.RequestedPriorityKeys[0].IOTier, Is.EqualTo(VTIOPriorityTier.Critical));
        }

        [Test]
        public void PendingRequestIndex_RemainsValidAfterSwapBackRemoval()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "PendingRequestIndex",
                maxUploadsPerFrame: 3);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            var firstCoord = new VirtualTexturePageCoord(0, 0, 0);
            var removedCoord = new VirtualTexturePageCoord(1, 0, 0);
            var movedCoord = new VirtualTexturePageCoord(2, 0, 0);

            IssueFeedback(spaceId, firstCoord, removedCoord, movedCoord);
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                spaceId,
                out IReadOnlyList<VirtualTextureUploadRequest> initialRequests), Is.True);
            Assert.That(initialRequests, Has.Count.EqualTo(3));

            VirtualTextureUploadRequest removedRequest = initialRequests.Single(
                request => request.PageCoord.Equals(removedCoord));
            Assert.That(VirtualTextureSystem.CommitUpload(removedRequest), Is.True);

            IssueFeedback(spaceId, movedCoord, movedCoord);

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                spaceId,
                out IReadOnlyList<VirtualTextureUploadRequest> updatedRequests), Is.True);
            Assert.That(updatedRequests, Has.Count.EqualTo(2));
            Assert.That(updatedRequests.Single(
                request => request.PageCoord.Equals(movedCoord)).Priority, Is.EqualTo(2));
            Assert.That(updatedRequests.Single(
                request => request.PageCoord.Equals(firstCoord)).Priority, Is.EqualTo(1));
        }

        [Test]
        public void Uploads_GrowSharedPool_WhenLaterSpaceNeedsLargerBatch()
        {
            int smallSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc("SmallSharedPool", cachePageCount: 5),
                new TestRuntimeProducer());
            IssueFeedback(smallSpaceId, new VirtualTexturePageCoord(0, 0, 0));

            VirtualTextureSpaceDesc largeDesc = CreateDesc("LargeSharedPool", maxUploadsPerFrame: 3);
            var largeProducer = new StatusPageProducer(largeDesc, VTPageRequestStatus.Available);
            int largeSpaceId = VirtualTextureSystem.RegisterAddressSpace(largeDesc, largeProducer);
            largeProducer.ResetCounters();

            IssueFeedback(
                largeSpaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0),
                new VirtualTexturePageCoord(2, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            Assert.That(largeProducer.RequestCount, Is.EqualTo(3));
            Assert.That(largeProducer.ProduceCount, Is.EqualTo(3));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(largeSpaceId), Is.EqualTo(3));

            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();

            VirtualTextureSpaceDesc laterDesc = CreateDesc("LaterLargeSharedPool", maxUploadsPerFrame: 3);
            var laterProducer = new StatusPageProducer(laterDesc, VTPageRequestStatus.Available);
            int laterSpaceId = VirtualTextureSystem.RegisterAddressSpace(laterDesc, laterProducer);
            laterProducer.ResetCounters();
            IssueFeedback(
                laterSpaceId,
                new VirtualTexturePageCoord(0, 0, 0),
                new VirtualTexturePageCoord(1, 0, 0),
                new VirtualTexturePageCoord(2, 0, 0));

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(3));
            Assert.That(laterProducer.ProduceCount, Is.EqualTo(3));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(laterSpaceId), Is.EqualTo(3));
        }

        [Test]
        public void Uploads_CancelStaleInFlightRequest_WhenAddressSpaceIsReconfigured()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("ReconfigureSpace");
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, new TestRuntimeProducer());
            var pageCoord = new VirtualTexturePageCoord(0, 0, 0);

            IssueFeedback(spaceId, pageCoord);
            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));

            var newProducer = new TestRuntimeProducer();
            Assert.That(VirtualTextureSystem.RegisterOrReconfigureAddressSpace(desc, newProducer), Is.EqualTo(spaceId));
            IssueFeedback(spaceId, pageCoord);

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));

            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry pendingEntry), Is.True);
            Assert.That(pendingEntry.PendingUpload, Is.True);
            Assert.That(pendingEntry.Resident, Is.False);
            Assert.That(pendingEntry.Fallback, Is.True);

            m_FenceFactory.Handles[1].IsPassed = true;
            UpdateOnce();
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(0));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry residentEntry), Is.True);
            Assert.That(residentEntry.Resident, Is.True);
        }

        [TestCase(VTPageRequestStatus.Pending)]
        [TestCase(VTPageRequestStatus.Saturated)]
        public void Uploads_DeferProducerRequests_UntilPageDataIsAvailable(VTPageRequestStatus unavailableStatus)
        {
            VirtualTextureSpaceDesc desc = CreateDesc($"Deferred{unavailableStatus}");
            var producer = new StatusPageProducer(desc, unavailableStatus);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            var pageCoord = new VirtualTexturePageCoord(0, 0, 0);
            producer.ResetCounters();
            int freePageCountBeforeFeedback = VirtualTextureSystem.GetFreePageCountForTesting(spaceId);
            int evictionCountBeforeFeedback =
                VirtualTextureSystem.GetPhysicalPoolStatsForTesting().EvictedPageCount;

            IssueFeedback(spaceId, pageCoord);

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(0));
            Assert.That(producer.GatherTaskCount, Is.EqualTo(1));
            Assert.That(producer.RequestCount, Is.EqualTo(1));
            Assert.That(producer.ProduceCount, Is.EqualTo(0));
            Assert.That(producer.CancelCount, Is.EqualTo(0));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingDataCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPhysicalPendingUploadCountForTesting(spaceId), Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetFreePageCountForTesting(spaceId),
                Is.EqualTo(freePageCountBeforeFeedback));
            Assert.That(
                VirtualTextureSystem.GetPhysicalPoolStatsForTesting().EvictedPageCount,
                Is.EqualTo(evictionCountBeforeFeedback));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry deferredEntry), Is.True);
            Assert.That(deferredEntry.PendingUpload, Is.True);
            Assert.That(deferredEntry.Resident, Is.False);

            producer.Status = VTPageRequestStatus.Available;
            UpdateOnce();

            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            Assert.That(producer.RequestCount, Is.EqualTo(2));
            Assert.That(producer.ProduceCount, Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingDataCountForTesting(spaceId), Is.Zero);
            Assert.That(VirtualTextureSystem.GetPhysicalPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetFreePageCountForTesting(spaceId),
                Is.EqualTo(freePageCountBeforeFeedback - 1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry uploadingEntry), Is.True);
            Assert.That(uploadingEntry.PendingUpload, Is.True);
            Assert.That(uploadingEntry.Resident, Is.False);

            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(0));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                spaceId,
                pageCoord,
                out VirtualTexturePageTableEntry residentEntry), Is.True);
            Assert.That(residentEntry.Resident, Is.True);
            Assert.That(residentEntry.PendingUpload, Is.False);
        }

        [Test]
        public void PendingData_DoesNotEvictResidentPage_UntilProducerDataIsAvailable()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "PendingDataFullPool",
                cachePageCount: 2);
            var producer = new StatusPageProducer(desc, VTPageRequestStatus.Available);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, producer);
            var residentCoord = new VirtualTexturePageCoord(0, 0, 0);
            var deferredCoord = new VirtualTexturePageCoord(1, 0, 0);

            IssueFeedback(spaceId, residentCoord);
            Assert.That(m_FenceFactory.Handles, Has.Count.EqualTo(1));
            m_FenceFactory.Handles[0].IsPassed = true;
            UpdateOnce();
            for (int frame = 0; frame < VTPhysicalPool.FeedbackEvictionProtectionFrames; frame++)
                UpdateOnce();

            Assert.That(VirtualTextureSystem.GetFreePageCountForTesting(spaceId), Is.Zero);
            int residentPageCount = VirtualTextureSystem.GetResidentPageCountForTesting(spaceId);
            int evictionCount = VirtualTextureSystem.GetPhysicalPoolStatsForTesting().EvictedPageCount;
            producer.Status = VTPageRequestStatus.Pending;

            IssueFeedback(spaceId, deferredCoord);

            Assert.That(VirtualTextureSystem.GetPendingDataCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPhysicalPendingUploadCountForTesting(spaceId), Is.Zero);
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(residentPageCount));
            Assert.That(VirtualTextureSystem.GetFreePageCountForTesting(spaceId), Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetPhysicalPoolStatsForTesting().EvictedPageCount,
                Is.EqualTo(evictionCount));

            producer.Status = VTPageRequestStatus.Available;
            UpdateOnce();

            Assert.That(VirtualTextureSystem.GetPendingDataCountForTesting(spaceId), Is.Zero);
            Assert.That(VirtualTextureSystem.GetPhysicalPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPhysicalPoolStatsForTesting().EvictedPageCount,
                Is.EqualTo(evictionCount + 1));
        }

        private static VirtualTextureSpaceDesc CreateDesc(
            string name,
            int maxUploadsPerFrame = 1,
            int cachePageCount = 4,
            int maxResidencyAllocationsPerFrame = 0)
        {
            return new VirtualTextureSpaceDesc(
                name,
                pageSize: 128,
                borderSize: 4,
                virtualPageCountX: 4,
                virtualPageCountY: 4,
                mipCount: 3,
                cachePageCount: cachePageCount,
                graphicsFormat: GraphicsFormat.R8G8B8A8_UNorm,
                maxUploadsPerFrame: maxUploadsPerFrame,
                feedbackCapacity: 32,
                maxResidencyAllocationsPerFrame: maxResidencyAllocationsPerFrame);
        }

        private static VirtualTextureSpaceDesc CreateLayeredUploadDesc(string name)
        {
            var stackDesc = new VTStackDesc(
                pageSize: 128,
                borderSize: 4,
                cachePageCount: 4,
                layers: new[]
                {
                    new VTLayerDesc(
                        VTLayerSemantic.BaseColor,
                        GraphicsFormat.R8G8B8A8_UNorm,
                        sRGB: false,
                        new Color32(0, 0, 0, 255),
                        physicalGroup: 0),
                    new VTLayerDesc(
                        VTLayerSemantic.Normal,
                        GraphicsFormat.R16G16B16A16_SFloat,
                        sRGB: false,
                        new Color32(128, 128, 255, 255),
                        physicalGroup: 1),
                },
                maxUploadsPerFrame: 1,
                feedbackCapacity: 32);
            return new VirtualTextureSpaceDesc(name, 4, 4, 3, stackDesc);
        }

        [TestCase(GraphicsFormat.RGBA_BC7_UNorm)]
        [TestCase(GraphicsFormat.RG_BC5_UNorm)]
        [TestCase(GraphicsFormat.R_BC4_UNorm)]
        [TestCase(GraphicsFormat.R8G8B8A8_UNorm)]
        public void GpuBufferUpload_MatchesTexture2DArrayApplyAndAllocatesZero(GraphicsFormat format)
        {
            Assume.That(VTRuntimeBlockCompressor.IsGpuBufferUploadSupported(format), Is.True);
            Assert.That(
                VTRuntimeBlockCompressor.TryGetGpuUploadSpec(
                    format,
                    out GraphicsFormat stagingFormat,
                    out _,
                    out bool isCompressed),
                Is.True);

            const int pageSize = 32;
            int stagingDim = isCompressed ? pageSize / 4 : pageSize;
            int sliceBytes = VTRuntimeBlockCompressor.GetUploadSliceByteSize(format, pageSize);

            var srcBytes = new NativeArray<byte>(sliceBytes, Allocator.Temp);
            Texture2DArray refStaging = null;
            Texture2D refDst = null;
            Texture2D newDst = null;
            GraphicsBuffer gpuBuf = null;
            RenderTexture gpuStaging = null;
            RenderTexture rtRef = null;
            RenderTexture rtNew = null;
            Texture2D readRef = null;
            Texture2D readNew = null;
            var cmd = new CommandBuffer();
            try
            {
                if (isCompressed)
                {
                    int blockBytes = format == GraphicsFormat.R_BC4_UNorm ? 8 : 16;
                    for (int by = 0; by < stagingDim; by++)
                    {
                        for (int bx = 0; bx < stagingDim; bx++)
                        {
                            byte r = (byte)(bx * 31 + 7);
                            byte g = (byte)(by * 29 + 11);
                            byte b = (byte)((bx + by) * 17 + 3);
                            byte a = (byte)(255 - bx * 13);
                            byte[] block = format == GraphicsFormat.R_BC4_UNorm
                                ? VTConstantEncodedPageFinalizer.EncodeBc4Block(r)
                                : format == GraphicsFormat.RG_BC5_UNorm
                                    ? VTConstantEncodedPageFinalizer.EncodeBc5Block(r, g)
                                    : VTConstantEncodedPageFinalizer.EncodeBc7Mode6Block(new Color32(r, g, b, a));
                            int offset = (by * stagingDim + bx) * blockBytes;
                            for (int k = 0; k < blockBytes; k++)
                                srcBytes[offset + k] = block[k];
                        }
                    }
                }
                else
                {
                    for (int i = 0; i < sliceBytes; i++)
                        srcBytes[i] = (byte)((i * 37 + 13) & 0xFF);
                }

                refStaging = new Texture2DArray(pageSize, pageSize, 1, format, TextureCreationFlags.None);
                NativeArray<byte>.Copy(srcBytes, refStaging.GetPixelData<byte>(0, 0), sliceBytes);
                refStaging.Apply(false, false);

                refDst = new Texture2D(pageSize, pageSize, format, TextureCreationFlags.None);
                refDst.Apply(false, true);

                gpuBuf = new GraphicsBuffer(GraphicsBuffer.Target.Raw, sliceBytes >> 2, sizeof(uint));
                gpuStaging = VTPageUploadUtility.CreateGpuStagingTexture(
                    "ParityTest",
                    stagingDim,
                    1,
                    stagingFormat,
                    format.ToString(),
                    enableRandomWrite: true);

                newDst = new Texture2D(pageSize, pageSize, format, TextureCreationFlags.None);
                newDst.Apply(false, true);

                rtRef = new RenderTexture(pageSize, pageSize, 0, GraphicsFormat.R8G8B8A8_UNorm);
                rtNew = new RenderTexture(pageSize, pageSize, 0, GraphicsFormat.R8G8B8A8_UNorm);
                rtRef.Create();
                rtNew.Create();

                NativeArray<uint> uintView = srcBytes.Reinterpret<uint>(1);
                int uintCount = sliceBytes >> 2;
                cmd.CopyTexture(refStaging, 0, 0, 0, 0, pageSize, pageSize, refDst, 0, 0, 0, 0);
                cmd.SetBufferData(gpuBuf, uintView, 0, 0, uintCount);
                VTRuntimeBlockCompressor.RecordEncodedBufferUpload(
                    cmd,
                    gpuBuf,
                    gpuStaging,
                    format,
                    pageSize,
                    1,
                    0);
                cmd.CopyTexture(gpuStaging, 0, 0, 0, 0, stagingDim, stagingDim, newDst, 0, 0, 0, 0);
                cmd.Blit(refDst, rtRef);
                cmd.Blit(newDst, rtNew);
                Graphics.ExecuteCommandBuffer(cmd);

                RenderTexture prevActive = RenderTexture.active;
                try
                {
                    readRef = new Texture2D(pageSize, pageSize, TextureFormat.RGBA32, false);
                    RenderTexture.active = rtRef;
                    readRef.ReadPixels(new Rect(0, 0, pageSize, pageSize), 0, 0);
                    readRef.Apply();

                    readNew = new Texture2D(pageSize, pageSize, TextureFormat.RGBA32, false);
                    RenderTexture.active = rtNew;
                    readNew.ReadPixels(new Rect(0, 0, pageSize, pageSize), 0, 0);
                    readNew.Apply();
                }
                finally
                {
                    RenderTexture.active = prevActive;
                }

                NativeArray<byte> refPixels = readRef.GetRawTextureData<byte>();
                NativeArray<byte> newPixels = readNew.GetRawTextureData<byte>();
                Assert.That(newPixels.Length, Is.EqualTo(refPixels.Length));
                int diffCount = 0;
                for (int i = 0; i < refPixels.Length; i++)
                {
                    if (refPixels[i] != newPixels[i])
                        diffCount += 1;
                }
                Assert.That(diffCount, Is.Zero, $"Decoded pixels differed for {format}.");

                // Warm up and verify zero managed allocation in hot upload recording path.
                cmd.Clear();
                cmd.SetBufferData(gpuBuf, uintView, 0, 0, uintCount);
                VTRuntimeBlockCompressor.RecordEncodedBufferUpload(cmd, gpuBuf, gpuStaging, format, pageSize, 1, 0);
                cmd.Clear();
                long before = System.GC.GetAllocatedBytesForCurrentThread();
                for (int iteration = 0; iteration < 128; iteration++)
                {
                    cmd.SetBufferData(gpuBuf, uintView, 0, 0, uintCount);
                    VTRuntimeBlockCompressor.RecordEncodedBufferUpload(cmd, gpuBuf, gpuStaging, format, pageSize, 1, 0);
                    cmd.Clear();
                }
                long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
            }
            finally
            {
                cmd.Dispose();
                gpuBuf?.Release();
                if (gpuStaging != null)
                {
                    gpuStaging.Release();
                    Object.DestroyImmediate(gpuStaging);
                }
                if (rtRef != null)
                {
                    rtRef.Release();
                    Object.DestroyImmediate(rtRef);
                }
                if (rtNew != null)
                {
                    rtNew.Release();
                    Object.DestroyImmediate(rtNew);
                }
                if (readRef != null)
                    Object.DestroyImmediate(readRef);
                if (readNew != null)
                    Object.DestroyImmediate(readNew);
                if (refStaging != null)
                    Object.DestroyImmediate(refStaging);
                if (refDst != null)
                    Object.DestroyImmediate(refDst);
                if (newDst != null)
                    Object.DestroyImmediate(newDst);
                if (srcBytes.IsCreated)
                    srcBytes.Dispose();
            }
        }

        private static void IssueFeedback(int spaceId, params VirtualTexturePageCoord[] coords)
        {
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                foreach (VirtualTexturePageCoord coord in coords)
                    VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, VirtualTextureFeedbackProcessor.EncodeKey(spaceId, coord));

                VirtualTextureSystem.Update(frameData, commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        private static void RunWithTwoCameras(
            string namePrefix,
            System.Action<Camera, Camera, CommandBuffer> action)
        {
            var firstCameraObject = new GameObject($"{namePrefix}A");
            var secondCameraObject = new GameObject($"{namePrefix}B");
            var commandBuffer = new CommandBuffer();

            try
            {
                action(
                    firstCameraObject.AddComponent<Camera>(),
                    secondCameraObject.AddComponent<Camera>(),
                    commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(firstCameraObject);
                Object.DestroyImmediate(secondCameraObject);
            }
        }

        private static void IssueFeedback(
            Camera camera,
            int frameIndex,
            CommandBuffer commandBuffer,
            int spaceId,
            params VirtualTexturePageCoord[] coords)
        {
            commandBuffer.Clear();
            foreach (VirtualTexturePageCoord coord in coords)
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    camera,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, coord));
            }

            VirtualTextureSystem.Update(CreateFrameData(camera, frameIndex), commandBuffer);
        }

        private static ContextContainer CreateFrameData(Camera camera, int frameIndex)
        {
            var frameData = new ContextContainer();
            VividCameraData cameraData = frameData.GetOrCreate<VividCameraData>();
            cameraData.SetCamera(camera);
            cameraData.actualWidth = 512;
            cameraData.actualHeight = 512;
            cameraData.pixelWidth = 512;
            cameraData.pixelHeight = 512;
            cameraData.pixelRect = new Rect(0f, 0f, 512f, 512f);
            cameraData.frameIndex = frameIndex;
            return frameData;
        }

        private static void UpdateOnce()
        {
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }
    }
}
