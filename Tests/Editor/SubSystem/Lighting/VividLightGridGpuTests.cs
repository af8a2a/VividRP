using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.Lighting;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests.SubSystem.Lighting
{
    public sealed class VividLightGridGpuTests
    {
        private const int ViewLightCullProxyStride = 64; // Exact 64B VividViewLightCullProxy (FP16 axes) in VividLightGrid.compute
        private const int CoarseTileMaxLights = 1024;

        [Test]
        public void ZParams_ForwardAndInverseSlicesAreExactAndMonotonic()
        {
            VerifyZParamsForSliceCount(0.1f, 500.0f, 32);
            VerifyZParamsForSliceCount(0.3f, 2000.0f, 64);
        }

        private static void VerifyZParamsForSliceCount(float nearClip, float farClip, int sliceCount)
        {
            Vector4 zParams = LightGridPass.ComputeZParams(nearClip, farClip, sliceCount);
            Assert.Greater(zParams.x, 0.0f);
            Assert.Greater(zParams.z, 0.0f);
            Assert.That(zParams.w, Is.EqualTo(1.0f / zParams.z).Within(1e-5f));

            int ComputeSlice(float z)
            {
                float logArg = math.max(z * zParams.x + zParams.y, 1.0f);
                int s = (int)math.floor(math.log2(logArg) * zParams.z);
                return math.clamp(s, 0, sliceCount - 1);
            }

            float ComputeSliceBoundaryZ(int s)
            {
                if (s <= 0) return nearClip;
                if (s >= sliceCount) return farClip;
                return (math.exp2(s * zParams.w) - zParams.y) / zParams.x;
            }

            Assert.AreEqual(0, ComputeSlice(nearClip));
            Assert.AreEqual(sliceCount - 1, ComputeSlice(farClip));

            float prevBoundary = ComputeSliceBoundaryZ(0);
            Assert.That(prevBoundary, Is.EqualTo(nearClip).Within(1e-4f));
            for (int s = 1; s <= sliceCount; s++)
            {
                float nextBoundary = ComputeSliceBoundaryZ(s);
                Assert.Greater(nextBoundary, prevBoundary);
                float midZ = 0.5f * (prevBoundary + nextBoundary);
                Assert.AreEqual(s - 1, ComputeSlice(midZ), $"Midpoint of slice {s - 1} must map back to slice {s - 1}");
                prevBoundary = nextBoundary;
            }
            Assert.That(prevBoundary, Is.EqualTo(farClip).Within(1e-3f));
        }

        [Test]
        public void VividLightGridCompute_DirectPath_BuildsFourBucketsInExactSlotOrder()
        {
            ComputeShader cs = LoadLightGridComputeShader();
            if (cs == null)
                Assert.Ignore("VividLightGrid.compute not found in PipelineResources or AssetDatabase.");

            const int totalSlots = 64;
            const int width = 256;
            const int height = 256;
            const int tileSize = 32;
            const int tileCountX = width / tileSize;
            const int tileCountY = height / tileSize;
            const int sliceCount = 32;
            const float nearClip = 0.5f;
            const float farClip = 100.0f;

            var cullPool = new VividLocalLightCullGpuData[totalSlots];
            uint[] visibleSlots = { 7u, 19u, 31u, 45u };

            // Camera at origin looking down +Z (Unity worldToCameraMatrix has -Z forward).
            float3 lightPos = new float3(0.0f, 0.0f, 10.0f);
            float4 identityRot = new float4(0.0f, 0.0f, 0.0f, 1.0f);

            // Slot 7: Shadowed Point (bucket 0 = SP)
            cullPool[7] = MakeCullEntry(lightPos, 4.0f, identityRot, VividLocalLightKind.Point, (uint)VividLocalLightFlags.CastShadows, 0.0f, 0.0f, 0.0f, 0u);
            // Slot 19: Shadowed Rect Area (bucket 1 = SA)
            cullPool[19] = MakeCullEntry(lightPos, 4.0f, identityRot, VividLocalLightKind.Rect, (uint)(VividLocalLightFlags.CastShadows | VividLocalLightFlags.IsArea), 1.0f, 1.0f, 4.0f, 1u);
            // Slot 31: Unshadowed Point (bucket 2 = UP)
            cullPool[31] = MakeCullEntry(lightPos, 4.0f, identityRot, VividLocalLightKind.Point, 0u, 0.0f, 0.0f, 0.0f, 2u);
            // Slot 45: Unshadowed Tube Area (bucket 3 = UA)
            cullPool[45] = MakeCullEntry(lightPos, 4.0f, identityRot, VividLocalLightKind.Tube, (uint)VividLocalLightFlags.IsArea, 1.0f, 4.0f, 4.0f, 3u);

            DispatchLightGridAndReadback(
                cs,
                cullPool,
                visibleSlots,
                width,
                height,
                tileCountX,
                tileCountY,
                sliceCount,
                nearClip,
                farClip,
                useCoarseBinning: false,
                out uint2[] numCulledGrid,
                out uint[] culledDataGrid);

            Vector4 zParams = LightGridPass.ComputeZParams(nearClip, farClip, sliceCount);
            int targetSlice = math.clamp((int)math.floor(math.log2(math.max(10.0f * zParams.x + zParams.y, 1.0f)) * zParams.z), 0, sliceCount - 1);
            int centerCellIdx = (targetSlice * tileCountY + (tileCountY / 2)) * tileCountX + (tileCountX / 2);

            uint2 centerHeader = numCulledGrid[centerCellIdx];
            uint sp = centerHeader.y & 0xFFu;
            uint sa = (centerHeader.y >> 8) & 0xFFu;
            uint up = (centerHeader.y >> 16) & 0xFFu;
            uint ua = (centerHeader.y >> 24) & 0xFFu;

            Assert.AreEqual(1u, sp, "Expected 1 shadowed punctual light in center cell.");
            Assert.AreEqual(1u, sa, "Expected 1 shadowed area light in center cell.");
            Assert.AreEqual(1u, up, "Expected 1 unshadowed punctual light in center cell.");
            Assert.AreEqual(1u, ua, "Expected 1 unshadowed area light in center cell.");

            uint baseOff = centerHeader.x;
            Assert.AreEqual(7u, culledDataGrid[baseOff + 0]);
            Assert.AreEqual(19u, culledDataGrid[baseOff + 1]);
            Assert.AreEqual(31u, culledDataGrid[baseOff + 2]);
            Assert.AreEqual(45u, culledDataGrid[baseOff + 3]);

            // Far corner cell at slice 31 should have 0 lights
            int cornerCellIdx = ((sliceCount - 1) * tileCountY + 0) * tileCountX + 0;
            Assert.AreEqual(0u, numCulledGrid[cornerCellIdx].y, "Far corner cell should contain 0 lights.");
        }

        [Test]
        public void VividLightGridCompute_CoarseBinningPath_Over64Lights_NeverEvictsShadowedLights()
        {
            ComputeShader cs = LoadLightGridComputeShader();
            if (cs == null)
                Assert.Ignore("VividLightGrid.compute not found in PipelineResources or AssetDatabase.");

            const int totalSlots = 320;
            const int visibleCount = 270;
            const int width = 256;
            const int height = 256;
            const int tileSize = 32;
            const int tileCountX = width / tileSize;
            const int tileCountY = height / tileSize;
            const int sliceCount = 32;
            const float nearClip = 0.5f;
            const float farClip = 100.0f;

            var cullPool = new VividLocalLightCullGpuData[totalSlots];
            var visibleSlots = new uint[visibleCount];
            float3 lightPos = new float3(0.0f, 0.0f, 10.0f);
            float4 identityRot = new float4(0.0f, 0.0f, 0.0f, 1.0f);

            // 2 Shadowed Punctual (slots 5, 11), 2 Shadowed Area (slots 17, 23), 266 Unshadowed Punctual (slots 30..295)
            // Exercises >128 LDS spill-write path and 255-light per-cell cap.
            uint[] shadowedSlots = { 5u, 11u, 17u, 23u };
            cullPool[5] = MakeCullEntry(lightPos, 5.0f, identityRot, VividLocalLightKind.Point, (uint)VividLocalLightFlags.CastShadows, 0.0f, 0.0f, 0.0f, 0u);
            cullPool[11] = MakeCullEntry(lightPos, 5.0f, identityRot, VividLocalLightKind.Point, (uint)VividLocalLightFlags.CastShadows, 0.0f, 0.0f, 0.0f, 0u);
            cullPool[17] = MakeCullEntry(lightPos, 5.0f, identityRot, VividLocalLightKind.Rect, (uint)(VividLocalLightFlags.CastShadows | VividLocalLightFlags.IsArea), 1.0f, 1.0f, 5.0f, 1u);
            cullPool[23] = MakeCullEntry(lightPos, 5.0f, identityRot, VividLocalLightKind.Tube, (uint)(VividLocalLightFlags.CastShadows | VividLocalLightFlags.IsArea), 1.0f, 5.0f, 5.0f, 1u);
            for (int i = 0; i < 4; i++)
                visibleSlots[i] = shadowedSlots[i];

            for (int i = 0; i < visibleCount - 4; i++)
            {
                uint slot = (uint)(30 + i);
                cullPool[slot] = MakeCullEntry(lightPos, 5.0f, identityRot, VividLocalLightKind.Point, 0u, 0.0f, 0.0f, 0.0f, 2u);
                visibleSlots[4 + i] = slot;
            }

            DispatchLightGridAndReadback(
                cs,
                cullPool,
                visibleSlots,
                width,
                height,
                tileCountX,
                tileCountY,
                sliceCount,
                nearClip,
                farClip,
                useCoarseBinning: true,
                out uint2[] numCulledGrid,
                out uint[] culledDataGrid);

            Vector4 zParams = LightGridPass.ComputeZParams(nearClip, farClip, sliceCount);
            int targetSlice = math.clamp((int)math.floor(math.log2(math.max(10.0f * zParams.x + zParams.y, 1.0f)) * zParams.z), 0, sliceCount - 1);
            int centerCellIdx = (targetSlice * tileCountY + (tileCountY / 2)) * tileCountX + (tileCountX / 2);

            uint2 centerHeader = numCulledGrid[centerCellIdx];
            uint sp = centerHeader.y & 0xFFu;
            uint sa = (centerHeader.y >> 8) & 0xFFu;
            uint up = (centerHeader.y >> 16) & 0xFFu;
            uint ua = (centerHeader.y >> 24) & 0xFFu;
            uint total = sp + sa + up + ua;

            Assert.AreEqual((uint)LightGridPass.ClusterMaxLightsPerCluster, total, "Overlapping 270 lights must clamp to 255-light cell cap.");
            Assert.AreEqual(2u, sp, "All 2 shadowed punctual lights must survive cell cap.");
            Assert.AreEqual(2u, sa, "All 2 shadowed area lights must survive cell cap.");
            Assert.AreEqual((uint)(LightGridPass.ClusterMaxLightsPerCluster - 4), up, "Remaining 251 slots must be filled by unshadowed punctual lights.");
            Assert.AreEqual(0u, ua);

            uint baseOff = centerHeader.x;
            Assert.AreEqual(5u, culledDataGrid[baseOff + 0]);
            Assert.AreEqual(11u, culledDataGrid[baseOff + 1]);
            Assert.AreEqual(17u, culledDataGrid[baseOff + 2]);
            Assert.AreEqual(23u, culledDataGrid[baseOff + 3]);
            // Verify exact order across the 128-entry LDS fast-path / spill-write boundary
            Assert.AreEqual(30u + 123u, culledDataGrid[baseOff + 127], "Last LDS entry (index 127) must match exact visible order.");
            Assert.AreEqual(30u + 124u, culledDataGrid[baseOff + 128], "First spill-write entry (index 128) must match exact visible order.");
            Assert.AreEqual(30u + 250u, culledDataGrid[baseOff + 254], "Last capped spill-write entry (index 254) must match exact visible order.");
        }

        private static VividLocalLightCullGpuData MakeCullEntry(
            float3 posWS,
            float range,
            float4 rotWS,
            VividLocalLightKind kind,
            uint flags,
            float p0,
            float p1,
            float p2,
            uint bucketId)
        {
            uint packedKindAndFlags =
                ((uint)kind & (uint)VividLocalLightFlags.KindMask)
                | ((bucketId & 3u) << (int)VividLocalLightFlags.BucketShift)
                | flags
                | (uint)VividLocalLightFlags.Active;
            return new VividLocalLightCullGpuData
            {
                positionWS = posWS,
                range = range,
                cullingCenterWS = posWS,
                cullingRadius = range,
                rotationWS = rotWS,
                shapeParams = new float3(p0, p1, p2),
                typeAndFlags = packedKindAndFlags,
            };
        }

        private static ComputeShader LoadLightGridComputeShader()
        {
            var res = PipelineResourceManager.Get<VividRPCoreResources>();
            if (res != null && res.VividLightGridCompute != null)
                return res.VividLightGridCompute;
            return UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Lighting/VividLightGrid.compute");
        }

        private static void DispatchLightGridAndReadback(
            ComputeShader cs,
            VividLocalLightCullGpuData[] cullPool,
            uint[] visibleSlots,
            int width,
            int height,
            int tileCountX,
            int tileCountY,
            int sliceCount,
            float nearClip,
            float farClip,
            bool useCoarseBinning,
            out uint2[] numCulledGrid,
            out uint[] culledDataGrid)
        {
            int visibleCount = visibleSlots.Length;
            int clusterCount = tileCountX * tileCountY * sliceCount;
            int coarseCountX = Mathf.Max(1, Mathf.CeilToInt(tileCountX * 0.5f));
            int coarseCountY = Mathf.Max(1, Mathf.CeilToInt(tileCountY * 0.5f));
            int coarseTileCount = coarseCountX * coarseCountY;
            int maxDataEntries = clusterCount * LightGridPass.ClusterMaxLightsPerCluster;

            // Camera at origin looking down +Z: Unity worldToCameraMatrix flips Z.
            Matrix4x4 worldToView = Matrix4x4.Scale(new Vector3(1.0f, 1.0f, -1.0f));
            Matrix4x4 proj = Matrix4x4.Perspective(60.0f, width / (float)height, nearClip, farClip);
            Matrix4x4 invProj = proj.inverse;
            Vector4 zParams = LightGridPass.ComputeZParams(nearClip, farClip, sliceCount);

            using var cullPoolBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cullPool.Length, VividLocalLightCullGpuData.Stride);
            using var visibleSlotsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, visibleCount, sizeof(uint));
            using var viewProxiesBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, visibleCount, ViewLightCullProxyStride);
            using var viewBoundsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, visibleCount, sizeof(uint) * 4);
            using var coarseCountsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, coarseTileCount, sizeof(uint));
            using var coarseIndicesBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, coarseTileCount * CoarseTileMaxLights, sizeof(uint));
            using var counterBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            using var numCulledBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, clusterCount, sizeof(uint) * 2);
            using var culledDataBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, maxDataEntries, sizeof(uint));

            cullPoolBuf.SetData(cullPool);
            visibleSlotsBuf.SetData(visibleSlots);

            int clearKernel = cs.FindKernel("ClearLightGridArgs");
            int viewKernel = cs.FindKernel("LightGridViewTransformAndBounds");
            int coarseKernel = cs.FindKernel("LightGridCoarseTileBinning");
            int injectKernel = cs.FindKernel(sliceCount == 64 ? "LightGridTileWaveInject64" : "LightGridTileWaveInject32");

            using var cmd = new CommandBuffer { name = "VividLightGridGpuTest" };
            cmd.SetComputeMatrixParam(cs, "_LightGridWorldToView", worldToView);
            cmd.SetComputeMatrixParam(cs, "_LightGridProjection", proj);
            cmd.SetComputeMatrixParam(cs, "_LightGridInvProjection", invProj);
            cmd.SetComputeVectorParam(cs, "_LightGridZParams", zParams);
            cmd.SetComputeVectorParam(cs, "_LightGridScreenSize", new Vector4(width, height, 1.0f / width, 1.0f / height));
            cmd.SetComputeVectorParam(cs, "_LightGridClipParams", new Vector4(nearClip, farClip, 32.0f, 0.0f));
            cmd.SetComputeIntParams(cs, "_LightGridDims", tileCountX, tileCountY, sliceCount, visibleCount);
            cmd.SetComputeIntParams(cs, "_LightGridCoarseDims", coarseCountX, coarseCountY, useCoarseBinning ? 1 : 0, maxDataEntries);

            cmd.SetComputeBufferParam(cs, clearKernel, "_CulledLightListCounterRW", counterBuf);
            cmd.SetComputeBufferParam(cs, clearKernel, "_CoarseTileLightCountsRW", coarseCountsBuf);
            cmd.DispatchCompute(cs, clearKernel, CoreUtils.DivRoundUp(Mathf.Max(coarseTileCount, 1), 64), 1, 1);

            cmd.SetComputeBufferParam(cs, viewKernel, "_VividLocalLightCullData", cullPoolBuf);
            cmd.SetComputeBufferParam(cs, viewKernel, "_VisibleLocalLightSlots", visibleSlotsBuf);
            cmd.SetComputeBufferParam(cs, viewKernel, "_ViewLightCullProxiesRW", viewProxiesBuf);
            cmd.SetComputeBufferParam(cs, viewKernel, "_ViewLightTileBoundsRW", viewBoundsBuf);
            cmd.DispatchCompute(cs, viewKernel, CoreUtils.DivRoundUp(visibleCount, 64), 1, 1);

            if (useCoarseBinning)
            {
                cmd.SetComputeBufferParam(cs, coarseKernel, "_ViewLightTileBounds", viewBoundsBuf);
                cmd.SetComputeBufferParam(cs, coarseKernel, "_CoarseTileLightCountsRW", coarseCountsBuf);
                cmd.SetComputeBufferParam(cs, coarseKernel, "_CoarseTileLightIndicesRW", coarseIndicesBuf);
                cmd.DispatchCompute(cs, coarseKernel, coarseCountX, coarseCountY, 1);
            }

            cmd.SetComputeBufferParam(cs, injectKernel, "_ViewLightCullProxies", viewProxiesBuf);
            cmd.SetComputeBufferParam(cs, injectKernel, "_ViewLightTileBounds", viewBoundsBuf);
            cmd.SetComputeBufferParam(cs, injectKernel, "_CoarseTileLightCounts", coarseCountsBuf);
            cmd.SetComputeBufferParam(cs, injectKernel, "_CoarseTileLightIndices", coarseIndicesBuf);
            cmd.SetComputeBufferParam(cs, injectKernel, "_CulledLightListCounterRW", counterBuf);
            cmd.SetComputeBufferParam(cs, injectKernel, "_NumCulledLightsGridRW", numCulledBuf);
            cmd.SetComputeBufferParam(cs, injectKernel, "_CulledLightDataGridRW", culledDataBuf);
            cmd.DispatchCompute(cs, injectKernel, tileCountX, tileCountY, 1);

            Graphics.ExecuteCommandBuffer(cmd);

            numCulledGrid = new uint2[clusterCount];
            culledDataGrid = new uint[maxDataEntries];
            numCulledBuf.GetData(numCulledGrid);
            culledDataBuf.GetData(culledDataGrid);
        }
    }
}
