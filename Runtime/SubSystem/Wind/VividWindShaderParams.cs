using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// GPU local wind zone record (96 bytes = 6 x float4), byte-for-byte mirror of
    /// <c>VividLocalWindZoneData</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/Wind/VividWindSampling.hlsl</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividLocalWindZoneGpuData
    {
        public const int Stride = 96;

        public Vector4 worldCenterAndMode;
        public Vector4 axisXAndRadius;
        public Vector4 axisYAndShape;
        public Vector4 axisZAndFalloff;
        public Vector4 halfExtentsAndStrength;
        public Vector4 vortexParams;
    }

    /// <summary>
    /// Global wind constant buffer (256 bytes = 15 x float4 + 1 x uint4), byte-for-byte mirror of
    /// <c>CBUFFER_START(VividWindCB)</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/Wind/VividWindSampling.hlsl</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividWindCB
    {
        public const int ExpectedStride = 256;

        public const uint FlagHasGlobalWind = 1u << 0;
        public const uint FlagHasClipmap = 1u << 1;
        public const uint FlagHasGlobalSdf = 1u << 2;
        public const uint FlagHasValidHistory = 1u << 3;

        // Offset 0: xyz = global wind dir WS, w = base speed (m/s)
        public Vector4 _WindGlobalDirAndSpeed;
        // Offset 16: x = gustStrength, y = gustFrequency, z = invGustSpatialScale, w = simTime
        public Vector4 _WindGustParams;
        // Offset 32: x = turbStrength, y = turbFrequency, z = invTurbScale, w = dt
        public Vector4 _WindTurbulenceParams;
        // Offset 48: x = advectionRate, y = relaxationRate, z = obstacleDeflectionMargin, w = 0
        public Vector4 _WindSimParams;
        // Offset 64: xyz = Near cascade world center (snapped), w = near voxel size X
        public Vector4 _WindNearCenterAndVoxel;
        // Offset 80: xyz = Near cascade half-extents (m), w = 0
        public Vector4 _WindNearExtentAndPad;
        // Offset 96: xyz = Previous Near cascade center (m), w = 0
        public Vector4 _WindNearPrevCenterAndPad;
        // Offset 112: xyz = Far cascade world center (snapped), w = far voxel size X
        public Vector4 _WindFarCenterAndVoxel;
        // Offset 128: xyz = Far cascade half-extents (m), w = 0
        public Vector4 _WindFarExtentAndPad;
        // Offset 144: xyz = Previous Far cascade center (m), w = 0
        public Vector4 _WindFarPrevCenterAndPad;
        // Offset 160: xyz = clipmap resolution (64, 32, 64), w = 0
        public Vector4 _WindClipmapResolution;
        // Offset 176: xyz = 1 / clipmap resolution, w = 0
        public Vector4 _WindInvClipmapResolution;
        // Offset 192: reserved
        public Vector4 _WindReserved0;
        // Offset 208: reserved
        public Vector4 _WindReserved1;
        // Offset 224: mirrors HLSL uint4 _WindCountsAndFlags
        public uint _WindLocalZoneCount;
        public uint _WindFlags;
        public uint _WindCascadeIndex;
        public uint _WindReservedUint;
        // Offset 240: reserved
        public Vector4 _WindReserved2;

        public static int Stride => Marshal.SizeOf<VividWindCB>();
    }

    /// <summary>
    /// Per-frame RenderGraph state published by <see cref="VividWindSystem"/> into <see cref="ContextContainer"/>.
    /// </summary>
    public sealed class VividWindFrameData : ContextItem
    {
        public bool isActive;
        public bool hasGlobalWind;
        public bool hasLocalZones;
        public bool simulatedThisFrame;
        public int updatedFrameCount = -1;
        public int localZoneCount;
        public VividGlobalWind globalWind;
        public VividWindCB constantBuffer;

        public override void Reset()
        {
            isActive = false;
            hasGlobalWind = false;
            hasLocalZones = false;
            simulatedThisFrame = false;
            updatedFrameCount = -1;
            localZoneCount = 0;
            globalWind = null;
            constantBuffer = default;
        }
    }
}
