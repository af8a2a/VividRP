using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Profiling;

namespace VividRP.Runtime.SceneECS
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SceneDeferredEntity : IEquatable<SceneDeferredEntity>
    {
        internal readonly int BufferId;
        internal readonly int Generation;
        internal readonly int CommandIndex;

        internal SceneDeferredEntity(int bufferId, int generation, int commandIndex)
        {
            BufferId = bufferId;
            Generation = generation;
            CommandIndex = commandIndex;
        }

        public bool IsValid => BufferId > 0 && Generation > 0 && CommandIndex >= 0;

        public bool Equals(SceneDeferredEntity other) =>
            BufferId == other.BufferId && Generation == other.Generation && CommandIndex == other.CommandIndex;

        public override bool Equals(object obj) => obj is SceneDeferredEntity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return ((BufferId * 397) ^ Generation) * 397 ^ CommandIndex;
            }
        }
    }

    /// <summary>
    /// Zero-GC deferred structural command buffer supporting lock-free Burst parallel recording
    /// and deterministic sorted Playback using reusable unmanaged NativeCollections.
    /// </summary>
    internal sealed unsafe class SceneEntityCommandBuffer : IDisposable
    {
        internal enum CommandKind : byte
        {
            Create,
            Destroy,
            Add,
            Remove,
            Set,
        }

        internal enum TargetKind : byte
        {
            Existing,
            Deferred,
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Command
        {
            public CommandKind Kind;
            public TargetKind TargetKind;
            public int SortKey;
            public int Sequence;
            public int ArchetypeId;
            public int ComponentTypeIndex;
            public int PayloadOffset;
            public int PayloadSize;
            public SceneEntity Entity;
            public int DeferredCommandIndex;
        }

        private struct CommandComparer : IComparer<Command>
        {
            public int Compare(Command left, Command right)
            {
                int sort = left.SortKey.CompareTo(right.SortKey);
                return sort != 0 ? sort : left.Sequence.CompareTo(right.Sequence);
            }
        }

        /// <summary>
        /// Zero-allocation value-type playback result valid until the next Playback or Dispose
        /// on the originating SceneEntityCommandBuffer.
        /// </summary>
        internal readonly struct PlaybackResult
        {
            private readonly int m_BufferId;
            private readonly int m_Generation;
            private readonly NativeHashMap<int, SceneEntity>.ReadOnly m_Entities;

            internal PlaybackResult(
                int bufferId,
                int generation,
                NativeHashMap<int, SceneEntity>.ReadOnly entities)
            {
                m_BufferId = bufferId;
                m_Generation = generation;
                m_Entities = entities;
            }

            public SceneEntity Resolve(SceneDeferredEntity deferredEntity)
            {
                if (deferredEntity.BufferId != m_BufferId || deferredEntity.Generation != m_Generation)
                    throw new InvalidOperationException("Deferred entity belongs to a different ECB recording.");
                if (!m_Entities.TryGetValue(deferredEntity.CommandIndex, out SceneEntity entity))
                    throw new InvalidOperationException("Deferred entity was not created during playback.");
                return entity;
            }
        }

        private static int s_NextBufferId;
        private static readonly ProfilerMarker s_PlaybackMarker =
            new("VividRP.SceneECS.StructuralPlayback");

        private readonly SceneWorld m_World;
        private readonly int m_BufferId;
        private NativeArray<Command> m_Commands;
        private NativeArray<byte> m_Payload;
        private NativeArray<int> m_CommandCount;
        private NativeArray<int> m_PayloadCount;
        private NativeArray<int> m_Overflow;
        private NativeList<Command> m_SortScratch;
        private NativeHashMap<int, SceneEntity> m_DeferredEntities;
        private JobHandle m_ProducerHandle;
        private int m_Generation = 1;
        private bool m_Disposed;

        public SceneEntityCommandBuffer(
            SceneWorld world,
            int commandCapacity = 1024,
            int payloadCapacity = 1024 * 1024,
            Allocator allocator = Allocator.Persistent)
        {
            m_World = world ?? throw new ArgumentNullException(nameof(world));
            if (commandCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(commandCapacity));
            if (payloadCapacity < 0)
                throw new ArgumentOutOfRangeException(nameof(payloadCapacity));

            m_BufferId = Interlocked.Increment(ref s_NextBufferId);
            m_Commands = new NativeArray<Command>(commandCapacity, allocator, NativeArrayOptions.UninitializedMemory);
            m_Payload = new NativeArray<byte>(Math.Max(1, payloadCapacity), allocator, NativeArrayOptions.UninitializedMemory);
            m_CommandCount = new NativeArray<int>(1, allocator, NativeArrayOptions.ClearMemory);
            m_PayloadCount = new NativeArray<int>(1, allocator, NativeArrayOptions.ClearMemory);
            m_Overflow = new NativeArray<int>(1, allocator, NativeArrayOptions.ClearMemory);
            m_SortScratch = new NativeList<Command>(Math.Min(commandCapacity, 256), allocator);
            m_DeferredEntities = new NativeHashMap<int, SceneEntity>(64, allocator);
        }

        public ParallelWriter AsParallelWriter()
        {
            ThrowIfDisposed();
            return new ParallelWriter
            {
                Commands = m_Commands,
                Payload = m_Payload,
                CommandCount = (int*)m_CommandCount.GetUnsafePtr(),
                PayloadCount = (int*)m_PayloadCount.GetUnsafePtr(),
                Overflow = (int*)m_Overflow.GetUnsafePtr(),
                BufferId = m_BufferId,
                Generation = m_Generation,
                WorldId = m_World.WorldId,
            };
        }

        public SceneDeferredEntity CreateEntity(int sortKey, SceneArchetype archetype) =>
            AsParallelWriter().CreateEntity(sortKey, archetype);

        public void DestroyEntity(int sortKey, SceneEntity entity) =>
            AsParallelWriter().DestroyEntity(sortKey, entity);

        public void AddJobHandleForProducer(JobHandle producerHandle)
        {
            ThrowIfDisposed();
            m_ProducerHandle = JobHandle.CombineDependencies(m_ProducerHandle, producerHandle);
        }

        public PlaybackResult Playback()
        {
            ThrowIfDisposed();
            using (s_PlaybackMarker.Auto())
            {
                m_ProducerHandle.Complete();
                m_ProducerHandle = default;
                if (!m_World.IsInIngestionScope)
                    m_World.CompleteAllTrackedJobs();

                if (m_Overflow[0] != 0 || m_CommandCount[0] > m_Commands.Length || m_PayloadCount[0] > m_Payload.Length)
                    throw new InvalidOperationException("SceneEntityCommandBuffer capacity was exceeded while recording.");

                int commandCount = m_CommandCount[0];
                m_DeferredEntities.Clear();

                if (commandCount > 0)
                {
                    m_SortScratch.Clear();
                    if (m_SortScratch.Capacity < commandCount)
                        m_SortScratch.SetCapacity(commandCount);
                    for (int index = 0; index < commandCount; index++)
                        m_SortScratch.AddNoResize(m_Commands[index]);

                    m_SortScratch.AsArray().Sort(default(CommandComparer));

                    byte* payload = (byte*)m_Payload.GetUnsafeReadOnlyPtr();
                    for (int index = 0; index < commandCount; index++)
                    {
                        Command command = m_SortScratch[index];
                        switch (command.Kind)
                        {
                            case CommandKind.Create:
                                m_DeferredEntities.TryAdd(
                                    command.DeferredCommandIndex,
                                    m_World.CreateEntityByArchetypeIdNoSync(command.ArchetypeId));
                                break;
                            case CommandKind.Destroy:
                                if (!m_World.DestroyEntityNoSyncPublic(ResolveTarget(command)))
                                    throw new InvalidOperationException("ECB attempted to destroy a stale entity.");
                                break;
                            case CommandKind.Add:
                                m_World.AddComponentRawNoSync(
                                    ResolveTarget(command),
                                    command.ComponentTypeIndex,
                                    command.PayloadSize > 0 ? payload + command.PayloadOffset : null,
                                    command.PayloadSize);
                                break;
                            case CommandKind.Remove:
                                m_World.RemoveComponentRawNoSync(
                                    ResolveTarget(command),
                                    command.ComponentTypeIndex);
                                break;
                            case CommandKind.Set:
                                m_World.SetComponentRawNoSync(
                                    ResolveTarget(command),
                                    command.ComponentTypeIndex,
                                    payload + command.PayloadOffset,
                                    command.PayloadSize);
                                break;
                            default:
                                throw new ArgumentOutOfRangeException();
                        }
                    }
                }

                var result = new PlaybackResult(m_BufferId, m_Generation, m_DeferredEntities.AsReadOnly());
                m_CommandCount[0] = 0;
                m_PayloadCount[0] = 0;
                m_Overflow[0] = 0;
                m_Generation = m_Generation == int.MaxValue ? 1 : m_Generation + 1;
                return result;
            }
        }

        public void Dispose()
        {
            if (m_Disposed)
                return;

            m_ProducerHandle.Complete();
            if (m_Commands.IsCreated)
                m_Commands.Dispose();
            if (m_Payload.IsCreated)
                m_Payload.Dispose();
            if (m_CommandCount.IsCreated)
                m_CommandCount.Dispose();
            if (m_PayloadCount.IsCreated)
                m_PayloadCount.Dispose();
            if (m_Overflow.IsCreated)
                m_Overflow.Dispose();
            if (m_SortScratch.IsCreated)
                m_SortScratch.Dispose();
            if (m_DeferredEntities.IsCreated)
                m_DeferredEntities.Dispose();
            m_Disposed = true;
        }

        private SceneEntity ResolveTarget(in Command command)
        {
            if (command.TargetKind == TargetKind.Existing)
                return command.Entity;
            if (!m_DeferredEntities.TryGetValue(command.DeferredCommandIndex, out SceneEntity entity))
                throw new InvalidOperationException("ECB command references a deferred entity before its create command.");
            return entity;
        }

        private void ThrowIfDisposed()
        {
            if (m_Disposed)
                throw new ObjectDisposedException(nameof(SceneEntityCommandBuffer));
        }

        internal unsafe struct ParallelWriter
        {
            [NativeDisableParallelForRestriction]
            internal NativeArray<Command> Commands;
            [NativeDisableParallelForRestriction]
            internal NativeArray<byte> Payload;
            [NativeDisableUnsafePtrRestriction]
            internal int* CommandCount;
            [NativeDisableUnsafePtrRestriction]
            internal int* PayloadCount;
            [NativeDisableUnsafePtrRestriction]
            internal int* Overflow;
            internal int BufferId;
            internal int Generation;
            internal int WorldId;

            public SceneDeferredEntity CreateEntity(int sortKey, SceneArchetype archetype)
            {
                if (archetype.WorldId != WorldId)
                {
                    MarkOverflow();
                    return default;
                }

                int commandIndex = ReserveCommand();
                if (commandIndex < 0)
                    return default;
                Commands[commandIndex] = new Command
                {
                    Kind = CommandKind.Create,
                    SortKey = sortKey,
                    Sequence = commandIndex,
                    ArchetypeId = archetype.Id,
                    DeferredCommandIndex = commandIndex,
                };
                return new SceneDeferredEntity(BufferId, Generation, commandIndex);
            }

            public void DestroyEntity(int sortKey, SceneEntity entity) =>
                RecordTargetCommand(CommandKind.Destroy, sortKey, entity, default, 0, null, 0);

            public void DestroyEntity(int sortKey, SceneDeferredEntity entity) =>
                RecordTargetCommand(CommandKind.Destroy, sortKey, default, entity, 0, null, 0);

            public void AddComponent<T>(int sortKey, SceneEntity entity, in T value = default)
                where T : unmanaged, ISceneComponentData
            {
                T localValue = value;
                SceneComponentType type = SceneComponentType.Of<T>();
                RecordTargetCommand(
                    CommandKind.Add,
                    sortKey,
                    entity,
                    default,
                    type.TypeIndex,
                    type.IsTag ? null : &localValue,
                    type.SizeInBytes);
            }

            public void AddComponent<T>(int sortKey, SceneDeferredEntity entity, in T value = default)
                where T : unmanaged, ISceneComponentData
            {
                T localValue = value;
                SceneComponentType type = SceneComponentType.Of<T>();
                RecordTargetCommand(
                    CommandKind.Add,
                    sortKey,
                    default,
                    entity,
                    type.TypeIndex,
                    type.IsTag ? null : &localValue,
                    type.SizeInBytes);
            }

            public void RemoveComponent<T>(int sortKey, SceneEntity entity)
                where T : unmanaged, ISceneComponentData =>
                RecordTargetCommand(
                    CommandKind.Remove,
                    sortKey,
                    entity,
                    default,
                    SceneComponentType.Of<T>().TypeIndex,
                    null,
                    0);

            public void RemoveComponent<T>(int sortKey, SceneDeferredEntity entity)
                where T : unmanaged, ISceneComponentData =>
                RecordTargetCommand(
                    CommandKind.Remove,
                    sortKey,
                    default,
                    entity,
                    SceneComponentType.Of<T>().TypeIndex,
                    null,
                    0);

            public void SetComponent<T>(int sortKey, SceneEntity entity, in T value)
                where T : unmanaged, ISceneComponentData
            {
                T localValue = value;
                SceneComponentType type = SceneComponentType.Of<T>();
                RecordTargetCommand(
                    CommandKind.Set,
                    sortKey,
                    entity,
                    default,
                    type.TypeIndex,
                    &localValue,
                    type.SizeInBytes);
            }

            public void SetComponent<T>(int sortKey, SceneDeferredEntity entity, in T value)
                where T : unmanaged, ISceneComponentData
            {
                T localValue = value;
                SceneComponentType type = SceneComponentType.Of<T>();
                RecordTargetCommand(
                    CommandKind.Set,
                    sortKey,
                    default,
                    entity,
                    type.TypeIndex,
                    &localValue,
                    type.SizeInBytes);
            }

            private void RecordTargetCommand(
                CommandKind kind,
                int sortKey,
                SceneEntity entity,
                SceneDeferredEntity deferredEntity,
                int componentTypeIndex,
                void* payload,
                int payloadSize)
            {
                bool isDeferred = deferredEntity.IsValid;
                if (isDeferred && (deferredEntity.BufferId != BufferId || deferredEntity.Generation != Generation))
                {
                    MarkOverflow();
                    return;
                }

                int payloadOffset = ReservePayload(payloadSize);
                if (payloadSize > 0 && payloadOffset < 0)
                    return;
                if (payloadSize > 0)
                    UnsafeUtility.MemCpy((byte*)Payload.GetUnsafePtr() + payloadOffset, payload, payloadSize);

                int commandIndex = ReserveCommand();
                if (commandIndex < 0)
                    return;
                Commands[commandIndex] = new Command
                {
                    Kind = kind,
                    TargetKind = isDeferred ? TargetKind.Deferred : TargetKind.Existing,
                    SortKey = sortKey,
                    Sequence = commandIndex,
                    ComponentTypeIndex = componentTypeIndex,
                    PayloadOffset = payloadOffset,
                    PayloadSize = payloadSize,
                    Entity = entity,
                    DeferredCommandIndex = isDeferred ? deferredEntity.CommandIndex : -1,
                };
            }

            private int ReserveCommand()
            {
                int index = Interlocked.Increment(ref UnsafeUtility.AsRef<int>(CommandCount)) - 1;
                if ((uint)index < (uint)Commands.Length)
                    return index;
                MarkOverflow();
                return -1;
            }

            private int ReservePayload(int size)
            {
                if (size == 0)
                    return 0;
                int end = Interlocked.Add(ref UnsafeUtility.AsRef<int>(PayloadCount), size);
                int start = end - size;
                if (start >= 0 && end <= Payload.Length)
                    return start;
                MarkOverflow();
                return -1;
            }

            private void MarkOverflow()
            {
                Interlocked.Exchange(ref UnsafeUtility.AsRef<int>(Overflow), 1);
            }
        }
    }
}
