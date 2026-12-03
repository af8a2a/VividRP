using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Mathematics;

namespace VividRP.Runtime.GPUDriven
{
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMeshletPositionQuant
    {
        public int OriginGridX;
        public int OriginGridY;
        public int OriginGridZ;
        public float Step;
    }

    /// <summary>
    /// Builds a watertight 8 B/vertex (21-bit/axis) per-cluster quantized position stream
    /// from resident <see cref="VividMeshletVertex"/> data without modifying on-disk assets.
    /// Sharing a single power-of-2 grid step across all clusters ensures shared boundary
    /// vertices reconstruct to bit-identical object-space float3 coordinates.
    /// </summary>
    internal static class VividMeshletPositionQuantizer
    {
        internal const int BitsPerAxis = 21;
        internal const uint AxisMask = (1u << BitsPerAxis) - 1u; // 2,097,151
        internal const int MinStepExponent = -16; // 2^-16 = 0.000015258789m (~15 micrometers)
        internal const int MaxStepExponent = 20;
        private const double SafeIntGridCoordinateLimit = 536870912.0; // 2^29, leaves 4x headroom below int.MaxValue

        internal static float SelectPowerOfTwoStep(double maxAbsCoord, double maxClusterExtent)
        {
            double requiredStep = Math.Pow(2.0, MinStepExponent);
            if (maxClusterExtent > 0.0)
            {
                // Leave 1 unit margin for rounding of both min and max endpoints.
                requiredStep = Math.Max(requiredStep, maxClusterExtent / (AxisMask - 1u));
            }

            if (maxAbsCoord > 0.0)
            {
                requiredStep = Math.Max(requiredStep, maxAbsCoord / SafeIntGridCoordinateLimit);
            }

            int exponent = MinStepExponent;
            double step = Math.Pow(2.0, exponent);
            while (step < requiredStep && exponent < MaxStepExponent)
            {
                exponent++;
                step *= 2.0;
            }

            return (float)step;
        }

        internal static uint2 PackLocalGrid(uint qx, uint qy, uint qz)
        {
            uint x = qx & AxisMask;
            uint y = qy & AxisMask;
            uint z = qz & AxisMask;
            uint lo = x | ((y & 0x7FFu) << 21);
            uint hi = ((y >> 11) & 0x3FFu) | (z << 10);
            return new uint2(lo, hi);
        }

        internal static float3 DecodePosition(in uint2 packed, in VividMeshletPositionQuant quant)
        {
            uint qx = packed.x & AxisMask;
            uint qy = (packed.x >> 21) | ((packed.y & 0x3FFu) << 11);
            uint qz = (packed.y >> 10) & AxisMask;
            int gx = quant.OriginGridX + (int)qx;
            int gy = quant.OriginGridY + (int)qy;
            int gz = quant.OriginGridZ + (int)qz;
            return new float3(gx, gy, gz) * quant.Step;
        }

        internal static float Build(
            IReadOnlyList<VividMeshlet> meshlets,
            IReadOnlyList<VividMeshletVertex> vertices,
            List<uint2> outPackedPositions,
            List<VividMeshletPositionQuant> outMeshletQuants)
        {
            if (outPackedPositions == null)
                throw new ArgumentNullException(nameof(outPackedPositions));
            if (outMeshletQuants == null)
                throw new ArgumentNullException(nameof(outMeshletQuants));

            outPackedPositions.Clear();
            outMeshletQuants.Clear();

            int vertexCount = vertices?.Count ?? 0;
            int meshletCount = meshlets?.Count ?? 0;
            if (vertexCount == 0 || meshletCount == 0)
            {
                return (float)Math.Pow(2.0, MinStepExponent);
            }

            if (outPackedPositions.Capacity < vertexCount)
                outPackedPositions.Capacity = vertexCount;
            if (outMeshletQuants.Capacity < meshletCount)
                outMeshletQuants.Capacity = meshletCount;

            for (int i = 0; i < vertexCount; i++)
                outPackedPositions.Add(default);

            // Pass 1: find global max coordinate magnitude and maximum per-cluster extent.
            double maxAbsCoord = 0.0;
            double maxClusterExtent = 0.0;

            for (int m = 0; m < meshletCount; m++)
            {
                VividMeshlet meshlet = meshlets[m];
                int vStart = (int)meshlet.VertexOffset;
                int vCount = (int)meshlet.VertexCount;
                if (vStart < 0 || vCount <= 0 || vStart >= vertexCount)
                    continue;

                int vEnd = Math.Min(vertexCount, vStart + vCount);
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;

                for (int vi = vStart; vi < vEnd; vi++)
                {
                    float3 p = SanitizePosition(vertices[vi].Position);
                    double x = p.x, y = p.y, z = p.z;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (z < minZ) minZ = z;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                    if (z > maxZ) maxZ = z;

                    double absMax = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
                    if (absMax > maxAbsCoord)
                        maxAbsCoord = absMax;
                }

                if (maxX >= minX)
                {
                    double extent = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
                    if (extent > maxClusterExtent)
                        maxClusterExtent = extent;
                }
            }

            float step = SelectPowerOfTwoStep(maxAbsCoord, maxClusterExtent);
            double invStep = 1.0 / step;

            // Pass 2: quantize every cluster onto the shared power-of-2 integer grid.
            for (int m = 0; m < meshletCount; m++)
            {
                VividMeshlet meshlet = meshlets[m];
                int vStart = (int)meshlet.VertexOffset;
                int vCount = (int)meshlet.VertexCount;
                if (vStart < 0 || vCount <= 0 || vStart >= vertexCount)
                {
                    outMeshletQuants.Add(new VividMeshletPositionQuant { Step = step });
                    continue;
                }

                int vEnd = Math.Min(vertexCount, vStart + vCount);
                int originX = int.MaxValue;
                int originY = int.MaxValue;
                int originZ = int.MaxValue;

                for (int vi = vStart; vi < vEnd; vi++)
                {
                    float3 p = SanitizePosition(vertices[vi].Position);
                    int gx = QuantizeAxis(p.x, invStep);
                    int gy = QuantizeAxis(p.y, invStep);
                    int gz = QuantizeAxis(p.z, invStep);
                    if (gx < originX) originX = gx;
                    if (gy < originY) originY = gy;
                    if (gz < originZ) originZ = gz;
                }

                outMeshletQuants.Add(new VividMeshletPositionQuant
                {
                    OriginGridX = originX,
                    OriginGridY = originY,
                    OriginGridZ = originZ,
                    Step = step,
                });

                for (int vi = vStart; vi < vEnd; vi++)
                {
                    float3 p = SanitizePosition(vertices[vi].Position);
                    int gx = QuantizeAxis(p.x, invStep);
                    int gy = QuantizeAxis(p.y, invStep);
                    int gz = QuantizeAxis(p.z, invStep);
                    uint qx = (uint)Math.Clamp((long)gx - originX, 0L, AxisMask);
                    uint qy = (uint)Math.Clamp((long)gy - originY, 0L, AxisMask);
                    uint qz = (uint)Math.Clamp((long)gz - originZ, 0L, AxisMask);
                    outPackedPositions[vi] = PackLocalGrid(qx, qy, qz);
                }
            }

            return step;
        }

        private static float3 SanitizePosition(float3 p)
        {
            return new float3(
                math.isfinite(p.x) ? p.x : 0.0f,
                math.isfinite(p.y) ? p.y : 0.0f,
                math.isfinite(p.z) ? p.z : 0.0f);
        }

        private static int QuantizeAxis(float value, double invStep)
        {
            double scaled = Math.Round((double)value * invStep, MidpointRounding.AwayFromZero);
            if (scaled > int.MaxValue) return int.MaxValue;
            if (scaled < int.MinValue) return int.MinValue;
            return (int)scaled;
        }
    }
}
