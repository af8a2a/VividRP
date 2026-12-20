using System;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

namespace VividRP.Runtime.SceneECS
{
    /// <summary>
    /// Pure Burst transform ingestion fast path directly consuming ObjectDispatcher TransformDispatchData
    /// (NativeArray&lt;EntityId&gt; + NativeArray&lt;Matrix4x4&gt;). Updates SceneWorldTransform,
    /// ScenePreviousWorldTransform, SceneWorldBounds, ScenePreviousWorldBounds, chunk ChangeVersions,
    /// and SceneFrameChangeJournal with 0 managed object access and 0 B GC.
    /// </summary>
    internal static unsafe class SceneTransformFastPath
    {
        // Below this threshold, run the Burst job inline on the main thread to avoid job worker wakeup latency.
        internal const int ParallelBatchThreshold = 64;

        private static readonly ProfilerMarker s_ApplyTransformsMarker =
            new("VividRP.SceneECS.TransformFastPath.Apply");

        /// <summary>
        /// Applies a deduplicated batch of Unity GlobalTRS transform updates directly into SceneWorld
        /// chunks and commits updated entries into SceneWorld.ChangeJournal.
        /// Uses inline Burst execution for small batches (&lt;= 64) and parallel Burst execution above 64.
        /// </summary>
        public static int ApplyTransforms(
            SceneWorld world,
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices,
            SceneDomainMask domainMask,
            uint currentFrameNumber)
        {
            if (world == null)
                throw new ArgumentNullException(nameof(world));
            if (!transformedIds.IsCreated || !localToWorldMatrices.IsCreated)
                return 0;

            int count = math.min(transformedIds.Length, localToWorldMatrices.Length);
            if (count <= 0)
                return 0;

            using (s_ApplyTransformsMarker.Auto())
            {
                if (!world.IsInIngestionScope)
                    world.CompleteAllTrackedJobs();

                uint writeVersion = world.ReserveWriteVersion();
                SceneFrameChangeJournal journal = world.ChangeJournal;
                int countBefore = journal.Count;
                NativeList<SceneEntityChange>.ParallelWriter journalWriter =
                    journal.ReserveParallelAppendWriter(count);

                if (count <= ParallelBatchThreshold)
                {
                    var serialJob = new ApplyTransformsSerialJob
                    {
                        TransformedIds = transformedIds,
                        LocalToWorldMatrices = localToWorldMatrices,
                        Count = count,
                        UnityIdToEntity = world.UnityIdToEntityReadOnly,
                        EntityLocations = world.EntityLocationsReadOnly,
                        ArchetypeHeaders = world.ArchetypeNativeHeadersReadOnly,
                        JournalWriter = journalWriter,
                        DomainMask = domainMask,
                        CurrentFrameNumber = currentFrameNumber,
                        WriteVersion = writeVersion,
                    };
                    serialJob.Run();
                }
                else
                {
                    var parallelJob = new ApplyTransformsParallelJob
                    {
                        TransformedIds = transformedIds,
                        LocalToWorldMatrices = localToWorldMatrices,
                        UnityIdToEntity = world.UnityIdToEntityReadOnly,
                        EntityLocations = world.EntityLocationsReadOnly,
                        ArchetypeHeaders = world.ArchetypeNativeHeadersReadOnly,
                        JournalWriter = journalWriter,
                        DomainMask = domainMask,
                        CurrentFrameNumber = currentFrameNumber,
                        WriteVersion = writeVersion,
                    };
                    parallelJob.Schedule(count, 32).Complete();
                }

                int appendedCount = journal.Count - countBefore;
                journal.CommitParallelAppends(countBefore);
                return appendedCount;
            }
        }

        /// <summary>
        /// Advances StationaryFrames for all entities carrying ScenePreviousWorldTransform that did
        /// not move on <paramref name="currentFrameNumber"/> (e.g. for VSM static-settle state machines
        /// and previous-transform motion vector convergence).
        /// </summary>
        public static JobHandle ScheduleAdvanceStationaryFrames(
            SceneWorld world,
            SceneQuery previousTransformQuery,
            uint currentFrameNumber,
            bool syncPrevTransformOnStationary = true,
            JobHandle dependency = default)
        {
            if (world == null)
                throw new ArgumentNullException(nameof(world));
            if (previousTransformQuery == null)
                throw new ArgumentNullException(nameof(previousTransformQuery));

            var job = new AdvanceStationaryFramesJob
            {
                WorldTransforms = world.GetComponentTypeHandle<SceneWorldTransform>(isReadOnly: true),
                PreviousTransforms = world.GetComponentTypeHandle<ScenePreviousWorldTransform>(isReadOnly: false),
                CurrentFrameNumber = currentFrameNumber,
                SyncPrevTransformOnStationary = syncPrevTransformOnStationary ? (byte)1 : (byte)0,
            };
            return job.ScheduleParallel(previousTransformQuery, innerloopBatchCount: 4, dependency: dependency);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ProcessSingleTransform(
            EntityId unityId,
            in float4x4 newLtw,
            in NativeHashMap<EntityId, SceneEntity>.ReadOnly unityIdToEntity,
            in NativeArray<SceneEntityLocation>.ReadOnly entityLocations,
            in NativeArray<SceneArchetypeNativeHeader>.ReadOnly archetypeHeaders,
            ref NativeList<SceneEntityChange>.ParallelWriter journalWriter,
            SceneDomainMask domainMask,
            uint currentFrameNumber,
            uint writeVersion)
        {
            if (unityId == EntityId.None || !unityIdToEntity.TryGetValue(unityId, out SceneEntity entity))
                return;

            if ((uint)entity.Index >= (uint)entityLocations.Length)
                return;

            SceneEntityLocation loc = entityLocations[entity.Index];
            if (loc.Alive == 0 || loc.Version != entity.Version)
                return;

            if ((uint)loc.ArchetypeId >= (uint)archetypeHeaders.Length)
                return;

            SceneArchetypeNativeHeader header = archetypeHeaders[loc.ArchetypeId];
            if (header.WorldTransformColumnIndex < 0 || (uint)loc.ChunkIndex >= (uint)header.ChunkCount)
                return;

            SceneChunk chunk = header.Chunks[loc.ChunkIndex];
            if ((uint)loc.Row >= (uint)chunk.Count)
                return;

            byte* buffer = chunk.GetBufferUnsafePtr();
            SceneChunkColumnDescriptor* columns = chunk.GetColumnsUnsafePtr();
            uint* versions = chunk.GetVersionsUnsafePtr();

            int wtCol = header.WorldTransformColumnIndex;
            SceneWorldTransform* wtPtr = (SceneWorldTransform*)(buffer + columns[wtCol].Offset) + loc.Row;
            float4x4 oldLtw = (*wtPtr).LocalToWorld;

            if (AreMatricesBitEqual(in oldLtw, in newLtw))
                return;

            *wtPtr = new SceneWorldTransform { LocalToWorld = newLtw };
            versions[wtCol] = writeVersion;

            bool firstMoveThisFrame = true;
            int prevWtCol = header.PrevWorldTransformColumnIndex;
            if (prevWtCol >= 0)
            {
                ScenePreviousWorldTransform* prevPtr =
                    (ScenePreviousWorldTransform*)(buffer + columns[prevWtCol].Offset) + loc.Row;
                ScenePreviousWorldTransform prevValue = *prevPtr;
                firstMoveThisFrame = prevValue.LastMovedFrame != currentFrameNumber;
                if (firstMoveThisFrame)
                    prevValue.PrevLocalToWorld = oldLtw;
                prevValue.LastMovedFrame = currentFrameNumber;
                prevValue.StationaryFrames = 0u;
                *prevPtr = prevValue;
                versions[prevWtCol] = writeVersion;
            }

            SceneEntityChangeFlags changeFlags = SceneEntityChangeFlags.TransformChanged;
            int localBoundsCol = header.LocalBoundsColumnIndex;
            int worldBoundsCol = header.WorldBoundsColumnIndex;
            if (localBoundsCol >= 0 && worldBoundsCol >= 0)
            {
                SceneLocalBounds localBounds =
                    *((SceneLocalBounds*)(buffer + columns[localBoundsCol].Offset) + loc.Row);
                SceneWorldBounds* worldBoundsPtr =
                    (SceneWorldBounds*)(buffer + columns[worldBoundsCol].Offset) + loc.Row;
                SceneWorldBounds oldWorldBounds = *worldBoundsPtr;

                int prevBoundsCol = header.PrevWorldBoundsColumnIndex;
                if (prevBoundsCol >= 0 && firstMoveThisFrame)
                {
                    ScenePreviousWorldBounds* prevBoundsPtr =
                        (ScenePreviousWorldBounds*)(buffer + columns[prevBoundsCol].Offset) + loc.Row;
                    *prevBoundsPtr = new ScenePreviousWorldBounds
                    {
                        Min = oldWorldBounds.Min,
                        Padding0 = 0.0f,
                        Max = oldWorldBounds.Max,
                        BoundsFlags = oldWorldBounds.BoundsFlags,
                    };
                    versions[prevBoundsCol] = writeVersion;
                }

                TransformConservativeBounds(
                    in localBounds,
                    in newLtw,
                    out float3 worldMin,
                    out float3 worldMax);
                *worldBoundsPtr = new SceneWorldBounds
                {
                    Min = worldMin,
                    Padding0 = 0.0f,
                    Max = worldMax,
                    BoundsFlags = localBounds.BoundsFlags,
                };
                versions[worldBoundsCol] = writeVersion;
                changeFlags |= SceneEntityChangeFlags.BoundsChanged;
            }

            journalWriter.AddNoResize(new SceneEntityChange(entity, unityId, changeFlags, domainMask));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool AreMatricesBitEqual(in float4x4 a, in float4x4 b)
        {
            return math.all(math.asuint(a.c0) == math.asuint(b.c0))
                && math.all(math.asuint(a.c1) == math.asuint(b.c1))
                && math.all(math.asuint(a.c2) == math.asuint(b.c2))
                && math.all(math.asuint(a.c3) == math.asuint(b.c3));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void TransformConservativeBounds(
            in SceneLocalBounds localBounds,
            in float4x4 localToWorld,
            out float3 worldMin,
            out float3 worldMax)
        {
            float3 c = localBounds.Center;
            float3 e = localBounds.Extents;
            float3 worldCenter = localToWorld.c0.xyz * c.x
                + localToWorld.c1.xyz * c.y
                + localToWorld.c2.xyz * c.z
                + localToWorld.c3.xyz;
            float3 worldExtents = math.abs(localToWorld.c0.xyz) * e.x
                + math.abs(localToWorld.c1.xyz) * e.y
                + math.abs(localToWorld.c2.xyz) * e.z;
            if (localBounds.WpoPadding > 0.0f)
                worldExtents += localBounds.WpoPadding;

            worldMin = worldCenter - worldExtents;
            worldMax = worldCenter + worldExtents;
        }

        [BurstCompile]
        private struct ApplyTransformsSerialJob : IJob
        {
            [ReadOnly] public NativeArray<EntityId> TransformedIds;
            [ReadOnly] public NativeArray<Matrix4x4> LocalToWorldMatrices;
            public int Count;

            [ReadOnly] public NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntity;
            [ReadOnly] public NativeArray<SceneEntityLocation>.ReadOnly EntityLocations;
            [ReadOnly] public NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeHeaders;

            public NativeList<SceneEntityChange>.ParallelWriter JournalWriter;
            public SceneDomainMask DomainMask;
            public uint CurrentFrameNumber;
            public uint WriteVersion;

            public void Execute()
            {
                for (int i = 0; i < Count; i++)
                {
                    float4x4 ltw = LocalToWorldMatrices[i];
                    ProcessSingleTransform(
                        TransformedIds[i],
                        in ltw,
                        in UnityIdToEntity,
                        in EntityLocations,
                        in ArchetypeHeaders,
                        ref JournalWriter,
                        DomainMask,
                        CurrentFrameNumber,
                        WriteVersion);
                }
            }
        }

        [BurstCompile]
        private struct ApplyTransformsParallelJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<EntityId> TransformedIds;
            [ReadOnly] public NativeArray<Matrix4x4> LocalToWorldMatrices;

            [ReadOnly] public NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntity;
            [ReadOnly] public NativeArray<SceneEntityLocation>.ReadOnly EntityLocations;
            [ReadOnly] public NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeHeaders;

            public NativeList<SceneEntityChange>.ParallelWriter JournalWriter;
            public SceneDomainMask DomainMask;
            public uint CurrentFrameNumber;
            public uint WriteVersion;

            public void Execute(int index)
            {
                float4x4 ltw = LocalToWorldMatrices[index];
                ProcessSingleTransform(
                    TransformedIds[index],
                    in ltw,
                    in UnityIdToEntity,
                    in EntityLocations,
                    in ArchetypeHeaders,
                    ref JournalWriter,
                    DomainMask,
                    CurrentFrameNumber,
                    WriteVersion);
            }
        }

        [BurstCompile]
        private struct AdvanceStationaryFramesJob : ISceneChunkJob
        {
            public SceneComponentTypeHandle<SceneWorldTransform> WorldTransforms;
            public SceneComponentTypeHandle<ScenePreviousWorldTransform> PreviousTransforms;
            public uint CurrentFrameNumber;
            public byte SyncPrevTransformOnStationary;

            public void Execute(in SceneChunk chunk, int unfilteredChunkIndex)
            {
                var wtHandle = WorldTransforms;
                var prevHandle = PreviousTransforms;
                SceneComponentArray<SceneWorldTransform> worldTransforms = chunk.GetComponentArray(ref wtHandle);
                SceneComponentArray<ScenePreviousWorldTransform> prevTransforms = chunk.GetComponentArray(ref prevHandle);
                int count = chunk.Count;
                bool syncPrev = SyncPrevTransformOnStationary != 0;

                for (int i = 0; i < count; i++)
                {
                    ScenePreviousWorldTransform prev = prevTransforms[i];
                    if (prev.LastMovedFrame == CurrentFrameNumber)
                        continue;

                    if (prev.StationaryFrames < uint.MaxValue)
                        prev.StationaryFrames++;
                    if (syncPrev && prev.StationaryFrames == 1u)
                        prev.PrevLocalToWorld = worldTransforms[i].LocalToWorld;
                    prevTransforms[i] = prev;
                }
            }
        }
    }
}
