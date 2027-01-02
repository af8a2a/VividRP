using System;
using System.IO;
using System.IO.Compression;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tests.SubSystem.SparseVolume
{
    public sealed class VividSparseVolumeStreamingTests
    {
        private string m_TempDir;

        [SetUp]
        public void SetUp()
        {
            m_TempDir = Path.Combine(Path.GetTempPath(), "VividSVTTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_TempDir);
            VividSparseVolumeStreamingManager.Deinitialize();
            VividSparseVolumeStreamingManager.ResetTelemetry();
            VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting = 0;
        }

        [TearDown]
        public void TearDown()
        {
            VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting = 0;
            VividSparseVolumeStreamingManager.Deinitialize();
            VividSparseVolumeStreamingManager.ResetTelemetry();

            if (!string.IsNullOrEmpty(m_TempDir) && Directory.Exists(m_TempDir))
            {
                try
                {
                    Directory.Delete(m_TempDir, recursive: true);
                }
                catch
                {
                    // Best-effort temp cleanup
                }
            }
        }

        [Test]
        public void PendingQueue_UrgentCacheMissPreemptsLookaheadPrefetches()
        {
            VividSparseVolumeStreamingManager.ClearPendingQueueForTesting();
            var assetId = EntityId.FromULong(1001ul);

            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 12, minMip: 0, maxMip: 1,
                VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, lookaheadDistance: 2));
            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 11, minMip: 0, maxMip: 1,
                VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, lookaheadDistance: 1));
            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 9, minMip: 0, maxMip: 0,
                VividSparseVolumeStreamingManager.AsyncReadPriority.UpgradeMip, lookaheadDistance: 0));
            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 10, minMip: 0, maxMip: 1,
                VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameB, lookaheadDistance: 0));
            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 8, minMip: 0, maxMip: 1,
                VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameA, lookaheadDistance: 0));

            Assert.AreEqual(5, VividSparseVolumeStreamingManager.PendingAsyncRequestCount);

            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int f0, out _, out _, out var p0, out _));
            Assert.AreEqual(8, f0);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameA, p0);

            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int f1, out _, out _, out var p1, out _));
            Assert.AreEqual(10, f1);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameB, p1);

            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int f2, out _, out _, out var p2, out _));
            Assert.AreEqual(9, f2);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.UpgradeMip, p2);

            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int f3, out _, out _, out var p3, out byte d3));
            Assert.AreEqual(11, f3);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, p3);
            Assert.AreEqual(1, d3);

            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int f4, out _, out _, out var p4, out byte d4));
            Assert.AreEqual(12, f4);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, p4);
            Assert.AreEqual(2, d4);

            Assert.AreEqual(0, VividSparseVolumeStreamingManager.PendingAsyncRequestCount);
        }

        [Test]
        public void PendingQueue_DeduplicatesAndPromotesPriorityAndWidensMipRange()
        {
            VividSparseVolumeStreamingManager.ClearPendingQueueForTesting();
            var assetId = EntityId.FromULong(1002ul);

            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 5, minMip: 2, maxMip: 3,
                VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, lookaheadDistance: 2));

            // Duplicate frame with higher priority and finer mip range should promote in-place
            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 5, minMip: 0, maxMip: 2,
                VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameA, lookaheadDistance: 0));

            Assert.AreEqual(1, VividSparseVolumeStreamingManager.PendingAsyncRequestCount);

            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int frameIdx, out int minMip, out int maxMip, out var priority, out byte dist));
            Assert.AreEqual(5, frameIdx);
            Assert.AreEqual(0, minMip);
            Assert.AreEqual(3, maxMip);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameA, priority);
            Assert.AreEqual(0, dist);
        }

        [Test]
        public void PendingQueue_EvictsFarthestLookaheadWhenFull_AndTracksDroppedPrefetches()
        {
            VividSparseVolumeStreamingManager.ClearPendingQueueForTesting();
            VividSparseVolumeStreamingManager.ResetTelemetry();
            var assetId = EntityId.FromULong(1003ul);

            // Fill queue to capacity (32): 16 near lookahead (dist=1), 16 far lookahead (dist=2)
            for (int i = 0; i < 16; i++)
            {
                Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                    assetId, frameIndex: i, minMip: 0, maxMip: 1,
                    VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, lookaheadDistance: 1));
            }

            for (int i = 16; i < 32; i++)
            {
                Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                    assetId, frameIndex: i, minMip: 0, maxMip: 1,
                    VividSparseVolumeStreamingManager.AsyncReadPriority.Lookahead, lookaheadDistance: 2));
            }

            Assert.AreEqual(32, VividSparseVolumeStreamingManager.PendingAsyncRequestCount);
            Assert.AreEqual(0, VividSparseVolumeStreamingManager.TotalDroppedPrefetches);

            // Urgent miss must evict a farthest lookahead (dist=2) entry
            Assert.IsTrue(VividSparseVolumeStreamingManager.EnqueuePendingForTesting(
                assetId, frameIndex: 99, minMip: 0, maxMip: 1,
                VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameA, lookaheadDistance: 0));

            Assert.AreEqual(32, VividSparseVolumeStreamingManager.PendingAsyncRequestCount);
            Assert.AreEqual(1, VividSparseVolumeStreamingManager.TotalDroppedPrefetches);

            // Dequeueing first must return the urgent miss
            Assert.IsTrue(VividSparseVolumeStreamingManager.TryDequeueHighestPriorityPendingForTesting(
                out _, out int firstFrame, out _, out _, out var firstPrio, out _));
            Assert.AreEqual(99, firstFrame);
            Assert.AreEqual(VividSparseVolumeStreamingManager.AsyncReadPriority.UrgentFrameA, firstPrio);
        }

        [Test]
        public void WorkerPool_SlotCountScalesWithCoreCount_AndClampsBounds()
        {
            Assert.AreEqual(4, VividSparseVolumeStreamingManager.ComputeDefaultAsyncWorkerSlotCount(2));
            Assert.AreEqual(4, VividSparseVolumeStreamingManager.ComputeDefaultAsyncWorkerSlotCount(8));
            Assert.AreEqual(6, VividSparseVolumeStreamingManager.ComputeDefaultAsyncWorkerSlotCount(12));
            Assert.AreEqual(6, VividSparseVolumeStreamingManager.ComputeDefaultAsyncWorkerSlotCount(32));

            int prev = VividSparseVolumeStreamingManager.AsyncWorkerSlotCount;
            try
            {
                VividSparseVolumeStreamingManager.AsyncWorkerSlotCount = 1;
                Assert.AreEqual(VividSparseVolumeStreamingManager.MinAsyncWorkerSlots, VividSparseVolumeStreamingManager.AsyncWorkerSlotCount);

                VividSparseVolumeStreamingManager.AsyncWorkerSlotCount = 64;
                Assert.AreEqual(VividSparseVolumeStreamingManager.MaxAsyncWorkerSlots, VividSparseVolumeStreamingManager.AsyncWorkerSlotCount);
            }
            finally
            {
                VividSparseVolumeStreamingManager.AsyncWorkerSlotCount = prev;
            }
        }

        [Test]
        public void AsyncWorkers_ReuseFileHandles_AndReleaseWithoutRacesOnInvalidateAndDeinitialize()
        {
            string svtPath = Path.Combine(m_TempDir, "handle_lifecycle_test.vividsvt");
            WriteTestSvtV3File(svtPath, frameCount: 8, mipLevelCount: 2);

            var assetId = EntityId.FromULong(2001ul);
            VividSparseVolumeStreamingManager.AsyncWorkerSlotCount = 4;

            for (int f = 0; f < 8; f++)
            {
                Assert.IsTrue(VividSparseVolumeStreamingManager.QueueFileReadForTesting(assetId, svtPath, f));
            }

            Assert.IsTrue(
                VividSparseVolumeStreamingManager.WaitAndRecycleCompletedWorkersForTesting(5000, out int completed),
                "Expected all queued async reads to complete within timeout.");
            Assert.GreaterOrEqual(completed, 1);
            Assert.Greater(VividSparseVolumeStreamingManager.TotalAsyncDiskBytesRead, 0L);
            Assert.Greater(VividSparseVolumeStreamingManager.ActiveCachedWorkerStreamCount, 0,
                "Expected async workers to cache persistent read-only FileStreams.");

            // InvalidateAsset must release every cached worker handle for this asset without race conditions
            VividSparseVolumeStreamingManager.InvalidateAssetInternal(assetId);
            Assert.AreEqual(0, VividSparseVolumeStreamingManager.ActiveCachedWorkerStreamCount,
                "InvalidateAsset must dispose all cached worker FileStreams for the invalidated asset.");

            // Opening with FileShare.None proves no OS file handle remains open
            using (var exclusive = new FileStream(svtPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Greater(exclusive.Length, 0L);
            }

            // Stress concurrent reads immediately followed by Deinitialize
            for (int iter = 0; iter < 5; iter++)
            {
                for (int f = 0; f < 8; f++)
                {
                    Assert.IsTrue(VividSparseVolumeStreamingManager.QueueFileReadForTesting(assetId, svtPath, f));
                }
                VividSparseVolumeStreamingManager.Deinitialize();
                Assert.AreEqual(0, VividSparseVolumeStreamingManager.ActiveCachedWorkerStreamCount,
                    "Deinitialize must dispose all cached worker FileStreams without race conditions.");

                using (var exclusive = new FileStream(svtPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.Greater(exclusive.Length, 0L);
                }
            }
        }

        [Test]
        public void RecordCompute_RuntimePlayback_NeverLoadsSynchronously_RegressionTest()
        {
            Assert.IsFalse(ResolvePolicyWithOverride(1), "Runtime playback must resolve allowSyncLoad = false.");
            Assert.IsTrue(ResolvePolicyWithOverride(-1), "Edit Mode scrubbing must resolve allowSyncLoad = true.");

            string svtPath = Path.Combine(m_TempDir, "record_compute_regression.vividsvt");
            WriteTestSvtV3File(svtPath, frameCount: 4, mipLevelCount: 2);

            var asset = ScriptableObject.CreateInstance<VividSparseVolumeAsset>();
            asset.streamAssetPath = svtPath;
            asset.frameCount = 4;
            asset.frameRate = 24.0f;
            asset.volumeResolution = new Vector3Int(16, 16, 16);
            asset.pageTableResolution = new Vector3Int(1, 1, 1);
            asset.mipLevelCount = 2;

            var camGo = new GameObject("TestSvtCamera");
            var svGo = new GameObject("TestSvtVolume");
            var cmd = new CommandBuffer { name = "SvtRegressionTest" };
            var frameData = new ContextContainer();
            try
            {
                var cam = camGo.AddComponent<Camera>();
                cam.transform.position = new Vector3(0.0f, 0.0f, -10.0f);
                cam.transform.LookAt(Vector3.zero);

                var sv = svGo.AddComponent<VividSparseVolumeComponent>();
                sv.asset = asset;
                sv.isPlaying = true;
                sv.currentFrame = 0.0f;
                sv.extinctionScale = 4.0f;

                var camData = frameData.GetOrCreate<VividCameraData>();
                camData.camera = cam;
                camData.frameIndex = 1;

                var smokeData = frameData.GetOrCreate<VividFluidSmokeFrameData>();
                smokeData.isActive = true;
                smokeData.renderedThisFrame = false;
                smokeData.activeVolumes.Clear();
                smokeData.activeSparseVolumes.Clear();
                smokeData.activeSparseVolumes.Add(sv);

                VividHeterogeneousVolumeRenderer.Initialize();
                if (!VividHeterogeneousVolumeRenderer.IsReady)
                    Assert.Ignore("VividHeterogeneousVolumeRenderer compute shaders unavailable in this test environment.");

                VividSparseVolumeStreamingManager.ResetTelemetry();
                VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting = 1; // Simulate Application.isPlaying == true

                VividHeterogeneousVolumeRenderer.RecordCompute(cmd, frameData, smokeData, 64, 64, depthTexture: null);

                Assert.AreEqual(0L, VividSparseVolumeStreamingManager.TotalSyncDiskBytesRead,
                    "Regression: RecordCompute performed synchronous disk I/O during active runtime playback.");
            }
            finally
            {
                VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting = 0;
                cmd.Release();
                frameData.Dispose();
                UnityEngine.Object.DestroyImmediate(svGo);
                UnityEngine.Object.DestroyImmediate(camGo);
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void TryPrepareRenderBinding_CacheMissDuringPlayback_FallsBackToLastResidentFrame()
        {
            string svtPath = Path.Combine(m_TempDir, "fallback_test.vividsvt");
            WriteTestSvtV3File(svtPath, frameCount: 6, mipLevelCount: 2);

            var asset = ScriptableObject.CreateInstance<VividSparseVolumeAsset>();
            asset.streamAssetPath = svtPath;
            asset.frameCount = 6;
            asset.frameRate = 24.0f;
            asset.volumeResolution = new Vector3Int(16, 16, 16);
            asset.pageTableResolution = new Vector3Int(1, 1, 1);
            asset.mipLevelCount = 2;

            var svGo = new GameObject("TestSvtFallbackVolume");
            var cmd = new CommandBuffer { name = "SvtFallbackTest" };
            try
            {
                VividSparseVolumeStreamingManager.Initialize();
                if (!VividSparseVolumeStreamingManager.IsReady)
                    Assert.Ignore("VividSparseVolumeStreamingManager upload compute shader unavailable in this test environment.");

                var sv = svGo.AddComponent<VividSparseVolumeComponent>();
                sv.asset = asset;
                sv.isPlaying = false;
                sv.currentFrame = 0.0f;
                sv.enableFrameInterpolation = true;

                // Warm up Frame 0 synchronously so BoundFrameA == 0 is resident
                bool loaded0 = VividSparseVolumeStreamingManager.TryPrepareRenderBinding(
                    cmd, sv, requestedMinMip: 0, out var binding0, allowSyncLoad: true, frameClock: 1);
                Assert.IsTrue(loaded0);
                Assert.IsTrue(binding0.Valid);
                Assert.AreEqual(0, binding0.FrameA);

                // Jump to uncached frames 4..5 with non-blocking playback
                VividSparseVolumeStreamingManager.ResetTelemetry();
                sv.currentFrame = 4.5f;
                bool fellBack = VividSparseVolumeStreamingManager.TryPrepareRenderBinding(
                    cmd, sv, requestedMinMip: 0, out var bindingFallback, allowSyncLoad: false, frameClock: 2);

                Assert.IsTrue(fellBack, "Expected non-blocking cache miss to fall back to last resident frame.");
                Assert.IsTrue(bindingFallback.Valid);
                Assert.AreEqual(0, bindingFallback.FrameA, "Fallback must bind last resident FrameA.");
                Assert.AreEqual(0, bindingFallback.FrameB, "Fallback must disable temporal blending (FrameB == FrameA).");
                Assert.AreEqual(0L, VividSparseVolumeStreamingManager.TotalSyncDiskBytesRead);
                Assert.AreEqual(1L, VividSparseVolumeStreamingManager.TotalCacheMissFallbackFrames);
            }
            finally
            {
                cmd.Release();
                UnityEngine.Object.DestroyImmediate(svGo);
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        private static bool ResolvePolicyWithOverride(int mode)
        {
            int prev = VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting;
            try
            {
                VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting = mode;
                return VividHeterogeneousVolumeRenderer.ResolveRecordComputeAllowSyncLoad();
            }
            finally
            {
                VividHeterogeneousVolumeRenderer.s_OverridePlayModeForTesting = prev;
            }
        }

        private static void WriteTestSvtV3File(string path, int frameCount, int mipLevelCount)
        {
            uint flags = VividSparseVolumeFormat.PackHeaderFlags(deflateCompressed: true, mipLevelCount, perMipPayloads: true);
            uint frameTableOffset = (uint)VividSparseVolumeFormat.HeaderSizeBytes;
            long dirBytes = (long)frameCount * VividSparseVolumeFormat.FrameEntrySizeBytes;
            long sliceBytes = (long)frameCount * mipLevelCount * VividSparseVolumeFormat.MipSliceEntrySizeBytes;
            long payloadCursor = frameTableOffset + dirBytes + sliceBytes;

            var directory = new VividSparseVolumeFormat.FrameDirectoryEntry[frameCount];
            var slices = new VividSparseVolumeFormat.MipSliceEntry[frameCount * mipLevelCount];
            var payloads = new byte[frameCount * mipLevelCount][];

            int brickUncompBytes = sizeof(uint) + VividSparseVolumeFormat.BytesPerPaddedBrick;
            var raw = new byte[brickUncompBytes];

            for (int f = 0; f < frameCount; f++)
            {
                long frameStart = payloadCursor;
                int frameComp = 0;
                int frameUncomp = 0;
                int frameBricks = 0;

                // v3 stores mips coarsest -> finest per frame
                for (int m = mipLevelCount - 1; m >= 0; m--)
                {
                    uint packedCoord = VividSparseVolumeFormat.PackPageCoord(0, 0, 0, m);
                    Buffer.BlockCopy(BitConverter.GetBytes(packedCoord), 0, raw, 0, sizeof(uint));
                    raw[sizeof(uint)] = (byte)((f + m + 1) & 0xFF);

                    byte[] compressed;
                    using (var ms = new MemoryStream())
                    {
                        using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                            ds.Write(raw, 0, raw.Length);
                        compressed = ms.ToArray();
                    }

                    int sliceIdx = f * mipLevelCount + m;
                    slices[sliceIdx] = new VividSparseVolumeFormat.MipSliceEntry
                    {
                        PayloadOffset = payloadCursor,
                        CompressedBytes = compressed.Length,
                        ActiveBrickCount = 1
                    };
                    payloads[sliceIdx] = compressed;

                    payloadCursor += compressed.Length;
                    frameComp += compressed.Length;
                    frameUncomp += raw.Length;
                    frameBricks += 1;
                }

                directory[f] = new VividSparseVolumeFormat.FrameDirectoryEntry
                {
                    PayloadOffset = frameStart,
                    CompressedPayloadBytes = frameComp,
                    UncompressedPayloadBytes = frameUncomp,
                    ActiveBrickCount = frameBricks
                };
            }

            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var bw = new BinaryWriter(fs);

            bw.Write(VividSparseVolumeFormat.Magic);
            bw.Write(VividSparseVolumeFormat.Version);
            bw.Write(frameCount);
            bw.Write(24.0f);
            bw.Write(16);
            bw.Write(16);
            bw.Write(16);
            bw.Write(1);
            bw.Write(1);
            bw.Write(1);
            bw.Write(6.0f);
            bw.Write(6.0f);
            bw.Write(6.0f);
            bw.Write((uint)mipLevelCount);
            bw.Write(flags);
            bw.Write(frameTableOffset);

            for (int f = 0; f < frameCount; f++)
            {
                bw.Write(directory[f].PayloadOffset);
                bw.Write(directory[f].CompressedPayloadBytes);
                bw.Write(directory[f].UncompressedPayloadBytes);
                bw.Write(directory[f].ActiveBrickCount);
                bw.Write(directory[f].Reserved0);
                bw.Write(directory[f].Reserved1);
            }

            for (int i = 0; i < slices.Length; i++)
            {
                bw.Write(slices[i].PayloadOffset);
                bw.Write(slices[i].CompressedBytes);
                bw.Write(slices[i].ActiveBrickCount);
            }

            for (int f = 0; f < frameCount; f++)
            {
                for (int m = mipLevelCount - 1; m >= 0; m--)
                {
                    bw.Write(payloads[f * mipLevelCount + m]);
                }
            }
        }
    }
}
