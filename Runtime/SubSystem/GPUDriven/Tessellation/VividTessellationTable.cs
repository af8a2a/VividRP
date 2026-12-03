using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace VividRP.Runtime.GPUDriven
{
    /// <summary>
    /// Verbatim algorithmic port of Unreal Engine 5.7.4 <c>Nanite::FTessellationTable</c>
    /// (<c>Engine/Source/Runtime/Renderer/Private/Nanite/TessellationTable.cpp</c>).
    /// Precomputes crack-free triangle tessellation patterns for descending edge factors
    /// (<c>X >= Y >= Z</c>) in both Regular (<c>1..14</c>) and Immediate (<c>1..8</c>, 32-entry
    /// wave-cache constrained) tables.
    /// </summary>
    public sealed class VividTessellationTable
    {
        public const int TableSize = 14;              // NANITE_TESSELLATION_TABLE_SIZE
        public const int TablePO2Size = 16;           // NANITE_TESSELLATION_TABLE_PO2_SIZE
        public const int TableImmediateSize = 8;      // NANITE_TESSELLATION_TABLE_IMMEDIATE_SIZE
        public const int MaxPatchSplitLevels = 6;     // NANITE_TESSELLATION_MAX_PATCH_SPLIT_LEVELS
        public const uint PatchSplitArgCount = 8u;    // NANITE_PATCH_SPLIT_ARG_COUNT
        public const uint BarycentricMax = 1u << 15;  // 32768 (15-bit fixed-point barycentrics)

        private const int CacheWindowSize = 32;
        private const int TableCubeSize = TablePO2Size * TablePO2Size * TablePO2Size;

        // Exact weights from UE 5.7.4 TessellationTable.cpp (simulated annealing FIFO cache table).
        private static readonly short[] s_CacheWeightTable =
        {
            577, 616, 641, 512, 614, 635, 478, 651,
             65, 213, 719, 490, 213, 726, 863, 745,
            172, 939, 805, 885, 958, 1208, 1319, 1318,
            1475, 1779, 2342, 159, 2307, 1998, 1211, 932
        };

        private static VividTessellationTable s_SharedInstance;

        public static VividTessellationTable Shared => s_SharedInstance ??= new VividTessellationTable();

        public uint2[] OffsetTable { get; }

        public uint[] VertsAndIndexes { get; }

        private readonly List<uint> m_Verts = new(256);
        private readonly List<uint> m_Indexes = new(512);
        private readonly List<uint> m_VertsAndIndexesList = new(65536);

        public VividTessellationTable()
        {
            OffsetTable = new uint2[2 * TableCubeSize];

            // Regular tessellation table (1..14, descending X >= Y >= Z)
            for (int tessFactorZ = 1; tessFactorZ <= TableSize; tessFactorZ++)
            {
                for (int tessFactorY = tessFactorZ; tessFactorY <= TableSize; tessFactorY++)
                {
                    for (int tessFactorX = tessFactorY; tessFactorX <= TableSize; tessFactorX++)
                    {
                        var tessFactors = new int3(tessFactorX, tessFactorY, tessFactorZ);
                        AddPatch(tessFactors);
                        AddToVertsAndIndices(false, tessFactors);
                    }
                }
            }

            // Immediate-mode tessellation table (1..8, 32-lane wave-cache constrained)
            for (int tessFactorZ = 1; tessFactorZ <= TableImmediateSize; tessFactorZ++)
            {
                for (int tessFactorY = tessFactorZ; tessFactorY <= TableImmediateSize; tessFactorY++)
                {
                    for (int tessFactorX = tessFactorY; tessFactorX <= TableImmediateSize; tessFactorX++)
                    {
                        var tessFactors = new int3(tessFactorX, tessFactorY, tessFactorZ);
                        AddPatch(tessFactors);
                        ConstrainToCacheWindow();
                        ConstrainForImmediateTessellation();
                        AddToVertsAndIndices(true, tessFactors);
                    }
                }
            }

            VertsAndIndexes = m_VertsAndIndexesList.ToArray();
            m_VertsAndIndexesList.Clear();
            m_Verts.Clear();
            m_Indexes.Clear();
        }

        public static int GetPatternIndex(int3 tessFactors)
        {
            if (tessFactors.x < tessFactors.y) (tessFactors.x, tessFactors.y) = (tessFactors.y, tessFactors.x);
            if (tessFactors.x < tessFactors.z) (tessFactors.x, tessFactors.z) = (tessFactors.z, tessFactors.x);
            if (tessFactors.y < tessFactors.z) (tessFactors.y, tessFactors.z) = (tessFactors.z, tessFactors.y);

            return (tessFactors.x - 1)
                 + (tessFactors.y - 1) * TablePO2Size
                 + (tessFactors.z - 1) * TablePO2Size * TablePO2Size;
        }

        public uint GetTableOffset(int pattern, bool immediate = false)
        {
            int idx = (immediate ? TableCubeSize : 0) + (pattern & 0xFFF);
            return OffsetTable[idx].x;
        }

        public uint GetNumVerts(int pattern, bool immediate = false)
        {
            int idx = (immediate ? TableCubeSize : 0) + (pattern & 0xFFF);
            return (OffsetTable[idx].y >> 13) & 0x1FFu;
        }

        public uint GetNumTris(int pattern, bool immediate = false)
        {
            int idx = (immediate ? TableCubeSize : 0) + (pattern & 0xFFF);
            return OffsetTable[idx].y >> 22;
        }

        public static int3 UnpackBarycentricsFixed(uint encoded)
        {
            int x = (int)(encoded & 0xFFFFu);
            int y = (int)(encoded >> 16);
            int z = (int)BarycentricMax - x - y;
            return new int3(x, y, z);
        }

        public static uint EncodeBarycentrics(float3 barycentrics)
        {
            float3 b = math.round(barycentrics * BarycentricMax);
            if (b.x > math.max(b.y, b.z))
                b.x = BarycentricMax - b.y - b.z;
            else if (b.y > b.z)
                b.y = BarycentricMax - b.x - b.z;
            else
                b.z = BarycentricMax - b.x - b.y;

            uint x = (uint)math.clamp((int)b.x, 0, (int)BarycentricMax);
            uint y = (uint)math.clamp((int)b.y, 0, (int)BarycentricMax);
            return x | (y << 16);
        }

        public static float3 DecodeBarycentrics(uint encoded)
        {
            float x = (encoded & 0xFFFFu) / (float)BarycentricMax;
            float y = (encoded >> 16) / (float)BarycentricMax;
            return new float3(x, y, 1.0f - x - y);
        }

        // Exact UE 5.7.4 TriangleUtil.h Barycentric::LengthSquared
        internal static float BarycentricLengthSquared(float3 b0, float3 b1, float3 edgeLengthsSqr)
        {
            float3 disp = b0 - b1;
            return -disp.x * disp.y * edgeLengthsSqr.x
                   - disp.y * disp.z * edgeLengthsSqr.y
                   - disp.z * disp.x * edgeLengthsSqr.z;
        }

        // Exact UE 5.7.4 TessellationTable.cpp SnapAtEdges:
        // Snapping toward min barycentric guarantees mirrored snapping on shared edges of adjacent patches.
        internal static void SnapAtEdges(ref int3 barycentrics, int3 tessFactors)
        {
            for (int i = 0; i < 3; i++)
            {
                int e0 = i;
                int e1 = (1 << e0) & 3;
                if (barycentrics[e0] + barycentrics[e1] == (int)BarycentricMax)
                {
                    int minIndex = barycentrics[e0] < barycentrics[e1] ? e0 : e1;
                    int maxIndex = barycentrics[e0] >= barycentrics[e1] ? e0 : e1;

                    uint snapped = ((uint)barycentrics[minIndex] * (uint)tessFactors[i] + (BarycentricMax / 2u) - 1u)
                                   & ~(BarycentricMax - 1u);
                    barycentrics[minIndex] = (int)(snapped / (uint)tessFactors[i]);
                    barycentrics[maxIndex] = (int)BarycentricMax - barycentrics[minIndex];
                }
            }
        }

        private void AddPatch(int3 tessFactors)
        {
            m_Verts.Clear();
            m_Indexes.Clear();

            var mesh = new TessPatchMesh();
            if (tessFactors.x == tessFactors.z)
                BuildUniform(mesh, tessFactors.x);
            else
                BuildRemeshed(mesh, tessFactors);

            mesh.Compact(out List<double3> verts, out List<int3> tris);

            for (int vi = 0; vi < verts.Count; vi++)
            {
                double3 v = verts[vi];
                int3 b = new(
                    (int)Math.Round(math.clamp(v.x, 0.0, 1.0) * BarycentricMax, MidpointRounding.AwayFromZero),
                    (int)Math.Round(math.clamp(v.y, 0.0, 1.0) * BarycentricMax, MidpointRounding.AwayFromZero),
                    (int)Math.Round(math.clamp(v.z, 0.0, 1.0) * BarycentricMax, MidpointRounding.AwayFromZero));

                int e0 = Max3Index(b.x, b.y, b.z);
                int e1 = (1 << e0) & 3;
                int e2 = (1 << e1) & 3;
                b[e0] = (int)BarycentricMax - b[e1] - b[e2];

                SnapAtEdges(ref b, tessFactors);
                m_Verts.Add((uint)b.x | ((uint)b.y << 16));
            }

            for (int ti = 0; ti < tris.Count; ti++)
            {
                int3 t = tris[ti];
                m_Indexes.Add((uint)t.x | ((uint)t.y << 10) | ((uint)t.z << 20));
            }
        }

        // Exact UE 5.7.4 FTessellatedPatch::Uniform
        private static void BuildUniform(TessPatchMesh mesh, int factor)
        {
            uint numVerts = (uint)(((factor + 1) * (factor + 2)) / 2);
            uint numTris = (uint)(factor * factor);

            for (uint vertIndex = 0; vertIndex < numVerts; vertIndex++)
            {
                uint vertRow = (uint)math.floor(math.sqrt(vertIndex * 8.0f + 1.0f) * 0.5f - 0.5f);
                uint vertCol = vertIndex - (vertRow * (vertRow + 1u)) / 2u;

                double3 b = new(
                    (factor - (int)vertRow) / (double)factor,
                    vertCol / (double)factor,
                    ((int)vertRow - (int)vertCol) / (double)factor);
                mesh.AppendVertex(b);
            }

            for (uint triIndex = 0; triIndex < numTris; triIndex++)
            {
                uint triRow = (uint)math.floor(math.sqrt((float)triIndex));
                uint triCol = triIndex - triRow * triRow;
                uint flipTri = triCol & 1u;
                uint vertCol = triCol >> 1;

                uint r0 = triRow, c0 = vertCol;
                uint r1 = triRow + 1u - flipTri, c1 = vertCol + 1u;
                uint r2 = triRow + 1u, c2 = vertCol + flipTri;

                int i0 = (int)(c0 + (r0 * (r0 + 1u)) / 2u);
                int i1 = (int)(c1 + (r1 * (r1 + 1u)) / 2u);
                int i2 = (int)(c2 + (r2 * (r2 + 1u)) / 2u);
                mesh.AppendTriangle(i0, i1, i2);
            }
        }

        // Exact UE 5.7.4 FTessellatedPatch::Remesh + ProcessEdge
        private static void BuildRemeshed(TessPatchMesh mesh, int3 tessFactors)
        {
            int v0 = mesh.AppendVertex(new double3(1.0, 0.0, 0.0));
            int v1 = mesh.AppendVertex(new double3(0.0, 1.0, 0.0));
            int v2 = mesh.AppendVertex(new double3(0.0, 0.0, 1.0));
            mesh.AppendTriangle(v0, v1, v2);

            float3 edgeLengthsSqr = new(
                tessFactors.x * tessFactors.x,
                tessFactors.y * tessFactors.y,
                tessFactors.z * tessFactors.z);

            const int remeshIterations = 64;
            const int moduloPrime = 31337;
            var relaxed = new List<double3>(256);

            for (int k = 0; k < remeshIterations; k++)
            {
                int maxEdgeId = mesh.EdgeCount;
                if (maxEdgeId > 0)
                {
                    int startIndex = k % maxEdgeId;
                    int edgeIndex = startIndex;
                    do
                    {
                        if (mesh.IsEdgeAlive(edgeIndex))
                            ProcessEdge(mesh, edgeIndex, edgeLengthsSqr);

                        edgeIndex = (edgeIndex + moduloPrime) % maxEdgeId;
                    } while (edgeIndex != startIndex);
                }

                relaxed.Clear();
                for (int vi = 0; vi < mesh.VertexCount; vi++)
                {
                    double3 p = mesh.GetVertex(vi);
                    if (mesh.IsVertexAlive(vi) && !mesh.IsBoundaryVertex(vi))
                    {
                        p = mesh.GetOneRingCentroid(vi);
                    }
                    relaxed.Add(p);
                }

                for (int vi = 0; vi < mesh.VertexCount; vi++)
                {
                    if (mesh.IsVertexAlive(vi))
                        mesh.SetVertex(vi, relaxed[vi]);
                }
            }
        }

        private static void ProcessEdge(TessPatchMesh mesh, int edgeIndex, float3 edgeLengthsSqr)
        {
            const float minEdgeLength = 0.66f;
            const float maxEdgeLength = 1.33f;

            mesh.GetEdgeVerts(edgeIndex, out int ev0, out int ev1);
            float3 p0 = (float3)mesh.GetVertex(ev0);
            float3 p1 = (float3)mesh.GetVertex(ev1);
            float edgeLengthSqr = BarycentricLengthSquared(p0, p1, edgeLengthsSqr);

            bool bBoundary0 = mesh.IsBoundaryVertex(ev0);
            bool bBoundary1 = mesh.IsBoundaryVertex(ev1);
            bool bBoundaryEdge = mesh.IsBoundaryEdge(edgeIndex);

            if ((bBoundaryEdge || !bBoundary0 || !bBoundary1) && edgeLengthSqr < minEdgeLength * minEdgeLength)
            {
                int iKeep = ev0;
                int iRemove = ev1;
                double collapseT = 0.5;
                if (bBoundary0)
                {
                    iKeep = ev0;
                    iRemove = ev1;
                    collapseT = 0.0;
                }
                if (bBoundary1)
                {
                    iKeep = ev1;
                    iRemove = ev0;
                    collapseT = 0.0;
                }

                if (mesh.TryCollapseEdge(edgeIndex, iKeep, iRemove, collapseT))
                    return;
            }

            if (!bBoundaryEdge)
            {
                if (mesh.TryGetEdgeOpposingVerts(edgeIndex, out int o0, out int o1))
                {
                    float3 po0 = (float3)mesh.GetVertex(o0);
                    float3 po1 = (float3)mesh.GetVertex(o1);
                    float flipDistSqr = BarycentricLengthSquared(po0, po1, edgeLengthsSqr);
                    if (flipDistSqr < 0.9f * edgeLengthSqr)
                    {
                        if (mesh.TryFlipEdge(edgeIndex))
                            return;
                    }
                }
            }

            if (edgeLengthSqr > maxEdgeLength * maxEdgeLength)
            {
                double splitT = 0.5;
                if (bBoundaryEdge)
                {
                    float edgeLength = math.sqrt(math.max(edgeLengthSqr, 0.0f));
                    float numEdgeSplits = math.floor(edgeLength + 0.5f);
                    if (numEdgeSplits >= 2.0f)
                    {
                        float halfSplit = math.floor(numEdgeSplits / 2.0f);
                        splitT = halfSplit / numEdgeSplits;
                    }
                }

                mesh.TrySplitEdge(edgeIndex, splitT);
            }
        }

        // Exact UE 5.7.4 FTessellationTable::ConstrainToCacheWindow
        private void ConstrainToCacheWindow()
        {
            int numOldVertices = m_Verts.Count;
            int numOldTriangles = m_Indexes.Count;
            const int maxNumTris = 16 * 16;
            const int maxTrianglesInDwords = (maxNumTris + 31) / 32;

            var vertexToTriangleMasks = new uint[numOldVertices, maxTrianglesInDwords];
            for (int i = 0; i < numOldTriangles; i++)
            {
                int i0 = (int)(m_Indexes[i] & 1023u);
                int i1 = (int)((m_Indexes[i] >> 10) & 1023u);
                int i2 = (int)((m_Indexes[i] >> 20) & 1023u);
                vertexToTriangleMasks[i0, i >> 5] |= 1u << (i & 31);
                vertexToTriangleMasks[i1, i >> 5] |= 1u << (i & 31);
                vertexToTriangleMasks[i2, i >> 5] |= 1u << (i & 31);
            }

            var trianglesEnabled = new uint[maxTrianglesInDwords];
            var trianglesTouched = new uint[maxTrianglesInDwords];
            int dwordEnd = numOldTriangles / 32;
            int bitEnd = numOldTriangles & 31;
            for (int d = 0; d < dwordEnd; d++) trianglesEnabled[d] = 0xFFFFFFFFu;
            if (bitEnd != 0) trianglesEnabled[dwordEnd] = (1u << bitEnd) - 1u;

            var oldToNewVertex = new ushort[numOldVertices];
            for (int i = 0; i < numOldVertices; i++) oldToNewVertex[i] = 0xFFFF;

            var newVerts = new List<uint>(numOldVertices + 16);
            var newIndexes = new uint[numOldTriangles];
            int numNewTriangles = 0;

            int ScoreVertex(int oldVertex)
            {
                ushort newIdx = oldToNewVertex[oldVertex];
                if (newIdx != 0xFFFF)
                {
                    int cachePos = (newVerts.Count - 1) - newIdx;
                    if (cachePos >= 0 && cachePos < CacheWindowSize)
                        return s_CacheWeightTable[cachePos];
                }
                return 0;
            }

            while (true)
            {
                int nextTri = -1;
                int nextScore = 0;

                for (int d = 0; d < maxTrianglesInDwords; d++)
                {
                    uint mask = trianglesTouched[d] & trianglesEnabled[d];
                    while (mask != 0u)
                    {
                        int bit = math.tzcnt(mask);
                        mask &= mask - 1u;
                        int triIdx = (d << 5) + bit;
                        uint packed = m_Indexes[triIdx];
                        int score = ScoreVertex((int)(packed & 1023u))
                                  + ScoreVertex((int)((packed >> 10) & 1023u))
                                  + ScoreVertex((int)((packed >> 20) & 1023u));
                        if (score > nextScore)
                        {
                            nextTri = triIdx;
                            nextScore = score;
                        }
                    }
                }

                if (nextTri < 0)
                {
                    for (int d = 0; d < maxTrianglesInDwords; d++)
                    {
                        uint mask = trianglesEnabled[d];
                        if (mask != 0u)
                        {
                            nextTri = (d << 5) + math.tzcnt(mask);
                            break;
                        }
                    }
                    if (nextTri < 0)
                        break;
                }

                uint triPacked = m_Indexes[nextTri];
                int o0 = (int)(triPacked & 1023u);
                int o1 = (int)((triPacked >> 10) & 1023u);
                int o2 = (int)((triPacked >> 20) & 1023u);

                for (int d = 0; d < maxTrianglesInDwords; d++)
                {
                    trianglesTouched[d] |= vertexToTriangleMasks[o0, d];
                    trianglesTouched[d] |= vertexToTriangleMasks[o1, d];
                    trianglesTouched[d] |= vertexToTriangleMasks[o2, d];
                }

                int n0 = oldToNewVertex[o0];
                int n1 = oldToNewVertex[o1];
                int n2 = oldToNewVertex[o2];
                int numNew = (n0 == 0xFFFF ? 1 : 0) + (n1 == 0xFFFF ? 1 : 0) + (n2 == 0xFFFF ? 1 : 0);
                int testNumNewVerts = newVerts.Count + numNew;

                while (true)
                {
                    if (n0 != 0xFFFF && testNumNewVerts - n0 >= CacheWindowSize) { n0 = 0xFFFF; testNumNewVerts++; continue; }
                    if (n1 != 0xFFFF && testNumNewVerts - n1 >= CacheWindowSize) { n1 = 0xFFFF; testNumNewVerts++; continue; }
                    if (n2 != 0xFFFF && testNumNewVerts - n2 >= CacheWindowSize) { n2 = 0xFFFF; testNumNewVerts++; continue; }
                    break;
                }

                if (n0 == 0xFFFF) { n0 = newVerts.Count; newVerts.Add(m_Verts[o0]); }
                oldToNewVertex[o0] = (ushort)n0;
                if (n1 == 0xFFFF) { n1 = newVerts.Count; newVerts.Add(m_Verts[o1]); }
                oldToNewVertex[o1] = (ushort)n1;
                if (n2 == 0xFFFF) { n2 = newVerts.Count; newVerts.Add(m_Verts[o2]); }
                oldToNewVertex[o2] = (ushort)n2;

                int3 nTri = new(n0, n1, n2);
                int i0 = Min3Index(n0, n1, n2);
                int i1 = (1 << i0) & 3;
                int i2 = (1 << i1) & 3;

                newIndexes[numNewTriangles++] = (uint)nTri[i0] | ((uint)nTri[i1] << 10) | ((uint)nTri[i2] << 20);
                trianglesEnabled[nextTri >> 5] &= ~(1u << (nextTri & 31));
            }

            m_Verts.Clear();
            m_Verts.AddRange(newVerts);
            m_Indexes.Clear();
            for (int i = 0; i < numNewTriangles; i++) m_Indexes.Add(newIndexes[i]);
        }

        // Exact UE 5.7.4 FTessellationTable::ConstrainForImmediateTessellation
        private void ConstrainForImmediateTessellation()
        {
            int numOldVerts = m_Verts.Count;
            int numOldTris = m_Indexes.Count;
            const ushort invalidVert = 0xFFFF;

            var oldToNew = new ushort[numOldVerts];
            for (int i = 0; i < numOldVerts; i++) oldToNew[i] = invalidVert;

            var newVerts = new List<uint>(numOldTris + 4);
            var newTris = new List<uint>(numOldTris + 4);

            for (int oldTriIndex = 0; oldTriIndex < numOldTris; oldTriIndex++)
            {
                uint indexData = m_Indexes[oldTriIndex];
                int index0 = (int)(indexData & 0x3FFu);
                int index1 = (int)((indexData >> 10) & 0x3FFu);
                int index2 = (int)(indexData >> 20);

                int numAddedVerts = 0;
                while (true)
                {
                    if (oldToNew[index0] == invalidVert || newVerts.Count - oldToNew[index0] > 32)
                    {
                        oldToNew[index0] = (ushort)newVerts.Count;
                        newVerts.Add(m_Verts[index0]);
                        numAddedVerts++;
                        continue;
                    }
                    if (oldToNew[index1] == invalidVert || newVerts.Count - oldToNew[index1] > 32)
                    {
                        oldToNew[index1] = (ushort)newVerts.Count;
                        newVerts.Add(m_Verts[index1]);
                        numAddedVerts++;
                        continue;
                    }
                    if (oldToNew[index2] == invalidVert || newVerts.Count - oldToNew[index2] > 32)
                    {
                        oldToNew[index2] = (ushort)newVerts.Count;
                        newVerts.Add(m_Verts[index2]);
                        numAddedVerts++;
                        continue;
                    }
                    if (numAddedVerts == 0)
                    {
                        uint data = newVerts[oldToNew[index0]];
                        oldToNew[index0] = (ushort)newVerts.Count;
                        newVerts.Add(data);
                        numAddedVerts++;
                        continue;
                    }
                    break;
                }

                for (int i = 0; i + 1 < numAddedVerts; i++)
                {
                    uint degIdx = (uint)(newVerts.Count - numAddedVerts);
                    newTris.Add((degIdx << 20) | (degIdx << 10) | degIdx);
                }

                uint a = oldToNew[index0];
                uint b = oldToNew[index1];
                uint c = oldToNew[index2];
                while (b > a || c > a)
                {
                    uint tmp = a;
                    a = b;
                    b = c;
                    c = tmp;
                }
                newTris.Add((c << 20) | (b << 10) | a);
            }

            m_Verts.Clear();
            m_Verts.AddRange(newVerts);
            m_Indexes.Clear();
            m_Indexes.AddRange(newTris);
        }

        private void AddToVertsAndIndices(bool immediate, int3 tessFactors)
        {
            int index = (tessFactors.z - 1) * TablePO2Size * TablePO2Size
                      + (tessFactors.y - 1) * TablePO2Size
                      + (tessFactors.x - 1);
            if (immediate)
                index += TableCubeSize;

            uint numVerts = (uint)m_Verts.Count;
            uint numTris = (uint)m_Indexes.Count;

            OffsetTable[index] = new uint2(
                (uint)m_VertsAndIndexesList.Count,
                (numVerts << 13) | (numTris << 22));

            m_VertsAndIndexesList.AddRange(m_Verts);
            m_VertsAndIndexesList.AddRange(m_Indexes);
            m_Verts.Clear();
            m_Indexes.Clear();
        }

        private static int Max3Index(int a, int b, int c)
        {
            if (a >= b && a >= c) return 0;
            return b >= c ? 1 : 2;
        }

        private static int Min3Index(int a, int b, int c)
        {
            if (a <= b && a <= c) return 0;
            return b <= c ? 1 : 2;
        }

        /// <summary>
        /// Minimal topological 2D barycentric patch mesh supporting SplitEdge, CollapseEdge,
        /// FlipEdge, boundary queries, and one-ring centroid relaxation for <see cref="BuildRemeshed"/>.
        /// </summary>
        private sealed class TessPatchMesh
        {
            private struct Edge
            {
                public int V0;
                public int V1;
                public int T0;
                public int T1;
                public bool Alive;
            }

            private struct Tri
            {
                public int V0;
                public int V1;
                public int V2;
                public bool Alive;
            }

            private readonly List<double3> m_Vertices = new(160);
            private readonly List<bool> m_VertexAlive = new(160);
            private readonly List<Tri> m_Tris = new(256);
            private readonly List<Edge> m_Edges = new(384);
            private readonly Dictionary<ulong, int> m_EdgeMap = new(384);

            public int VertexCount => m_Vertices.Count;
            public int EdgeCount => m_Edges.Count;

            public bool IsVertexAlive(int v) => (uint)v < (uint)m_VertexAlive.Count && m_VertexAlive[v];
            public bool IsEdgeAlive(int e) => (uint)e < (uint)m_Edges.Count && m_Edges[e].Alive;
            public double3 GetVertex(int v) => m_Vertices[v];
            public void SetVertex(int v, double3 p) => m_Vertices[v] = p;

            public void GetEdgeVerts(int e, out int v0, out int v1)
            {
                Edge edge = m_Edges[e];
                v0 = edge.V0;
                v1 = edge.V1;
            }

            public int AppendVertex(double3 pos)
            {
                int id = m_Vertices.Count;
                m_Vertices.Add(pos);
                m_VertexAlive.Add(true);
                return id;
            }

            public int AppendTriangle(int v0, int v1, int v2)
            {
                int tid = m_Tris.Count;
                m_Tris.Add(new Tri { V0 = v0, V1 = v1, V2 = v2, Alive = true });
                AttachEdge(v0, v1, tid);
                AttachEdge(v1, v2, tid);
                AttachEdge(v2, v0, tid);
                return tid;
            }

            public bool IsBoundaryEdge(int e)
            {
                Edge edge = m_Edges[e];
                return edge.Alive && (edge.T0 < 0 || edge.T1 < 0);
            }

            public bool IsBoundaryVertex(int v)
            {
                if (!IsVertexAlive(v)) return false;
                // Corners (0, 1, 2) and any vertex on a single-triangle edge are boundary.
                for (int i = 0; i < m_Edges.Count; i++)
                {
                    Edge e = m_Edges[i];
                    if (e.Alive && (e.V0 == v || e.V1 == v) && (e.T0 < 0 || e.T1 < 0))
                        return true;
                }
                return false;
            }

            private bool IsPatchCorner(int v) => v == 0 || v == 1 || v == 2;

            public double3 GetOneRingCentroid(int v)
            {
                double3 sum = double3.zero;
                int count = 0;
                for (int i = 0; i < m_Edges.Count; i++)
                {
                    Edge e = m_Edges[i];
                    if (!e.Alive) continue;
                    if (e.V0 == v) { sum += m_Vertices[e.V1]; count++; }
                    else if (e.V1 == v) { sum += m_Vertices[e.V0]; count++; }
                }
                return count > 0 ? sum / count : m_Vertices[v];
            }

            public bool TryGetEdgeOpposingVerts(int e, out int o0, out int o1)
            {
                o0 = -1;
                o1 = -1;
                Edge edge = m_Edges[e];
                if (!edge.Alive || edge.T0 < 0 || edge.T1 < 0)
                    return false;
                o0 = GetOpposingVert(edge.T0, edge.V0, edge.V1);
                o1 = GetOpposingVert(edge.T1, edge.V0, edge.V1);
                return o0 >= 0 && o1 >= 0 && o0 != o1;
            }

            public bool TrySplitEdge(int edgeIndex, double t)
            {
                Edge edge = m_Edges[edgeIndex];
                if (!edge.Alive) return false;

                int a = edge.V0;
                int b = edge.V1;
                int t0 = edge.T0;
                int t1 = edge.T1;
                double3 newPos = math.lerp(m_Vertices[a], m_Vertices[b], t);
                int m = AppendVertex(newPos);

                if (t0 >= 0)
                {
                    int c = GetOpposingVert(t0, a, b);
                    bool abForward = HasDirectedEdge(t0, a, b);
                    RemoveTriangle(t0);
                    if (abForward)
                    {
                        AppendTriangle(a, m, c);
                        AppendTriangle(m, b, c);
                    }
                    else
                    {
                        AppendTriangle(b, m, c);
                        AppendTriangle(m, a, c);
                    }
                }

                if (t1 >= 0)
                {
                    int d = GetOpposingVert(t1, a, b);
                    bool abForward = HasDirectedEdge(t1, a, b);
                    RemoveTriangle(t1);
                    if (abForward)
                    {
                        AppendTriangle(a, m, d);
                        AppendTriangle(m, b, d);
                    }
                    else
                    {
                        AppendTriangle(b, m, d);
                        AppendTriangle(m, a, d);
                    }
                }

                return true;
            }

            public bool TryFlipEdge(int edgeIndex)
            {
                Edge edge = m_Edges[edgeIndex];
                if (!edge.Alive || edge.T0 < 0 || edge.T1 < 0) return false;

                int a = edge.V0;
                int b = edge.V1;
                int t0 = edge.T0;
                int t1 = edge.T1;
                int c = GetOpposingVert(t0, a, b);
                int d = GetOpposingVert(t1, a, b);
                if (c < 0 || d < 0 || c == d) return false;
                if (FindEdge(c, d) >= 0) return false;

                // Ensure consistent orientation & positive area in barycentric 2D projection (x, y).
                bool t0Forward = HasDirectedEdge(t0, a, b);
                int u0 = t0Forward ? a : b;
                int u1 = t0Forward ? b : a;
                // Old tris: (u0, u1, c) and (u1, u0, d). New tris: (u0, d, c) and (d, u1, c).
                if (BarySignedArea2D(m_Vertices[u0], m_Vertices[d], m_Vertices[c]) <= 1e-12
                    || BarySignedArea2D(m_Vertices[d], m_Vertices[u1], m_Vertices[c]) <= 1e-12)
                {
                    return false;
                }

                RemoveTriangle(t0);
                RemoveTriangle(t1);
                AppendTriangle(u0, d, c);
                AppendTriangle(d, u1, c);
                return true;
            }

            public bool TryCollapseEdge(int edgeIndex, int keepV, int removeV, double collapseT)
            {
                Edge edge = m_Edges[edgeIndex];
                if (!edge.Alive) return false;
                if (IsPatchCorner(removeV)) return false;

                bool keepBoundary = IsBoundaryVertex(keepV);
                bool removeBoundary = IsBoundaryVertex(removeV);
                bool boundaryEdge = edge.T0 < 0 || edge.T1 < 0;
                if (removeBoundary && !boundaryEdge) return false;
                if (keepBoundary && removeBoundary && !boundaryEdge) return false;

                // Link condition: common neighbors of keepV and removeV must equal the 1 or 2 opposing verts of edge.
                int opp0 = edge.T0 >= 0 ? GetOpposingVert(edge.T0, keepV, removeV) : -1;
                int opp1 = edge.T1 >= 0 ? GetOpposingVert(edge.T1, keepV, removeV) : -1;
                for (int i = 0; i < m_Edges.Count; i++)
                {
                    Edge e = m_Edges[i];
                    if (!e.Alive) continue;
                    int other = e.V0 == removeV ? e.V1 : (e.V1 == removeV ? e.V0 : -1);
                    if (other < 0 || other == keepV || other == opp0 || other == opp1) continue;
                    if (FindEdge(keepV, other) >= 0) return false;
                }

                double3 newKeepPos = math.lerp(m_Vertices[keepV], m_Vertices[removeV], collapseT);

                // Verify no surviving triangle flips orientation or becomes degenerate.
                for (int ti = 0; ti < m_Tris.Count; ti++)
                {
                    Tri tri = m_Tris[ti];
                    if (!tri.Alive) continue;
                    bool hasKeep = tri.V0 == keepV || tri.V1 == keepV || tri.V2 == keepV;
                    bool hasRem = tri.V0 == removeV || tri.V1 == removeV || tri.V2 == removeV;
                    if (!hasKeep && !hasRem) continue;
                    if (hasKeep && hasRem) continue; // removed triangle

                    double3 p0 = (tri.V0 == keepV || tri.V0 == removeV) ? newKeepPos : m_Vertices[tri.V0];
                    double3 p1 = (tri.V1 == keepV || tri.V1 == removeV) ? newKeepPos : m_Vertices[tri.V1];
                    double3 p2 = (tri.V2 == keepV || tri.V2 == removeV) ? newKeepPos : m_Vertices[tri.V2];
                    if (BarySignedArea2D(p0, p1, p2) <= 1e-12)
                        return false;
                }

                // Collect affected triangles and rebuild cleanly.
                var toRemove = new List<int>(8);
                var toAdd = new List<int3>(8);
                for (int ti = 0; ti < m_Tris.Count; ti++)
                {
                    Tri tri = m_Tris[ti];
                    if (!tri.Alive) continue;
                    bool hasKeep = tri.V0 == keepV || tri.V1 == keepV || tri.V2 == keepV;
                    bool hasRem = tri.V0 == removeV || tri.V1 == removeV || tri.V2 == removeV;
                    if (!hasRem) continue;
                    toRemove.Add(ti);
                    if (!hasKeep)
                    {
                        int nv0 = tri.V0 == removeV ? keepV : tri.V0;
                        int nv1 = tri.V1 == removeV ? keepV : tri.V1;
                        int nv2 = tri.V2 == removeV ? keepV : tri.V2;
                        toAdd.Add(new int3(nv0, nv1, nv2));
                    }
                }

                m_Vertices[keepV] = newKeepPos;
                for (int i = 0; i < toRemove.Count; i++) RemoveTriangle(toRemove[i]);
                for (int i = 0; i < toAdd.Count; i++) AppendTriangle(toAdd[i].x, toAdd[i].y, toAdd[i].z);
                m_VertexAlive[removeV] = false;
                return true;
            }

            public void Compact(out List<double3> outVerts, out List<int3> outTris)
            {
                outVerts = new List<double3>(m_Vertices.Count);
                outTris = new List<int3>(m_Tris.Count);
                var remap = new int[m_Vertices.Count];
                for (int i = 0; i < remap.Length; i++) remap[i] = -1;

                for (int i = 0; i < m_Vertices.Count; i++)
                {
                    if (m_VertexAlive[i])
                    {
                        remap[i] = outVerts.Count;
                        outVerts.Add(m_Vertices[i]);
                    }
                }

                for (int i = 0; i < m_Tris.Count; i++)
                {
                    Tri tri = m_Tris[i];
                    if (!tri.Alive) continue;
                    outTris.Add(new int3(remap[tri.V0], remap[tri.V1], remap[tri.V2]));
                }
            }

            private static double BarySignedArea2D(double3 a, double3 b, double3 c)
            {
                return (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            }

            private static ulong MakeEdgeKey(int a, int b)
            {
                uint lo = (uint)math.min(a, b);
                uint hi = (uint)math.max(a, b);
                return ((ulong)hi << 32) | lo;
            }

            private int FindEdge(int a, int b)
            {
                return m_EdgeMap.TryGetValue(MakeEdgeKey(a, b), out int id) && m_Edges[id].Alive ? id : -1;
            }

            private void AttachEdge(int a, int b, int tid)
            {
                ulong key = MakeEdgeKey(a, b);
                if (m_EdgeMap.TryGetValue(key, out int id) && m_Edges[id].Alive)
                {
                    Edge e = m_Edges[id];
                    if (e.T0 < 0) e.T0 = tid;
                    else e.T1 = tid;
                    m_Edges[id] = e;
                }
                else
                {
                    int newId = m_Edges.Count;
                    m_Edges.Add(new Edge
                    {
                        V0 = math.min(a, b),
                        V1 = math.max(a, b),
                        T0 = tid,
                        T1 = -1,
                        Alive = true,
                    });
                    m_EdgeMap[key] = newId;
                }
            }

            private void DetachEdge(int a, int b, int tid)
            {
                ulong key = MakeEdgeKey(a, b);
                if (!m_EdgeMap.TryGetValue(key, out int id)) return;
                Edge e = m_Edges[id];
                if (e.T0 == tid) e.T0 = e.T1;
                e.T1 = -1;
                if (e.T0 < 0)
                {
                    e.Alive = false;
                    m_EdgeMap.Remove(key);
                }
                m_Edges[id] = e;
            }

            private void RemoveTriangle(int tid)
            {
                Tri tri = m_Tris[tid];
                if (!tri.Alive) return;
                tri.Alive = false;
                m_Tris[tid] = tri;
                DetachEdge(tri.V0, tri.V1, tid);
                DetachEdge(tri.V1, tri.V2, tid);
                DetachEdge(tri.V2, tri.V0, tid);
            }

            private int GetOpposingVert(int tid, int a, int b)
            {
                Tri tri = m_Tris[tid];
                if (tri.V0 != a && tri.V0 != b) return tri.V0;
                if (tri.V1 != a && tri.V1 != b) return tri.V1;
                return tri.V2;
            }

            private bool HasDirectedEdge(int tid, int a, int b)
            {
                Tri tri = m_Tris[tid];
                return (tri.V0 == a && tri.V1 == b)
                    || (tri.V1 == a && tri.V2 == b)
                    || (tri.V2 == a && tri.V0 == b);
            }
        }
    }
}
