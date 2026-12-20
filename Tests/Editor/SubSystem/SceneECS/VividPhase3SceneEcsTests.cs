using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.Particle;
using VividRP.Runtime.RenderPass.Core;
using VividRP.Runtime.SceneECS;
using VividRP.Runtime.SubSystem.Decal;
using VividRP.Runtime.VirtualShadowMap;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public sealed class VividPhase3SceneEcsTests
    {
        private static void RunPipelineGate(int frameIndex)
        {
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            try
            {
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
            }
            finally
            {
                ObjectDispatcherService.EndPipelineFrame();
            }
        }

        private static void RunDecalPipelineGate(int frameIndex, VividDecalScene decalScene)
        {
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            try
            {
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
                decalScene.SyncToGpu(bindlessContainer: null);
            }
            finally
            {
                ObjectDispatcherService.EndPipelineFrame();
            }
        }

        private static int RunLocalFogPipelineGate(int frameIndex, SceneLocalFogVolumeData[] scratch, in float3 camPos)
        {
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            try
            {
                ObjectDispatcherService.SyncPipelineFrame(frameIndex);
                int c = VividEnvironmentEcsModule.CollectLocalFogVolumeData(null, scratch, scratch.Length);
                for (int i = 0; i < c; i++)
                    _ = scratch[i].BuildGpuInstance(in camPos);
                return c;
            }
            finally
            {
                ObjectDispatcherService.EndPipelineFrame();
            }
        }

        [Test]
        public void DecalProjector_SceneEcsModule_TracksTransformAndPropertiesWithZeroSteadyGC()
        {
            var go = new GameObject("_UnitTest_Phase3_Decal");
            go.transform.position = new Vector3(3f, 1.5f, -4f);
            go.transform.rotation = Quaternion.Euler(10f, 35f, 0f);
            var projector = go.AddComponent<DecalProjector>();
            var mat = ScriptableObject.CreateInstance<VividDecalMaterial>();
            projector.Material = mat;
            projector.Size = new Vector3(2f, 3f, 1.5f);
            projector.DrawOrder = 7;
            projector.Opacity = 0.8f;

            using var decalScene = new VividDecalScene(staticCapacity: 64, runtimeRingCapacity: 64, initialMaterialCapacity: 16);
            int frame = Time.frameCount + 11000;
            try
            {
                VividDecalEcsModule module = VividDecalEcsModule.EnsureRegistered();
                decalScene.BindSceneEcs(module);

                RunDecalPipelineGate(++frame, decalScene);

                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(DecalProjector), out _, out bool needsScripting, out _), Is.True);
                Assert.That(needsScripting, Is.False, "DecalProjector channel must use noScriptingArray=true.");
                Assert.That(ObjectDispatcherService.GetStats().ScriptingArrayTypeChannelCount, Is.Zero);
                Assert.That(decalScene.ActiveStaticCount, Is.GreaterThanOrEqualTo(1));

                // Move DecalProjector purely via Transform -> ObjectDispatcher -> Burst SceneTransformFastPath.
                long burstBefore = module.TotalBurstTransformUpdates;
                go.transform.position = new Vector3(11f, 2.5f, -4f);
                RunDecalPipelineGate(++frame, decalScene);

                Assert.That(module.TotalBurstTransformUpdates, Is.GreaterThan(burstBefore),
                    "DecalProjector movement must flow through Burst SceneTransformFastPath.");
                SceneWorld world = module.BoundWorld;
                Assert.That(world.TryGetEntityByUnityId(projector.GetEntityId(), out SceneEntity entity), Is.True);
                SceneWorldTransform wt = world.GetComponent<SceneWorldTransform>(entity);
                Assert.That(wt.LocalToWorld.c3.xyz.x, Is.EqualTo(11f).Within(1e-4f));

                // Property setter marks dirty & updates SceneDecalData.
                projector.DrawOrder = 42;
                RunDecalPipelineGate(++frame, decalScene);
                Assert.That(world.GetComponent<SceneDecalData>(entity).DrawOrder, Is.EqualTo(42));

                // Steady-state 64 frames: 0 B GC.
                for (int w = 0; w < 8; w++)
                    RunDecalPipelineGate(++frame, decalScene);

                _ = GC.GetAllocatedBytesForCurrentThread();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 0; f < 64; f++)
                    RunDecalPipelineGate(++frame, decalScene);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero,
                    "64 steady frames of SceneECS DecalProjector SyncToGpu must allocate 0 B.");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(mat);
                if (VividDecalEcsModule.ActiveInstance != null)
                    RunPipelineGate(++frame);
            }
        }

        [Test]
        public void LocalFogVolume_SceneEcsModule_MatchesGpuPackingAndMovesViaBurstWithZeroGC()
        {
            var sphereGo = new GameObject("_UnitTest_Phase3_LfvSphere");
            sphereGo.transform.position = new Vector3(5f, 2f, 9f);
            sphereGo.transform.localScale = new Vector3(2f, 2f, 2f);
            var sphereVol = sphereGo.AddComponent<VividLocalFogVolume>();
            sphereVol.shape = VividLocalFogVolumeShape.Sphere;
            sphereVol.radialFogExtinction = 0.75f;
            sphereVol.heightFogExtinction = 0.35f;
            sphereVol.fogAlbedo = new Color(0.8f, 0.7f, 0.6f, 1.0f);
            sphereVol.fogPhaseG = 0.4f;
            sphereVol.MarkDirty();

            var boxGo = new GameObject("_UnitTest_Phase3_LfvBox");
            boxGo.transform.position = new Vector3(-6f, 4f, 12f);
            boxGo.transform.rotation = Quaternion.Euler(15f, 45f, -20f);
            boxGo.transform.localScale = new Vector3(1.5f, 2.0f, 0.75f);
            var boxVol = boxGo.AddComponent<VividLocalFogVolume>();
            boxVol.shape = VividLocalFogVolumeShape.Box;
            boxVol.boxSize = new Vector3(12f, 6f, 8f);
            boxVol.boxEdgeFade = 0.35f;
            boxVol.radialFogExtinction = 1.2f;
            boxVol.fogSortPriority = 3;
            boxVol.MarkDirty();

            var scratch = new SceneLocalFogVolumeData[32];
            var camPos = new Vector3(1f, 2f, 3f);
            var camPosF3 = new float3(camPos.x, camPos.y, camPos.z);
            int frame = Time.frameCount + 12000;
            try
            {
                VividEnvironmentEcsModule module = VividEnvironmentEcsModule.EnsureRegistered();
                RunPipelineGate(++frame);

                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(VividLocalFogVolume), out _, out bool needsScripting, out _), Is.True);
                Assert.That(needsScripting, Is.False, "VividLocalFogVolume channel must use noScriptingArray=true.");

                SceneWorld world = module.BoundWorld;
                Assert.That(world.TryGetEntityByUnityId(sphereVol.GetEntityId(), out SceneEntity sphereEntity), Is.True);
                Assert.That(world.TryGetEntityByUnityId(boxVol.GetEntityId(), out SceneEntity boxEntity), Is.True);

                // Verify unmanaged ECS packing matches managed PackGpuInstance cleanly for both Sphere & oriented Box.
                SceneLocalFogVolumeData sphereData = world.GetComponent<SceneLocalFogVolumeData>(sphereEntity);
                VividLocalFogVolumeGpuInstance ecsSphereGpu = sphereData.BuildGpuInstance(in camPosF3);
                VividLocalFogVolumeGpuInstance managedSphereGpu = sphereVol.PackGpuInstance(camPos);
                Assert.That(ecsSphereGpu.data0X, Is.EqualTo(managedSphereGpu.data0X));
                Assert.That(ecsSphereGpu.data0W, Is.EqualTo(managedSphereGpu.data0W));
                Assert.That(ecsSphereGpu.data2X, Is.EqualTo(managedSphereGpu.data2X));
                Assert.That(ecsSphereGpu.data2Z, Is.EqualTo(managedSphereGpu.data2Z));

                SceneLocalFogVolumeData boxData = world.GetComponent<SceneLocalFogVolumeData>(boxEntity);
                VividLocalFogVolumeGpuInstance ecsBoxGpu = boxData.BuildGpuInstance(in camPosF3);
                VividLocalFogVolumeGpuInstance managedBoxGpu = boxVol.PackGpuInstance(camPos);
                Assert.That(ecsBoxGpu.data0W, Is.EqualTo(managedBoxGpu.data0W));
                Assert.That(ecsBoxGpu.data1W, Is.EqualTo(managedBoxGpu.data1W));
                Assert.That(math.asfloat(ecsBoxGpu.data3X), Is.EqualTo(math.asfloat(managedBoxGpu.data3X)).Within(1e-4f));
                Assert.That(math.asfloat(ecsBoxGpu.data3Y), Is.EqualTo(math.asfloat(managedBoxGpu.data3Y)).Within(1e-4f));
                Assert.That(math.asfloat(ecsBoxGpu.data3Z), Is.EqualTo(math.asfloat(managedBoxGpu.data3Z)).Within(1e-4f));

                // Move boxGo through Burst SceneTransformFastPath and verify SceneLocalFogVolumeData updates in-place.
                long burstBefore = module.TotalBurstTransformUpdates;
                boxGo.transform.position = new Vector3(22f, 4f, 12f);
                RunPipelineGate(++frame);
                Assert.That(module.TotalBurstTransformUpdates, Is.GreaterThan(burstBefore));
                SceneLocalFogVolumeData movedBoxData = world.GetComponent<SceneLocalFogVolumeData>(boxEntity);
                Assert.That(movedBoxData.WorldPosition.x, Is.EqualTo(22f).Within(1e-4f));

                // Measure 64 steady frames of CollectLocalFogVolumeData + BuildGpuInstance inside pipeline gate: 0 B GC!
                for (int w = 0; w < 8; w++)
                    _ = RunLocalFogPipelineGate(++frame, scratch, in camPosF3);

                _ = GC.GetAllocatedBytesForCurrentThread();
                long before = GC.GetAllocatedBytesForCurrentThread();
                int collectedTotal = 0;
                for (int f = 0; f < 64; f++)
                    collectedTotal += RunLocalFogPipelineGate(++frame, scratch, in camPosF3);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero,
                    "64 steady frames of SceneECS LocalFogVolume collection + packing must allocate 0 B.");
                Assert.That(collectedTotal, Is.GreaterThanOrEqualTo(64 * 2));
            }
            finally
            {
                Object.DestroyImmediate(sphereGo);
                Object.DestroyImmediate(boxGo);
                if (VividEnvironmentEcsModule.ActiveInstance != null)
                    RunPipelineGate(++frame);
            }
        }

        [Test]
        public void ParticleColliderAndWindZone_LazyActivation_EntityIdOnly_AndBurstTransformSync()
        {
            VividParticleColliderRegistry.ClearForTests();
            VividParticleWindZoneRegistry.ClearForTests();

            // Verify lazy dormancy before any particle system requests colliders/wind zones.
            Assert.That(VividParticleColliderEcsModule.IsRegistered, Is.False);
            Assert.That(VividParticleWindZoneEcsModule.IsRegistered, Is.False);
            Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(typeof(SphereCollider), out _, out _, out _), Is.False);
            Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(typeof(WindZone), out _, out _, out _), Is.False);

            var colGo = new GameObject("_UnitTest_Phase3_ParticleCollider");
            colGo.transform.position = new Vector3(1f, 2f, 3f);
            var sphere = colGo.AddComponent<SphereCollider>();
            sphere.radius = 1.5f;

            var wzGo = new GameObject("_UnitTest_Phase3_ParticleWindZone");
            wzGo.transform.position = new Vector3(-2f, 0f, 4f);
            var windZone = wzGo.AddComponent<WindZone>();
            windZone.windMain = 5.0f;

            try
            {
                // Lazy activation on first Prepare().
                Assert.That(VividParticleColliderRegistry.Prepare(), Is.True);
                Assert.That(VividParticleWindZoneRegistry.Prepare(), Is.True);
                Assert.That(VividParticleColliderRegistry.discoveryCount, Is.EqualTo(1));
                Assert.That(VividParticleWindZoneRegistry.discoveryCount, Is.EqualTo(1));

                // All newly activated channels MUST be EntityId-only (noScriptingArray: true).
                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(typeof(SphereCollider), out _, out bool sphereScripting, out _), Is.True);
                Assert.That(sphereScripting, Is.False);
                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(typeof(BoxCollider), out _, out bool boxScripting, out _), Is.True);
                Assert.That(boxScripting, Is.False);
                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(typeof(CapsuleCollider), out _, out bool capScripting, out _), Is.True);
                Assert.That(capScripting, Is.False);
                Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(typeof(WindZone), out _, out bool wzScripting, out _), Is.True);
                Assert.That(wzScripting, Is.False);
                Assert.That(ObjectDispatcherService.GetStats().ScriptingArrayTypeChannelCount, Is.Zero,
                    "Particle Collider and WindZone activation must keep ScriptingArrayTypeChannelCount == 0.");

                // Steady Prepare() returns false without bumping version and allocates 0 B.
                int colVer = VividParticleColliderRegistry.version;
                int wzVer = VividParticleWindZoneRegistry.version;
                Assert.That(VividParticleColliderRegistry.Prepare(), Is.False);
                Assert.That(VividParticleWindZoneRegistry.Prepare(), Is.False);
                Assert.That(VividParticleColliderRegistry.version, Is.EqualTo(colVer));
                Assert.That(VividParticleWindZoneRegistry.version, Is.EqualTo(wzVer));

                _ = GC.GetAllocatedBytesForCurrentThread();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                {
                    VividParticleColliderRegistry.Prepare();
                    VividParticleWindZoneRegistry.Prepare();
                }
                long steadyAlloc = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(steadyAlloc, Is.Zero,
                    "64 steady frames of Particle Collider + WindZone Prepare() must allocate 0 B.");

                // Incremental property + transform updates propagate without re-discovery.
                sphere.radius = 4.25f;
                colGo.transform.position = new Vector3(9f, 2f, 3f);
                windZone.windMain = 14.0f;
                wzGo.transform.position = new Vector3(12f, 0f, 4f);

                Assert.That(VividParticleColliderRegistry.Prepare(), Is.True);
                Assert.That(VividParticleWindZoneRegistry.Prepare(), Is.True);
                Assert.That(VividParticleColliderRegistry.discoveryCount, Is.EqualTo(1));
                Assert.That(VividParticleWindZoneRegistry.discoveryCount, Is.EqualTo(1));
                Assert.That(VividParticleColliderRegistry.version, Is.EqualTo(colVer + 1));
                Assert.That(VividParticleWindZoneRegistry.version, Is.EqualTo(wzVer + 1));

                SceneWorld world = VividSceneEcsManager.World;
                Assert.That(world.TryGetEntityByUnityId(sphere.GetEntityId(), out SceneEntity colEntity), Is.True);
                SceneParticleColliderData colData = world.GetComponent<SceneParticleColliderData>(colEntity);
                Assert.That(colData.WorldCollider.Radius, Is.EqualTo(4.25f).Within(1e-4f));
                Assert.That(colData.WorldCollider.Center.x, Is.EqualTo(9f).Within(1e-4f));

                Assert.That(world.TryGetEntityByUnityId(windZone.GetEntityId(), out SceneEntity wzEntity), Is.True);
                SceneParticleWindZoneData wzData = world.GetComponent<SceneParticleWindZoneData>(wzEntity);
                Assert.That(wzData.WindZone.WindMain, Is.EqualTo(14.0f).Within(1e-4f));
                Assert.That(wzData.WindZone.Position.x, Is.EqualTo(12f).Within(1e-4f));
            }
            finally
            {
                Object.DestroyImmediate(colGo);
                Object.DestroyImmediate(wzGo);
                VividParticleColliderRegistry.ClearForTests();
                VividParticleWindZoneRegistry.ClearForTests();
            }
        }

        [Test]
        public void ReferencedPathTracingValidation_SharesUnityCasterChannelsWithoutDuplicates()
        {
            ulong hashBefore = ReferencedPathTracingSceneSignatureUtility.Resolve();

            Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                typeof(MeshRenderer), out _, out bool mrScripting, out int mrSubscribers), Is.True);
            Assert.That(mrScripting, Is.False);
            Assert.That(mrSubscribers, Is.EqualTo(1),
                "MeshRenderer must have a single SceneECS owner (VividUnityCasterEcsModule), not duplicate PathTracing trackers.");

            Assert.That(ObjectDispatcherService.TryGetTypeChannelInfo(
                typeof(SkinnedMeshRenderer), out _, out bool smrScripting, out int smrSubscribers), Is.True);
            Assert.That(smrScripting, Is.False);
            Assert.That(smrSubscribers, Is.EqualTo(1),
                "SkinnedMeshRenderer must have a single SceneECS owner (VividUnityCasterEcsModule).");

            // Even a non-shadow-casting MeshRenderer must still change the PathTracing scene signature.
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "_UnitTest_Phase3_PTNonShadowCube";
            var mr = cube.GetComponent<MeshRenderer>();
            mr.shadowCastingMode = ShadowCastingMode.Off;
            try
            {
                ulong hashWithCube = ReferencedPathTracingSceneSignatureUtility.Resolve();
                Assert.That(hashWithCube, Is.Not.EqualTo(hashBefore),
                    "PathTracing signature must observe newly created renderers (including ShadowCastingMode.Off) via shared SceneECS channel.");
            }
            finally
            {
                Object.DestroyImmediate(cube);
            }

            ulong hashAfterDestroy = ReferencedPathTracingSceneSignatureUtility.Resolve();
            Assert.That(hashAfterDestroy, Is.EqualTo(hashBefore),
                "PathTracing signature must return to baseline after renderer destruction.");
        }
    }
}
