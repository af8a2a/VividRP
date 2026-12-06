using System.Linq;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Unity.Jobs;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tests
{
    public sealed class VirtualTextureSystemTests
    {
        private sealed class TestProducer : VTProducer
        {
            public string Name => nameof(TestProducer);
        }

        [TearDown]
        public void TearDown()
        {
            VirtualTextureSystem.Deinitialize();
        }

        [Test]
        public void SpaceDesc_ResolvesIndependentAllocationBudgetDefaultsAndIdentity()
        {
            VTStackDesc legacyStack = CreateDesc(
                "BudgetDefaults",
                cachePageCount: 8,
                maxUploadsPerFrame: 3).StackDesc;
            VTStackDesc explicitStack = CreateDesc(
                "BudgetIdentity",
                cachePageCount: 8,
                maxUploadsPerFrame: 3,
                maxResidencyAllocationsPerFrame: 5,
                maxPrefetchAllocationsPerFrame: 1).StackDesc;
            VTStackDesc differentResidency = CreateDesc(
                "BudgetIdentity",
                cachePageCount: 8,
                maxUploadsPerFrame: 3,
                maxResidencyAllocationsPerFrame: 4,
                maxPrefetchAllocationsPerFrame: 1).StackDesc;
            VTStackDesc differentPrefetch = CreateDesc(
                "BudgetIdentity",
                cachePageCount: 8,
                maxUploadsPerFrame: 3,
                maxResidencyAllocationsPerFrame: 5,
                maxPrefetchAllocationsPerFrame: 2).StackDesc;

            Assert.That(legacyStack.MaxResidencyAllocationsPerFrame, Is.EqualTo(3));
            Assert.That(legacyStack.MaxPrefetchAllocationsPerFrame, Is.EqualTo(int.MaxValue));
            Assert.That(explicitStack.MaxResidencyAllocationsPerFrame, Is.EqualTo(5));
            Assert.That(explicitStack.MaxPrefetchAllocationsPerFrame, Is.EqualTo(1));
            Assert.That(explicitStack, Is.Not.EqualTo(differentResidency));
            Assert.That(explicitStack, Is.Not.EqualTo(differentPrefetch));
        }

        [Test]
        public void DependencyResidencyRequest_ConsumesGlobalAllocationBudget()
        {
            VirtualTextureSystem.SetResidencyAllocationBudgetForTesting(1);
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "DependencyResidencyBudget",
                cachePageCount: 8,
                maxUploadsPerFrame: 4,
                maxResidencyAllocationsPerFrame: 4));
            var first = new VirtualTexturePageCoord(0, 0, 0);
            var second = new VirtualTexturePageCoord(1, 0, 0);

            Assert.That(
                VirtualTextureSystem.TryQueuePageResidentWithinBudget(
                    spaceId,
                    first,
                    locked: false,
                    frameIndex: 1),
                Is.True);
            Assert.That(
                VirtualTextureSystem.TryQueuePageResidentWithinBudget(
                    spaceId,
                    second,
                    locked: false,
                    frameIndex: 1),
                Is.False);
            Assert.That(VirtualTextureSystem.TryGetPendingRequests(spaceId, out var pending), Is.True);
            Assert.That(pending.Any(request => request.PageCoord.Equals(first)), Is.True);
            Assert.That(pending.Any(request => request.PageCoord.Equals(second)), Is.False);
        }

        [Test]
        public void Update_PopulatesFrameBindingAndCreatesFeedbackState_ForGameCamera()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("GameCamera", cachePageCount: 2, maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterSpace(desc);

            var cameraGameObject = new GameObject("VTGameCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera camera = cameraGameObject.AddComponent<Camera>();
                ContextContainer frameData = CreateFrameData(camera, frameIndex: 5);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VividVirtualTextureFrameData virtualTextureFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(virtualTextureFrameData, Is.Not.Null);
                Assert.That(virtualTextureFrameData.Bindings.Count, Is.EqualTo(1));

                VirtualTextureSpaceBinding binding = virtualTextureFrameData.Bindings.Single();
                Assert.That(binding.SpaceId, Is.EqualTo(spaceId));
                Assert.That(binding.BindingIndex, Is.EqualTo(0));
                Assert.That(binding.SpaceName, Is.EqualTo(desc.SpaceName));
                Assert.That(binding.AllocationId, Is.GreaterThan(0));
                Assert.That(binding.ProducerHandle.IsValid, Is.True);
                Assert.That(binding.PageTableBuffer, Is.Not.Null);
                Assert.That(binding.PageTableBuffer.count, Is.EqualTo(binding.ShaderParams.PageTableEntryCount));
                Assert.That(binding.PhysicalCache, Is.Not.Null);
                AssertPhysicalAtlas(binding.PhysicalCache, desc, groupLayerCount: 1);
                Assert.That(binding.HasFeedback, Is.True);
                Assert.That(binding.FeedbackCounter.count, Is.EqualTo(8));
                Assert.That(binding.FeedbackRequests.stride, Is.EqualTo(VirtualTextureCompactedFeedbackRequest.Stride));
                Assert.That(binding.FeedbackRequestCapacity, Is.EqualTo(desc.FeedbackCapacity));
                Assert.That(binding.ShaderParams.SpaceId, Is.EqualTo(spaceId));
                Assert.That(binding.ShaderParams.PageSize, Is.EqualTo(desc.PageSize));
                Assert.That(binding.MipOffsets, Is.EqualTo(VirtualTextureSpaceUtility.BuildMipOffsets(
                    desc.VirtualPageCountX,
                    desc.VirtualPageCountY,
                    desc.MipCount)));
                Assert.That(VirtualTextureSystem.IsCameraFeedbackStateCreatedForTesting(camera), Is.True);
                VTDebugStats stats = VirtualTextureStatsRegistry.LastStats.Stats;
                long bytesPerPage = (long)desc.PhysicalPageSize * desc.PhysicalPageSize * 4;
                Assert.That(stats.PhysicalPoolAllocatedByteCount, Is.EqualTo(bytesPerPage * 2));
                Assert.That(stats.PhysicalPoolResidentByteCount, Is.EqualTo(bytesPerPage));
                Assert.That(stats.PageTableByteCount, Is.EqualTo((long)desc.PageTableEntryCount * sizeof(uint)));
                Assert.That(
                    stats.GpuAllocatedByteCount,
                    Is.EqualTo(stats.PhysicalPoolAllocatedByteCount + stats.PageTableByteCount));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(cameraGameObject);
            }
        }

        [Test]
        public void TryMakePageResident_ProducesAndLocksRequestedPageImmediately()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("ResidentPage", cachePageCount: 3, maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, VTProceduralPageProducer.Instance);
            var coord = new VirtualTexturePageCoord(1, 2, 0);

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(spaceId, coord, locked: true, frameIndex: 7),
                Is.True);
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(
                VirtualTextureSystem.TryGetPageTableEntryForTesting(
                    spaceId,
                    coord,
                    out VirtualTexturePageTableEntry entry),
                Is.True);
            Assert.That(entry.Resident, Is.True);
            Assert.That(entry.Fallback, Is.False);
            Assert.That(entry.PendingUpload, Is.False);
            Assert.That(entry.Locked, Is.True);
            Assert.That(entry.ResolvedMip, Is.EqualTo(0));
        }

        [Test]
        public void RequestRuntimeStateReset_DefersUntilUpdateAndPreservesRegisteredAllocation()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "ResetRuntimeState",
                cachePageCount: 4,
                maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                desc,
                VTProceduralPageProducer.Instance);
            var coord = new VirtualTexturePageCoord(1, 2, 0);
            Assert.That(
                VirtualTextureSystem.TryGetAllocationForTesting(
                    spaceId,
                    out VTAllocatedVirtualTexture allocation),
                Is.True);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(
                    spaceId,
                    coord,
                    locked: true,
                    frameIndex: 7),
                Is.True);
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(
                VirtualTextureSystem.TryGetPhysicalCacheForTesting(
                    spaceId,
                    out Texture2D physicalAtlasBeforeReset),
                Is.True);
            int physicalAtlasWidth = physicalAtlasBeforeReset.width;
            int physicalAtlasHeight = physicalAtlasBeforeReset.height;
            GraphicsFormat physicalAtlasFormat = physicalAtlasBeforeReset.graphicsFormat;

            VirtualTextureSystem.RequestRuntimeStateReset();

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(2));

            var commandBuffer = new CommandBuffer();
            try
            {
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.Zero);
            Assert.That(
                VirtualTextureSystem.TryGetAllocationForTesting(
                    spaceId,
                    out VTAllocatedVirtualTexture resetAllocation),
                Is.True);
            Assert.That(resetAllocation, Is.SameAs(allocation));
            Assert.That(
                VirtualTextureSystem.TryGetPhysicalCacheForTesting(
                    spaceId,
                    out Texture2D physicalAtlasAfterReset),
                Is.True);
            Assert.That(ReferenceEquals(physicalAtlasAfterReset, physicalAtlasBeforeReset), Is.False);
            Assert.That(physicalAtlasAfterReset.width, Is.EqualTo(physicalAtlasWidth));
            Assert.That(physicalAtlasAfterReset.height, Is.EqualTo(physicalAtlasHeight));
            Assert.That(physicalAtlasAfterReset.graphicsFormat, Is.EqualTo(physicalAtlasFormat));
            Assert.That(
                VirtualTextureSystem.TryGetPageTableEntryForTesting(
                    spaceId,
                    coord,
                    out VirtualTexturePageTableEntry entry),
                Is.True);
            Assert.That(entry.Fallback, Is.True);
            Assert.That(entry.ResolvedMip, Is.EqualTo(desc.MipCount - 1));
        }

        [Test]
        public void RegisterProducerAndAllocateVirtualTexture_CreateSampleableAllocationBinding()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("AllocatedVT", cachePageCount: 2, maxUploadsPerFrame: 1);
            var producer = new TestProducer();
            VTProducerHandle producerHandle = VirtualTextureSystem.RegisterProducer(desc, producer);
            VTAllocatedVirtualTexture allocation = VirtualTextureSystem.AllocateVirtualTexture(
                VTAllocationDesc.FromSpaceDesc(desc, producerHandle));
            var frameData = new ContextContainer();
            var commandBuffer = new CommandBuffer();

            try
            {
                Assert.That(producerHandle.IsValid, Is.True);
                Assert.That(allocation.IsValid, Is.True);
                Assert.That(allocation.ProducerHandle, Is.EqualTo(producerHandle));
                Assert.That(allocation.SpaceDesc, Is.EqualTo(desc));
                Assert.That(VirtualTextureSystem.TryGetAllocationForTesting(
                    allocation.SpaceId,
                    out VTAllocatedVirtualTexture storedAllocation), Is.True);
                Assert.That(storedAllocation, Is.SameAs(allocation));
                Assert.That(VirtualTextureSystem.TryGetProducerNameForTesting(
                    allocation.SpaceId,
                    out string producerName), Is.True);
                Assert.That(producerName, Is.EqualTo(nameof(TestProducer)));

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VividVirtualTextureFrameData virtualTextureFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(virtualTextureFrameData.BindingCount, Is.EqualTo(1));
                Assert.That(virtualTextureFrameData.TryGetBinding(0, out VirtualTextureSpaceBinding binding), Is.True);
                Assert.That(binding.BindingIndex, Is.EqualTo(0));
                Assert.That(binding.AllocationId, Is.EqualTo(allocation.AllocationId));
                Assert.That(binding.ProducerHandle, Is.EqualTo(producerHandle));
                Assert.That(virtualTextureFrameData.TryGetBindingForAllocation(
                    allocation.AllocationId,
                    out VirtualTextureSpaceBinding allocationBinding), Is.True);
                Assert.That(allocationBinding.SpaceId, Is.EqualTo(allocation.SpaceId));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_PopulatesBindingTable_ForMultipleAllocatedVirtualTextures()
        {
            int firstSpaceId = VirtualTextureSystem.RegisterSpace(
                CreateDesc("BindingTableA", cachePageCount: 4, maxUploadsPerFrame: 1));
            int secondSpaceId = VirtualTextureSystem.RegisterSpace(
                CreateDesc("BindingTableB", cachePageCount: 4, maxUploadsPerFrame: 1));
            var frameData = new ContextContainer();
            var commandBuffer = new CommandBuffer();

            try
            {
                Assert.That(VirtualTextureSystem.TryGetAllocationForTesting(
                    firstSpaceId,
                    out VTAllocatedVirtualTexture firstAllocation), Is.True);
                Assert.That(VirtualTextureSystem.TryGetAllocationForTesting(
                    secondSpaceId,
                    out VTAllocatedVirtualTexture secondAllocation), Is.True);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VividVirtualTextureFrameData virtualTextureFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(virtualTextureFrameData.BindingCount, Is.EqualTo(2));
                Assert.That(virtualTextureFrameData.TryGetBinding(0, out VirtualTextureSpaceBinding firstBinding), Is.True);
                Assert.That(virtualTextureFrameData.TryGetBinding(1, out VirtualTextureSpaceBinding secondBinding), Is.True);
                Assert.That(firstBinding.BindingIndex, Is.EqualTo(0));
                Assert.That(secondBinding.BindingIndex, Is.EqualTo(1));
                Assert.That(firstBinding.AllocationId, Is.EqualTo(firstAllocation.AllocationId));
                Assert.That(secondBinding.AllocationId, Is.EqualTo(secondAllocation.AllocationId));
                Assert.That(virtualTextureFrameData.TryGetBindingForAllocation(
                    secondAllocation.AllocationId,
                    out VirtualTextureSpaceBinding lookupBinding), Is.True);
                Assert.That(lookupBinding.SpaceId, Is.EqualTo(secondSpaceId));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [TestCase(50, true, 8, true)]
        [TestCase(49, true, 8, false)]
        [TestCase(50, false, 8, false)]
        [TestCase(50, true, 7, false)]
        public void FeedbackPlatformSupport_RequiresSm5ReadbackAndAllEightOutputSlots(
            int graphicsShaderLevel,
            bool supportsAsyncGpuReadback,
            int supportedRandomWriteTargetCount,
            bool expected)
        {
            Assert.That(
                VirtualTextureSystem.IsFeedbackPlatformSupported(
                    graphicsShaderLevel,
                    supportsAsyncGpuReadback,
                    supportedRandomWriteTargetCount),
                Is.EqualTo(expected));
        }

        [Test]
        public void PagePinLease_IsReferenceCountedAndRestoresOriginalLockState()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("PagePinLease", cachePageCount: 4, maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, VTProceduralPageProducer.Instance);
            var coord = new VirtualTexturePageCoord(1, 2, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(spaceId, coord, locked: false, frameIndex: 7),
                Is.True);

            Assert.That(VirtualTextureSystem.TryAcquirePagePinLease(spaceId, coord, out VTPagePinLease first), Is.True);
            Assert.That(VirtualTextureSystem.TryAcquirePagePinLease(spaceId, coord, out VTPagePinLease second), Is.True);
            Assert.That(VirtualTextureSystem.GetPagePinCountForTesting(spaceId, coord), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntry(spaceId, coord, out var pinned), Is.True);
            Assert.That(pinned.Locked, Is.True);

            first.Dispose();
            Assert.That(VirtualTextureSystem.GetPagePinCountForTesting(spaceId, coord), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntry(spaceId, coord, out pinned), Is.True);
            Assert.That(pinned.Locked, Is.True);

            second.Dispose();
            Assert.That(VirtualTextureSystem.GetPagePinCountForTesting(spaceId, coord), Is.Zero);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntry(spaceId, coord, out var released), Is.True);
            Assert.That(released.Locked, Is.False);
        }

        [Test]
        public void PageRefresh_KeepsOldMappingUntilAtomicCommitThenSwitchesOnce()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("AtomicPageRefresh", cachePageCount: 4, maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, VTProceduralPageProducer.Instance);
            var coord = new VirtualTexturePageCoord(1, 2, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(spaceId, coord, locked: false, frameIndex: 7),
                Is.True);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntry(spaceId, coord, out var oldEntry), Is.True);
            Assert.That(VirtualTextureSystem.TryGetSpaceBinding(spaceId, out var oldBinding), Is.True);
            int freeBeforeRefresh = VirtualTextureSystem.GetFreePageCountForTesting(spaceId);

            Assert.That(VirtualTextureSystem.TryQueuePageRefresh(spaceId, coord, frameIndex: 8), Is.True);
            Assert.That(VirtualTextureSystem.GetFreePageCountForTesting(spaceId), Is.EqualTo(freeBeforeRefresh - 1));
            Assert.That(VirtualTextureSystem.IsPageRefreshPending(spaceId, coord), Is.True);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntry(spaceId, coord, out var beforeCommit), Is.True);
            Assert.That(beforeCommit.Resident, Is.True);
            Assert.That(beforeCommit.PendingUpload, Is.False);
            Assert.That(beforeCommit.PhysicalPageId, Is.EqualTo(oldEntry.PhysicalPageId));
            Assert.That(VirtualTextureSystem.TryGetSpaceBinding(spaceId, out var queuedBinding), Is.True);
            Assert.That(queuedBinding.SamplingRevision, Is.EqualTo(oldBinding.SamplingRevision));

            Assert.That(VirtualTextureSystem.TryGetPendingRequests(spaceId, out var pending), Is.True);
            VTRequest refreshRequest = pending.Single(request => request.PageCoord.Equals(coord));
            Assert.That(refreshRequest.PhysicalPageId, Is.Not.EqualTo(oldEntry.PhysicalPageId));
            Assert.That(VirtualTextureSystem.CommitRequest(refreshRequest), Is.True);

            Assert.That(VirtualTextureSystem.IsPageRefreshPending(spaceId, coord), Is.False);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntry(spaceId, coord, out var committed), Is.True);
            Assert.That(committed.Resident, Is.True);
            Assert.That(committed.PendingUpload, Is.False);
            Assert.That(committed.PhysicalPageId, Is.EqualTo(refreshRequest.PhysicalPageId));
            Assert.That(committed.PhysicalPageId, Is.Not.EqualTo(oldEntry.PhysicalPageId));
            Assert.That(VirtualTextureSystem.TryGetSpaceBinding(spaceId, out var committedBinding), Is.True);
            Assert.That(committedBinding.SamplingRevision, Is.Not.EqualTo(oldBinding.SamplingRevision));
            Assert.That(
                VirtualTextureSystem.GetFreePageCountForTesting(spaceId),
                Is.EqualTo(freeBeforeRefresh - 1),
                "The old physical page must stay allocated until the page-table switch is submitted.");

            Assert.That(
                VirtualTextureSystem.TryCapturePendingPageTableUpdatesForTesting(
                    spaceId,
                    out VTPageTableScatterUpdate[] updates,
                    out int pendingVersion,
                    out bool fullUpload),
                Is.True);
            Assert.That(
                VirtualTextureSystem.CommitCapturedPageTableUpdatesForTesting(
                    spaceId,
                    unchecked(pendingVersion + 1),
                    fullUpload,
                    updates.Length),
                Is.False);
            Assert.That(
                VirtualTextureSystem.GetFreePageCountForTesting(spaceId),
                Is.EqualTo(freeBeforeRefresh - 1),
                "An aborted or stale page-table upload must not retire the old physical page.");
            Assert.That(
                VirtualTextureSystem.CommitCapturedPageTableUpdatesForTesting(
                    spaceId,
                    pendingVersion,
                    fullUpload,
                    updates.Length),
                Is.True);
            Assert.That(
                VirtualTextureSystem.GetFreePageCountForTesting(spaceId),
                Is.EqualTo(freeBeforeRefresh));
        }

        [Test]
        public void Update_SharesOneCompactedFeedbackStreamAcrossSpacesForCamera()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "SharedFeedbackA",
                cachePageCount: 4,
                maxUploadsPerFrame: 1,
                feedbackCapacity: 32));
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "SharedFeedbackB",
                cachePageCount: 8,
                maxUploadsPerFrame: 1,
                feedbackCapacity: 64));
            var cameraGameObject = new GameObject("VTSharedFeedbackCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera camera = cameraGameObject.AddComponent<Camera>();
                ContextContainer frameData = CreateFrameData(camera, frameIndex: 21);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VividVirtualTextureFrameData virtualTextureFrameData =
                    frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(virtualTextureFrameData.BindingCount, Is.EqualTo(2));
                VirtualTextureSpaceBinding first = virtualTextureFrameData.Bindings[0];
                VirtualTextureSpaceBinding second = virtualTextureFrameData.Bindings[1];
                Assert.That(second.FeedbackRequests, Is.SameAs(first.FeedbackRequests));
                Assert.That(second.FeedbackCounter, Is.SameAs(first.FeedbackCounter));
                Assert.That(second.FeedbackResidentHash, Is.SameAs(first.FeedbackResidentHash));
                Assert.That(first.FeedbackRequestCapacity, Is.EqualTo(96));
                Assert.That(second.FeedbackRequestCapacity, Is.EqualTo(96));
                Assert.That(first.FeedbackRequests.count, Is.EqualTo(96));
                Assert.That(
                    first.FeedbackResidentHashCapacity,
                    Is.EqualTo(VirtualTextureFeedbackBufferState.ResolveFeedbackHashCapacityForTesting(
                        feedbackCapacity: 96,
                        pageCapacity: 12)));
                Assert.That(second.FeedbackResidentHashCapacity, Is.EqualTo(first.FeedbackResidentHashCapacity));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(cameraGameObject);
            }
        }

        [Test]
        public void Update_KeepsCompactedFeedbackStreamsSeparateAcrossCameras()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "PerCameraFeedback",
                cachePageCount: 4,
                maxUploadsPerFrame: 1,
                feedbackCapacity: 32));
            var firstCameraObject = new GameObject("VTFeedbackCameraA");
            var secondCameraObject = new GameObject("VTFeedbackCameraB");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera firstCamera = firstCameraObject.AddComponent<Camera>();
                Camera secondCamera = secondCameraObject.AddComponent<Camera>();
                ContextContainer firstFrameData = CreateFrameData(firstCamera, frameIndex: 31);
                ContextContainer secondFrameData = CreateFrameData(secondCamera, frameIndex: 31);

                VirtualTextureSystem.Update(firstFrameData, commandBuffer);
                commandBuffer.Clear();
                VirtualTextureSystem.Update(secondFrameData, commandBuffer);

                VirtualTextureSpaceBinding firstBinding =
                    firstFrameData.Get<VividVirtualTextureFrameData>().Bindings.Single();
                VirtualTextureSpaceBinding secondBinding =
                    secondFrameData.Get<VividVirtualTextureFrameData>().Bindings.Single();
                Assert.That(secondBinding.FeedbackRequests, Is.Not.SameAs(firstBinding.FeedbackRequests));
                Assert.That(secondBinding.FeedbackCounter, Is.Not.SameAs(firstBinding.FeedbackCounter));
                Assert.That(secondBinding.FeedbackResidentHash, Is.Not.SameAs(firstBinding.FeedbackResidentHash));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(firstCameraObject);
                Object.DestroyImmediate(secondCameraObject);
            }
        }

        [Test]
        public void TryGetDefaultBinding_SkipsPrivateAllocations()
        {
            VirtualTextureSpaceDesc privateDesc = CreateDesc(
                "PrivateBinding",
                cachePageCount: 4,
                maxUploadsPerFrame: 1);
            VTProducerHandle privateProducer = VirtualTextureSystem.RegisterProducer(privateDesc, new TestProducer());
            VTAllocatedVirtualTexture privateAllocation = VirtualTextureSystem.AllocateVirtualTexture(
                new VTAllocationDesc(
                    privateDesc.SpaceName,
                    privateDesc,
                    privateProducer,
                    privateSpace: true));
            int publicSpaceId = VirtualTextureSystem.RegisterSpace(
                CreateDesc("PublicBinding", cachePageCount: 4, maxUploadsPerFrame: 1));
            var frameData = new ContextContainer();
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(frameData, commandBuffer);

                VividVirtualTextureFrameData virtualTextureFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(virtualTextureFrameData.BindingCount, Is.EqualTo(2));
                Assert.That(
                    virtualTextureFrameData.TryGetBindingForAllocation(
                        privateAllocation.AllocationId,
                        out VirtualTextureSpaceBinding privateBinding),
                    Is.True);
                Assert.That(privateBinding.PrivateSpace, Is.True);
                Assert.That(virtualTextureFrameData.TryGetDefaultBinding(out VirtualTextureSpaceBinding defaultBinding), Is.True);
                Assert.That(defaultBinding.SpaceId, Is.EqualTo(publicSpaceId));
                Assert.That(defaultBinding.PrivateSpace, Is.False);
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_DoesNotCreateFeedbackState_ForPreviewCamera()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc("PreviewCamera", cachePageCount: 2, maxUploadsPerFrame: 1));

            PreviewRenderUtility previewRenderUtility = new();
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera previewCamera = previewRenderUtility.camera;
                Assert.That(previewCamera.cameraType, Is.EqualTo(CameraType.Preview));

                ContextContainer frameData = CreateFrameData(previewCamera, frameIndex: 8);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VividVirtualTextureFrameData virtualTextureFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(virtualTextureFrameData, Is.Not.Null);
                Assert.That(virtualTextureFrameData.Bindings.Count, Is.EqualTo(1));
                Assert.That(virtualTextureFrameData.Bindings[0].HasFeedback, Is.False);
                Assert.That(virtualTextureFrameData.Bindings[0].FeedbackRequests, Is.Null);
                Assert.That(virtualTextureFrameData.Bindings[0].FeedbackCounter, Is.Null);
                Assert.That(VirtualTextureSystem.IsCameraFeedbackStateCreatedForTesting(previewCamera), Is.False);
            }
            finally
            {
                commandBuffer.Dispose();
                previewRenderUtility.Cleanup();
            }
        }

        [Test]
        public void Update_RespectsMaxUploadsPerFrameAndReportsStats()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("UploadBudget", cachePageCount: 4, maxUploadsPerFrame: 1));

            ulong highPriority = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(2, 0, 0));
            ulong lowPriority = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));

            VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.SceneView, lowPriority);
            VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, highPriority, highPriority);

            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests.Count, Is.EqualTo(1));
            Assert.That(requests[0].PageCoord, Is.EqualTo(new VirtualTexturePageCoord(2, 0, 0)));
            Assert.That(requests[0].Priority, Is.EqualTo(2));

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.ActiveSpaceCount, Is.EqualTo(1));
            Assert.That(stats.PendingUploadCount, Is.EqualTo(1));
            Assert.That(stats.FreePageCount, Is.EqualTo(2));
            Assert.That(stats.ResidentPageCount, Is.EqualTo(1));
            Assert.That(stats.EvictionCount, Is.EqualTo(0));
            Assert.That(stats.FaultCount, Is.EqualTo(3));
            Assert.That(stats.DeduplicatedRequestCount, Is.EqualTo(2));
            Assert.That(stats.FeedbackOverflowCount, Is.EqualTo(0));
            Assert.That(stats.InFlightUploadBatchCount, Is.EqualTo(0));
            Assert.That(stats.DuplicateUploadCount, Is.EqualTo(0));
            Assert.That(stats.SkippedUploadCount, Is.EqualTo(1));
            Assert.That(stats.FallbackSampleCount, Is.EqualTo(0));
        }

        [Test]
        public void Update_DoesNotReportResidentAccessFeedbackAsFaults()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "ResidentAccessStats",
                cachePageCount: 4,
                maxUploadsPerFrame: 1));
            ulong residentRoot = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 2));
            VirtualTextureSystem.InjectCompletedResidentAccessReadbackForTesting(
                CameraType.Game,
                residentRoot);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.FaultCount, Is.EqualTo(0));
            Assert.That(stats.DeduplicatedRequestCount, Is.EqualTo(1));
        }

        [Test]
        public void Update_FiltersExactResidentAndInvalidFeedbackFromResidencyCandidates()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "ResidentCandidateFilter",
                cachePageCount: 4,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1));
            ulong residentRoot = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 2));
            ulong invalidRequest = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(4, 0, 0));
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedResidentAccessReadbackForTesting(
                    CameraType.Game,
                    residentRoot);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    invalidRequest);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.GetLastResidencyCandidateCountForTesting(), Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(spaceId),
                Is.Zero);
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.Zero);
            Assert.That(VirtualTextureStatsRegistry.LastStats.DeduplicatedRequestCount, Is.EqualTo(2));
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.Zero);
        }

        [Test]
        public void Update_PrioritizesActiveViewFeedback_WhenBackgroundViewHasMoreHits()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("ActiveViewPriority", cachePageCount: 4, maxUploadsPerFrame: 1));
            ulong activeViewRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            ulong backgroundViewRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(1, 0, 0));

            var activeCameraObject = new GameObject("VTActiveViewCamera");
            var backgroundCameraObject = new GameObject("VTBackgroundViewCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera activeCamera = activeCameraObject.AddComponent<Camera>();
                Camera backgroundCamera = backgroundCameraObject.AddComponent<Camera>();

                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    backgroundCamera,
                    backgroundViewRequest,
                    backgroundViewRequest,
                    backgroundViewRequest);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(activeCamera, activeViewRequest);

                VirtualTextureSystem.Update(CreateFrameData(activeCamera, frameIndex: 29), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests.Count, Is.EqualTo(1));
            Assert.That(requests[0].PageCoord, Is.EqualTo(new VirtualTexturePageCoord(0, 0, 0)));
            Assert.That(requests[0].Priority, Is.EqualTo(1));
            Assert.That(requests[0].CameraPriority, Is.EqualTo(0));
            Assert.That(requests[0].IsActiveView, Is.True);
        }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(activeCameraObject);
                Object.DestroyImmediate(backgroundCameraObject);
            }
        }

        [Test]
        public void Update_PopulatesLayerStackBinding_ForBaseColorAndNormal()
        {
            var baseFallback = new Color32(4, 8, 12, 255);
            var normalFallback = new Color32(128, 128, 255, 255);
            var stackDesc = new VTStackDesc(
                pageSize: 128,
                borderSize: 4,
                cachePageCount: 2,
                layers: new[]
                {
                    new VTLayerDesc(
                        VTLayerSemantic.BaseColor,
                        GraphicsFormat.R8G8B8A8_UNorm,
                        sRGB: true,
                        baseFallback),
                    new VTLayerDesc(
                        VTLayerSemantic.Normal,
                        GraphicsFormat.R8G8B8A8_UNorm,
                        sRGB: false,
                        normalFallback),
                },
                maxUploadsPerFrame: 1,
                feedbackCapacity: 32);
            var desc = new VirtualTextureSpaceDesc("LayerBinding", 4, 4, 3, stackDesc);
            int spaceId = VirtualTextureSystem.RegisterSpace(desc);
            var frameData = new ContextContainer();
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(frameData, commandBuffer);

                VirtualTextureSpaceBinding binding = frameData.Get<VividVirtualTextureFrameData>().Bindings.Single();
                Assert.That(binding.SpaceId, Is.EqualTo(spaceId));
                AssertPhysicalAtlas(binding.PhysicalCache, desc, stackDesc.LayerCount);
                Assert.That(binding.ShaderParams.LayerCount, Is.EqualTo(2));
                Assert.That(binding.ShaderParams.BaseColorLayerIndex, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.NormalLayerIndex, Is.EqualTo(1));
                Assert.That(binding.ShaderParams.Layer0SRGB, Is.EqualTo(1));
                Assert.That(binding.ShaderParams.Layer1SRGB, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.PhysicalGroup0LayerCount, Is.EqualTo(2));
                Assert.That(binding.ShaderParams.PhysicalGroup1LayerCount, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.Layer0PhysicalGroup, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.Layer1PhysicalGroup, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.Layer0PhysicalLayerIndex, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.Layer1PhysicalLayerIndex, Is.EqualTo(1));
                Assert.That(binding.LayerFallbacks[0], Is.EqualTo(ToVector(baseFallback)));
                Assert.That(binding.LayerFallbacks[1], Is.EqualTo(ToVector(normalFallback)));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_BindsPhysicalCachesAndShaderParams_ForSplitPhysicalGroups()
        {
            var stackDesc = new VTStackDesc(
                pageSize: 64,
                borderSize: 2,
                cachePageCount: 3,
                layers: new[]
                {
                    new VTLayerDesc(
                        VTLayerSemantic.BaseColor,
                        GraphicsFormat.R8G8B8A8_UNorm,
                        sRGB: true,
                        new Color32(0, 0, 0, 255),
                        physicalGroup: 0),
                    new VTLayerDesc(
                        VTLayerSemantic.Normal,
                        GraphicsFormat.R8G8B8A8_UNorm,
                        sRGB: false,
                        new Color32(128, 128, 255, 255),
                        physicalGroup: 1),
                },
                maxUploadsPerFrame: 1,
                feedbackCapacity: 32);
            var desc = new VirtualTextureSpaceDesc("SplitPhysicalBinding", 4, 4, 3, stackDesc);
            VirtualTextureSystem.RegisterSpace(desc);
            var frameData = new ContextContainer();
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(frameData, commandBuffer);

                VirtualTextureSpaceBinding binding = frameData.Get<VividVirtualTextureFrameData>().Bindings.Single();
                Assert.That(binding.PhysicalCaches.Count, Is.EqualTo(2));
                Assert.That(binding.PhysicalCaches[0], Is.Not.Null);
                Assert.That(binding.PhysicalCaches[1], Is.Not.Null);
                Assert.That(ReferenceEquals(binding.PhysicalCaches[0], binding.PhysicalCaches[1]), Is.False);
                AssertPhysicalAtlas(binding.PhysicalCaches[0], desc, groupLayerCount: 1);
                AssertPhysicalAtlas(binding.PhysicalCaches[1], desc, groupLayerCount: 1);
                Assert.That(binding.ShaderParams.PhysicalGroup0LayerCount, Is.EqualTo(1));
                Assert.That(binding.ShaderParams.PhysicalGroup1LayerCount, Is.EqualTo(1));
                Assert.That(binding.ShaderParams.Layer0PhysicalGroup, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.Layer1PhysicalGroup, Is.EqualTo(1));
                Assert.That(binding.ShaderParams.Layer0PhysicalLayerIndex, Is.EqualTo(0));
                Assert.That(binding.ShaderParams.Layer1PhysicalLayerIndex, Is.EqualTo(0));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_MergesBackgroundViewFeedback_DuringActiveCameraUpdate()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("ViewFeedbackIsolation", cachePageCount: 4, maxUploadsPerFrame: 2));
            ulong backgroundViewRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(1, 0, 0));

            var activeCameraObject = new GameObject("VTActiveIsolationCamera");
            var backgroundCameraObject = new GameObject("VTBackgroundIsolationCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera activeCamera = activeCameraObject.AddComponent<Camera>();
                Camera backgroundCamera = backgroundCameraObject.AddComponent<Camera>();

                VirtualTextureSystem.InjectCompletedReadbackForTesting(backgroundCamera, backgroundViewRequest);
                VirtualTextureSystem.Update(CreateFrameData(activeCamera, frameIndex: 31), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var activeRequests), Is.True);
                Assert.That(activeRequests.Count, Is.EqualTo(1));
                Assert.That(activeRequests[0].PageCoord, Is.EqualTo(new VirtualTexturePageCoord(1, 0, 0)));
                Assert.That(VirtualTextureStatsRegistry.LastStats.FaultCount, Is.EqualTo(1));

                VirtualTextureSystem.Update(CreateFrameData(backgroundCamera, frameIndex: 32), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var backgroundRequests), Is.True);
                Assert.That(backgroundRequests.Count, Is.EqualTo(1));
                Assert.That(backgroundRequests[0].PageCoord, Is.EqualTo(new VirtualTexturePageCoord(1, 0, 0)));
                Assert.That(VirtualTextureStatsRegistry.LastStats.FaultCount, Is.EqualTo(0));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(activeCameraObject);
                Object.DestroyImmediate(backgroundCameraObject);
            }
        }

        [Test]
        public void Update_ReportsFeedbackOverflowAndFallbackSamples_WhenReadbackCountersIncludeDebugValues()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("FeedbackCounters", cachePageCount: 2, maxUploadsPerFrame: 1));
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    CameraType.Game,
                    3,
                    11,
                    requestKey);
                VirtualTextureSystem.Update(frameData, commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.FaultCount, Is.EqualTo(1));
            Assert.That(stats.FeedbackOverflowCount, Is.EqualTo(3));
            Assert.That(stats.FallbackSampleCount, Is.EqualTo(11));
            Assert.That(stats.AdaptiveMipBias, Is.EqualTo(0.5f));
            Assert.That(frameData.Get<VividVirtualTextureFrameData>().AdaptiveMipBias, Is.EqualTo(0.5f));
            Assert.That(VirtualTextureSystem.GetAdaptiveMipBiasForTesting(), Is.EqualTo(0.5f));
        }

        [Test]
        public void Update_AppliesFeedbackPressureOnlyToItsPhysicalPool()
        {
            int pressuredSpaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "PressuredAdaptivePool",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            int stableSpaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "StableAdaptivePool",
                cachePageCount: 3,
                maxUploadsPerFrame: 1));
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(
                pressuredSpaceId,
                new VirtualTexturePageCoord(0, 0, 0));
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    CameraType.Game,
                    feedbackOverflowCount: 3,
                    fallbackSampleCount: 11,
                    requestKey);
                VirtualTextureSystem.Update(frameData, commandBuffer);

                float fallbackMipBias = frameData.Get<VividVirtualTextureFrameData>().AdaptiveMipBias;
                Assert.That(
                    VirtualTextureSystem.ResolveAdaptiveMipBias(pressuredSpaceId, fallbackMipBias),
                    Is.EqualTo(0.5f));
                Assert.That(
                    VirtualTextureSystem.ResolveAdaptiveMipBias(stableSpaceId, fallbackMipBias),
                    Is.Zero);
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_EqualQualitySpaceKeepsZeroBiasUnderFeedbackPressure()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "EqualQualityAdaptivePool",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            VirtualTextureSystem.SetAdaptiveMipBiasEnabled(spaceId, false);
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0));
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    CameraType.Game,
                    feedbackOverflowCount: 3,
                    fallbackSampleCount: 11,
                    requestKey);
                VirtualTextureSystem.Update(frameData, commandBuffer);

                float fallbackMipBias = frameData.Get<VividVirtualTextureFrameData>().AdaptiveMipBias;
                Assert.That(fallbackMipBias, Is.Zero);
                Assert.That(
                    VirtualTextureSystem.ResolveAdaptiveMipBias(spaceId, fallbackMipBias),
                    Is.Zero);
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_AppliesDebugMipBiasOverride_WithoutFreezingAdaptiveController()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "FixedAdaptiveMipBias",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(0, 0, 0));
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                VividRenderingDebugDisplaySettings.Data.virtualTextureAdaptiveMipBiasOverride = 2f;
                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    CameraType.Game,
                    1,
                    0,
                    requestKey);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                Assert.That(VirtualTextureStatsRegistry.LastStats.AdaptiveMipBias, Is.EqualTo(2f));
                Assert.That(
                    frameData.Get<VividVirtualTextureFrameData>().AdaptiveMipBias,
                    Is.EqualTo(2f));
                Assert.That(VirtualTextureSystem.GetAdaptiveMipBiasForTesting(), Is.EqualTo(0.5f));
            }
            finally
            {
                VividRenderingDebugDisplaySettings.Data.virtualTextureAdaptiveMipBiasOverride =
                    VividRenderingDebugSettingsData.DefaultVirtualTextureAdaptiveMipBiasOverride;
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_ZeroDebugFeedbackPressureOverrides_SuppressMeasuredPressureWithoutReplacingStats()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "FeedbackPressureOverrides",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                VividRenderingDebugDisplaySettings.Data.virtualTextureFeedbackOverflowCountOverride = 0;
                VividRenderingDebugDisplaySettings.Data.virtualTextureFallbackSampleCountOverride = 0;
                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    CameraType.Game,
                    3,
                    11);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
                Assert.That(stats.FeedbackOverflowCount, Is.EqualTo(3));
                Assert.That(stats.FallbackSampleCount, Is.EqualTo(11));
                Assert.That(stats.AdaptiveMipBias, Is.Zero);
                Assert.That(frameData.Get<VividVirtualTextureFrameData>().AdaptiveMipBias, Is.Zero);
                Assert.That(VirtualTextureSystem.GetAdaptiveMipBiasForTesting(), Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveFeedbackOverflowInputCount, Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveFallbackSampleInputCount, Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredFeedbackOverflowCount, Is.EqualTo(3));
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredFallbackSampleCount, Is.EqualTo(11));
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredFaultOverflowCount, Is.EqualTo(3));
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredResidentOverflowCount, Is.Zero);
                Assert.That(
                    VirtualTextureSystem.AdaptiveMeasuredNonResidentFallbackSampleCount,
                    Is.EqualTo(11));
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredResidentFallbackSampleCount, Is.Zero);
                Assert.That(
                    VirtualTextureSystem.AdaptiveMeasuredWeightedResolvedSampleCount,
                    Is.EqualTo(11));
                Assert.That(VirtualTextureSystem.AdaptiveFeedbackOverflowPressure, Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveFallbackPressure, Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveTotalPressure, Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveTargetMipBias, Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveFeedbackMeasurementWasFresh, Is.True);
                Assert.That(VirtualTextureSystem.AdaptiveLastFreshFeedbackOverflowCount, Is.EqualTo(3));
                Assert.That(VirtualTextureSystem.AdaptiveLastFreshFallbackSampleCount, Is.EqualTo(11));
                Assert.That(VirtualTextureSystem.AdaptiveLastFreshFaultOverflowCount, Is.EqualTo(3));
                Assert.That(VirtualTextureSystem.AdaptiveLastFreshResidentOverflowCount, Is.Zero);
                Assert.That(
                    VirtualTextureSystem.AdaptiveLastFreshNonResidentFallbackSampleCount,
                    Is.EqualTo(11));
                Assert.That(VirtualTextureSystem.AdaptiveLastFreshResidentFallbackSampleCount, Is.Zero);
                Assert.That(
                    VirtualTextureSystem.AdaptiveLastFreshWeightedResolvedSampleCount,
                    Is.EqualTo(11));
                Assert.That(VirtualTextureSystem.FeedbackRequestReadbackErrorCount, Is.Zero);
                Assert.That(VirtualTextureSystem.FeedbackCounterReadbackErrorCount, Is.Zero);
            }
            finally
            {
                VividRenderingDebugDisplaySettings.Data.virtualTextureFeedbackOverflowCountOverride =
                    VividRenderingDebugSettingsData.DefaultVirtualTextureFeedbackOverflowCountOverride;
                VividRenderingDebugDisplaySettings.Data.virtualTextureFallbackSampleCountOverride =
                    VividRenderingDebugSettingsData.DefaultVirtualTextureFallbackSampleCountOverride;
                commandBuffer.Dispose();
            }
        }

        [TestCase(1, -1)]
        [TestCase(-1, int.MaxValue)]
        public void Update_PositiveDebugFeedbackPressureOverrides_DriveAdaptiveBiasWithoutReplacingStats(
            int feedbackOverflowCountOverride,
            int fallbackSampleCountOverride)
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "InjectedFeedbackPressure",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            var commandBuffer = new CommandBuffer();
            var frameData = new ContextContainer();

            try
            {
                VividRenderingDebugDisplaySettings.Data.virtualTextureFeedbackOverflowCountOverride =
                    feedbackOverflowCountOverride;
                VividRenderingDebugDisplaySettings.Data.virtualTextureFallbackSampleCountOverride =
                    fallbackSampleCountOverride;

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
                Assert.That(stats.FeedbackOverflowCount, Is.Zero);
                Assert.That(stats.FallbackSampleCount, Is.Zero);
                Assert.That(stats.AdaptiveMipBias, Is.EqualTo(0.5f));
                Assert.That(
                    frameData.Get<VividVirtualTextureFrameData>().AdaptiveMipBias,
                    Is.EqualTo(0.5f));
                Assert.That(VirtualTextureSystem.GetAdaptiveMipBiasForTesting(), Is.EqualTo(0.5f));
            }
            finally
            {
                VividRenderingDebugDisplaySettings.Data.virtualTextureFeedbackOverflowCountOverride =
                    VividRenderingDebugSettingsData.DefaultVirtualTextureFeedbackOverflowCountOverride;
                VividRenderingDebugDisplaySettings.Data.virtualTextureFallbackSampleCountOverride =
                    VividRenderingDebugSettingsData.DefaultVirtualTextureFallbackSampleCountOverride;
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_CarriesFeedbackConsumedByLaterCameraUpdateIntoNextControllerFrame()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "DeferredAdaptiveFeedback",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            var cameraGameObject = new GameObject("DeferredAdaptiveFeedbackCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera camera = cameraGameObject.AddComponent<Camera>();
                ContextContainer firstFrameData = CreateFrameData(camera, frameIndex: 17);

                VirtualTextureSystem.Update(firstFrameData, commandBuffer);
                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    CameraType.Game,
                    feedbackOverflowCount: 3,
                    fallbackSampleCount: 11);
                VirtualTextureSystem.Update(firstFrameData, commandBuffer);

                Assert.That(VirtualTextureSystem.GetAdaptiveMipBiasForTesting(), Is.Zero);
                Assert.That(VirtualTextureSystem.AdaptiveFeedbackMeasurementWasFresh, Is.False);

                ContextContainer nextFrameData = CreateFrameData(camera, frameIndex: 18);
                VirtualTextureSystem.Update(nextFrameData, commandBuffer);

                Assert.That(VirtualTextureSystem.GetAdaptiveMipBiasForTesting(), Is.EqualTo(0.5f));
                Assert.That(VirtualTextureSystem.AdaptiveFeedbackMeasurementWasFresh, Is.True);
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredFeedbackOverflowCount, Is.EqualTo(3));
                Assert.That(VirtualTextureSystem.AdaptiveMeasuredFallbackSampleCount, Is.EqualTo(11));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(cameraGameObject);
            }
        }

        [Test]
        public void Update_SchedulesNeighborPrefetchWithinUploadBudget_WhenEnabled()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "NeighborPrefetch",
                cachePageCount: 8,
                maxUploadsPerFrame: 3,
                neighborPrefetchCount: 2));
            var requestedCoord = new VirtualTexturePageCoord(1, 1, 0);
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, requestedCoord);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests.Count, Is.EqualTo(3));
            Assert.That(requests.Any(request => request.PageCoord.Equals(requestedCoord) && request.Priority == 1), Is.True);
            Assert.That(requests.Any(request => request.PageCoord.Equals(new VirtualTexturePageCoord(0, 1, 0)) && request.Priority == 0), Is.True);
            Assert.That(requests.Any(request => request.PageCoord.Equals(new VirtualTexturePageCoord(2, 1, 0)) && request.Priority == 0), Is.True);

            VirtualTextureStats stats = VirtualTextureStatsRegistry.LastStats;
            Assert.That(stats.PrefetchRequestCount, Is.EqualTo(2));
            Assert.That(stats.PendingMipGapSampleCount, Is.EqualTo(1));
            Assert.That(stats.PendingMipGapSum, Is.EqualTo(2));
            Assert.That(stats.PendingMipGapMax, Is.EqualTo(2));
            Assert.That(stats.PendingMipGapAverage, Is.EqualTo(2f));
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(spaceId),
                Is.EqualTo(1));
        }

        [Test]
        public void Update_KeepsPendingResidencyCandidateEligibleForNeighborPrefetch()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "PendingCandidatePrefetch",
                cachePageCount: 6,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1));
            var requestedCoord = new VirtualTexturePageCoord(1, 1, 0);
            Assert.That(
                VirtualTextureSystem.TryQueuePageResident(
                    spaceId,
                    requestedCoord,
                    locked: false,
                    frameIndex: 0),
                Is.True);
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, requestedCoord));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.GetLastResidencyCandidateCountForTesting(), Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(spaceId),
                Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.EqualTo(1));
        }

        [Test]
        public void Update_RechecksExactResidentStateBeforePrefetchAfterSharedAttach()
        {
            VirtualTextureSpaceDesc firstDesc = CreateDesc(
                "SharedAttachSource",
                cachePageCount: 8,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1);
            VirtualTextureSpaceDesc secondDesc = CreateDesc(
                "SharedAttachTarget",
                cachePageCount: 8,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1);
            int firstSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                firstDesc,
                VTProceduralPageProducer.Instance);
            int secondSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                secondDesc,
                VTProceduralPageProducer.Instance);
            var sharedCoord = new VirtualTexturePageCoord(1, 0, 1);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(
                    firstSpaceId,
                    sharedCoord,
                    locked: false,
                    frameIndex: 0),
                Is.True);
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(secondSpaceId), Is.EqualTo(1));
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(secondSpaceId, sharedCoord));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.GetLastResidencyCandidateCountForTesting(), Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(secondSpaceId),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(secondSpaceId),
                Is.Zero);
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(secondSpaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(secondSpaceId), Is.Zero);
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.Zero);
        }

        [Test]
        public void Update_UsesReturnedResidencyBudgetForMissingSeedAfterPrefetchQuotaIsExhausted()
        {
            VirtualTextureSpaceDesc sourceDesc = CreateDesc(
                "ReturnedBudgetSource",
                cachePageCount: 8,
                maxUploadsPerFrame: 4,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 3);
            VirtualTextureSpaceDesc warmupDesc = CreateDesc(
                "ReturnedBudgetWarmup",
                cachePageCount: 8,
                maxUploadsPerFrame: 4,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 3);
            VirtualTextureSpaceDesc attachedDesc = CreateDesc(
                "ReturnedBudgetAttached",
                cachePageCount: 8,
                maxUploadsPerFrame: 4,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 3);
            VirtualTextureSpaceDesc missingDesc = CreateDesc(
                "ReturnedBudgetMissing",
                cachePageCount: 8,
                maxUploadsPerFrame: 4,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 3);
            int sourceSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                sourceDesc,
                VTProceduralPageProducer.Instance);
            int warmupSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                warmupDesc,
                VTProceduralPageProducer.Instance);
            int attachedSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                attachedDesc,
                VTProceduralPageProducer.Instance);
            int missingSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                missingDesc,
                VTProceduralPageProducer.Instance);
            var warmupCoord = new VirtualTexturePageCoord(0, 0, 0);
            var attachedCoord = new VirtualTexturePageCoord(1, 0, 1);
            var missingCoord = new VirtualTexturePageCoord(3, 3, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(
                    sourceSpaceId,
                    attachedCoord,
                    locked: false,
                    frameIndex: 0),
                Is.True);
            var firstCameraObject = new GameObject("VTReturnedBudgetCameraA");
            var secondCameraObject = new GameObject("VTReturnedBudgetCameraB");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera firstCamera = firstCameraObject.AddComponent<Camera>();
                Camera secondCamera = secondCameraObject.AddComponent<Camera>();
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 3,
                    maxPrefetchAllocationsPerFrame: 1,
                    maxPageUploadsPerFrame: 8,
                    maxUploadBytesPerFrame: int.MaxValue);

                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    firstCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(warmupSpaceId, warmupCoord));
                VirtualTextureSystem.Update(CreateFrameData(firstCamera, frameIndex: 73), commandBuffer);

                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(warmupSpaceId), Is.EqualTo(2));
                Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.EqualTo(1));

                commandBuffer.Clear();
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    secondCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(attachedSpaceId, attachedCoord),
                    VirtualTextureFeedbackProcessor.EncodeKey(missingSpaceId, missingCoord));
                VirtualTextureSystem.Update(CreateFrameData(secondCamera, frameIndex: 73), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(firstCameraObject);
                Object.DestroyImmediate(secondCameraObject);
            }

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(attachedSpaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(missingSpaceId), Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                missingSpaceId,
                missingCoord,
                out VirtualTexturePageTableEntry missingEntry), Is.True);
            Assert.That(missingEntry.PendingUpload, Is.True);
            Assert.That(missingEntry.Resident, Is.False);
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.EqualTo(2));
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(attachedSpaceId),
                Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(missingSpaceId),
                Is.EqualTo(1));
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.Zero);
        }

        [Test]
        public void Update_AttachesMissingPrefetchSeedWhenSharedPoolIsFull()
        {
            VirtualTextureSpaceDesc sourceDesc = CreateDesc(
                "FullPoolAttachSource",
                cachePageCount: 3,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 1);
            VirtualTextureSpaceDesc highPriorityDesc = CreateDesc(
                "FullPoolAttachHighPriority",
                cachePageCount: 3,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 1);
            VirtualTextureSpaceDesc lowPriorityDesc = CreateDesc(
                "FullPoolAttachLowPriority",
                cachePageCount: 3,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1,
                maxResidencyAllocationsPerFrame: 1);
            int sourceSpaceId = VirtualTextureSystem.RegisterAddressSpace(
                sourceDesc,
                VTProceduralPageProducer.Instance);
            int highPrioritySpaceId = VirtualTextureSystem.RegisterAddressSpace(
                highPriorityDesc,
                VTProceduralPageProducer.Instance);
            int lowPrioritySpaceId = VirtualTextureSystem.RegisterAddressSpace(
                lowPriorityDesc,
                VTProceduralPageProducer.Instance);
            var highPriorityCoord = new VirtualTexturePageCoord(0, 0, 1);
            var lowPriorityCoord = new VirtualTexturePageCoord(3, 3, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(
                    sourceSpaceId,
                    highPriorityCoord,
                    locked: false,
                    frameIndex: 0),
                Is.True);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(
                    sourceSpaceId,
                    lowPriorityCoord,
                    locked: false,
                    frameIndex: 0),
                Is.True);
            Assert.That(VirtualTextureSystem.GetFreePageCountForTesting(sourceSpaceId), Is.Zero);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 1,
                    maxPrefetchAllocationsPerFrame: 1,
                    maxPageUploadsPerFrame: 4,
                    maxUploadBytesPerFrame: int.MaxValue);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(highPrioritySpaceId, highPriorityCoord),
                    VirtualTextureFeedbackProcessor.EncodeKey(lowPrioritySpaceId, lowPriorityCoord));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(sourceSpaceId), Is.EqualTo(3));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(highPrioritySpaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(lowPrioritySpaceId), Is.EqualTo(2));
            Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(lowPrioritySpaceId), Is.Zero);
            Assert.That(VirtualTextureSystem.TryGetPageTableEntryForTesting(
                lowPrioritySpaceId,
                lowPriorityCoord,
                out VirtualTexturePageTableEntry lowPriorityEntry), Is.True);
            Assert.That(lowPriorityEntry.Resident, Is.True);
            Assert.That(lowPriorityEntry.PendingUpload, Is.False);
            Assert.That(VirtualTextureSystem.GetFreePageCountForTesting(sourceSpaceId), Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.EqualTo(2));
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(highPrioritySpaceId),
                Is.Zero);
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(lowPrioritySpaceId),
                Is.EqualTo(1));
            Assert.That(VirtualTextureStatsRegistry.LastStats.EvictionCount, Is.Zero);
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.Zero);
        }

        [Test]
        public void Update_RespectsPerSpacePrefetchAllocationBudget()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "SpacePrefetchBudget",
                cachePageCount: 8,
                maxUploadsPerFrame: 4,
                neighborPrefetchCount: 2,
                maxResidencyAllocationsPerFrame: 4,
                maxPrefetchAllocationsPerFrame: 1));
            var requestedCoord = new VirtualTexturePageCoord(1, 1, 0);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 4,
                    maxPrefetchAllocationsPerFrame: 0,
                    maxPageUploadsPerFrame: 4,
                    maxUploadBytesPerFrame: int.MaxValue);
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, requestedCoord));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests, Has.Count.EqualTo(2));
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.EqualTo(1));
        }

        [Test]
        public void Update_SharesGlobalPrefetchAllocationBudgetAcrossCamerasInSameFrame()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "GlobalPrefetchBudget",
                cachePageCount: 8,
                maxUploadsPerFrame: 6,
                neighborPrefetchCount: 2,
                maxResidencyAllocationsPerFrame: 6));
            var firstCameraObject = new GameObject("VTGlobalPrefetchCameraA");
            var secondCameraObject = new GameObject("VTGlobalPrefetchCameraB");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera firstCamera = firstCameraObject.AddComponent<Camera>();
                Camera secondCamera = secondCameraObject.AddComponent<Camera>();
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 6,
                    maxPrefetchAllocationsPerFrame: 1,
                    maxPageUploadsPerFrame: 6,
                    maxUploadBytesPerFrame: int.MaxValue);

                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    firstCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(
                        spaceId,
                        new VirtualTexturePageCoord(1, 1, 0)));
                VirtualTextureSystem.Update(CreateFrameData(firstCamera, frameIndex: 73), commandBuffer);

                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));
                Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.EqualTo(1));

                commandBuffer.Clear();
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    secondCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(
                        spaceId,
                        new VirtualTexturePageCoord(3, 3, 0)));
                VirtualTextureSystem.Update(CreateFrameData(secondCamera, frameIndex: 73), commandBuffer);

                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(3));
                Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.Zero);
                Assert.That(
                    VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                    Is.EqualTo(1));
                Assert.That(
                    VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                    Is.Zero);
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(firstCameraObject);
                Object.DestroyImmediate(secondCameraObject);
            }
        }

        [Test]
        public void Update_SharesGlobalResidencyBudgetAcrossCamerasAndRestoresItNextFrame()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "GlobalResidencyBudget",
                cachePageCount: 6,
                maxUploadsPerFrame: 6,
                maxResidencyAllocationsPerFrame: 6));
            var firstCameraObject = new GameObject("VTGlobalResidencyCameraA");
            var secondCameraObject = new GameObject("VTGlobalResidencyCameraB");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera firstCamera = firstCameraObject.AddComponent<Camera>();
                Camera secondCamera = secondCameraObject.AddComponent<Camera>();
                var firstCoord = new VirtualTexturePageCoord(0, 0, 0);
                var secondCoord = new VirtualTexturePageCoord(3, 3, 0);
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 1,
                    maxPrefetchAllocationsPerFrame: 0,
                    maxPageUploadsPerFrame: 6,
                    maxUploadBytesPerFrame: int.MaxValue);

                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    firstCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, firstCoord));
                VirtualTextureSystem.Update(CreateFrameData(firstCamera, frameIndex: 73), commandBuffer);
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));

                commandBuffer.Clear();
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    secondCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, secondCoord));
                VirtualTextureSystem.Update(CreateFrameData(secondCamera, frameIndex: 73), commandBuffer);
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(1));

                commandBuffer.Clear();
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    secondCamera,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, secondCoord));
                VirtualTextureSystem.Update(CreateFrameData(secondCamera, frameIndex: 74), commandBuffer);
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.EqualTo(2));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(firstCameraObject);
                Object.DestroyImmediate(secondCameraObject);
            }
        }

        [Test]
        public void Update_ColdStartPrefetchesNeighborsAtRequestedMip()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "RefinementNeighborPrefetch",
                cachePageCount: 8,
                maxUploadsPerFrame: 3,
                neighborPrefetchCount: 2,
                virtualPageCountX: 8,
                virtualPageCountY: 8,
                mipCount: 4));
            var sourceCoord = new VirtualTexturePageCoord(5, 5, 0);
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, sourceCoord);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                    spaceId,
                    out var refinementRequests), Is.True);
                Assert.That(refinementRequests, Has.Count.EqualTo(3));
                Assert.That(refinementRequests.All(request => request.PageCoord.Mip == 0), Is.True);
                Assert.That(refinementRequests.Any(
                    request => request.PageCoord.Equals(sourceCoord) && request.Priority == 1), Is.True);
                Assert.That(refinementRequests.Any(
                    request => request.PageCoord.Equals(new VirtualTexturePageCoord(4, 5, 0))
                               && request.Priority == 0), Is.True);
                Assert.That(refinementRequests.Any(
                    request => request.PageCoord.Equals(new VirtualTexturePageCoord(6, 5, 0))
                               && request.Priority == 0), Is.True);

                VirtualTextureUploadRequest sourceRequest = refinementRequests.Single(
                    request => request.PageCoord.Equals(sourceCoord));
                Assert.That(VirtualTextureSystem.CommitUpload(sourceRequest), Is.True);

                commandBuffer.Clear();
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(
                spaceId,
                out var refinedRequests), Is.True);
            Assert.That(refinedRequests, Has.Count.EqualTo(2));
            Assert.That(refinedRequests.Any(
                request => request.PageCoord.Equals(sourceCoord)), Is.False);
            Assert.That(refinedRequests.Any(
                request => request.PageCoord.Equals(new VirtualTexturePageCoord(4, 5, 0))
                           && request.Priority == 0), Is.True);
            Assert.That(refinedRequests.Any(
                request => request.PageCoord.Equals(new VirtualTexturePageCoord(6, 5, 0))
                           && request.Priority == 0), Is.True);
        }

        [Test]
        public void Update_MergesDemandRefinementSeedsBeforePrefetch()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "MergedDemandPrefetchSeed",
                cachePageCount: 8,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1,
                virtualPageCountX: 64,
                virtualPageCountY: 64,
                mipCount: 7,
                maxResidencyAllocationsPerFrame: 2));
            var firstSource = new VirtualTexturePageCoord(4, 4, 0);
            var secondSource = new VirtualTexturePageCoord(5, 5, 0);
            // The mip-6 bootstrap root gives both requests a gap of six. Cold-start
            // refinement advances four levels, so both sources merge at mip 2.
            var mergedSeed = new VirtualTexturePageCoord(1, 1, 2);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, firstSource),
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, secondSource));
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.GetLastResidencyCandidateCountForTesting(), Is.EqualTo(2));
            Assert.That(
                VirtualTextureSystem.GetLastDemandPrefetchCandidateCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetLastPrefetchCandidateProcessCountForTesting(),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId),
                Is.EqualTo(1));
            Assert.That(
                VirtualTextureSystem.GetPrefetchCandidateProcessCallCountForTesting(spaceId),
                Is.EqualTo(1));
            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests, Has.Count.EqualTo(2));
            Assert.That(requests.Any(request => request.PageCoord.Equals(mergedSeed)), Is.True);
            Assert.That(requests.All(request => request.PageCoord.Mip == mergedSeed.Mip), Is.True);
            Assert.That(requests.Any(request => request.PageCoord.Equals(firstSource)), Is.False);
            Assert.That(requests.Any(request => request.PageCoord.Equals(secondSource)), Is.False);
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.EqualTo(1));
        }

        [Test]
        public void Update_DoesNotEvictDemandPagesForNeighborPrefetch_WhenPoolIsFull()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "FullPoolPrefetch",
                cachePageCount: 2,
                maxUploadsPerFrame: 3,
                neighborPrefetchCount: 2));
            var requestedCoord = new VirtualTexturePageCoord(1, 1, 0);
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, requestedCoord);
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests.Count, Is.EqualTo(1));
            Assert.That(requests[0].PageCoord, Is.EqualTo(requestedCoord));
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.Zero);
            Assert.That(VirtualTextureStatsRegistry.LastStats.EvictionCount, Is.Zero);
        }

        [Test]
        public void Update_BiasesNeighborPrefetchTowardFeedbackMotion_WhenCentroidMoves()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "MotionPrefetch",
                cachePageCount: 8,
                maxUploadsPerFrame: 2,
                neighborPrefetchCount: 1));
            ulong firstKey = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(1, 1, 0));
            ulong secondKey = VirtualTextureFeedbackProcessor.EncodeKey(
                spaceId,
                new VirtualTexturePageCoord(2, 1, 0));
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, firstKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, secondKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
            }
            finally
            {
                commandBuffer.Dispose();
            }

            Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var requests), Is.True);
            Assert.That(requests.Any(request => request.PageCoord.Equals(new VirtualTexturePageCoord(3, 1, 0))), Is.True);
            Assert.That(VirtualTextureStatsRegistry.LastStats.PrefetchRequestCount, Is.EqualTo(1));
        }

        [Test]
        public void DisplayStats_UsesFocusedViewSnapshot_WhenLastRenderedCameraDiffers()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("FocusedStats", cachePageCount: 4, maxUploadsPerFrame: 2));
            ulong focusedRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            ulong backgroundRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(1, 0, 0));

            var focusedCameraObject = new GameObject("VTFocusedStatsCamera");
            var backgroundCameraObject = new GameObject("VTBackgroundStatsCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera focusedCamera = focusedCameraObject.AddComponent<Camera>();
                Camera backgroundCamera = backgroundCameraObject.AddComponent<Camera>();

                VirtualTextureStatsRegistry.SetFocusedViewOverrideForTesting(
                    VirtualTextureViewId.FromCamera(focusedCamera),
                    focusedCamera.cameraType);

                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    focusedCamera,
                    1,
                    3,
                    focusedRequest);
                VirtualTextureSystem.Update(CreateFrameData(focusedCamera, frameIndex: 41), commandBuffer);

                VirtualTextureStats focusedStats = VirtualTextureStatsRegistry.DisplayStats;
                Assert.That(focusedStats.ViewId, Is.EqualTo(VirtualTextureViewId.FromCamera(focusedCamera)));
                Assert.That(focusedStats.ViewLabel, Does.Contain("VTFocusedStatsCamera"));
                Assert.That(focusedStats.CameraFrameIndex, Is.EqualTo(41));
                Assert.That(focusedStats.RenderSizeLabel, Is.EqualTo("512 x 512"));
                Assert.That(focusedStats.PixelSizeLabel, Is.EqualTo("512 x 512"));
                Assert.That(focusedStats.FeedbackSupported, Is.True);
                Assert.That(focusedStats.FeedbackCapacity, Is.EqualTo(32));
                Assert.That(focusedStats.FaultCount, Is.EqualTo(1));
                Assert.That(focusedStats.DeduplicatedRequestCount, Is.EqualTo(1));
                Assert.That(focusedStats.FeedbackOverflowCount, Is.EqualTo(1));
                Assert.That(focusedStats.FallbackSampleCount, Is.EqualTo(3));

                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    backgroundCamera,
                    backgroundRequest,
                    backgroundRequest);
                VirtualTextureSystem.Update(CreateFrameData(backgroundCamera, frameIndex: 42), commandBuffer);

                Assert.That(VirtualTextureStatsRegistry.LastStats.FaultCount, Is.EqualTo(2));

                VirtualTextureStats displayStats = VirtualTextureStatsRegistry.DisplayStats;
                Assert.That(displayStats.ViewId, Is.EqualTo(VirtualTextureViewId.FromCamera(focusedCamera)));
                Assert.That(displayStats.CameraFrameIndex, Is.EqualTo(41));
                Assert.That(displayStats.FaultCount, Is.EqualTo(1));
                Assert.That(displayStats.FallbackSampleCount, Is.EqualTo(3));
            }
            finally
            {
                VirtualTextureStatsRegistry.ClearFocusedViewOverrideForTesting();
                commandBuffer.Dispose();
                Object.DestroyImmediate(focusedCameraObject);
                Object.DestroyImmediate(backgroundCameraObject);
            }
        }

        [Test]
        public void DisplayStats_UsesSelectedCameraSnapshot_WhenStatsSourceIsSelectedCamera()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("SelectedStats", cachePageCount: 4, maxUploadsPerFrame: 2));
            ulong selectedRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            ulong backgroundRequest = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(1, 0, 0));

            var selectedCameraObject = new GameObject("VTSelectedStatsCamera");
            var backgroundCameraObject = new GameObject("VTSelectedStatsBackgroundCamera");
            var unrenderedCameraObject = new GameObject("VTSelectedStatsUnrenderedCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera selectedCamera = selectedCameraObject.AddComponent<Camera>();
                Camera backgroundCamera = backgroundCameraObject.AddComponent<Camera>();
                Camera unrenderedCamera = unrenderedCameraObject.AddComponent<Camera>();

                VirtualTextureSystem.InjectCompletedReadbackStatsForTesting(
                    selectedCamera,
                    2,
                    5,
                    selectedRequest);
                VirtualTextureSystem.Update(CreateFrameData(selectedCamera, frameIndex: 51), commandBuffer);

                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    backgroundCamera,
                    backgroundRequest,
                    backgroundRequest);
                VirtualTextureSystem.Update(CreateFrameData(backgroundCamera, frameIndex: 52), commandBuffer);

                VirtualTextureStats globalStats = VirtualTextureStatsRegistry.GetDisplayStats(
                    VirtualTextureStatsViewMode.Global,
                    null);
                Assert.That(globalStats.FaultCount, Is.EqualTo(2));

                VirtualTextureStats selectedStats = VirtualTextureStatsRegistry.GetDisplayStats(
                    VirtualTextureStatsViewMode.SelectedCamera,
                    selectedCamera);
                Assert.That(selectedStats.ViewId, Is.EqualTo(VirtualTextureViewId.FromCamera(selectedCamera)));
                Assert.That(selectedStats.ViewLabel, Does.Contain("VTSelectedStatsCamera"));
                Assert.That(selectedStats.CameraFrameIndex, Is.EqualTo(51));
                Assert.That(selectedStats.FaultCount, Is.EqualTo(1));
                Assert.That(selectedStats.FeedbackOverflowCount, Is.EqualTo(2));
                Assert.That(selectedStats.FallbackSampleCount, Is.EqualTo(5));

                VirtualTextureStats unavailableStats = VirtualTextureStatsRegistry.GetDisplayStats(
                    VirtualTextureStatsViewMode.SelectedCamera,
                    unrenderedCamera);
                Assert.That(unavailableStats.ViewLabel, Does.Contain("VTSelectedStatsUnrenderedCamera"));
                Assert.That(unavailableStats.StatusMessage, Does.Contain("No VT stats"));
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(selectedCameraObject);
                Object.DestroyImmediate(backgroundCameraObject);
                Object.DestroyImmediate(unrenderedCameraObject);
            }
        }

        [Test]
        public void RegisterAddressSpace_AssignsProducer_AndExposesVTRequests()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc("ProducerBound", cachePageCount: 2, maxUploadsPerFrame: 1),
                new TestProducer());
            ulong requestKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetProducerNameForTesting(spaceId, out string producerName), Is.True);
                Assert.That(producerName, Is.EqualTo(nameof(TestProducer)));
                Assert.That(VirtualTextureSystem.TryGetPendingRequests(spaceId, out var requests), Is.True);
                Assert.That(requests.Count, Is.EqualTo(1));
                Assert.That(requests[0].SpaceId, Is.EqualTo(spaceId));
                Assert.That(requests[0].PageCoord, Is.EqualTo(new VirtualTexturePageCoord(0, 0, 0)));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void RegisterOrReconfigureAddressSpace_RebuildsExistingSpace_WhenDescriptorChanges()
        {
            var producer = new TestProducer();
            VirtualTextureSpaceDesc initialDesc = CreateDesc("Reconfigure", cachePageCount: 2, maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterOrReconfigureAddressSpace(initialDesc, producer);

            var cameraGameObject = new GameObject("VTReconfigureCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera camera = cameraGameObject.AddComponent<Camera>();
                ContextContainer frameData = CreateFrameData(camera, frameIndex: 17);

                VirtualTextureSystem.Update(frameData, commandBuffer);
                VirtualTextureSpaceBinding initialBinding = frameData.Get<VividVirtualTextureFrameData>().Bindings.Single();
                GraphicsBuffer oldPageTableBuffer = initialBinding.PageTableBuffer;
                Texture2D oldPhysicalCache = initialBinding.PhysicalCache;
                ComputeBuffer oldFeedbackRequests = initialBinding.FeedbackRequests;
                ComputeBuffer oldFeedbackCounter = initialBinding.FeedbackCounter;
                ComputeBuffer oldFeedbackResidentHash = initialBinding.FeedbackResidentHash;

                var updatedDesc = new VirtualTextureSpaceDesc(
                    initialDesc.SpaceName,
                    pageSize: 64,
                    borderSize: 2,
                    virtualPageCountX: 8,
                    virtualPageCountY: 4,
                    mipCount: 4,
                    cachePageCount: 6,
                    graphicsFormat: GraphicsFormat.R8G8B8A8_UNorm,
                    maxUploadsPerFrame: 2,
                    feedbackCapacity: 64);

                int reconfiguredSpaceId = VirtualTextureSystem.RegisterOrReconfigureAddressSpace(updatedDesc, producer);

                Assert.That(reconfiguredSpaceId, Is.EqualTo(spaceId));
                Assert.That(oldPageTableBuffer.IsValid(), Is.False);
                Assert.That(oldPhysicalCache == null, Is.True);
                Assert.That(oldFeedbackRequests.IsValid(), Is.False);
                Assert.That(oldFeedbackCounter.IsValid(), Is.False);
                Assert.That(oldFeedbackResidentHash.IsValid(), Is.False);

                VirtualTextureSystem.Update(frameData, commandBuffer);
                VirtualTextureSpaceBinding updatedBinding = frameData.Get<VividVirtualTextureFrameData>().Bindings.Single();

                Assert.That(updatedBinding.SpaceId, Is.EqualTo(spaceId));
                Assert.That(updatedBinding.SpaceName, Is.EqualTo(updatedDesc.SpaceName));
                Assert.That(updatedBinding.PageTableBuffer.count, Is.EqualTo(updatedBinding.ShaderParams.PageTableEntryCount));
                AssertPhysicalAtlas(updatedBinding.PhysicalCache, updatedDesc, groupLayerCount: 1);
                Assert.That(updatedBinding.ShaderParams.PageSize, Is.EqualTo(updatedDesc.PageSize));
                Assert.That(updatedBinding.ShaderParams.FeedbackCapacity, Is.EqualTo(updatedDesc.FeedbackCapacity));
                Assert.That(updatedBinding.FeedbackRequestCapacity, Is.EqualTo(64));
                Assert.That(updatedBinding.FeedbackResidentHashCapacity, Is.EqualTo(128));
                Assert.That(updatedBinding.HasFeedback, Is.True);
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(cameraGameObject);
            }
        }

        [Test]
        public void Update_AdvancesFallbackFrameIndex_WhenCameraDataIsMissing()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc("FallbackFrame", cachePageCount: 2, maxUploadsPerFrame: 1));
            ulong firstKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(0, 0, 0));
            ulong secondKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, new VirtualTexturePageCoord(1, 0, 0));
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, firstKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var firstRequests), Is.True);
                Assert.That(firstRequests.Count, Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.CommitUpload(firstRequests[0]), Is.True);

                for (int frameOffset = 0;
                     frameOffset < VTPhysicalPool.FeedbackEvictionProtectionFrames;
                     frameOffset++)
                {
                    commandBuffer.Clear();
                    VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);
                }

                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, secondKey);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out var secondRequests), Is.True);
                Assert.That(secondRequests.Count, Is.EqualTo(1));
                Assert.That(secondRequests[0].PageCoord, Is.EqualTo(new VirtualTexturePageCoord(1, 0, 0)));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Deinitialize_ClearsBindingsStatsAndFeedbackState()
        {
            VirtualTextureSpaceDesc desc = CreateDesc("Shutdown", cachePageCount: 2, maxUploadsPerFrame: 1);
            int spaceId = VirtualTextureSystem.RegisterSpace(desc);

            var cameraGameObject = new GameObject("VTShutdownCamera");
            var commandBuffer = new CommandBuffer();

            try
            {
                Camera camera = cameraGameObject.AddComponent<Camera>();
                ContextContainer frameData = CreateFrameData(camera, frameIndex: 13);

                VirtualTextureSystem.Update(frameData, commandBuffer);

                VirtualTextureSpaceBinding binding = frameData.Get<VividVirtualTextureFrameData>().Bindings.Single();
                GraphicsBuffer pageTableBuffer = binding.PageTableBuffer;
                ComputeBuffer feedbackRequests = binding.FeedbackRequests;
                ComputeBuffer feedbackCounter = binding.FeedbackCounter;
                ComputeBuffer feedbackResidentHash = binding.FeedbackResidentHash;
                Texture2D physicalCache = binding.PhysicalCache;

                Assert.That(VirtualTextureSystem.IsCameraFeedbackStateCreatedForTesting(camera), Is.True);

                VirtualTextureSystem.Deinitialize();

                Assert.That(VirtualTextureSystem.TryGetPendingUploadRequests(spaceId, out _), Is.False);
                Assert.That(VirtualTextureSystem.IsCameraFeedbackStateCreatedForTesting(camera), Is.False);
                Assert.That(VirtualTextureStatsRegistry.LastStats.ActiveSpaceCount, Is.EqualTo(0));
                Assert.That(pageTableBuffer.IsValid(), Is.False);
                Assert.That(feedbackRequests.IsValid(), Is.False);
                Assert.That(feedbackCounter.IsValid(), Is.False);
                Assert.That(feedbackResidentHash.IsValid(), Is.False);
                Assert.That(physicalCache == null, Is.True);
            }
            finally
            {
                commandBuffer.Dispose();
                Object.DestroyImmediate(cameraGameObject);
            }
        }

        [TestCase(1, 16)]
        [TestCase(8, 16)]
        [TestCase(9, 32)]
        [TestCase(512, 1024)]
        public void ResidentFeedbackHashCapacity_KeepsLoadFactorAtOrBelowOneHalf(
            int cachePageCount,
            int expectedCapacity)
        {
            Assert.That(
                VirtualTextureFeedbackBufferState.ResolveResidentHashCapacityForTesting(cachePageCount),
                Is.EqualTo(expectedCapacity));
        }

        [Test]
        public void Update_DoesNotAllocate_WhenAddressSpaceBindingsAreStable()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc("StableNoAlloc", cachePageCount: 2, maxUploadsPerFrame: 1));
            var frameData = new ContextContainer();
            var commandBuffer = new CommandBuffer();

            try
            {
                VirtualTextureSystem.Update(frameData, commandBuffer);
                commandBuffer.Clear();
                VirtualTextureSystem.Update(frameData, commandBuffer);
                commandBuffer.Clear();

                var allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
                VirtualTextureSystem.Update(frameData, commandBuffer);
                var allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

                Assert.That(allocatedBytes, Is.Zero);
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void RequestPreparationJob_ClassifiesAndBuildsRefinementSeeds()
        {
            var requests = new NativeArray<VirtualTextureAggregatedFeedbackRequest>(4, Allocator.TempJob);
            var pageStateFlags = new NativeArray<byte>(21, Allocator.TempJob);
            var mipOffsets = new NativeArray<int>(new[] { 0, 16, 20 }, Allocator.TempJob);
            var results = new NativeArray<VTRequestPreparationResult>(4, Allocator.TempJob);

            try
            {
                requests[0] = CreateAggregatedRequest(new VirtualTexturePageCoord(0, 0, 0));
                requests[1] = CreateAggregatedRequest(new VirtualTexturePageCoord(1, 0, 0));
                requests[2] = CreateAggregatedRequest(new VirtualTexturePageCoord(3, 3, 0));
                requests[3] = CreateAggregatedRequest(new VirtualTexturePageCoord(4, 0, 0));
                pageStateFlags[0] = VTRequestPreparationJob.ResidentFlag;
                pageStateFlags[1] = VTRequestPreparationJob.PendingFlag;
                pageStateFlags[16] = VTRequestPreparationJob.ResidentFlag;
                pageStateFlags[20] = VTRequestPreparationJob.ResidentFlag;

                var job = new VTRequestPreparationJob
                {
                    Requests = new NativeSlice<VirtualTextureAggregatedFeedbackRequest>(requests),
                    PageStateFlags = pageStateFlags,
                    MipOffsets = mipOffsets,
                    Results = results,
                    VirtualPageCountX = 4,
                    VirtualPageCountY = 4,
                    MipCount = 3,
                    MaxRefinementMipStep = 1,
                };
                job.Run(requests.Length);

                AssertClassification(
                    results[0].Classification,
                    pageIndex: 0,
                    mipGap: 0,
                    VTResidencyRequestClassification.Resident);
                AssertClassification(
                    results[1].Classification,
                    pageIndex: 1,
                    mipGap: 1,
                    VTResidencyRequestClassification.Pending);
                AssertClassification(
                    results[2].Classification,
                    pageIndex: 15,
                    mipGap: 2,
                    VTResidencyRequestClassification.Missing);
                AssertClassification(
                    results[3].Classification,
                    pageIndex: -1,
                    mipGap: -1,
                    VTResidencyRequestClassification.Invalid);
                Assert.That(results[0].HasCandidate, Is.False);
                Assert.That(results[1].HasCandidate, Is.True);
                Assert.That(
                    results[1].Candidate.Request.PageCoord,
                    Is.EqualTo(new VirtualTexturePageCoord(1, 0, 0)));
                Assert.That(results[2].HasCandidate, Is.True);
                Assert.That(
                    results[2].Candidate.Request.PageCoord,
                    Is.EqualTo(new VirtualTexturePageCoord(1, 1, 1)));
                Assert.That(results[3].HasCandidate, Is.False);
            }
            finally
            {
                results.Dispose();
                mipOffsets.Dispose();
                pageStateFlags.Dispose();
                requests.Dispose();
            }
        }

        [Test]
        public void RequestPreparationConsumeJob_MergesAndSortsCandidates()
        {
            var results = new NativeArray<VTRequestPreparationResult>(3, Allocator.TempJob);
            var candidates = new NativeList<VTPrefetchCandidate>(3, Allocator.TempJob);
            var candidateIndices =
                new NativeParallelHashMap<VTRequestPreparationCandidateKey, int>(
                    3,
                    Allocator.TempJob);
            VirtualTextureViewId activeViewId =
                VirtualTextureViewId.FromCameraType(CameraType.Game);
            var mergedCoord = new VirtualTexturePageCoord(1, 1, 0);
            var backgroundCoord = new VirtualTexturePageCoord(2, 2, 0);

            try
            {
                results[0] = CreatePreparedCandidate(CreateAggregatedRequest(
                    mergedCoord,
                    hitCount: 2,
                    cameraPriority: 5,
                    VirtualTextureViewId.Invalid,
                    isActiveView: false));
                results[1] = CreatePreparedCandidate(CreateAggregatedRequest(
                    mergedCoord,
                    hitCount: 3,
                    cameraPriority: 3,
                    activeViewId,
                    isActiveView: true));
                results[2] = CreatePreparedCandidate(CreateAggregatedRequest(
                    backgroundCoord,
                    hitCount: 10,
                    cameraPriority: 0,
                    VirtualTextureViewId.Invalid,
                    isActiveView: false));

                new VTRequestPreparationConsumeJob
                {
                    PreparationResults = results,
                    Candidates = candidates,
                    CandidateIndices = candidateIndices,
                    RequestCount = results.Length,
                }.Run();

                Assert.That(candidates.Length, Is.EqualTo(2));
                VirtualTextureAggregatedFeedbackRequest merged = candidates[0].Request;
                Assert.That(merged.PageCoord, Is.EqualTo(mergedCoord));
                Assert.That(merged.HitCount, Is.EqualTo(5));
                Assert.That(merged.CameraPriority, Is.EqualTo(3));
                Assert.That(merged.IsActiveView, Is.True);
                Assert.That(merged.ViewId, Is.EqualTo(activeViewId));
                Assert.That(candidates[1].Request.PageCoord, Is.EqualTo(backgroundCoord));
            }
            finally
            {
                candidateIndices.Dispose();
                candidates.Dispose();
                results.Dispose();
            }
        }

        [Test]
        public void Update_ReusesRequestPreparationBuffers_AndSelectsParallelPathForLargeBatches()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "BurstClassification",
                cachePageCount: 4,
                maxUploadsPerFrame: 1,
                virtualPageCountX: 16,
                virtualPageCountY: 16,
                mipCount: 5,
                feedbackCapacity: 128));
            var requestKeys = new ulong[65];
            for (int requestIndex = 0; requestIndex < requestKeys.Length; requestIndex++)
            {
                requestKeys[requestIndex] = VirtualTextureFeedbackProcessor.EncodeKey(
                    spaceId,
                    new VirtualTexturePageCoord(requestIndex % 16, requestIndex / 16, 0));
            }

            var commandBuffer = new CommandBuffer();
            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKeys);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(
                    VirtualTextureSystem.WasLastRequestPreparationParallelForTesting(spaceId),
                    Is.True);
                Assert.That(
                    VirtualTextureSystem.GetRequestPreparationCapacityForTesting(spaceId),
                    Is.EqualTo(128));

                commandBuffer.Clear();
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKeys[0]);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(
                    VirtualTextureSystem.WasLastRequestPreparationParallelForTesting(spaceId),
                    Is.False);
                Assert.That(
                    VirtualTextureSystem.GetRequestPreparationCapacityForTesting(spaceId),
                    Is.EqualTo(128));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void Update_SchedulesAllSpaceRequestPreparationsBeforeSingleWait()
        {
            int firstSpaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "ParallelClassificationA",
                cachePageCount: 4,
                maxUploadsPerFrame: 1,
                virtualPageCountX: 16,
                virtualPageCountY: 16,
                mipCount: 5,
                feedbackCapacity: 128));
            int secondSpaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "ParallelClassificationB",
                cachePageCount: 4,
                maxUploadsPerFrame: 1,
                virtualPageCountX: 16,
                virtualPageCountY: 16,
                mipCount: 5,
                feedbackCapacity: 128));
            var requestKeys = new ulong[130];
            for (int requestIndex = 0; requestIndex < 65; requestIndex++)
            {
                var coord = new VirtualTexturePageCoord(
                    requestIndex % 16,
                    requestIndex / 16,
                    0);
                requestKeys[requestIndex] = VirtualTextureFeedbackProcessor.EncodeKey(
                    firstSpaceId,
                    coord);
                requestKeys[65 + requestIndex] = VirtualTextureFeedbackProcessor.EncodeKey(
                    secondSpaceId,
                    coord);
            }

            var commandBuffer = new CommandBuffer();
            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    CameraType.Game,
                    requestKeys);
                VirtualTextureSystem.Update(new ContextContainer(), commandBuffer);

                Assert.That(
                    VirtualTextureSystem.WasLastRequestPreparationParallelForTesting(firstSpaceId),
                    Is.True);
                Assert.That(
                    VirtualTextureSystem.WasLastRequestPreparationParallelForTesting(secondSpaceId),
                    Is.True);
                Assert.That(
                    VirtualTextureSystem.GetLastRequestPreparationScheduledJobCountForTesting(),
                    Is.EqualTo(4));
                Assert.That(
                    VirtualTextureSystem.GetLastRequestPreparationWaitCountForTesting(),
                    Is.EqualTo(1));
                Assert.That(
                    VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(firstSpaceId),
                    Is.EqualTo(1));
                Assert.That(
                    VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(secondSpaceId),
                    Is.EqualTo(1));
            }
            finally
            {
                commandBuffer.Dispose();
            }
        }

        [Test]
        public void SplitFrameLifecycle_DefersFeedbackCompletionAndUploadsToEndFrame_AndCommitsOnNextBeginFrame()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "SplitFrameDefer",
                    cachePageCount: 8,
                    maxUploadsPerFrame: 2,
                    virtualPageCountX: 16,
                    virtualPageCountY: 16,
                    mipCount: 5,
                    feedbackCapacity: 128),
                VTProceduralPageProducer.Instance);
            var fenceFactory = new ManualUploadFenceFactory();
            VirtualTextureSystem.SetUploadFenceFactoryForTesting(fenceFactory);

            var requestKeys = new ulong[65];
            for (int requestIndex = 0; requestIndex < requestKeys.Length; requestIndex++)
            {
                requestKeys[requestIndex] = VirtualTextureFeedbackProcessor.EncodeKey(
                    spaceId,
                    new VirtualTexturePageCoord(requestIndex % 16, requestIndex / 16, 0));
            }

            var cameraObject = new GameObject("SplitFrameCamera");
            var camera = cameraObject.AddComponent<Camera>();
            camera.cameraType = CameraType.Game;
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKeys);
                VirtualTextureSystem.BeginFrame(frameIndex: 10, primaryCamera: camera);

                Assert.That(VirtualTextureSystem.IsFrameActiveForTesting, Is.True);
                Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.True);
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.Zero);
                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.Zero);

                ContextContainer frameData = CreateFrameData(camera, frameIndex: 10);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);

                VividVirtualTextureFrameData vtFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(vtFrameData, Is.Not.Null);
                Assert.That(vtFrameData.TryGetDefaultBinding(out VirtualTextureSpaceBinding binding), Is.True);
                Assert.That(binding.SpaceId, Is.EqualTo(spaceId));
                Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.True);
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.Zero);
                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.Zero);

                VirtualTextureSystem.DiscardCameraFeedbackWrite(camera);
                bool scheduledUploads = VirtualTextureSystem.EndFrame(frameIndex: 10, endFrameCmd);

                Assert.That(VirtualTextureSystem.IsFrameActiveForTesting, Is.False);
                Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.False);
                Assert.That(scheduledUploads, Is.True);
                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.GreaterThan(0));
                Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.EqualTo(1));

                fenceFactory.MarkAllPassed();
                endFrameCmd.Clear();
                VirtualTextureSystem.BeginFrame(frameIndex: 11, primaryCamera: camera);
                Assert.That(VirtualTextureSystem.GetResidentPageCountForTesting(spaceId), Is.GreaterThan(1));
                VirtualTextureSystem.EndFrame(frameIndex: 11, endFrameCmd);
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                VirtualTextureSystem.SetUploadFenceFactoryForTesting(null);
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void SplitFrameLifecycle_MultipleCameras_RunsGlobalEndFrameOnceAndReportsAllViews()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "SplitFrameMultiCam",
                cachePageCount: 4,
                maxUploadsPerFrame: 1));
            var gameCameraObject = new GameObject("SplitFrameGameCam");
            var gameCamera = gameCameraObject.AddComponent<Camera>();
            gameCamera.cameraType = CameraType.Game;
            var sceneCameraObject = new GameObject("SplitFrameSceneCam");
            var sceneCamera = sceneCameraObject.AddComponent<Camera>();
            sceneCamera.cameraType = CameraType.SceneView;
            var cameras = new global::System.Collections.Generic.List<Camera> { gameCamera, sceneCamera };
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                ulong faultKey = VirtualTextureFeedbackProcessor.EncodeKey(
                    spaceId,
                    new VirtualTexturePageCoord(0, 0, 0));
                VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, faultKey);

                VirtualTextureSystem.BeginFrame(frameIndex: 20, cameras);

                ContextContainer gameFrameData = CreateFrameData(gameCamera, frameIndex: 20);
                VirtualTextureSystem.PrepareCameraForFrame(gameFrameData, cameraCmd);
                VirtualTextureSystem.DiscardCameraFeedbackWrite(gameCamera);
                cameraCmd.Clear();

                ContextContainer sceneFrameData = CreateFrameData(sceneCamera, frameIndex: 20);
                VirtualTextureSystem.PrepareCameraForFrame(sceneFrameData, cameraCmd);
                VirtualTextureSystem.DiscardCameraFeedbackWrite(sceneCamera);

                VirtualTextureSystem.EndFrame(frameIndex: 20, endFrameCmd);

                Assert.That(gameFrameData.Get<VividVirtualTextureFrameData>().TryGetDefaultBinding(out _), Is.True);
                Assert.That(sceneFrameData.Get<VividVirtualTextureFrameData>().TryGetDefaultBinding(out _), Is.True);
                Assert.That(VirtualTextureSystem.GetEndFrameExecutionCountForTesting(), Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.EqualTo(1));
                VirtualTextureStats gameViewStats = VirtualTextureStatsRegistry.GetDisplayStats(
                    VirtualTextureStatsViewMode.SelectedCamera,
                    gameCamera);
                VirtualTextureStats sceneViewStats = VirtualTextureStatsRegistry.GetDisplayStats(
                    VirtualTextureStatsViewMode.SelectedCamera,
                    sceneCamera);
                Assert.That(gameViewStats.CameraFrameIndex, Is.EqualTo(20));
                Assert.That(gameViewStats.FaultCount, Is.EqualTo(1));
                Assert.That(sceneViewStats.CameraFrameIndex, Is.EqualTo(20));
                Assert.That(sceneViewStats.FaultCount, Is.Zero);
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
                UnityEngine.Object.DestroyImmediate(gameCameraObject);
                UnityEngine.Object.DestroyImmediate(sceneCameraObject);
            }
        }

        [Test]
        public void ScheduleCameraFeedbackReadback_SchedulesImmediatelyAfterSubmit_AndDiscardClearsPendingWrite()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "ImmediateReadback",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            var cameraObject = new GameObject("ImmediateReadbackCam");
            var camera = cameraObject.AddComponent<Camera>();
            camera.cameraType = CameraType.Game;
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                VirtualTextureSystem.BeginFrame(frameIndex: 30, primaryCamera: camera);
                VirtualTextureSystem.PrepareCameraForFrame(CreateFrameData(camera, frameIndex: 30), cameraCmd);

                if (VirtualTextureSystem.IsFeedbackPlatformSupported(
                        SystemInfo.graphicsShaderLevel,
                        SystemInfo.supportsAsyncGPUReadback,
                        SystemInfo.supportedRandomWriteTargetCount))
                {
                    Assert.That(VirtualTextureSystem.HasWrittenFeedbackPendingReadbackForTesting(camera), Is.True);
                    VirtualTextureSystem.DiscardCameraFeedbackWrite(camera);
                    Assert.That(VirtualTextureSystem.HasWrittenFeedbackPendingReadbackForTesting(camera), Is.False);
                    Assert.That(VirtualTextureSystem.HasInFlightFeedbackReadbackForTesting(camera), Is.False);
                }

                VirtualTextureSystem.EndFrame(frameIndex: 30, endFrameCmd);

                cameraCmd.Clear();
                endFrameCmd.Clear();
                VirtualTextureSystem.BeginFrame(frameIndex: 31, primaryCamera: camera);
                VirtualTextureSystem.PrepareCameraForFrame(CreateFrameData(camera, frameIndex: 31), cameraCmd);

                if (VirtualTextureSystem.IsFeedbackPlatformSupported(
                        SystemInfo.graphicsShaderLevel,
                        SystemInfo.supportsAsyncGPUReadback,
                        SystemInfo.supportedRandomWriteTargetCount))
                {
                    Assert.That(VirtualTextureSystem.HasWrittenFeedbackPendingReadbackForTesting(camera), Is.True);
                    bool scheduled = VirtualTextureSystem.ScheduleCameraFeedbackReadback(camera, frameIndex: 31);
                    Assert.That(scheduled, Is.True);
                    Assert.That(VirtualTextureSystem.HasWrittenFeedbackPendingReadbackForTesting(camera), Is.False);
                    Assert.That(VirtualTextureSystem.HasInFlightFeedbackReadbackForTesting(camera), Is.True);
                }

                VirtualTextureSystem.EndFrame(frameIndex: 31, endFrameCmd);
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
                UnityEngine.Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void AbortFrameIfActive_CompletesOutstandingJobAndResetsActiveState()
        {
            int spaceId = VirtualTextureSystem.RegisterSpace(CreateDesc(
                "AbortFrame",
                cachePageCount: 4,
                maxUploadsPerFrame: 1,
                virtualPageCountX: 16,
                virtualPageCountY: 16,
                mipCount: 5,
                feedbackCapacity: 128));
            var requestKeys = new ulong[65];
            for (int requestIndex = 0; requestIndex < requestKeys.Length; requestIndex++)
            {
                requestKeys[requestIndex] = VirtualTextureFeedbackProcessor.EncodeKey(
                    spaceId,
                    new VirtualTexturePageCoord(requestIndex % 16, requestIndex / 16, 0));
            }

            VirtualTextureSystem.InjectCompletedReadbackForTesting(CameraType.Game, requestKeys);
            VirtualTextureSystem.BeginFrame(frameIndex: 40);
            Assert.That(VirtualTextureSystem.IsFrameActiveForTesting, Is.True);
            Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.True);

            VirtualTextureSystem.AbortFrameIfActive();

            Assert.That(VirtualTextureSystem.IsFrameActiveForTesting, Is.False);
            Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.False);
        }

        [Test]
        public void SplitFrameLifecycle_DoesNotAllocate_WhenSteadyState()
        {
            VirtualTextureSystem.RegisterSpace(CreateDesc(
                "SplitFrameNoAlloc",
                cachePageCount: 2,
                maxUploadsPerFrame: 1));
            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();

            try
            {
                for (int warmupFrame = 1; warmupFrame <= 2; warmupFrame++)
                {
                    VirtualTextureSystem.BeginFrame(warmupFrame);
                    VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                    VirtualTextureSystem.EndFrame(warmupFrame, endFrameCmd);
                    cameraCmd.Clear();
                    endFrameCmd.Clear();
                }

                long allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
                VirtualTextureSystem.BeginFrame(3);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                VirtualTextureSystem.EndFrame(3, endFrameCmd);
                long allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

                Assert.That(allocatedBytes, Is.Zero);
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        [Test]
        public void PureResidentFastPath_TouchesResidentLru_WithoutSchedulingAggregatorOrRequestPreparation()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "PureResidentFastPath",
                    cachePageCount: 80,
                    maxUploadsPerFrame: 4,
                    virtualPageCountX: 16,
                    virtualPageCountY: 16,
                    mipCount: 5,
                    feedbackCapacity: 128),
                VTProceduralPageProducer.Instance);
            var residentKeys = new ulong[65];
            for (int pageIndex = 0; pageIndex < residentKeys.Length; pageIndex++)
            {
                var coord = new VirtualTexturePageCoord(pageIndex % 16, pageIndex / 16, 0);
                Assert.That(
                    VirtualTextureSystem.TryMakePageResident(spaceId, coord, locked: false, frameIndex: 1),
                    Is.True);
                residentKeys[pageIndex] = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, coord);
            }

            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                VirtualTextureSystem.InjectCompletedResidentAccessReadbackForTesting(
                    CameraType.Game,
                    residentKeys);
                VirtualTextureSystem.BeginFrame(frameIndex: 50);

                Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.False);
                Assert.That(VirtualTextureSystem.GetPureResidentFastPathCountForTesting(), Is.EqualTo(1));

                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                bool scheduledUploads = VirtualTextureSystem.EndFrame(frameIndex: 50, endFrameCmd);

                Assert.That(scheduledUploads, Is.False);
                Assert.That(VirtualTextureSystem.GetLastRequestPreparationScheduledJobCountForTesting(), Is.Zero);
                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.Zero);
                Assert.That(VirtualTextureStatsRegistry.LastStats.FaultCount, Is.Zero);
                Assert.That(VirtualTextureStatsRegistry.LastStats.DeduplicatedRequestCount, Is.EqualTo(residentKeys.Length));
                Assert.That(VirtualTextureSystem.AdaptiveRecentVisiblePhysicalPageCount, Is.GreaterThanOrEqualTo(residentKeys.Length));
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        [Test]
        public void PureResidentFastPath_FallsBackToFullPipeline_WhenResidentPageWasEvicted()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "PureResidentFallback",
                    cachePageCount: 4,
                    maxUploadsPerFrame: 2),
                VTProceduralPageProducer.Instance);
            var missingCoord = new VirtualTexturePageCoord(0, 0, 0);
            ulong missingKey = VirtualTextureFeedbackProcessor.EncodeKey(spaceId, missingCoord);

            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                VirtualTextureSystem.InjectCompletedResidentAccessReadbackForTesting(
                    CameraType.Game,
                    missingKey);
                VirtualTextureSystem.BeginFrame(frameIndex: 60);

                Assert.That(VirtualTextureSystem.GetPureResidentFastPathCountForTesting(), Is.Zero);

                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                VirtualTextureSystem.EndFrame(frameIndex: 60, endFrameCmd);

                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.EqualTo(1));
                Assert.That(VirtualTextureSystem.GetPendingUploadCountForTesting(spaceId), Is.GreaterThan(0));
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        [Test]
        public void PureResidentFastPath_DoesNotAllocate_WhenSteadyState()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "PureResidentNoAlloc",
                    cachePageCount: 8,
                    maxUploadsPerFrame: 2),
                VTProceduralPageProducer.Instance);
            var residentCoord = new VirtualTexturePageCoord(0, 0, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(spaceId, residentCoord, locked: false, frameIndex: 1),
                Is.True);
            ulong[] residentKeys = { VirtualTextureFeedbackProcessor.EncodeKey(spaceId, residentCoord) };

            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                for (int warmupFrame = 2; warmupFrame <= 3; warmupFrame++)
                {
                    VirtualTextureSystem.InjectCompletedResidentAccessReadbackForTesting(
                        CameraType.Game,
                        residentKeys);
                    VirtualTextureSystem.BeginFrame(warmupFrame);
                    VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                    VirtualTextureSystem.EndFrame(warmupFrame, endFrameCmd);
                    cameraCmd.Clear();
                    endFrameCmd.Clear();
                }

                VirtualTextureSystem.InjectCompletedResidentAccessReadbackForTesting(
                    CameraType.Game,
                    residentKeys);
                long allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
                VirtualTextureSystem.BeginFrame(4);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                VirtualTextureSystem.EndFrame(4, endFrameCmd);
                long allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

                Assert.That(allocatedBytes, Is.Zero);
                Assert.That(VirtualTextureSystem.GetPureResidentFastPathCountForTesting(), Is.EqualTo(3));
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        [Test]
        public void PureResidentFastPath_CompactedGpuFeedback_TouchesResidentLru_WithoutFallback()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "PureResidentCompactedFastPath",
                    cachePageCount: 32,
                    maxUploadsPerFrame: 4,
                    virtualPageCountX: 8,
                    virtualPageCountY: 8,
                    mipCount: 4,
                    feedbackCapacity: 64),
                VTProceduralPageProducer.Instance);
            var residentCoord = new VirtualTexturePageCoord(2, 3, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(spaceId, residentCoord, locked: false, frameIndex: 1),
                Is.True);

            var compacted = new NativeArray<VirtualTextureCompactedFeedbackRequest>(1, Allocator.Temp);
            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                compacted[0] = new VirtualTextureCompactedFeedbackRequest(
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, residentCoord),
                    faultHitCount: 0u,
                    residentAccessCount: 5u);
                VirtualTextureSystem.InjectCompletedCompactedReadbackForTesting(
                    CameraType.Game,
                    compacted,
                    residentAccessCount: 1,
                    acceptedFaultRequestCount: 0);

                VirtualTextureSystem.BeginFrame(frameIndex: 60);
                Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.False);
                Assert.That(VirtualTextureSystem.GetPureResidentFastPathCountForTesting(), Is.EqualTo(1));

                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                bool scheduledUploads = VirtualTextureSystem.EndFrame(frameIndex: 60, endFrameCmd);

                Assert.That(scheduledUploads, Is.False);
                Assert.That(VirtualTextureSystem.GetResidencyProcessRequestsCallCountForTesting(spaceId), Is.Zero);
                Assert.That(VirtualTextureStatsRegistry.LastStats.FaultCount, Is.Zero);
                Assert.That(VirtualTextureStatsRegistry.LastStats.DeduplicatedRequestCount, Is.EqualTo(1));
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                if (compacted.IsCreated)
                    compacted.Dispose();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        [Test]
        public void FrameDebuggerFreeze_SkipsFeedbackPageTableScatterAndUploads_WhilePreservingReadOnlyBindings()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "FrameDebuggerFreeze",
                    cachePageCount: 16,
                    maxUploadsPerFrame: 4,
                    virtualPageCountX: 4,
                    virtualPageCountY: 4,
                    mipCount: 3,
                    feedbackCapacity: 32),
                VTProceduralPageProducer.Instance);
            var residentCoord = new VirtualTexturePageCoord(0, 0, 2);
            var faultCoord = new VirtualTexturePageCoord(1, 0, 0);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(spaceId, residentCoord, locked: true, frameIndex: 1),
                Is.True);
            int pendingEntriesBeforeFreeze = VirtualTextureSystem.GetPageTablePendingUploadEntryCountForTesting(spaceId);
            Assert.That(pendingEntriesBeforeFreeze, Is.GreaterThan(0));

            var cameraObject = new GameObject("VTFrameDebuggerCamera");
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.cameraType = CameraType.Game;
            var frameData = CreateFrameData(camera, frameIndex: 10);
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            var renderGraph = new UnityEngine.Rendering.RenderGraphModule.RenderGraph("VTFrameDebuggerFreezeTest");
            try
            {
                VirtualTextureSystem.InjectCompletedReadbackForTesting(
                    camera,
                    VirtualTextureFeedbackProcessor.EncodeKey(spaceId, faultCoord));
                VirtualTextureSystem.SetFrameDebuggerEnabledOverrideForTesting(true);

                VirtualTextureSystem.BeginFrame(frameIndex: 10, primaryCamera: camera);
                Assert.That(VirtualTextureSystem.IsFrameActiveForTesting, Is.True);
                Assert.That(VirtualTextureSystem.IsFrameFrozenForDebuggerForTesting, Is.True);
                Assert.That(VirtualTextureSystem.HasOutstandingFeedbackAggregationJobForTesting, Is.False);

                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                Assert.That(cameraCmd.sizeInBytes, Is.Zero);

                VividVirtualTextureFrameData vtFrameData = frameData.Get<VividVirtualTextureFrameData>();
                Assert.That(vtFrameData, Is.Not.Null);
                Assert.That(vtFrameData.TryGetBinding(spaceId, out VirtualTextureSpaceBinding binding), Is.True);
                Assert.That(binding.IsValid, Is.True);
                Assert.That(binding.PageTableBuffer, Is.Not.Null);
                Assert.That(binding.HasFeedback, Is.False);

                Assert.That(VirtualTextureSystem.RecordPageTableUpdates(renderGraph), Is.False);
                Assert.That(
                    VirtualTextureSystem.GetPageTablePendingUploadEntryCountForTesting(spaceId),
                    Is.EqualTo(pendingEntriesBeforeFreeze));
                Assert.That(VirtualTextureSystem.ScheduleCameraFeedbackReadback(camera, frameIndex: 10), Is.False);
                Assert.That(VirtualTextureSystem.HasInFlightFeedbackReadbackForTesting(camera), Is.False);

                bool scheduledUploads = VirtualTextureSystem.EndFrame(frameIndex: 10, endFrameCmd);
                Assert.That(scheduledUploads, Is.False);
                Assert.That(endFrameCmd.sizeInBytes, Is.Zero);
                Assert.That(VirtualTextureSystem.IsFrameActiveForTesting, Is.False);
                Assert.That(VirtualTextureSystem.IsFrameFrozenForDebuggerForTesting, Is.False);
                Assert.That(VirtualTextureSystem.GetEndFrameExecutionCountForTesting(), Is.Zero);

                // Disabling Frame Debugger resumes normal processing on the next frame.
                VirtualTextureSystem.SetFrameDebuggerEnabledOverrideForTesting(false);
                VirtualTextureSystem.BeginFrame(frameIndex: 11, primaryCamera: camera);
                Assert.That(VirtualTextureSystem.IsFrameFrozenForDebuggerForTesting, Is.False);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                VirtualTextureSystem.EndFrame(frameIndex: 11, endFrameCmd);
                Assert.That(VirtualTextureSystem.GetEndFrameExecutionCountForTesting(), Is.EqualTo(1));
            }
            finally
            {
                VirtualTextureSystem.SetFrameDebuggerEnabledOverrideForTesting(null);
                VirtualTextureSystem.AbortFrameIfActive();
                renderGraph.Cleanup();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
                Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void FrameDebuggerFreeze_DoesNotAllocate_OnRepeatedReplayFrames()
        {
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(
                CreateDesc(
                    "FrameDebuggerFreezeAlloc",
                    cachePageCount: 16,
                    maxUploadsPerFrame: 4),
                VTProceduralPageProducer.Instance);
            Assert.That(
                VirtualTextureSystem.TryMakePageResident(
                    spaceId,
                    new VirtualTexturePageCoord(0, 0, 2),
                    locked: true,
                    frameIndex: 1),
                Is.True);

            var cameraObject = new GameObject("VTFrameDebuggerAllocCamera");
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.cameraType = CameraType.Game;
            var frameData = CreateFrameData(camera, frameIndex: 20);
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            var renderGraph = new UnityEngine.Rendering.RenderGraphModule.RenderGraph("VTFrameDebuggerFreezeAllocTest");
            try
            {
                VirtualTextureSystem.SetFrameDebuggerEnabledOverrideForTesting(true);

                for (int warmupFrame = 20; warmupFrame < 22; warmupFrame++)
                {
                    VirtualTextureSystem.BeginFrame(warmupFrame, primaryCamera: camera);
                    VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                    VirtualTextureSystem.RecordPageTableUpdates(renderGraph);
                    VirtualTextureSystem.ScheduleCameraFeedbackReadback(camera, warmupFrame);
                    VirtualTextureSystem.EndFrame(warmupFrame, endFrameCmd);
                }

                long allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
                VirtualTextureSystem.BeginFrame(22, primaryCamera: camera);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                bool recordedScatter = VirtualTextureSystem.RecordPageTableUpdates(renderGraph);
                bool scheduledReadback = VirtualTextureSystem.ScheduleCameraFeedbackReadback(camera, 22);
                bool scheduledUploads = VirtualTextureSystem.EndFrame(22, endFrameCmd);
                long allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

                Assert.That(allocatedBytes, Is.Zero);
                Assert.That(recordedScatter, Is.False);
                Assert.That(scheduledReadback, Is.False);
                Assert.That(scheduledUploads, Is.False);
            }
            finally
            {
                VirtualTextureSystem.SetFrameDebuggerEnabledOverrideForTesting(null);
                VirtualTextureSystem.AbortFrameIfActive();
                renderGraph.Cleanup();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
                Object.DestroyImmediate(cameraObject);
            }
        }

        [Test]
        public void RequestEditorTemporalRepaint_IsSuppressed_WhenFrameDebuggerIsEnabled()
        {
            var antialiasingData = new VividAntialiasingData { usesTemporalJitter = true };

            Assert.That(
                VividRenderPipeline.ShouldRequestEditorTemporalRepaint(
                    isPlaying: false,
                    isFrameDebuggerEnabled: false,
                    antialiasingData),
                Is.True);
            Assert.That(
                VividRenderPipeline.ShouldRequestEditorTemporalRepaint(
                    isPlaying: false,
                    isFrameDebuggerEnabled: true,
                    antialiasingData),
                Is.False);
            Assert.That(
                VividRenderPipeline.ShouldRequestEditorTemporalRepaint(
                    isPlaying: true,
                    isFrameDebuggerEnabled: false,
                    antialiasingData),
                Is.False);
        }

        [Test]
        public void StreamChunkManager_RegisterPath_IsCaseInsensitive_AndAcquireByPathIdDeduplicates()
        {
            using var chunkManager = new VTStreamChunkManager();
            chunkManager.Configure(
                VividVirtualTextureIOBackendMode.AsyncReadManager,
                maxInFlightChunkCount: 1,
                decodeConcurrency: 1,
                decodedCacheBudgetMiB: 4);

            int upperPathId = chunkManager.RegisterPath("Assets/Streaming/TestAtlas.vtbin");
            int lowerPathId = chunkManager.RegisterPath("assets/streaming/testatlas.vtbin");
            Assert.That(upperPathId, Is.GreaterThan(0));
            Assert.That(lowerPathId, Is.EqualTo(upperPathId));
            Assert.That(chunkManager.HasAvailableInFlightSlot, Is.True);

            var location0 = new VividVirtualTextureTilePayloadLocation(
                chunkIndex: 0,
                fileOffset: 0,
                storedByteSize: 64,
                decodedByteSize: 64,
                tileByteOffset: 0,
                tileByteSize: 64,
                compression: VividVirtualTextureStreamCompression.None,
                decodedPayloadCRC: 0,
                flags: VividVirtualTextureChunkFlags.None);
            var location1 = new VividVirtualTextureTilePayloadLocation(
                chunkIndex: 1,
                fileOffset: 64,
                storedByteSize: 64,
                decodedByteSize: 64,
                tileByteOffset: 0,
                tileByteSize: 64,
                compression: VividVirtualTextureStreamCompression.None,
                decodedPayloadCRC: 0,
                flags: VividVirtualTextureChunkFlags.None);

            using VTChunkLease leaseById = chunkManager.Acquire(upperPathId, 1u, location0, default);
            Assert.That(leaseById, Is.Not.Null);
            Assert.That(chunkManager.HasAvailableInFlightSlot, Is.False);

            using VTChunkLease deduplicatedLease = chunkManager.Acquire(
                "assets/streaming/testatlas.vtbin",
                1u,
                location0,
                default);
            Assert.That(deduplicatedLease, Is.Not.Null);
            Assert.That(chunkManager.PendingChunkCount, Is.EqualTo(1));

            using VTChunkLease saturatedLease = chunkManager.Acquire(upperPathId, 1u, location1, default);
            Assert.That(saturatedLease, Is.Null);
            Assert.That(chunkManager.LastIOSaturationCount, Is.EqualTo(1));
        }

        [Test]
        public void CollectPendingUploads_BreaksEarly_WhenGlobalUploadBudgetAndIOSlotsAreExhausted()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "EarlyOutUploadAndIO",
                cachePageCount: 32,
                maxUploadsPerFrame: 16,
                virtualPageCountX: 8,
                virtualPageCountY: 8,
                mipCount: 4,
                feedbackCapacity: 64);
            var countingProducer = new CountingAvailablePageProducer(desc);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, countingProducer);

            for (int x = 0; x < 8; x++)
            {
                for (int y = 0; y < 2; y++)
                {
                    Assert.That(
                        VirtualTextureSystem.TryQueuePageResident(
                            spaceId,
                            new VirtualTexturePageCoord(x, y, 0),
                            locked: false,
                            frameIndex: 1),
                        Is.True);
                }
            }

            VTStreamChunkManager chunkManager = VTStreamChunkManager.Shared;
            chunkManager.Configure(
                VividVirtualTextureIOBackendMode.AsyncReadManager,
                maxInFlightChunkCount: 1,
                decodeConcurrency: 1,
                decodedCacheBudgetMiB: 4);
            var blockingLocation = new VividVirtualTextureTilePayloadLocation(
                chunkIndex: 0,
                fileOffset: 0,
                storedByteSize: 64,
                decodedByteSize: 64,
                tileByteOffset: 0,
                tileByteSize: 64,
                compression: VividVirtualTextureStreamCompression.None,
                decodedPayloadCRC: 0,
                flags: VividVirtualTextureChunkFlags.None);
            using VTChunkLease blockingLease = chunkManager.Acquire(
                "Assets/VirtualTexture/SaturationDummy.vtbin",
                1u,
                blockingLocation,
                default);
            Assert.That(blockingLease, Is.Not.Null);
            Assert.That(chunkManager.HasAvailableInFlightSlot, Is.False);

            VirtualTextureSystem.ConfigureBudgets(
                maxResidencyAllocationsPerFrame: 64,
                maxPrefetchAllocationsPerFrame: 0,
                maxPageUploadsPerFrame: 2,
                maxUploadBytesPerFrame: 0);

            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                VirtualTextureSystem.BeginFrame(frameIndex: 10);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                bool scheduledUploads = VirtualTextureSystem.EndFrame(frameIndex: 10, endFrameCmd);

                Assert.That(scheduledUploads, Is.True);
                // 2 scheduled uploads (custom producer runs pre + post promotion = 4 calls) instead of scanning all 16 candidates.
                Assert.That(countingProducer.RequestPageDataCallCount, Is.LessThanOrEqualTo(4));
                Assert.That(VirtualTextureStatsRegistry.LastStats.SkippedUploadCount, Is.GreaterThanOrEqualTo(14));
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        [Test]
        public void PruneStalePendingDataRequests_RemovesStaleAndOverflowUnlockedPages_WithoutAllocating()
        {
            VirtualTextureSpaceDesc desc = CreateDesc(
                "StalePendingDataPrune",
                cachePageCount: 32,
                maxUploadsPerFrame: 4,
                virtualPageCountX: 8,
                virtualPageCountY: 8,
                mipCount: 4,
                feedbackCapacity: 64);
            int spaceId = VirtualTextureSystem.RegisterAddressSpace(desc, VTProceduralPageProducer.Instance);

            var lockedCoord = new VirtualTexturePageCoord(0, 0, 0);
            var refreshedCoord = new VirtualTexturePageCoord(1, 0, 0);
            var staleCoord0 = new VirtualTexturePageCoord(2, 0, 0);
            var staleCoord1 = new VirtualTexturePageCoord(3, 0, 0);
            var freshCoord0 = new VirtualTexturePageCoord(4, 0, 0);
            var freshCoord1 = new VirtualTexturePageCoord(5, 0, 0);

            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, lockedCoord, locked: true, frameIndex: 10), Is.True);
            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, refreshedCoord, locked: false, frameIndex: 10), Is.True);
            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, staleCoord0, locked: false, frameIndex: 10), Is.True);
            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, staleCoord1, locked: false, frameIndex: 10), Is.True);
            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, freshCoord0, locked: false, frameIndex: 30), Is.True);
            Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, freshCoord1, locked: false, frameIndex: 32), Is.True);

            // Refresh refreshedCoord via feedback on frame 31 so it is no longer stale.
            VirtualTextureSystem.InjectCompletedReadbackForTesting(
                CameraType.Game,
                VirtualTextureFeedbackProcessor.EncodeKey(spaceId, refreshedCoord));
            var frameData = new ContextContainer();
            var cameraCmd = new CommandBuffer();
            var endFrameCmd = new CommandBuffer();
            try
            {
                VirtualTextureSystem.ConfigureBudgets(
                    maxResidencyAllocationsPerFrame: 64,
                    maxPrefetchAllocationsPerFrame: 0,
                    maxPageUploadsPerFrame: 0,
                    maxUploadBytesPerFrame: 0);
                VirtualTextureSystem.BeginFrame(frameIndex: 31);
                VirtualTextureSystem.PrepareCameraForFrame(frameData, cameraCmd);
                VirtualTextureSystem.EndFrame(frameIndex: 31, endFrameCmd);

                // Age-based pruning removes staleCoord0 & staleCoord1 (age 25 >= 24) while keeping locked & refreshed pages.
                int agePruned = VirtualTextureSystem.PruneStalePendingDataRequestsForTesting(
                    spaceId,
                    frameIndex: 35,
                    staleAgeFrames: 24,
                    softPendingDataThreshold: 1,
                    hardPendingDataCap: 100,
                    allowAgePrune: true);
                Assert.That(agePruned, Is.EqualTo(2));

                // Hard-cap pruning drops oldest unlocked page (freshCoord0, frame 30) to reach cap = 3 (locked + refreshed + freshCoord1).
                int capPruned = VirtualTextureSystem.PruneStalePendingDataRequestsForTesting(
                    spaceId,
                    frameIndex: 35,
                    staleAgeFrames: 24,
                    softPendingDataThreshold: 100,
                    hardPendingDataCap: 3,
                    allowAgePrune: false);
                Assert.That(capPruned, Is.EqualTo(1));

                // Warm up scratch lists and verify zero managed allocations on repeated pruning.
                var extraCoord = new VirtualTexturePageCoord(6, 0, 0);
                Assert.That(VirtualTextureSystem.TryQueuePageResident(spaceId, extraCoord, locked: false, frameIndex: 10), Is.True);
                long allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
                int zeroAllocPruned = VirtualTextureSystem.PruneStalePendingDataRequestsForTesting(
                    spaceId,
                    frameIndex: 40,
                    staleAgeFrames: 24,
                    softPendingDataThreshold: 1,
                    hardPendingDataCap: 3,
                    allowAgePrune: true);
                long allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

                Assert.That(zeroAllocPruned, Is.EqualTo(1));
                Assert.That(allocatedBytes, Is.Zero);
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                cameraCmd.Dispose();
                endFrameCmd.Dispose();
            }
        }

        private sealed class CountingAvailablePageProducer : IVTPageProducer
        {
            private readonly IVTPageProducer m_Inner;

            internal CountingAvailablePageProducer(in VirtualTextureSpaceDesc desc)
            {
                m_Inner = VTRuntimeProducerUtility.Resolve(VTProceduralPageProducer.Instance, desc);
            }

            public string Name => nameof(CountingAvailablePageProducer);

            public VTProducerDesc ProducerDesc => m_Inner.ProducerDesc;

            internal int RequestPageDataCallCount { get; private set; }

            public VTPageRequestStatus RequestPageData(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                RequestPageDataCallCount += 1;
                return m_Inner.RequestPageData(desc, request);
            }

            public IVTPageUploadFinalizer ProducePageData(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                return m_Inner.ProducePageData(desc, request);
            }

            public void GatherTasks(global::System.Collections.Generic.List<IVTPageProducerTask> tasks)
            {
                m_Inner.GatherTasks(tasks);
            }

            public void CancelRequest(in VirtualTextureSpaceDesc desc, in VTRequest request)
            {
                m_Inner.CancelRequest(desc, request);
            }
        }

        private sealed class ManualUploadFenceHandle : IVTUploadFenceHandle
        {
            public bool IsPassed { get; set; }
        }

        private sealed class ManualUploadFenceFactory : IVTUploadFenceFactory
        {
            private readonly global::System.Collections.Generic.List<ManualUploadFenceHandle> m_Handles = new();

            public IVTUploadFenceHandle Create(CommandBuffer cmd)
            {
                var handle = new ManualUploadFenceHandle();
                m_Handles.Add(handle);
                return handle;
            }

            public void MarkAllPassed()
            {
                for (int handleIndex = 0; handleIndex < m_Handles.Count; handleIndex++)
                    m_Handles[handleIndex].IsPassed = true;
            }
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

        private static VirtualTextureSpaceDesc CreateDesc(
            string name,
            int cachePageCount,
            int maxUploadsPerFrame,
            int neighborPrefetchCount = 0,
            int virtualPageCountX = 4,
            int virtualPageCountY = 4,
            int mipCount = 3,
            int feedbackCapacity = 32,
            int maxResidencyAllocationsPerFrame = 0,
            int maxPrefetchAllocationsPerFrame = 0)
        {
            return new VirtualTextureSpaceDesc(
                name,
                pageSize: 128,
                borderSize: 4,
                virtualPageCountX: virtualPageCountX,
                virtualPageCountY: virtualPageCountY,
                mipCount: mipCount,
                cachePageCount: cachePageCount,
                graphicsFormat: GraphicsFormat.R8G8B8A8_UNorm,
                maxUploadsPerFrame: maxUploadsPerFrame,
                feedbackCapacity: feedbackCapacity,
                neighborPrefetchCount: neighborPrefetchCount,
                maxResidencyAllocationsPerFrame: maxResidencyAllocationsPerFrame,
                maxPrefetchAllocationsPerFrame: maxPrefetchAllocationsPerFrame);
        }

        private static void AssertClassification(
            in VTResidencyClassificationResult result,
            int pageIndex,
            int mipGap,
            VTResidencyRequestClassification classification)
        {
            Assert.That(result.PageIndex, Is.EqualTo(pageIndex));
            Assert.That(result.MipGap, Is.EqualTo(mipGap));
            Assert.That(result.Classification, Is.EqualTo(classification));
        }

        private static VirtualTextureAggregatedFeedbackRequest CreateAggregatedRequest(
            in VirtualTexturePageCoord pageCoord)
        {
            return CreateAggregatedRequest(
                pageCoord,
                hitCount: 1,
                cameraPriority: 0,
                VirtualTextureViewId.Invalid,
                isActiveView: false);
        }

        private static VirtualTextureAggregatedFeedbackRequest CreateAggregatedRequest(
            in VirtualTexturePageCoord pageCoord,
            int hitCount,
            int cameraPriority,
            VirtualTextureViewId viewId,
            bool isActiveView)
        {
            return new VirtualTextureAggregatedFeedbackRequest(
                spaceId: 1,
                pageCoord,
                hitCount,
                cameraPriority,
                viewId,
                isActiveView);
        }

        private static VTRequestPreparationResult CreatePreparedCandidate(
            in VirtualTextureAggregatedFeedbackRequest request)
        {
            var candidate = new VTPrefetchCandidate(
                request
#if VT_DEBUG
                , request.PageCoord,
                mipGap: 0,
                requestKind: VTPageRequestKind.Demand
#endif
            );
            return new VTRequestPreparationResult(
                default,
                candidate,
                hasCandidate: true);
        }

        private static void AssertPhysicalAtlas(
            Texture2D physicalAtlas,
            in VirtualTextureSpaceDesc desc,
            int groupLayerCount)
        {
            var layout = new VTPhysicalAtlasLayout(
                desc.PhysicalPageSize,
                desc.CachePageCount * groupLayerCount,
                SystemInfo.maxTextureSize);
            Assert.That(physicalAtlas.dimension, Is.EqualTo(TextureDimension.Tex2D));
            Assert.That(physicalAtlas.width, Is.EqualTo(layout.Width));
            Assert.That(physicalAtlas.height, Is.EqualTo(layout.Height));
            Assert.That(physicalAtlas.isReadable, Is.False);
        }

        private static Vector4 ToVector(Color32 color)
        {
            return new Vector4(
                color.r / 255f,
                color.g / 255f,
                color.b / 255f,
                color.a / 255f);
        }
    }
}
