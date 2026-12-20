using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;

namespace VividRP.Runtime.SceneECS
{
    internal unsafe sealed class SceneWorld : IDisposable
    {
        private static int s_NextWorldId;

        private struct ComponentDependency
        {
            public JobHandle Readers;
            public JobHandle Writer;
        }

        private readonly struct ArchetypeTransitionKey : IEquatable<ArchetypeTransitionKey>
        {
            public readonly int SourceArchetypeId;
            public readonly int ComponentTypeIndex;
            public readonly byte IsAdd;

            public ArchetypeTransitionKey(int sourceArchetypeId, int componentTypeIndex, bool isAdd)
            {
                SourceArchetypeId = sourceArchetypeId;
                ComponentTypeIndex = componentTypeIndex;
                IsAdd = isAdd ? (byte)1 : (byte)0;
            }

            public bool Equals(ArchetypeTransitionKey other) =>
                SourceArchetypeId == other.SourceArchetypeId
                && ComponentTypeIndex == other.ComponentTypeIndex
                && IsAdd == other.IsAdd;

            public override bool Equals(object obj) => obj is ArchetypeTransitionKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = SourceArchetypeId;
                    hash = (hash * 397) ^ ComponentTypeIndex;
                    hash = (hash * 397) ^ IsAdd;
                    return hash;
                }
            }
        }

        private static int ComputeArchetypeHash(ReadOnlySpan<SceneComponentType> types)
        {
            unchecked
            {
                int hash = 17;
                for (int i = 0; i < types.Length; i++)
                    hash = (hash * 31) + types[i].TypeIndex;
                return hash;
            }
        }

        private NativeList<SceneEntityLocation> m_EntityLocations;
        private NativeList<int> m_FreeEntityIndices;
        private NativeHashMap<EntityId, SceneEntity> m_UnityIdToEntity;
        private NativeList<EntityId> m_EntityToUnityId;
        private NativeList<SceneArchetypeNativeHeader> m_ArchetypeNativeHeaders;

        private readonly List<SceneArchetypeStorage> m_Archetypes = new(32);
        private readonly Dictionary<int, List<SceneArchetypeStorage>> m_ArchetypesByHash = new(32);
        private readonly Dictionary<ArchetypeTransitionKey, SceneArchetypeStorage> m_TransitionCache = new(64);
        private readonly List<SceneQuery> m_OwnedQueries = new(16);
        private readonly SceneFrameChangeJournal m_ChangeJournal = new(128);

        private ComponentDependency[] m_Dependencies = new ComponentDependency[64];
        private int[] m_ScratchReadTypes = new int[32];
        private int[] m_ScratchWriteTypes = new int[32];
        private SceneComponentType[] m_CanonicalScratch = new SceneComponentType[32];
        private readonly List<SceneEntity> m_SceneDestroyScratch = new(64);

        private JobHandle m_AllJobs;
        private uint m_ChangeVersion = 1u;
        private uint m_StructureVersion = 1u;
        private int m_ArchetypeVersion = 1;
        private uint m_CurrentFrameNumber;
        private int m_AliveEntityCount;
        private bool m_InIngestionScope;
        private bool m_JournalClearPendingOnNextIngestion;
        private bool m_Disposed;
        private readonly int m_WorldId = Interlocked.Increment(ref s_NextWorldId);

        public SceneWorld(int initialEntityCapacity = 256)
        {
            int capacity = Math.Max(16, initialEntityCapacity);
            m_EntityLocations = new NativeList<SceneEntityLocation>(capacity, Allocator.Persistent);
            m_FreeEntityIndices = new NativeList<int>(64, Allocator.Persistent);
            m_UnityIdToEntity = new NativeHashMap<EntityId, SceneEntity>(capacity, Allocator.Persistent);
            m_EntityToUnityId = new NativeList<EntityId>(capacity, Allocator.Persistent);
            m_ArchetypeNativeHeaders = new NativeList<SceneArchetypeNativeHeader>(32, Allocator.Persistent);

            GetOrCreateArchetype(ReadOnlySpan<SceneComponentType>.Empty);
        }

        public uint ChangeVersion => m_ChangeVersion;
        public uint StructureVersion => m_StructureVersion;
        public int ArchetypeVersion => m_ArchetypeVersion;
        public int EntityCount => m_AliveEntityCount;
        public int ArchetypeCount => m_Archetypes.Count;
        public bool IsInIngestionScope => m_InIngestionScope;
        public bool IsDisposed => m_Disposed;
        public uint CurrentFrameNumber => m_CurrentFrameNumber;
        public SceneFrameChangeJournal ChangeJournal => m_ChangeJournal;

        internal IReadOnlyList<SceneArchetypeStorage> Archetypes => m_Archetypes;
        internal int WorldId => m_WorldId;
        internal NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntityReadOnly => m_UnityIdToEntity.AsReadOnly();
        internal NativeArray<SceneEntityLocation>.ReadOnly EntityLocationsReadOnly => m_EntityLocations.AsArray().AsReadOnly();
        internal NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeNativeHeadersReadOnly => m_ArchetypeNativeHeaders.AsArray().AsReadOnly();

        /// <summary>
        /// Enters the frame ingestion mutation scope: completes all outstanding reader/writer jobs ONCE
        /// and clears the per-frame change journal. Subsequent mutations inside the scope skip per-entity
        /// job completion barriers for high-throughput, 0 B GC batch ingestion.
        /// </summary>
        public void BeginIngestionScope(uint frameNumber)
        {
            ThrowIfDisposed();
            CompleteAllTrackedJobs();
            m_CurrentFrameNumber = frameNumber;
            if (m_JournalClearPendingOnNextIngestion)
            {
                m_ChangeJournal.Clear(frameNumber);
                m_JournalClearPendingOnNextIngestion = false;
            }
            else
            {
                m_ChangeJournal.SetFrameNumber(frameNumber);
            }
            m_InIngestionScope = true;
        }

        /// <summary>
        /// Enters a batch mutation scope without clearing the active frame's ChangeJournal
        /// (used for initial domain bootstrap and late self-pushed dirty flushes in the same frame).
        /// </summary>
        public void BeginAdditiveIngestionScope()
        {
            ThrowIfDisposed();
            CompleteAllTrackedJobs();
            m_InIngestionScope = true;
        }

        public void EndIngestionScope()
        {
            ThrowIfDisposed();
            m_InIngestionScope = false;
            m_JournalClearPendingOnNextIngestion = true;
        }

        public SceneArchetype GetOrCreateArchetype() =>
            GetOrCreateArchetype(ReadOnlySpan<SceneComponentType>.Empty, SceneChunkAllocationPolicy.Adaptive);

        public SceneArchetype GetOrCreateArchetype(SceneChunkAllocationPolicy policy) =>
            GetOrCreateArchetype(ReadOnlySpan<SceneComponentType>.Empty, policy);

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[1];
            types[0] = t0;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[2];
            types[0] = t0;
            types[1] = t1;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneComponentType t2,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[3];
            types[0] = t0;
            types[1] = t1;
            types[2] = t2;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneComponentType t2,
            SceneComponentType t3,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[4];
            types[0] = t0;
            types[1] = t1;
            types[2] = t2;
            types[3] = t3;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneComponentType t2,
            SceneComponentType t3,
            SceneComponentType t4,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[5];
            types[0] = t0;
            types[1] = t1;
            types[2] = t2;
            types[3] = t3;
            types[4] = t4;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneComponentType t2,
            SceneComponentType t3,
            SceneComponentType t4,
            SceneComponentType t5,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[6];
            types[0] = t0;
            types[1] = t1;
            types[2] = t2;
            types[3] = t3;
            types[4] = t4;
            types[5] = t5;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneComponentType t2,
            SceneComponentType t3,
            SceneComponentType t4,
            SceneComponentType t5,
            SceneComponentType t6,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[7];
            types[0] = t0;
            types[1] = t1;
            types[2] = t2;
            types[3] = t3;
            types[4] = t4;
            types[5] = t5;
            types[6] = t6;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(
            SceneComponentType t0,
            SceneComponentType t1,
            SceneComponentType t2,
            SceneComponentType t3,
            SceneComponentType t4,
            SceneComponentType t5,
            SceneComponentType t6,
            SceneComponentType t7,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[8];
            types[0] = t0;
            types[1] = t1;
            types[2] = t2;
            types[3] = t3;
            types[4] = t4;
            types[5] = t5;
            types[6] = t6;
            types[7] = t7;
            return GetOrCreateArchetype(types, policy);
        }

        public SceneArchetype GetOrCreateArchetype(params SceneComponentType[] componentTypes) =>
            GetOrCreateArchetype(componentTypes.AsSpan(), SceneChunkAllocationPolicy.Adaptive);

        public SceneArchetype GetOrCreateArchetype(
            ReadOnlySpan<SceneComponentType> componentTypes,
            SceneChunkAllocationPolicy policy = SceneChunkAllocationPolicy.Adaptive)
        {
            ThrowIfDisposed();
            SceneArchetypeStorage storage = GetOrCreateArchetypeStorage(componentTypes, policy);
            return new SceneArchetype(m_WorldId, storage.Id);
        }

        public SceneEntity CreateEntity(SceneArchetype archetype)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            return CreateEntityNoSync(GetStorage(archetype), EntityId.None, SceneDomainMask.None);
        }

        public SceneEntity CreateEntity(
            SceneArchetype archetype,
            EntityId unityEntityId,
            SceneDomainMask domainMask = SceneDomainMask.None)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            return CreateEntityNoSync(GetStorage(archetype), unityEntityId, domainMask);
        }

        public void CreateEntities(SceneArchetype archetype, NativeArray<SceneEntity> destination)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            SceneArchetypeStorage storage = GetStorage(archetype);
            for (int index = 0; index < destination.Length; index++)
                destination[index] = CreateEntityNoSync(storage, EntityId.None, SceneDomainMask.None);
        }

        public bool BindUnityEntityId(SceneEntity entity, EntityId unityEntityId)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            if (!TryGetLocation(entity, out _))
                return false;

            EntityId previousId = m_EntityToUnityId[entity.Index];
            if (!previousId.Equals(EntityId.None) && !previousId.Equals(unityEntityId))
                m_UnityIdToEntity.Remove(previousId);

            m_EntityToUnityId[entity.Index] = unityEntityId;
            if (!unityEntityId.Equals(EntityId.None))
                m_UnityIdToEntity[unityEntityId] = entity;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetEntityByUnityId(EntityId unityEntityId, out SceneEntity entity)
        {
            ThrowIfDisposed();
            if (unityEntityId.Equals(EntityId.None))
            {
                entity = SceneEntity.Invalid;
                return false;
            }

            if (m_UnityIdToEntity.TryGetValue(unityEntityId, out entity) && Exists(entity))
                return true;

            entity = SceneEntity.Invalid;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public EntityId GetUnityEntityId(SceneEntity entity)
        {
            ThrowIfDisposed();
            return TryGetLocation(entity, out _) ? m_EntityToUnityId[entity.Index] : EntityId.None;
        }

        public bool DestroyEntity(SceneEntity entity, SceneDomainMask domainMask = SceneDomainMask.None)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            return DestroyEntityNoSync(entity, domainMask);
        }

        public bool DestroyEntityByUnityId(EntityId unityEntityId, SceneDomainMask domainMask = SceneDomainMask.None)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            if (unityEntityId.Equals(EntityId.None) || !m_UnityIdToEntity.TryGetValue(unityEntityId, out SceneEntity entity))
                return false;

            return DestroyEntityNoSync(entity, domainMask);
        }

        /// <summary>
        /// Bulk-removes all alive entities carrying SceneObjectMeta matching the given scene handle.
        /// Used during SceneManager.sceneUnloaded and EditorSceneManager.sceneClosed.
        /// </summary>
        public int DestroyEntitiesInScene(int sceneHandle, SceneDomainMask domainMask = SceneDomainMask.All)
        {
            ThrowIfDisposed();
            if (sceneHandle == 0)
                return 0;

            EnsureMutationBarrier();
            m_SceneDestroyScratch.Clear();
            int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;

            for (int archIdx = 0; archIdx < m_Archetypes.Count; archIdx++)
            {
                SceneArchetypeStorage archetype = m_Archetypes[archIdx];
                if (archetype.ObjectMetaColumnIndex < 0)
                    continue;

                for (int chunkIdx = 0; chunkIdx < archetype.Chunks.Count; chunkIdx++)
                {
                    SceneChunkStorage chunk = archetype.Chunks[chunkIdx];
                    int count = chunk.Count;
                    for (int row = 0; row < count; row++)
                    {
                        SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                        if (meta.SceneHandle == sceneHandle)
                            m_SceneDestroyScratch.Add(chunk.GetEntity(row));
                    }
                }
            }

            int removed = 0;
            for (int i = 0; i < m_SceneDestroyScratch.Count; i++)
            {
                if (DestroyEntityNoSync(m_SceneDestroyScratch[i], domainMask))
                    removed++;
            }

            m_SceneDestroyScratch.Clear();
            return removed;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Exists(SceneEntity entity)
        {
            ThrowIfDisposed();
            return TryGetLocation(entity, out _);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetArchetype(SceneEntity entity, out SceneArchetype archetype)
        {
            ThrowIfDisposed();
            if (TryGetLocation(entity, out SceneEntityLocation loc))
            {
                archetype = new SceneArchetype(m_WorldId, loc.ArchetypeId);
                return true;
            }

            archetype = SceneArchetype.Invalid;
            return false;
        }

        public int GetArchetypeColumnIndex<T>(SceneArchetype archetype) where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            return GetStorage(archetype).FindTypeIndex(SceneComponentType.Of<T>().TypeIndex);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasComponent<T>(SceneEntity entity) where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            SceneEntityLocation loc = GetLocation(entity);
            return m_Archetypes[loc.ArchetypeId].Contains(SceneComponentType.Of<T>().TypeIndex);
        }

        public bool TryGetComponent<T>(SceneEntity entity, out T value) where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            if (!TryGetLocation(entity, out SceneEntityLocation loc))
            {
                value = default;
                return false;
            }

            SceneComponentType type = SceneComponentType.Of<T>();
            if (type.IsTag || !m_Archetypes[loc.ArchetypeId].Contains(type.TypeIndex))
            {
                value = default;
                return false;
            }

            value = m_Archetypes[loc.ArchetypeId].Chunks[loc.ChunkIndex].Get<T>(loc.Row, type.TypeIndex);
            return true;
        }

        public T GetComponent<T>(SceneEntity entity) where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            SceneEntityLocation loc = GetLocation(entity);
            SceneComponentType type = SceneComponentType.Of<T>();
            if (type.IsTag)
                throw new InvalidOperationException("Tag components do not contain data.");
            return m_Archetypes[loc.ArchetypeId].Chunks[loc.ChunkIndex].Get<T>(loc.Row, type.TypeIndex);
        }

        public void SetComponent<T>(
            SceneEntity entity,
            in T value,
            SceneEntityChangeFlags journalFlags = SceneEntityChangeFlags.None,
            SceneDomainMask domainMask = SceneDomainMask.None)
            where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            SceneEntityLocation loc = GetLocation(entity);
            SceneComponentType type = SceneComponentType.Of<T>();
            if (type.IsTag)
                throw new InvalidOperationException("Tag components do not contain data.");

            SceneChunkStorage chunk = m_Archetypes[loc.ArchetypeId].Chunks[loc.ChunkIndex];
            chunk.Set(loc.Row, type.TypeIndex, in value);
            chunk.MarkChanged(type.TypeIndex, AdvanceChangeVersion());

            if (journalFlags != SceneEntityChangeFlags.None)
            {
                RolloverInterFrameJournalIfNeeded();
                m_ChangeJournal.Record(entity, m_EntityToUnityId[entity.Index], journalFlags, domainMask);
            }
        }

        public void AddComponent<T>(
            SceneEntity entity,
            in T value = default,
            SceneDomainMask domainMask = SceneDomainMask.None)
            where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            SceneComponentType type = SceneComponentType.Of<T>();
            SceneEntityLocation loc = GetLocation(entity);
            if (m_Archetypes[loc.ArchetypeId].Contains(type.TypeIndex))
                throw new InvalidOperationException($"Entity already contains {typeof(T).FullName}.");

            T localValue = value;
            MigrateEntity(entity, loc, type, add: true, type.IsTag ? null : &localValue, type.SizeInBytes, domainMask);
        }

        public void RemoveComponent<T>(
            SceneEntity entity,
            SceneDomainMask domainMask = SceneDomainMask.None)
            where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            SceneComponentType type = SceneComponentType.Of<T>();
            SceneEntityLocation loc = GetLocation(entity);
            if (!m_Archetypes[loc.ArchetypeId].Contains(type.TypeIndex))
                throw new InvalidOperationException($"Entity does not contain {typeof(T).FullName}.");

            MigrateEntity(entity, loc, type, add: false, null, 0, domainMask);
        }

        /// <summary>
        /// Migrates an entity directly to <paramref name="targetArchetype"/> in a single O(1) copy
        /// without creating intermediate archetypes (ideal for multi-component state transitions such
        /// as ActiveLocalLight &lt;-&gt; ActiveDirectionalLight &lt;-&gt; InactiveLight).
        /// </summary>
        public bool SetEntityArchetype(
            SceneEntity entity,
            SceneArchetype targetArchetype,
            SceneDomainMask domainMask = SceneDomainMask.None)
        {
            ThrowIfDisposed();
            EnsureMutationBarrier();
            SceneEntityLocation sourceLoc = GetLocation(entity);
            SceneArchetypeStorage destinationArchetype = GetStorage(targetArchetype);
            if (sourceLoc.ArchetypeId == destinationArchetype.Id)
                return false;

            MigrateEntityToArchetype(entity, sourceLoc, destinationArchetype, default, add: false, null, 0, domainMask);
            return true;
        }

        public SceneQuery CreateQuery()
        {
            ThrowIfDisposed();
            var query = new SceneQuery(this);
            m_OwnedQueries.Add(query);
            return query;
        }

        public SceneComponentTypeHandle<T> GetComponentTypeHandle<T>(bool isReadOnly)
            where T : unmanaged, ISceneComponentData
        {
            ThrowIfDisposed();
            if (SceneComponentType.Of<T>().IsTag)
                throw new InvalidOperationException("Tag components cannot be accessed as arrays.");
            return new SceneComponentTypeHandle<T>(isReadOnly);
        }

        public int GetArchetypeChunkPayloadBytes(SceneArchetype archetype, int chunkIndex = 0)
        {
            ThrowIfDisposed();
            SceneArchetypeStorage storage = GetStorage(archetype);
            if ((uint)chunkIndex >= (uint)storage.Chunks.Count)
                return 0;
            return storage.Chunks[chunkIndex].PayloadBytes;
        }

        public int GetArchetypeChunkCount(SceneArchetype archetype)
        {
            ThrowIfDisposed();
            return GetStorage(archetype).Chunks.Count;
        }

        public void CompleteAllTrackedJobs()
        {
            m_AllJobs.Complete();
            m_AllJobs = default;
            for (int i = 0; i < m_Dependencies.Length; i++)
            {
                m_Dependencies[i].Readers = default;
                m_Dependencies[i].Writer = default;
            }
        }

        public void Dispose()
        {
            if (m_Disposed)
                return;

            CompleteAllTrackedJobs();

            for (int i = 0; i < m_OwnedQueries.Count; i++)
                m_OwnedQueries[i].DisposeInternal();
            m_OwnedQueries.Clear();

            for (int i = 0; i < m_Archetypes.Count; i++)
                m_Archetypes[i].Dispose();
            m_Archetypes.Clear();
            m_ArchetypesByHash.Clear();
            m_TransitionCache.Clear();

            if (m_EntityLocations.IsCreated)
                m_EntityLocations.Dispose();
            if (m_FreeEntityIndices.IsCreated)
                m_FreeEntityIndices.Dispose();
            if (m_UnityIdToEntity.IsCreated)
                m_UnityIdToEntity.Dispose();
            if (m_EntityToUnityId.IsCreated)
                m_EntityToUnityId.Dispose();
            if (m_ArchetypeNativeHeaders.IsCreated)
                m_ArchetypeNativeHeaders.Dispose();

            m_ChangeJournal.Dispose();
            m_SceneDestroyScratch.Clear();
            m_AliveEntityCount = 0;
            m_InIngestionScope = false;
            m_Disposed = true;
        }

        internal void UnregisterQuery(SceneQuery query)
        {
            m_OwnedQueries.Remove(query);
        }

        internal int[] GetScratchReadTypesBuffer(int minLength)
        {
            if (m_ScratchReadTypes.Length < minLength)
                m_ScratchReadTypes = new int[Math.Max(minLength, m_ScratchReadTypes.Length * 2)];
            return m_ScratchReadTypes;
        }

        internal int[] GetScratchWriteTypesBuffer(int minLength)
        {
            if (m_ScratchWriteTypes.Length < minLength)
                m_ScratchWriteTypes = new int[Math.Max(minLength, m_ScratchWriteTypes.Length * 2)];
            return m_ScratchWriteTypes;
        }

        internal SceneArchetypeStorage GetStorage(SceneArchetype archetype)
        {
            if (archetype.WorldId != m_WorldId || archetype.Id < 0 || archetype.Id >= m_Archetypes.Count)
                throw new ArgumentException("Archetype does not belong to this SceneWorld.", nameof(archetype));
            return m_Archetypes[archetype.Id];
        }

        internal JobHandle ResolveJobDependency(
            ReadOnlySpan<int> readTypes,
            ReadOnlySpan<int> writeTypes,
            JobHandle explicitDependency)
        {
            JobHandle dependency = explicitDependency;
            for (int index = 0; index < readTypes.Length; index++)
            {
                int typeIndex = readTypes[index];
                if (Contains(writeTypes, typeIndex))
                    continue;
                if ((uint)typeIndex < (uint)m_Dependencies.Length)
                    dependency = JobHandle.CombineDependencies(dependency, m_Dependencies[typeIndex].Writer);
            }

            for (int index = 0; index < writeTypes.Length; index++)
            {
                int typeIndex = writeTypes[index];
                EnsureDependencyCapacity(typeIndex);
                ref ComponentDependency state = ref m_Dependencies[typeIndex];
                dependency = JobHandle.CombineDependencies(dependency, state.Writer);
                dependency = JobHandle.CombineDependencies(dependency, state.Readers);
            }

            return dependency;
        }

        internal void RegisterScheduledJob(
            JobHandle handle,
            ReadOnlySpan<int> readTypes,
            ReadOnlySpan<int> writeTypes)
        {
            for (int index = 0; index < readTypes.Length; index++)
            {
                int typeIndex = readTypes[index];
                if (Contains(writeTypes, typeIndex))
                    continue;
                EnsureDependencyCapacity(typeIndex);
                ref ComponentDependency state = ref m_Dependencies[typeIndex];
                state.Readers = JobHandle.CombineDependencies(state.Readers, handle);
            }

            for (int index = 0; index < writeTypes.Length; index++)
            {
                int typeIndex = writeTypes[index];
                EnsureDependencyCapacity(typeIndex);
                ref ComponentDependency state = ref m_Dependencies[typeIndex];
                state.Readers = default;
                state.Writer = handle;
            }

            m_AllJobs = JobHandle.CombineDependencies(m_AllJobs, handle);
        }

        internal uint ReserveWriteVersion() => AdvanceChangeVersion();

        internal SceneEntity CreateEntityByArchetypeIdNoSync(int archetypeId)
        {
            if ((uint)archetypeId >= (uint)m_Archetypes.Count)
                throw new ArgumentOutOfRangeException(nameof(archetypeId));
            return CreateEntityNoSync(m_Archetypes[archetypeId], EntityId.None, SceneDomainMask.None);
        }

        internal bool DestroyEntityNoSyncPublic(SceneEntity entity) =>
            DestroyEntityNoSync(entity, SceneDomainMask.None);

        internal void AddComponentRawNoSync(SceneEntity entity, int typeIndex, void* value, int sizeInBytes)
        {
            SceneEntityLocation loc = GetLocation(entity);
            SceneComponentType type = SceneComponentTypeRegistry.Get(typeIndex);
            if (m_Archetypes[loc.ArchetypeId].Contains(typeIndex))
                throw new InvalidOperationException($"Entity already contains {type}.");
            MigrateEntity(entity, loc, type, add: true, value, sizeInBytes, SceneDomainMask.None);
        }

        internal void SetComponentRawNoSync(SceneEntity entity, int typeIndex, void* value, int sizeInBytes)
        {
            SceneEntityLocation loc = GetLocation(entity);
            SceneChunkStorage chunk = m_Archetypes[loc.ArchetypeId].Chunks[loc.ChunkIndex];
            chunk.SetRaw(loc.Row, typeIndex, value, sizeInBytes);
            chunk.MarkChanged(typeIndex, AdvanceChangeVersion());
        }

        internal void RemoveComponentRawNoSync(SceneEntity entity, int typeIndex)
        {
            SceneEntityLocation loc = GetLocation(entity);
            SceneComponentType type = SceneComponentTypeRegistry.Get(typeIndex);
            if (!m_Archetypes[loc.ArchetypeId].Contains(typeIndex))
                throw new InvalidOperationException($"Entity does not contain {type}.");
            MigrateEntity(entity, loc, type, add: false, null, 0, SceneDomainMask.None);
        }

        private void EnsureMutationBarrier()
        {
            if (!m_InIngestionScope)
                CompleteAllTrackedJobs();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RolloverInterFrameJournalIfNeeded()
        {
            if (!m_InIngestionScope && m_JournalClearPendingOnNextIngestion)
            {
                m_ChangeJournal.Clear(SceneVersionUtility.Next(m_CurrentFrameNumber));
                m_JournalClearPendingOnNextIngestion = false;
            }
        }

        private SceneArchetypeStorage GetOrCreateArchetypeStorage(
            ReadOnlySpan<SceneComponentType> componentTypes,
            SceneChunkAllocationPolicy policy)
        {
            int count = CanonicalizeIntoScratch(componentTypes);
            ReadOnlySpan<SceneComponentType> canonicalSpan = m_CanonicalScratch.AsSpan(0, count);
            int hash = ComputeArchetypeHash(canonicalSpan);

            if (m_ArchetypesByHash.TryGetValue(hash, out List<SceneArchetypeStorage> bucket))
            {
                for (int i = 0; i < bucket.Count; i++)
                {
                    SceneArchetypeStorage candidate = bucket[i];
                    if (TypesMatch(candidate.Types, canonicalSpan))
                        return candidate;
                }
            }

            EnsureMutationBarrier();
            var finalTypes = new SceneComponentType[count];
            for (int i = 0; i < count; i++)
                finalTypes[i] = m_CanonicalScratch[i];

            var storage = new SceneArchetypeStorage(m_Archetypes.Count, finalTypes, policy);
            m_Archetypes.Add(storage);
            m_ArchetypeNativeHeaders.Add(storage.BuildNativeHeader());

            if (bucket == null)
            {
                bucket = new List<SceneArchetypeStorage>(2);
                m_ArchetypesByHash.Add(hash, bucket);
            }
            bucket.Add(storage);

            m_ArchetypeVersion++;
            AdvanceStructureVersion();
            return storage;
        }

        private SceneEntity CreateEntityNoSync(
            SceneArchetypeStorage archetype,
            EntityId unityEntityId,
            SceneDomainMask domainMask)
        {
            int entityIndex;
            int version;
            if (m_FreeEntityIndices.Length > 0)
            {
                int lastFree = m_FreeEntityIndices.Length - 1;
                entityIndex = m_FreeEntityIndices[lastFree];
                m_FreeEntityIndices.RemoveAt(lastFree);
                version = m_EntityLocations[entityIndex].Version;
            }
            else
            {
                entityIndex = m_EntityLocations.Length;
                version = 1;
                m_EntityLocations.Add(new SceneEntityLocation { Version = 1 });
                m_EntityToUnityId.Add(EntityId.None);
            }

            var entity = new SceneEntity(entityIndex, version);
            SceneChunkStorage chunk = archetype.GetOrCreateChunk(out int chunkIndex, out bool chunkListChanged);
            int row = chunk.Append(entity);
            archetype.SyncNativeChunkEntry(chunkIndex);
            if (chunkListChanged)
                m_ArchetypeNativeHeaders[archetype.Id] = archetype.BuildNativeHeader();

            m_EntityLocations[entityIndex] = new SceneEntityLocation
            {
                Version = version,
                ArchetypeId = archetype.Id,
                ChunkIndex = chunkIndex,
                Row = row,
                Alive = 1,
            };

            m_EntityToUnityId[entityIndex] = unityEntityId;
            if (!unityEntityId.Equals(EntityId.None))
                m_UnityIdToEntity[unityEntityId] = entity;

            m_AliveEntityCount++;
            chunk.MarkAllChanged(AdvanceChangeVersion());
            AdvanceStructureVersion();

            if (m_InIngestionScope || domainMask != SceneDomainMask.None)
            {
                RolloverInterFrameJournalIfNeeded();
                m_ChangeJournal.Record(entity, unityEntityId, SceneEntityChangeFlags.Added, domainMask);
            }

            return entity;
        }

        private bool DestroyEntityNoSync(SceneEntity entity, SceneDomainMask domainMask)
        {
            if (!TryGetLocation(entity, out SceneEntityLocation loc))
                return false;

            EntityId unityId = m_EntityToUnityId[entity.Index];
            if (!unityId.Equals(EntityId.None))
            {
                if (m_UnityIdToEntity.TryGetValue(unityId, out SceneEntity mapped) && mapped == entity)
                    m_UnityIdToEntity.Remove(unityId);
                m_EntityToUnityId[entity.Index] = EntityId.None;
            }

            RemoveFromChunk(loc);

            m_EntityLocations[entity.Index] = new SceneEntityLocation
            {
                Version = NextEntityVersion(loc.Version),
                ArchetypeId = -1,
                ChunkIndex = -1,
                Row = -1,
                Alive = 0,
            };
            m_FreeEntityIndices.Add(entity.Index);
            m_AliveEntityCount = Math.Max(0, m_AliveEntityCount - 1);
            AdvanceStructureVersion();

            if (m_InIngestionScope || domainMask != SceneDomainMask.None)
            {
                RolloverInterFrameJournalIfNeeded();
                m_ChangeJournal.Record(entity, unityId, SceneEntityChangeFlags.Destroyed, domainMask);
            }

            return true;
        }

        private void MigrateEntity(
            SceneEntity entity,
            SceneEntityLocation sourceLoc,
            SceneComponentType changedType,
            bool add,
            void* addedValue,
            int addedValueSize,
            SceneDomainMask domainMask)
        {
            SceneArchetypeStorage sourceArchetype = m_Archetypes[sourceLoc.ArchetypeId];
            SceneArchetypeStorage destinationArchetype = GetOrCreateMigratedArchetype(sourceArchetype, changedType, add);
            MigrateEntityToArchetype(entity, sourceLoc, destinationArchetype, changedType, add, addedValue, addedValueSize, domainMask);
        }

        private void MigrateEntityToArchetype(
            SceneEntity entity,
            SceneEntityLocation sourceLoc,
            SceneArchetypeStorage destinationArchetype,
            SceneComponentType changedType,
            bool add,
            void* addedValue,
            int addedValueSize,
            SceneDomainMask domainMask)
        {
            SceneArchetypeStorage sourceArchetype = m_Archetypes[sourceLoc.ArchetypeId];
            SceneChunkStorage sourceChunk = sourceArchetype.Chunks[sourceLoc.ChunkIndex];
            int sourceRow = sourceLoc.Row;

            SceneChunkStorage destinationChunk = destinationArchetype.GetOrCreateChunk(
                out int destChunkIndex,
                out bool destChunkListChanged);
            int destinationRow = destinationChunk.Append(entity);
            sourceChunk.CopyCommonComponentsTo(sourceRow, destinationChunk, destinationRow);
            if (add && !changedType.IsTag)
                destinationChunk.SetRaw(destinationRow, changedType.TypeIndex, addedValue, addedValueSize);

            destinationArchetype.SyncNativeChunkEntry(destChunkIndex);
            if (destChunkListChanged)
                m_ArchetypeNativeHeaders[destinationArchetype.Id] = destinationArchetype.BuildNativeHeader();

            m_EntityLocations[entity.Index] = new SceneEntityLocation
            {
                Version = sourceLoc.Version,
                ArchetypeId = destinationArchetype.Id,
                ChunkIndex = destChunkIndex,
                Row = destinationRow,
                Alive = 1,
            };

            SceneEntity moved = sourceChunk.RemoveAtSwapBack(sourceRow);
            if (moved.IsValid)
            {
                SceneEntityLocation movedLoc = m_EntityLocations[moved.Index];
                movedLoc.Row = sourceRow;
                m_EntityLocations[moved.Index] = movedLoc;
            }

            uint version = AdvanceChangeVersion();
            sourceChunk.MarkAllChanged(version);
            destinationChunk.MarkAllChanged(version);

            sourceArchetype.SyncNativeChunkEntry(sourceLoc.ChunkIndex);
            if (sourceArchetype.TrimTrailingEmptyChunks())
                m_ArchetypeNativeHeaders[sourceArchetype.Id] = sourceArchetype.BuildNativeHeader();

            AdvanceStructureVersion();

            if (m_InIngestionScope || domainMask != SceneDomainMask.None)
            {
                RolloverInterFrameJournalIfNeeded();
                m_ChangeJournal.Record(
                    entity,
                    m_EntityToUnityId[entity.Index],
                    SceneEntityChangeFlags.ArchetypeChanged,
                    domainMask);
            }
        }

        private SceneArchetypeStorage GetOrCreateMigratedArchetype(
            SceneArchetypeStorage source,
            SceneComponentType changedType,
            bool add)
        {
            var key = new ArchetypeTransitionKey(source.Id, changedType.TypeIndex, add);
            if (m_TransitionCache.TryGetValue(key, out SceneArchetypeStorage cached))
                return cached;

            int srcLen = source.Types.Length;
            int targetLen = add ? srcLen + 1 : srcLen - 1;
            Span<SceneComponentType> migrated = targetLen <= 32
                ? stackalloc SceneComponentType[targetLen]
                : new SceneComponentType[targetLen];

            int write = 0;
            for (int i = 0; i < srcLen; i++)
            {
                if (!add && source.Types[i].TypeIndex == changedType.TypeIndex)
                    continue;
                migrated[write++] = source.Types[i];
            }

            if (add)
                migrated[write] = changedType;

            SceneArchetypeStorage destination = GetOrCreateArchetypeStorage(migrated, source.AllocationPolicy);
            m_TransitionCache.Add(key, destination);

            // Also seed the reverse transition edge immediately so toggling ActiveTag/StaticTag back
            // and forth is always O(1) with 0 B GC.
            var reverseKey = new ArchetypeTransitionKey(destination.Id, changedType.TypeIndex, !add);
            if (!m_TransitionCache.ContainsKey(reverseKey))
                m_TransitionCache.Add(reverseKey, source);

            return destination;
        }

        private void RemoveFromChunk(SceneEntityLocation loc)
        {
            SceneArchetypeStorage archetype = m_Archetypes[loc.ArchetypeId];
            SceneChunkStorage chunk = archetype.Chunks[loc.ChunkIndex];
            SceneEntity moved = chunk.RemoveAtSwapBack(loc.Row);
            if (moved.IsValid)
            {
                SceneEntityLocation movedLoc = m_EntityLocations[moved.Index];
                movedLoc.Row = loc.Row;
                m_EntityLocations[moved.Index] = movedLoc;
            }

            chunk.MarkAllChanged(AdvanceChangeVersion());
            archetype.SyncNativeChunkEntry(loc.ChunkIndex);
            if (archetype.TrimTrailingEmptyChunks())
                m_ArchetypeNativeHeaders[archetype.Id] = archetype.BuildNativeHeader();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private SceneEntityLocation GetLocation(SceneEntity entity)
        {
            if (!TryGetLocation(entity, out SceneEntityLocation loc))
                throw new InvalidOperationException($"{entity} is stale or does not exist in this SceneWorld.");
            return loc;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryGetLocation(SceneEntity entity, out SceneEntityLocation loc)
        {
            if ((uint)entity.Index >= (uint)m_EntityLocations.Length)
            {
                loc = default;
                return false;
            }

            loc = m_EntityLocations[entity.Index];
            return loc.Alive != 0 && loc.Version == entity.Version;
        }

        private void EnsureDependencyCapacity(int typeIndex)
        {
            if (typeIndex < m_Dependencies.Length)
                return;

            int newSize = Math.Max(typeIndex + 1, m_Dependencies.Length * 2);
            Array.Resize(ref m_Dependencies, newSize);
        }

        private int CanonicalizeIntoScratch(ReadOnlySpan<SceneComponentType> source)
        {
            int len = source.Length;
            if (len == 0)
                return 0;

            if (m_CanonicalScratch.Length < len)
                m_CanonicalScratch = new SceneComponentType[Math.Max(len, m_CanonicalScratch.Length * 2)];

            for (int i = 0; i < len; i++)
            {
                if (source[i].TypeIndex <= 0)
                    throw new ArgumentException("Component type is not registered.");
                m_CanonicalScratch[i] = source[i];
            }

            // Insertion sort over small component counts (typically <= 12): 0 allocations, fastest for small N.
            for (int i = 1; i < len; i++)
            {
                SceneComponentType current = m_CanonicalScratch[i];
                int j = i - 1;
                while (j >= 0 && m_CanonicalScratch[j].TypeIndex > current.TypeIndex)
                {
                    m_CanonicalScratch[j + 1] = m_CanonicalScratch[j];
                    j--;
                }
                m_CanonicalScratch[j + 1] = current;
            }

            int uniqueCount = 0;
            for (int i = 0; i < len; i++)
            {
                if (uniqueCount > 0 && m_CanonicalScratch[i].TypeIndex == m_CanonicalScratch[uniqueCount - 1].TypeIndex)
                    continue;
                m_CanonicalScratch[uniqueCount++] = m_CanonicalScratch[i];
            }

            return uniqueCount;
        }

        private static bool TypesMatch(SceneComponentType[] existing, ReadOnlySpan<SceneComponentType> canonical)
        {
            if (existing.Length != canonical.Length)
                return false;

            for (int i = 0; i < existing.Length; i++)
            {
                if (existing[i].TypeIndex != canonical[i].TypeIndex)
                    return false;
            }

            return true;
        }

        private uint AdvanceChangeVersion()
        {
            m_ChangeVersion = SceneVersionUtility.Next(m_ChangeVersion);
            return m_ChangeVersion;
        }

        private void AdvanceStructureVersion()
        {
            m_StructureVersion = SceneVersionUtility.Next(m_StructureVersion);
        }

        private void ThrowIfDisposed()
        {
            if (m_Disposed)
                throw new ObjectDisposedException(nameof(SceneWorld));
        }

        private static int NextEntityVersion(int version)
        {
            version++;
            return version <= 0 ? 1 : version;
        }

        private static bool Contains(ReadOnlySpan<int> values, int value)
        {
            for (int index = 0; index < values.Length; index++)
            {
                if (values[index] == value)
                    return true;
            }

            return false;
        }
    }
}
