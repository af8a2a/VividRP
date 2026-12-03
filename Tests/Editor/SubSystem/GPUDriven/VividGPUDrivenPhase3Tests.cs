using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.Tests
{
    public sealed class VividGPUDrivenPhase3Tests
    {
        [Test]
        public void MeshletPositionQuant_StructAbiMatchesHlslLayout()
        {
            Assert.That(typeof(VividMeshletPositionQuant).IsLayoutSequential, Is.True);
            Assert.That(UnsafeUtility.SizeOf<VividMeshletPositionQuant>(), Is.EqualTo(16));
            Assert.That(Marshal.OffsetOf<VividMeshletPositionQuant>(nameof(VividMeshletPositionQuant.OriginGridX)).ToInt32(), Is.EqualTo(0));
            Assert.That(Marshal.OffsetOf<VividMeshletPositionQuant>(nameof(VividMeshletPositionQuant.OriginGridY)).ToInt32(), Is.EqualTo(4));
            Assert.That(Marshal.OffsetOf<VividMeshletPositionQuant>(nameof(VividMeshletPositionQuant.OriginGridZ)).ToInt32(), Is.EqualTo(8));
            Assert.That(Marshal.OffsetOf<VividMeshletPositionQuant>(nameof(VividMeshletPositionQuant.Step)).ToInt32(), Is.EqualTo(12));
        }

        [Test]
        public void PositionQuantizer_SharedBoundaryVerticesDecodeBitIdenticallyAcrossClusters()
        {
            float3 sharedA = new float3(12.345678f, -4.567891f, 89.012344f);
            float3 sharedB = new float3(-0.001234f, 33.777779f, -19.250001f);

            var vertices = new List<VividMeshletVertex>
            {
                // Cluster 0: spans near [-20, 15]
                VividMeshletVertexPacking.Pack(new float3(-18.2f, -9.1f, 70.0f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                VividMeshletVertexPacking.Pack(sharedA, new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                VividMeshletVertexPacking.Pack(sharedB, new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                // Cluster 1: completely different local origin spanning [0, 140]
                VividMeshletVertexPacking.Pack(sharedA, new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                VividMeshletVertexPacking.Pack(sharedB, new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                VividMeshletVertexPacking.Pack(new float3(135.5f, 45.2f, 120.75f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
            };

            var meshlets = new List<VividMeshlet>
            {
                new VividMeshlet { VertexOffset = 0u, PackedVertexTriangleCounts = 3u | (1u << 16) },
                new VividMeshlet { VertexOffset = 3u, PackedVertexTriangleCounts = 3u | (1u << 16) },
            };

            var packed = new List<uint2>();
            var quants = new List<VividMeshletPositionQuant>();
            float step = VividMeshletPositionQuantizer.Build(meshlets, vertices, packed, quants);

            Assert.That(packed.Count, Is.EqualTo(vertices.Count));
            Assert.That(quants.Count, Is.EqualTo(2));
            Assert.That(quants[0].Step, Is.EqualTo(step));
            Assert.That(quants[1].Step, Is.EqualTo(step));
            // Cluster origins differ because each cluster's local min differs.
            Assert.That(
                quants[0].OriginGridX != quants[1].OriginGridX
                || quants[0].OriginGridY != quants[1].OriginGridY
                || quants[0].OriginGridZ != quants[1].OriginGridZ,
                Is.True);

            float3 decA0 = VividMeshletPositionQuantizer.DecodePosition(packed[1], quants[0]);
            float3 decA1 = VividMeshletPositionQuantizer.DecodePosition(packed[3], quants[1]);
            float3 decB0 = VividMeshletPositionQuantizer.DecodePosition(packed[2], quants[0]);
            float3 decB1 = VividMeshletPositionQuantizer.DecodePosition(packed[4], quants[1]);

            // Exact bit-for-bit equality guarantees zero cracks along cluster seams.
            Assert.That(BitConverter.SingleToInt32Bits(decA0.x), Is.EqualTo(BitConverter.SingleToInt32Bits(decA1.x)));
            Assert.That(BitConverter.SingleToInt32Bits(decA0.y), Is.EqualTo(BitConverter.SingleToInt32Bits(decA1.y)));
            Assert.That(BitConverter.SingleToInt32Bits(decA0.z), Is.EqualTo(BitConverter.SingleToInt32Bits(decA1.z)));
            Assert.That(BitConverter.SingleToInt32Bits(decB0.x), Is.EqualTo(BitConverter.SingleToInt32Bits(decB1.x)));
            Assert.That(BitConverter.SingleToInt32Bits(decB0.y), Is.EqualTo(BitConverter.SingleToInt32Bits(decB1.y)));
            Assert.That(BitConverter.SingleToInt32Bits(decB0.z), Is.EqualTo(BitConverter.SingleToInt32Bits(decB1.z)));

            float maxAllowedError = step * 0.51f;
            for (int m = 0; m < meshlets.Count; m++)
            {
                int vStart = (int)meshlets[m].VertexOffset;
                int vCount = (int)meshlets[m].VertexCount;
                for (int i = 0; i < vCount; i++)
                {
                    float3 orig = vertices[vStart + i].Position;
                    float3 decoded = VividMeshletPositionQuantizer.DecodePosition(packed[vStart + i], quants[m]);
                    float3 err = math.abs(orig - decoded);
                    Assert.That(err.x, Is.LessThanOrEqualTo(maxAllowedError));
                    Assert.That(err.y, Is.LessThanOrEqualTo(maxAllowedError));
                    Assert.That(err.z, Is.LessThanOrEqualTo(maxAllowedError));
                }
            }
        }

        [Test]
        public void PositionQuantizer_HandlesLargeWorldCoordinatesWithoutOverflow()
        {
            var vertices = new List<VividMeshletVertex>
            {
                VividMeshletVertexPacking.Pack(new float3(-250000f, 100000f, -50000f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                VividMeshletVertexPacking.Pack(new float3(-249000f, 100500f, -49200f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
                VividMeshletVertexPacking.Pack(new float3(float.NaN, float.PositiveInfinity, 1.0f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero),
            };
            var meshlets = new List<VividMeshlet>
            {
                new VividMeshlet { VertexOffset = 0u, PackedVertexTriangleCounts = 3u | (1u << 16) },
            };

            var packed = new List<uint2>();
            var quants = new List<VividMeshletPositionQuant>();
            float step = VividMeshletPositionQuantizer.Build(meshlets, vertices, packed, quants);

            Assert.That(math.isfinite(step) && step > 0f, Is.True);
            for (int i = 0; i < 2; i++)
            {
                float3 decoded = VividMeshletPositionQuantizer.DecodePosition(packed[i], quants[0]);
                Assert.That(math.all(math.isfinite(decoded)), Is.True);
                Assert.That(math.length(decoded - vertices[i].Position), Is.LessThanOrEqualTo(step * 2.0f));
            }
            float3 sanitized = VividMeshletPositionQuantizer.DecodePosition(packed[2], quants[0]);
            Assert.That(math.all(math.isfinite(sanitized)), Is.True);
        }

        [Test]
        public void GeometryStreamingManager_EnforcesBudgetPromotesOnDemandEvictsLRUAndAllocatesZero()
        {
            using var manager = new VividGeometryStreamingManager();

            // 3 assets, each with 4 LOD levels: root=10KB, L1=40KB, L2=120KB, L3=300KB cumulative
            long[] curve = { 10_000L, 40_000L, 120_000L, 300_000L };
            int s0 = manager.RegisterAssetForTests(EntityId.FromULong(101ul), curve, frameIndex: 1, startAtRootOnly: true);
            int s1 = manager.RegisterAssetForTests(EntityId.FromULong(102ul), curve, frameIndex: 1, startAtRootOnly: true);
            int s2 = manager.RegisterAssetForTests(EntityId.FromULong(103ul), curve, frameIndex: 1, startAtRootOnly: true);

            Assert.That(s0, Is.EqualTo(0));
            Assert.That(s1, Is.EqualTo(1));
            Assert.That(s2, Is.EqualTo(2));
            // Root LOD 0 is always resident for all 3 assets (3 * 10KB = 30KB).
            Assert.That(manager.TotalResidentBytes, Is.EqualTo(30_000L));

            uint[] feedback = new uint[3];
            // Budget = 200KB: enough to promote asset 0 to L2 (120KB) + asset 1 to L1 (40KB) + asset 2 root (10KB) = 170KB.
            const long budget = 200_000L;

            // Frame 2: asset 0 requests L3 (encoded as 4), asset 1 requests L1 (encoded as 2), asset 2 not visible (0).
            feedback[0] = 4u;
            feedback[1] = 2u;
            feedback[2] = 0u;
            bool changed = manager.ApplyFeedback(feedback, frameIndex: 2, budgetBytes: budget, evictionFrames: 10);
            Assert.That(changed, Is.True);
            Assert.That(manager.GetAssetState(0).ResidentLevelCount, Is.EqualTo(2));
            Assert.That(manager.GetAssetState(1).ResidentLevelCount, Is.EqualTo(2));
            Assert.That(manager.GetAssetState(2).ResidentLevelCount, Is.EqualTo(1));
            Assert.That(manager.TotalResidentBytes, Is.LessThanOrEqualTo(budget));

            // Frame 3: asset 0 continues requesting L3 -> promotes to L2 (120KB + 40KB + 10KB = 170KB <= 200KB).
            changed = manager.ApplyFeedback(feedback, frameIndex: 3, budgetBytes: budget, evictionFrames: 10);
            Assert.That(changed, Is.True);
            Assert.That(manager.GetAssetState(0).ResidentLevelCount, Is.EqualTo(3));
            Assert.That(manager.TotalResidentBytes, Is.EqualTo(170_000L));

            // Frame 20: asset 0 and 1 become invisible while asset 2 demands L2 -> LRU evicts cold asset 0/1 to make room.
            feedback[0] = 0u;
            feedback[1] = 0u;
            feedback[2] = 3u;
            manager.ApplyFeedback(feedback, frameIndex: 20, budgetBytes: budget, evictionFrames: 10);
            manager.ApplyFeedback(feedback, frameIndex: 21, budgetBytes: budget, evictionFrames: 10);
            Assert.That(manager.GetAssetState(2).ResidentLevelCount, Is.GreaterThanOrEqualTo(2));
            Assert.That(manager.GetAssetState(0).ResidentLevelCount, Is.LessThan(3));
            Assert.That(manager.TotalResidentBytes, Is.LessThanOrEqualTo(budget));

            // Even with a 0-byte budget, root LOD 0 is NEVER evicted (watertight fallback invariant).
            feedback[0] = 0u;
            feedback[1] = 0u;
            feedback[2] = 0u;
            manager.ApplyFeedback(feedback, frameIndex: 50, budgetBytes: 0L, evictionFrames: 5);
            manager.ApplyFeedback(feedback, frameIndex: 51, budgetBytes: 0L, evictionFrames: 5);
            Assert.That(manager.GetAssetState(0).ResidentLevelCount, Is.EqualTo(1));
            Assert.That(manager.GetAssetState(1).ResidentLevelCount, Is.EqualTo(1));
            Assert.That(manager.GetAssetState(2).ResidentLevelCount, Is.EqualTo(1));
            Assert.That(manager.TotalResidentBytes, Is.EqualTo(30_000L));

            // Steady-state zero managed allocation check.
            feedback[0] = 1u;
            feedback[1] = 1u;
            feedback[2] = 1u;
            for (int w = 0; w < 4; w++)
                manager.ApplyFeedback(feedback, frameIndex: 60 + w, budgetBytes: budget, evictionFrames: 10);

            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
                manager.ApplyFeedback(feedback, frameIndex: 70 + i, budgetBytes: budget, evictionFrames: 10);
            long allocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.That(allocBytes, Is.Zero);
        }

        [Test]
        public void BufferSet_UploadsQuantizedPositionAndStreamingFeedbackBuffers()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.MutableVertices.Add(VividMeshletVertexPacking.Pack(new float3(1.25f, -2.5f, 3.75f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero));
            sceneData.MutableVertices.Add(VividMeshletVertexPacking.Pack(new float3(2.25f, -1.5f, 4.75f), new float3(0, 1, 0), new float4(1, 0, 0, 1), float2.zero));
            sceneData.MutableMeshlets.Add(new VividMeshlet { VertexOffset = 0u, PackedVertexTriangleCounts = 2u | (1u << 16) });
            sceneData.MutableIndices.AddRange(new byte[] { 0, 1, 0, 0 });
            VividGPUDrivenBufferSetTests.AddMeshLODNode(sceneData, new VividMeshLODNode { MeshletCount = 1 });
            sceneData.MutableMeshLODStreamingFeedbackMap.Add(1u);

            using var bufferSet = new VividGPUDrivenBufferSet();
            bufferSet.Upload(sceneData);

            Assert.That(bufferSet.SharedVertexPositionBuffer, Is.Not.Null);
            Assert.That(bufferSet.SharedVertexPositionBuffer.count, Is.EqualTo(2));
            Assert.That(bufferSet.SharedVertexPositionBuffer.stride, Is.EqualTo(8));
            Assert.That(bufferSet.SharedMeshletPositionQuantBuffer, Is.Not.Null);
            Assert.That(bufferSet.SharedMeshletPositionQuantBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.SharedMeshletPositionQuantBuffer.stride, Is.EqualTo(16));
            Assert.That(bufferSet.MeshLODStreamingFeedbackMapBuffer, Is.Not.Null);
            Assert.That(bufferSet.MeshLODStreamingFeedbackMapBuffer.count, Is.EqualTo(1));
            Assert.That(bufferSet.MeshLODStreamingFeedbackMapBuffer.stride, Is.EqualTo(4));
        }

        [Test]
        public void GPUDrivenSettingsVolume_ResolvesGeometryStreamingDefaultsAndOverrides()
        {
            var defaults = GPUDrivenSettingsVolume.ResolveSettings(null);
            Assert.That(defaults.enableGeometryStreaming, Is.EqualTo(VividGPUDrivenDefaults.EnableGeometryStreaming));
            Assert.That(defaults.geometryStreamingBudgetMB, Is.EqualTo(VividGPUDrivenDefaults.GeometryStreamingBudgetMB));
            Assert.That(defaults.geometryStreamingEvictionFrames, Is.EqualTo(VividGPUDrivenDefaults.GeometryStreamingEvictionFrames));

            var volume = ScriptableObject.CreateInstance<GPUDrivenSettingsVolume>();
            try
            {
                volume.active = true;
                volume.enableGeometryStreaming.Override(true);
                volume.geometryStreamingBudgetMB.Override(512.0f);
                volume.geometryStreamingEvictionFrames.Override(90);

                var resolved = GPUDrivenSettingsVolume.ResolveSettings(volume);
                Assert.That(resolved.enableGeometryStreaming, Is.True);
                Assert.That(resolved.geometryStreamingBudgetMB, Is.EqualTo(512.0f));
                Assert.That(resolved.geometryStreamingEvictionFrames, Is.EqualTo(90));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(volume);
            }
        }
    }
}
