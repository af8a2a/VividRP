using System.Runtime.InteropServices;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// 64-byte (4 x float4) GPU-shared shallow-water disturber / static obstacle record.
    /// Byte-identical mirror of <c>VividShallowWaterDisturberData</c> in <c>ShallowWaterSim.compute</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividShallowWaterDisturberGpuData
    {
        public const int Stride = 64;

        /// <summary>(prevX, prevZ, currX, currZ) swept world-space segment for continuous V-wakes.</summary>
        public Vector4 segmentXZ;

        /// <summary>(velX, velZ, radiusMeters, speedMetersPerSec).</summary>
        public Vector4 velAndRadius;

        /// <summary>(displacementStrength, wakeStrength, foamStrength, splashPulse).</summary>
        public Vector4 strengthParams;

        /// <summary>(mode: 0=MovingDisturber / 1=StaticObstacle, submergedFactor, reserved, reserved).</summary>
        public Vector4 modeAndHeight;
    }
}
