using System;
using NUnit.Framework;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Editor.Tests
{
    public sealed class SceneEcsCoreTests
    {
        private struct Position : ISceneComponentData
        {
            public int Value;
        }

        private struct Velocity : ISceneComponentData
        {
            public int Value;
        }

        private struct SelectedTag : ISceneTagComponent
        {
        }

        [BurstCompile]
        private struct IncrementPositionJob : ISceneChunkJob
        {
            public SceneComponentTypeHandle<Position> Positions;

            public void Execute(in SceneChunk chunk, int unfilteredChunkIndex)
            {
                var handle = Positions;
                SceneComponentArray<Position> positions = chunk.GetComponentArray(ref handle);
                for (int i = 0; i < positions.Length; i++)
                {
                    Position p = positions[i];
                    p.Value++;
                    positions[i] = p;
                }
            }
        }

        [BurstCompile]
        private struct SumPositionSerialJob : ISceneChunkJob
        {
            public SceneComponentTypeHandle<Position> Positions;
            public NativeArray<int> Result;

            public void Execute(in SceneChunk chunk, int unfilteredChunkIndex)
            {
                var handle = Positions;
                SceneComponentArray<Position> positions = chunk.GetComponentArray(ref handle);
                int sum = 0;
                for (int i = 0; i < positions.Length; i++)
                    sum += positions[i].Value;
                Result[0] += sum;
            }
        }

        [BurstCompile]
        private struct ParallelCountChunkJob : ISceneChunkJob
        {
            public SceneComponentTypeHandle<Position> Positions;
            [NativeDisableParallelForRestriction]
            public NativeArray<int> PerChunkCounts;

            public void Execute(in SceneChunk chunk, int unfilteredChunkIndex)
            {
                var handle = Positions;
                SceneComponentArray<Position> positions = chunk.GetComponentArray(ref handle);
                PerChunkCounts[unfilteredChunkIndex] = positions.Length;
            }
        }

        [Test]
        public void EntityMigration_UnityEntityIdBinding_AndStaleHandleRejection()
        {
            using var world = new SceneWorld();
            SceneArchetype archetype = world.GetOrCreateArchetype(SceneComponentType.Of<Position>());
            EntityId unityIdA = EntityId.FromULong(1001ul);
            EntityId unityIdB = EntityId.FromULong(1002ul);

            SceneEntity first = world.CreateEntity(archetype, unityIdA, SceneDomainMask.Light);
            SceneEntity second = world.CreateEntity(archetype, unityIdB, SceneDomainMask.Light);
            world.SetComponent(first, new Position { Value = 10 });
            world.SetComponent(second, new Position { Value = 20 });

            Assert.That(world.TryGetEntityByUnityId(unityIdA, out SceneEntity resolvedA), Is.True);
            Assert.That(resolvedA, Is.EqualTo(first));
            Assert.That(world.GetUnityEntityId(second), Is.EqualTo(unityIdB));

            world.AddComponent(first, new Velocity { Value = 3 }, SceneDomainMask.Light);

            Assert.That(world.GetComponent<Position>(first).Value, Is.EqualTo(10));
            Assert.That(world.GetComponent<Velocity>(first).Value, Is.EqualTo(3));
            Assert.That(world.GetComponent<Position>(second).Value, Is.EqualTo(20));
            Assert.That(world.TryGetEntityByUnityId(unityIdA, out resolvedA), Is.True);
            Assert.That(resolvedA, Is.EqualTo(first));

            Assert.That(world.DestroyEntityByUnityId(unityIdA, SceneDomainMask.Light), Is.True);
            Assert.That(world.Exists(first), Is.False);
            Assert.That(world.TryGetEntityByUnityId(unityIdA, out _), Is.False);

            SceneEntity reused = world.CreateEntity(archetype);
            Assert.That(reused.Index, Is.EqualTo(first.Index));
            Assert.That(reused.Version, Is.Not.EqualTo(first.Version));
            Assert.Throws<InvalidOperationException>(() => world.GetComponent<Position>(first));
        }

        [Test]
        public void AdaptiveChunkPromotion_StartsCompactAndPreservesEntityDataAcrossTiers()
        {
            using var world = new SceneWorld();
            // SceneWorldTransform (64B) + SceneEntity (8B) = 72B/entity -> fits 13 in 1KiB, 56 in 4KiB, 227 in 16KiB.
            SceneArchetype archetype = world.GetOrCreateArchetype(
                SceneComponentType.Of<SceneWorldTransform>(),
                SceneChunkAllocationPolicy.Adaptive);

            var entities = new SceneEntity[300];
            entities[0] = world.CreateEntity(archetype, EntityId.FromULong(1ul));
            world.SetComponent(entities[0], new SceneWorldTransform
            {
                LocalToWorld = float4x4.Translate(new float3(1f, 0f, 0f)),
            });

            Assert.That(world.GetArchetypeChunkCount(archetype), Is.EqualTo(1));
            Assert.That(world.GetArchetypeChunkPayloadBytes(archetype, 0), Is.EqualTo(SceneChunkStorage.Tier0PayloadBytes),
                "Low-cardinality adaptive archetype must start at 1 KiB tier.");

            for (int i = 1; i < 30; i++)
            {
                entities[i] = world.CreateEntity(archetype, EntityId.FromULong((ulong)(i + 1)));
                world.SetComponent(entities[i], new SceneWorldTransform
                {
                    LocalToWorld = float4x4.Translate(new float3(i + 1, 0f, 0f)),
                });
            }

            Assert.That(world.GetArchetypeChunkCount(archetype), Is.EqualTo(1));
            Assert.That(world.GetArchetypeChunkPayloadBytes(archetype, 0), Is.EqualTo(SceneChunkStorage.Tier1PayloadBytes),
                "Adaptive chunk 0 must promote in-place to 4 KiB tier before splitting.");

            for (int i = 30; i < entities.Length; i++)
            {
                entities[i] = world.CreateEntity(archetype, EntityId.FromULong((ulong)(i + 1)));
                world.SetComponent(entities[i], new SceneWorldTransform
                {
                    LocalToWorld = float4x4.Translate(new float3(i + 1, 0f, 0f)),
                });
            }

            Assert.That(world.GetArchetypeChunkCount(archetype), Is.GreaterThanOrEqualTo(2));
            Assert.That(world.GetArchetypeChunkPayloadBytes(archetype, 0), Is.EqualTo(SceneChunkStorage.Tier2PayloadBytes));
            Assert.That(world.GetArchetypeChunkPayloadBytes(archetype, 1), Is.EqualTo(SceneChunkStorage.Tier2PayloadBytes));

            for (int i = 0; i < entities.Length; i++)
            {
                SceneWorldTransform wt = world.GetComponent<SceneWorldTransform>(entities[i]);
                Assert.That(wt.LocalToWorld.c3.x, Is.EqualTo(i + 1f).Within(0.0001f));
                Assert.That(world.TryGetEntityByUnityId(EntityId.FromULong((ulong)(i + 1)), out SceneEntity found), Is.True);
                Assert.That(found, Is.EqualTo(entities[i]));
            }
        }

        [Test]
        public void Query_AllAnyNoneChangedFilters_AndAutomaticJobDependencyChaining()
        {
            using var world = new SceneWorld();
            SceneArchetype moving = world.GetOrCreateArchetype(
                SceneComponentType.Of<Position>(),
                SceneComponentType.Of<Velocity>());
            SceneArchetype selected = world.GetOrCreateArchetype(
                SceneComponentType.Of<Position>(),
                SceneComponentType.Of<SelectedTag>());

            SceneEntity movingEntity = world.CreateEntity(moving);
            world.SetComponent(movingEntity, new Position { Value = 5 });
            world.CreateEntity(selected);

            SceneQuery query = world.CreateQuery()
                .WithAll<Position>()
                .WithAny<Velocity>()
                .WithNone<SelectedTag>();
            Assert.That(query.CalculateEntityCount(), Is.EqualTo(1));

            uint baselineVersion = world.ChangeVersion;
            query.WithChanged<Position>(baselineVersion);
            Assert.That(query.CalculateChunkCount(), Is.Zero);

            // Schedule Writer -> Writer -> Reader without manually passing JobHandles;
            // SceneWorld must automatically chain dependencies via component access metadata.
            query.ClearChangedFilters();
            var incA = new IncrementPositionJob { Positions = world.GetComponentTypeHandle<Position>(isReadOnly: false) };
            var incB = new IncrementPositionJob { Positions = world.GetComponentTypeHandle<Position>(isReadOnly: false) };
            incA.ScheduleParallel(query);
            incB.ScheduleParallel(query);

            using var sumResult = new NativeArray<int>(1, Allocator.TempJob);
            var sumJob = new SumPositionSerialJob
            {
                Positions = world.GetComponentTypeHandle<Position>(isReadOnly: true),
                Result = sumResult,
            };
            JobHandle sumHandle = sumJob.Schedule(query);
            sumHandle.Complete();

            Assert.That(sumResult[0], Is.EqualTo(7), "Two chained writes after initial 5 must yield 7.");

            query.WithChanged<Position>(baselineVersion);
            Assert.That(query.CalculateChunkCount(), Is.EqualTo(1));
            Assert.That(SceneVersionUtility.DidChange(1u, uint.MaxValue), Is.True);
            Assert.That(SceneVersionUtility.DidChange(uint.MaxValue, 1u), Is.False);
        }

        [Test]
        public void EntityCommandBuffer_SortsCommands_ResolvesDeferred_AndZeroGCPlayback()
        {
            using var world = new SceneWorld();
            SceneArchetype empty = world.GetOrCreateArchetype();
            SceneArchetype posArch = world.GetOrCreateArchetype(SceneComponentType.Of<Position>());
            SceneEntity existing = world.CreateEntity(posArch);

            using var ecb = new SceneEntityCommandBuffer(world, commandCapacity: 32, payloadCapacity: 1024);
            SceneEntityCommandBuffer.ParallelWriter writer = ecb.AsParallelWriter();
            SceneDeferredEntity deferred = writer.CreateEntity(0, empty);
            writer.AddComponent(0, deferred, new Position { Value = 7 });
            writer.AddComponent(0, deferred, new SelectedTag());
            writer.SetComponent(20, existing, new Position { Value = 22 });
            writer.SetComponent(10, existing, new Position { Value = 11 });

            SceneEntityCommandBuffer.PlaybackResult result = ecb.Playback();
            SceneEntity created = result.Resolve(deferred);

            Assert.That(world.Exists(created), Is.True);
            Assert.That(world.GetComponent<Position>(created).Value, Is.EqualTo(7));
            Assert.That(world.HasComponent<SelectedTag>(created), Is.True);
            Assert.That(world.GetComponent<Position>(existing).Value, Is.EqualTo(22));

            // Warmup & verify 0 B GC on repeated SetComponent ECB playback cycles.
            for (int w = 0; w < 4; w++)
            {
                var wWriter = ecb.AsParallelWriter();
                wWriter.SetComponent(1, existing, new Position { Value = w });
                ecb.Playback();
            }

            long gcBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
            {
                var pWriter = ecb.AsParallelWriter();
                pWriter.SetComponent(1, existing, new Position { Value = 100 + i });
                ecb.Playback();
            }
            long gcAllocated = GC.GetAllocatedBytesForCurrentThread() - gcBefore;
            Assert.That(gcAllocated, Is.Zero, "Steady ECB recording and playback must allocate 0 B.");

            Assert.That(world.DestroyEntity(existing), Is.True);
            ecb.DestroyEntity(0, existing);
            Assert.Throws<InvalidOperationException>(() => ecb.Playback());
        }

        [Test]
        public void TransformFastPath_UpdatesTransformPrevBoundsAndCoalescedJournal_SerialAndParallel()
        {
            using var world = new SceneWorld(256);
            SceneArchetype casterArch = world.GetOrCreateArchetype(
                SceneComponentType.Of<SceneWorldTransform>(),
                SceneComponentType.Of<ScenePreviousWorldTransform>(),
                SceneComponentType.Of<SceneLocalBounds>(),
                SceneComponentType.Of<SceneWorldBounds>(),
                SceneComponentType.Of<ScenePreviousWorldBounds>());

            const int entityCount = 128; // > ParallelBatchThreshold (64) to exercise parallel Burst job
            var entities = new SceneEntity[entityCount];
            var ids = new NativeArray<EntityId>(entityCount, Allocator.TempJob);
            var matrices = new NativeArray<Matrix4x4>(entityCount, Allocator.TempJob);
            var singleId = new NativeArray<EntityId>(1, Allocator.TempJob);
            var singleMat = new NativeArray<Matrix4x4>(1, Allocator.TempJob);
            try
            {
                world.BeginIngestionScope(frameNumber: 1u);
                for (int i = 0; i < entityCount; i++)
                {
                    EntityId unityId = EntityId.FromULong((ulong)(5000 + i));
                    ids[i] = unityId;
                    SceneEntity e = world.CreateEntity(casterArch, unityId, SceneDomainMask.UnityCaster);
                    entities[i] = e;

                    float4x4 initialLtw = float4x4.Translate(new float3(i, 0f, 0f));
                    world.SetComponent(e, new SceneWorldTransform { LocalToWorld = initialLtw });
                    world.SetComponent(e, new ScenePreviousWorldTransform { PrevLocalToWorld = initialLtw, LastMovedFrame = 1u });
                    world.SetComponent(e, new SceneLocalBounds
                    {
                        Center = float3.zero,
                        Extents = new float3(0.5f, 0.5f, 0.5f),
                        WpoPadding = 0.25f,
                    });
                    world.SetComponent(e, new SceneWorldBounds
                    {
                        Min = new float3(i - 0.75f, -0.75f, -0.75f),
                        Max = new float3(i + 0.75f, 0.75f, 0.75f),
                    });
                    matrices[i] = initialLtw;
                }
                world.EndIngestionScope();

                // Frame 2: Bit-equal matrices must short-circuit with 0 journal changes!
                world.BeginIngestionScope(frameNumber: 2u);
                int unchangedCount = SceneTransformFastPath.ApplyTransforms(
                    world,
                    ids,
                    matrices,
                    SceneDomainMask.UnityCaster,
                    currentFrameNumber: 2u);
                world.EndIngestionScope();
                Assert.That(unchangedCount, Is.Zero);
                Assert.That(world.ChangeJournal.Count, Is.Zero);

                // Frame 3: Move all 128 entities via parallel Burst path AND mark entity 0 PropertyChanged
                // in Phase A to verify journal coalescing across Phase A + Phase B.
                for (int i = 0; i < entityCount; i++)
                    matrices[i] = Matrix4x4.TRS(new Vector3(i + 10f, 2f, 0f), Quaternion.identity, new Vector3(2f, 1f, 1f));

                world.BeginIngestionScope(frameNumber: 3u);
                world.ChangeJournal.Record(
                    entities[0],
                    ids[0],
                    SceneEntityChangeFlags.PropertyChanged,
                    SceneDomainMask.UnityCaster);
                int movedCount = SceneTransformFastPath.ApplyTransforms(
                    world,
                    ids,
                    matrices,
                    SceneDomainMask.UnityCaster,
                    currentFrameNumber: 3u);
                world.EndIngestionScope();

                Assert.That(movedCount, Is.EqualTo(entityCount));
                Assert.That(world.ChangeJournal.Count, Is.EqualTo(entityCount),
                    "Phase A PropertyChanged + Phase B TransformChanged on entity 0 must coalesce into 1 journal entry.");
                Assert.That(
                    world.ChangeJournal.Changes[0].Flags,
                    Is.EqualTo(SceneEntityChangeFlags.PropertyChanged | SceneEntityChangeFlags.TransformChanged | SceneEntityChangeFlags.BoundsChanged));

                SceneWorldTransform wt0 = world.GetComponent<SceneWorldTransform>(entities[0]);
                ScenePreviousWorldTransform prev0 = world.GetComponent<ScenePreviousWorldTransform>(entities[0]);
                SceneWorldBounds wb0 = world.GetComponent<SceneWorldBounds>(entities[0]);
                ScenePreviousWorldBounds pwb0 = world.GetComponent<ScenePreviousWorldBounds>(entities[0]);

                Assert.That(wt0.LocalToWorld.c3.xyz, Is.EqualTo(new float3(10f, 2f, 0f)));
                Assert.That(prev0.PrevLocalToWorld.c3.xyz, Is.EqualTo(new float3(0f, 0f, 0f)));
                Assert.That(prev0.LastMovedFrame, Is.EqualTo(3u));
                Assert.That(prev0.StationaryFrames, Is.Zero);
                // Local extent (0.5,0.5,0.5) scaled by (2,1,1) = (1,0.5,0.5) + WPO 0.25 = (1.25, 0.75, 0.75) around (10,2,0)
                Assert.That(wb0.Min.x, Is.EqualTo(8.75f).Within(0.0001f));
                Assert.That(wb0.Max.x, Is.EqualTo(11.25f).Within(0.0001f));
                Assert.That(pwb0.Min.x, Is.EqualTo(-0.75f).Within(0.0001f));

                // Frame 4: Move only entity 0 (serial path <= 64), advance stationary frames for rest.
                singleId[0] = ids[0];
                singleMat[0] = Matrix4x4.Translate(new Vector3(20f, 2f, 0f));

                SceneQuery prevQuery = world.CreateQuery()
                    .WithAll<SceneWorldTransform>()
                    .WithAll<ScenePreviousWorldTransform>();

                world.BeginIngestionScope(frameNumber: 4u);
                SceneTransformFastPath.ApplyTransforms(world, singleId, singleMat, SceneDomainMask.UnityCaster, 4u);
                SceneTransformFastPath.ScheduleAdvanceStationaryFrames(world, prevQuery, currentFrameNumber: 4u).Complete();
                world.EndIngestionScope();

                Assert.That(world.GetComponent<ScenePreviousWorldTransform>(entities[0]).StationaryFrames, Is.Zero);
                Assert.That(world.GetComponent<ScenePreviousWorldTransform>(entities[1]).StationaryFrames, Is.EqualTo(1u));
                Assert.That(world.GetComponent<ScenePreviousWorldTransform>(entities[1]).PrevLocalToWorld.c3.x,
                    Is.EqualTo(11f).Within(0.0001f));
            }
            finally
            {
                ids.Dispose();
                matrices.Dispose();
                singleId.Dispose();
                singleMat.Dispose();
            }
        }

        [Test]
        public void DestroyEntitiesInScene_BulkRemovesOnlyMatchingSceneHandle()
        {
            using var world = new SceneWorld();
            SceneArchetype arch = world.GetOrCreateArchetype(SceneComponentType.Of<SceneObjectMeta>());

            SceneEntity a1 = world.CreateEntity(arch, EntityId.FromULong(11ul));
            SceneEntity a2 = world.CreateEntity(arch, EntityId.FromULong(12ul));
            SceneEntity b1 = world.CreateEntity(arch, EntityId.FromULong(21ul));

            world.SetComponent(a1, new SceneObjectMeta { UnityEntityId = EntityId.FromULong(11ul), SceneHandle = 101 });
            world.SetComponent(a2, new SceneObjectMeta { UnityEntityId = EntityId.FromULong(12ul), SceneHandle = 101 });
            world.SetComponent(b1, new SceneObjectMeta { UnityEntityId = EntityId.FromULong(21ul), SceneHandle = 202 });

            world.BeginIngestionScope(frameNumber: 10u);
            int removed = world.DestroyEntitiesInScene(101);
            world.EndIngestionScope();

            Assert.That(removed, Is.EqualTo(2));
            Assert.That(world.Exists(a1), Is.False);
            Assert.That(world.Exists(a2), Is.False);
            Assert.That(world.Exists(b1), Is.True);
            Assert.That(world.TryGetEntityByUnityId(EntityId.FromULong(11ul), out _), Is.False);
            Assert.That(world.TryGetEntityByUnityId(EntityId.FromULong(21ul), out _), Is.True);
            Assert.That(world.ChangeJournal.Count, Is.EqualTo(2));
        }

        [Test]
        public void HotPaths_AllocateZeroManagedBytes_ScheduleMigrationAndTransformFastPath()
        {
            using var world = new SceneWorld(256);
            SceneArchetype activeArch = world.GetOrCreateArchetype(
                SceneComponentType.Of<SceneWorldTransform>(),
                SceneComponentType.Of<ScenePreviousWorldTransform>(),
                SceneComponentType.Of<SceneLocalBounds>(),
                SceneComponentType.Of<SceneWorldBounds>(),
                SceneComponentType.Of<Position>(),
                SceneComponentType.Of<SceneActiveTag>());

            const int count = 96;
            var entities = new SceneEntity[count];
            var ids = new NativeArray<EntityId>(count, Allocator.TempJob);
            var matrices = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
            try
            {
                for (int i = 0; i < count; i++)
                {
                    EntityId id = EntityId.FromULong((ulong)(9000 + i));
                    ids[i] = id;
                    entities[i] = world.CreateEntity(activeArch, id, SceneDomainMask.MeshletPrimitive);
                    world.SetComponent(entities[i], new SceneLocalBounds { Extents = new float3(1f, 1f, 1f) });
                    world.SetComponent(entities[i], new Position { Value = i });
                }

                SceneQuery activeQuery = world.CreateQuery()
                    .WithAll<Position>()
                    .WithAll<SceneActiveTag>();

                // Warm up transition cache, Burst job compilation, query chunk cache, and journal buffers.
                for (uint w = 1; w <= 4; w++)
                {
                    for (int i = 0; i < count; i++)
                        matrices[i] = Matrix4x4.Translate(new Vector3(w + i, 0f, 0f));

                    world.BeginIngestionScope(w);
                    world.RemoveComponent<SceneActiveTag>(entities[0], SceneDomainMask.MeshletPrimitive);
                    world.AddComponent<SceneActiveTag>(entities[0], default, SceneDomainMask.MeshletPrimitive);
                    SceneTransformFastPath.ApplyTransforms(world, ids, matrices, SceneDomainMask.MeshletPrimitive, w);
                    world.EndIngestionScope();

                    var job = new IncrementPositionJob
                    {
                        Positions = world.GetComponentTypeHandle<Position>(isReadOnly: false),
                    };
                    job.ScheduleParallel(activeQuery, innerloopBatchCount: 1).Complete();
                }

                long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
                for (uint frame = 10; frame < 74; frame++)
                {
                    for (int i = 0; i < count; i++)
                        matrices[i] = Matrix4x4.Translate(new Vector3(frame + i, 1f, 0f));

                    world.BeginIngestionScope(frame);
                    world.RemoveComponent<SceneActiveTag>(entities[0], SceneDomainMask.MeshletPrimitive);
                    world.AddComponent<SceneActiveTag>(entities[0], default, SceneDomainMask.MeshletPrimitive);
                    SceneTransformFastPath.ApplyTransforms(world, ids, matrices, SceneDomainMask.MeshletPrimitive, frame);
                    world.EndIngestionScope();

                    var job = new IncrementPositionJob
                    {
                        Positions = world.GetComponentTypeHandle<Position>(isReadOnly: false),
                    };
                    job.ScheduleParallel(activeQuery, innerloopBatchCount: 1).Complete();
                }
                long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - beforeBytes;

                Assert.That(allocatedBytes, Is.Zero,
                    "64 frames of archetype migration, parallel Burst TransformFastPath, and parallel ISceneChunkJob scheduling must allocate 0 B.");
            }
            finally
            {
                ids.Dispose();
                matrices.Dispose();
            }
        }

        [Test]
        public void BulkCreate_OneHundredThousandEntities_ParallelChunkJobCountsExactTotal()
        {
            using var world = new SceneWorld(100_000);
            SceneArchetype archetype = world.GetOrCreateArchetype(
                SceneComponentType.Of<Position>(),
                SceneComponentType.Of<Velocity>(),
                SceneChunkAllocationPolicy.Standard16KiB);
            using var entities = new NativeArray<SceneEntity>(100_000, Allocator.TempJob);

            world.CreateEntities(archetype, entities);

            SceneQuery query = world.CreateQuery().WithAll<Position>().WithAll<Velocity>();
            int chunkCount = query.CalculateChunkCount();
            Assert.That(chunkCount, Is.GreaterThan(10));
            Assert.That(query.CalculateEntityCount(), Is.EqualTo(100_000));

            using var perChunkCounts = new NativeArray<int>(chunkCount, Allocator.TempJob);
            var countJob = new ParallelCountChunkJob
            {
                Positions = world.GetComponentTypeHandle<Position>(isReadOnly: true),
                PerChunkCounts = perChunkCounts,
            };
            countJob.ScheduleParallel(query, innerloopBatchCount: 4).Complete();

            int total = 0;
            for (int i = 0; i < perChunkCounts.Length; i++)
                total += perChunkCounts[i];

            Assert.That(total, Is.EqualTo(100_000));
            Assert.That(world.Exists(entities[99_999]), Is.True);
        }
    }
}
