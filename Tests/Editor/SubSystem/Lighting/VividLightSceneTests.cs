using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.Lighting;

namespace VividRP.Editor.Tests.SubSystem.Lighting
{
    public sealed class VividLightSceneTests
    {
        private sealed class TestDynamicLightProvider : IVividDynamicLightProvider
        {
            public int Count;
            public float3 BasePosition;
            public float Range = 6.0f;

            public int EstimatedLightCount => Count;

            public int WriteDynamicLights(
                int dynamicBaseSlot,
                NativeSlice<VividLocalLightCullGpuData> cullDst,
                NativeSlice<VividLocalLightShadingGpuData> shadingDst,
                NativeSlice<VividLocalLightCullRecord> cullRecordDst)
            {
                int n = math.min(Count, cullDst.Length);
                for (int i = 0; i < n; i++)
                {
                    var desc = VividTransientLocalLightDesc.CreatePoint(
                        BasePosition + new float3(i * 1.5f, 0.0f, 0.0f),
                        Range,
                        new float3(1.0f, 0.5f, 0.25f));
                    VividLocalLightPacker.PackTransientLight(
                        dynamicBaseSlot + i,
                        in desc,
                        out VividLocalLightCullGpuData cullData,
                        out VividLocalLightShadingGpuData shadingData,
                        out VividLocalLightCullRecord cullRecord);
                    cullDst[i] = cullData;
                    shadingDst[i] = shadingData;
                    cullRecordDst[i] = cullRecord;
                }

                return n;
            }
        }

        [Test]
        public void GpuStructs_HaveExactSequentialAbiLayoutAndOffsets()
        {
            Assert.IsTrue(typeof(VividLocalLightCullGpuData).IsLayoutSequential);
            Assert.IsTrue(typeof(VividLocalLightShadingGpuData).IsLayoutSequential);
            Assert.IsTrue(typeof(VividDirectionalLightGpuData).IsLayoutSequential);
            Assert.IsTrue(typeof(VividLocalLightCullRecord).IsLayoutSequential);
            Assert.IsTrue(typeof(VividShadowLightCandidate).IsLayoutSequential);

            Assert.AreEqual(64, UnsafeUtility.SizeOf<VividLocalLightCullGpuData>());
            Assert.AreEqual(64, VividLocalLightCullGpuData.Stride);
            Assert.AreEqual(0, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.positionWS)).ToInt32());
            Assert.AreEqual(12, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.range)).ToInt32());
            Assert.AreEqual(16, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.cullingCenterWS)).ToInt32());
            Assert.AreEqual(28, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.cullingRadius)).ToInt32());
            Assert.AreEqual(32, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.rotationWS)).ToInt32());
            Assert.AreEqual(48, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.shapeParams)).ToInt32());
            Assert.AreEqual(60, Marshal.OffsetOf<VividLocalLightCullGpuData>(nameof(VividLocalLightCullGpuData.typeAndFlags)).ToInt32());

            Assert.AreEqual(128, UnsafeUtility.SizeOf<VividLocalLightShadingGpuData>());
            Assert.AreEqual(128, VividLocalLightShadingGpuData.Stride);
            Assert.AreEqual(0, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.positionWS)).ToInt32());
            Assert.AreEqual(12, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.range)).ToInt32());
            Assert.AreEqual(16, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.color)).ToInt32());
            Assert.AreEqual(28, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.typeAndFlags)).ToInt32());
            Assert.AreEqual(32, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.directionWS)).ToInt32());
            Assert.AreEqual(44, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.rangeAttenuationScale)).ToInt32());
            Assert.AreEqual(48, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.rightWS)).ToInt32());
            Assert.AreEqual(60, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.rangeAttenuationBias)).ToInt32());
            Assert.AreEqual(64, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.upWS)).ToInt32());
            Assert.AreEqual(76, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.shadowStrength)).ToInt32());
            Assert.AreEqual(80, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.shapeParams)).ToInt32());
            Assert.AreEqual(96, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.volumetricDimmer)).ToInt32());
            Assert.AreEqual(108, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.renderingLayerMask)).ToInt32());
            Assert.AreEqual(112, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.power)).ToInt32());
            Assert.AreEqual(116, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.indirectMultiplier)).ToInt32());
            Assert.AreEqual(120, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.spotConeAxisScale)).ToInt32());
            Assert.AreEqual(124, Marshal.OffsetOf<VividLocalLightShadingGpuData>(nameof(VividLocalLightShadingGpuData.reserved)).ToInt32());

            Assert.AreEqual(64, UnsafeUtility.SizeOf<VividDirectionalLightGpuData>());
            Assert.AreEqual(48, UnsafeUtility.SizeOf<VividLocalLightCullRecord>());
            Assert.AreEqual(64, UnsafeUtility.SizeOf<VividShadowLightCandidate>());
        }

        [Test]
        public void PersistentHandles_PreserveStableSlots_BumpGeneration_AndSwapBackDenseRecords()
        {
            using var scene = new VividLightScene(initialPersistentCapacity: 64, initialDynamicCapacity: 64);

            VividLightHandle h1 = scene.UpsertSyntheticLocalLight(101ul, VividLocalLightKind.Point, new float3(1, 2, 3), quaternion.identity, 10f, new float3(1, 1, 1));
            VividLightHandle h2 = scene.UpsertSyntheticLocalLight(102ul, VividLocalLightKind.Spot, new float3(4, 5, 6), quaternion.identity, 12f, new float3(2, 1, 0), castShadows: true);
            VividLightHandle h3 = scene.UpsertSyntheticLocalLight(103ul, VividLocalLightKind.Rect, new float3(7, 8, 9), quaternion.identity, 8f, new float3(0, 2, 1), areaSize: new float2(2f, 3f));

            Assert.IsTrue(scene.IsHandleValid(h1));
            Assert.IsTrue(scene.IsHandleValid(h2));
            Assert.IsTrue(scene.IsHandleValid(h3));
            Assert.AreEqual(3, scene.ActivePersistentLocalCount);

            // Deactivating keeps slot reserved (anti-thrashing) while removing from dense active records and clearing Active bit.
            VividLightHandle h2Disabled = scene.UpsertSyntheticLocalLight(102ul, VividLocalLightKind.Spot, new float3(4, 5, 6), quaternion.identity, 12f, new float3(2, 1, 0), active: false);
            Assert.AreEqual(h2.Index, h2Disabled.Index);
            Assert.AreEqual(h2.Generation, h2Disabled.Generation);
            Assert.AreEqual(2, scene.ActivePersistentLocalCount);
            Assert.IsFalse(VividLocalLightFlagUtility.IsActive(scene.CullGpuMirror[h2.Index].typeAndFlags));

            // Removing h1 frees its slot and swaps back dense array; reallocating reuses slot with bumped generation.
            Assert.IsTrue(scene.RemoveSyntheticLight(101ul));
            Assert.IsFalse(scene.IsHandleValid(h1));
            Assert.AreEqual(1, scene.ActivePersistentLocalCount);
            Assert.AreEqual(h3.Index, scene.DenseCullRecords[0].stableSlotIndex);

            VividLightHandle h4 = scene.UpsertSyntheticLocalLight(104ul, VividLocalLightKind.Point, new float3(0, 0, 0), quaternion.identity, 5f, new float3(1, 0, 0));
            Assert.AreEqual(h1.Index, h4.Index);
            Assert.AreNotEqual(h1.Generation, h4.Generation);
            Assert.IsFalse(scene.IsHandleValid(h1));
            Assert.IsTrue(scene.IsHandleValid(h4));

            // A new scene invalidates handles from the previous scene via SceneToken.
            using var otherScene = new VividLightScene(64, 64);
            Assert.IsFalse(otherScene.IsHandleValid(h4));
        }

        [Test]
        public void IncrementalGpuUpload_SteadyStateIsZeroBytes_AndScatterUpdatesExactSlotOnGpu()
        {
            using var scene = new VividLightScene(initialPersistentCapacity: 64, initialDynamicCapacity: 64);
            using var bufferSet = new VividLightSceneBufferSet();

            VividLightHandle h0 = scene.UpsertSyntheticLocalLight(201ul, VividLocalLightKind.Point, new float3(1f, 2f, 3f), quaternion.identity, 10f, new float3(1f, 0.5f, 0.25f));
            VividLightHandle h1 = scene.UpsertSyntheticLocalLight(202ul, VividLocalLightKind.Point, new float3(5f, 6f, 7f), quaternion.identity, 15f, new float3(0.25f, 1f, 0.5f));

            // Initial full upload
            bufferSet.UploadIfNeeded(scene);
            VividLightSceneStats initialStats = scene.GetStats();
            Assert.Greater(initialStats.LastUploadByteCount, 0L);
            Assert.AreEqual(0, scene.DirtyPersistentSlotCount);

            // Steady state: 0 dirty slots -> 0 bytes uploaded
            bufferSet.UploadIfNeeded(scene);
            VividLightSceneStats steadyStats = scene.GetStats();
            Assert.AreEqual(0, steadyStats.LastUploadRangeCount);
            Assert.AreEqual(0L, steadyStats.LastUploadByteCount);

            // Mutate only h1 -> dirty-only upload of 1 slot (192 B if Compute Scatter available)
            scene.UpsertSyntheticLocalLight(202ul, VividLocalLightKind.Point, new float3(11f, 12f, 13f), quaternion.identity, 20f, new float3(3f, 2f, 1f));
            Assert.AreEqual(1, scene.DirtyPersistentSlotCount);
            bufferSet.UploadIfNeeded(scene);

            if (bufferSet.LastUploadUsedComputeScatter)
            {
                Assert.AreEqual(VividLocalLightCullGpuData.Stride + VividLocalLightShadingGpuData.Stride, scene.GetStats().LastUploadByteCount);
            }

            // Read back GPU buffers and verify h0 untouched and h1 updated accurately.
            var cullReadback = new VividLocalLightCullGpuData[scene.TotalCapacity];
            var shadingReadback = new VividLocalLightShadingGpuData[scene.TotalCapacity];
            bufferSet.LocalLightCullBuffer.GetData(cullReadback);
            bufferSet.LocalLightShadingBuffer.GetData(shadingReadback);

            Assert.AreEqual(1f, cullReadback[h0.Index].positionWS.x, 1e-4f);
            Assert.AreEqual(10f, cullReadback[h0.Index].range, 1e-4f);
            Assert.AreEqual(11f, cullReadback[h1.Index].positionWS.x, 1e-4f);
            Assert.AreEqual(20f, cullReadback[h1.Index].range, 1e-4f);
            Assert.AreEqual(3f, shadingReadback[h1.Index].color.x, 1e-4f);
        }

        [Test]
        public void DynamicZoneB_AndMidFrameZoneAMutation_PreserveDynamicSlotsWithoutPerturbingZoneA()
        {
            using var scene = new VividLightScene(initialPersistentCapacity: 64, initialDynamicCapacity: 64);
            var provider = new TestDynamicLightProvider { Count = 3, BasePosition = new float3(2f, 1f, 8f) };
            scene.RegisterDynamicProvider(provider);

            VividLightHandle persistent = scene.UpsertSyntheticLocalLight(301ul, VividLocalLightKind.Point, new float3(0f, 1f, 5f), quaternion.identity, 6f, new float3(1f, 1f, 1f));
            scene.EmitTransientLight(VividTransientLocalLightDesc.CreatePoint(new float3(-2f, 1f, 6f), 4f, new float3(4f, 2f, 0f)));
            scene.SyncDynamicLights();

            Assert.AreEqual(1, scene.ActivePersistentLocalCount);
            Assert.AreEqual(4, scene.ActiveDynamicLocalCount);
            Assert.AreEqual(5, scene.ActiveTotalLocalCount);
            Assert.AreEqual(scene.DynamicBaseSlot, scene.DenseCullRecords[1].stableSlotIndex);
            Assert.IsTrue(VividLocalLightFlagUtility.IsDynamicZone(scene.CullGpuMirror[scene.DynamicBaseSlot].typeAndFlags));

            // Mid-frame Zone A mutation truncates and re-appends cached dynamic tail safely.
            scene.UpsertSyntheticLocalLight(301ul, VividLocalLightKind.Point, new float3(0.5f, 1f, 5f), quaternion.identity, 6f, new float3(1f, 1f, 1f));
            scene.EnsureDynamicTailAppended();
            Assert.AreEqual(1, scene.ActivePersistentLocalCount);
            Assert.AreEqual(4, scene.ActiveDynamicLocalCount);
            Assert.AreEqual(5, scene.ActiveTotalLocalCount);
            Assert.IsTrue(scene.IsHandleValid(persistent));
        }

        [Test]
        public void BurstCameraCull_ProducesDeterministic4BucketOrder_SceneIsolation_AndReGIRBehindCamera()
        {
            using var scene = new VividLightScene(64, 64);
            using var cullState = new VividLightCameraCullState();

            // Camera at origin looking down +Z (standard Unity view matrix looks along -Z in view space, so world +Z is forward).
            Matrix4x4 view = Matrix4x4.LookAt(Vector3.zero, Vector3.forward, Vector3.up).inverse;
            // Unity's camera.worldToCameraMatrix flips Z relative to Transform.worldToLocalMatrix.
            view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(Vector3.zero, Quaternion.identity, Vector3.one).inverse;
            Matrix4x4 proj = Matrix4x4.Perspective(60f, 16f / 9f, 0.1f, 100f);

            // Insert in reverse bucket order to prove deterministic 4-bucket sorting: [SP | SA | UP | UA].
            VividLightHandle ua = scene.UpsertSyntheticLocalLight(401ul, VividLocalLightKind.Rect, new float3(0, 0, 10), quaternion.identity, 5f, new float3(1, 1, 1), castShadows: false, areaSize: new float2(2, 2));
            VividLightHandle up = scene.UpsertSyntheticLocalLight(402ul, VividLocalLightKind.Point, new float3(1, 0, 12), quaternion.identity, 5f, new float3(1, 1, 1), castShadows: false);
            VividLightHandle sa = scene.UpsertSyntheticLocalLight(403ul, VividLocalLightKind.Tube, new float3(-1, 0, 14), quaternion.identity, 6f, new float3(1, 1, 1), castShadows: true, areaSize: new float2(3, 0));
            VividLightHandle sp = scene.UpsertSyntheticLocalLight(404ul, VividLocalLightKind.Spot, new float3(0, 1, 15), quaternion.identity, 8f, new float3(1, 1, 1), castShadows: true);

            // Behind camera (-Z): culled from frustum, MUST still be included in ReGIR world box!
            VividLightHandle behind = scene.UpsertSyntheticLocalLight(405ul, VividLocalLightKind.Point, new float3(0, 0, -20), quaternion.identity, 5f, new float3(1, 1, 1), castShadows: false);

            // Preview scene light: MUST be excluded by main camera (sceneHandle == 0).
            scene.UpsertSyntheticLocalLight(406ul, VividLocalLightKind.Point, new float3(0, 0, 10), quaternion.identity, 5f, new float3(1, 1, 1), sceneHandle: 999, isPreviewScene: true);

            // Layer-masked light: excluded when cameraCullingMask doesn't match.
            scene.UpsertSyntheticLocalLight(407ul, VividLocalLightKind.Point, new float3(0, 0, 10), quaternion.identity, 5f, new float3(1, 1, 1), cullingMask: 1 << 10);

            cullState.ScheduleWithMatrices(
                cameraEntityIdKey: 1ul,
                viewMatrix: view,
                projectionMatrix: proj,
                pixelWidth: 1920,
                pixelHeight: 1080,
                cameraCullingMask: 1 << 0,
                cameraSceneHandle: 0,
                cameraPosWS: float3.zero,
                cameraFovDeg: 60f,
                isOrthographic: false,
                orthoHalfHeight: 5f,
                scene: scene,
                frameIndex: 1,
                pendingToken: 1u);
            cullState.Complete(uploadGpuIndexBuffers: false);

            VividLightCameraCullSummary s = cullState.Summary;
            Assert.AreEqual(4, s.VisibleLocalLightCount);
            Assert.AreEqual(1, s.ShadowedPunctualCount);
            Assert.AreEqual(1, s.ShadowedAreaCount);
            Assert.AreEqual(1, s.UnshadowedPunctualCount);
            Assert.AreEqual(1, s.UnshadowedAreaCount);
            Assert.AreEqual(2, s.ShadowCandidateCount);
            Assert.AreEqual(5, s.ReGIRLightCount); // 4 visible + 1 behind camera within 80m box!

            Assert.AreEqual((uint) sp.Index, cullState.VisibleLocalLightSlots[0]);
            Assert.AreEqual((uint) sa.Index, cullState.VisibleLocalLightSlots[1]);
            Assert.AreEqual((uint) up.Index, cullState.VisibleLocalLightSlots[2]);
            Assert.AreEqual((uint) ua.Index, cullState.VisibleLocalLightSlots[3]);

            bool foundBehindInReGIR = false;
            for (int i = 0; i < s.ReGIRLightCount; i++)
            {
                if (cullState.ReGIRLightSlots[i] == (uint) behind.Index)
                    foundBehindInReGIR = true;
            }
            Assert.IsTrue(foundBehindInReGIR);

            // Verify projected screen diameter is positive for shadow candidates.
            for (int i = 0; i < s.ShadowCandidateCount; i++)
                Assert.Greater(cullState.ShadowCandidates[i].projectedScreenDiameterPx, 0.0f);
        }

        [Test]
        public void SteadyStateFrame_AllocatesZeroManagedBytes()
        {
            using var scene = new VividLightScene(128, 64);
            using var bufferSet = new VividLightSceneBufferSet();
            using var cullState = new VividLightCameraCullState();

            for (int i = 0; i < 64; i++)
            {
                scene.UpsertSyntheticLocalLight(
                    (ulong) (1000 + i),
                    VividLocalLightKind.Point,
                    new float3((i % 8) * 2f - 7f, 1f, 5f + (i / 8) * 3f),
                    quaternion.identity,
                    8f,
                    new float3(1f, 1f, 1f),
                    castShadows: (i & 7) == 0);
            }

            Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));
            Matrix4x4 proj = Matrix4x4.Perspective(60f, 16f / 9f, 0.1f, 100f);

            // Warmup pass
            scene.SyncDynamicLights();
            bufferSet.UploadIfNeeded(scene);
            cullState.ScheduleWithMatrices(1ul, view, proj, 1920, 1080, -1, 0, float3.zero, 60f, false, 5f, scene, 1, 1u);
            cullState.Complete(uploadGpuIndexBuffers: true);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 2; frame <= 10; frame++)
            {
                scene.SyncDynamicLights();
                bufferSet.UploadIfNeeded(scene);
                cullState.ScheduleWithMatrices(1ul, view, proj, 1920, 1080, -1, 0, float3.zero, 60f, false, 5f, scene, frame, (uint) frame);
                cullState.Complete(uploadGpuIndexBuffers: true);
            }
            long after = GC.GetAllocatedBytesForCurrentThread();

            Assert.AreEqual(0L, after - before, "Steady-state VividLightScene sync, upload, and Burst culling must allocate 0 managed bytes.");
        }
    }
}
