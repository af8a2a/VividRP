using System;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.VirtualShadowMap
{
    [Flags]
    internal enum SceneUnityCasterFlags : uint
    {
        None = 0u,
        IsRigidConservative = 1u << 0,
        IsDeformable = 1u << 1,
        IsSkinned = 1u << 2,
        IsStaticLayer = 1u << 3,
        HasPropertyBlock = 1u << 4,
        IsUnbounded = 1u << 5,
        IsTerrain = 1u << 6,
        HasTreesOrDetails = 1u << 7,
        CanChunkIndirect = 1u << 8,
    }

    /// <summary>
    /// Unmanaged VSM Unity Renderer caster metadata stored directly in SceneWorld chunks.
    /// Paired with SceneObjectMeta, SceneWorldTransform, ScenePreviousWorldTransform,
    /// SceneLocalBounds, SceneWorldBounds, and ScenePreviousWorldBounds.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneUnityCasterHeader : ISceneComponentData
    {
        public EntityId SharedMeshId;
        public ulong MaterialsSignature;
        public float WpoPadding;
        public int Layer;
        public uint Flags;
        public int MaterialCount;
        public int EntryStart;
        public int EntryCount;
        public byte ShadowCastingMode;
        public byte HasConservativeBounds;
        public byte Reserved0;
        public byte Reserved1;

        public readonly bool IsRigidConservative => (Flags & (uint)SceneUnityCasterFlags.IsRigidConservative) != 0u;
        public readonly bool IsDeformable => (Flags & (uint)SceneUnityCasterFlags.IsDeformable) != 0u;
        public readonly bool IsSkinned => (Flags & (uint)SceneUnityCasterFlags.IsSkinned) != 0u;
        public readonly bool IsStaticLayer => (Flags & (uint)SceneUnityCasterFlags.IsStaticLayer) != 0u;
        public readonly bool HasPropertyBlock => (Flags & (uint)SceneUnityCasterFlags.HasPropertyBlock) != 0u;
        public readonly bool IsUnbounded => (Flags & (uint)SceneUnityCasterFlags.IsUnbounded) != 0u;
    }

    /// <summary>
    /// Unmanaged VSM Unity Terrain caster metadata stored directly in SceneWorld chunks.
    /// Paired with SceneObjectMeta, SceneWorldTransform, SceneWorldBounds, and ScenePreviousWorldBounds.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneUnityCasterTerrainHeader : ISceneComponentData
    {
        public EntityId TerrainDataId;
        public EntityId MaterialTemplateId;
        public int Layer;
        public uint Flags;
        public byte ShadowCastingMode;
        public byte DrawTreesAndFoliage;
        public byte CanChunkIndirect;
        public byte Reserved0;
    }

    /// <summary>
    /// Tag component isolating deformable casters whose world bounds can mutate without a
    /// Transform change (SkinnedMeshRenderer and degenerate mesh-less deformable casters),
    /// so WPO-only MeshRenderers never incur per-frame managed bounds polling.
    /// </summary>
    internal struct SceneSkinnedTag : ISceneTagComponent
    {
    }

    internal static class SceneUnityCasterBoundsUtility
    {
        public static Bounds ToUnityBounds(in SceneWorldBounds wb)
        {
            float3 center = (wb.Min + wb.Max) * 0.5f;
            float3 size = math.max(wb.Max - wb.Min, float3.zero);
            return new Bounds(new Vector3(center.x, center.y, center.z), new Vector3(size.x, size.y, size.z));
        }

        public static Bounds ToUnityBounds(in ScenePreviousWorldBounds wb)
        {
            float3 center = (wb.Min + wb.Max) * 0.5f;
            float3 size = math.max(wb.Max - wb.Min, float3.zero);
            return new Bounds(new Vector3(center.x, center.y, center.z), new Vector3(size.x, size.y, size.z));
        }

        public static SceneWorldBounds FromUnityBounds(in Bounds b, uint boundsFlags = 0u)
        {
            Vector3 min = b.min;
            Vector3 max = b.max;
            return new SceneWorldBounds
            {
                Min = new float3(min.x, min.y, min.z),
                Padding0 = 0.0f,
                Max = new float3(max.x, max.y, max.z),
                BoundsFlags = boundsFlags,
            };
        }

        public static ScenePreviousWorldBounds PreviousFromUnityBounds(in Bounds b, uint boundsFlags = 0u)
        {
            Vector3 min = b.min;
            Vector3 max = b.max;
            return new ScenePreviousWorldBounds
            {
                Min = new float3(min.x, min.y, min.z),
                Padding0 = 0.0f,
                Max = new float3(max.x, max.y, max.z),
                BoundsFlags = boundsFlags,
            };
        }

        public static bool AreBoundsBitEqual(in SceneWorldBounds a, in SceneWorldBounds b)
        {
            return math.all(math.asuint(a.Min) == math.asuint(b.Min))
                && math.all(math.asuint(a.Max) == math.asuint(b.Max));
        }

        public static bool AreBoundsBitEqual(in SceneWorldBounds a, in ScenePreviousWorldBounds b)
        {
            return math.all(math.asuint(a.Min) == math.asuint(b.Min))
                && math.all(math.asuint(a.Max) == math.asuint(b.Max));
        }
    }
}
