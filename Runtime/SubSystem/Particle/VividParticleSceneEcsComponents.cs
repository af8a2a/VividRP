using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.Particle
{
    /// <summary>
    /// Unmanaged particle collider authoring + precomputed world-space primitive data stored in SceneWorld.
    /// Paired with SceneObjectMeta and SceneWorldTransform so TransformTracker&lt;Collider&gt; updates
    /// WorldCollider purely from float4x4 LocalToWorld without managed Collider/Transform reads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneParticleColliderData : ISceneComponentData
    {
        public float3 LocalCenter;
        public float LocalRadius;
        public float3 LocalSize;
        public float LocalHeight;
        public int Direction;
        public int Shape;
        public int Layer;
        public byte IsTrigger;
        public byte IsDynamic;
        public byte Active;
        public byte Reserved0;
        public VividParticleNativeCollider WorldCollider;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RecomputeWorldCollider(EntityId unityEntityId, in float4x4 localToWorld)
        {
            float3 c0 = localToWorld.c0.xyz;
            float3 c1 = localToWorld.c1.xyz;
            float3 c2 = localToWorld.c2.xyz;
            float sx = math.length(c0);
            float sy = math.length(c1);
            float sz = math.length(c2);
            float3 scale = new float3(sx, sy, sz);

            float3 axisX = sx > 1e-6f ? (c0 / sx) : new float3(1.0f, 0.0f, 0.0f);
            float3 axisY = sy > 1e-6f ? (c1 / sy) : new float3(0.0f, 1.0f, 0.0f);
            float3 axisZ = sz > 1e-6f ? (c2 / sz) : new float3(0.0f, 0.0f, 1.0f);

            float3 center = c0 * LocalCenter.x + c1 * LocalCenter.y + c2 * LocalCenter.z + localToWorld.c3.xyz;

            var native = new VividParticleNativeCollider
            {
                EntityId = EntityId.ToULong(unityEntityId),
                Layer = Layer,
                Shape = Shape,
                IsTrigger = IsTrigger,
                IsDynamic = IsDynamic,
                Active = Active,
                Center = center,
                AxisX = axisX,
                AxisY = axisY,
                AxisZ = axisZ,
            };

            if (Shape == (int)VividParticleNativeColliderShape.Sphere)
            {
                float maxScale = math.max(sx, math.max(sy, sz));
                native.Radius = math.max(0.0f, LocalRadius * maxScale);
            }
            else if (Shape == (int)VividParticleNativeColliderShape.Box)
            {
                native.HalfExtents = LocalSize * 0.5f * scale;
            }
            else if (Shape == (int)VividParticleNativeColliderShape.Capsule)
            {
                float3 capsuleAxis;
                float axisScale;
                float radialScale;
                if (Direction == 0)
                {
                    capsuleAxis = axisX;
                    axisScale = sx;
                    radialScale = math.max(sy, sz);
                }
                else if (Direction == 2)
                {
                    capsuleAxis = axisZ;
                    axisScale = sz;
                    radialScale = math.max(sx, sy);
                }
                else
                {
                    capsuleAxis = axisY;
                    axisScale = sy;
                    radialScale = math.max(sx, sz);
                }

                native.Radius = math.max(0.0f, LocalRadius * radialScale);
                float halfSegment = math.max(0.0f, LocalHeight * axisScale * 0.5f - native.Radius);
                native.SegmentA = center - capsuleAxis * halfSegment;
                native.SegmentB = center + capsuleAxis * halfSegment;
            }

            WorldCollider = native;
        }
    }

    /// <summary>
    /// Unmanaged particle WindZone data stored in SceneWorld chunks.
    /// Paired with SceneObjectMeta and SceneWorldTransform so TransformTracker&lt;WindZone&gt; updates
    /// Position and Forward purely from float4x4 LocalToWorld without managed reads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneParticleWindZoneData : ISceneComponentData
    {
        public VividParticleNativeWindZone WindZone;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RefreshFromWorldTransform(in float4x4 localToWorld)
        {
            WindZone.Position = localToWorld.c3.xyz;
            WindZone.Forward = math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
        }
    }
}
