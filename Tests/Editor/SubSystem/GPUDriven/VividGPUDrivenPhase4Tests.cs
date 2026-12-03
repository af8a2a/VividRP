using System;
using System.IO;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.GPUDriven.Meshlets;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.PrimitiveScene;

namespace VividRP.Tests.Editor.SubSystem.GPUDriven
{
    public sealed class VividGPUDrivenPhase4Tests
    {
        [Test]
        public void MeshletVertexAux_HasSequentialEightByteGpuLayoutAndRoundTripsAttributes()
        {
            Assert.That(typeof(VividMeshletVertexAux).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshletVertexAux>(), Is.EqualTo(8));
            Assert.That(Marshal.OffsetOf<VividMeshletVertexAux>(nameof(VividMeshletVertexAux.ColorRGBA8)).ToInt32(), Is.EqualTo(0));
            Assert.That(Marshal.OffsetOf<VividMeshletVertexAux>(nameof(VividMeshletVertexAux.PackedUV1)).ToInt32(), Is.EqualTo(4));

            float4 expectedColor = new(0.25f, 0.50f, 0.75f, 1.0f);
            float2 expectedUV1 = new(1.5f, -0.25f);
            VividMeshletVertexAux packed = VividMeshletVertexAuxPacking.Pack(expectedColor, expectedUV1);

            float4 decodedColor = packed.Color;
            float2 decodedUV1 = packed.UV1;

            Assert.That(decodedColor.x, Is.EqualTo(expectedColor.x).Within(1.0f / 255.0f));
            Assert.That(decodedColor.y, Is.EqualTo(expectedColor.y).Within(1.0f / 255.0f));
            Assert.That(decodedColor.z, Is.EqualTo(expectedColor.z).Within(1.0f / 255.0f));
            Assert.That(decodedColor.w, Is.EqualTo(expectedColor.w).Within(1.0f / 255.0f));
            Assert.That(decodedUV1.x, Is.EqualTo(expectedUV1.x).Within(1e-3f));
            Assert.That(decodedUV1.y, Is.EqualTo(expectedUV1.y).Within(1e-3f));

            Assert.That(VividMeshletVertexAux.Default.ColorRGBA8, Is.EqualTo(0xFFFFFFFFu));
            Assert.That(VividMeshletVertexAux.Default.PackedUV1, Is.EqualTo(0u));
        }

        [Test]
        public void BinarySerializer_RoundTripsV8VertexAuxAndReadsLegacyV7WithEmptyAux()
        {
            int[] levelCounts = { 1 };
            var group = new VividMeshLODGroup { Bounds = new float4(0f, 0f, 0f, 1f), Error = 0f };
            var node = new VividMeshLODNodePacked
            {
                GroupIndex = 0u,
                ParentGroupIndex = VividMeshLODNodePacked.InvalidGroupIndex,
                MeshletStartIndex = 0u,
                PackedMeshletCountLevel = 1u,
            };
            var meshlet = VividMeshletMetadataPacking.PackMeshlet(0u, 0u, 2u, 1u, new float4(0f, 0f, 0f, 1f), new float3(0f, 1f, 0f), 0.5f);
            VividMeshletVertex[] vertices =
            {
                VividMeshletVertexPacking.Pack(new float3(0f, 0f, 0f), new float3(0f, 1f, 0f), new float4(1f, 0f, 0f, 1f), new float2(0f, 0f)),
                VividMeshletVertexPacking.Pack(new float3(1f, 0f, 0f), new float3(0f, 1f, 0f), new float4(1f, 0f, 0f, 1f), new float2(1f, 0f)),
            };
            VividMeshletVertexAux[] aux =
            {
                VividMeshletVertexAuxPacking.Pack(new float4(1f, 0f, 0.5f, 1f), new float2(0.25f, 0.75f)),
                VividMeshletVertexAuxPacking.Pack(new float4(0f, 1f, 0.25f, 0.5f), new float2(-1.0f, 2.0f)),
            };
            byte[] indices = { 0, 1, 0 };

            byte[] v8Blob = VividMeshletCollectionBinarySerializer.Serialize(
                levelCounts,
                new[] { node },
                new[] { group },
                new[] { meshlet },
                vertices,
                indices,
                aux);

            Assert.That(BitConverter.ToUInt32(v8Blob, 4), Is.EqualTo(VividMeshletCollectionBinarySerializer.CurrentVersion));

            VividMeshletCollectionBinarySerializer.Deserialize(
                v8Blob,
                out int[] decodedLevels,
                out VividMeshLODNodePacked[] decodedNodes,
                out VividMeshLODGroup[] decodedGroups,
                out VividMeshlet[] decodedMeshlets,
                out VividMeshletVertex[] decodedVertices,
                out byte[] decodedIndices,
                out VividMeshletVertexAux[] decodedAux);

            CollectionAssert.AreEqual(levelCounts, decodedLevels);
            CollectionAssert.AreEqual(new[] { node }, decodedNodes);
            CollectionAssert.AreEqual(new[] { group }, decodedGroups);
            CollectionAssert.AreEqual(new[] { meshlet }, decodedMeshlets);
            CollectionAssert.AreEqual(vertices, decodedVertices);
            CollectionAssert.AreEqual(indices, decodedIndices);
            CollectionAssert.AreEqual(aux, decodedAux);

            // Synthesize a genuine v7 blob (no trailing vertexAuxBuffer) and verify seamless backward compatibility.
            using var payloadStream = new MemoryStream();
            using (var w = new BinaryWriter(payloadStream))
            {
                w.Write(levelCounts.Length);
                w.Write(levelCounts[0]);
                w.Write(1);
                w.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<VividMeshLODGroup>(new[] { group })));
                w.Write(1);
                w.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<VividMeshLODNodePacked>(new[] { node })));
                w.Write(1);
                w.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<VividMeshlet>(new[] { meshlet })));
                w.Write(vertices.Length);
                w.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<VividMeshletVertex>(vertices)));
                w.Write(indices.Length);
                w.Write(indices);
            }

            byte[] v7Payload = payloadStream.ToArray();
            byte[] v7Compressed = VividLZ4Codec.Compress(v7Payload);
            using var v7Stream = new MemoryStream();
            using (var w = new BinaryWriter(v7Stream))
            {
                w.Write(0x564D4342u);
                w.Write(7u);
                w.Write(VividMeshletCollectionBinarySerializer.LZ4CompressionCodec);
                w.Write(v7Payload.Length);
                w.Write(v7Compressed.Length);
                w.Write(v7Compressed);
            }

            VividMeshletCollectionBinarySerializer.Deserialize(
                v7Stream.ToArray(),
                out _,
                out _,
                out _,
                out _,
                out VividMeshletVertex[] v7Vertices,
                out _,
                out VividMeshletVertexAux[] v7Aux);

            CollectionAssert.AreEqual(vertices, v7Vertices);
            Assert.That(v7Aux, Is.Empty);
        }

        [Test]
        public void PrimitiveDrawSectionFlagsPacking_PreservesBaseFlagsAndHalfWpoDisableDistance()
        {
            VividPrimitiveDrawSectionFlags baseFlags = VividPrimitiveDrawSectionFlags.Valid | VividPrimitiveDrawSectionFlags.Terrain;
            const float expectedDistance = 42.5f;

            VividPrimitiveDrawSectionFlags packed = VividPrimitiveDrawSectionFlagsPacking.Pack(baseFlags, expectedDistance);

            Assert.That((packed & VividPrimitiveDrawSectionFlags.Valid) != 0, Is.True);
            Assert.That((packed & VividPrimitiveDrawSectionFlags.Terrain) != 0, Is.True);
            Assert.That(VividPrimitiveDrawSectionFlagsPacking.UnpackBaseFlags(packed), Is.EqualTo(baseFlags));
            Assert.That(VividPrimitiveDrawSectionFlagsPacking.UnpackWpoDisableDistance(packed), Is.EqualTo(expectedDistance).Within(0.1f));

            VividPrimitiveDrawSectionFlags zeroPacked = VividPrimitiveDrawSectionFlagsPacking.Pack(VividPrimitiveDrawSectionFlags.Valid, 0.0f);
            Assert.That(VividPrimitiveDrawSectionFlagsPacking.UnpackWpoDisableDistance(zeroPacked), Is.EqualTo(0.0f));
            Assert.That(VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(0f, 35f), Is.EqualTo(35f));
            Assert.That(VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(50f, 35f), Is.EqualTo(35f));
            Assert.That(VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(20f, 35f), Is.EqualTo(20f));
            Assert.That(VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void MeshletBuilder_PreserveAreaScaleAndCrossSubmeshSeamLocking_BehaveCorrectly()
        {
            Assert.That(VividMeshletCollectionBuilder.ComputeAreaPreservationScale(10f, 10f), Is.EqualTo(1.0f));
            Assert.That(VividMeshletCollectionBuilder.ComputeAreaPreservationScale(10f, 12f), Is.EqualTo(1.0f));
            Assert.That(VividMeshletCollectionBuilder.ComputeAreaPreservationScale(16f, 9f), Is.EqualTo(4f / 3f).Within(1e-4f));
            Assert.That(VividMeshletCollectionBuilder.ComputeAreaPreservationScale(100f, 1f, 1.35f), Is.EqualTo(1.35f).Within(1e-5f));

            // Build a 2-submesh quad strip sharing vertices 2 and 3 along the material seam.
            var mesh = new Mesh { name = "TwoSubmeshSeamTest" };
            try
            {
                mesh.vertices = new[]
                {
                    new Vector3(0f, 0f, 0f), // 0 (submesh 0 only)
                    new Vector3(0f, 1f, 0f), // 1 (submesh 0 only)
                    new Vector3(1f, 0f, 0f), // 2 (shared seam)
                    new Vector3(1f, 1f, 0f), // 3 (shared seam)
                    new Vector3(2f, 0f, 0f), // 4 (submesh 1 only)
                    new Vector3(2f, 1f, 0f), // 5 (submesh 1 only)
                };
                mesh.normals = new[]
                {
                    Vector3.back, Vector3.back, Vector3.back,
                    Vector3.back, Vector3.back, Vector3.back,
                };
                mesh.subMeshCount = 2;
                mesh.SetTriangles(new[] { 0, 1, 2, 2, 1, 3 }, 0);
                mesh.SetTriangles(new[] { 2, 3, 4, 4, 3, 5 }, 1);
                mesh.RecalculateBounds();

                using Mesh.MeshDataArray dataArray = Mesh.AcquireReadOnlyMeshData(mesh);
                Mesh.MeshData data = dataArray[0];
                using var allIndices = new NativeArray<uint>(new uint[] { 0, 1, 2, 2, 1, 3, 2, 3, 4, 4, 3, 5 }, Allocator.Temp);
                using var remap = new NativeArray<uint>(new uint[] { 0, 1, 2, 3, 4, 5 }, Allocator.Temp);
                NativeArray<uint> sub0Indices = allIndices.GetSubArray(0, 6);

                using NativeArray<byte> locks = VividMeshletCollectionBuilder.ComputeCrossSubmeshLocks(
                    data,
                    allIndices,
                    sub0Indices,
                    0,
                    remap,
                    Allocator.Temp);

                Assert.That(locks[0], Is.EqualTo(0));
                Assert.That(locks[1], Is.EqualTo(0));
                Assert.That(locks[2], Is.EqualTo((byte) meshopt_SimplifyVertexFlags.Lock));
                Assert.That(locks[3], Is.EqualTo((byte) meshopt_SimplifyVertexFlags.Lock));
                Assert.That(locks[4], Is.EqualTo(0));
                Assert.That(locks[5], Is.EqualTo(0));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }
}
