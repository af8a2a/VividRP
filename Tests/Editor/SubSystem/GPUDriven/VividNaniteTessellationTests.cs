using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Tests.Editor.SubSystem.GPUDriven
{
    public sealed class VividNaniteTessellationTests
    {
        [Test]
        public void GpuSharedStructs_HaveSequentialLayoutMatchingHlsl()
        {
            Assert.That(typeof(VividWorkQueueState).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividWorkQueueState>(), Is.EqualTo(12));
            Assert.That(Marshal.OffsetOf<VividWorkQueueState>(nameof(VividWorkQueueState.ReadOffset)).ToInt32(), Is.EqualTo(0));
            Assert.That(Marshal.OffsetOf<VividWorkQueueState>(nameof(VividWorkQueueState.WriteOffset)).ToInt32(), Is.EqualTo(4));
            Assert.That(Marshal.OffsetOf<VividWorkQueueState>(nameof(VividWorkQueueState.TaskCount)).ToInt32(), Is.EqualTo(8));

            Assert.That(typeof(VividVisiblePatch).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividVisiblePatch>(), Is.EqualTo(20));
            Assert.That(Marshal.OffsetOf<VividVisiblePatch>(nameof(VividVisiblePatch.Encoded)).ToInt32(), Is.EqualTo(0));
            Assert.That(Marshal.OffsetOf<VividVisiblePatch>(nameof(VividVisiblePatch.Pattern)).ToInt32(), Is.EqualTo(16));
        }

        [Test]
        public void EncodeDecodeBarycentrics_RoundTripsAndSumsExactlyToMax()
        {
            float3[] samples =
            {
                new float3(1.0f, 0.0f, 0.0f),
                new float3(0.0f, 1.0f, 0.0f),
                new float3(0.0f, 0.0f, 1.0f),
                new float3(0.5f, 0.5f, 0.0f),
                new float3(1.0f / 3.0f, 1.0f / 3.0f, 1.0f / 3.0f),
                new float3(0.25f, 0.375f, 0.375f),
                new float3(0.111111f, 0.222222f, 0.666667f),
            };

            for (int i = 0; i < samples.Length; i++)
            {
                uint encoded = VividTessellationTable.EncodeBarycentrics(samples[i]);
                uint x = encoded & 0xFFFFu;
                uint y = encoded >> 16;
                Assert.That(x + y, Is.LessThanOrEqualTo(VividTessellationTable.BarycentricMax));

                float3 decoded = VividTessellationTable.DecodeBarycentrics(encoded);
                Assert.That(decoded.x + decoded.y + decoded.z, Is.EqualTo(1.0f).Within(1e-6f));
                Assert.That(math.length(decoded - samples[i]), Is.LessThan(1.0f / 16384.0f));
            }
        }

        [Test]
        public void TessellationTable_AllRegularAndImmediatePatternsAreValidAndConsistent()
        {
            const int tableCubeSize =
                VividTessellationTable.TablePO2Size
                * VividTessellationTable.TablePO2Size
                * VividTessellationTable.TablePO2Size;
            VividTessellationTable table = VividTessellationTable.Shared;
            Assert.That(table, Is.Not.Null);
            Assert.That(table.OffsetTable.Length, Is.EqualTo(2 * tableCubeSize));
            Assert.That(table.VertsAndIndexes.Length, Is.GreaterThan(0));

            int regularPatternCount = 0;
            int immediatePatternCount = 0;
            uint maxRegularVerts = 0u;
            uint maxRegularTris = 0u;

            for (int x = 1; x <= VividTessellationTable.TableSize; x++)
            {
                for (int y = 1; y <= x; y++)
                {
                    for (int z = 1; z <= y; z++)
                    {
                        int pattern = VividTessellationTable.GetPatternIndex(new int3(x, y, z));
                        uint2 entry = table.OffsetTable[pattern];
                        uint tableOffset = entry.x;
                        uint numVerts = (entry.y >> 13) & 0x1FFu;
                        uint numTris = entry.y >> 22;

                        Assert.That(numVerts, Is.GreaterThanOrEqualTo(3u), $"Pattern ({x},{y},{z}) has < 3 verts");
                        Assert.That(numVerts, Is.LessThanOrEqualTo(192u), $"Pattern ({x},{y},{z}) exceeds LDS cache");
                        Assert.That(numTris, Is.GreaterThanOrEqualTo(1u), $"Pattern ({x},{y},{z}) has 0 tris");
                        Assert.That(tableOffset + numVerts + numTris, Is.LessThanOrEqualTo((uint)table.VertsAndIndexes.Length));

                        maxRegularVerts = Math.Max(maxRegularVerts, numVerts);
                        maxRegularTris = Math.Max(maxRegularTris, numTris);
                        regularPatternCount++;

                        for (uint v = 0u; v < numVerts; v++)
                        {
                            uint encoded = table.VertsAndIndexes[(int)(tableOffset + v)];
                            uint bx = encoded & 0xFFFFu;
                            uint by = encoded >> 16;
                            Assert.That(bx + by, Is.LessThanOrEqualTo(VividTessellationTable.BarycentricMax));
                        }

                        for (uint t = 0u; t < numTris; t++)
                        {
                            uint packed = table.VertsAndIndexes[(int)(tableOffset + numVerts + t)];
                            uint i0 = packed & 1023u;
                            uint i1 = (packed >> 10) & 1023u;
                            uint i2 = (packed >> 20) & 1023u;
                            Assert.That(i0, Is.LessThan(numVerts));
                            Assert.That(i1, Is.LessThan(numVerts));
                            Assert.That(i2, Is.LessThan(numVerts));
                            Assert.That(i0 != i1 && i1 != i2 && i2 != i0, Is.True, $"Degenerate index in ({x},{y},{z}) tri {t}");
                        }

                        if (x <= VividTessellationTable.TableImmediateSize)
                        {
                            int immPattern = tableCubeSize + pattern;
                            uint2 immEntry = table.OffsetTable[immPattern];
                            uint immOffset = immEntry.x;
                            uint immVerts = (immEntry.y >> 13) & 0x1FFu;
                            uint immTris = immEntry.y >> 22;

                            Assert.That(immVerts, Is.EqualTo(immTris), $"Immediate pattern ({x},{y},{z}) must have NumVerts == NumTris");
                            Assert.That(immOffset + immVerts + immTris, Is.LessThanOrEqualTo((uint)table.VertsAndIndexes.Length));
                            immediatePatternCount++;

                            for (uint t = 0u; t < immTris; t++)
                            {
                                uint packed = table.VertsAndIndexes[(int)(immOffset + immVerts + t)];
                                uint i0 = packed & 1023u;
                                uint i1 = (packed >> 10) & 1023u;
                                uint i2 = (packed >> 20) & 1023u;
                                bool isDegeneratePad = i0 == i1 && i1 == i2;
                                if (isDegeneratePad)
                                {
                                    Assert.That(i0, Is.LessThanOrEqualTo(t));
                                    Assert.That(t - i0, Is.LessThan(32u));
                                }
                                else
                                {
                                    Assert.That(i0, Is.EqualTo(t), $"Immediate pattern ({x},{y},{z}) tri {t} must satisfy I0 == TriIndex");
                                    Assert.That(i1, Is.LessThanOrEqualTo(t));
                                    Assert.That(i2, Is.LessThanOrEqualTo(t));
                                    Assert.That(t - i1, Is.LessThan(32u), $"Immediate pattern ({x},{y},{z}) tri {t} exceeds 32-vert window");
                                    Assert.That(t - i2, Is.LessThan(32u), $"Immediate pattern ({x},{y},{z}) tri {t} exceeds 32-vert window");
                                }
                            }
                        }
                    }
                }
            }

            // C(14 + 2, 3) = 560 regular patterns, C(8 + 2, 3) = 120 immediate patterns.
            Assert.That(regularPatternCount, Is.EqualTo(560));
            Assert.That(immediatePatternCount, Is.EqualTo(120));
            Assert.That(maxRegularVerts, Is.EqualTo(120u));
            Assert.That(maxRegularTris, Is.EqualTo(196u));
        }

        [Test]
        public void TessellationTable_SharedEdgeVerticesAreWatertightAcrossPatterns()
        {
            VividTessellationTable table = VividTessellationTable.Shared;

            // For any edge tessellation factor N in [1..14], the quantized vertex coordinates along
            // an edge of factor N must be strictly identical regardless of the other two edge factors
            // (guaranteed by UE 5.7.4 mirrored SnapAtEdges).
            for (int n = 1; n <= VividTessellationTable.TableSize; n++)
            {
                List<uint> referenceEdge = ExtractEdge01Coords(table, new int3(n, n, n));
                Assert.That(referenceEdge.Count, Is.EqualTo(n + 1), $"Edge factor {n} must have {n + 1} vertices");

                // Compare against asymmetric patterns where edge 0-1 has factor n, and where edge 1-2 or 2-0 has factor n.
                List<uint> edge01Asym = ExtractEdge01Coords(table, new int3(n, Math.Max(1, n / 2), 1));
                CollectionAssert.AreEqual(referenceEdge, edge01Asym, $"Edge01 mismatch for factor {n}");

                if (n < VividTessellationTable.TableSize)
                {
                    List<uint> edge12Asym = ExtractEdge12Coords(table, new int3(VividTessellationTable.TableSize, n, 1));
                    CollectionAssert.AreEqual(referenceEdge, edge12Asym, $"Edge12 mismatch for factor {n}");

                    List<uint> edge20Asym = ExtractEdge20Coords(table, new int3(VividTessellationTable.TableSize, VividTessellationTable.TableSize, n));
                    CollectionAssert.AreEqual(referenceEdge, edge20Asym, $"Edge20 mismatch for factor {n}");
                }
            }
        }

        private static List<uint> ExtractEdge01Coords(VividTessellationTable table, int3 factors)
        {
            int pattern = VividTessellationTable.GetPatternIndex(factors);
            uint2 entry = table.OffsetTable[pattern];
            uint tableOffset = entry.x;
            uint numVerts = (entry.y >> 13) & 0x1FFu;
            var coords = new List<uint>(factors.x + 1);
            for (uint v = 0u; v < numVerts; v++)
            {
                uint encoded = table.VertsAndIndexes[(int)(tableOffset + v)];
                uint bx = encoded & 0xFFFFu;
                uint by = encoded >> 16;
                uint bz = VividTessellationTable.BarycentricMax - bx - by;
                if (bz == 0u)
                    coords.Add(bx);
            }
            coords.Sort();
            return coords;
        }

        private static List<uint> ExtractEdge12Coords(VividTessellationTable table, int3 factors)
        {
            int pattern = VividTessellationTable.GetPatternIndex(factors);
            uint2 entry = table.OffsetTable[pattern];
            uint tableOffset = entry.x;
            uint numVerts = (entry.y >> 13) & 0x1FFu;
            var coords = new List<uint>(factors.y + 1);
            for (uint v = 0u; v < numVerts; v++)
            {
                uint encoded = table.VertsAndIndexes[(int)(tableOffset + v)];
                uint bx = encoded & 0xFFFFu;
                uint by = encoded >> 16;
                if (bx == 0u)
                    coords.Add(by);
            }
            coords.Sort();
            return coords;
        }

        private static List<uint> ExtractEdge20Coords(VividTessellationTable table, int3 factors)
        {
            int pattern = VividTessellationTable.GetPatternIndex(factors);
            uint2 entry = table.OffsetTable[pattern];
            uint tableOffset = entry.x;
            uint numVerts = (entry.y >> 13) & 0x1FFu;
            var coords = new List<uint>(factors.z + 1);
            for (uint v = 0u; v < numVerts; v++)
            {
                uint encoded = table.VertsAndIndexes[(int)(tableOffset + v)];
                uint bx = encoded & 0xFFFFu;
                uint by = encoded >> 16;
                uint bz = VividTessellationTable.BarycentricMax - bx - by;
                if (by == 0u)
                    coords.Add(bz);
            }
            coords.Sort();
            return coords;
        }
    }
}
