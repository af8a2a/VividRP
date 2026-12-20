using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime
{
    /// <summary>
    /// Pre-packed unmanaged Local Fog Volume descriptor stored in SceneWorld chunks.
    /// Shading fields (extinction, emissive, albedo, phaseG, heightOffset) are packed once on
    /// authoring change; transform-derived fields (WorldPosition, basis rows, invHalfExtents,
    /// boundingRadius) update directly from SceneWorldTransform.LocalToWorld with 0 managed reads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneLocalFogVolumeData : ISceneComponentData
    {
        public float3 WorldPosition;
        public float BoundingRadiusMeters;
        public float3 LocalBoxSize;
        public float Data0Scale;
        public float3 InvHalfExtentsMeters;
        public float BoxEdgeFade;

        public uint PackedRotData1X;
        public uint PackedRotData1Y;
        public uint PackedRotData1Z;
        public uint ShapeMode;

        public uint PackedExtinctionData2X;
        public uint PackedEmissiveData2Y;
        public uint PackedAlbedoPhaseData2Z;
        public uint HeightFogOffsetBits;

        public int SortPriority;
        public byte HasPositiveExtinction;
        public byte IsContributing;
        public byte Reserved0;
        public byte Reserved1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RefreshFromWorldTransform(in float4x4 localToWorld)
        {
            WorldPosition = localToWorld.c3.xyz;

            float3 c0 = localToWorld.c0.xyz;
            float3 c1 = localToWorld.c1.xyz;
            float3 c2 = localToWorld.c2.xyz;
            float sx = math.length(c0);
            float sy = math.length(c1);
            float sz = math.length(c2);

            // Orthonormal basis rows of inverse rotation R^T = [normalize(c0); normalize(c1); ...].
            float3 xVec = sx > 1e-6f ? (c0 / sx) : new float3(1.0f, 0.0f, 0.0f);
            float3 yVec = sy > 1e-6f ? (c1 / sy) : new float3(0.0f, 1.0f, 0.0f);

            PackedRotData1X = PackHalf2(xVec.x, xVec.y);
            PackedRotData1Y = PackHalf2(xVec.z, yVec.x);
            PackedRotData1Z = PackHalf2(yVec.y, yVec.z);

            float maxScale = math.max(sx, math.max(sy, sz));
            float uniformScaleMeters = math.max(maxScale * VividLocalFogVolume.BaseVolumeRadiusMeters, 0.0f);

            if (ShapeMode == (uint)VividLocalFogVolumeShape.Box)
            {
                float3 halfExt = new float3(
                    math.max(LocalBoxSize.x, 0.01f) * math.max(sx, 1e-4f) * 0.5f,
                    math.max(LocalBoxSize.y, 0.01f) * math.max(sy, 1e-4f) * 0.5f,
                    math.max(LocalBoxSize.z, 0.01f) * math.max(sz, 1e-4f) * 0.5f);
                BoundingRadiusMeters = math.length(halfExt);
                Data0Scale = math.max(BoundingRadiusMeters, 1e-4f);
                InvHalfExtentsMeters = new float3(
                    1.0f / math.max(halfExt.x, 1e-4f),
                    1.0f / math.max(halfExt.y, 1e-4f),
                    1.0f / math.max(halfExt.z, 1e-4f));
            }
            else
            {
                BoundingRadiusMeters = uniformScaleMeters;
                float safeUniform = math.max(uniformScaleMeters, 1e-4f);
                Data0Scale = safeUniform;
                float invR = 1.0f / safeUniform;
                InvHalfExtentsMeters = new float3(invR, invR, invR);
            }

            IsContributing = (HasPositiveExtinction != 0 && BoundingRadiusMeters > 1e-4f) ? (byte)1 : (byte)0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly VividLocalFogVolumeGpuInstance BuildGpuInstance(in float3 cameraPositionWS)
        {
            float3 relPos = WorldPosition - cameraPositionWS;
            return new VividLocalFogVolumeGpuInstance
            {
                data0X = math.asuint(relPos.x),
                data0Y = math.asuint(relPos.y),
                data0Z = math.asuint(relPos.z),
                data0W = math.asuint(Data0Scale),

                data1X = PackedRotData1X,
                data1Y = PackedRotData1Y,
                data1Z = PackedRotData1Z,
                data1W = ShapeMode,

                data2X = PackedExtinctionData2X,
                data2Y = PackedEmissiveData2Y,
                data2Z = PackedAlbedoPhaseData2Z,
                data2W = HeightFogOffsetBits,

                data3X = math.asuint(InvHalfExtentsMeters.x),
                data3Y = math.asuint(InvHalfExtentsMeters.y),
                data3Z = math.asuint(InvHalfExtentsMeters.z),
                data3W = math.asuint(BoxEdgeFade),
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly Vector4 BuildCullingSphere(in float3 cameraPositionWS)
        {
            float3 relPos = WorldPosition - cameraPositionWS;
            return new Vector4(relPos.x, relPos.y, relPos.z, BoundingRadiusMeters);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint PackHalf2(float x, float y)
        {
            uint hx = math.f32tof16(x);
            uint hy = math.f32tof16(y);
            return (hx & 0xFFFFu) | ((hy & 0xFFFFu) << 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint PackR11G11B10F(float x, float y, float z)
        {
            uint hx = math.f32tof16(math.max(0.0f, x));
            uint hy = math.f32tof16(math.max(0.0f, y));
            uint hz = math.f32tof16(math.max(0.0f, z));
            uint r = (hx << 17) & 0xFFE00000u;
            uint g = (hy << 6) & 0x001FFC00u;
            uint b = (hz >> 5) & 0x000003FFu;
            return r | g | b;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static uint PackUNorm8888(float x, float y, float z, float w)
        {
            uint r = (uint)math.clamp(x * 255.0f, 0.0f, 255.0f) & 0xFFu;
            uint g = ((uint)math.clamp(y * 255.0f, 0.0f, 255.0f) & 0xFFu) << 8;
            uint b = ((uint)math.clamp(z * 255.0f, 0.0f, 255.0f) & 0xFFu) << 16;
            uint a = ((uint)math.clamp(w * 255.0f, 0.0f, 255.0f) & 0xFFu) << 24;
            return r | g | b | a;
        }
    }
}
