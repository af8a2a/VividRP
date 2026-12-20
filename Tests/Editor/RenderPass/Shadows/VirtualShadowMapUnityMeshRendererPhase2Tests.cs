using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Tests.Editor.RenderPass.Shadows
{
    public sealed class VirtualShadowMapUnityMeshRendererPhase2Tests
    {
        private const string ResolveShaderPath = "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute";
        private const uint PageDirtyBit = 1u << 2;
        private const uint PageCachedBit = 1u << 3;
        private const uint PageDynamicDirtyBit = 1u << 15;

        [Test]
        public void CPU_UnityCasterScene_StaticDynamicTransitionsAndZeroGC()
        {
            Shader unlitShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/Shaders/Material/Unlit/Unlit.shader");
            if (unlitShader == null)
                unlitShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/VividRP/Shaders/Material/Unlit/Unlit.shader");
            Assert.That(unlitShader, Is.Not.Null);

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "_UnitTest_Phase2StaticDynamicCube";
            cube.transform.position = new Vector3(1.5f, 2.0f, 3.0f);
            Material mat = new Material(unlitShader);
            var mr = cube.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.On;
            ulong cubeEntityId = EntityId.ToULong(mr.GetEntityId());

            using var scene = new VirtualShadowMapUnityCasterScene();
            try
            {
                // Initial sync: rigid conservative MeshRenderer starts on Static layer and emits initial static invalidation.
                scene.BeginFrameUpdate();
                int baseStatic = scene.StaticEntryCount;
                int baseDynamic = scene.DynamicEntryCount;
                Assert.That(baseStatic, Is.GreaterThanOrEqualTo(1), "Stationary rigid MeshRenderer must enter Static layer.");
                Assert.That(scene.StaticInvalidationCount, Is.GreaterThanOrEqualTo(1), "Initial registration must emit static invalidation.");

                // Steady frame: no movement -> 0 invalidations.
                scene.BeginFrameUpdate();
                Assert.That(scene.StaticInvalidationCount, Is.Zero);

                // Move cube transform -> transitions Static -> Dynamic, emitting static invalidation for old bounds + dynamic invalidation.
                cube.transform.position += new Vector3(2.0f, 0.0f, 0.0f);
                scene.NotifyTransformMovedForTests(cubeEntityId);
                scene.BeginFrameUpdate();
                Assert.That(scene.StaticEntryCount, Is.EqualTo(baseStatic - 1), "Moved cube must leave Static layer.");
                Assert.That(scene.DynamicEntryCount, Is.EqualTo(baseDynamic + 1), "Moved cube must enter Dynamic layer.");
                Assert.That(scene.StaticInvalidationCount, Is.GreaterThanOrEqualTo(1), "Static->Dynamic transition must invalidate old static footprint.");
                Assert.That(scene.DynamicInvalidationCount, Is.GreaterThanOrEqualTo(1), "Moving caster must emit dynamic invalidation.");
                Assert.That(scene.LocalInvalidationCount, Is.GreaterThanOrEqualTo(1), "Moving caster must emit local invalidation.");

                // Continue moving: stays on Dynamic layer with 0 static invalidations!
                cube.transform.position += new Vector3(0.5f, 0.0f, 0.0f);
                scene.NotifyTransformMovedForTests(cubeEntityId);
                scene.BeginFrameUpdate();
                Assert.That(scene.StaticInvalidationCount, Is.Zero, "Already-moving Dynamic caster must NOT invalidate static pages.");
                Assert.That(scene.DynamicInvalidationCount, Is.GreaterThanOrEqualTo(1));

                // Stop moving for StationarySettleFrames (2 frames) -> settles back into Static layer!
                scene.BeginFrameUpdate(); // FramesSinceMove = 1 (still Dynamic)
                Assert.That(scene.DynamicEntryCount, Is.EqualTo(baseDynamic + 1));
                scene.BeginFrameUpdate(); // FramesSinceMove = 2 -> Static!
                Assert.That(scene.StaticEntryCount, Is.EqualTo(baseStatic), "Settled cube must return to Static layer.");
                Assert.That(scene.DynamicEntryCount, Is.EqualTo(baseDynamic));
                Assert.That(scene.StaticInvalidationCount, Is.GreaterThanOrEqualTo(1), "Dynamic->Static settle must invalidate static target pages.");

                // Camera steady-state evaluation: warmup then false (0 static draw calls).
                Vector3 camPos = new Vector3(0f, 1f, -5f);
                Quaternion camRot = Quaternion.identity;
                Assert.That(scene.EvaluateStaticRasterNeeded(999ul, camPos, camRot, 60f, forceDirty: false), Is.True);
                Assert.That(scene.EvaluateStaticRasterNeeded(999ul, camPos, camRot, 60f, forceDirty: false), Is.True);
                Assert.That(scene.EvaluateStaticRasterNeeded(999ul, camPos, camRot, 60f, forceDirty: false), Is.True);
                Assert.That(scene.EvaluateStaticRasterNeeded(999ul, camPos, camRot, 60f, forceDirty: false), Is.False,
                    "Steady camera + stationary scene must skip static Unity rasterization.");

                // Camera movement re-enables static rasterization for newly allocated pages.
                Assert.That(scene.EvaluateStaticRasterNeeded(999ul, camPos + Vector3.right, camRot, 60f, forceDirty: false), Is.True);

                // Steady-state 0B GC check on BeginFrameUpdate + EvaluateStaticRasterNeeded (128 frames).
                for (int w = 0; w < 16; w++)
                {
                    scene.BeginFrameUpdate();
                    _ = scene.EvaluateStaticRasterNeeded(999ul, camPos + Vector3.right, camRot, 60f, forceDirty: false);
                }
                _ = GC.GetAllocatedBytesForCurrentThread();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 128; i++)
                {
                    scene.BeginFrameUpdate();
                    _ = scene.EvaluateStaticRasterNeeded(999ul, camPos + Vector3.right, camRot, 60f, forceDirty: false);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(cube);
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void GPU_VSMInvalidateLocalPagesCS_InvalidatesOnlyOverlappingPages()
        {
            Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);
            var source = AssetDatabase.LoadAssetAtPath<ComputeShader>(ResolveShaderPath);
            if (source == null)
                source = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/VividRP/Shaders/Core/Private/ScreenSpaceShadow.compute");
            Assert.That(source, Is.Not.Null);
            int kernel = source.FindKernel("VSMInvalidateLocalPagesCS");
            Assert.That(kernel, Is.GreaterThanOrEqualTo(0));

            // Spot light at origin looking +Z, 60 deg cone, 512px (4x4 mip0 pages -> 16+4+1 = 21 entries).
            var registry = new VirtualShadowMapRegistry();
            var descriptors = new[]
            {
                new VividVSMLocalLightDescriptor
                {
                    LightEntityId = 701ul,
                    LightType = VividVSMLightType.Spot,
                    PositionWS = Vector3.zero,
                    Rotation = Quaternion.identity,
                    Range = 16f,
                    SpotAngle = 60f,
                    MaxResolution = 512,
                    PunctualLightIndex = 0u,
                }
            };
            registry.PrepareFrame(1ul, directionalLayout: null, descriptors, descriptors.Length);
            Assert.That(registry.ProjectionCount, Is.EqualTo(1));

            // Determine exact mip0 page containing center point (0, 0, 5) vs far corner page (0, 0).
            ref readonly VirtualShadowMapProjection proj = ref registry.Projections[0];
            Vector4 shadowCenter = proj.WorldToShadow * new Vector4(0f, 0f, 5f, 1f);
            Vector2 centerUV = new Vector2(shadowCenter.x / shadowCenter.w, shadowCenter.y / shadowCenter.w);
            uint2 centerPage = new uint2(
                (uint)Mathf.Clamp(Mathf.FloorToInt(centerUV.x * 4f), 0, 3),
                (uint)Mathf.Clamp(Mathf.FloorToInt(centerUV.y * 4f), 0, 3));
            uint2 cornerPage = new uint2(0u, 0u);
            if (centerPage.x == 0u && centerPage.y == 0u)
                cornerPage = new uint2(3u, 3u);

            uint centerPageIdx = centerPage.y * 4u + centerPage.x;
            uint cornerPageIdx = cornerPage.y * 4u + cornerPage.x;

            const int capacity = 4;
            int totalEntries = registry.TotalPageTableEntries;
            var owners = new uint[capacity];
            var descs = new uint2[capacity];
            var meta = new uint4[totalEntries];

            // Slot 0 owns centerPage (cached); Slot 1 owns cornerPage (cached).
            owners[0] = centerPageIdx + 1u;
            descs[0] = VirtualShadowMapAddressing.EncodePhysicalOwnerDesc(0u, 0u, centerPage, VividVSMOwnerFlags.Valid);
            owners[1] = cornerPageIdx + 1u;
            descs[1] = VirtualShadowMapAddressing.EncodePhysicalOwnerDesc(0u, 0u, cornerPage, VividVSMOwnerFlags.Valid);
            meta[centerPageIdx] = new uint4(PageCachedBit, 1u, 1u, PageCachedBit);
            meta[cornerPageIdx] = new uint4(PageCachedBit, 2u, 1u, PageCachedBit);

            var invBounds = new[]
            {
                new VividStaticShadowInvalidationBounds
                {
                    BoundsMin = new float4(-0.25f, -0.25f, 4.75f, math.asfloat(VirtualShadowMapUnityCasterScene.LocalInvalidationStaticBit)),
                    BoundsMax = new float4(0.25f, 0.25f, 5.25f, 0f),
                }
            };

            using var projBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VirtualShadowMapProjection.Stride);
            using var ownersBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint));
            using var descsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint) * 2);
            using var metaBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalEntries, sizeof(uint) * 4);
            using var invBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float) * 8);

            var projUpload = new[] { proj };
            projBuf.SetData(projUpload);
            ownersBuf.SetData(owners);
            descsBuf.SetData(descs);
            metaBuf.SetData(meta);
            invBuf.SetData(invBounds);

            var cmd = new CommandBuffer();
            cmd.SetComputeIntParam(source, "_VSMPrototypePhysicalPageCapacity", capacity);
            cmd.SetComputeIntParam(source, VirtualShadowMapProjectionSet.CountId, 1);
            cmd.SetComputeIntParam(source, VirtualShadowMapLocalCasterPipeline.LocalInvalidationBoundsCountId, 1);
            cmd.SetComputeBufferParam(source, kernel, VirtualShadowMapLocalCasterPipeline.LocalInvalidationBoundsId, invBuf);
            cmd.SetComputeBufferParam(source, kernel, VirtualShadowMapProjectionSet.BufferId, projBuf);
            cmd.SetComputeBufferParam(source, kernel, "_VSMPrototypePhysicalPageOwners", ownersBuf);
            cmd.SetComputeBufferParam(source, kernel, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptorsId, descsBuf);
            cmd.SetComputeBufferParam(source, kernel, "_VSMPrototypePageMetadata", metaBuf);
            cmd.DispatchCompute(source, kernel, 1, 1, 1);
            cmd.SetComputeIntParam(source, VirtualShadowMapLocalCasterPipeline.LocalInvalidationTargetMaskId, 0);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Dispose();

            var outMeta = new uint4[totalEntries];
            metaBuf.GetData(outMeta);

            // Center page MUST have static+dynamic dirty bits set and cached bit cleared.
            Assert.That(outMeta[centerPageIdx].x & (PageDirtyBit | PageDynamicDirtyBit),
                Is.EqualTo(PageDirtyBit | PageDynamicDirtyBit),
                "Overlapping local page must be marked both Static and Dynamic dirty.");
            Assert.That(outMeta[centerPageIdx].x & PageCachedBit, Is.Zero,
                "Overlapping local page must clear cached bit.");

            // Corner page MUST remain completely untouched and cached!
            Assert.That(outMeta[cornerPageIdx].x, Is.EqualTo(PageCachedBit),
                "Non-overlapping local page must preserve its cached state.");
        }

        [Test]
        public void CPU_LocalCasterPipeline_ResidentDeformableBroadphase_FiltersActiveLightsAndZeroGC()
        {
            Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);
            Shader foliageShader = Shader.Find("VividRP/Material/Foliage/FoliageSlab");
            if (foliageShader == null)
                foliageShader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/Shaders/Material/Foliage/FoliageSlab.shader");
            Assert.That(foliageShader, Is.Not.Null, "FoliageSlab shader must be loadable.");

            var foliageMat = new Material(foliageShader);
            if (foliageMat.HasProperty("_WindAmplitude"))
                foliageMat.SetFloat("_WindAmplitude", 0.35f);
            if (foliageMat.HasProperty("_MaxWorldPositionOffset"))
                foliageMat.SetFloat("_MaxWorldPositionOffset", 0.35f);

            const int nearCount = 3;
            const int farCount = 17;
            var gos = new GameObject[nearCount + farCount];
            for (int i = 0; i < nearCount; i++)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"_UnitTest_LocalBroadphase_NearWpo_{i}";
                go.transform.position = new Vector3(2000f + i * 2f, 0f, 2000f);
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = foliageMat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                gos[i] = go;
            }
            for (int i = 0; i < farCount; i++)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"_UnitTest_LocalBroadphase_FarWpo_{i}";
                go.transform.position = new Vector3(-2000f - i * 3f, 0f, -2000f);
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = foliageMat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                gos[nearCount + i] = go;
            }

            using var scene = new VirtualShadowMapUnityCasterScene();
            using var pipeline = new VirtualShadowMapLocalCasterPipeline();
            var registry = new VirtualShadowMapRegistry();
            try
            {
                // Settle SceneECS & UnityCasterScene so persistent deformable cache is populated with 0 delta.
                scene.BeginFrameUpdate();
                scene.BeginFrameUpdate();
                Assert.That(scene.PersistentDeformableLocalCount, Is.GreaterThanOrEqualTo(nearCount + farCount));
                Assert.That(scene.DeltaLocalInvalidationCount, Is.Zero,
                    "Steady WPO foliage must emit 0 delta local invalidations.");

                var nearLight = new[]
                {
                    new VividVSMLocalLightDescriptor
                    {
                        LightEntityId = 9001ul,
                        LightType = VividVSMLightType.Point,
                        PositionWS = new Vector3(2002f, 0f, 2000f),
                        Rotation = Quaternion.identity,
                        Range = 8f,
                        MaxResolution = 256,
                        PunctualLightIndex = 0u,
                    }
                };
                registry.PrepareFrame(11ul, directionalLayout: null, nearLight, nearLight.Length);

                // 1. Initial PrepareForPass filters persistent WPO down to ONLY the 3 near trees.
                Assert.That(pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene), Is.True);
                Assert.That(pipeline.LastResidentDeformableFilterSkipped, Is.False);
                Assert.That(pipeline.ResidentDeformableLocalCount, Is.EqualTo(nearCount),
                    "Broadphase must retain only WPO casters overlapping active local light spheres.");
                Assert.That(pipeline.ResidentDeformableUploadPending, Is.True);

                // 2. Steady frame with unchanged light + unchanged WPO hits cache (0 broadphase work, 0 B GC).
                Assert.That(pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene), Is.True);
                Assert.That(pipeline.LastResidentDeformableFilterSkipped, Is.True,
                    "Unchanged local lights and WPO revision must skip broadphase filtering.");

                for (int w = 0; w < 8; w++)
                    pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene);

                _ = GC.GetAllocatedBytesForCurrentThread();
                long beforeGc = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 64; f++)
                    pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene);
                long steadyGc = GC.GetAllocatedBytesForCurrentThread() - beforeGc;
                Assert.That(steadyGc, Is.Zero,
                    "64 steady LocalCasterPipeline.PrepareForPass frames must allocate 0 B.");

                // 3. Moving local light far away from all WPO casters yields 0 resident bounds & 0 upload.
                nearLight[0].PositionWS = new Vector3(9000f, 0f, 9000f);
                registry.PrepareFrame(11ul, directionalLayout: null, nearLight, nearLight.Length);
                Assert.That(pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene), Is.True);
                Assert.That(pipeline.LastResidentDeformableFilterSkipped, Is.False);
                Assert.That(pipeline.ResidentDeformableLocalCount, Is.Zero,
                    "Local light far from all WPO casters must upload/dispatch 0 resident deformable bounds.");
                Assert.That(pipeline.ResidentDeformableUploadPending, Is.False);

                // 4. Disabling virtualShadowMapCacheDeformableMeshesInvalidate disables resident WPO invalidation.
                nearLight[0].PositionWS = new Vector3(2002f, 0f, 2000f);
                registry.PrepareFrame(11ul, directionalLayout: null, nearLight, nearLight.Length);
                Assert.That(pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: false, unityScene: scene), Is.True);
                Assert.That(pipeline.ResidentDeformableLocalCount, Is.Zero);
                Assert.That(pipeline.ResidentDeformableUploadPending, Is.False);

                // 5. Re-enabling restores count=3; moving 1 near WPO tree out bumps revision & shrinks resident count to 2.
                Assert.That(pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene), Is.True);
                Assert.That(pipeline.ResidentDeformableLocalCount, Is.EqualTo(nearCount));

                uint revBefore = scene.PersistentDeformableBoundsRevision;
                gos[0].transform.position = new Vector3(3500f, 0f, 3500f);
                scene.NotifyTransformMovedForTests(EntityId.ToULong(gos[0].GetComponent<MeshRenderer>().GetEntityId()));
                scene.BeginFrameUpdate();
                Assert.That(scene.PersistentDeformableBoundsRevision, Is.Not.EqualTo(revBefore));
                Assert.That(scene.DeltaLocalInvalidationCount, Is.GreaterThanOrEqualTo(1),
                    "Moved WPO caster must emit its old footprint in delta local invalidations.");

                Assert.That(pipeline.PrepareForPass(null, registry, 64, invalidateDeformableCasters: true, unityScene: scene), Is.True);
                Assert.That(pipeline.LastResidentDeformableFilterSkipped, Is.False);
                Assert.That(pipeline.ResidentDeformableLocalCount, Is.EqualTo(nearCount - 1),
                    "Moved-out WPO caster must be pruned from the local light's resident deformable subset.");
            }
            finally
            {
                for (int i = 0; i < gos.Length; i++)
                    UnityEngine.Object.DestroyImmediate(gos[i]);
                UnityEngine.Object.DestroyImmediate(foliageMat);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }

        [Test]
        public void GPU_VSMInvalidateLocalPagesCS_DynamicTargetMaskAndDirtyEarlyOut_RespectsMaskAndPreservesCleanPages()
        {
            Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);
            var source = AssetDatabase.LoadAssetAtPath<ComputeShader>(ResolveShaderPath);
            if (source == null)
                source = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/VividRP/Shaders/Core/Private/ScreenSpaceShadow.compute");
            Assert.That(source, Is.Not.Null);
            int kernel = source.FindKernel("VSMInvalidateLocalPagesCS");
            Assert.That(kernel, Is.GreaterThanOrEqualTo(0));

            var registry = new VirtualShadowMapRegistry();
            var descriptors = new[]
            {
                new VividVSMLocalLightDescriptor
                {
                    LightEntityId = 702ul,
                    LightType = VividVSMLightType.Spot,
                    PositionWS = Vector3.zero,
                    Rotation = Quaternion.identity,
                    Range = 16f,
                    SpotAngle = 60f,
                    MaxResolution = 512,
                    PunctualLightIndex = 0u,
                }
            };
            registry.PrepareFrame(12ul, directionalLayout: null, descriptors, descriptors.Length);
            ref readonly VirtualShadowMapProjection proj = ref registry.Projections[0];

            Vector4 shadowCenter = proj.WorldToShadow * new Vector4(0f, 0f, 5f, 1f);
            Vector2 centerUV = new Vector2(shadowCenter.x / shadowCenter.w, shadowCenter.y / shadowCenter.w);
            uint2 centerPage = new uint2(
                (uint)Mathf.Clamp(Mathf.FloorToInt(centerUV.x * 4f), 0, 3),
                (uint)Mathf.Clamp(Mathf.FloorToInt(centerUV.y * 4f), 0, 3));
            uint2 neighborPage = new uint2((centerPage.x + 1u) & 3u, centerPage.y);
            uint2 cornerPage = new uint2((centerPage.x + 2u) & 3u, (centerPage.y + 2u) & 3u);

            uint centerPageIdx = centerPage.y * 4u + centerPage.x;
            uint neighborPageIdx = neighborPage.y * 4u + neighborPage.x;
            uint cornerPageIdx = cornerPage.y * 4u + cornerPage.x;

            const int capacity = 4;
            int totalEntries = registry.TotalPageTableEntries;
            var owners = new uint[capacity];
            var descs = new uint2[capacity];
            var meta = new uint4[totalEntries];

            // Slot 0: cached centerPage -> hit by dynamic bound under dynamic-only target mask.
            owners[0] = centerPageIdx + 1u;
            descs[0] = VirtualShadowMapAddressing.EncodePhysicalOwnerDesc(0u, 0u, centerPage, VividVSMOwnerFlags.Valid);
            meta[centerPageIdx] = new uint4(PageCachedBit, 1u, 1u, PageCachedBit);

            // Slot 1: already uncached + dynamic-dirty neighborPage -> must early-out before loop.
            owners[1] = neighborPageIdx + 1u;
            descs[1] = VirtualShadowMapAddressing.EncodePhysicalOwnerDesc(0u, 0u, neighborPage, VividVSMOwnerFlags.Valid);
            meta[neighborPageIdx] = new uint4(PageDynamicDirtyBit, 2u, 1u, PageDynamicDirtyBit);

            // Slot 2: cached non-overlapping cornerPage -> must remain cached and untouched.
            owners[2] = cornerPageIdx + 1u;
            descs[2] = VirtualShadowMapAddressing.EncodePhysicalOwnerDesc(0u, 0u, cornerPage, VividVSMOwnerFlags.Valid);
            meta[cornerPageIdx] = new uint4(PageCachedBit, 3u, 1u, PageCachedBit);

            // Bound 0: dynamic-only overlapping centerPage; Bound 1: static+dynamic overlapping EVERYTHING
            // (must be masked out by _VSMLocalInvalidationTargetMask = LocalInvalidationDynamicBit so PageDirtyBit is never set).
            var invBounds = new[]
            {
                new VividStaticShadowInvalidationBounds
                {
                    BoundsMin = new float4(-0.25f, -0.25f, 4.75f, math.asfloat(VirtualShadowMapUnityCasterScene.LocalInvalidationDynamicBit)),
                    BoundsMax = new float4(0.25f, 0.25f, 5.25f, 0f),
                },
                new VividStaticShadowInvalidationBounds
                {
                    BoundsMin = new float4(-0.25f, -0.25f, 4.75f, math.asfloat(VirtualShadowMapUnityCasterScene.LocalInvalidationStaticBit)),
                    BoundsMax = new float4(0.25f, 0.25f, 5.25f, 0f),
                },
            };

            using var projBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VirtualShadowMapProjection.Stride);
            using var ownersBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint));
            using var descsBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint) * 2);
            using var metaBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, totalEntries, sizeof(uint) * 4);
            using var invBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, invBounds.Length, sizeof(float) * 8);

            projBuf.SetData(new[] { proj });
            ownersBuf.SetData(owners);
            descsBuf.SetData(descs);
            metaBuf.SetData(meta);
            invBuf.SetData(invBounds);

            var cmd = new CommandBuffer();
            cmd.SetComputeIntParam(source, "_VSMPrototypePhysicalPageCapacity", capacity);
            cmd.SetComputeIntParam(source, VirtualShadowMapProjectionSet.CountId, 1);
            cmd.SetComputeIntParam(source, VirtualShadowMapLocalCasterPipeline.LocalInvalidationBoundsCountId, invBounds.Length);
            cmd.SetComputeIntParam(source, VirtualShadowMapLocalCasterPipeline.LocalInvalidationTargetMaskId,
                unchecked((int)VirtualShadowMapUnityCasterScene.LocalInvalidationDynamicBit));
            cmd.SetComputeBufferParam(source, kernel, VirtualShadowMapLocalCasterPipeline.LocalInvalidationBoundsId, invBuf);
            cmd.SetComputeBufferParam(source, kernel, VirtualShadowMapProjectionSet.BufferId, projBuf);
            cmd.SetComputeBufferParam(source, kernel, "_VSMPrototypePhysicalPageOwners", ownersBuf);
            cmd.SetComputeBufferParam(source, kernel, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptorsId, descsBuf);
            cmd.SetComputeBufferParam(source, kernel, "_VSMPrototypePageMetadata", metaBuf);
            cmd.DispatchCompute(source, kernel, 1, 1, 1);
            cmd.SetComputeIntParam(source, VirtualShadowMapLocalCasterPipeline.LocalInvalidationTargetMaskId, 0);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Dispose();

            var outMeta = new uint4[totalEntries];
            metaBuf.GetData(outMeta);

            Assert.That(outMeta[centerPageIdx].x, Is.EqualTo(PageDynamicDirtyBit),
                "Dynamic target mask must set ONLY PageDynamicDirtyBit, clear PageCachedBit, and never set PageDirtyBit.");
            Assert.That(outMeta[neighborPageIdx].x, Is.EqualTo(PageDynamicDirtyBit),
                "Already uncached dynamic-dirty page must early-out untouched.");
            Assert.That(outMeta[cornerPageIdx].x, Is.EqualTo(PageCachedBit),
                "Non-overlapping local page must remain cached.");
        }
    }
}
