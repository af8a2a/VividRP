using System;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.SceneECS
{
    [Flags]
    internal enum SceneObjectFlags : uint
    {
        None = 0u,
        Active = 1u << 0,
        PreviewScene = 1u << 1,
        StaticAuthoring = 1u << 2,
        Deformable = 1u << 3,
    }

    /// <summary>
    /// Domain identifier tags attached to SceneEntityChange journal entries so downstream
    /// domain GPU scenes (Light, GPUDriven, VSM, Decal, Particle, Environment) can filter
    /// changes in O(1) without touching unrelated domains.
    /// </summary>
    [Flags]
    internal enum SceneDomainMask : uint
    {
        None = 0u,
        Light = 1u << 0,
        MeshletPrimitive = 1u << 1,
        UnityCaster = 1u << 2,
        Decal = 1u << 3,
        ParticleCollider = 1u << 4,
        ParticleWindZone = 1u << 5,
        Environment = 1u << 6,
        Custom = 1u << 15,
        All = ~0u,
    }

    /// <summary>
    /// Shared cross-domain object identity and scene/layer filtering metadata (24 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneObjectMeta : ISceneComponentData
    {
        public EntityId UnityEntityId;
        public int SceneHandle;
        public uint LayerBit;
        public uint RenderingLayerMask;
        public uint Flags;
    }

    /// <summary>
    /// Hot world-space rigid transform matrix (64 bytes, 1 cache line).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneWorldTransform : ISceneComponentData
    {
        public float4x4 LocalToWorld;
    }

    /// <summary>
    /// Previous-frame transform and motion settling metadata (72 bytes).
    /// Shared by GPUDriven motion vectors, VSM static/dynamic shadow cache invalidation, and Lumen.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScenePreviousWorldTransform : ISceneComponentData
    {
        public float4x4 PrevLocalToWorld;
        public uint LastMovedFrame;
        public uint StationaryFrames;
    }

    /// <summary>
    /// Local-space axis-aligned bounding box plus conservative WPO padding (32 bytes).
    /// Consumed by Burst Transform Fast Path to recompute SceneWorldBounds without managed reads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLocalBounds : ISceneComponentData
    {
        public float3 Center;
        public float WpoPadding;
        public float3 Extents;
        public uint BoundsFlags;
    }

    /// <summary>
    /// World-space conservative AABB (32 bytes) for Burst coarse frustum culling and VSM invalidation.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneWorldBounds : ISceneComponentData
    {
        public float3 Min;
        public float Padding0;
        public float3 Max;
        public uint BoundsFlags;
    }

    /// <summary>
    /// Previous-frame world-space conservative AABB (32 bytes) for exact VSM footprint invalidation.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScenePreviousWorldBounds : ISceneComponentData
    {
        public float3 Min;
        public float Padding0;
        public float3 Max;
        public uint BoundsFlags;
    }

    internal struct SceneActiveTag : ISceneTagComponent
    {
    }

    internal struct SceneStaticTag : ISceneTagComponent
    {
    }

    internal struct SceneDynamicTag : ISceneTagComponent
    {
    }

    internal struct SceneDeformableTag : ISceneTagComponent
    {
    }
}
