using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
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
