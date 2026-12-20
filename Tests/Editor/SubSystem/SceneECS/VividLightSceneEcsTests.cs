using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.Lighting;
using VividRP.Runtime.SceneECS;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests.SubSystem.SceneECS
{
    public sealed class VividLightSceneEcsTests
    {
        private static GameObject CreateTempLight(
            string name,
            LightType type,
            Vector3 position,
            Quaternion rotation,
            float range = 10f,
            float intensity = 2f,
            bool addAdditionalData = false)
        {
            var go = new GameObject(name);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.transform.SetPositionAndRotation(position, rotation);
            Light light = go.AddComponent<Light>();
            light.type = type;
            light.range = range;
            light.intensity = intensity;
            light.color = Color.white;
            light.spotAngle = 45f;
            light.innerSpotAngle = 20f;
            if (type == LightType.Rectangle || type == LightType.Box)
                light.areaSize = new Vector2(2f, 3f);
            else if (type == LightType.Tube)
                light.areaSize = new Vector2(3f, 0f);
            if (addAdditionalData)
                go.AddComponent<VividAdditionalLightData>();
            return go;
        }

        [Test]
        public void PipelineFrameGate_DrivesSingleEcsIngestion_AndSyncsLiveLightLifecycle()
        {
            VividLightSystem.EnsureInitialized();
            VividSceneEcsManager.EnsureInitialized();

            Assert.IsTrue(
                ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(Light),
                    out _,
                    out bool lightNeedsScriptingArray,
                    out int lightSubscribers),
                "Light ObjectDispatcher channel must be active.");
            Assert.IsFalse(lightNeedsScriptingArray, "Light channel must use noScriptingArray: true.");
            Assert.GreaterOrEqual(lightSubscribers, 1);

            Assert.IsTrue(
                ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(VividAdditionalLightData),
                    out _,
                    out bool additionalNeedsScriptingArray,
                    out int additionalSubscribers),
                "VividAdditionalLightData ObjectDispatcher channel must be active.");
            Assert.IsFalse(additionalNeedsScriptingArray, "VividAdditionalLightData channel must use noScriptingArray: true.");
            Assert.GreaterOrEqual(additionalSubscribers, 1);

            GameObject go = CreateTempLight(
                "__Phase2A_LiveLight",
                LightType.Point,
                new Vector3(3f, 4f, 5f),
                Quaternion.identity,
                range: 12f,
                intensity: 3f,
                addAdditionalData: true);

            try
            {
                Light light = go.GetComponent<Light>();
                VividAdditionalLightData additionalData = go.GetComponent<VividAdditionalLightData>();
                EntityId lightId = light.GetEntityId();

                long passesBefore = VividSceneEcsManager.Instance.TotalIngestionPasses;

                // Single pipeline frame gate: duplicate SyncPipelineFrame calls must be O(1) no-ops.
                ObjectDispatcherService.BeginPipelineFrame(9001);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9001);
                    ObjectDispatcherService.SyncPipelineFrame(9001);
                    VividLightSystem.PrepareFrame(9001);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.AreEqual(1, ObjectDispatcherService.GetStats().LastFrameDrainPassCount);
                Assert.AreEqual(passesBefore + 1, VividSceneEcsManager.Instance.TotalIngestionPasses);

                SceneWorld world = VividSceneEcsManager.World;
                Assert.IsTrue(world.TryGetEntityByUnityId(lightId, out SceneEntity ecsEntity));
                Assert.IsTrue(world.TryGetArchetype(ecsEntity, out SceneArchetype arch));
                Assert.AreEqual(VividLightSystem.LightEcsModule.ActiveLocalArchetype, arch);

                VividLightScene lightScene = VividLightSystem.Scene;
                Assert.IsTrue(lightScene.TryGetHandle(lightId, out VividLightHandle handle));
                Assert.IsTrue(lightScene.IsHandleValid(handle));
                Assert.AreEqual(3f, lightScene.CullGpuMirror[handle.Index].positionWS.x, 1e-4f);
                Assert.AreEqual(12f, lightScene.CullGpuMirror[handle.Index].range, 1e-4f);

                // Transform move driven through ObjectDispatcher -> Burst Light Transform Fast Path -> Journal -> VividLightScene.
                go.transform.position = new Vector3(11f, -2f, 7f);
                ObjectDispatcherService.BeginPipelineFrame(9002);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9002);
                    VividLightSystem.PrepareFrame(9002);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.AreEqual(11f, lightScene.CullGpuMirror[handle.Index].positionWS.x, 1e-4f);
                Assert.AreEqual(-2f, lightScene.CullGpuMirror[handle.Index].positionWS.y, 1e-4f);
                Assert.AreEqual(7f, lightScene.CullGpuMirror[handle.Index].positionWS.z, 1e-4f);
                Assert.AreEqual(11f, world.GetComponent<SceneWorldTransform>(ecsEntity).LocalToWorld.c3.x, 1e-4f);

                // Self-pushed VividAdditionalLightData edit -> SceneWorld -> VividLightScene.
                additionalData.volumetricDimmer = 4.5f;
                ObjectDispatcherService.BeginPipelineFrame(9003);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9003);
                    VividLightSystem.PrepareFrame(9003);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.AreEqual(4.5f, lightScene.ShadingGpuMirror[handle.Index].volumetricDimmer, 1e-4f);

                // Destruction propagates cleanly out of SceneWorld and invalidates VividLightHandle.
                Object.DestroyImmediate(go);
                go = null;

                ObjectDispatcherService.BeginPipelineFrame(9004);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9004);
                    VividLightSystem.PrepareFrame(9004);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.IsFalse(world.TryGetEntityByUnityId(lightId, out _));
                Assert.IsFalse(lightScene.IsHandleValid(handle));
                Assert.IsFalse(lightScene.TryGetHandle(lightId, out _));
            }
            finally
            {
                if (go != null)
                {
                    Object.DestroyImmediate(go);
                    ObjectDispatcherService.ForceSyncNow();
                    VividLightSystem.PrepareFrame(9005);
                }
            }
        }

        [Test]
        public void LightArchetypeTransitions_LocalDirectionalInactive_AndSceneUnload_SyncCorrectly()
        {
            using var world = new SceneWorld(64);
            using var lightModule = new VividLightEcsModule();
            using var lightScene = new VividLightScene(64, 64);

            GameObject go1 = CreateTempLight("__Phase2A_Transition1", LightType.Point, new Vector3(1f, 2f, 3f), Quaternion.identity, range: 8f);
            GameObject go2 = CreateTempLight("__Phase2A_Transition2", LightType.Point, new Vector3(-4f, 1f, 2f), Quaternion.identity, range: 6f);

            try
            {
                Light l1 = go1.GetComponent<Light>();
                Light l2 = go2.GetComponent<Light>();
                EntityId id1 = l1.GetEntityId();
                EntityId id2 = l2.GetEntityId();

                int syncedWorldId = 0;
                uint lastEpoch = 0u;
                uint lastRev = 0u;

                // 1) Local Point creation
                world.BeginIngestionScope(1u);
                SceneEntity e1 = lightModule.UpsertLightEntity(world, l1);
                SceneEntity e2 = lightModule.UpsertLightEntity(world, l2);
                world.EndIngestionScope();

                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(2, lightScene.ActivePersistentLocalCount);
                Assert.AreEqual(0, lightScene.ActiveDirectionalCount);
                Assert.IsTrue(lightScene.TryGetHandle(id1, out VividLightHandle h1Initial));

                // 2) Point -> Directional (single-hop archetype migration)
                l1.type = LightType.Directional;
                world.BeginIngestionScope(2u);
                lightModule.UpsertLightEntity(world, l1);
                world.EndIngestionScope();

                Assert.IsTrue(world.TryGetArchetype(e1, out SceneArchetype dirArch));
                Assert.AreEqual(lightModule.ActiveDirectionalArchetype, dirArch);
                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(1, lightScene.ActivePersistentLocalCount);
                Assert.AreEqual(1, lightScene.ActiveDirectionalCount);
                Assert.IsFalse(lightScene.IsHandleValid(h1Initial));

                // 3) Directional -> Inactive -> Spot Local
                l1.enabled = false;
                world.BeginIngestionScope(3u);
                lightModule.UpsertLightEntity(world, l1);
                world.EndIngestionScope();

                Assert.IsTrue(world.TryGetArchetype(e1, out SceneArchetype inactiveArch));
                Assert.AreEqual(lightModule.InactiveLightArchetype, inactiveArch);
                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(0, lightScene.ActiveDirectionalCount);
                Assert.AreEqual(1, lightScene.ActivePersistentLocalCount);

                l1.enabled = true;
                l1.type = LightType.Spot;
                world.BeginIngestionScope(4u);
                lightModule.UpsertLightEntity(world, l1);
                world.EndIngestionScope();

                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(2, lightScene.ActivePersistentLocalCount);
                Assert.IsTrue(lightScene.TryGetHandle(id1, out VividLightHandle h1Spot));

                // Disable Local keeps slot reserved (anti-thrashing) and clears GPU Active bit.
                l1.enabled = false;
                world.BeginIngestionScope(5u);
                lightModule.UpsertLightEntity(world, l1);
                world.EndIngestionScope();

                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(1, lightScene.ActivePersistentLocalCount);
                Assert.IsFalse(VividLocalLightFlagUtility.IsActive(lightScene.CullGpuMirror[h1Spot.Index].typeAndFlags));

                // Strictly 4 archetypes total: Empty + ActiveLocal + ActiveDirectional + InactiveLight (no intermediate leak).
                Assert.AreEqual(4, world.ArchetypeCount);

                // 4) Scene unload removes matching scene entities while keeping other scenes intact.
                SceneObjectMeta meta1 = world.GetComponent<SceneObjectMeta>(e1);
                meta1.SceneHandle = 777;
                world.SetComponent(e1, in meta1);
                SceneObjectMeta meta2 = world.GetComponent<SceneObjectMeta>(e2);
                meta2.SceneHandle = 888;
                world.SetComponent(e2, in meta2);

                world.BeginIngestionScope(6u);
                int removed = world.DestroyEntitiesInScene(888, SceneDomainMask.Light);
                world.EndIngestionScope();

                Assert.AreEqual(1, removed);
                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(0, lightScene.ActivePersistentLocalCount);
                Assert.IsFalse(lightScene.TryGetHandle(id2, out _));
                Assert.IsTrue(world.Exists(e1));
            }
            finally
            {
                Object.DestroyImmediate(go1);
                Object.DestroyImmediate(go2);
            }
        }

        [Test]
        public void BurstLightTransformFastPath_SerialAndParallel_UpdatesLocalAndDirectional_AndShortCircuitsBitEqual()
        {
            const int lightCount = 80; // > ParallelTransformBatchThreshold (64)
            using var world = new SceneWorld(128);
            using var lightModule = new VividLightEcsModule();
            using var lightScene = new VividLightScene(128, 64);

            var objects = new List<GameObject>(lightCount);
            var ids = new NativeArray<EntityId>(lightCount, Allocator.TempJob);
            var initialMatrices = new NativeArray<Matrix4x4>(lightCount, Allocator.TempJob);
            var movedMatrices = new NativeArray<Matrix4x4>(lightCount, Allocator.TempJob);

            try
            {
                world.BeginIngestionScope(1u);
                for (int i = 0; i < lightCount; i++)
                {
                    LightType type = (i % 4) switch
                    {
                        0 => LightType.Point,
                        1 => LightType.Spot,
                        2 => LightType.Rectangle,
                        _ => LightType.Directional,
                    };
                    var pos = new Vector3(i * 1.5f, 2f, -3f);
                    Quaternion rot = Quaternion.Euler(15f, i * 3f, 0f);
                    GameObject go = CreateTempLight($"__Phase2A_Burst_{i}", type, pos, rot, range: 10f);
                    objects.Add(go);

                    Light light = go.GetComponent<Light>();
                    ids[i] = light.GetEntityId();
                    initialMatrices[i] = light.transform.localToWorldMatrix;
                    movedMatrices[i] = Matrix4x4.TRS(
                        pos + new Vector3(5f, -1f, 4f),
                        Quaternion.Euler(35f, 90f, 0f),
                        Vector3.one);

                    lightModule.UpsertLightEntity(world, light);
                }
                world.EndIngestionScope();

                int syncedWorldId = 0;
                uint lastEpoch = 0u;
                uint lastRev = 0u;

                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(60, lightScene.ActivePersistentLocalCount);
                Assert.AreEqual(20, lightScene.ActiveDirectionalCount);

                uint localRevBefore = lightScene.LocalLightRevision;
                uint dirRevBefore = lightScene.DirectionalLightRevision;

                // Bit-equal matrices MUST short-circuit with 0 journal writes and UpToDate sync decision.
                world.BeginIngestionScope(2u);
                int noopAppended = lightModule.ApplyLightTransformsDirect(world, ids, initialMatrices, 2u);
                world.EndIngestionScope();

                Assert.AreEqual(0, noopAppended);
                Assert.AreEqual(
                    SceneDomainSyncDecision.UpToDate,
                    world.ChangeJournal.EvaluateDomainSync(SceneDomainMask.Light, lastEpoch, lastRev));
                Assert.IsFalse(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(localRevBefore, lightScene.LocalLightRevision);
                Assert.AreEqual(dirRevBefore, lightScene.DirectionalLightRevision);

                // Serial Burst path (first 8 lights <= 64).
                var serialIds = new NativeArray<EntityId>(8, Allocator.TempJob);
                var serialMats = new NativeArray<Matrix4x4>(8, Allocator.TempJob);
                try
                {
                    for (int i = 0; i < 8; i++)
                    {
                        serialIds[i] = ids[i];
                        serialMats[i] = movedMatrices[i];
                    }

                    world.BeginIngestionScope(3u);
                    int serialAppended = lightModule.ApplyLightTransformsDirect(world, serialIds, serialMats, 3u);
                    world.EndIngestionScope();

                    Assert.AreEqual(8, serialAppended);
                    Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                }
                finally
                {
                    serialIds.Dispose();
                    serialMats.Dispose();
                }

                // Parallel Burst path (all 80 lights > 64; first 8 are now bit-equal -> exactly 72 updated).
                world.BeginIngestionScope(4u);
                int parallelAppended = lightModule.ApplyLightTransformsDirect(world, ids, movedMatrices, 4u);
                world.EndIngestionScope();

                Assert.AreEqual(lightCount - 8, parallelAppended);
                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));

                // Verify Point (0), Spot (1), Rect (2), and Directional (3) GPU mirrors match Burst transforms.
                float4x4 expectedM0 = movedMatrices[0];
                Assert.IsTrue(lightScene.TryGetHandle(ids[0], out VividLightHandle hPoint));
                Assert.AreEqual(expectedM0.c3.x, lightScene.CullGpuMirror[hPoint.Index].positionWS.x, 1e-4f);
                Assert.AreEqual(expectedM0.c3.y, lightScene.CullGpuMirror[hPoint.Index].positionWS.y, 1e-4f);
                Assert.AreEqual(expectedM0.c3.z, lightScene.CullGpuMirror[hPoint.Index].positionWS.z, 1e-4f);

                float4x4 expectedM1 = movedMatrices[1];
                Assert.IsTrue(lightScene.TryGetHandle(ids[1], out VividLightHandle hSpot));
                float3 spotForward = math.normalize(expectedM1.c2.xyz);
                Assert.AreEqual(spotForward.x, lightScene.ShadingGpuMirror[hSpot.Index].directionWS.x, 1e-4f);
                Assert.AreEqual(spotForward.y, lightScene.ShadingGpuMirror[hSpot.Index].directionWS.y, 1e-4f);
                Assert.AreEqual(spotForward.z, lightScene.ShadingGpuMirror[hSpot.Index].directionWS.z, 1e-4f);

                float4x4 expectedM2 = movedMatrices[2];
                Assert.IsTrue(lightScene.TryGetHandle(ids[2], out VividLightHandle hRect));
                float3 expectedRectCenter = expectedM2.c3.xyz + math.normalize(expectedM2.c2.xyz) * 5f;
                Assert.AreEqual(expectedRectCenter.x, lightScene.CullGpuMirror[hRect.Index].cullingCenterWS.x, 1e-4f);
                Assert.AreEqual(expectedRectCenter.y, lightScene.CullGpuMirror[hRect.Index].cullingCenterWS.y, 1e-4f);
                Assert.AreEqual(expectedRectCenter.z, lightScene.CullGpuMirror[hRect.Index].cullingCenterWS.z, 1e-4f);

                // Verify directional light directionWS == -forwardWS.
                float4x4 expectedM3 = movedMatrices[3];
                float3 expectedDirWS = -math.normalize(expectedM3.c2.xyz);
                ulong dirKey = EntityId.ToULong(ids[3]);
                bool foundDir = false;
                for (int i = 0; i < lightScene.ActiveDirectionalRecords.Length; i++)
                {
                    if (lightScene.ActiveDirectionalRecords[i].lightEntityId == dirKey)
                    {
                        float3 actualDir = lightScene.ActiveDirectionalRecords[i].gpuData.directionWS;
                        Assert.AreEqual(expectedDirWS.x, actualDir.x, 1e-4f);
                        Assert.AreEqual(expectedDirWS.y, actualDir.y, 1e-4f);
                        Assert.AreEqual(expectedDirWS.z, actualDir.z, 1e-4f);
                        foundDir = true;
                        break;
                    }
                }
                Assert.IsTrue(foundDir, "Directional light record must be present and updated by Burst fast path.");

                // Verify DenseCullRecords stamped with exact VividLightScene stableSlotIndex.
                for (int i = 0; i < lightScene.ActivePersistentLocalCount; i++)
                {
                    int slot = lightScene.DenseCullRecords[i].stableSlotIndex;
                    Assert.GreaterOrEqual(slot, 0);
                    Assert.Less(slot, lightScene.PersistentCapacity);
                }
            }
            finally
            {
                ids.Dispose();
                initialMatrices.Dispose();
                movedMatrices.Dispose();
                for (int i = 0; i < objects.Count; i++)
                    Object.DestroyImmediate(objects[i]);
            }
        }

        [Test]
        public void JournalGapDetection_TriggersAutomaticFullReconcile_WithoutDroppingChanges()
        {
            using var world = new SceneWorld(32);
            using var lightModule = new VividLightEcsModule();
            using var lightScene = new VividLightScene(64, 64);

            GameObject goA = CreateTempLight("__Phase2A_GapA", LightType.Point, new Vector3(1f, 0f, 0f), Quaternion.identity, range: 6f);
            GameObject goB = CreateTempLight("__Phase2A_GapB", LightType.Point, new Vector3(2f, 0f, 0f), Quaternion.identity, range: 6f);

            try
            {
                Light lightA = goA.GetComponent<Light>();
                Light lightB = goB.GetComponent<Light>();
                EntityId idA = lightA.GetEntityId();
                EntityId idB = lightB.GetEntityId();

                int syncedWorldId = 0;
                uint lastEpoch = 0u;
                uint lastRev = 0u;

                // Frame 1: sync both lights incrementally.
                world.BeginIngestionScope(1u);
                lightModule.UpsertLightEntity(world, lightA);
                lightModule.UpsertLightEntity(world, lightB);
                world.EndIngestionScope();
                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(2, lightScene.ActivePersistentLocalCount);

                // Frame 2 (consumer skipped!): move A and destroy B.
                var moveIds = new NativeArray<EntityId>(1, Allocator.TempJob);
                var moveMats = new NativeArray<Matrix4x4>(1, Allocator.TempJob);
                try
                {
                    moveIds[0] = idA;
                    moveMats[0] = Matrix4x4.TRS(new Vector3(42f, 3f, -5f), Quaternion.identity, Vector3.one);

                    world.BeginIngestionScope(2u);
                    lightModule.ApplyLightTransformsDirect(world, moveIds, moveMats, 2u);
                    lightModule.RemoveLightByEntityId(world, idB);
                    world.EndIngestionScope();
                }
                finally
                {
                    moveIds.Dispose();
                    moveMats.Dispose();
                }

                // Frame 3: clears Frame 2's unconsumed journal with 0 new changes.
                world.BeginIngestionScope(3u);
                world.EndIngestionScope();

                // Consumer must detect the cleared unconsumed epoch and run FullReconcile automatically.
                Assert.AreEqual(
                    SceneDomainSyncDecision.FullReconcile,
                    world.ChangeJournal.EvaluateDomainSync(SceneDomainMask.Light, lastEpoch, lastRev));

                Assert.IsTrue(lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev));
                Assert.AreEqual(1, lightScene.ActivePersistentLocalCount);
                Assert.IsFalse(lightScene.TryGetHandle(idB, out _));
                Assert.IsTrue(lightScene.TryGetHandle(idA, out VividLightHandle hA));
                Assert.AreEqual(42f, lightScene.CullGpuMirror[hA.Index].positionWS.x, 1e-4f);
            }
            finally
            {
                Object.DestroyImmediate(goA);
                Object.DestroyImmediate(goB);
            }
        }

        [Test]
        public void SteadyStateAndMovingLights_SceneEcsToLightSceneSync_AllocatesZeroManagedBytes()
        {
            const int lightCount = 80;
            using var world = new SceneWorld(128);
            using var lightModule = new VividLightEcsModule();
            using var lightScene = new VividLightScene(128, 64);
            using var bufferSet = new VividLightSceneBufferSet();

            var objects = new List<GameObject>(lightCount);
            var ids = new NativeArray<EntityId>(lightCount, Allocator.TempJob);
            var matricesA = new NativeArray<Matrix4x4>(lightCount, Allocator.TempJob);
            var matricesB = new NativeArray<Matrix4x4>(lightCount, Allocator.TempJob);

            try
            {
                world.BeginIngestionScope(1u);
                for (int i = 0; i < lightCount; i++)
                {
                    LightType type = (i % 10) == 0 ? LightType.Directional : LightType.Point;
                    var pos = new Vector3((i % 10) * 2f, 1.5f, (i / 10) * 2f);
                    GameObject go = CreateTempLight($"__Phase2A_ZeroGC_{i}", type, pos, Quaternion.identity, range: 9f);
                    objects.Add(go);

                    Light light = go.GetComponent<Light>();
                    ids[i] = light.GetEntityId();
                    matricesA[i] = Matrix4x4.TRS(pos + new Vector3(0.5f, 0f, 0f), Quaternion.Euler(0f, 10f, 0f), Vector3.one);
                    matricesB[i] = Matrix4x4.TRS(pos + new Vector3(-0.5f, 0.25f, 0f), Quaternion.Euler(0f, -10f, 0f), Vector3.one);

                    lightModule.UpsertLightEntity(world, light);
                }
                world.EndIngestionScope();

                int syncedWorldId = 0;
                uint lastEpoch = 0u;
                uint lastRev = 0u;

                // Warmup both incremental transform sync and GPU upload buffers.
                lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev);
                bufferSet.UploadIfNeeded(lightScene);

                for (uint warmup = 2u; warmup <= 4u; warmup++)
                {
                    world.BeginIngestionScope(warmup);
                    lightModule.ApplyLightTransformsDirect(world, ids, (warmup & 1u) == 0u ? matricesA : matricesB, warmup);
                    world.EndIngestionScope();
                    lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev);
                    bufferSet.UploadIfNeeded(lightScene);
                }

                // 1) 64 steady frames (0 changes) -> 0 B GC
                long steadyBefore = GC.GetAllocatedBytesForCurrentThread();
                for (uint frame = 10u; frame < 74u; frame++)
                {
                    world.BeginIngestionScope(frame);
                    world.EndIngestionScope();
                    lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev);
                    bufferSet.UploadIfNeeded(lightScene);
                }
                long steadyAfter = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(0L, steadyAfter - steadyBefore, "64 steady frames of SceneECS -> VividLightScene sync must allocate 0 B.");

                // 2) 64 moving-light frames (80 lights parallel Burst transform fast path + journal + GPU scatter) -> 0 B GC
                long movingBefore = GC.GetAllocatedBytesForCurrentThread();
                for (uint frame = 100u; frame < 164u; frame++)
                {
                    world.BeginIngestionScope(frame);
                    lightModule.ApplyLightTransformsDirect(world, ids, (frame & 1u) == 0u ? matricesA : matricesB, frame);
                    world.EndIngestionScope();
                    lightScene.SyncFromSceneEcs(world, lightModule, ref syncedWorldId, ref lastEpoch, ref lastRev);
                    bufferSet.UploadIfNeeded(lightScene);
                }
                long movingAfter = GC.GetAllocatedBytesForCurrentThread();
                Assert.AreEqual(0L, movingAfter - movingBefore, "64 moving-light frames (80 lights parallel Burst + journal + upload) must allocate 0 B.");
            }
            finally
            {
                ids.Dispose();
                matricesA.Dispose();
                matricesB.Dispose();
                for (int i = 0; i < objects.Count; i++)
                    Object.DestroyImmediate(objects[i]);
            }
        }
    }
}
