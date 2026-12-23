using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    internal static partial class VividMeshletCollectionBuilder
    {
        internal static float AccumulateError(float previous, float local)
        {
            if (!math.isfinite(previous) || previous < 0f || !math.isfinite(local) || local < 0f)
                throw new ArgumentOutOfRangeException(nameof(local), "LOD errors must be finite and nonnegative.");
            // Keep the additive envelope. max(previous, local) from the reference is
            // monotone, but can underestimate successive displacements in one direction.
            // Zero-error/reclustering steps need no artificial object-space bias.
            double sum = (double) previous + local;
            float result = (float) sum;
            if ((double) result < sum || (local > 0f && previous > 0f && result == math.max(previous, local)))
                result = math.asfloat(math.asuint(result) + 1u);
            if (!math.isfinite(result)) throw new OverflowException("Accumulated LOD error exceeds FP32.");
            return result;
        }

        internal static unsafe float4 ComputeGroupBounds(NativeArray<float4> spheres)
        {
            if (spheres.Length == 0) throw new ArgumentException("A group must contain a sphere.", nameof(spheres));
            foreach (float4 sphere in spheres)
                if (!math.all(math.isfinite(sphere)) || sphere.w < 0f)
                    throw new ArgumentException("Group spheres must be finite with nonnegative radii.", nameof(spheres));
            float* data = (float*) spheres.GetUnsafeReadOnlyPtr();
            meshopt_Bounds merged = MeshOptimizerBindings.meshopt_computeSphereBounds(data, (nuint) spheres.Length, 16, data + 3, 16);
            float3 center = new(merged.Center[0], merged.Center[1], merged.Center[2]);
            if (!math.all(math.isfinite(center))) throw new OverflowException("Group sphere center exceeds FP32.");
            double radius = 0;
            foreach (float4 sphere in spheres)
            {
                double3 delta = (double3) center - (double3) sphere.xyz;
                double distance = math.length(delta);
                double required = distance == 0 ? sphere.w
                    : (distance + sphere.w) * (1.0 + 8.0 * 2.2204460492503131e-16);
                radius = Math.Max(radius, required);
            }
            float rounded = (float) radius;
            if ((double) rounded < radius) rounded = math.asfloat(math.asuint(rounded) + 1u);
            if (!math.isfinite(rounded)) throw new OverflowException("Group sphere radius exceeds FP32.");
            return new float4(center, rounded);
        }

        internal static unsafe float ComputeUVWeight(NativeArray<uint> indices, NativeArray<float> uv,
            uint offset, uint stride, float multiplier)
        {
            if (!uv.IsCreated || multiplier == 0f) return 0f;
            byte* data = (byte*) uv.GetUnsafeReadOnlyPtr() + offset;
            double area = 0;
            for (int i = 0; i < indices.Length; i += 3)
            {
                double2 a = *(float2*) (data + indices[i] * stride);
                double2 b = *(float2*) (data + indices[i + 1] * stride);
                double2 c = *(float2*) (data + indices[i + 2] * stride);
                if (!math.all(math.isfinite(a)) || !math.all(math.isfinite(b)) || !math.all(math.isfinite(c)))
                    throw new ArgumentException("UV coordinates must be finite.", nameof(uv));
                double2 ab = b - a, ac = c - a;
                area += Math.Abs(ab.x * ac.y - ab.y * ac.x) * 0.5;
            }
            // Degenerate/one-dimensional UV maps retain the explicit weight. Cap the
            // density factor for nearly degenerate UVs; the import multiplier remains explicit.
            double densityWeight = area > 0 ? Math.Min(1024.0, Math.Sqrt((indices.Length / 3.0) / area)) : 1.0;
            float weight = (float) (multiplier * densityWeight);
            if (!math.isfinite(weight)) throw new OverflowException("UV weight exceeds FP32.");
            return weight;
        }

        // Like vk_lod_clusters' clusterlod partition/lockBoundary: connectivity is based on
        // position, while group compaction retains the original vertex IDs (including seams).
        private static unsafe NativeArray<uint> CreatePositionRemap(
            in VividMeshOptimizer.VertexLayout layout,
            Allocator scratchAllocator = Allocator.Temp)
        {
            int vertexCount = layout.Vertices.Length * sizeof(float) / (int) layout.PositionStride;
            var remap = new NativeArray<uint>(vertexCount, scratchAllocator);
            MeshOptimizerBindings.meshopt_generatePositionRemap(
                (uint*) remap.GetUnsafePtr(),
                (float*) ((byte*) layout.Vertices.GetUnsafeReadOnlyPtr() + layout.PositionOffset),
                (nuint) vertexCount, layout.PositionStride);
            return remap;
        }

        private static unsafe NativeArray<NativeList<int>> GroupMeshlets(MeshLODNodeLevel level, int meshletsPerGroup,
            in VividMeshOptimizer.VertexLayout layout, NativeArray<uint> positionRemap, Allocator allocator)
        {
            Allocator scratchAllocator = allocator == Allocator.Persistent ? Allocator.Persistent : Allocator.Temp;
            int nodeCount = level.Nodes.Length;
            using var clusterIndices = new NativeList<uint>(scratchAllocator);
            var clusterCounts = new NativeArray<uint>(nodeCount, scratchAllocator);
            using var partitions = new NativeArray<uint>(nodeCount, scratchAllocator);
            for (int nodeIndex = 0; nodeIndex < nodeCount; nodeIndex++)
            {
                MeshLODNode node = level.Nodes[nodeIndex];
                VividMeshOptimizer.MeshletBuildResults build = level.MeshletsNodeLists[node.MeshletNodeListIndex].MeshletBuildResults;
                meshopt_Meshlet meshlet = build.Meshlets[node.MeshletIndex];
                clusterCounts[nodeIndex] = meshlet.TriangleCount * 3;
                for (int i = 0; i < meshlet.TriangleCount * 3; i++)
                {
                    uint vertex = build.Vertices[(int) meshlet.VertexOffset + build.Indices[(int) meshlet.TriangleOffset + i]];
                    clusterIndices.Add(positionRemap[(int) vertex]);
                }
            }

            int partitionCount = nodeCount <= meshletsPerGroup ? 1 : (int) MeshOptimizerBindings.meshopt_partitionClusters(
                (uint*) partitions.GetUnsafePtr(), clusterIndices.GetUnsafePtr(), (nuint) clusterIndices.Length,
                (uint*) clusterCounts.GetUnsafeReadOnlyPtr(), (nuint) nodeCount,
                (float*) ((byte*) layout.Vertices.GetUnsafeReadOnlyPtr() + layout.PositionOffset),
                (nuint) positionRemap.Length, layout.PositionStride, (nuint) meshletsPerGroup);

            // partition size is a target, not a hard limit; use the returned count and grow lists as needed.
            var groups = new NativeArray<NativeList<int>>(partitionCount, allocator);
            for (int i = 0; i < groups.Length; i++)
            {
                groups[i] = new NativeList<int>(meshletsPerGroup, allocator);
            }
            for (int i = 0; i < nodeCount; i++)
            {
                groups[(int) partitions[i]].Add(i);
            }
            clusterCounts.Dispose();
            return groups;
        }

        internal static NativeArray<byte> ComputeCrossSubmeshLocks(
            Mesh.MeshData data,
            NativeArray<uint> allIndexData,
            NativeArray<uint> targetSubMeshIndices,
            int targetSubMeshIndex,
            NativeArray<uint> positionRemap,
            Allocator allocator)
        {
            var locks = new NativeArray<byte>(positionRemap.Length, allocator);
            if (data.subMeshCount <= 1 || positionRemap.Length == 0)
            {
                return locks;
            }

            var otherSubmeshUsed = new NativeArray<byte>(positionRemap.Length, Allocator.Temp);
            for (int subMesh = 0; subMesh < data.subMeshCount; subMesh++)
            {
                if (subMesh == targetSubMeshIndex)
                {
                    continue;
                }

                SubMeshDescriptor desc = data.GetSubMesh(subMesh);
                int start = desc.indexStart;
                int end = math.min(start + desc.indexCount, allIndexData.Length);
                int baseVertex = desc.baseVertex;
                for (int i = start; i < end; i++)
                {
                    int vertexIndex = (int) allIndexData[i] + baseVertex;
                    if ((uint) vertexIndex < (uint) positionRemap.Length)
                    {
                        otherSubmeshUsed[(int) positionRemap[vertexIndex]] = 1;
                    }
                }
            }

            for (int i = 0; i < targetSubMeshIndices.Length; i++)
            {
                uint vertexIndex = targetSubMeshIndices[i];
                if (vertexIndex < (uint) positionRemap.Length)
                {
                    int canonical = (int) positionRemap[(int) vertexIndex];
                    if (otherSubmeshUsed[canonical] != 0)
                    {
                        locks[canonical] = (byte) meshopt_SimplifyVertexFlags.Lock;
                    }
                }
            }

            for (int i = 0; i < locks.Length; i++)
            {
                locks[i] = locks[(int) positionRemap[i]];
            }

            otherSubmeshUsed.Dispose();
            return locks;
        }

        internal static float ComputeAreaPreservationScale(
            float areaBefore,
            float areaAfter,
            float maxScale = 1.35f)
        {
            if (!math.isfinite(areaBefore)
                || !math.isfinite(areaAfter)
                || areaBefore <= 1e-10f
                || areaAfter <= 1e-10f
                || areaAfter >= areaBefore)
            {
                return 1.0f;
            }

            return math.clamp(math.sqrt(areaBefore / areaAfter), 1.0f, math.max(1.0f, maxScale));
        }

        internal static unsafe float ComputeGroupSurfaceArea(
            NativeArray<VividMeshOptimizer.MeshletBuildResults> groups,
            in VividMeshOptimizer.VertexLayout layout)
        {
            double totalArea = 0.0;
            byte* posBase = (byte*) layout.Vertices.GetUnsafeReadOnlyPtr() + layout.PositionOffset;
            for (int g = 0; g < groups.Length; g++)
            {
                totalArea += ComputeMeshletResultsSurfaceAreaDouble(groups[g], posBase, layout.PositionStride);
            }

            return (float) totalArea;
        }

        internal static unsafe float ComputeMeshletResultsSurfaceArea(
            in VividMeshOptimizer.MeshletBuildResults results,
            in VividMeshOptimizer.VertexLayout layout)
        {
            byte* posBase = (byte*) layout.Vertices.GetUnsafeReadOnlyPtr() + layout.PositionOffset;
            return (float) ComputeMeshletResultsSurfaceAreaDouble(results, posBase, layout.PositionStride);
        }

        private static unsafe double ComputeMeshletResultsSurfaceAreaDouble(
            in VividMeshOptimizer.MeshletBuildResults results,
            byte* posBase,
            uint positionStride)
        {
            double totalArea = 0.0;
            for (int m = 0; m < results.Meshlets.Length; m++)
            {
                meshopt_Meshlet meshlet = results.Meshlets[m];
                for (uint t = 0; t < meshlet.TriangleCount; t++)
                {
                    uint triOffset = meshlet.TriangleOffset + t * 3u;
                    uint i0 = results.Vertices[(int) (meshlet.VertexOffset + results.Indices[(int) triOffset])];
                    uint i1 = results.Vertices[(int) (meshlet.VertexOffset + results.Indices[(int) (triOffset + 1u)])];
                    uint i2 = results.Vertices[(int) (meshlet.VertexOffset + results.Indices[(int) (triOffset + 2u)])];
                    double3 p0 = *(float3*) (posBase + i0 * positionStride);
                    double3 p1 = *(float3*) (posBase + i1 * positionStride);
                    double3 p2 = *(float3*) (posBase + i2 * positionStride);
                    totalArea += 0.5 * math.length(math.cross(p1 - p0, p2 - p0));
                }
            }

            return totalArea;
        }

        // Expands unlocked open-border vertices (e.g., foliage leaf card outer silhouettes) outward
        // in their tangent plane so simplified clusters conserve total surface area without cracking
        // locked inter-group or cross-submesh seams or distorting closed solid geometry.
        internal static unsafe NativeArray<float3> BuildAreaPreservedPositions(
            in VividMeshOptimizer.MeshletBuildResults simplifiedMeshlets,
            in VividMeshOptimizer.VertexLayout layout,
            NativeArray<uint> positionRemap,
            NativeArray<byte> vertexLocks,
            float areaScale,
            Allocator allocator,
            out float maxDisplacement)
        {
            maxDisplacement = 0.0f;
            if (areaScale <= 1.005f || simplifiedMeshlets.Vertices.Length == 0)
            {
                return default;
            }

            byte* posBase = (byte*) layout.Vertices.GetUnsafeReadOnlyPtr() + layout.PositionOffset;
            bool hasNormals = layout.Normals.IsCreated && layout.NormalOffset != uint.MaxValue;
            byte* normalBase = hasNormals
                ? (byte*) layout.Normals.GetUnsafeReadOnlyPtr() + layout.NormalOffset
                : null;

            // Count canonical undirected edge incidence across the simplified group to locate open borders.
            Allocator scratchAllocator = allocator == Allocator.Persistent ? Allocator.Persistent : Allocator.Temp;
            int estimatedEdges = math.max(16, simplifiedMeshlets.Indices.Length);
            using var edgeCounts = new NativeHashMap<ulong, int>(estimatedEdges, scratchAllocator);
            using var canonicalCentroidSum = new NativeHashMap<uint, float3>(simplifiedMeshlets.Vertices.Length, scratchAllocator);
            using var canonicalCentroidWeight = new NativeHashMap<uint, float>(simplifiedMeshlets.Vertices.Length, scratchAllocator);

            for (int m = 0; m < simplifiedMeshlets.Meshlets.Length; m++)
            {
                meshopt_Meshlet meshlet = simplifiedMeshlets.Meshlets[m];
                for (uint t = 0; t < meshlet.TriangleCount; t++)
                {
                    uint triOffset = meshlet.TriangleOffset + t * 3u;
                    uint g0 = simplifiedMeshlets.Vertices[(int) (meshlet.VertexOffset + simplifiedMeshlets.Indices[(int) triOffset])];
                    uint g1 = simplifiedMeshlets.Vertices[(int) (meshlet.VertexOffset + simplifiedMeshlets.Indices[(int) (triOffset + 1u)])];
                    uint g2 = simplifiedMeshlets.Vertices[(int) (meshlet.VertexOffset + simplifiedMeshlets.Indices[(int) (triOffset + 2u)])];

                    uint c0 = positionRemap[(int) g0];
                    uint c1 = positionRemap[(int) g1];
                    uint c2 = positionRemap[(int) g2];

                    IncrementEdgeCount(edgeCounts, c0, c1);
                    IncrementEdgeCount(edgeCounts, c1, c2);
                    IncrementEdgeCount(edgeCounts, c2, c0);

                    float3 p0 = *(float3*) (posBase + g0 * layout.PositionStride);
                    float3 p1 = *(float3*) (posBase + g1 * layout.PositionStride);
                    float3 p2 = *(float3*) (posBase + g2 * layout.PositionStride);
                    float triArea = 0.5f * math.length(math.cross(p1 - p0, p2 - p0));
                    if (triArea > 1e-10f)
                    {
                        float3 triCenter = (p0 + p1 + p2) * (1.0f / 3.0f);
                        AccumulateWeightedCentroid(canonicalCentroidSum, canonicalCentroidWeight, c0, triCenter, triArea);
                        AccumulateWeightedCentroid(canonicalCentroidSum, canonicalCentroidWeight, c1, triCenter, triArea);
                        AccumulateWeightedCentroid(canonicalCentroidSum, canonicalCentroidWeight, c2, triCenter, triArea);
                    }
                }
            }

            using var openBorderCanonicals = new NativeHashSet<uint>(simplifiedMeshlets.Vertices.Length, scratchAllocator);
            using (NativeKeyValueArrays<ulong, int> edgePairs = edgeCounts.GetKeyValueArrays(scratchAllocator))
            {
                for (int i = 0; i < edgePairs.Length; i++)
                {
                    if (edgePairs.Values[i] == 1)
                    {
                        ulong key = edgePairs.Keys[i];
                        openBorderCanonicals.Add((uint) (key & 0xffffffffu));
                        openBorderCanonicals.Add((uint) (key >> 32));
                    }
                }
            }

            if (openBorderCanonicals.IsEmpty)
            {
                return default;
            }

            // Compute consistent displacement per canonical position so coincident split-UV/normal
            // vertices move identically and remain watertight.
            float expandFactor = areaScale - 1.0f;
            var overrides = new NativeArray<float3>(simplifiedMeshlets.Vertices.Length, allocator);
            bool anyMoved = false;

            for (int i = 0; i < simplifiedMeshlets.Vertices.Length; i++)
            {
                uint globalVertex = simplifiedMeshlets.Vertices[i];
                float3 originalPos = *(float3*) (posBase + globalVertex * layout.PositionStride);
                float3 newPos = originalPos;

                bool isLocked = vertexLocks.IsCreated && vertexLocks[(int) globalVertex] != 0;
                uint canonical = positionRemap[(int) globalVertex];
                if (!isLocked
                    && openBorderCanonicals.Contains(canonical)
                    && canonicalCentroidWeight.TryGetValue(canonical, out float weight)
                    && weight > 1e-10f)
                {
                    float3 centroid = canonicalCentroidSum[canonical] / weight;
                    float3 radial = originalPos - centroid;
                    if (hasNormals)
                    {
                        float3 normal = math.normalizesafe(*(float3*) (normalBase + globalVertex * layout.NormalStride));
                        if (math.lengthsq(normal) > 0.25f)
                        {
                            // Expand strictly within the tangent plane of the card/leaf.
                            radial -= normal * math.dot(radial, normal);
                        }
                    }

                    float3 displaced = VividMeshletVertexPacking.QuantizePosition(originalPos + radial * expandFactor);
                    if (math.all(math.isfinite(displaced)))
                    {
                        float disp = math.distance(originalPos, displaced);
                        if (disp > 1e-7f)
                        {
                            newPos = displaced;
                            maxDisplacement = math.max(maxDisplacement, disp);
                            anyMoved = true;
                        }
                    }
                }

                overrides[i] = newPos;
            }

            if (!anyMoved)
            {
                overrides.Dispose();
                maxDisplacement = 0.0f;
                return default;
            }

            return overrides;
        }

        private static void IncrementEdgeCount(NativeHashMap<ulong, int> edgeCounts, uint a, uint b)
        {
            if (a == b)
            {
                return;
            }

            uint lo = math.min(a, b);
            uint hi = math.max(a, b);
            ulong key = ((ulong) hi << 32) | lo;
            if (edgeCounts.TryGetValue(key, out int count))
            {
                edgeCounts[key] = count + 1;
            }
            else
            {
                edgeCounts.Add(key, 1);
            }
        }

        private static void AccumulateWeightedCentroid(
            NativeHashMap<uint, float3> sumMap,
            NativeHashMap<uint, float> weightMap,
            uint canonical,
            float3 centroid,
            float weight)
        {
            if (sumMap.TryGetValue(canonical, out float3 sum))
            {
                sumMap[canonical] = sum + centroid * weight;
                weightMap[canonical] = weightMap[canonical] + weight;
            }
            else
            {
                sumMap.Add(canonical, centroid * weight);
                weightMap.Add(canonical, weight);
            }
        }

        private static NativeArray<byte> LockGroupBoundaries(MeshLODNodeLevel level,
            NativeArray<NativeList<int>> groups, NativeArray<uint> positionRemap,
            NativeArray<byte> persistentLocks = default,
            Allocator scratchAllocator = Allocator.Temp)
        {
            var owners = new NativeArray<int>(positionRemap.Length, scratchAllocator);
            var locks = new NativeArray<byte>(positionRemap.Length, scratchAllocator);
            if (persistentLocks.IsCreated)
            {
                for (int i = 0; i < locks.Length; i++)
                {
                    if (persistentLocks[i] != 0)
                    {
                        locks[(int) positionRemap[i]] = (byte) meshopt_SimplifyVertexFlags.Lock;
                    }
                }
            }
            for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
            {
                foreach (int nodeIndex in groups[groupIndex])
                {
                    MeshLODNode node = level.Nodes[nodeIndex];
                    VividMeshOptimizer.MeshletBuildResults build = level.MeshletsNodeLists[node.MeshletNodeListIndex].MeshletBuildResults;
                    meshopt_Meshlet meshlet = build.Meshlets[node.MeshletIndex];
                    for (int i = 0; i < meshlet.VertexCount; i++)
                    {
                        int canonical = (int) positionRemap[(int) build.Vertices[(int) meshlet.VertexOffset + i]];
                        if (owners[canonical] != 0 && owners[canonical] != groupIndex + 1)
                        {
                            locks[canonical] = (byte) meshopt_SimplifyVertexFlags.Lock;
                        }
                        owners[canonical] = groupIndex + 1;
                    }
                }
            }

            // The remap points to canonical fixed points, so this propagation is safe in place.
            for (int i = 0; i < locks.Length; i++)
            {
                locks[i] = locks[(int) positionRemap[i]];
            }
            owners.Dispose();
            return locks;
        }
    }
}
