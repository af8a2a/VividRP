using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.SceneECS;
using VividRP.Runtime.VirtualShadowMap;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public sealed class ObjectDispatcherServiceGateTests
    {
        private sealed class RecordingManagedTracker : ObjectTracker<AnimationClip>
        {
            public int CallbackCount;
            public int LastChangedCount;
            public int LastDestroyedCount;

            public RecordingManagedTracker(ObjectDispatcherService.TypeTrackingFlags flags)
                : base(flags)
            {
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            public override void ProcessData(
                List<Object> changed,
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                CallbackCount++;
                LastChangedCount = changedId.Length;
                LastDestroyedCount = destroyedId.Length;
            }
        }

        private sealed class RecordingEntityIdTracker : EntityIdObjectTracker<AnimationClip>
        {
            public int CallbackCount;
            public int LastChangedCount;
            public int LastDestroyedCount;

            public RecordingEntityIdTracker(ObjectDispatcherService.TypeTrackingFlags flags)
                : base(flags)
            {
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                CallbackCount++;
                LastChangedCount = changedId.Length;
                LastDestroyedCount = destroyedId.Length;
            }
        }

        private sealed class RecordingAssetListener : IAssetRevisionListener
        {
            public readonly List<EntityId> ChangedIds = new();
            public readonly List<EntityId> DestroyedIds = new();
            public int EventCount;

            public void OnAssetChanges(
                VividTrackedAssetKind kind,
                NativeArray<EntityId> changedIds,
                NativeArray<EntityId> destroyedIds)
            {
                EventCount++;
                for (int i = 0; i < changedIds.Length; i++)
                    ChangedIds.Add(changedIds[i]);
                for (int i = 0; i < destroyedIds.Length; i++)
                    DestroyedIds.Add(destroyedIds[i]);
            }
        }

        [Test]
        public void SingleFramePipelineGate_SuppressesDuplicateMidFrameAndNestedDrains()
        {
            var tracker = new RecordingEntityIdTracker(ObjectDispatcherService.TypeTrackingFlags.All);
            AnimationClip clipBefore = null;
            AnimationClip clipMidFrame = null;

            ObjectDispatcherService.RegisterObjectTracker(tracker);
            try
            {
                clipBefore = new AnimationClip { name = "GateTest_Before" };
                ObjectDispatcherServiceStats statsBefore = ObjectDispatcherService.GetStats();

                ObjectDispatcherService.BeginPipelineFrame(50001);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(50001);
                    Assert.That(ObjectDispatcherService.IsInsideSyncedPipelineFrame, Is.True);
                    Assert.That(tracker.CallbackCount, Is.EqualTo(1));

                    // Create a new object mid-frame and invoke every legacy / fallback drain entry point.
                    // None of them may trigger a second native drain during the synced pipeline frame.
                    clipMidFrame = new AnimationClip { name = "GateTest_MidFrame" };

                    ObjectDispatcherService.SyncPipelineFrame(50001);
                    ObjectDispatcherService.ProcessUpdates();
                    ObjectDispatcherService.EnsureSyncedIfOutsidePipelineFrame();
                    ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(AnimationClip));

                    // Nested pipeline render inside the same frame must also share the outer sync.
                    ObjectDispatcherService.BeginPipelineFrame(50001);
                    try
                    {
                        ObjectDispatcherService.SyncPipelineFrame(50001);
                    }
                    finally
                    {
                        ObjectDispatcherService.EndPipelineFrame();
                    }

                    Assert.That(tracker.CallbackCount, Is.EqualTo(1),
                        "Mid-frame and nested calls must not trigger a second ObjectDispatcher drain.");
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                ObjectDispatcherServiceStats statsAfter = ObjectDispatcherService.GetStats();
                Assert.That(statsAfter.IsInsidePipelineFrame, Is.False);
                Assert.That(statsAfter.TotalDrainPasses - statsBefore.TotalDrainPasses, Is.EqualTo(1));
                Assert.That(statsAfter.LastFrameDrainPassCount, Is.EqualTo(1));

                // Next pipeline frame must pick up the mid-frame object change cleanly.
                ObjectDispatcherService.BeginPipelineFrame(50002);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(50002);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.That(tracker.CallbackCount, Is.EqualTo(2),
                    "Mid-frame mutations must be collected on the next pipeline frame.");
            }
            finally
            {
                ObjectDispatcherService.UnregisterObjectTracker(tracker);
                if (clipBefore != null)
                    Object.DestroyImmediate(clipBefore);
                if (clipMidFrame != null)
                    Object.DestroyImmediate(clipMidFrame);
            }
        }

        [Test]
        public void TypeChannelFlagsUnion_AndScriptingArrayRefCount_PreserveAllSubscribers()
        {
            var idOnlySceneTracker = new RecordingEntityIdTracker(ObjectDispatcherService.TypeTrackingFlags.SceneObjects);
            var managedAssetTracker = new RecordingManagedTracker(ObjectDispatcherService.TypeTrackingFlags.Assets);

            ObjectDispatcherService.RegisterObjectTracker(idOnlySceneTracker);
            try
            {
                Assert.That(
                    ObjectDispatcherService.TryGetTypeChannelInfo(
                        typeof(AnimationClip),
                        out ObjectDispatcherService.TypeTrackingFlags flags1,
                        out bool needsManaged1,
                        out int count1),
                    Is.True);
                Assert.That(flags1, Is.EqualTo(ObjectDispatcherService.TypeTrackingFlags.SceneObjects));
                Assert.That(needsManaged1, Is.False);
                Assert.That(count1, Is.EqualTo(1));

                ObjectDispatcherService.RegisterObjectTracker(managedAssetTracker);
                try
                {
                    Assert.That(
                        ObjectDispatcherService.TryGetTypeChannelInfo(
                            typeof(AnimationClip),
                            out ObjectDispatcherService.TypeTrackingFlags flags2,
                            out bool needsManaged2,
                            out int count2),
                        Is.True);
                    Assert.That(flags2, Is.EqualTo(ObjectDispatcherService.TypeTrackingFlags.Default),
                        "Second subscriber must bitwise-union flags instead of overwriting the first.");
                    Assert.That(needsManaged2, Is.True);
                    Assert.That(count2, Is.EqualTo(2));
                }
                finally
                {
                    ObjectDispatcherService.UnregisterObjectTracker(managedAssetTracker);
                }

                Assert.That(
                    ObjectDispatcherService.TryGetTypeChannelInfo(
                        typeof(AnimationClip),
                        out ObjectDispatcherService.TypeTrackingFlags flags3,
                        out bool needsManaged3,
                        out int count3),
                    Is.True);
                Assert.That(flags3, Is.EqualTo(ObjectDispatcherService.TypeTrackingFlags.SceneObjects));
                Assert.That(needsManaged3, Is.False,
                    "Unregistering the only managed subscriber must restore noScriptingArray = true.");
                Assert.That(count3, Is.EqualTo(1));
            }
            finally
            {
                ObjectDispatcherService.UnregisterObjectTracker(idOnlySceneTracker);
            }

            Assert.That(
                ObjectDispatcherService.TryGetTypeChannelInfo(typeof(AnimationClip), out _, out _, out _),
                Is.False);
        }

        [Test]
        public void AssetRevisionBus_TracksConcreteTexture2DAndMeshDestruction_WithoutScriptingArrays()
        {
            var texListener = new RecordingAssetListener();
            var meshListener = new RecordingAssetListener();
            Texture2D texture = null;
            Mesh mesh = null;

            AssetRevisionBus.Subscribe(VividTrackedAssetKind.Texture2D, texListener);
            AssetRevisionBus.Subscribe(VividTrackedAssetKind.Mesh, meshListener);
            try
            {
                Assert.That(
                    ObjectDispatcherService.TryGetTypeChannelInfo(
                        typeof(Texture2D),
                        out ObjectDispatcherService.TypeTrackingFlags texFlags,
                        out bool texNeedsManaged,
                        out _),
                    Is.True);
                Assert.That(texFlags, Is.EqualTo(ObjectDispatcherService.TypeTrackingFlags.All));
                Assert.That(texNeedsManaged, Is.False);

                ObjectDispatcherService.ForceSyncNow();
                texListener.ChangedIds.Clear();
                texListener.DestroyedIds.Clear();
                meshListener.ChangedIds.Clear();
                meshListener.DestroyedIds.Clear();

                uint texRevBefore = AssetRevisionBus.GetChangeRevision(VividTrackedAssetKind.Texture2D);
                uint meshDestBefore = AssetRevisionBus.GetDestructionRevision(VividTrackedAssetKind.Mesh);

                texture = new Texture2D(4, 4);
                EntityId textureId = texture.GetEntityId();
                texture.SetPixel(0, 0, Color.green);
                texture.Apply();

                mesh = new Mesh();
                EntityId meshId = mesh.GetEntityId();
                Object.DestroyImmediate(mesh);
                mesh = null;

                AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Texture2D);
                AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Mesh);

                Assert.That(AssetRevisionBus.GetChangeRevision(VividTrackedAssetKind.Texture2D), Is.Not.EqualTo(texRevBefore));
                Assert.That(texListener.ChangedIds, Does.Contain(textureId));
                Assert.That(AssetRevisionBus.TryGetAssetRevision(textureId, out uint perAssetRev), Is.True);
                Assert.That(perAssetRev, Is.GreaterThanOrEqualTo(1u));

                Assert.That(AssetRevisionBus.GetDestructionRevision(VividTrackedAssetKind.Mesh), Is.Not.EqualTo(meshDestBefore));
                Assert.That(meshListener.DestroyedIds, Does.Contain(meshId));
                Assert.That(AssetRevisionBus.TryGetAssetRevision(meshId, out _), Is.False);
            }
            finally
            {
                AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Texture2D, texListener);
                AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Mesh, meshListener);
                if (texture != null)
                    Object.DestroyImmediate(texture);
                if (mesh != null)
                    Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void SyncPipelineFrame_AllocatesZeroManagedBytes_OnSteadyFrames()
        {
            const int warmupFrames = 8;
            const int measuredFrames = 128;

            AssetRevisionBus.AcquireCategory(VividTrackedAssetKind.Mesh);
            AssetRevisionBus.AcquireCategory(VividTrackedAssetKind.Texture2D);
            try
            {
                for (int i = 0; i < warmupFrames; i++)
                {
                    RunSteadyPipelineFrame(60000 + i);
                }

                long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < measuredFrames; i++)
                {
                    RunSteadyPipelineFrame(61000 + i);
                }
                long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

                Assert.That(allocatedBytes, Is.Zero,
                    "Steady pipeline frame ObjectDispatcher sync and mid-frame gate checks must allocate 0 B.");
            }
            finally
            {
                AssetRevisionBus.ReleaseCategory(VividTrackedAssetKind.Mesh);
                AssetRevisionBus.ReleaseCategory(VividTrackedAssetKind.Texture2D);
            }
        }

        [Test]
        public void PlayerLoopPreRenderSlot_IsOrderedAfterSkinnedMeshesAndCloth_AndBeforeFinishFrameRendering()
        {
            ObjectDispatcherService.EnsureSyncedIfOutsidePipelineFrame();

            PlayerLoopSystem root = PlayerLoop.GetCurrentPlayerLoop();
            int serviceIdx = -1;
            int updateRenderersIdx = -1;
            int updateSkinnedIdx = -1;
            int clothFinishIdx = -1;
            int finishRenderingIdx = -1;

            for (int i = 0; i < root.subSystemList.Length; i++)
            {
                if (root.subSystemList[i].type != typeof(PostLateUpdate))
                    continue;

                PlayerLoopSystem[] subs = root.subSystemList[i].subSystemList;
                for (int j = 0; j < subs.Length; j++)
                {
                    Type t = subs[j].type;
                    if (t == typeof(ObjectDispatcherService)) serviceIdx = j;
                    else if (t == typeof(PostLateUpdate.UpdateAllRenderers)) updateRenderersIdx = j;
                    else if (t == typeof(PostLateUpdate.UpdateAllSkinnedMeshes)) updateSkinnedIdx = j;
                    else if (t == typeof(PostLateUpdate.PhysicsSkinnedClothFinishUpdate)) clothFinishIdx = j;
                    else if (t == typeof(PostLateUpdate.FinishFrameRendering)) finishRenderingIdx = j;
                }
                break;
            }

            Assert.That(serviceIdx, Is.GreaterThanOrEqualTo(0), "ObjectDispatcherService must be registered in PostLateUpdate.");
            Assert.That(finishRenderingIdx, Is.GreaterThan(serviceIdx),
                "ObjectDispatcherService must execute before PostLateUpdate.FinishFrameRendering.");
            if (updateRenderersIdx >= 0)
                Assert.That(serviceIdx, Is.GreaterThan(updateRenderersIdx),
                    "ObjectDispatcherService must execute after PostLateUpdate.UpdateAllRenderers.");
            if (updateSkinnedIdx >= 0)
                Assert.That(serviceIdx, Is.GreaterThan(updateSkinnedIdx),
                    "ObjectDispatcherService must execute after PostLateUpdate.UpdateAllSkinnedMeshes.");
            if (clothFinishIdx >= 0)
                Assert.That(serviceIdx, Is.GreaterThan(clothFinishIdx),
                    "ObjectDispatcherService must execute after PostLateUpdate.PhysicsSkinnedClothFinishUpdate.");
        }

        [Test]
        public void PlayerLoopPreRenderSync_DeduplicatesMultipleRendersInSameFrame_PreservesJournalAndAllocatesZeroBytes()
        {
            Shader unlitShader = Shader.Find("VividRP/Material/Unlit");
            if (unlitShader == null)
                unlitShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/Shaders/Material/Unlit/Unlit.shader");
            Assert.That(unlitShader, Is.Not.Null);

            var tracker = new RecordingEntityIdTracker(ObjectDispatcherService.TypeTrackingFlags.All);
            var mat = new Material(unlitShader);
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "_UnitTest_MultiRenderGate_Cube";
            cube.transform.position = new Vector3(12f, 2f, 8f);
            var mr = cube.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            EntityId cubeId = mr.GetEntityId();

            AnimationClip clipFrame1 = null;
            AnimationClip clipLateUpdate = null;
            AnimationClip clipMidRender = null;

            using var vsmScene = new VirtualShadowMapUnityCasterScene();
            ObjectDispatcherService.RegisterObjectTracker(tracker);
            try
            {
                VividUnityCasterEcsModule casterModule = VividUnityCasterEcsModule.EnsureRegistered();
                SceneWorld world = casterModule.BoundWorld;
                VividSceneEcsManager ecsManager = VividSceneEcsManager.Instance;

                // Warm up steady state so cube starts settled in StaticArchetype.
                int f = 70000;
                for (int w = 0; w < VirtualShadowMapUnityCasterScene.StationarySettleFrames + 3; w++)
                {
                    ObjectDispatcherService.SyncPlayerLoopFrame(++f);
                    RunPipelineRenderGate(f, vsmScene, runVsm: true);
                }

                // --- Frame F: PostLateUpdate drains ONCE; 3 independent Render() calls in same frame must NOT re-drain ---
                int frameF = ++f;
                clipFrame1 = new AnimationClip { name = "MultiRender_FrameF" };
                cube.transform.position = new Vector3(18f, 2f, 8f);

                ObjectDispatcherServiceStats statsBefore = ObjectDispatcherService.GetStats();
                long ingestionPassesBefore = ecsManager.TotalIngestionPasses;
                int callbacksBefore = tracker.CallbackCount;

                // Canonical Play Mode main-thread pre-render sync (PostLateUpdate).
                ObjectDispatcherService.SyncPlayerLoopFrame(frameF);
                Assert.That(ObjectDispatcherService.IsPreRenderSyncedForFrame(frameF), Is.True);
                Assert.That(tracker.CallbackCount - callbacksBefore, Is.EqualTo(1));

                // Duplicate PostLateUpdate call in same frame must be O(1) no-op.
                ObjectDispatcherService.SyncPlayerLoopFrame(frameF);

                // Render #1 (e.g. auxiliary/minimap camera that does NOT run VSM).
                Assert.That(RunPipelineRenderGate(frameF, vsmScene, runVsm: false), Is.True);

                // Mutate an object between Render #1 and Render #2; must NOT wipe Frame F's journal mid-frame.
                clipMidRender = new AnimationClip { name = "MultiRender_MidRender" };

                // Render #2 (e.g. Main Camera with VSM): must still see Frame F's intact journal (Static -> Dynamic).
                Assert.That(RunPipelineRenderGate(frameF, vsmScene, runVsm: true), Is.True);
                Assert.That(vsmScene.StaticInvalidationCount, Is.EqualTo(1),
                    "VSM running on Render #2 of the same frame must still consume Frame F's intact ChangeJournal.");

                // Render #3 (e.g. SceneView or manual Camera.Render in same frame): must also skip draining.
                Assert.That(RunPipelineRenderGate(frameF, vsmScene, runVsm: true), Is.True);

                ObjectDispatcherServiceStats statsAfterF = ObjectDispatcherService.GetStats();
                Assert.That(statsAfterF.TotalDrainPasses - statsBefore.TotalDrainPasses, Is.EqualTo(1),
                    "PostLateUpdate + 3 independent Render() passes in the same frame must execute exactly 1 ObjectDispatcher drain.");
                Assert.That(statsAfterF.LastFrameDrainPassCount, Is.EqualTo(1));
                Assert.That(ecsManager.TotalIngestionPasses - ingestionPassesBefore, Is.EqualTo(1),
                    "SceneWorld ingestion and VSM StationaryFrames must advance exactly once across multiple Render() passes in the same frame.");
                Assert.That(world.TryGetEntityByUnityId(cubeId, out SceneEntity cubeEntity), Is.True);
                Assert.That(world.GetComponent<ScenePreviousWorldTransform>(cubeEntity).StationaryFrames, Is.Zero,
                    "Extra Render() passes in the same frame must not advance StationaryFrames prematurely.");

                // --- Frame F + 1: next PostLateUpdate sync picks up mid-frame object and advances StationaryFrames by 1 ---
                int frameNext = ++f;
                ObjectDispatcherService.SyncPlayerLoopFrame(frameNext);
                Assert.That(RunPipelineRenderGate(frameNext, vsmScene, runVsm: true), Is.True);
                Assert.That(tracker.CallbackCount - callbacksBefore, Is.EqualTo(2),
                    "Changes occurring between same-frame Render() calls must be collected on the next frame's PostLateUpdate sync.");
                Assert.That(world.GetComponent<ScenePreviousWorldTransform>(cubeEntity).StationaryFrames, Is.EqualTo(1u));

                // --- Frame F + 2: Early manual Camera.Render() in Update() prior to PostLateUpdate must NOT block PostLateUpdate ---
                int frameEarly = ++f;
                ObjectDispatcherServiceStats statsBeforeEarly = ObjectDispatcherService.GetStats();
                Assert.That(RunPipelineRenderGate(frameEarly, vsmScene, runVsm: false), Is.True);
                Assert.That(ObjectDispatcherService.IsPreRenderSyncedForFrame(frameEarly), Is.False,
                    "Early Render() before PostLateUpdate must not stamp PreRenderSyncedFrame.");
                Assert.That(ObjectDispatcherService.GetStats().TotalDrainPasses - statsBeforeEarly.TotalDrainPasses, Is.EqualTo(1));

                clipLateUpdate = new AnimationClip { name = "MultiRender_LateUpdate" };
                ObjectDispatcherService.SyncPlayerLoopFrame(frameEarly);
                Assert.That(ObjectDispatcherService.IsPreRenderSyncedForFrame(frameEarly), Is.True);
                Assert.That(ObjectDispatcherService.GetStats().TotalDrainPasses - statsBeforeEarly.TotalDrainPasses, Is.EqualTo(2),
                    "PostLateUpdate must still drain LateUpdate mutations after an earlier Update() Camera.Render().");

                // Subsequent Render() passes in frameEarly now share PostLateUpdate's snapshot with 0 extra drains.
                Assert.That(RunPipelineRenderGate(frameEarly, vsmScene, runVsm: true), Is.True);
                Assert.That(RunPipelineRenderGate(frameEarly, vsmScene, runVsm: true), Is.True);
                Assert.That(ObjectDispatcherService.GetStats().TotalDrainPasses - statsBeforeEarly.TotalDrainPasses, Is.EqualTo(2));

                // --- Zero-GC verification across 64 steady frames with 2 independent Render() passes per frame ---
                for (int w = 0; w < 8; w++)
                {
                    int wf = ++f;
                    ObjectDispatcherService.SyncPlayerLoopFrame(wf);
                    RunPipelineRenderGate(wf, vsmScene, runVsm: true);
                    RunPipelineRenderGate(wf, vsmScene, runVsm: true);
                }

                _ = GC.GetAllocatedBytesForCurrentThread();
                long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
                bool allSynced = true;
                for (int i = 0; i < 64; i++)
                {
                    int mf = ++f;
                    ObjectDispatcherService.SyncPlayerLoopFrame(mf);
                    allSynced &= RunPipelineRenderGate(mf, vsmScene, runVsm: true);
                    allSynced &= RunPipelineRenderGate(mf, vsmScene, runVsm: true);
                }
                long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
                Assert.That(allocatedBytes, Is.Zero,
                    "64 steady frames of PostLateUpdate pre-render sync + 2 Render() passes/frame must allocate 0 B.");
                Assert.That(allSynced, Is.True);
            }
            finally
            {
                ObjectDispatcherService.ClearPreRenderSyncStamp();
                ObjectDispatcherService.UnregisterObjectTracker(tracker);
                Object.DestroyImmediate(cube);
                Object.DestroyImmediate(mat);
                if (clipFrame1 != null) Object.DestroyImmediate(clipFrame1);
                if (clipMidRender != null) Object.DestroyImmediate(clipMidRender);
                if (clipLateUpdate != null) Object.DestroyImmediate(clipLateUpdate);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }

        [Test]
        public void HasNonPreviewCamera_SkipsPreviewOnlyLists_AndDetectsMixedMultiCameraStacks()
        {
            var previewGo = new GameObject("_UnitTest_PreviewCam");
            var mainGo = new GameObject("_UnitTest_MainCam");
            try
            {
                var previewCam = previewGo.AddComponent<Camera>();
                previewCam.cameraType = CameraType.Preview;
                var mainCam = mainGo.AddComponent<Camera>();
                mainCam.cameraType = CameraType.Game;

                var empty = new List<Camera>();
                var previewOnly = new List<Camera> { previewCam };
                var mixed = new List<Camera> { previewCam, mainCam };

                Assert.That(VividRenderPipeline.HasNonPreviewCamera(null), Is.False);
                Assert.That(VividRenderPipeline.HasNonPreviewCamera(empty), Is.False);
                Assert.That(VividRenderPipeline.HasNonPreviewCamera(previewOnly), Is.False);
                Assert.That(VividRenderPipeline.HasNonPreviewCamera(mixed), Is.True);

                _ = GC.GetAllocatedBytesForCurrentThread();
                long before = GC.GetAllocatedBytesForCurrentThread();
                bool any = false;
                for (int i = 0; i < 128; i++)
                    any |= VividRenderPipeline.HasNonPreviewCamera(mixed);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
                Assert.That(any, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(previewGo);
                Object.DestroyImmediate(mainGo);
            }
        }

        private static bool RunPipelineRenderGate(int frameIndex, VirtualShadowMapUnityCasterScene vsmScene, bool runVsm)
        {
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            try
            {
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
                bool synced = ObjectDispatcherService.IsInsideSyncedPipelineFrame;
                if (runVsm)
                    vsmScene.BeginFrameUpdate();
                return synced;
            }
            finally
            {
                ObjectDispatcherService.EndPipelineFrame();
            }
        }

        private static void RunSteadyPipelineFrame(int frameIndex)
        {
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            try
            {
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
                ObjectDispatcherService.ProcessUpdates();
                ObjectDispatcherService.EnsureSyncedIfOutsidePipelineFrame();
                AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Mesh);
                AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Texture2D);
            }
            finally
            {
                ObjectDispatcherService.EndPipelineFrame();
            }
        }
    }
}
