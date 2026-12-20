using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.SubSystem.Decal
{
    /// <summary>
    /// Unmanaged DecalProjector authoring and GPU-packing descriptor stored in SceneWorld chunks.
    /// Paired with SceneObjectMeta, SceneWorldTransform, SceneLocalBounds, and SceneWorldBounds.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneDecalData : ISceneComponentData
    {
        public float3 BoxSize;
        public float Opacity;
        public float4 TintColor;
        public EntityId MaterialAssetId;
        public int DrawOrder;
        public byte DecalLayerMask;
        public byte OverrideLayerMask;
        public byte IsActive;
        public byte Reserved0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ExtractWorldPositionAndRotation(
            in float4x4 localToWorld,
            out float3 worldPosition,
            out quaternion worldRotation)
        {
            worldPosition = localToWorld.c3.xyz;
            float3 rx = localToWorld.c0.xyz;
            float3 ry = localToWorld.c1.xyz;
            float3 rz = localToWorld.c2.xyz;
            float lx = math.length(rx);
            float ly = math.length(ry);
            float lz = math.length(rz);
            if (lx > 1e-6f && ly > 1e-6f && lz > 1e-6f)
            {
                rx /= lx;
                ry /= ly;
                rz /= lz;
                if (math.dot(math.cross(rx, ry), rz) < 0.0f)
                    rz = -rz;
                worldRotation = math.normalize(new quaternion(new float3x3(rx, ry, rz)));
            }
            else
            {
                worldRotation = quaternion.identity;
            }
        }
    }
}
