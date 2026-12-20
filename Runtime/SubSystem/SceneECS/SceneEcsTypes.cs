using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;

namespace VividRP.Runtime.SceneECS
{
    internal interface ISceneComponentData
    {
    }

    internal interface ISceneTagComponent : ISceneComponentData
    {
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SceneEntity : IEquatable<SceneEntity>
    {
        public static readonly SceneEntity Invalid = new(-1, 0);

        public readonly int Index;
        public readonly int Version;

        public SceneEntity(int index, int version)
        {
            Index = index;
            Version = version;
        }

        public bool IsValid => Index >= 0 && Version > 0;

        public bool Equals(SceneEntity other) => Index == other.Index && Version == other.Version;

        public override bool Equals(object obj) => obj is SceneEntity other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (Index * 397) ^ Version;
            }
        }

        public override string ToString() => IsValid ? $"SceneEntity({Index}:{Version})" : "SceneEntity.Invalid";

        public static bool operator ==(SceneEntity left, SceneEntity right) => left.Equals(right);

        public static bool operator !=(SceneEntity left, SceneEntity right) => !left.Equals(right);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SceneArchetype : IEquatable<SceneArchetype>
    {
        public static readonly SceneArchetype Invalid = new(0, -1);

        internal readonly int WorldId;
        internal readonly int Id;

        internal SceneArchetype(int worldId, int id)
        {
            WorldId = worldId;
            Id = id;
        }

        public bool IsValid => WorldId > 0 && Id >= 0;

        public bool Equals(SceneArchetype other) => WorldId == other.WorldId && Id == other.Id;

        public override bool Equals(object obj) => obj is SceneArchetype other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (WorldId * 397) ^ Id;
            }
        }

        public static bool operator ==(SceneArchetype left, SceneArchetype right) => left.Equals(right);

        public static bool operator !=(SceneArchetype left, SceneArchetype right) => !left.Equals(right);
    }

    /// <summary>
    /// Unmanaged entity indirection record stored in a contiguous NativeList inside SceneWorld,
    /// eliminating per-entity managed heap allocations and enabling direct Burst lookups.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneEntityLocation
    {
        public int Version;
        public int ArchetypeId;
        public int ChunkIndex;
        public int Row;
        public byte Alive;
        private byte m_Pad0;
        private ushort m_Pad1;
    }

    internal enum SceneChunkAllocationPolicy : byte
    {
        /// <summary>
        /// Starts chunk 0 at the smallest tier (1 KiB -> 4 KiB -> 16 KiB) that fits the layout,
        /// avoiding 16 KiB waste for low-cardinality archetypes (e.g. DirectionalLight, Terrain).
        /// </summary>
        Adaptive = 0,

        /// <summary>
        /// Allocates full 16 KiB chunks immediately for known high-cardinality archetypes.
        /// </summary>
        Standard16KiB = 1,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SceneComponentType : IEquatable<SceneComponentType>, IComparable<SceneComponentType>
    {
        public readonly int TypeIndex;
        public readonly int SizeInBytes;
        public readonly int AlignmentInBytes;
        internal readonly byte IsTagByte;
        private readonly byte m_Pad0;
        private readonly ushort m_Pad1;

        public bool IsTag => IsTagByte != 0;

        internal SceneComponentType(int typeIndex, int sizeInBytes, int alignmentInBytes, bool isTag)
        {
            TypeIndex = typeIndex;
            SizeInBytes = sizeInBytes;
            AlignmentInBytes = alignmentInBytes;
            IsTagByte = isTag ? (byte)1 : (byte)0;
            m_Pad0 = 0;
            m_Pad1 = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SceneComponentType Of<T>() where T : unmanaged, ISceneComponentData =>
            SceneComponentTypeRegistry.Get<T>();

        public bool Equals(SceneComponentType other) => TypeIndex == other.TypeIndex;

        public override bool Equals(object obj) => obj is SceneComponentType other && Equals(other);

        public override int GetHashCode() => TypeIndex;

        public int CompareTo(SceneComponentType other) => TypeIndex.CompareTo(other.TypeIndex);

        public override string ToString() => SceneComponentTypeRegistry.GetName(TypeIndex);

        public static bool operator ==(SceneComponentType left, SceneComponentType right) => left.Equals(right);

        public static bool operator !=(SceneComponentType left, SceneComponentType right) => !left.Equals(right);
    }

    internal interface ISceneComponentTypeHandle
    {
        int TypeIndex { get; }
        bool IsReadOnly { get; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct SceneComponentTypeHandle<T> : ISceneComponentTypeHandle
        where T : unmanaged, ISceneComponentData
    {
        public readonly int TypeIndex;
        internal readonly byte IsReadOnlyByte;
        private readonly byte m_Pad0;
        private readonly ushort m_Pad1;

        int ISceneComponentTypeHandle.TypeIndex => TypeIndex;
        public bool IsReadOnly => IsReadOnlyByte != 0;

        internal SceneComponentTypeHandle(bool isReadOnly)
        {
            TypeIndex = SceneComponentType.Of<T>().TypeIndex;
            IsReadOnlyByte = isReadOnly ? (byte)1 : (byte)0;
            m_Pad0 = 0;
            m_Pad1 = 0;
        }
    }

    internal static class SceneVersionUtility
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool DidChange(uint version, uint requiredVersion) =>
            version != requiredVersion && unchecked((int)(version - requiredVersion)) > 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint Next(uint version)
        {
            unchecked
            {
                version++;
                return version == 0u ? 1u : version;
            }
        }
    }

    internal static class SceneComponentTypeRegistry
    {
        private sealed class TypeInfo
        {
            public Type ManagedType;
            public SceneComponentType ComponentType;
        }

        // Lock-free static generic cache: SceneComponentType.Of<T>() compiles to a single static
        // field load with zero locking and zero Dictionary lookup after first initialization.
        private static class TypeCache<T> where T : unmanaged, ISceneComponentData
        {
            public static readonly SceneComponentType Value = RegisterManaged(
                typeof(T),
                typeof(ISceneTagComponent).IsAssignableFrom(typeof(T)),
                UnsafeUtility.SizeOf<T>(),
                UnsafeUtility.AlignOf<T>());
        }

        private static readonly object s_Gate = new();
        private static readonly Dictionary<Type, TypeInfo> s_ByType = new(64);
        private static readonly List<TypeInfo> s_ByIndex = new(64) { null };

        public static int RegisteredTypeCount
        {
            get
            {
                lock (s_Gate)
                    return s_ByIndex.Count - 1;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static SceneComponentType Get<T>() where T : unmanaged, ISceneComponentData =>
            TypeCache<T>.Value;

        public static SceneComponentType Get(int typeIndex)
        {
            lock (s_Gate)
            {
                if (typeIndex <= 0 || typeIndex >= s_ByIndex.Count)
                    throw new ArgumentOutOfRangeException(nameof(typeIndex));
                return s_ByIndex[typeIndex].ComponentType;
            }
        }

        public static int GetTypeIndexNonGeneric(Type componentType)
        {
            if (componentType == null)
                throw new ArgumentNullException(nameof(componentType));

            lock (s_Gate)
            {
                if (s_ByType.TryGetValue(componentType, out TypeInfo existing))
                    return existing.ComponentType.TypeIndex;
            }

            // Trigger generic static registration once for unregistered handle field types.
            var method = typeof(SceneComponentTypeRegistry)
                .GetMethod(nameof(Get), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null, Type.EmptyTypes, null)
                .MakeGenericMethod(componentType);
            return ((SceneComponentType)method.Invoke(null, null)).TypeIndex;
        }

        public static string GetName(int typeIndex)
        {
            lock (s_Gate)
            {
                return typeIndex > 0 && typeIndex < s_ByIndex.Count
                    ? s_ByIndex[typeIndex].ManagedType.FullName
                    : $"UnknownSceneComponent({typeIndex})";
            }
        }

        private static SceneComponentType RegisterManaged(
            Type type,
            bool isTag,
            int sizeInBytes,
            int alignmentInBytes)
        {
            lock (s_Gate)
            {
                if (s_ByType.TryGetValue(type, out TypeInfo existing))
                    return existing.ComponentType;

                int typeIndex = s_ByIndex.Count;
                var componentType = new SceneComponentType(
                    typeIndex,
                    isTag ? 0 : sizeInBytes,
                    isTag ? 1 : Math.Max(1, Math.Min(16, alignmentInBytes)),
                    isTag);
                var info = new TypeInfo
                {
                    ManagedType = type,
                    ComponentType = componentType,
                };
                s_ByType.Add(type, info);
                s_ByIndex.Add(info);
                return componentType;
            }
        }
    }
}
