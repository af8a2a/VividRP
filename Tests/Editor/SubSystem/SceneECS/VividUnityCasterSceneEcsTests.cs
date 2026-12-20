using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.SceneECS;
using VividRP.Runtime.VirtualShadowMap;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public sealed class VividUnityCasterSceneEcsTests
    {
        private static Shader LoadVsmCompatibleUnlitShader()
        {
            Shader shader = Shader.Find("VividRP/Material/Unlit");
            if (shader == null)
                shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/Shaders/Material/Unlit/Unlit.shader");
            Assert.That(shader, Is.Not.Null, "VividRP Unlit shader must be loadable.");
            return shader;
        }

        private static Shader LoadVsmTerrainShader()
        {
            Shader shader = Shader.Find("VividRP/Terrain/TerrainLit");
            Assert.That(shader, Is.Not.Null, "VividRP TerrainLit shader must be loadable.");
            return shader;
        }

        private static Shader LoadVsmFoliageShader()
        {
            Shader shader = Shader.Find("VividRP/Material/Foliage/FoliageSlab");
            if (shader == null)
                shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/Shaders/Material/Foliage/FoliageSlab.shader");
            Assert.That(shader, Is.Not.Null, "VividRP FoliageSlab shader must be loadable.");
            return shader;
        }

        private static void RunPipelineFrameGateStep(int frameIndex, VirtualShadowMapUnityCasterScene scene)
        {
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            try
            {
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
                scene.BeginFrameUpdate();
            }
            finally
            {
                ObjectDispatcherService.EndPipelineFrame();
            }
        }

        [Test]
        public void PipelineFrameGate_TracksMeshSkinnedTerrainCasters_WithoutScriptingArrays_AndSyncsViaSceneWorld()
        {
            Shader unlitShader = LoadVsmCompatibleUnlitShader();
            Shader terrainShader = LoadVsmTerrainShader();

            var unlitMat = new Material(unlitShader);
            var terrainMat = new Material(terrainShader);
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "_UnitTest_Phase2C_RigidCube";
            cube.transform.position = new Vector3(4f, 2f, 6f);
            Mesh sharedCubeMesh = cube.GetComponent<MeshFilter>().sharedMesh;
            var mr = cube.GetComponent<MeshRenderer>();
            mr.sharedMaterial = unlitMat;
            mr.shadowCastingMode = ShadowCastingMode.On;

            var skinnedGo = new GameObject("_UnitTest_Phase2C_Skinned");
            skinnedGo.transform.position = new Vector3(-3f, 1f, 5f);
            var smr = skinnedGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = sharedCubeMesh;
            smr.sharedMaterial = unlitMat;
            smr.shadowCastingMode = ShadowCastingMode.On;

            var td = new TerrainData
            {
                heightmapResolution = 33,
                size = new Vector3(32f, 10f, 32f),
            };
            float[,] heights = new float[33, 33];
            for (int z = 0; z < 33; z++)
                for (int x = 0; x < 33; x++)
                    heights[z, x] = 0.25f;
            td.SetHeights(0, 0, heights);
            GameObject terrainGo = Terrain.CreateTerrainGameObject(td);
            terrainGo.name = "_UnitTest_Phase2C_Terrain";
            terrainGo.transform.position = new Vector3(20f, 0f, 20f);
            var terrain = terrainGo.GetComponent<Terrain>();
            terrain.materialTemplate = terrainMat;
            terrain.shadowCastingMode = ShadowCastingMode.On;
            terrain.drawTreesAndFoliage = false;

            using var vsmScene = new VirtualShadowMapUnityCasterScene();
            int frame = Time.frameCount + 5000;
            try
            {
                VividUnityCasterEcsModule module = VividUnityCasterEcsModule.EnsureRegistered();
                RunPipelineFrameGateStep(++frame, vsmScene);

                // Verify EntityId-only (noScriptingArray: true) ObjectDispatcher channels.
                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(MeshRenderer), out _, out bool mrNeedsScripting, out _), Is.True);
                Assert.That(mrNeedsScripting, Is.False, "MeshRenderer channel must use noScriptingArray=true.");

                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(SkinnedMeshRenderer), out _, out bool smrNeedsScripting, out _), Is.True);
                Assert.That(smrNeedsScripting, Is.False, "SkinnedMeshRenderer channel must use noScriptingArray=true.");

                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(Terrain), out _, out bool terrainNeedsScripting, out _), Is.True);
                Assert.That(terrainNeedsScripting, Is.False, "Terrain channel must use noScriptingArray=true.");

                ObjectDispatcherServiceStats dispStats = ObjectDispatcherService.GetStats();
                Assert.That(dispStats.ScriptingArrayTypeChannelCount, Is.Zero,
                    "All ObjectDispatcherService type channels must remain EntityId-only.");
                Assert.That(dispStats.LastFrameDrainPassCount, Is.EqualTo(1));

                SceneWorld world = module.BoundWorld;
                Assert.That(world, Is.Not.Null);

                // Verify archetype placement in SceneWorld.
                EntityId mrId = mr.GetEntityId();
                Assert.That(world.TryGetEntityByUnityId(mrId, out SceneEntity mrEntity), Is.True);
                Assert.That(world.TryGetArchetype(mrEntity, out SceneArchetype mrArch), Is.True);
                Assert.That(mrArch, Is.EqualTo(module.StaticArchetype), "Rigid conservative MeshRenderer must land in StaticArchetype.");
                SceneWorldTransform mrWt = world.GetComponent<SceneWorldTransform>(mrEntity);
                Assert.That(mrWt.LocalToWorld.c3.xyz.x, Is.EqualTo(4f).Within(1e-4f));

                EntityId smrId = smr.GetEntityId();
                Assert.That(world.TryGetEntityByUnityId(smrId, out SceneEntity smrEntity), Is.True);
                Assert.That(world.TryGetArchetype(smrEntity, out SceneArchetype smrArch), Is.True);
                Assert.That(smrArch, Is.EqualTo(module.DeformableArchetype), "SkinnedMeshRenderer must land in DeformableArchetype.");

                EntityId terrainId = terrain.GetEntityId();
                Assert.That(world.TryGetEntityByUnityId(terrainId, out SceneEntity terrainEntity), Is.True);
                Assert.That(world.TryGetArchetype(terrainEntity, out SceneArchetype terrainArch), Is.True);
                Assert.That(terrainArch, Is.EqualTo(module.TerrainArchetype), "Bounded heightmap Terrain must land in TerrainArchetype.");
                Assert.That(vsmScene.TrackedTerrainCount, Is.GreaterThanOrEqualTo(1));

                // Disabling MeshRenderer removes it from SceneWorld & VSM scene and emits static invalidation.
                mr.enabled = false;
                RunPipelineFrameGateStep(++frame, vsmScene);
                Assert.That(world.TryGetEntityByUnityId(mrId, out _), Is.False,
                    "Disabled MeshRenderer must be removed from SceneWorld.");
                Assert.That(vsmScene.StaticInvalidationCount, Is.GreaterThanOrEqualTo(1),
                    "Disabling a static MeshRenderer must invalidate its previous static bounds.");

                // Re-enabling restores it cleanly into StaticArchetype.
                mr.enabled = true;
                RunPipelineFrameGateStep(++frame, vsmScene);
                Assert.That(world.TryGetEntityByUnityId(mrId, out SceneEntity restoredEntity), Is.True);
                Assert.That(world.TryGetArchetype(restoredEntity, out SceneArchetype restoredArch), Is.True);
                Assert.That(restoredArch, Is.EqualTo(module.StaticArchetype));
            }
            finally
            {
                Object.DestroyImmediate(cube);
                Object.DestroyImmediate(skinnedGo);
                Object.DestroyImmediate(terrainGo);
                Object.DestroyImmediate(td);
                Object.DestroyImmediate(unlitMat);
                Object.DestroyImmediate(terrainMat);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }

        [Test]
        public void BurstTransformFastPath_DrivesStaticDynamicSettleAndExactInvalidations_WithoutPollingStaticCasters()
        {
            Shader unlitShader = LoadVsmCompatibleUnlitShader();
            var mat = new Material(unlitShader);

            GameObject moverGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            GameObject staticBystanderGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            moverGo.name = "_UnitTest_Phase2C_Mover";
            staticBystanderGo.name = "_UnitTest_Phase2C_Bystander";
            moverGo.transform.position = new Vector3(10f, 1f, 10f);
            staticBystanderGo.transform.position = new Vector3(-50f, 1f, -50f);

            var moverMr = moverGo.GetComponent<MeshRenderer>();
            var bystanderMr = staticBystanderGo.GetComponent<MeshRenderer>();
            moverMr.sharedMaterial = mat;
            bystanderMr.sharedMaterial = mat;
            moverMr.shadowCastingMode = ShadowCastingMode.On;
            bystanderMr.shadowCastingMode = ShadowCastingMode.On;

            EntityId moverId = moverMr.GetEntityId();
            EntityId bystanderId = bystanderMr.GetEntityId();

            using var vsmScene = new VirtualShadowMapUnityCasterScene();
            int frame = Time.frameCount + 6000;
            try
            {
                VividUnityCasterEcsModule module = VividUnityCasterEcsModule.EnsureRegistered();
                SceneWorld world = module.BoundWorld;

                // Cold attach + steady settle of any pre-existing dynamic scene objects.
                RunPipelineFrameGateStep(++frame, vsmScene);
                for (int w = 0; w < VirtualShadowMapUnityCasterScene.StationarySettleFrames + 2; w++)
                    RunPipelineFrameGateStep(++frame, vsmScene);

                int baseStaticEntries = vsmScene.StaticEntryCount;
                int baseDynamicEntries = vsmScene.DynamicEntryCount;
                int baseDynamicArchetypeCount = module.DynamicArchetypeEntityCount;
                Assert.That(vsmScene.StaticInvalidationCount, Is.Zero,
                    "Steady frame must emit 0 static invalidations.");

                // Move moverGo purely through Unity Transform -> ObjectDispatcher -> Burst SceneTransformFastPath
                // (NO NotifyTransformMovedForTests!).
                long burstUpdatesBefore = module.TotalBurstTransformUpdates;
                moverGo.transform.position = new Vector3(15f, 1f, 10f);
                RunPipelineFrameGateStep(++frame, vsmScene);

                Assert.That(module.TotalBurstTransformUpdates, Is.GreaterThan(burstUpdatesBefore),
                    "Renderer movement must execute through Burst SceneTransformFastPath.");
                Assert.That(world.TryGetEntityByUnityId(moverId, out SceneEntity moverEntity), Is.True);
                Assert.That(world.TryGetArchetype(moverEntity, out SceneArchetype moverArch), Is.True);
                Assert.That(moverArch, Is.EqualTo(module.DynamicArchetype),
                    "Moving rigid MeshRenderer must promote Static -> Dynamic.");

                Assert.That(world.TryGetEntityByUnityId(bystanderId, out SceneEntity bystanderEntity), Is.True);
                Assert.That(world.TryGetArchetype(bystanderEntity, out SceneArchetype bystanderArch), Is.True);
                Assert.That(bystanderArch, Is.EqualTo(module.StaticArchetype),
                    "Untouched static caster must remain in StaticArchetype.");

                Assert.That(vsmScene.StaticEntryCount, Is.EqualTo(baseStaticEntries - 1));
                Assert.That(vsmScene.DynamicEntryCount, Is.EqualTo(baseDynamicEntries + 1));
                Assert.That(vsmScene.StaticInvalidationCount, Is.EqualTo(1),
                    "Only the moved caster's previous static bounds must emit a static invalidation.");

                // Verify old static invalidation bounds center matches moverGo's previous position (10, 1, 10).
                VividStaticShadowInvalidationBounds staticInv = vsmScene.StaticInvalidationBounds[0];
                float3 invCenter = (staticInv.BoundsMin.xyz + staticInv.BoundsMax.xyz) * 0.5f;
                Assert.That(invCenter.x, Is.EqualTo(10f).Within(0.05f));
                Assert.That(invCenter.z, Is.EqualTo(10f).Within(0.05f));

                // Continue moving: stays Dynamic, 0 static invalidations, indirect layer refreshed directly from SceneWorld!
                uint dynRevBefore = vsmScene.DynamicIndirectLayer.Revision;
                moverGo.transform.position = new Vector3(18f, 1f, 10f);
                RunPipelineFrameGateStep(++frame, vsmScene);

                Assert.That(vsmScene.StaticInvalidationCount, Is.Zero,
                    "Already-dynamic moving caster must emit 0 static invalidations.");
                Assert.That(vsmScene.DynamicInvalidationCount, Is.GreaterThanOrEqualTo(1));
                Assert.That(vsmScene.DynamicIndirectLayer.Revision, Is.EqualTo(dynRevBefore + 1u));
                SceneWorldTransform ecsWt = world.GetComponent<SceneWorldTransform>(moverEntity);
                Assert.That(ecsWt.LocalToWorld.c3.xyz.x, Is.EqualTo(18f).Within(1e-4f));

                // Frame +1 stopped: StationaryFrames == 1 -> still Dynamic; ONLY DynamicArchetype visited!
                RunPipelineFrameGateStep(++frame, vsmScene);
                Assert.That(world.GetComponent<ScenePreviousWorldTransform>(moverEntity).StationaryFrames, Is.EqualTo(1u));
                Assert.That(module.LastFrameDynamicStepCount, Is.EqualTo(baseDynamicArchetypeCount + 1),
                    "AdvanceDynamicRigidStationaryFrames must visit ONLY DynamicArchetype, never StaticArchetype.");
                Assert.That(vsmScene.DynamicEntryCount, Is.EqualTo(baseDynamicEntries + 1));
                Assert.That(vsmScene.StaticInvalidationCount, Is.Zero);

                // Frame +2 stopped: StationaryFrames == 2 -> settles back Dynamic -> Static!
                RunPipelineFrameGateStep(++frame, vsmScene);
                Assert.That(world.TryGetArchetype(moverEntity, out SceneArchetype settledArch), Is.True);
                Assert.That(settledArch, Is.EqualTo(module.StaticArchetype),
                    "Settled rigid caster must return to StaticArchetype after StationarySettleFrames.");
                Assert.That(vsmScene.StaticEntryCount, Is.EqualTo(baseStaticEntries));
                Assert.That(vsmScene.DynamicEntryCount, Is.EqualTo(baseDynamicEntries));
                Assert.That(vsmScene.StaticInvalidationCount, Is.GreaterThanOrEqualTo(1));

                // Frame +3 steady: DynamicArchetype no longer includes mover -> 0 static invalidations!
                RunPipelineFrameGateStep(++frame, vsmScene);
                Assert.That(module.LastFrameDynamicStepCount, Is.EqualTo(baseDynamicArchetypeCount));
                Assert.That(vsmScene.StaticInvalidationCount, Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(moverGo);
                Object.DestroyImmediate(staticBystanderGo);
                Object.DestroyImmediate(mat);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }

        [Test]
        public void DeformableArchetype_IsolatesSkinnedAndWpoCasters_ForBoundsInvalidationOnly()
        {
            Shader unlitShader = LoadVsmCompatibleUnlitShader();
            Shader foliageShader = LoadVsmFoliageShader();
            var rigidMat = new Material(unlitShader);
            var foliageMat = new Material(foliageShader);
            if (foliageMat.HasProperty("_WindAmplitude"))
                foliageMat.SetFloat("_WindAmplitude", 0.35f);
            if (foliageMat.HasProperty("_MaxWorldPositionOffset"))
                foliageMat.SetFloat("_MaxWorldPositionOffset", 0.35f);

            const int rigidCount = 12;
            const int wpoCount = 16;
            var rigidGos = new GameObject[rigidCount];
            var wpoGos = new GameObject[wpoCount];
            for (int i = 0; i < rigidCount; i++)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"_UnitTest_Phase2C_Rigid_{i}";
                go.transform.position = new Vector3(i * 3f, 0f, -20f);
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = rigidMat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                rigidGos[i] = go;
            }

            for (int i = 0; i < wpoCount; i++)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"_UnitTest_Phase2C_WpoFoliage_{i}";
                go.transform.position = new Vector3(i * 3f, 1f, -30f);
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = foliageMat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                wpoGos[i] = go;
            }

            Mesh cubeMesh = rigidGos[0].GetComponent<MeshFilter>().sharedMesh;
            var skinnedGo = new GameObject("_UnitTest_Phase2C_DeformableSkinned");
            skinnedGo.transform.position = new Vector3(0f, 2f, -15f);
            var smr = skinnedGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = cubeMesh;
            smr.sharedMaterial = rigidMat;
            smr.shadowCastingMode = ShadowCastingMode.On;

            using var vsmScene = new VirtualShadowMapUnityCasterScene();
            int frame = Time.frameCount + 7000;
            try
            {
                VividUnityCasterEcsModule module = VividUnityCasterEcsModule.EnsureRegistered();
                SceneWorld world = module.BoundWorld;

                // Warmup + settle steady state.
                for (int w = 0; w < 4; w++)
                    RunPipelineFrameGateStep(++frame, vsmScene);

                int wpoArchetypeCount = module.WpoDeformableArchetypeEntityCount;
                int skinnedArchetypeCount = module.SkinnedDeformableArchetypeEntityCount;
                int staticCount = module.StaticArchetypeEntityCount;
                int totalDeformableCount = module.DeformableArchetypeEntityCount;

                Assert.That(staticCount, Is.GreaterThanOrEqualTo(rigidCount));
                Assert.That(wpoArchetypeCount, Is.GreaterThanOrEqualTo(wpoCount),
                    "WPO MeshRenderers must land in WpoDeformableArchetype (never polled on main thread).");
                Assert.That(skinnedArchetypeCount, Is.GreaterThanOrEqualTo(1),
                    "SkinnedMeshRenderer must land in SkinnedDeformableArchetype.");
                Assert.That(module.LastFrameDeformablePollCount, Is.EqualTo(skinnedArchetypeCount),
                    "Per-frame bounds polling must visit ONLY SkinnedDeformableArchetype, never WpoDeformableArchetype or StaticArchetype.");
                Assert.That(world.ChangeJournal.HasDomainChanges(SceneDomainMask.UnityCaster), Is.False,
                    "Stationary WPO foliage and unchanged SkinnedMeshRenderer must emit 0 UnityCaster journal entries on steady frames.");
                Assert.That(vsmScene.StaticInvalidationCount, Is.Zero,
                    "Deformable caster invalidations must target Dynamic slice only.");
                Assert.That(vsmScene.DynamicInvalidationCount, Is.GreaterThanOrEqualTo(totalDeformableCount),
                    "Persistent deformable cache must retain Dynamic invalidation bounds for all WPO and Skinned casters.");
                Assert.That(vsmScene.LocalInvalidationCount, Is.GreaterThanOrEqualTo(totalDeformableCount),
                    "Persistent deformable cache must retain Local invalidation bounds for all WPO and Skinned casters.");
                Assert.That(vsmScene.DynamicInvalidationBounds.Length, Is.EqualTo(vsmScene.DynamicInvalidationCount));
                Assert.That(vsmScene.LocalInvalidationBounds.Length, Is.EqualTo(vsmScene.LocalInvalidationCount));

                // Verify moving a WPO MeshRenderer updates via Burst Transform Fast Path and invalidates both old & new footprints.
                EntityId movedWpoId = wpoGos[0].GetComponent<MeshRenderer>().GetEntityId();
                long burstBefore = module.TotalBurstTransformUpdates;
                uint dynRevBefore = vsmScene.DynamicIndirectLayer.Revision;
                wpoGos[0].transform.position = new Vector3(100f, 1f, -30f);
                RunPipelineFrameGateStep(++frame, vsmScene);

                Assert.That(module.TotalBurstTransformUpdates, Is.GreaterThan(burstBefore),
                    "Moving a WPO MeshRenderer must execute through Burst SceneTransformFastPath.");
                Assert.That(world.TryGetEntityByUnityId(movedWpoId, out SceneEntity movedWpoEntity), Is.True);
                SceneWorldBounds movedWpoWb = world.GetComponent<SceneWorldBounds>(movedWpoEntity);
                Assert.That((movedWpoWb.Min.x + movedWpoWb.Max.x) * 0.5f, Is.EqualTo(100f).Within(0.05f));
                Assert.That(vsmScene.DynamicIndirectLayer.Revision, Is.EqualTo(dynRevBefore + 1u),
                    "Moving a WPO MeshRenderer must update its dynamic indirect instance in O(1) and bump revision.");
                Assert.That(vsmScene.DynamicInvalidationCount, Is.GreaterThanOrEqualTo(totalDeformableCount + 1),
                    "Moving a WPO caster must expose both persistent current bounds and delta previous bounds.");
                Assert.That(vsmScene.DynamicInvalidationBounds.Length, Is.EqualTo(vsmScene.DynamicInvalidationCount));

                // Next steady frame returns immediately to 0 journal entries and 0 B GC.
                for (int w = 0; w < 4; w++)
                    RunPipelineFrameGateStep(++frame, vsmScene);

                _ = GC.GetAllocatedBytesForCurrentThread();
                long beforeSteadyGc = GC.GetAllocatedBytesForCurrentThread();
                int observedDynCount = 0;
                int observedLocCount = 0;
                for (int f = 0; f < 32; f++)
                {
                    RunPipelineFrameGateStep(++frame, vsmScene);
                    observedDynCount += vsmScene.DynamicInvalidationBounds.Length;
                    observedLocCount += vsmScene.LocalInvalidationBounds.Length;
                }
                long steadyGc = GC.GetAllocatedBytesForCurrentThread() - beforeSteadyGc;
                Assert.That(steadyGc, Is.Zero,
                    "32 steady frames with WPO foliage + SkinnedMeshRenderer reading persistent invalidation bounds must allocate 0 B.");
                Assert.That(observedDynCount, Is.GreaterThanOrEqualTo(totalDeformableCount * 32));
                Assert.That(observedLocCount, Is.GreaterThanOrEqualTo(totalDeformableCount * 32));
                Assert.That(world.ChangeJournal.HasDomainChanges(SceneDomainMask.UnityCaster), Is.False);
            }
            finally
            {
                for (int i = 0; i < rigidCount; i++)
                    Object.DestroyImmediate(rigidGos[i]);
                for (int i = 0; i < wpoCount; i++)
                    Object.DestroyImmediate(wpoGos[i]);
                Object.DestroyImmediate(skinnedGo);
                Object.DestroyImmediate(rigidMat);
                Object.DestroyImmediate(foliageMat);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }

        [Test]
        public void AssetRevisionBus_MaterialChanges_RevalidateOnlyAffectedCastersIncrementally()
        {
            Shader unlitShader = LoadVsmCompatibleUnlitShader();
            var trackedMat = new Material(unlitShader);
            var unrelatedMat = new Material(unlitShader);

            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "_UnitTest_Phase2C_AssetBusCube";
            cube.transform.position = new Vector3(0f, 3f, 12f);
            var mr = cube.GetComponent<MeshRenderer>();
            mr.sharedMaterial = trackedMat;
            mr.shadowCastingMode = ShadowCastingMode.On;

            using var vsmScene = new VirtualShadowMapUnityCasterScene();
            int frame = Time.frameCount + 8000;
            try
            {
                VividUnityCasterEcsModule module = VividUnityCasterEcsModule.EnsureRegistered();
                RunPipelineFrameGateStep(++frame, vsmScene);
                RunPipelineFrameGateStep(++frame, vsmScene);

                int fallbackBefore = vsmScene.StaticFallbackEntryCount;
                uint valRevBefore = module.ValidationRevision;

                // Changing an unrelated Material must NOT bump VSM compatibility ValidationRevision.
                unrelatedMat.EnableKeyword("_ALPHATEST_ON");
                RunPipelineFrameGateStep(++frame, vsmScene);
                Assert.That(module.ValidationRevision, Is.EqualTo(valRevBefore),
                    "Unrelated material edit must not trigger VSM UnityCaster revalidation.");

                // Changing the tracked Material's _ALPHATEST_ON keyword must propagate via AssetRevisionBus,
                // bump ValidationRevision, and move the caster from rigid indirect to fallback entries.
                uint matEventBefore = module.MaterialAssetEventRevision;
                trackedMat.EnableKeyword("_ALPHATEST_ON");
                RunPipelineFrameGateStep(++frame, vsmScene);

                Assert.That(module.MaterialAssetEventRevision, Is.Not.EqualTo(matEventBefore));
                Assert.That(module.ValidationRevision, Is.GreaterThan(valRevBefore),
                    "Referenced material edit must trigger incremental VSM revalidation via AssetRevisionBus.");
                Assert.That(vsmScene.StaticFallbackEntryCount, Is.EqualTo(fallbackBefore + 1),
                    "Enabling _ALPHATEST_ON via AssetRevisionBus must reclassify caster onto DrawRenderer fallback.");
                Assert.That(vsmScene.StaticInvalidationCount, Is.GreaterThanOrEqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(cube);
                Object.DestroyImmediate(trackedMat);
                Object.DestroyImmediate(unrelatedMat);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }

        [Test]
        public void SteadyStateAndMovingUnityCasters_SceneEcsToVsmScene_AllocatesZeroManagedBytes()
        {
            Shader unlitShader = LoadVsmCompatibleUnlitShader();
            var mat = new Material(unlitShader);

            // > 64 rigid casters to exercise the parallel Burst ApplyTransformsParallelJob path.
            const int casterCount = 80;
            var cubes = new GameObject[casterCount];
            var transforms = new Transform[casterCount];
            var basePositions = new Vector3[casterCount];

            for (int i = 0; i < casterCount; i++)
            {
                GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"_UnitTest_Phase2C_ZeroGC_{i}";
                var pos = new Vector3((i % 10) * 2.5f, 1.0f, (i / 10) * 2.5f);
                go.transform.position = pos;
                var mr = go.GetComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.On;
                cubes[i] = go;
                transforms[i] = go.transform;
                basePositions[i] = pos;
            }

            using var vsmScene = new VirtualShadowMapUnityCasterScene();
            using var primitiveScene = new VividPrimitiveScene();
            int frame = Time.frameCount + 9000;
            try
            {
                VividUnityCasterEcsModule.EnsureRegistered();

                // Warmup steady state (all 80 cubes settled in StaticArchetype + PrimitiveScene synced).
                for (int w = 0; w < 16; w++)
                {
                    RunPipelineFrameGateStep(++frame, vsmScene);
                    vsmScene.SyncInvalidationSourcesToPrimitiveScene(primitiveScene);
                }

                // 1. Measure 64 steady frames: 0 B GC.
                _ = GC.GetAllocatedBytesForCurrentThread();
                long steadyBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 64; f++)
                {
                    RunPipelineFrameGateStep(++frame, vsmScene);
                    vsmScene.SyncInvalidationSourcesToPrimitiveScene(primitiveScene);
                }
                long steadyAllocated = GC.GetAllocatedBytesForCurrentThread() - steadyBefore;
                Assert.That(steadyAllocated, Is.Zero,
                    "64 steady frames of SceneECS + VSM UnityCasterScene + PrimitiveScene sync must allocate 0 B.");

                // Warmup moving state: promote all 80 cubes to DynamicArchetype and warm indirect + journal buffers.
                for (int w = 0; w < 8; w++)
                {
                    float offset = (w + 1) * 0.1f;
                    for (int i = 0; i < casterCount; i++)
                        transforms[i].position = basePositions[i] + new Vector3(offset, 0f, 0f);
                    RunPipelineFrameGateStep(++frame, vsmScene);
                    vsmScene.SyncInvalidationSourcesToPrimitiveScene(primitiveScene);
                }

                // 2. Measure 64 moving frames (80 rigid casters through parallel Burst Transform Fast Path): 0 B GC!
                long burstBefore = VividUnityCasterEcsModule.ActiveInstance.TotalBurstTransformUpdates;
                _ = GC.GetAllocatedBytesForCurrentThread();
                long movingBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 64; f++)
                {
                    float offset = (f + 10) * 0.05f;
                    for (int i = 0; i < casterCount; i++)
                        transforms[i].position = basePositions[i] + new Vector3(offset, 0f, 0f);
                    RunPipelineFrameGateStep(++frame, vsmScene);
                    vsmScene.SyncInvalidationSourcesToPrimitiveScene(primitiveScene);
                }
                long movingAllocated = GC.GetAllocatedBytesForCurrentThread() - movingBefore;
                long burstDelta = VividUnityCasterEcsModule.ActiveInstance.TotalBurstTransformUpdates - burstBefore;

                Assert.That(burstDelta, Is.GreaterThanOrEqualTo(casterCount * 64L),
                    "All 80 moving casters across 64 frames must execute through Burst SceneTransformFastPath.");
                Assert.That(movingAllocated, Is.Zero,
                    "64 frames of 80 moving rigid casters through Burst Transform Fast Path + VSM UnityCasterScene must allocate 0 B.");
            }
            finally
            {
                for (int i = 0; i < casterCount; i++)
                    Object.DestroyImmediate(cubes[i]);
                Object.DestroyImmediate(mat);
                VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();
            }
        }
    }
}
