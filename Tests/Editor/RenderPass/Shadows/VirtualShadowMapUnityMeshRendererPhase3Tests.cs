using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Tests.Editor.RenderPass.Shadows
{
    public sealed class VirtualShadowMapUnityMeshRendererPhase3Tests
    {
        private const string ResolveShaderPath = "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute";
        private const uint PageAllocatedBit = 1u << 1;
        private const uint PageDirtyBit = 1u << 2;
        private const uint PageCachedBit = 1u << 3;

        [Test]
        public void ABI_VSMUnityRigidStructs_MatchHLSLLayout()
        {
            Assert.That(Marshal.SizeOf<VSMUnityRigidInstanceData>(), Is.EqualTo(VSMUnityRigidInstanceData.Stride));
            Assert.That(VSMUnityRigidInstanceData.Stride, Is.EqualTo(112));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidInstanceData>(nameof(VSMUnityRigidInstanceData.ObjectToWorld)), Is.EqualTo(0));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidInstanceData>(nameof(VSMUnityRigidInstanceData.LocalBoundsCenterAndLayer)), Is.EqualTo(64));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidInstanceData>(nameof(VSMUnityRigidInstanceData.LocalBoundsExtentAndBatch)), Is.EqualTo(80));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidInstanceData>(nameof(VSMUnityRigidInstanceData.WorldSphere)), Is.EqualTo(96));

            Assert.That(Marshal.SizeOf<VSMUnityRigidBatchMeshInfo>(), Is.EqualTo(VSMUnityRigidBatchMeshInfo.Stride));
            Assert.That(VSMUnityRigidBatchMeshInfo.Stride, Is.EqualTo(16));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidBatchMeshInfo>(nameof(VSMUnityRigidBatchMeshInfo.IndexCountPerInstance)), Is.EqualTo(0));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidBatchMeshInfo>(nameof(VSMUnityRigidBatchMeshInfo.StartIndexLocation)), Is.EqualTo(4));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidBatchMeshInfo>(nameof(VSMUnityRigidBatchMeshInfo.BaseVertexLocation)), Is.EqualTo(8));
            Assert.That((int)Marshal.OffsetOf<VSMUnityRigidBatchMeshInfo>(nameof(VSMUnityRigidBatchMeshInfo.Reserved)), Is.EqualTo(12));
        }

        [Test]
        public void CPU_RigidOpaqueBatching_SeparatesFallbackAndZeroGC()
        {
            Shader unlitShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/Shaders/Material/Unlit/Unlit.shader");
            if (unlitShader == null)
                unlitShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/VividRP/Shaders/Material/Unlit/Unlit.shader");
            Assert.That(unlitShader, Is.Not.Null);

            Material opaqueMat = new Material(unlitShader);
            Material alphaTestMat = new Material(unlitShader);
            alphaTestMat.EnableKeyword("_ALPHATEST_ON");

            GameObject cubeA = GameObject.CreatePrimitive(PrimitiveType.Cube);
            GameObject cubeB = GameObject.CreatePrimitive(PrimitiveType.Cube);
            GameObject cubeMirrored = GameObject.CreatePrimitive(PrimitiveType.Cube);
            GameObject cubeAlphaTest = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cubeA.name = "_UnitTest_Phase3_OpaqueA";
            cubeB.name = "_UnitTest_Phase3_OpaqueB";
            cubeMirrored.name = "_UnitTest_Phase3_Mirrored";
            cubeAlphaTest.name = "_UnitTest_Phase3_AlphaTest";

            cubeA.transform.position = new Vector3(0f, 0f, 3f);
            cubeB.transform.position = new Vector3(2f, 0f, 3f);
            cubeMirrored.transform.position = new Vector3(4f, 0f, 3f);
            cubeMirrored.transform.localScale = new Vector3(-1f, 1f, 1f);
            cubeAlphaTest.transform.position = new Vector3(6f, 0f, 3f);

            var mrA = cubeA.GetComponent<MeshRenderer>();
            var mrB = cubeB.GetComponent<MeshRenderer>();
            var mrMirrored = cubeMirrored.GetComponent<MeshRenderer>();
            var mrAlpha = cubeAlphaTest.GetComponent<MeshRenderer>();
            mrA.sharedMaterial = opaqueMat;
            mrB.sharedMaterial = opaqueMat;
            mrMirrored.sharedMaterial = opaqueMat;
            mrAlpha.sharedMaterial = alphaTestMat;
            mrA.shadowCastingMode = ShadowCastingMode.On;
            mrB.shadowCastingMode = ShadowCastingMode.On;
            mrMirrored.shadowCastingMode = ShadowCastingMode.On;
            mrAlpha.shadowCastingMode = ShadowCastingMode.On;

            using var scene = new VirtualShadowMapUnityCasterScene();
            try
            {
                scene.BeginFrameUpdate();

                // Verify direct classification semantics.
                var entryA = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry
                {
                    Renderer = mrA,
                    Material = opaqueMat,
                    SubmeshIndex = 0,
                    ShadowCasterPassIndex = 0,
                    Layer = cubeA.layer,
                };
                var entryMirrored = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry
                {
                    Renderer = mrMirrored,
                    Material = opaqueMat,
                    SubmeshIndex = 0,
                    ShadowCasterPassIndex = 0,
                    Layer = cubeMirrored.layer,
                };
                var entryAlpha = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry
                {
                    Renderer = mrAlpha,
                    Material = alphaTestMat,
                    SubmeshIndex = 0,
                    ShadowCasterPassIndex = 0,
                    Layer = cubeAlphaTest.layer,
                };

                Assert.That(VirtualShadowMapUnityCasterScene.TryClassifyRigidOpaqueIndirect(in entryA, true, out Mesh meshA, out int cullA), Is.True);
                Assert.That(meshA, Is.Not.Null);
                Assert.That(cullA, Is.EqualTo(2), "Standard opaque cube must use Cull Back (2).");

                Assert.That(VirtualShadowMapUnityCasterScene.TryClassifyRigidOpaqueIndirect(in entryMirrored, true, out _, out int cullMirrored), Is.True);
                Assert.That(cullMirrored, Is.EqualTo(1), "Negative-scale mirrored cube must flip to Cull Front (1).");

                Assert.That(VirtualShadowMapUnityCasterScene.TryClassifyRigidOpaqueIndirect(in entryAlpha, true, out _, out _), Is.False,
                    "_ALPHATEST_ON material must remain on DrawRenderer fallback path.");

                Assert.That(scene.StaticIndirectLayer.InstanceCount, Is.GreaterThanOrEqualTo(3));
                Assert.That(scene.StaticFallbackEntryCount, Is.GreaterThanOrEqualTo(1));

                // Move cubeA -> transitions to DynamicIndirectLayer; verify steady 0B GC in both moving & settled states.
                ulong idA = EntityId.ToULong(mrA.GetEntityId());
                cubeA.transform.position += new Vector3(0.5f, 0f, 0f);
                scene.NotifyTransformMovedForTests(idA);
                scene.BeginFrameUpdate();
                Assert.That(scene.DynamicIndirectLayer.InstanceCount, Is.GreaterThanOrEqualTo(1));

                // Steady moving frame (in-place transform refresh, no re-batching) + settled steady state.
                uint revBefore = scene.DynamicIndirectLayer.Revision;
                cubeA.transform.position += new Vector3(0.5f, 0f, 0f);
                scene.NotifyTransformMovedForTests(idA);
                scene.BeginFrameUpdate();
                Assert.That(scene.DynamicIndirectLayer.Revision, Is.EqualTo(revBefore + 1u),
                    "Moving dynamic rigid caster must update transforms in-place and bump revision.");

                // Settle back to static and warm up the steady measurement helper before sampling.
                for (int i = 0; i < VirtualShadowMapUnityCasterScene.StationarySettleFrames + 4; i++)
                    scene.BeginFrameUpdate();

                _ = MeasureSteadySceneAllocations(scene, 16);
                long allocatedBytes = MeasureSteadySceneAllocations(scene, 128);
                Assert.That(allocatedBytes, Is.Zero,
                    "Steady-state Phase 3 UnityCasterScene must allocate 0 managed bytes.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cubeA);
                UnityEngine.Object.DestroyImmediate(cubeB);
                UnityEngine.Object.DestroyImmediate(cubeMirrored);
                UnityEngine.Object.DestroyImmediate(cubeAlphaTest);
                UnityEngine.Object.DestroyImmediate(opaqueMat);
                UnityEngine.Object.DestroyImmediate(alphaTestMat);
            }
        }

        private static long MeasureSteadySceneAllocations(VirtualShadowMapUnityCasterScene scene, int iterations)
        {
            long beforeBytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iterations; i++)
                scene.BeginFrameUpdate();
            return GC.GetAllocatedBytesForCurrentThread() - beforeBytes;
        }

        [Test]
        public void GPU_VSMUnityRigidIndirect_CullsCleanAndNonOverlappingPages()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders not supported.");

            ComputeShader cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ResolveShaderPath);
            if (cs == null)
                cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/VividRP/Shaders/Core/Private/ScreenSpaceShadow.compute");
            Assert.That(cs, Is.Not.Null);

            var kernels = VirtualShadowMapUnityRigidIndirectRenderer.FindKernels(cs);
            Assert.That(kernels.IsValid, Is.True, "All 4 Phase 3 UnityRigid compute kernels must exist.");

            Shader casterShader = Shader.Find(VirtualShadowMapUnityRigidIndirectRenderer.ShaderName);
            Assert.That(casterShader, Is.Not.Null, "UnityRigidPageCaster shader must be loadable via Shader.Find.");

            // Build a single Local Spot VSM projection at origin looking along +Z, 8x8 pages (1024x1024 Mip 0).
            const int pagesPerAxis = 8;
            const int pageSize = 128;
            const int totalPages = pagesPerAxis * pagesPerAxis;
            const int totalHierarchyNodes = 128;

            Matrix4x4 view = Matrix4x4.LookAt(Vector3.zero, Vector3.forward, Vector3.up).inverse;
            view.m20 = -view.m20; view.m21 = -view.m21; view.m22 = -view.m22; view.m23 = -view.m23;
            Matrix4x4 projMat = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60f, 1f, 0.2f, 20f), true);
            Matrix4x4 worldToClip = projMat * view;

            Matrix4x4 clipToShadow = Matrix4x4.identity;
            clipToShadow.m00 = 0.5f; clipToShadow.m03 = 0.5f;
            clipToShadow.m11 = SystemInfo.graphicsUVStartsAtTop ? -0.5f : 0.5f;
            clipToShadow.m13 = 0.5f;
            Matrix4x4 worldToShadow = clipToShadow * worldToClip;

            var proj = new VirtualShadowMapProjection
            {
                WorldToClip = worldToClip,
                WorldToShadow = worldToShadow,
                SelectionSphere = new Vector4(0f, 0f, 0f, 20f),
                Parameters = new Vector4(0.05f, 0.0f, 0.0f, 0.2f),
                LightDirectionAndSpot = new Vector4(0f, 0f, 1f, Mathf.Cos(30f * Mathf.Deg2Rad)),
                Addressing = new uint4(0u, 0u, pagesPerAxis, 1u),
                Meta = new uint4((uint)VividVSMLightType.Spot, 0u, 0u, 0u),
                Extended = new uint4(0u, 0u, 0u, 0u),
            };

            // Center of Spot frustum at z = 5 -> maps to UV (0.5, 0.5) -> page (4, 4).
            uint centerPageIdx = 4u * pagesPerAxis + 4u;

            // Batch 0: 2 small cubes at z=5 (inside frustum, overlapping dirty page (4,4)).
            // Batch 1: 1 small cube at (30, 0, 5) (outside light range & frustum).
            var instances = new VSMUnityRigidInstanceData[3];
            instances[0] = MakeRigidInstance(new Vector3(0.05f, 0.05f, 5.0f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 0u);
            instances[1] = MakeRigidInstance(new Vector3(0.10f, 0.10f, 5.5f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 0u);
            instances[2] = MakeRigidInstance(new Vector3(30.0f, 0.0f, 5.0f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 1u);

            var batchInfos = new VSMUnityRigidBatchMeshInfo[]
            {
                new() { IndexCountPerInstance = 36u, StartIndexLocation = 0u, BaseVertexLocation = 0 },
                new() { IndexCountPerInstance = 36u, StartIndexLocation = 0u, BaseVertexLocation = 0 },
            };

            uint[] pageTableData = new uint[totalPages];
            uint4[] pageMetaData = new uint4[totalPages];
            pageTableData[centerPageIdx] = 0xC0000000u; // VIVID_VSM_PAGE_TABLE_VALID | VIVID_VSM_PAGE_TABLE_RENDER, physical page (0,0)
            pageMetaData[centerPageIdx] = new uint4(PageAllocatedBit | PageDirtyBit, 1u, 1u, 0u);

            uint4[] uncachedBounds = new uint4[2];
            uncachedBounds[0] = new uint4(4u, 4u, 4u, 4u); // Static dirty rect = page (4,4)
            uncachedBounds[1] = new uint4(0xFFFFu, 0xFFFFu, 0u, 0u); // Dynamic empty

            uint3[] hierarchy = new uint3[totalHierarchyNodes];
            for (int i = 0; i < totalHierarchyNodes; i++)
                hierarchy[i] = new uint3(PageAllocatedBit | PageDirtyBit, 0xFFFFFFFFu, 0xFFFFFFFFu);

            using var projBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VirtualShadowMapProjection.Stride);
            using var instBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, VSMUnityRigidInstanceData.Stride);
            using var batchInfoBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, VSMUnityRigidBatchMeshInfo.Stride);
            using var pageTableBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalPages, sizeof(uint));
            using var pageMetaBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalPages, sizeof(uint) * 4);
            using var receiverMasksBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalPages, sizeof(uint) * 2);
            using var boundsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(uint) * 4);
            using var hierarchyBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalHierarchyNodes, sizeof(uint) * 3);
            using var activeViewsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 16, VividVSMActiveView.Stride);
            using var cullArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 4, sizeof(uint));
            using var emitArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 4, sizeof(uint));
            using var batchCountsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, sizeof(uint));
            using var batchOffsetsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, sizeof(uint) * 2);
            using var indirectArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 10, sizeof(uint));
            using var jobsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 32, sizeof(uint) * 2);
            using var pageReqBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 32, sizeof(uint) * 4);

            projBuf.SetData(new[] { proj });
            instBuf.SetData(instances);
            batchInfoBuf.SetData(batchInfos);
            pageTableBuf.SetData(pageTableData);
            pageMetaBuf.SetData(pageMetaData);
            receiverMasksBuf.SetData(new uint2[totalPages]);
            boundsBuf.SetData(uncachedBounds);
            hierarchyBuf.SetData(hierarchy);

            void RunPipeline()
            {
                var cmd = new CommandBuffer { name = "Test_Phase3_RigidIndirect" };
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidIsLocal", 1);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidCombinedLayers", 0);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidInstanceCount", 3);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidBatchCount", 2);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidMaxJobs", 32);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidMaxPageRequests", 32);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidCameraCullingMask", ~0);
                cmd.SetComputeIntParam(cs, "_VSMPrototypeCasterLayer", 0);
                cmd.SetComputeIntParam(cs, "_VSMPrototypePageSize", pageSize);
                cmd.SetComputeIntParam(cs, "_VSMPrototypePagesPerAxis", pagesPerAxis);
                cmd.SetComputeIntParam(cs, "_VSMPrototypePageTableEntryCount", totalPages);
                cmd.SetComputeIntParam(cs, "_VSMRasterWindowPages", 4);
                cmd.SetComputeIntParam(cs, "_VSMProjectionCount", 1);
                cmd.SetComputeIntParam(cs, "_VSMCompactStartVSMId", 0);
                cmd.SetComputeIntParam(cs, "_VSMUnifiedMaxActiveViews", 16);
                cmd.SetComputeIntParam(cs, "_VSMUnifiedTotalHierarchyNodes", totalHierarchyNodes);
                cmd.SetComputeIntParam(cs, "_VSMUnifiedTotalBoundRects", 1);
                cmd.SetComputeIntParam(cs, "_VSMReceiverMaskEnabled", 0);
                cmd.SetComputeIntParam(cs, "_VSMPageCullHierarchyEnabled", 1);

                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMProjections", projBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUncachedPageRectBounds", boundsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidActiveViewsRW", activeViewsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidCullDispatchArgsRW", cullArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidBatchWindowCountsRW", batchCountsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidIndirectArgsRW", indirectArgsBuf);
                cmd.DispatchCompute(cs, kernels.Prepare, 1, 1, 1);

                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidInstances", instBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMProjections", projBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidActiveViews", activeViewsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUncachedPageRectBounds", boundsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPageCullHierarchy", hierarchyBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPrototypePageTable", pageTableBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPrototypePageMetadata", pageMetaBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPageReceiverMasks", receiverMasksBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidBatchWindowCountsRW", batchCountsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidJobsRW", jobsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.DispatchCompute(cs, kernels.CullAndCount, cullArgsBuf, 0);

                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidBatchWindowCounts", batchCountsBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidBatchOffsetsRW", batchOffsetsBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidIndirectArgsRW", indirectArgsBuf);
                cmd.DispatchCompute(cs, kernels.PrefixSumArgs, 1, 1, 1);

                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidInstances", instBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMProjections", projBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidActiveViews", activeViewsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidJobs", jobsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidBatchOffsets", batchOffsetsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUncachedPageRectBounds", boundsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPageCullHierarchy", hierarchyBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPrototypePageTable", pageTableBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPrototypePageMetadata", pageMetaBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPageReceiverMasks", receiverMasksBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidIndirectArgsRW", indirectArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidPageRequestsRW", pageReqBuf);
                cmd.DispatchCompute(cs, kernels.EmitWindows, emitArgsBuf, 0);

                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Release();
            }

            // 1. Dirty overlapping page: Batch 0 emits 2 windows, Batch 1 (outside frustum) emits 0.
            RunPipeline();
            uint[] argsOut = new uint[10];
            indirectArgsBuf.GetData(argsOut);
            Assert.That(argsOut[0], Is.EqualTo(36u), "Batch 0 IndexCount must match mesh info.");
            Assert.That(argsOut[1], Is.EqualTo(2u), "Batch 0 overlapping dirty page must emit 2 windows.");
            Assert.That(argsOut[4], Is.EqualTo(0u), "StartInstanceLocation must remain 0 for cross-API SV_InstanceID.");
            Assert.That(argsOut[6], Is.EqualTo(0u), "Batch 1 outside frustum must emit 0 windows.");

            uint4[] reqOut = new uint4[4];
            pageReqBuf.GetData(reqOut);
            for (int r = 0; r < 2; r++)
            {
                Assert.That(reqOut[r].y, Is.EqualTo(centerPageIdx), "Emitted window originPage must match dirty center page.");
                uint decodedVsmId = reqOut[r].z & 0xFFFFu;
                uint decodedMipPages = (reqOut[r].z >> 16) & 0xFFu;
                Assert.That(decodedVsmId, Is.EqualTo(0u));
                Assert.That(decodedMipPages, Is.EqualTo((uint)pagesPerAxis));
            }

            // 2. Clean cached page (empty UncachedPageRectBounds): ALL batches emit 0 windows!
            uncachedBounds[0] = new uint4(0xFFFFu, 0xFFFFu, 0u, 0u);
            boundsBuf.SetData(uncachedBounds);
            pageMetaData[centerPageIdx] = new uint4(PageAllocatedBit | PageCachedBit, 1u, 1u, 0u);
            pageMetaBuf.SetData(pageMetaData);

            RunPipeline();
            indirectArgsBuf.GetData(argsOut);
            Assert.That(argsOut[1], Is.EqualTo(0u), "Clean cached page must emit 0 indirect windows for Batch 0.");
            Assert.That(argsOut[6], Is.EqualTo(0u), "Clean cached page must emit 0 indirect windows for Batch 1.");
        }

        [Test]
        public void GPU_VSMUnityRigidIndirect_CombinedLayers_RespectsIndependentDirtyAndReceiverMask()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders not supported.");

            ComputeShader cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(ResolveShaderPath);
            if (cs == null)
                cs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/VividRP/Shaders/Core/Private/ScreenSpaceShadow.compute");
            Assert.That(cs, Is.Not.Null);

            var kernels = VirtualShadowMapUnityRigidIndirectRenderer.FindKernels(cs);
            Assert.That(kernels.IsValid, Is.True);

            const int pagesPerAxis = 8;
            const int pageSize = 128;
            const int totalPages = pagesPerAxis * pagesPerAxis;
            const int totalHierarchyNodes = 128;
            const uint pageDynamicDirtyBit = 1u << 15;

            Matrix4x4 view = Matrix4x4.LookAt(Vector3.zero, Vector3.forward, Vector3.up).inverse;
            view.m20 = -view.m20; view.m21 = -view.m21; view.m22 = -view.m22; view.m23 = -view.m23;
            Matrix4x4 projMat = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60f, 1f, 0.2f, 20f), true);
            Matrix4x4 worldToClip = projMat * view;

            Matrix4x4 clipToShadow = Matrix4x4.identity;
            clipToShadow.m00 = 0.5f; clipToShadow.m03 = 0.5f;
            clipToShadow.m11 = SystemInfo.graphicsUVStartsAtTop ? -0.5f : 0.5f;
            clipToShadow.m13 = 0.5f;
            Matrix4x4 worldToShadow = clipToShadow * worldToClip;

            var proj = new VirtualShadowMapProjection
            {
                WorldToClip = worldToClip,
                WorldToShadow = worldToShadow,
                SelectionSphere = new Vector4(0f, 0f, 0f, 20f),
                Parameters = new Vector4(0.05f, 0.0f, 0.0f, 0.2f),
                LightDirectionAndSpot = new Vector4(0f, 0f, 1f, Mathf.Cos(30f * Mathf.Deg2Rad)),
                Addressing = new uint4(0u, 0u, pagesPerAxis, 1u),
                Meta = new uint4((uint)VividVSMLightType.Spot, 0u, 0u, 0u),
                Extended = new uint4(0u, 0u, 0u, 0u),
            };

            uint centerPageIdx = 4u * pagesPerAxis + 4u;

            // Combined layout: Static instances [0..1] (local batch 0 -> global batch 0),
            //                  Dynamic instances [2..3] (local batch 0 -> global batch 1).
            var instances = new VSMUnityRigidInstanceData[4];
            instances[0] = MakeRigidInstance(new Vector3(0.05f, 0.05f, 5.0f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 0u);
            instances[1] = MakeRigidInstance(new Vector3(0.10f, 0.10f, 5.5f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 0u);
            instances[2] = MakeRigidInstance(new Vector3(0.05f, 0.05f, 5.0f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 0u);
            instances[3] = MakeRigidInstance(new Vector3(0.10f, 0.10f, 5.5f), new Vector3(0.2f, 0.2f, 0.2f), batchIndex: 0u);

            var batchInfos = new VSMUnityRigidBatchMeshInfo[]
            {
                new() { IndexCountPerInstance = 36u, StartIndexLocation = 0u, BaseVertexLocation = 0 },
                new() { IndexCountPerInstance = 24u, StartIndexLocation = 0u, BaseVertexLocation = 0 },
            };

            uint[] pageTableData = new uint[totalPages];
            uint4[] pageMetaData = new uint4[totalPages];
            pageTableData[centerPageIdx] = 0xC0000000u;
            pageMetaData[centerPageIdx] = new uint4(PageAllocatedBit | PageDirtyBit | pageDynamicDirtyBit, 1u, 1u, 0u);

            uint4[] uncachedBounds = new uint4[2];
            uncachedBounds[0] = new uint4(4u, 4u, 4u, 4u); // Static dirty
            uncachedBounds[1] = new uint4(4u, 4u, 4u, 4u); // Dynamic dirty

            uint3[] hierarchy = new uint3[totalHierarchyNodes];
            for (int i = 0; i < totalHierarchyNodes; i++)
                hierarchy[i] = new uint3(PageAllocatedBit | PageDirtyBit | pageDynamicDirtyBit, 0xFFFFFFFFu, 0xFFFFFFFFu);

            uint2[] receiverMasks = new uint2[totalPages];

            using var projBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VirtualShadowMapProjection.Stride);
            using var instBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, VSMUnityRigidInstanceData.Stride);
            using var batchInfoBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, VSMUnityRigidBatchMeshInfo.Stride);
            using var pageTableBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalPages, sizeof(uint));
            using var pageMetaBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalPages, sizeof(uint) * 4);
            using var receiverMasksBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalPages, sizeof(uint) * 2);
            using var boundsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(uint) * 4);
            using var hierarchyBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalHierarchyNodes, sizeof(uint) * 3);
            using var activeViewsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 16, VividVSMActiveView.Stride);
            using var cullArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 4, sizeof(uint));
            using var emitArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 4, sizeof(uint));
            using var batchCountsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, sizeof(uint));
            using var batchOffsetsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, sizeof(uint) * 2);
            using var indirectArgsBuf = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 10, sizeof(uint));
            using var jobsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 32, sizeof(uint) * 2);
            using var pageReqBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 32, sizeof(uint) * 4);

            projBuf.SetData(new[] { proj });
            instBuf.SetData(instances);
            batchInfoBuf.SetData(batchInfos);
            pageTableBuf.SetData(pageTableData);
            pageMetaBuf.SetData(pageMetaData);
            boundsBuf.SetData(uncachedBounds);
            hierarchyBuf.SetData(hierarchy);

            void RunCombined(int layerMask)
            {
                var cmd = new CommandBuffer { name = "Test_Phase3_CombinedRigidIndirect" };
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidIsLocal", 1);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidCombinedLayers", 1);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidLayerMask", layerMask);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidStaticInstanceCount", 2);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidStaticBatchCount", 1);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidInstanceCount", 4);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidBatchCount", 2);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidMaxJobs", 32);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidMaxPageRequests", 32);
                cmd.SetComputeIntParam(cs, "_VSMUnityRigidCameraCullingMask", ~0);
                cmd.SetComputeIntParam(cs, "_VSMPrototypeCasterLayer", 0);
                cmd.SetComputeIntParam(cs, "_VSMPrototypePageSize", pageSize);
                cmd.SetComputeIntParam(cs, "_VSMPrototypePagesPerAxis", pagesPerAxis);
                cmd.SetComputeIntParam(cs, "_VSMPrototypePageTableEntryCount", totalPages);
                cmd.SetComputeIntParam(cs, "_VSMRasterWindowPages", 4);
                cmd.SetComputeIntParam(cs, "_VSMProjectionCount", 1);
                cmd.SetComputeIntParam(cs, "_VSMCompactStartVSMId", 0);
                cmd.SetComputeIntParam(cs, "_VSMUnifiedMaxActiveViews", 16);
                cmd.SetComputeIntParam(cs, "_VSMUnifiedTotalHierarchyNodes", totalHierarchyNodes);
                cmd.SetComputeIntParam(cs, "_VSMUnifiedTotalBoundRects", 1);
                cmd.SetComputeIntParam(cs, "_VSMReceiverMaskEnabled", 1);
                cmd.SetComputeIntParam(cs, "_VSMPageCullHierarchyEnabled", 1);

                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMProjections", projBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUncachedPageRectBounds", boundsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidActiveViewsRW", activeViewsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidCullDispatchArgsRW", cullArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidBatchWindowCountsRW", batchCountsBuf);
                cmd.SetComputeBufferParam(cs, kernels.Prepare, "_VSMUnityRigidIndirectArgsRW", indirectArgsBuf);
                cmd.DispatchCompute(cs, kernels.Prepare, 1, 1, 1);

                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidInstances", instBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMProjections", projBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidActiveViews", activeViewsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUncachedPageRectBounds", boundsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPageCullHierarchy", hierarchyBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPrototypePageTable", pageTableBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPrototypePageMetadata", pageMetaBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMPageReceiverMasks", receiverMasksBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidBatchWindowCountsRW", batchCountsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidJobsRW", jobsBuf);
                cmd.SetComputeBufferParam(cs, kernels.CullAndCount, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.DispatchCompute(cs, kernels.CullAndCount, cullArgsBuf, 0);

                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidBatchWindowCounts", batchCountsBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidBatchOffsetsRW", batchOffsetsBuf);
                cmd.SetComputeBufferParam(cs, kernels.PrefixSumArgs, "_VSMUnityRigidIndirectArgsRW", indirectArgsBuf);
                cmd.DispatchCompute(cs, kernels.PrefixSumArgs, 1, 1, 1);

                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidInstances", instBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidBatchMeshInfos", batchInfoBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMProjections", projBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidActiveViews", activeViewsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidJobs", jobsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidBatchOffsets", batchOffsetsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUncachedPageRectBounds", boundsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPageCullHierarchy", hierarchyBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPrototypePageTable", pageTableBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPrototypePageMetadata", pageMetaBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMPageReceiverMasks", receiverMasksBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidEmitDispatchArgsRW", emitArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidIndirectArgsRW", indirectArgsBuf);
                cmd.SetComputeBufferParam(cs, kernels.EmitWindows, "_VSMUnityRigidPageRequestsRW", pageReqBuf);
                cmd.DispatchCompute(cs, kernels.EmitWindows, emitArgsBuf, 0);

                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Release();
            }

            uint[] argsOut = new uint[10];
            uint[] cullArgsOut = new uint[4];
            uint2[] offsetsOut = new uint2[4];
            uint4[] reqOut = new uint4[8];

            // 1. Both layers dirty, ReceiverMask == 0: Static bypasses ReceiverMask (2 windows), Dynamic is culled (0 windows).
            receiverMasks[centerPageIdx] = uint2.zero;
            receiverMasksBuf.SetData(receiverMasks);
            RunCombined(layerMask: 3);
            indirectArgsBuf.GetData(argsOut);
            Assert.That(argsOut[0], Is.EqualTo(36u));
            Assert.That(argsOut[1], Is.EqualTo(2u), "Static layer must bypass empty ReceiverMask.");
            Assert.That(argsOut[5], Is.EqualTo(24u));
            Assert.That(argsOut[6], Is.EqualTo(0u), "Dynamic layer must be culled when ReceiverMask is empty.");

            // 2. Both layers dirty, ReceiverMask covers page: Static gets [0..2) with inst 0/1, Dynamic gets [2..4) with inst 2/3.
            receiverMasks[centerPageIdx] = new uint2(0xFFFFFFFFu, 0xFFFFFFFFu);
            receiverMasksBuf.SetData(receiverMasks);
            RunCombined(layerMask: 3);
            indirectArgsBuf.GetData(argsOut);
            batchOffsetsBuf.GetData(offsetsOut);
            pageReqBuf.GetData(reqOut);
            Assert.That(argsOut[1], Is.EqualTo(2u));
            Assert.That(argsOut[6], Is.EqualTo(2u));
            Assert.That(offsetsOut[0], Is.EqualTo(new uint2(0u, 2u)));
            Assert.That(offsetsOut[1], Is.EqualTo(new uint2(2u, 2u)));
            Assert.That(reqOut[0].x < 2u && reqOut[1].x < 2u, Is.True, "Static requests must index static instances [0..1].");
            Assert.That(reqOut[2].x >= 2u && reqOut[3].x >= 2u, Is.True, "Dynamic requests must index dynamic instances [2..3].");

            // 3. Static clean (cache hit), Dynamic dirty: only 1 active view compacted (Dynamic), Static emits 0, Dynamic emits 2.
            uncachedBounds[0] = new uint4(0xFFFFu, 0xFFFFu, 0u, 0u);
            boundsBuf.SetData(uncachedBounds);
            pageMetaData[centerPageIdx] = new uint4(PageAllocatedBit | PageCachedBit | pageDynamicDirtyBit, 1u, 1u, 0u);
            pageMetaBuf.SetData(pageMetaData);
            RunCombined(layerMask: 3);
            cullArgsBuf.GetData(cullArgsOut);
            indirectArgsBuf.GetData(argsOut);
            Assert.That(cullArgsOut[1], Is.EqualTo(1u), "Static cache hit must compact 0 Static active views.");
            Assert.That(argsOut[1], Is.EqualTo(0u), "Clean Static layer must emit 0 windows.");
            Assert.That(argsOut[6], Is.EqualTo(2u), "Dirty Dynamic layer must still emit 2 windows.");

            // 4. Static dirty again, but layerMask = 2 (Dynamic only): Static is gated off cleanly.
            uncachedBounds[0] = new uint4(4u, 4u, 4u, 4u);
            boundsBuf.SetData(uncachedBounds);
            pageMetaData[centerPageIdx] = new uint4(PageAllocatedBit | PageDirtyBit | pageDynamicDirtyBit, 1u, 1u, 0u);
            pageMetaBuf.SetData(pageMetaData);
            RunCombined(layerMask: 2);
            cullArgsBuf.GetData(cullArgsOut);
            indirectArgsBuf.GetData(argsOut);
            Assert.That(cullArgsOut[1], Is.EqualTo(1u), "Dynamic-only layerMask must compact only Dynamic active view.");
            Assert.That(argsOut[1], Is.EqualTo(0u), "Dynamic-only layerMask must emit 0 Static windows.");
            Assert.That(argsOut[6], Is.EqualTo(2u), "Dynamic-only layerMask must emit 2 Dynamic windows.");
        }

        private static VSMUnityRigidInstanceData MakeRigidInstance(Vector3 position, Vector3 halfExtents, uint batchIndex)
        {
            Matrix4x4 trs = Matrix4x4.TRS(position, Quaternion.identity, Vector3.one);
            return new VSMUnityRigidInstanceData
            {
                ObjectToWorld = trs,
                LocalBoundsCenterAndLayer = new Vector4(0f, 0f, 0f, math.asfloat(1u)),
                LocalBoundsExtentAndBatch = new Vector4(halfExtents.x, halfExtents.y, halfExtents.z, math.asfloat(batchIndex)),
                WorldSphere = new Vector4(position.x, position.y, position.z, halfExtents.magnitude),
            };
        }

        [Test]
        public void CPU_CustomSlabIndirect_TerrainChunks_AndPrimitiveSceneControlPlane()
        {
            // 1. Custom Slab PageCaster classification + SRP Batcher compatibility + WPO padding in BatchMeshInfo.Reserved (ABI preserved).
            Shader foliageShader = Shader.Find("VividRP/Material/Foliage/FoliageSlab");
            Assert.That(foliageShader, Is.Not.Null, "FoliageSlab shader must be loadable.");
            var getSrpCode = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityCode",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            var getSrpReason = typeof(ShaderUtil).GetMethod("GetSRPBatcherCompatibilityIssueReason",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (getSrpCode != null)
            {
                int foliageSrpCode = (int)getSrpCode.Invoke(null, new object[] { foliageShader, 0 });
                string reason = getSrpReason != null
                    ? (string)getSrpReason.Invoke(null, new object[] { foliageShader, 0, foliageSrpCode })
                    : foliageSrpCode.ToString();
                // 0 = Compatible, 1 = Not initialized yet (headless test before first draw); >= 2 = real SRP Batcher break.
                Assert.That(foliageSrpCode == 0 || foliageSrpCode == 1, Is.True,
                    $"FoliageSlab lost SRP Batcher compatibility (code={foliageSrpCode}, reason='{reason}').");
            }
            Material foliageMat = new Material(foliageShader);
            GameObject foliageGo = GameObject.CreatePrimitive(PrimitiveType.Quad);
            foliageGo.name = "_UnitTest_Phase3_FoliageSlab";
            var mr = foliageGo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = foliageMat;
            var mf = foliageGo.GetComponent<MeshFilter>();

            int pageCasterPass = VirtualShadowMapUnityCasterCompatibility.FindCompatiblePageCasterPassIndex(foliageMat);
            Assert.That(pageCasterPass, Is.GreaterThanOrEqualTo(0),
                "FoliageSlab must expose a compatible VividVSMUnityPageCaster pass.");

            var entry = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry
            {
                Renderer = mr,
                Material = foliageMat,
                SharedMesh = mf.sharedMesh,
                SubmeshIndex = 0,
                ShadowCasterPassIndex = VirtualShadowMapUnityCasterCompatibility.FindCompatibleShadowCasterPassIndex(foliageMat),
                PageCasterPassIndex = pageCasterPass,
                Layer = foliageGo.layer,
                WpoPadding = 0.25f,
                SupportsInstancing = true,
                MaterialDoubleSided = true,
            };

            Assert.That(VirtualShadowMapUnityCasterScene.TryClassifyCustomMaterialIndirect(
                in entry, out Mesh outMesh, out int outCull, out Material outMat, out int outPass), Is.True);
            Assert.That(outMesh, Is.SameAs(mf.sharedMesh));
            Assert.That(outCull, Is.EqualTo(0));
            Assert.That(outMat, Is.SameAs(foliageMat));
            Assert.That(outPass, Is.EqualTo(pageCasterPass));

            // MaterialPropertyBlock override must stay on DrawRenderer fallback path.
            var mpb = new MaterialPropertyBlock();
            mpb.SetFloat("_Cutoff", 0.3f);
            mr.SetPropertyBlock(mpb);
            Assert.That(VirtualShadowMapUnityCasterScene.TryClassifyCustomMaterialIndirect(
                in entry, out _, out _, out _, out _), Is.False,
                "Renderer with MaterialPropertyBlock must remain on fallback DrawRenderer path.");
            mr.SetPropertyBlock(null);

            using var layer = new VSMUnityRigidIndirectLayerData();
            layer.AddInstance(mr, outMesh, 0, outCull, foliageGo.layer, outMat, outPass, entry.WpoPadding);
            Assert.That(layer.BatchCount, Is.EqualTo(1));
            Assert.That(layer.Batches[0].CustomMaterial, Is.SameAs(foliageMat));
            Assert.That(math.asfloat(layer.BatchMeshInfos[0].Reserved), Is.EqualTo(0.25f).Within(1e-6f));

            // 2. Terrain Heightmap Chunk indirect batching & TerrainPageCaster shader presence.
            Assert.That(Shader.Find(VirtualShadowMapUnityRigidIndirectRenderer.TerrainShaderName), Is.Not.Null,
                "TerrainPageCaster shader must be loadable.");
            TerrainData td = new TerrainData
            {
                heightmapResolution = 33,
                size = new Vector3(64f, 20f, 64f),
            };
            float[,] heights = new float[33, 33];
            for (int z = 0; z < 33; z++)
                for (int x = 0; x < 33; x++)
                    heights[z, x] = (x >= 16 && z >= 16) ? 0.8f : 0.1f;
            td.SetHeights(0, 0, heights);
            GameObject terrainGo = Terrain.CreateTerrainGameObject(td);
            terrainGo.name = "_UnitTest_Phase3_Terrain";
            Terrain terrain = terrainGo.GetComponent<Terrain>();

            // Build unit quad mesh for chunk test
            Mesh unitMesh = new Mesh();
            unitMesh.SetVertices(new[] { Vector3.zero, Vector3.right, Vector3.forward, new Vector3(1, 0, 1) });
            unitMesh.SetIndices(new[] { 0, 2, 3, 0, 3, 1 }, MeshTopology.Triangles, 0);
            unitMesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), Vector3.one);

            using var primScene = new VividRP.Runtime.PrimitiveScene.VividPrimitiveScene();
            try
            {
                int prevBatches = layer.BatchCount;
                int prevInsts = layer.InstanceCount;
                layer.AddTerrainChunks(terrain, unitMesh, 16);
                Assert.That(layer.BatchCount, Is.EqualTo(prevBatches + 1), "Terrain must emit 1 Indirect batch.");
                Assert.That(layer.InstanceCount - prevInsts, Is.EqualTo(4), "33x33 heightmap with 16-cell chunks must emit 2x2 = 4 chunks.");
                Assert.That(layer.Batches[prevBatches].TerrainRef, Is.SameAs(terrain));

                // 3. Unified VividPrimitiveScene external shadow invalidation table (0B GC in steady updates).
                Bounds b = new Bounds(new Vector3(5f, 2f, 5f), new Vector3(2f, 4f, 2f));
                primScene.UpsertExternalShadowInvalidationSource(9001ul, in b, 1u, isStatic: false, isDeformable: true, isUnbounded: false, active: true);
                Assert.That(primScene.ExternalShadowInvalidationTable.Count, Is.GreaterThanOrEqualTo(1));
                var src = primScene.ExternalShadowInvalidationTable[0];
                Assert.That(src.State.z & VirtualShadowMapInvalidationSource.Active, Is.Not.Zero);
                Assert.That(src.State.z & VirtualShadowMapInvalidationSource.Deformable, Is.Not.Zero);
                Assert.That(src.State.z & VirtualShadowMapInvalidationSource.Static, Is.Zero);

                for (int w = 0; w < 8; w++)
                    primScene.UpsertExternalShadowInvalidationSource(9001ul, in b, 1u, false, true, false, true);
                _ = GC.GetAllocatedBytesForCurrentThread();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int it = 0; it < 64; it++)
                    primScene.UpsertExternalShadowInvalidationSource(9001ul, in b, 1u, false, true, false, true);
                long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(alloc, Is.Zero, "Steady UpsertExternalShadowInvalidationSource must allocate 0 bytes.");

                primScene.RemoveExternalShadowInvalidationSource(9001ul);
                Assert.That(primScene.ExternalShadowInvalidationTable[0].State.z, Is.Zero);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(terrainGo);
                UnityEngine.Object.DestroyImmediate(td);
                UnityEngine.Object.DestroyImmediate(unitMesh);
                UnityEngine.Object.DestroyImmediate(foliageGo);
                UnityEngine.Object.DestroyImmediate(foliageMat);
            }
        }
    }
}
