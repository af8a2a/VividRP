using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    /// <summary>
    /// Verbatim port of UE 5.7 MeshCardRepresentationUtilities.cpp surfel generation,
    /// hemisphere visibility weighting, and near-plane cluster fitting to automatically
    /// generate inner LocalCards for VividSdfSurfaceCache.
    /// </summary>
    internal static class VividMeshCardBuilder
    {
        private const int NumAxisAlignedDirections = 6;
        private const int MaxCardsPerMesh = 32;
        private const int DefaultMaxLumenMeshCards = 12;
        // Verbatim UE 5.7 MeshCardRepresentation.cpp defaults.
        private const float DefaultMinDensity = 0.2f;
        private const float NormalWeightThreshold = 0.25f;
        private const float MinClusterCoverage = 15.0f;
        private const float TargetVoxelSizeMeters = 0.10f; // UE 10.0f cm
        private const float MarginZMeters = 0.10f;         // UE 10.0f cm
        private const float SurfaceRayBiasMeters = 0.001f; // UE 0.1f cm
        private const int TargetNumSurfels = 10000;
        private const int InitialMaxVoxels = 64;
        private const int NumSurfelSamples = 32;
        private const int NumRayDirectionsOverHemisphere = 32;

        internal readonly struct GeneratedLocalCard
        {
            public readonly Bounds Bounds;
            public readonly int Face;
            public readonly float WeightedCoverage;

            public GeneratedLocalCard(Bounds bounds, int face, float weightedCoverage)
            {
                Bounds = bounds;
                Face = face;
                WeightedCoverage = weightedCoverage;
            }
        }

        private struct IntBox
        {
            public int3 Min;
            public int3 Max;

            public static IntBox Empty() => new()
            {
                Min = new int3(int.MaxValue, int.MaxValue, int.MaxValue),
                Max = new int3(int.MinValue, int.MinValue, int.MinValue),
            };

            public void Add(int3 point)
            {
                Min = math.min(Min, point);
                Max = math.max(Max, point);
            }

            public int GetFaceArea() => (Max.x + 1 - Min.x) * (Max.y + 1 - Min.y);
        }

        private struct Surfel
        {
            public int3 Coord;
            public int MinRayZ;
            public float Coverage;
            public float WeightedCoverage;
        }

        private struct SurfelSample
        {
            public float3 Position;
            public float3 Normal;
            public int MinRayZ;
            public int CellZ;
        }

        private struct AxisAlignedDirectionBasis
        {
            public float3 AxisX;
            public float3 AxisY;
            public float3 RayDir;   // -Normal (matches UE LocalToWorldRotation Z axis)
            public float3 Origin;   // LocalToWorldOffset
            public int3 VolumeSize;
            public float VoxelSize;

            public float3 TransformPosition(float3 localPos)
            {
                return AxisX * localPos.x + AxisY * localPos.y + RayDir * localPos.z + Origin;
            }
        }

        private sealed class SurfelCluster
        {
            public IntBox Bounds = IntBox.Empty();
            public readonly List<int> SurfelIndices = new();
            public int NearPlane;
            public float Coverage;
            public float WeightedCoverage;

            public void Init(int nearPlane)
            {
                Bounds = IntBox.Empty();
                SurfelIndices.Clear();
                NearPlane = nearPlane;
                Coverage = 0f;
                WeightedCoverage = 0f;
            }

            public float GetDensity()
            {
                int area = Bounds.GetFaceArea();
                return area > 0 ? Coverage / area : 0f;
            }

            public bool IsValid(float minOuterCoverage, float minInnerCoverage, float minDensity)
            {
                return SurfelIndices.Count > 0
                    && WeightedCoverage >= (NearPlane == 0 ? minOuterCoverage : minInnerCoverage)
                    && GetDensity() > minDensity;
            }

            public void AddSurfel(IReadOnlyList<Surfel> surfels, int index)
            {
                Surfel s = surfels[index];
                if (s.Coord.z >= NearPlane && s.MinRayZ <= NearPlane)
                {
                    SurfelIndices.Add(index);
                    Bounds.Add(s.Coord);
                    Coverage += s.Coverage;
                    WeightedCoverage += s.WeightedCoverage;
                }
            }

            public SurfelCluster Clone()
            {
                var copy = new SurfelCluster
                {
                    Bounds = Bounds,
                    NearPlane = NearPlane,
                    Coverage = Coverage,
                    WeightedCoverage = WeightedCoverage,
                };
                copy.SurfelIndices.AddRange(SurfelIndices);
                return copy;
            }
        }

        internal static List<GeneratedLocalCard> BuildInnerLocalCards(
            Mesh mesh,
            Bounds meshBounds,
            float worldScale,
            bool[] submeshTwoSided = null,
            bool generateAsIfTwoSided = false,
            int maxLumenMeshCards = DefaultMaxLumenMeshCards)
        {
            var result = new List<GeneratedLocalCard>();
            if (mesh == null || maxLumenMeshCards <= NumAxisAlignedDirections)
                return result;

            maxLumenMeshCards = math.clamp(maxLumenMeshCards, NumAxisAlignedDirections, MaxCardsPerMesh);
            float safeScale = math.max(worldScale, 1e-4f);

            var triangles = ReadTriangles(mesh, submeshTwoSided, generateAsIfTwoSided, out bool mostlyTwoSided);
            if (triangles.Length == 0 || mostlyTwoSided)
            {
                // Verbatim UE 5.7 MeshCardRepresentationUtilities.cpp:893:
                // "Assume that two sided is foliage and revert to a simpler box projection"
                return result;
            }

            var nodes = new List<VividMeshSdfBaker.Node>();
            VividMeshSdfBaker.BuildNode(triangles, nodes, 0, triangles.Length);

            // Convert UE cm constants to mesh-local units.
            float targetVoxelSizeLocal = TargetVoxelSizeMeters / safeScale;
            float marginZLocal = MarginZMeters / safeScale;
            float minExtentLocal = 0.01f / safeScale; // UE 1.0f cm

            float3 center = meshBounds.center;
            float3 extent = math.max((float3)meshBounds.extents + minExtentLocal, new float3(minExtentLocal));
            float3 cardsBoundsMin = center - extent;
            float3 cardsBoundsMax = center + extent;

            var rng = new VividMeshSdfBaker.UeRandomStream(0);
            float3[] hemisphereDirs = VividMeshSdfBaker.GenerateStratifiedUniformHemisphereSamples(
                NumRayDirectionsOverHemisphere, ref rng);

            using var nativeTriangles = new NativeArray<VividMeshSdfBaker.Triangle>(triangles, Allocator.TempJob);
            using var nativeNodes = new NativeArray<VividMeshSdfBaker.Node>(nodes.ToArray(), Allocator.TempJob);
            using var nativeHemiDirs = new NativeArray<float3>(hemisphereDirs, Allocator.TempJob);

            var surfelsPerDir = new List<Surfel>[NumAxisAlignedDirections];
            var bases = new AxisAlignedDirectionBasis[NumAxisAlignedDirections];
            float voxelSize = targetVoxelSizeLocal;
            float minOuterCoverage = MinClusterCoverage;
            float minDensityPerCluster = DefaultMinDensity / 3.0f;

            // Verbatim UE 5.7 InitSurfelScene adaptive voxel loop (halves MaxVoxels while surfels > 10000).
            int maxVoxels = InitialMaxVoxels;
            do
            {
                InitClusteringBases(cardsBoundsMin, cardsBoundsMax, targetVoxelSizeLocal, maxVoxels,
                    bases, out voxelSize, out minOuterCoverage);
                float surfaceRayBias = math.min(SurfaceRayBiasMeters / safeScale, 0.05f * voxelSize);

                int totalSurfels = 0;
                for (int dir = 0; dir < NumAxisAlignedDirections; dir++)
                {
                    surfelsPerDir[dir] = GenerateSurfelsForDirection(
                        nativeTriangles, nativeNodes, nativeHemiDirs, bases[dir], surfaceRayBias);
                    totalSurfels += surfelsPerDir[dir].Count;
                }

                maxVoxels /= 2;
                if (totalSurfels <= TargetNumSurfels || maxVoxels <= 1)
                    break;
            } while (true);

            // Verbatim UE 5.7 BuildSurfelClusters: commit NearPlane=0 outer cluster, then iteratively greedily fit inner NearPlane>=1 clusters.
            var clustersPerDir = new List<SurfelCluster>[NumAxisAlignedDirections];
            var tempCluster = new SurfelCluster();
            for (int dir = 0; dir < NumAxisAlignedDirections; dir++)
            {
                var surfels = surfelsPerDir[dir];
                var clusters = new List<SurfelCluster>();
                clustersPerDir[dir] = clusters;
                var assigned = new bool[surfels.Count];

                BuildCluster(0, surfels, assigned, tempCluster);
                if (tempCluster.IsValid(minOuterCoverage, MinClusterCoverage, minDensityPerCluster))
                    CommitCluster(clusters, assigned, tempCluster);

                int volumeZ = bases[dir].VolumeSize.z;
                while (true)
                {
                    SurfelCluster bestCluster = null;
                    for (int nearPlane = 1; nearPlane < volumeZ; nearPlane++)
                    {
                        BuildCluster(nearPlane, surfels, assigned, tempCluster);
                        if (tempCluster.IsValid(minOuterCoverage, MinClusterCoverage, minDensityPerCluster)
                            && (bestCluster == null || tempCluster.WeightedCoverage > bestCluster.WeightedCoverage))
                        {
                            bestCluster = tempCluster.Clone();
                        }
                    }

                    if (bestCluster == null)
                        break;
                    CommitCluster(clusters, assigned, bestCluster);
                }
            }

            // Verbatim UE 5.7 LimitClusters: sort descending by WeightedCoverage and trim smallest across all 6 directions.
            int numClusters = 0;
            for (int dir = 0; dir < NumAxisAlignedDirections; dir++)
            {
                clustersPerDir[dir].Sort((a, b) => b.WeightedCoverage.CompareTo(a.WeightedCoverage));
                numClusters += clustersPerDir[dir].Count;
            }

            while (numClusters > maxLumenMeshCards)
            {
                float smallest = float.MaxValue;
                int smallestDir = -1;
                for (int dir = 0; dir < NumAxisAlignedDirections; dir++)
                {
                    var list = clustersPerDir[dir];
                    if (list.Count > 0)
                    {
                        float cov = list[list.Count - 1].WeightedCoverage;
                        if (cov < smallest)
                        {
                            smallest = cov;
                            smallestDir = dir;
                        }
                    }
                }
                if (smallestDir < 0)
                    break;
                clustersPerDir[smallestDir].RemoveAt(clustersPerDir[smallestDir].Count - 1);
                numClusters--;
            }

            // Convert inner clusters (NearPlane >= 1) to mesh-local AABBs for VividSdfSurfaceCache.LocalCard.
            // Outer clusters (NearPlane == 0) are already represented by VividRP's 6 base AABB cards.
            for (int dir = 0; dir < NumAxisAlignedDirections; dir++)
            {
                var basis = bases[dir];
                var clusters = clustersPerDir[dir];
                for (int c = 0; c < clusters.Count; c++)
                {
                    var cluster = clusters[c];
                    if (cluster.NearPlane == 0)
                        continue;

                    // Verbatim UE 5.7 SerializeLOD cluster bounds with 0.5 voxel near/far margin.
                    float3 cMin = ((float3)cluster.Bounds.Min - new float3(0f, 0f, 0.5f)) * voxelSize;
                    float3 cMax = ((float3)cluster.Bounds.Max + new float3(1f, 1f, 1.5f)) * voxelSize;

                    float3 p0 = basis.TransformPosition(cMin);
                    float3 p1 = basis.TransformPosition(cMax);
                    float3 bMin = math.min(p0, p1);
                    float3 bMax = math.max(p0, p1);

                    int axis = dir >> 1;
                    float3 clampMin = cardsBoundsMin;
                    float3 clampMax = cardsBoundsMax;
                    clampMin[axis] -= marginZLocal;
                    clampMax[axis] += marginZLocal;
                    bMin = math.max(bMin, clampMin);
                    bMax = math.min(bMax, clampMax);

                    float3 size = bMax - bMin;
                    if (size.x > 1e-4f && size.y > 1e-4f && size.z > 1e-4f
                        && math.all(math.isfinite(bMin)) && math.all(math.isfinite(size)))
                    {
                        var bounds = new Bounds((bMin + bMax) * 0.5f, size);
                        result.Add(new GeneratedLocalCard(bounds, dir, cluster.WeightedCoverage));
                    }
                }
            }

            return result;
        }

        private static void InitClusteringBases(
            float3 cardsBoundsMin,
            float3 cardsBoundsMax,
            float targetVoxelSize,
            int maxVoxels,
            AxisAlignedDirectionBasis[] bases,
            out float voxelSize,
            out float minOuterCoverage)
        {
            float3 boundsSize = cardsBoundsMax - cardsBoundsMin;
            float maxBound = math.cmax(boundsSize);
            float maxSizeInVoxels = math.clamp(maxBound / targetVoxelSize + 0.5f, 1f, maxVoxels);
            voxelSize = math.max(targetVoxelSize, maxBound / maxSizeInVoxels);

            int3 sizeInVoxels = new int3(
                math.clamp((int)math.round(boundsSize.x / voxelSize), 1, maxVoxels),
                math.clamp((int)math.round(boundsSize.y / voxelSize), 1, maxVoxels),
                math.clamp((int)math.round(boundsSize.z / voxelSize), 1, maxVoxels));

            float3 center = (cardsBoundsMin + cardsBoundsMax) * 0.5f;
            float3 voxelExtent = (float3)sizeInVoxels * voxelSize * 0.5f;
            float3 voxelMin = center - voxelExtent;
            float3 voxelMax = center + voxelExtent;

            for (int dir = 0; dir < NumAxisAlignedDirections; dir++)
            {
                int axis = dir >> 1;
                bool positiveFace = (dir & 1) != 0;
                float3 axisX, axisY;
                int3 volumeSize;
                if (axis == 0)
                {
                    axisX = new float3(0f, 1f, 0f);
                    axisY = new float3(0f, 0f, 1f);
                    volumeSize = new int3(sizeInVoxels.y, sizeInVoxels.z, sizeInVoxels.x);
                }
                else if (axis == 1)
                {
                    axisX = new float3(1f, 0f, 0f);
                    axisY = new float3(0f, 0f, 1f);
                    volumeSize = new int3(sizeInVoxels.x, sizeInVoxels.z, sizeInVoxels.y);
                }
                else
                {
                    axisX = new float3(1f, 0f, 0f);
                    axisY = new float3(0f, 1f, 0f);
                    volumeSize = new int3(sizeInVoxels.x, sizeInVoxels.y, sizeInVoxels.z);
                }

                float3 normal = float3.zero;
                normal[axis] = positiveFace ? 1f : -1f;
                float3 origin = voxelMin;
                if (positiveFace)
                    origin[axis] = voxelMax[axis];

                bases[dir] = new AxisAlignedDirectionBasis
                {
                    AxisX = axisX,
                    AxisY = axisY,
                    RayDir = -normal,
                    Origin = origin,
                    VolumeSize = volumeSize,
                    VoxelSize = voxelSize,
                };
            }

            float averageFaceArea = 2.0f * (sizeInVoxels.x * sizeInVoxels.y
                + sizeInVoxels.x * sizeInVoxels.z
                + sizeInVoxels.y * sizeInVoxels.z) / 6.0f;
            minOuterCoverage = math.min(MinClusterCoverage, 0.5f * averageFaceArea);
        }

        private static List<Surfel> GenerateSurfelsForDirection(
            NativeArray<VividMeshSdfBaker.Triangle> triangles,
            NativeArray<VividMeshSdfBaker.Node> nodes,
            NativeArray<float3> hemisphereDirs,
            AxisAlignedDirectionBasis basis,
            float surfaceRayBias)
        {
            int columnCount = basis.VolumeSize.x * basis.VolumeSize.y;
            using var surfelStream = new NativeQueue<Surfel>(Allocator.TempJob);
            new GenerateSurfelsJob
            {
                Triangles = triangles,
                Nodes = nodes,
                HemisphereDirs = hemisphereDirs,
                Basis = basis,
                SurfaceRayBias = surfaceRayBias,
                OutputSurfels = surfelStream.AsParallelWriter(),
            }.Schedule(columnCount, 8).Complete();

            var result = new List<Surfel>(surfelStream.Count);
            while (surfelStream.TryDequeue(out Surfel s))
                result.Add(s);
            // Sort deterministically by (Z, Y, X) so cluster fitting is order-independent across worker threads.
            result.Sort((a, b) =>
            {
                int cmp = a.Coord.z.CompareTo(b.Coord.z);
                if (cmp != 0) return cmp;
                cmp = a.Coord.y.CompareTo(b.Coord.y);
                return cmp != 0 ? cmp : a.Coord.x.CompareTo(b.Coord.x);
            });
            return result;
        }

        private static void BuildCluster(int nearPlane, IReadOnlyList<Surfel> surfels, bool[] assigned, SurfelCluster cluster)
        {
            cluster.Init(nearPlane);
            for (int i = 0; i < surfels.Count; i++)
            {
                if (!assigned[i])
                    cluster.AddSurfel(surfels, i);
            }
        }

        private static void CommitCluster(List<SurfelCluster> clusters, bool[] assigned, SurfelCluster cluster)
        {
            for (int i = 0; i < cluster.SurfelIndices.Count; i++)
                assigned[cluster.SurfelIndices[i]] = true;
            clusters.Add(cluster.Clone());
        }

        private static VividMeshSdfBaker.Triangle[] ReadTriangles(
            Mesh mesh, bool[] submeshTwoSided, bool generateAsIfTwoSided, out bool mostlyTwoSided)
        {
            using var snapshot = MeshUtility.AcquireReadOnlyMeshData(mesh);
            Mesh.MeshData data = snapshot[0];
            using var vertices = new NativeArray<Vector3>(data.vertexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            data.GetVertices(vertices);
            var triangles = new List<VividMeshSdfBaker.Triangle>();
            long twoSidedCount = 0;

            for (int submesh = 0; submesh < data.subMeshCount; submesh++)
            {
                var section = data.GetSubMesh(submesh);
                if (section.topology != MeshTopology.Triangles)
                    continue;
                bool isTwoSided = generateAsIfTwoSided
                    || (submeshTwoSided != null && submesh < submeshTwoSided.Length && submeshTwoSided[submesh]);
                byte flag = isTwoSided ? (byte)1 : (byte)0;

                using var indices = new NativeArray<int>(section.indexCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                data.GetIndices(indices, submesh, true);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    float3 a = vertices[indices[i]];
                    float3 b = vertices[indices[i + 1]];
                    float3 c = vertices[indices[i + 2]];
                    float3 normal = math.cross(b - a, c - a);
                    float normalSq = math.lengthsq(normal);
                    if (normalSq <= 0f || !math.all(math.isfinite(normal)))
                        continue;
                    triangles.Add(new VividMeshSdfBaker.Triangle
                    {
                        A = a, B = b, C = c, Normal = normal, NormalSq = normalSq, TwoSided = flag
                    });
                    if (isTwoSided)
                        twoSidedCount++;
                }
            }

            mostlyTwoSided = triangles.Count > 0 && (twoSidedCount * 4L >= triangles.Count || generateAsIfTwoSided);
            return triangles.ToArray();
        }

        [BurstCompile]
        private struct GenerateSurfelsJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<VividMeshSdfBaker.Triangle> Triangles;
            [ReadOnly] public NativeArray<VividMeshSdfBaker.Node> Nodes;
            [ReadOnly] public NativeArray<float3> HemisphereDirs;
            public AxisAlignedDirectionBasis Basis;
            public float SurfaceRayBias;
            public NativeQueue<Surfel>.ParallelWriter OutputSurfels;

            public void Execute(int columnIndex)
            {
                int coordX = columnIndex % Basis.VolumeSize.x;
                int coordY = columnIndex / Basis.VolumeSize.x;
                int volumeZ = Basis.VolumeSize.z;
                float voxelSize = Basis.VoxelSize;
                float nearPlaneOffset = 2.0f * voxelSize;
                float3 rayDir = Basis.RayDir;

                var samples = new NativeList<SurfelSample>(64, Allocator.Temp);
                var countPerCell = new NativeArray<int>(volumeZ, Allocator.Temp, NativeArrayOptions.ClearMemory);
                var offsetPerCell = new NativeArray<int>(volumeZ, Allocator.Temp, NativeArrayOptions.ClearMemory);

                for (uint sampleIndex = 0; sampleIndex < NumSurfelSamples; sampleIndex++)
                {
                    float jx = (sampleIndex + 0.5f) / NumSurfelSamples;
                    float jy = (float)(ReverseBits(sampleIndex) / 4294967296.0);
                    float3 rayOrigin = Basis.TransformPosition(new float3(coordX + jx, coordY + jy, 0f) * voxelSize)
                        - rayDir * nearPlaneOffset;

                    int lastHitCoordZ = -2;
                    int skipPrim = -1;
                    float rayTNear = 0f;

                    while (lastHitCoordZ + 1 < volumeZ)
                    {
                        if (TraceClosestHit(rayOrigin, rayDir, rayTNear, float.MaxValue, skipPrim,
                            out float hitT, out int hitPrim, out float3 hitNormal, out byte hitTwoSided))
                        {
                            int hitCoordZ = math.clamp((int)math.floor((hitT - nearPlaneOffset) / voxelSize), 0, volumeZ - 1);
                            float ndotd = math.dot(-rayDir, hitNormal);
                            if (ndotd < 0f && hitTwoSided != 0)
                            {
                                ndotd = -ndotd;
                                hitNormal = -hitNormal;
                            }

                            if (ndotd >= NormalWeightThreshold && hitCoordZ >= 0 && hitCoordZ > lastHitCoordZ + 1 && hitCoordZ < volumeZ)
                            {
                                int minRayZ = lastHitCoordZ >= 0 ? math.max(0, lastHitCoordZ + 1) : 0;
                                samples.Add(new SurfelSample
                                {
                                    Position = rayOrigin + rayDir * hitT,
                                    Normal = hitNormal,
                                    CellZ = hitCoordZ,
                                    MinRayZ = minRayZ,
                                });
                            }

                            lastHitCoordZ = hitCoordZ;
                            float safeTFar = math.max(hitT, rayTNear);
                            float nextZ = math.max(nearPlaneOffset + (lastHitCoordZ + 1) * voxelSize, safeTFar);
                            rayTNear = nextZ + math.max(1e-5f, math.abs(nextZ) * 1e-6f);
                            skipPrim = hitPrim;
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                if (samples.Length > 1)
                    SortSamples(samples);

                for (int i = 0; i < samples.Length; i++)
                    countPerCell[samples[i].CellZ]++;
                for (int z = 1; z < volumeZ; z++)
                    offsetPerCell[z] = offsetPerCell[z - 1] + countPerCell[z - 1];

                for (int coordZ = 0; coordZ < volumeZ; coordZ++)
                {
                    int cellCount = countPerCell[coordZ];
                    int cellOffset = offsetPerCell[coordZ];
                    int spanBegin = 0;

                    while (spanBegin < cellCount)
                    {
                        int spanMinRayZ = samples[cellOffset + spanBegin].MinRayZ;
                        int spanSize = 0;
                        for (int idx = spanBegin; idx < cellCount; idx++)
                        {
                            if (samples[cellOffset + idx].MinRayZ == spanMinRayZ)
                                spanSize++;
                            else
                                break;
                        }

                        if (spanSize >= 1)
                        {
                            ComputeSurfelVisibility(samples, cellOffset + spanBegin, spanSize,
                                out float visibility, out bool valid);
                            if (valid)
                            {
                                float coverage = spanSize / (float)NumSurfelSamples;
                                OutputSurfels.Enqueue(new Surfel
                                {
                                    Coord = new int3(coordX, coordY, coordZ),
                                    MinRayZ = spanMinRayZ,
                                    Coverage = coverage,
                                    WeightedCoverage = coverage * (visibility + 1.0f),
                                });
                            }
                        }

                        spanBegin += spanSize;
                    }
                }

                samples.Dispose();
                countPerCell.Dispose();
                offsetPerCell.Dispose();
            }

            private void ComputeSurfelVisibility(
                NativeList<SurfelSample> samples, int offset, int count, out float visibility, out bool valid)
            {
                int sampleIdx = 0;
                int numHits = 0;
                int numBackFaceHits = 0;
                float visibilitySum = 0f;
                int rayCount = HemisphereDirs.Length;

                for (int r = 0; r < rayCount; r++)
                {
                    SurfelSample s = samples[offset + sampleIdx];
                    BuildFrisvadBasis(s.Normal, out float3 tx, out float3 ty, out float3 tz);
                    float3 localDir = HemisphereDirs[r];
                    float3 worldDir = tx * localDir.x + ty * localDir.y + tz * localDir.z;

                    if (TraceClosestHit(s.Position, worldDir, SurfaceRayBias, float.MaxValue, -1,
                        out _, out _, out float3 hitNormal, out byte hitTwoSided))
                    {
                        numHits++;
                        if (math.dot(worldDir, hitNormal) > 0f && hitTwoSided == 0)
                            numBackFaceHits++;
                    }
                    else
                    {
                        visibilitySum += 1.0f;
                    }

                    sampleIdx = (sampleIdx + 1) % count;
                }

                bool insideGeometry = numHits > 0.8f * rayCount && numBackFaceHits > 0.2f * rayCount;
                visibility = visibilitySum / rayCount;
                valid = !insideGeometry;
            }

            private bool TraceClosestHit(
                float3 origin, float3 direction, float tMin, float tMax, int skipPrim,
                out float bestT, out int bestPrim, out float3 bestNormal, out byte bestTwoSided)
            {
                bestT = tMax;
                bestPrim = -1;
                bestNormal = float3.zero;
                bestTwoSided = 0;
                bool found = false;
                float3 safeDir = math.select(direction, math.select(new float3(-1e-8f), new float3(1e-8f), direction >= 0f), math.abs(direction) < 1e-8f);
                float3 invDir = 1f / safeDir;

                for (int i = 0; i < Nodes.Length;)
                {
                    VividMeshSdfBaker.Node node = Nodes[i];
                    float3 t0 = (node.Min - origin) * invDir;
                    float3 t1 = (node.Max - origin) * invDir;
                    float tNear = math.cmax(math.min(t0, t1));
                    float tFar = math.cmin(math.max(t0, t1));
                    if (tFar < tMin || tNear > tFar || tNear > bestT)
                    {
                        i = node.Escape;
                        continue;
                    }
                    for (int j = node.First; j < node.First + node.Count; j++)
                    {
                        if (j == skipPrim)
                            continue;
                        VividMeshSdfBaker.Triangle tri = Triangles[j];
                        float3 ab = tri.B - tri.A;
                        float3 ac = tri.C - tri.A;
                        float3 p = math.cross(direction, ac);
                        float det = math.dot(ab, p);
                        if (math.abs(det) <= 1e-12f)
                            continue;
                        float invDet = 1f / det;
                        float3 s = origin - tri.A;
                        float u = math.dot(s, p) * invDet;
                        if (u < 0f || u > 1f)
                            continue;
                        float3 q = math.cross(s, ab);
                        float v = math.dot(direction, q) * invDet;
                        if (v < 0f || u + v > 1f)
                            continue;
                        float t = math.dot(ac, q) * invDet;
                        if (t < tMin || t > bestT)
                            continue;
                        bestT = t;
                        bestPrim = j;
                        bestNormal = math.normalize(tri.Normal);
                        bestTwoSided = tri.TwoSided;
                        found = true;
                    }
                    i++;
                }
                return found;
            }

            private static void SortSamples(NativeList<SurfelSample> list)
            {
                // Small per-column sample list (typically < 64): insertion sort by (CellZ asc, MinRayZ desc).
                for (int i = 1; i < list.Length; i++)
                {
                    SurfelSample key = list[i];
                    int j = i - 1;
                    while (j >= 0 && (list[j].CellZ > key.CellZ
                        || (list[j].CellZ == key.CellZ && list[j].MinRayZ < key.MinRayZ)))
                    {
                        list[j + 1] = list[j];
                        j--;
                    }
                    list[j + 1] = key;
                }
            }

            private static void BuildFrisvadBasis(float3 n, out float3 tx, out float3 ty, out float3 tz)
            {
                tz = n;
                if (n.z < -0.9999999f)
                {
                    tx = new float3(0f, -1f, 0f);
                    ty = new float3(-1f, 0f, 0f);
                }
                else
                {
                    float a = 1f / (1f + n.z);
                    float b = -n.x * n.y * a;
                    tx = new float3(1f - n.x * n.x * a, b, -n.x);
                    ty = new float3(b, 1f - n.y * n.y * a, -n.y);
                }
            }

            private static uint ReverseBits(uint bits)
            {
                bits = (bits << 16) | (bits >> 16);
                bits = ((bits & 0x00ff00ffu) << 8) | ((bits & 0xff00ff00u) >> 8);
                bits = ((bits & 0x0f0f0f0fu) << 4) | ((bits & 0xf0f0f0f0u) >> 4);
                bits = ((bits & 0x33333333u) << 2) | ((bits & 0xccccccccu) >> 2);
                bits = ((bits & 0x55555555u) << 1) | ((bits & 0xaaaaaaaau) >> 1);
                return bits;
            }
        }
    }
}
