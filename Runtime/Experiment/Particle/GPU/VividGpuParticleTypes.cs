using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace VividRP.Runtime.Particle.GPU
{
    /// <summary>
    /// Per-particle state stored in the GPU compute structured buffer (64 bytes, 4 x float4).
    /// Must match VividGpuParticle in Shaders/Particles/GpuParticleCommon.hlsl byte-for-byte.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividGpuParticle
    {
        /// <summary>xyz = position (local or world depending on simulationSpace), w = current render size.</summary>
        public float4 PositionSize;

        /// <summary>xyz = velocity, w = current age in seconds.</summary>
        public float4 VelocityAge;

        /// <summary>rgba = current linear particle color.</summary>
        public float4 Color;

        /// <summary>x = start lifetime, y = start size, z = rotationZ (radians), w = angularVelocityZ (rad/s).</summary>
        public float4 Params;
    }

    internal static class VividGpuParticleConstants
    {
        public const int ThreadGroupSize = 64;
        public const int LutSampleCount = 64;
        public const int LutBufferEntryCount = LutSampleCount * 2; // [0..63] ColorOverLifetime, [64..127] (Size, VelX, VelY, VelZ)
        public const int MaxCollisionPlanes = 8;
        public const int CounterCount = 4; // 0: AliveCurrent, 1: AliveNext, 2: DeadCount, 3: Reserved
        public const int SimulateArgsCount = 3;
        public const int DrawArgsCount = 5;

        public const int CollisionModeNone = 0;
        public const int CollisionModePlanes = 1;
        public const int CollisionModeGlobalSdf = 2;
        public const int CollisionModeScreenSpaceDepth = 3;
    }
}
