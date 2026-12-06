using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.Particle
{
    internal unsafe struct VividParticleNativeShapeMeshView
    {
        [NativeDisableUnsafePtrRestriction]
        public float3* Vertices;

        [NativeDisableUnsafePtrRestriction]
        public float3* Normals;

        [NativeDisableUnsafePtrRestriction]
        public int3* Triangles;

        [NativeDisableUnsafePtrRestriction]
        public float* TriangleAreaCdf;

        public int VertexCount;
        public int TriangleCount;

        public bool IsValid => Vertices != null && VertexCount > 0;
    }

    internal static class VividParticleShapeMeshCache
    {
        private sealed class CachedMeshData : IDisposable
        {
            public NativeArray<float3> Vertices;
            public NativeArray<float3> Normals;
            public NativeArray<int3> Triangles;
            public NativeArray<float> TriangleAreaCdf;
            public int VertexCount;
            public int TriangleCount;

            public unsafe VividParticleNativeShapeMeshView GetView()
            {
                return new VividParticleNativeShapeMeshView
                {
                    Vertices = Vertices.IsCreated && VertexCount > 0 ? (float3*)Vertices.GetUnsafeReadOnlyPtr() : null,
                    Normals = Normals.IsCreated && VertexCount > 0 ? (float3*)Normals.GetUnsafeReadOnlyPtr() : null,
                    Triangles = Triangles.IsCreated && TriangleCount > 0 ? (int3*)Triangles.GetUnsafeReadOnlyPtr() : null,
                    TriangleAreaCdf = TriangleAreaCdf.IsCreated && TriangleCount > 0 ? (float*)TriangleAreaCdf.GetUnsafeReadOnlyPtr() : null,
                    VertexCount = VertexCount,
                    TriangleCount = TriangleCount,
                };
            }

            public void Dispose()
            {
                if (Vertices.IsCreated)
                    Vertices.Dispose();
                if (Normals.IsCreated)
                    Normals.Dispose();
                if (Triangles.IsCreated)
                    Triangles.Dispose();
                if (TriangleAreaCdf.IsCreated)
                    TriangleAreaCdf.Dispose();
                VertexCount = 0;
                TriangleCount = 0;
            }
        }

        private static readonly Dictionary<EntityId, CachedMeshData> s_Cache = new(16);

        public static VividParticleNativeShapeMeshView GetView(Mesh mesh)
        {
            if (mesh == null)
                return default;

            EntityId id = mesh.GetEntityId();
            if (s_Cache.TryGetValue(id, out CachedMeshData cached))
                return cached.GetView();

            cached = BuildCacheEntry(mesh);
            if (cached == null)
                return default;

            s_Cache.Add(id, cached);
            return cached.GetView();
        }

        public static void Clear()
        {
            foreach (KeyValuePair<EntityId, CachedMeshData> pair in s_Cache)
                pair.Value.Dispose();
            s_Cache.Clear();
        }

        private static CachedMeshData BuildCacheEntry(Mesh mesh)
        {
            if (mesh == null || !mesh.isReadable)
                return null;

            Vector3[] srcVertices = mesh.vertices;
            if (srcVertices == null || srcVertices.Length == 0)
                return null;

            Vector3[] srcNormals = mesh.normals;
            bool hasNormals = srcNormals != null && srcNormals.Length == srcVertices.Length;
            int[] srcIndices = mesh.triangles;
            int triCount = srcIndices != null ? srcIndices.Length / 3 : 0;

            var entry = new CachedMeshData
            {
                VertexCount = srcVertices.Length,
                TriangleCount = triCount,
                Vertices = new NativeArray<float3>(srcVertices.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory),
                Normals = new NativeArray<float3>(srcVertices.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory),
            };

            for (int i = 0; i < srcVertices.Length; i++)
            {
                Vector3 v = srcVertices[i];
                entry.Vertices[i] = new float3(v.x, v.y, v.z);
                if (hasNormals)
                {
                    Vector3 n = srcNormals[i];
                    entry.Normals[i] = math.normalizesafe(new float3(n.x, n.y, n.z), new float3(0.0f, 1.0f, 0.0f));
                }
                else
                {
                    entry.Normals[i] = math.normalizesafe(entry.Vertices[i], new float3(0.0f, 1.0f, 0.0f));
                }
            }

            if (triCount > 0)
            {
                entry.Triangles = new NativeArray<int3>(triCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                entry.TriangleAreaCdf = new NativeArray<float>(triCount, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);

                float totalArea = 0.0f;
                for (int t = 0; t < triCount; t++)
                {
                    int i0 = math.clamp(srcIndices[t * 3], 0, srcVertices.Length - 1);
                    int i1 = math.clamp(srcIndices[t * 3 + 1], 0, srcVertices.Length - 1);
                    int i2 = math.clamp(srcIndices[t * 3 + 2], 0, srcVertices.Length - 1);
                    entry.Triangles[t] = new int3(i0, i1, i2);

                    float3 p0 = entry.Vertices[i0];
                    float3 p1 = entry.Vertices[i1];
                    float3 p2 = entry.Vertices[i2];
                    float area = 0.5f * math.length(math.cross(p1 - p0, p2 - p0));
                    totalArea += math.max(area, 1e-6f);
                    entry.TriangleAreaCdf[t] = totalArea;
                }

                float invTotal = totalArea > 1e-6f ? 1.0f / totalArea : 1.0f / triCount;
                for (int t = 0; t < triCount; t++)
                    entry.TriangleAreaCdf[t] = t == triCount - 1 ? 1.0f : entry.TriangleAreaCdf[t] * invTotal;
            }

            return entry;
        }
    }
}
