using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Profiling;

namespace VividRP.Runtime.SceneECS
{
    internal sealed class SceneQuery : IDisposable
    {
        private readonly struct ChangeFilter
        {
            public readonly int TypeIndex;
            public readonly uint RequiredVersion;

            public ChangeFilter(int typeIndex, uint requiredVersion)
            {
                TypeIndex = typeIndex;
                RequiredVersion = requiredVersion;
            }
        }

        private readonly SceneWorld m_World;
        private readonly List<int> m_All = new(8);
        private readonly List<int> m_Any = new(4);
        private readonly List<int> m_None = new(4);
        private readonly List<ChangeFilter> m_Changes = new(4);
        private readonly List<SceneArchetypeStorage> m_MatchingArchetypes = new(8);
        private readonly List<SceneChunkStorage> m_CachedChunkStorages = new(16);
        private readonly List<SceneChunkStorage> m_FilteredChunkStorages = new(16);
        private NativeList<SceneChunk> m_CachedChunks;
        private NativeList<SceneChunk> m_FilteredChunks;
        private int m_CachedArchetypeVersion = -1;
        private uint m_CachedStructureVersion;
        private bool m_Disposed;

        internal SceneWorld World => m_World;

        internal SceneQuery(SceneWorld world)
        {
            m_World = world ?? throw new ArgumentNullException(nameof(world));
            m_CachedChunks = new NativeList<SceneChunk>(16, Allocator.Persistent);
            m_FilteredChunks = new NativeList<SceneChunk>(16, Allocator.Persistent);
        }

        public SceneQuery WithAll<T>() where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            if (AddUnique(m_All, SceneComponentType.Of<T>().TypeIndex))
                Invalidate();
            return this;
        }

        public SceneQuery WithAny<T>() where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            if (AddUnique(m_Any, SceneComponentType.Of<T>().TypeIndex))
                Invalidate();
            return this;
        }

        public SceneQuery WithNone<T>() where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            if (AddUnique(m_None, SceneComponentType.Of<T>().TypeIndex))
                Invalidate();
            return this;
        }

        public SceneQuery WithChanged<T>(uint requiredVersion) where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            int typeIndex = SceneComponentType.Of<T>().TypeIndex;
            for (int index = 0; index < m_Changes.Count; index++)
            {
                if (m_Changes[index].TypeIndex == typeIndex)
                {
                    m_Changes[index] = new ChangeFilter(typeIndex, requiredVersion);
                    return this;
                }
            }

            m_Changes.Add(new ChangeFilter(typeIndex, requiredVersion));
            return this;
        }

        public SceneQuery ClearChangedFilters()
        {
            ThrowIfDisposed();
            m_Changes.Clear();
            return this;
        }

        public int CalculateEntityCount()
        {
            ThrowIfDisposed();
            NativeArray<SceneChunk> chunks = PrepareMatchingChunks(out _);
            int count = 0;
            for (int index = 0; index < chunks.Length; index++)
                count += chunks[index].Count;
            return count;
        }

        public int CalculateChunkCount()
        {
            ThrowIfDisposed();
            return PrepareMatchingChunks(out _).Length;
        }

        /// <summary>
        /// Returns a persistent zero-GC NativeArray view of matching non-empty chunks.
        /// Rebuilt only when World.StructureVersion changes (or filtered into a reusable scratch list
        /// when WithChanged filters are active).
        /// </summary>
        internal NativeArray<SceneChunk> PrepareMatchingChunks(out List<SceneChunkStorage> matchingStorages)
        {
            ThrowIfDisposed();
            RefreshArchetypesAndChunksIfNeeded();

            if (m_Changes.Count == 0)
            {
                matchingStorages = m_CachedChunkStorages;
                return m_CachedChunks.AsArray();
            }

            m_FilteredChunks.Clear();
            m_FilteredChunkStorages.Clear();
            for (int i = 0; i < m_CachedChunkStorages.Count; i++)
            {
                SceneChunkStorage storage = m_CachedChunkStorages[i];
                if (MatchesChangeFilters(storage))
                {
                    m_FilteredChunkStorages.Add(storage);
                    m_FilteredChunks.Add(m_CachedChunks[i]);
                }
            }

            matchingStorages = m_FilteredChunkStorages;
            return m_FilteredChunks.AsArray();
        }

        public void Dispose()
        {
            if (m_Disposed)
                return;

            m_World.UnregisterQuery(this);
            DisposeInternal();
        }

        internal void DisposeInternal()
        {
            if (m_Disposed)
                return;

            if (m_CachedChunks.IsCreated)
                m_CachedChunks.Dispose();
            if (m_FilteredChunks.IsCreated)
                m_FilteredChunks.Dispose();
            m_CachedChunks = default;
            m_FilteredChunks = default;
            m_MatchingArchetypes.Clear();
            m_CachedChunkStorages.Clear();
            m_FilteredChunkStorages.Clear();
            m_Disposed = true;
        }

        private void RefreshArchetypesAndChunksIfNeeded()
        {
            bool archetypesChanged = m_CachedArchetypeVersion != m_World.ArchetypeVersion;
            if (archetypesChanged)
            {
                m_MatchingArchetypes.Clear();
                IReadOnlyList<SceneArchetypeStorage> archetypes = m_World.Archetypes;
                for (int index = 0; index < archetypes.Count; index++)
                {
                    if (Matches(archetypes[index]))
                        m_MatchingArchetypes.Add(archetypes[index]);
                }
                m_CachedArchetypeVersion = m_World.ArchetypeVersion;
            }

            if (!archetypesChanged && m_CachedStructureVersion == m_World.StructureVersion)
                return;

            m_CachedChunks.Clear();
            m_CachedChunkStorages.Clear();
            for (int archetypeIndex = 0; archetypeIndex < m_MatchingArchetypes.Count; archetypeIndex++)
            {
                SceneArchetypeStorage archetype = m_MatchingArchetypes[archetypeIndex];
                for (int chunkIndex = 0; chunkIndex < archetype.Chunks.Count; chunkIndex++)
                {
                    SceneChunkStorage storage = archetype.Chunks[chunkIndex];
                    if (storage.Count > 0)
                    {
                        m_CachedChunkStorages.Add(storage);
                        m_CachedChunks.Add(storage.AsChunk());
                    }
                }
            }

            m_CachedStructureVersion = m_World.StructureVersion;
        }

        private bool Matches(SceneArchetypeStorage archetype)
        {
            for (int index = 0; index < m_All.Count; index++)
            {
                if (!archetype.Contains(m_All[index]))
                    return false;
            }

            if (m_Any.Count > 0)
            {
                bool any = false;
                for (int index = 0; index < m_Any.Count; index++)
                    any |= archetype.Contains(m_Any[index]);
                if (!any)
                    return false;
            }

            for (int index = 0; index < m_None.Count; index++)
            {
                if (archetype.Contains(m_None[index]))
                    return false;
            }

            return true;
        }

        private bool MatchesChangeFilters(SceneChunkStorage chunk)
        {
            for (int index = 0; index < m_Changes.Count; index++)
            {
                ChangeFilter filter = m_Changes[index];
                if (!SceneVersionUtility.DidChange(chunk.GetVersion(filter.TypeIndex), filter.RequiredVersion))
                    return false;
            }

            return true;
        }

        private void Invalidate()
        {
            m_CachedArchetypeVersion = -1;
            m_CachedStructureVersion = 0u;
        }

        private void ThrowIfDisposed()
        {
            if (m_Disposed)
                throw new ObjectDisposedException(nameof(SceneQuery));
        }

        private static bool AddUnique(List<int> list, int value)
        {
            for (int index = 0; index < list.Count; index++)
            {
                if (list[index] == value)
                    return false;
            }

            list.Add(value);
            return true;
        }
    }

    internal interface ISceneChunkJob
    {
        void Execute(in SceneChunk chunk, int unfilteredChunkIndex);
    }

    internal static class SceneQueryJobExtensions
    {
        private static readonly ProfilerMarker s_QueryScheduleMarker =
            new("VividRP.SceneECS.QuerySchedule");

        public static JobHandle Schedule<TJob>(
            this TJob job,
            SceneQuery query,
            JobHandle dependency = default)
            where TJob : struct, ISceneChunkJob
        {
            return ScheduleInternal(ref job, query, dependency, parallel: false, innerloopBatchCount: 1);
        }

        public static JobHandle ScheduleByRef<TJob>(
            this ref TJob job,
            SceneQuery query,
            JobHandle dependency = default)
            where TJob : struct, ISceneChunkJob
        {
            return ScheduleInternal(ref job, query, dependency, parallel: false, innerloopBatchCount: 1);
        }

        public static JobHandle ScheduleParallel<TJob>(
            this TJob job,
            SceneQuery query,
            int innerloopBatchCount = 1,
            JobHandle dependency = default)
            where TJob : struct, ISceneChunkJob
        {
            return ScheduleInternal(ref job, query, dependency, parallel: true, Math.Max(1, innerloopBatchCount));
        }

        public static JobHandle ScheduleParallelByRef<TJob>(
            this ref TJob job,
            SceneQuery query,
            int innerloopBatchCount = 1,
            JobHandle dependency = default)
            where TJob : struct, ISceneChunkJob
        {
            return ScheduleInternal(ref job, query, dependency, parallel: true, Math.Max(1, innerloopBatchCount));
        }

        private static JobHandle ScheduleInternal<TJob>(
            ref TJob job,
            SceneQuery query,
            JobHandle explicitDependency,
            bool parallel,
            int innerloopBatchCount)
            where TJob : struct, ISceneChunkJob
        {
            if (query == null)
                throw new ArgumentNullException(nameof(query));

            using (s_QueryScheduleMarker.Auto())
            {
                SceneWorld world = query.World;
                int handleCount = SceneJobAccessMetadata<TJob>.HandleCount;
                int[] readBuffer = world.GetScratchReadTypesBuffer(handleCount);
                int[] writeBuffer = world.GetScratchWriteTypesBuffer(handleCount);
                SceneJobAccessMetadata<TJob>.CollectZeroAlloc(
                    ref job,
                    readBuffer,
                    out int readCount,
                    writeBuffer,
                    out int writeCount);

                ReadOnlySpan<int> readSpan = readBuffer.AsSpan(0, readCount);
                ReadOnlySpan<int> writeSpan = writeBuffer.AsSpan(0, writeCount);

                NativeArray<SceneChunk> chunks = query.PrepareMatchingChunks(out List<SceneChunkStorage> matchingStorages);
                JobHandle dependency = world.ResolveJobDependency(readSpan, writeSpan, explicitDependency);
                if (chunks.Length == 0)
                    return dependency;

                if (writeCount > 0)
                {
                    uint writeVersion = world.ReserveWriteVersion();
                    for (int chunkIndex = 0; chunkIndex < matchingStorages.Count; chunkIndex++)
                    {
                        SceneChunkStorage storage = matchingStorages[chunkIndex];
                        for (int writeIndex = 0; writeIndex < writeCount; writeIndex++)
                            storage.MarkChanged(writeBuffer[writeIndex], writeVersion);
                    }
                }

                JobHandle executeHandle;
                if (parallel)
                {
                    executeHandle = new ParallelChunkJob<TJob>
                    {
                        Job = job,
                        Chunks = chunks,
                    }.Schedule(chunks.Length, innerloopBatchCount, dependency);
                }
                else
                {
                    executeHandle = new SerialChunkJob<TJob>
                    {
                        Job = job,
                        Chunks = chunks,
                    }.Schedule(dependency);
                }

                world.RegisterScheduledJob(executeHandle, readSpan, writeSpan);
                return executeHandle;
            }
        }

        [BurstCompile]
        private struct SerialChunkJob<TJob> : IJob where TJob : struct, ISceneChunkJob
        {
            public TJob Job;

            [ReadOnly]
            public NativeArray<SceneChunk> Chunks;

            public void Execute()
            {
                for (int index = 0; index < Chunks.Length; index++)
                {
                    SceneChunk chunk = Chunks[index];
                    Job.Execute(in chunk, index);
                }
            }
        }

        [BurstCompile]
        private struct ParallelChunkJob<TJob> : IJobParallelFor where TJob : struct, ISceneChunkJob
        {
            public TJob Job;

            [ReadOnly]
            public NativeArray<SceneChunk> Chunks;

            public void Execute(int index)
            {
                SceneChunk chunk = Chunks[index];
                Job.Execute(in chunk, index);
            }
        }
    }

    /// <summary>
    /// Static generic per-job metadata cache that inspects SceneComponentTypeHandle fields ONCE
    /// per job type and reads each handle's IsReadOnly flag via direct byte-offset pointer access.
    /// Achieves 0 B GC, zero boxing, and zero reflection calls during Schedule / ScheduleParallel.
    /// </summary>
    internal static unsafe class SceneJobAccessMetadata<TJob> where TJob : struct
    {
        private readonly struct HandleFieldSlot
        {
            public readonly int TypeIndex;
            public readonly int IsReadOnlyByteOffset;

            public HandleFieldSlot(int typeIndex, int isReadOnlyByteOffset)
            {
                TypeIndex = typeIndex;
                IsReadOnlyByteOffset = isReadOnlyByteOffset;
            }
        }

        private static readonly HandleFieldSlot[] s_HandleSlots = BuildHandleSlots();

        public static int HandleCount => s_HandleSlots.Length;

        public static void CollectZeroAlloc(
            ref TJob job,
            int[] readDestination,
            out int readCount,
            int[] writeDestination,
            out int writeCount)
        {
            readCount = 0;
            writeCount = 0;
            if (s_HandleSlots.Length == 0)
                return;

            byte* jobPtr = (byte*)UnsafeUtility.AddressOf(ref job);
            for (int i = 0; i < s_HandleSlots.Length; i++)
            {
                HandleFieldSlot slot = s_HandleSlots[i];
                bool isReadOnly = *(jobPtr + slot.IsReadOnlyByteOffset) != 0;
                if (isReadOnly)
                {
                    if (!Contains(readDestination, readCount, slot.TypeIndex))
                        readDestination[readCount++] = slot.TypeIndex;
                }
                else
                {
                    if (!Contains(writeDestination, writeCount, slot.TypeIndex))
                        writeDestination[writeCount++] = slot.TypeIndex;
                }
            }
        }

        private static HandleFieldSlot[] BuildHandleSlots()
        {
            var slots = new List<HandleFieldSlot>(8);
            FieldInfo[] fields = typeof(TJob).GetFields(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                Type fieldType = field.FieldType;
                if (!fieldType.IsGenericType
                    || fieldType.GetGenericTypeDefinition() != typeof(SceneComponentTypeHandle<>))
                {
                    continue;
                }

                Type componentType = fieldType.GetGenericArguments()[0];
                int typeIndex = SceneComponentTypeRegistry.GetTypeIndexNonGeneric(componentType);
                int fieldOffset = UnsafeUtility.GetFieldOffset(field);
                FieldInfo readOnlyField = fieldType.GetField(
                    "IsReadOnlyByte",
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                int innerOffset = UnsafeUtility.GetFieldOffset(readOnlyField);
                slots.Add(new HandleFieldSlot(typeIndex, fieldOffset + innerOffset));
            }

            return slots.ToArray();
        }

        private static bool Contains(int[] array, int count, int value)
        {
            for (int i = 0; i < count; i++)
            {
                if (array[i] == value)
                    return true;
            }

            return false;
        }
    }
}
