using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace VividRP.Runtime.SceneECS
{
    internal unsafe struct SceneReadOnlyArray<T> where T : unmanaged
    {
        [NativeDisableUnsafePtrRestriction]
        private readonly T* m_Data;

        public readonly int Length;

        internal SceneReadOnlyArray(void* data, int length)
        {
            m_Data = (T*)data;
            Length = length;
        }

        public T this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                CheckIndex(index);
                return m_Data[index];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* GetUnsafeReadOnlyPtr() => m_Data;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CheckIndex(int index)
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            if ((uint)index >= (uint)Length)
                throw new IndexOutOfRangeException();
#endif
        }
    }

    internal unsafe struct SceneComponentArray<T> where T : unmanaged, ISceneComponentData
    {
        [NativeDisableUnsafePtrRestriction]
        private readonly T* m_Data;
        private readonly byte m_IsReadOnlyByte;

        public readonly int Length;

        internal SceneComponentArray(void* data, int length, bool isReadOnly)
        {
            m_Data = (T*)data;
            Length = length;
            m_IsReadOnlyByte = isReadOnly ? (byte)1 : (byte)0;
        }

        public T this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                CheckIndex(index);
                return m_Data[index];
            }
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set
            {
                CheckIndex(index);
#if ENABLE_UNITY_COLLECTIONS_CHECKS
                if (m_IsReadOnlyByte != 0)
                    throw new InvalidOperationException("Cannot write through a read-only SceneComponentTypeHandle.");
#endif
                m_Data[index] = value;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* GetUnsafePtr()
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            if (m_IsReadOnlyByte != 0)
                throw new InvalidOperationException("Cannot get writable pointer from a read-only SceneComponentTypeHandle.");
#endif
            return m_Data;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T* GetUnsafeReadOnlyPtr() => m_Data;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CheckIndex(int index)
        {
#if ENABLE_UNITY_COLLECTIONS_CHECKS
            if ((uint)index >= (uint)Length)
                throw new IndexOutOfRangeException();
#endif
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneChunkColumnDescriptor
    {
        public int TypeIndex;
        public int Offset;
        public int SizeInBytes;
    }

    /// <summary>
    /// Burst-blittable handle to one contiguous archetype chunk. Exposes zero-copy component arrays
    /// and unmanaged per-column change versions directly inside Burst jobs.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe readonly struct SceneChunk
    {
        [NativeDisableUnsafePtrRestriction]
        private readonly byte* m_Buffer;
        [NativeDisableUnsafePtrRestriction]
        private readonly SceneChunkColumnDescriptor* m_Columns;
        [NativeDisableUnsafePtrRestriction]
        private readonly uint* m_ComponentVersions;
        private readonly int m_ComponentCount;

        public readonly int Count;
        public readonly int Capacity;
        public readonly int ArchetypeId;
        public readonly int ChunkIndex;

        internal SceneChunk(
            void* buffer,
            SceneChunkColumnDescriptor* columns,
            uint* componentVersions,
            int componentCount,
            int count,
            int capacity,
            int archetypeId,
            int chunkIndex)
        {
            m_Buffer = (byte*)buffer;
            m_Columns = columns;
            m_ComponentVersions = componentVersions;
            m_ComponentCount = componentCount;
            Count = count;
            Capacity = capacity;
            ArchetypeId = archetypeId;
            ChunkIndex = chunkIndex;
        }

        public SceneReadOnlyArray<SceneEntity> Entities => new(m_Buffer, Count);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SceneComponentArray<T> GetComponentArray<T>(ref SceneComponentTypeHandle<T> handle)
            where T : unmanaged, ISceneComponentData
        {
            int columnIndex = FindColumnIndex(handle.TypeIndex);
            if (columnIndex >= 0)
            {
                SceneChunkColumnDescriptor descriptor = m_Columns[columnIndex];
                if (descriptor.Offset < 0)
                    throw new InvalidOperationException("Tag components do not expose component arrays.");
                return new SceneComponentArray<T>(m_Buffer + descriptor.Offset, Count, handle.IsReadOnly);
            }

            throw new InvalidOperationException("Chunk does not contain the requested component.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasComponent<T>(ref SceneComponentTypeHandle<T> handle)
            where T : unmanaged, ISceneComponentData
        {
            return FindColumnIndex(handle.TypeIndex) >= 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetVersion<T>(ref SceneComponentTypeHandle<T> handle)
            where T : unmanaged, ISceneComponentData
        {
            int columnIndex = FindColumnIndex(handle.TypeIndex);
            return columnIndex >= 0 ? m_ComponentVersions[columnIndex] : 0u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool DidChange<T>(ref SceneComponentTypeHandle<T> handle, uint requiredVersion)
            where T : unmanaged, ISceneComponentData
        {
            return SceneVersionUtility.DidChange(GetVersion(ref handle), requiredVersion);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal byte* GetBufferUnsafePtr() => m_Buffer;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal SceneChunkColumnDescriptor* GetColumnsUnsafePtr() => m_Columns;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal uint* GetVersionsUnsafePtr() => m_ComponentVersions;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal int FindColumnIndex(int typeIndex)
        {
            int low = 0;
            int high = m_ComponentCount - 1;
            while (low <= high)
            {
                int mid = (low + high) >> 1;
                int value = m_Columns[mid].TypeIndex;
                if (value == typeIndex)
                    return mid;
                if (value < typeIndex)
                    low = mid + 1;
                else
                    high = mid - 1;
            }

            return -1;
        }
    }

    /// <summary>
    /// Unmanaged archetype header consumed by Burst fast paths (e.g. SceneTransformFastPath) for
    /// O(1) direct chunk & pre-resolved column access without binary search or managed indirection.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SceneArchetypeNativeHeader
    {
        [NativeDisableUnsafePtrRestriction]
        public SceneChunk* Chunks;
        public int ChunkCount;
        public int ArchetypeId;
        public int WorldTransformColumnIndex;
        public int PrevWorldTransformColumnIndex;
        public int LocalBoundsColumnIndex;
        public int WorldBoundsColumnIndex;
        public int PrevWorldBoundsColumnIndex;
        public int ObjectMetaColumnIndex;
    }

    internal unsafe sealed class SceneChunkStorage : IDisposable
    {
        internal const int Tier0PayloadBytes = 1 * 1024;
        internal const int Tier1PayloadBytes = 4 * 1024;
        internal const int Tier2PayloadBytes = 16 * 1024;
        internal const int TierCount = 3;

        private readonly SceneArchetypeStorage m_Archetype;
        private readonly int m_ChunkIndex;
        private int m_TierIndex;
        private int m_Capacity;
        private int m_PayloadBytes;
        private byte* m_Buffer;
        private uint* m_ComponentVersions;

        public int Count { get; private set; }
        public int Capacity => m_Capacity;
        public int TierIndex => m_TierIndex;
        public int PayloadBytes => m_PayloadBytes;
        public int ChunkIndex => m_ChunkIndex;

        public SceneChunkStorage(SceneArchetypeStorage archetype, int chunkIndex, int tierIndex)
        {
            m_Archetype = archetype;
            m_ChunkIndex = chunkIndex;
            m_TierIndex = tierIndex;

            ref readonly SceneArchetypeStorage.TierLayout layout = ref archetype.GetOrCreateTierLayout(tierIndex);
            m_Capacity = layout.Capacity;
            m_PayloadBytes = layout.PayloadBytes;

            m_Buffer = (byte*)UnsafeUtility.Malloc(m_PayloadBytes, 16, Allocator.Persistent);
            UnsafeUtility.MemClear(m_Buffer, m_PayloadBytes);

            int versionCount = Math.Max(1, archetype.Types.Length);
            int versionBytes = versionCount * sizeof(uint);
            m_ComponentVersions = (uint*)UnsafeUtility.Malloc(versionBytes, UnsafeUtility.AlignOf<uint>(), Allocator.Persistent);
            UnsafeUtility.MemClear(m_ComponentVersions, versionBytes);
        }

        public SceneChunk AsChunk()
        {
            ref readonly SceneArchetypeStorage.TierLayout layout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            return new SceneChunk(
                m_Buffer,
                layout.ColumnDescriptorsPtr,
                m_ComponentVersions,
                m_Archetype.Types.Length,
                Count,
                m_Capacity,
                m_Archetype.Id,
                m_ChunkIndex);
        }

        /// <summary>
        /// Promotes this chunk in-place to a larger adaptive payload tier (1 KiB -> 4 KiB -> 16 KiB).
        /// Preserves every entity's ChunkIndex and Row identically so SceneEntityLocation needs no patching.
        /// </summary>
        public void PromoteToTier(int targetTierIndex)
        {
            if (targetTierIndex <= m_TierIndex || targetTierIndex >= TierCount)
                return;

            ref readonly SceneArchetypeStorage.TierLayout oldLayout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            ref readonly SceneArchetypeStorage.TierLayout newLayout = ref m_Archetype.GetOrCreateTierLayout(targetTierIndex);
            byte* newBuffer = (byte*)UnsafeUtility.Malloc(newLayout.PayloadBytes, 16, Allocator.Persistent);
            UnsafeUtility.MemClear(newBuffer, newLayout.PayloadBytes);

            if (Count > 0)
            {
                UnsafeUtility.MemCpy(newBuffer, m_Buffer, Count * UnsafeUtility.SizeOf<SceneEntity>());
                for (int i = 0; i < m_Archetype.Types.Length; i++)
                {
                    ref readonly SceneChunkColumnDescriptor oldDesc = ref oldLayout.Descriptors[i];
                    if (oldDesc.Offset < 0)
                        continue;

                    ref readonly SceneChunkColumnDescriptor newDesc = ref newLayout.Descriptors[i];
                    UnsafeUtility.MemCpy(
                        newBuffer + newDesc.Offset,
                        m_Buffer + oldDesc.Offset,
                        Count * oldDesc.SizeInBytes);
                }
            }

            UnsafeUtility.Free(m_Buffer, Allocator.Persistent);
            m_Buffer = newBuffer;
            m_TierIndex = targetTierIndex;
            m_Capacity = newLayout.Capacity;
            m_PayloadBytes = newLayout.PayloadBytes;
        }

        public SceneEntity GetEntity(int row)
        {
            CheckRow(row);
            return UnsafeUtility.ReadArrayElement<SceneEntity>(m_Buffer, row);
        }

        public int Append(SceneEntity entity)
        {
            if (Count >= m_Capacity)
                throw new InvalidOperationException("Scene chunk is full.");

            int row = Count++;
            UnsafeUtility.WriteArrayElement(m_Buffer, row, entity);

            ref readonly SceneArchetypeStorage.TierLayout layout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            for (int index = 0; index < m_Archetype.Types.Length; index++)
            {
                ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[index];
                if (descriptor.Offset >= 0)
                    UnsafeUtility.MemClear(m_Buffer + descriptor.Offset + row * descriptor.SizeInBytes, descriptor.SizeInBytes);
            }

            return row;
        }

        public SceneEntity RemoveAtSwapBack(int row)
        {
            CheckRow(row);
            int last = Count - 1;
            SceneEntity moved = SceneEntity.Invalid;
            ref readonly SceneArchetypeStorage.TierLayout layout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);

            if (row != last)
            {
                moved = UnsafeUtility.ReadArrayElement<SceneEntity>(m_Buffer, last);
                UnsafeUtility.WriteArrayElement(m_Buffer, row, moved);
                for (int index = 0; index < m_Archetype.Types.Length; index++)
                {
                    ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[index];
                    if (descriptor.Offset < 0)
                        continue;
                    byte* column = m_Buffer + descriptor.Offset;
                    UnsafeUtility.MemCpy(
                        column + row * descriptor.SizeInBytes,
                        column + last * descriptor.SizeInBytes,
                        descriptor.SizeInBytes);
                }
            }

            UnsafeUtility.MemClear(m_Buffer + last * UnsafeUtility.SizeOf<SceneEntity>(), UnsafeUtility.SizeOf<SceneEntity>());
            for (int index = 0; index < m_Archetype.Types.Length; index++)
            {
                ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[index];
                if (descriptor.Offset >= 0)
                    UnsafeUtility.MemClear(m_Buffer + descriptor.Offset + last * descriptor.SizeInBytes, descriptor.SizeInBytes);
            }

            Count--;
            return moved;
        }

        public T Get<T>(int row, int typeIndex) where T : unmanaged, ISceneComponentData
        {
            CheckRow(row);
            int column = m_Archetype.FindTypeIndex(typeIndex);
            ref readonly SceneArchetypeStorage.TierLayout layout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            ValidateDataColumn<T>(column, in layout);
            ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[column];
            return UnsafeUtility.ReadArrayElement<T>(m_Buffer + descriptor.Offset, row);
        }

        public void Set<T>(int row, int typeIndex, in T value) where T : unmanaged, ISceneComponentData
        {
            CheckRow(row);
            int column = m_Archetype.FindTypeIndex(typeIndex);
            ref readonly SceneArchetypeStorage.TierLayout layout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            ValidateDataColumn<T>(column, in layout);
            ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[column];
            UnsafeUtility.WriteArrayElement(m_Buffer + descriptor.Offset, row, value);
        }

        public void SetRaw(int row, int typeIndex, void* source, int sizeInBytes)
        {
            CheckRow(row);
            int column = m_Archetype.FindTypeIndex(typeIndex);
            if (column < 0)
                throw new InvalidOperationException($"Archetype does not contain {SceneComponentTypeRegistry.GetName(typeIndex)}.");
            ref readonly SceneArchetypeStorage.TierLayout layout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[column];
            if (descriptor.Offset < 0 || descriptor.SizeInBytes != sizeInBytes)
                throw new InvalidOperationException("Component payload does not match the registered component layout.");
            UnsafeUtility.MemCpy(m_Buffer + descriptor.Offset + row * sizeInBytes, source, sizeInBytes);
        }

        public void CopyCommonComponentsTo(int sourceRow, SceneChunkStorage destination, int destinationRow)
        {
            ref readonly SceneArchetypeStorage.TierLayout sourceLayout = ref m_Archetype.GetOrCreateTierLayout(m_TierIndex);
            ref readonly SceneArchetypeStorage.TierLayout destinationLayout = ref destination.m_Archetype.GetOrCreateTierLayout(destination.m_TierIndex);

            for (int destIdx = 0; destIdx < destination.m_Archetype.Types.Length; destIdx++)
            {
                ref readonly SceneChunkColumnDescriptor destDesc = ref destinationLayout.Descriptors[destIdx];
                if (destDesc.Offset < 0)
                    continue;
                int sourceIdx = m_Archetype.FindTypeIndex(destDesc.TypeIndex);
                if (sourceIdx < 0)
                    continue;
                ref readonly SceneChunkColumnDescriptor srcDesc = ref sourceLayout.Descriptors[sourceIdx];
                UnsafeUtility.MemCpy(
                    destination.m_Buffer + destDesc.Offset + destinationRow * destDesc.SizeInBytes,
                    m_Buffer + srcDesc.Offset + sourceRow * srcDesc.SizeInBytes,
                    destDesc.SizeInBytes);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint GetVersion(int typeIndex)
        {
            int index = m_Archetype.FindTypeIndex(typeIndex);
            return index >= 0 ? m_ComponentVersions[index] : 0u;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void MarkChanged(int typeIndex, uint version)
        {
            int index = m_Archetype.FindTypeIndex(typeIndex);
            if (index >= 0)
                m_ComponentVersions[index] = version;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void MarkAllChanged(uint version)
        {
            int count = m_Archetype.Types.Length;
            for (int index = 0; index < count; index++)
                m_ComponentVersions[index] = version;
        }

        public void Dispose()
        {
            if (m_Buffer != null)
            {
                UnsafeUtility.Free(m_Buffer, Allocator.Persistent);
                m_Buffer = null;
            }

            if (m_ComponentVersions != null)
            {
                UnsafeUtility.Free(m_ComponentVersions, Allocator.Persistent);
                m_ComponentVersions = null;
            }

            Count = 0;
        }

        private void ValidateDataColumn<T>(int column, in SceneArchetypeStorage.TierLayout layout) where T : unmanaged
        {
            if (column < 0)
                throw new InvalidOperationException($"Archetype does not contain {typeof(T).FullName}.");
            ref readonly SceneChunkColumnDescriptor descriptor = ref layout.Descriptors[column];
            if (descriptor.Offset < 0 || descriptor.SizeInBytes != UnsafeUtility.SizeOf<T>())
                throw new InvalidOperationException($"{typeof(T).FullName} is a tag or has an incompatible layout.");
        }

        private void CheckRow(int row)
        {
            if ((uint)row >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(row));
        }
    }

    internal unsafe sealed class SceneArchetypeStorage : IDisposable
    {
        internal struct TierLayout
        {
            public bool Initialized;
            public int PayloadBytes;
            public int Capacity;
            public SceneChunkColumnDescriptor[] Descriptors;
            public SceneChunkColumnDescriptor* ColumnDescriptorsPtr;
        }

        private readonly TierLayout[] m_Tiers = new TierLayout[SceneChunkStorage.TierCount];
        private readonly int m_MinSupportedTier;
        private NativeList<SceneChunk> m_NativeChunks;

        public readonly int Id;
        public readonly SceneComponentType[] Types;
        public readonly SceneChunkAllocationPolicy AllocationPolicy;
        public readonly List<SceneChunkStorage> Chunks = new(4);

        // Pre-resolved common component column indices for O(1) Burst fast-path lookup.
        public readonly int WorldTransformColumnIndex;
        public readonly int PrevWorldTransformColumnIndex;
        public readonly int LocalBoundsColumnIndex;
        public readonly int WorldBoundsColumnIndex;
        public readonly int PrevWorldBoundsColumnIndex;
        public readonly int ObjectMetaColumnIndex;

        public SceneArchetypeStorage(
            int id,
            SceneComponentType[] types,
            SceneChunkAllocationPolicy allocationPolicy = SceneChunkAllocationPolicy.Adaptive)
        {
            Id = id;
            Types = types;
            AllocationPolicy = allocationPolicy;
            m_MinSupportedTier = ResolveMinimumTier(types, allocationPolicy);
            m_NativeChunks = new NativeList<SceneChunk>(4, Allocator.Persistent);

            // Eagerly build the initial tier layout so first chunk allocation is immediate.
            GetOrCreateTierLayout(m_MinSupportedTier);

            WorldTransformColumnIndex = FindTypeIndex(SceneComponentType.Of<SceneWorldTransform>().TypeIndex);
            PrevWorldTransformColumnIndex = FindTypeIndex(SceneComponentType.Of<ScenePreviousWorldTransform>().TypeIndex);
            LocalBoundsColumnIndex = FindTypeIndex(SceneComponentType.Of<SceneLocalBounds>().TypeIndex);
            WorldBoundsColumnIndex = FindTypeIndex(SceneComponentType.Of<SceneWorldBounds>().TypeIndex);
            PrevWorldBoundsColumnIndex = FindTypeIndex(SceneComponentType.Of<ScenePreviousWorldBounds>().TypeIndex);
            ObjectMetaColumnIndex = FindTypeIndex(SceneComponentType.Of<SceneObjectMeta>().TypeIndex);
        }

        public int StandardChunkCapacity => GetOrCreateTierLayout(SceneChunkStorage.TierCount - 1).Capacity;

        public SceneArchetypeNativeHeader BuildNativeHeader()
        {
            return new SceneArchetypeNativeHeader
            {
                Chunks = m_NativeChunks.IsCreated && m_NativeChunks.Length > 0
                    ? (SceneChunk*)m_NativeChunks.GetUnsafePtr()
                    : null,
                ChunkCount = m_NativeChunks.IsCreated ? m_NativeChunks.Length : 0,
                ArchetypeId = Id,
                WorldTransformColumnIndex = WorldTransformColumnIndex,
                PrevWorldTransformColumnIndex = PrevWorldTransformColumnIndex,
                LocalBoundsColumnIndex = LocalBoundsColumnIndex,
                WorldBoundsColumnIndex = WorldBoundsColumnIndex,
                PrevWorldBoundsColumnIndex = PrevWorldBoundsColumnIndex,
                ObjectMetaColumnIndex = ObjectMetaColumnIndex,
            };
        }

        public ref readonly TierLayout GetOrCreateTierLayout(int tierIndex)
        {
            ref TierLayout layout = ref m_Tiers[tierIndex];
            if (layout.Initialized)
                return ref layout;

            int payloadBytes = GetTierPayloadBytes(tierIndex);
            int capacity = CalculateCapacity(Types, payloadBytes);
            SceneChunkColumnDescriptor[] descriptors = BuildDescriptors(Types, capacity);
            var nativePtr = (SceneChunkColumnDescriptor*)UnsafeUtility.Malloc(
                Math.Max(1, descriptors.Length) * UnsafeUtility.SizeOf<SceneChunkColumnDescriptor>(),
                UnsafeUtility.AlignOf<SceneChunkColumnDescriptor>(),
                Allocator.Persistent);
            for (int index = 0; index < descriptors.Length; index++)
                nativePtr[index] = descriptors[index];

            layout = new TierLayout
            {
                Initialized = true,
                PayloadBytes = payloadBytes,
                Capacity = capacity,
                Descriptors = descriptors,
                ColumnDescriptorsPtr = nativePtr,
            };
            return ref layout;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(int typeIndex) => FindTypeIndex(typeIndex) >= 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int FindTypeIndex(int typeIndex)
        {
            int low = 0;
            int high = Types.Length - 1;
            while (low <= high)
            {
                int middle = (low + high) >> 1;
                int value = Types[middle].TypeIndex;
                if (value == typeIndex)
                    return middle;
                if (value < typeIndex)
                    low = middle + 1;
                else
                    high = middle - 1;
            }

            return -1;
        }

        public SceneChunkStorage GetOrCreateChunk(out int chunkIndex, out bool chunkListChanged)
        {
            chunkListChanged = false;
            for (int index = 0; index < Chunks.Count; index++)
            {
                if (Chunks[index].Count < Chunks[index].Capacity)
                {
                    chunkIndex = index;
                    return Chunks[index];
                }
            }

            // Adaptive in-place promotion for the single initial chunk (1 KiB -> 4 KiB -> 16 KiB)
            // keeps small archetypes contiguous in one chunk with zero Row/ChunkIndex migration.
            if (Chunks.Count == 1 && Chunks[0].TierIndex < SceneChunkStorage.TierCount - 1)
            {
                Chunks[0].PromoteToTier(Chunks[0].TierIndex + 1);
                m_NativeChunks[0] = Chunks[0].AsChunk();
                chunkListChanged = true;
                chunkIndex = 0;
                return Chunks[0];
            }

            int newTier = Chunks.Count == 0 ? m_MinSupportedTier : SceneChunkStorage.TierCount - 1;
            chunkIndex = Chunks.Count;
            var chunk = new SceneChunkStorage(this, chunkIndex, newTier);
            Chunks.Add(chunk);
            m_NativeChunks.Add(chunk.AsChunk());
            chunkListChanged = true;
            return chunk;
        }

        public void SyncNativeChunkEntry(int chunkIndex)
        {
            if ((uint)chunkIndex < (uint)m_NativeChunks.Length)
                m_NativeChunks[chunkIndex] = Chunks[chunkIndex].AsChunk();
        }

        /// <summary>
        /// Releases trailing empty chunks when more than one chunk exists. Keeps non-trailing chunk
        /// indices stable so EntityLocation.ChunkIndex never invalidates during removals.
        /// </summary>
        public bool TrimTrailingEmptyChunks()
        {
            bool changed = false;
            while (Chunks.Count > 1 && Chunks[Chunks.Count - 1].Count == 0)
            {
                int last = Chunks.Count - 1;
                Chunks[last].Dispose();
                Chunks.RemoveAt(last);
                m_NativeChunks.RemoveAt(last);
                changed = true;
            }

            return changed;
        }

        public void Dispose()
        {
            for (int i = 0; i < Chunks.Count; i++)
                Chunks[i].Dispose();
            Chunks.Clear();

            if (m_NativeChunks.IsCreated)
            {
                m_NativeChunks.Dispose();
                m_NativeChunks = default;
            }

            for (int tier = 0; tier < m_Tiers.Length; tier++)
            {
                if (m_Tiers[tier].ColumnDescriptorsPtr != null)
                {
                    UnsafeUtility.Free(m_Tiers[tier].ColumnDescriptorsPtr, Allocator.Persistent);
                    m_Tiers[tier].ColumnDescriptorsPtr = null;
                }

                m_Tiers[tier].Initialized = false;
            }
        }

        private static int GetTierPayloadBytes(int tierIndex)
        {
            return tierIndex switch
            {
                0 => SceneChunkStorage.Tier0PayloadBytes,
                1 => SceneChunkStorage.Tier1PayloadBytes,
                _ => SceneChunkStorage.Tier2PayloadBytes,
            };
        }

        private static int ResolveMinimumTier(SceneComponentType[] types, SceneChunkAllocationPolicy policy)
        {
            if (policy == SceneChunkAllocationPolicy.Standard16KiB)
                return SceneChunkStorage.TierCount - 1;

            int bytesPerEntity = UnsafeUtility.SizeOf<SceneEntity>();
            for (int i = 0; i < types.Length; i++)
                bytesPerEntity += types[i].SizeInBytes;

            // Choose the smallest tier that can comfortably fit at least 4 entities (including alignment).
            for (int tier = 0; tier < SceneChunkStorage.TierCount - 1; tier++)
            {
                int payload = GetTierPayloadBytes(tier);
                if (bytesPerEntity * 4 <= payload && CalculateCapacityOrZero(types, payload) >= 4)
                    return tier;
            }

            return SceneChunkStorage.TierCount - 1;
        }

        private static int CalculateCapacity(SceneComponentType[] types, int payloadBytes)
        {
            int capacity = CalculateCapacityOrZero(types, payloadBytes);
            if (capacity <= 0)
                throw new InvalidOperationException($"A SceneECS entity layout must fit in one {payloadBytes}-byte chunk payload.");
            return capacity;
        }

        private static int CalculateCapacityOrZero(SceneComponentType[] types, int payloadBytes)
        {
            int bytesPerEntity = UnsafeUtility.SizeOf<SceneEntity>();
            for (int index = 0; index < types.Length; index++)
                bytesPerEntity += types[index].SizeInBytes;
            if (bytesPerEntity <= 0 || bytesPerEntity > payloadBytes)
                return 0;

            int capacity = Math.Max(1, payloadBytes / bytesPerEntity);
            while (capacity > 0 && CalculateLayoutBytes(types, capacity) > payloadBytes)
                capacity--;
            return capacity;
        }

        private static SceneChunkColumnDescriptor[] BuildDescriptors(SceneComponentType[] types, int capacity)
        {
            var descriptors = new SceneChunkColumnDescriptor[types.Length];
            int offset = Align(capacity * UnsafeUtility.SizeOf<SceneEntity>(), 16);
            for (int index = 0; index < types.Length; index++)
            {
                SceneComponentType type = types[index];
                if (type.IsTag)
                {
                    descriptors[index] = new SceneChunkColumnDescriptor
                    {
                        TypeIndex = type.TypeIndex,
                        Offset = -1,
                        SizeInBytes = 0,
                    };
                    continue;
                }

                offset = Align(offset, type.AlignmentInBytes);
                descriptors[index] = new SceneChunkColumnDescriptor
                {
                    TypeIndex = type.TypeIndex,
                    Offset = offset,
                    SizeInBytes = type.SizeInBytes,
                };
                offset += capacity * type.SizeInBytes;
            }

            return descriptors;
        }

        private static int CalculateLayoutBytes(SceneComponentType[] types, int capacity)
        {
            int offset = Align(capacity * UnsafeUtility.SizeOf<SceneEntity>(), 16);
            for (int index = 0; index < types.Length; index++)
            {
                if (types[index].IsTag)
                    continue;
                offset = Align(offset, types[index].AlignmentInBytes);
                offset += capacity * types[index].SizeInBytes;
            }

            return offset;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int Align(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);
    }
}
