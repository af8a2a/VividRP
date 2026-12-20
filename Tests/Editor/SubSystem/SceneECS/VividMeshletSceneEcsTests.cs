using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.SceneECS;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests.SubSystem.SceneECS
{
    public sealed class VividMeshletSceneEcsTests
    {
        private static Mesh CreateUnitCubeMesh(string name)
        {
            var mesh = new Mesh
            {
                name = name,
                vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, -0.5f),
                    new Vector3(0.5f, -0.5f, -0.5f),
                    new Vector3(0.5f, 0.5f, -0.5f),
                    new Vector3(-0.5f, 0.5f, -0.5f),
                    new Vector3(-0.5f, -0.5f, 0.5f),
                    new Vector3(0.5f, -0.5f, 0.5f),
                    new Vector3(0.5f, 0.5f, 0.5f),
                    new Vector3(-0.5f, 0.5f, 0.5f),
                },
                triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7 },
            };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Material CreateTestMaterial(string name)
        {
            Shader shader = Shader.Find("Hidden/InternalErrorShader");
            Assert.That(shader, Is.Not.Null);
            return new Material(shader) { name = name };
        }

        private static GameObject CreateMeshletObject(
            string name,
            Vector3 position,
            out Mesh mesh,
            out Material material,
            out VividMeshletCollectionAsset collection,
            out GPUDrivenMaterialProxy proxy,
            out MeshletRenderer meshletRenderer)
        {
            var go = new GameObject(name);
            go.hideFlags = HideFlags.HideAndDontSave;
            go.transform.position = position;

            mesh = CreateUnitCubeMesh(name + "_Mesh");
            material = CreateTestMaterial(name + "_Mat");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;

            meshletRenderer = go.AddComponent<MeshletRenderer>();
            meshletRenderer.CaptureSourceFromRenderer(mr);

            collection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
            collection.SourceSubmeshIndex = 0;
            proxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            meshletRenderer.SetMeshletCollections(new[] { collection });
            meshletRenderer.SetMaterialProxies(new[] { proxy });
            VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);
            return go;
        }

        [Test]
        public void PipelineFrameGate_SyncsMeshletLifecycle_IntoSceneWorldAndPrimitiveScene_Incrementally()
        {
            VividSceneEcsManager.EnsureInitialized();
            VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;
            database.SyncDirtyRenderers();

            Assert.IsTrue(
                ObjectDispatcherService.TryGetTypeChannelInfo(
                    typeof(MeshletRenderer),
                    out _,
                    out bool meshletNeedsScriptingArray,
                    out int meshletSubscribers),
                "MeshletRenderer ObjectDispatcher channel must be active.");
            Assert.IsFalse(meshletNeedsScriptingArray, "MeshletRenderer channel must use noScriptingArray: true.");
            Assert.GreaterOrEqual(meshletSubscribers, 1);

            GameObject go = null;
            Mesh mesh = null;
            Material mat = null;
            VividMeshletCollectionAsset collection = null;
            GPUDrivenMaterialProxy proxy = null;

            using var primitiveScene = new VividPrimitiveScene();
            using var bufferSet = new VividPrimitiveSceneBufferSet();
            var legacySceneData = new VividGPUDrivenSceneData();
            var adapter = new VividPrimitiveSceneAdapter();

            try
            {
                go = CreateMeshletObject(
                    "__Phase2B_LiveMeshlet",
                    new Vector3(2f, 3f, 4f),
                    out mesh,
                    out mat,
                    out collection,
                    out proxy,
                    out MeshletRenderer mr);
                EntityId id = mr.GetEntityId();

                // Frame 1: Initial full sync into VividPrimitiveScene.
                ObjectDispatcherService.BeginPipelineFrame(9101);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9101);
                    database.SyncDirtyRenderers();
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9101, false);
                    bufferSet.Upload(primitiveScene);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                SceneWorld world = VividSceneEcsManager.World;
                Assert.IsTrue(world.TryGetEntityByUnityId(id, out SceneEntity entity));
                Assert.IsTrue(world.TryGetArchetype(entity, out SceneArchetype initialArch));
                Assert.AreEqual(database.EcsModule.ActiveDynamicArchetype, initialArch);
                Assert.IsTrue(primitiveScene.TryGetHandle(id, out VividPrimitiveHandle handle));
                int fullResyncCountAfterInit = primitiveScene.GetStats().FullResyncCount;
                Assert.AreEqual(2f, primitiveScene.TransformTable[handle.Index].ObjectToWorldMatrix.c3.x, 1e-4f);

                // Frame 2: Pure Transform move -> ObjectDispatcher -> Burst Transform Fast Path -> Journal -> UpdateTransformFromSceneEcs!
                go.transform.position = new Vector3(15f, -4f, 9f);
                ObjectDispatcherService.BeginPipelineFrame(9102);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9102);
                    database.SyncDirtyRenderers();
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9102, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.AreEqual(fullResyncCountAfterInit, primitiveScene.GetStats().FullResyncCount,
                    "Transform move must use incremental ECS journal without triggering FullResync.");
                Assert.AreEqual(1, primitiveScene.TransformTable.DirtyPageCount);
                Assert.AreEqual(1, primitiveScene.PreviousTransformTable.DirtyPageCount);
                Assert.AreEqual(0, primitiveScene.DrawSectionTable.DirtyPageCount,
                    "Pure transform move must not dirty DrawSectionTable.");
                Assert.AreEqual(0, primitiveScene.GeometryTable.DirtyPageCount);
                Assert.AreEqual(0, primitiveScene.MaterialTable.DirtyPageCount);

                Assert.AreEqual(15f, primitiveScene.TransformTable[handle.Index].ObjectToWorldMatrix.c3.x, 1e-4f);
                Assert.AreEqual(2f, primitiveScene.PreviousTransformTable[handle.Index].PreviousObjectToWorldMatrix.c3.x, 1e-4f);

                SceneWorldTransform ecsWt = world.GetComponent<SceneWorldTransform>(entity);
                ScenePreviousWorldTransform ecsPrevWt = world.GetComponent<ScenePreviousWorldTransform>(entity);
                SceneMeshletInverseTransform ecsInv = world.GetComponent<SceneMeshletInverseTransform>(entity);
                SceneWorldBounds ecsWb = world.GetComponent<SceneWorldBounds>(entity);
                Assert.AreEqual(15f, ecsWt.LocalToWorld.c3.x, 1e-4f);
                Assert.AreEqual(2f, ecsPrevWt.PrevLocalToWorld.c3.x, 1e-4f);
                Assert.AreEqual(0u, ecsPrevWt.StationaryFrames);
                Assert.AreEqual(-15f, ecsInv.WorldToObject.c3.x, 1e-4f);
                Assert.AreEqual(14.5f, ecsWb.Min.x, 1e-4f);
                Assert.AreEqual(15.5f, ecsWb.Max.x, 1e-4f);
                bufferSet.Upload(primitiveScene);

                // Frame 3: Steady frame -> PrevLocalToWorld catches up and StationaryFrames advances to 1.
                ObjectDispatcherService.BeginPipelineFrame(9103);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9103);
                    database.SyncDirtyRenderers();
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9103, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                ecsPrevWt = world.GetComponent<ScenePreviousWorldTransform>(entity);
                Assert.AreEqual(15f, ecsPrevWt.PrevLocalToWorld.c3.x, 1e-4f);
                Assert.AreEqual(1u, ecsPrevWt.StationaryFrames);
                Assert.AreEqual(15f, primitiveScene.PreviousTransformTable[handle.Index].PreviousObjectToWorldMatrix.c3.x, 1e-4f);

                // Frame 4: Inter-frame disable (simulating Update() before Render()) must propagate incrementally!
                mr.enabled = false;
                ObjectDispatcherService.BeginPipelineFrame(9104);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9104);
                    database.SyncDirtyRenderers();
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9104, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.AreEqual(fullResyncCountAfterInit, primitiveScene.GetStats().FullResyncCount,
                    "Inter-frame disable must roll over into Frame N's incremental journal without triggering FullResync.");
                Assert.IsFalse(world.TryGetEntityByUnityId(id, out _));
                Assert.IsFalse(primitiveScene.TryGetHandle(id, out _));
            }
            finally
            {
                if (go != null)
                    Object.DestroyImmediate(go);
                if (proxy != null)
                    Object.DestroyImmediate(proxy);
                if (collection != null)
                    Object.DestroyImmediate(collection);
                if (mat != null)
                    Object.DestroyImmediate(mat);
                if (mesh != null)
                    Object.DestroyImmediate(mesh);
                ObjectDispatcherService.ForceSyncNow();
            }
        }

        [Test]
        public void BurstMeshletTransformFastPath_SerialAndParallel_ComputesInversePrevAndWpoBounds_AndShortCircuitsBitEqual()
        {
            const int count = 80; // > ParallelTransformBatchThreshold (64)
            using var world = new SceneWorld(128);
            using var module = new VividMeshletEcsModule();
            using var primitiveScene = new VividPrimitiveScene();

            var ids = new NativeArray<EntityId>(count, Allocator.TempJob);
            var initialMats = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
            var movedMats = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
            var serialIds = new NativeArray<EntityId>(8, Allocator.TempJob);
            var serialMats = new NativeArray<Matrix4x4>(8, Allocator.TempJob);
            var emptySections = Array.Empty<VividPrimitiveDrawSectionDescriptor>();

            try
            {
                world.BeginIngestionScope(1u);
                for (int i = 0; i < count; i++)
                {
                    EntityId id = EntityId.FromULong((ulong)(80000 + i));
                    ids[i] = id;
                    Matrix4x4 initM = Matrix4x4.TRS(new Vector3(i * 2f, 0f, 0f), Quaternion.identity, Vector3.one);
                    initialMats[i] = initM;

                    // Index 2 uses negative scale to verify FlipWindingOrder update in VividPrimitiveScene.
                    Vector3 movedScale = i == 2 ? new Vector3(-2f, 1f, 1f) : new Vector3(2f, 1f, 1f);
                    movedMats[i] = Matrix4x4.TRS(new Vector3(i * 2f + 10f, 3f, -2f), Quaternion.identity, movedScale);

                    bool isDeformable = (i % 3) == 2;
                    bool isStatic = (i % 3) == 0;
                    float wpo = isDeformable ? 0.5f : 0.0f;
                    var localBounds = new Bounds(Vector3.zero, Vector3.one);
                    Bounds worldBounds = VividMeshletRendererDatabase.TransformBounds(localBounds, initM);
                    if (wpo > 0.0f)
                        worldBounds.Expand(wpo * 2.0f);

                    var data = new VividMeshletRendererRenderData
                    {
                        meshletRendererEntityId = id,
                        objectToWorldMatrix = initM,
                        worldToObjectMatrix = initM.inverse,
                        localBounds = localBounds,
                        worldBounds = worldBounds,
                        worldPositionOffsetPadding = wpo,
                        cameraLayerMask = 1u,
                        renderingLayerMask = 1u,
                        shadowCastingMode = ShadowCastingMode.On,
                        motionVectorGenerationMode = MotionVectorGenerationMode.Object,
                        flags = VividMeshletRendererFlags.ActiveInHierarchy
                            | VividMeshletRendererFlags.Enabled
                            | VividMeshletRendererFlags.Valid
                            | VividMeshletRendererFlags.SourceRendererEnabled
                            | VividMeshletRendererFlags.CastShadows
                            | (isStatic ? VividMeshletRendererFlags.Static : VividMeshletRendererFlags.None),
                    };

                    var res = new VividMeshletRendererResources(null, null, null, null, null, null);
                    module.UpsertPrimitive(world, in data, in res, SceneEntityChangeFlags.Added);

                    VividPrimitiveHandle handle = primitiveScene.RegisterOrUpdate(new VividPrimitiveSourceDescriptor(
                        id,
                        initM,
                        initM.inverse,
                        worldBounds,
                        1u,
                        1u,
                        VividInstancePassMask.Main | VividInstancePassMask.Shadows,
                        VividPrimitiveFlags.Valid | VividPrimitiveFlags.ObjectMotion,
                        emptySections,
                        0u));
                    module.SetPrimitiveSlotBinding(world, id, handle);
                }
                world.EndIngestionScope();

                // Verify 3 low-cardinality archetypes populated accurately.
                Assert.IsTrue(world.TryGetEntityByUnityId(ids[0], out SceneEntity e0));
                Assert.IsTrue(world.TryGetEntityByUnityId(ids[1], out SceneEntity e1));
                Assert.IsTrue(world.TryGetEntityByUnityId(ids[2], out SceneEntity e2));
                Assert.IsTrue(world.TryGetArchetype(e0, out SceneArchetype a0) && a0 == module.ActiveStaticArchetype);
                Assert.IsTrue(world.TryGetArchetype(e1, out SceneArchetype a1) && a1 == module.ActiveDynamicArchetype);
                Assert.IsTrue(world.TryGetArchetype(e2, out SceneArchetype a2) && a2 == module.ActiveDeformableArchetype);

                // Bit-equal matrices must short-circuit with 0 journal appends!
                world.BeginIngestionScope(2u);
                int noop = module.ApplyMeshletTransformsDirect(world, ids, initialMats, 2u, syncDatabaseMirror: false);
                world.EndIngestionScope();
                Assert.AreEqual(0, noop);
                Assert.AreEqual(0, world.ChangeJournal.Count);

                // Serial Burst path (first 8 entities <= 64).
                for (int i = 0; i < 8; i++)
                {
                    serialIds[i] = ids[i];
                    serialMats[i] = movedMats[i];
                }
                world.BeginIngestionScope(3u);
                int serialUpdated = module.ApplyMeshletTransformsDirect(world, serialIds, serialMats, 3u, syncDatabaseMirror: false);
                world.EndIngestionScope();
                Assert.AreEqual(8, serialUpdated);

                // Parallel Burst path (all 80 entities > 64; first 8 already bit-equal -> exactly 72 updated).
                world.BeginIngestionScope(4u);
                int parallelUpdated = module.ApplyMeshletTransformsDirect(world, ids, movedMats, 4u, syncDatabaseMirror: false);
                world.EndIngestionScope();
                Assert.AreEqual(count - 8, parallelUpdated);

                // Verify inverse matrix, previous transform, WPO-expanded world bounds, and FlipWindingOrder.
                SceneWorldTransform wt2 = world.GetComponent<SceneWorldTransform>(e2);
                ScenePreviousWorldTransform prev2 = world.GetComponent<ScenePreviousWorldTransform>(e2);
                SceneMeshletInverseTransform inv2 = world.GetComponent<SceneMeshletInverseTransform>(e2);
                SceneWorldBounds wb2 = world.GetComponent<SceneWorldBounds>(e2);

                float4x4 prod = math.mul(wt2.LocalToWorld, inv2.WorldToObject);
                Assert.AreEqual(1f, prod.c0.x, 1e-4f);
                Assert.AreEqual(1f, prod.c1.y, 1e-4f);
                Assert.AreEqual(1f, prod.c2.z, 1e-4f);
                Assert.AreEqual(0f, prod.c3.x, 1e-4f);
                Assert.AreEqual(4f, prev2.PrevLocalToWorld.c3.x, 1e-4f);
                // Center (14, 3, -2), local extents (0.5, 0.5, 0.5) scaled by |-2,1,1| = (1, 0.5, 0.5) + WPO 0.5 => (1.5, 1.0, 1.0)
                Assert.AreEqual(12.5f, wb2.Min.x, 1e-4f);
                Assert.AreEqual(15.5f, wb2.Max.x, 1e-4f);
                Assert.AreEqual(2.0f, wb2.Min.y, 1e-4f);
                Assert.AreEqual(4.0f, wb2.Max.y, 1e-4f);

                Assert.IsTrue(primitiveScene.UpdateTransformFromSceneEcs(
                    ids[2],
                    VividPrimitiveHandle.Invalid,
                    in wt2.LocalToWorld,
                    in inv2.WorldToObject,
                    in wb2.Min,
                    in wb2.Max,
                    out VividPrimitiveHandle h2));
                Assert.IsTrue((primitiveScene.PrimitiveTable[h2.Index].Flags & VividPrimitiveFlags.FlipWindingOrder) != 0);

                // Advance stationary frames on next frame -> StationaryFrames == 1 and PrevLocalToWorld catches up.
                world.BeginIngestionScope(5u);
                module.AdvanceRecentlyMovedStationaryFrames(world, 5u);
                world.EndIngestionScope();
                ScenePreviousWorldTransform settled2 = world.GetComponent<ScenePreviousWorldTransform>(e2);
                Assert.AreEqual(1u, settled2.StationaryFrames);
                Assert.AreEqual(14f, settled2.PrevLocalToWorld.c3.x, 1e-4f);
            }
            finally
            {
                ids.Dispose();
                initialMats.Dispose();
                movedMats.Dispose();
                serialIds.Dispose();
                serialMats.Dispose();
            }
        }

        [Test]
        public void AssetRevisionBus_MeshDestruction_PropagatesTargetedResourcesChangedToBoundMeshletOnly()
        {
            VividSceneEcsManager.EnsureInitialized();
            VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;

            GameObject goA = null;
            GameObject goB = null;
            Mesh meshA = null;
            Mesh meshB = null;
            Material matA = null;
            Material matB = null;
            VividMeshletCollectionAsset colA = null;
            VividMeshletCollectionAsset colB = null;
            GPUDrivenMaterialProxy proxyA = null;
            GPUDrivenMaterialProxy proxyB = null;

            using var primitiveScene = new VividPrimitiveScene();
            var legacySceneData = new VividGPUDrivenSceneData();
            var adapter = new VividPrimitiveSceneAdapter();

            try
            {
                goA = CreateMeshletObject("__Phase2B_AssetA", Vector3.zero, out meshA, out matA, out colA, out proxyA, out MeshletRenderer mrA);
                goB = CreateMeshletObject("__Phase2B_AssetB", new Vector3(10f, 0f, 0f), out meshB, out matB, out colB, out proxyB, out MeshletRenderer mrB);
                EntityId idA = mrA.GetEntityId();
                EntityId idB = mrB.GetEntityId();

                // Initial sync
                ObjectDispatcherService.BeginPipelineFrame(9201);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9201);
                    database.SyncDirtyRenderers();
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9201, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                SceneWorld world = VividSceneEcsManager.World;
                Assert.IsTrue(world.TryGetEntityByUnityId(idA, out SceneEntity entityA));
                Assert.IsTrue(world.TryGetEntityByUnityId(idB, out SceneEntity entityB));
                uint depRevABefore = world.GetComponent<SceneMeshletRenderHeader>(entityA).AssetDependencyRevision;
                uint depRevBBefore = world.GetComponent<SceneMeshletRenderHeader>(entityB).AssetDependencyRevision;
                uint meshEventRevBefore = database.EcsModule.MeshAssetEventRevision;

                // Destroy meshA only -> AssetRevisionBus notifies VividMeshletEcsModule -> ONLY entityA gets ResourcesChanged!
                Object.DestroyImmediate(meshA);
                meshA = null;

                ObjectDispatcherService.BeginPipelineFrame(9202);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9202);
                    database.SyncDirtyRenderers();
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9202, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.AreNotEqual(meshEventRevBefore, database.EcsModule.MeshAssetEventRevision);
                Assert.AreNotEqual(depRevABefore, world.GetComponent<SceneMeshletRenderHeader>(entityA).AssetDependencyRevision);
                Assert.AreEqual(depRevBBefore, world.GetComponent<SceneMeshletRenderHeader>(entityB).AssetDependencyRevision,
                    "Unrelated MeshletRenderer B must not be dirtied when Mesh A is destroyed.");
                Assert.IsTrue(adapter.LastSyncCoveredResourceChange(idA));
                Assert.IsFalse(adapter.LastSyncCoveredResourceChange(idB));
            }
            finally
            {
                if (goA != null) Object.DestroyImmediate(goA);
                if (goB != null) Object.DestroyImmediate(goB);
                if (proxyA != null) Object.DestroyImmediate(proxyA);
                if (proxyB != null) Object.DestroyImmediate(proxyB);
                if (colA != null) Object.DestroyImmediate(colA);
                if (colB != null) Object.DestroyImmediate(colB);
                if (matA != null) Object.DestroyImmediate(matA);
                if (matB != null) Object.DestroyImmediate(matB);
                if (meshA != null) Object.DestroyImmediate(meshA);
                if (meshB != null) Object.DestroyImmediate(meshB);
                ObjectDispatcherService.ForceSyncNow();
            }
        }

        [Test]
        public void JournalGapDetection_MeshletPrimitive_ReconcilesFullEcsChunksWithoutDroppingChanges()
        {
            VividSceneEcsManager.EnsureInitialized();
            VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;

            GameObject goA = null;
            GameObject goB = null;
            Mesh meshA = null;
            Mesh meshB = null;
            Material matA = null;
            Material matB = null;
            VividMeshletCollectionAsset colA = null;
            VividMeshletCollectionAsset colB = null;
            GPUDrivenMaterialProxy proxyA = null;
            GPUDrivenMaterialProxy proxyB = null;

            using var primitiveScene = new VividPrimitiveScene();
            var legacySceneData = new VividGPUDrivenSceneData();
            var adapter = new VividPrimitiveSceneAdapter();

            try
            {
                goA = CreateMeshletObject("__Phase2B_GapA", new Vector3(1f, 0f, 0f), out meshA, out matA, out colA, out proxyA, out MeshletRenderer mrA);
                goB = CreateMeshletObject("__Phase2B_GapB", new Vector3(2f, 0f, 0f), out meshB, out matB, out colB, out proxyB, out MeshletRenderer mrB);
                EntityId idA = mrA.GetEntityId();
                EntityId idB = mrB.GetEntityId();

                // Frame 1: adapter syncs both A and B.
                ObjectDispatcherService.BeginPipelineFrame(9301);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9301);
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9301, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.IsTrue(primitiveScene.TryGetHandle(idA, out VividPrimitiveHandle hA));
                Assert.IsTrue(primitiveScene.TryGetHandle(idB, out _));

                // Frame 2 (adapter skipped!): move A and disable B.
                goA.transform.position = new Vector3(33f, 5f, -7f);
                mrB.enabled = false;
                ObjectDispatcherService.BeginPipelineFrame(9302);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9302);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                // Frame 3: clears Frame 2's unconsumed journal with 0 new changes; adapter must detect gap & full reconcile!
                ObjectDispatcherService.BeginPipelineFrame(9303);
                try
                {
                    ObjectDispatcherService.SyncPipelineFrame(9303);
                    adapter.Synchronize(primitiveScene, database, legacySceneData, false, false, 9303, false);
                }
                finally
                {
                    ObjectDispatcherService.EndPipelineFrame();
                }

                Assert.IsFalse(primitiveScene.TryGetHandle(idB, out _));
                Assert.IsTrue(primitiveScene.TryGetHandle(idA, out hA));
                Assert.AreEqual(33f, primitiveScene.TransformTable[hA.Index].ObjectToWorldMatrix.c3.x, 1e-4f);
            }
            finally
            {
                if (goA != null) Object.DestroyImmediate(goA);
                if (goB != null) Object.DestroyImmediate(goB);
                if (proxyA != null) Object.DestroyImmediate(proxyA);
                if (proxyB != null) Object.DestroyImmediate(proxyB);
                if (colA != null) Object.DestroyImmediate(colA);
                if (colB != null) Object.DestroyImmediate(colB);
                if (matA != null) Object.DestroyImmediate(matA);
                if (matB != null) Object.DestroyImmediate(matB);
                if (meshA != null) Object.DestroyImmediate(meshA);
                if (meshB != null) Object.DestroyImmediate(meshB);
                ObjectDispatcherService.ForceSyncNow();
            }
        }

        [Test]
        public void SteadyStateAndMovingMeshlets_SceneEcsToPrimitiveSceneSync_AllocatesZeroManagedBytes()
        {
            const int count = 80;
            using var world = new SceneWorld(128);
            using var module = new VividMeshletEcsModule();
            using var primitiveScene = new VividPrimitiveScene();
            using var bufferSet = new VividPrimitiveSceneBufferSet();
            var database = new VividMeshletRendererDatabase();
            var legacySceneData = new VividGPUDrivenSceneData();
            var adapter = new VividPrimitiveSceneAdapter();

            Mesh sharedMesh = CreateUnitCubeMesh("__Phase2B_ZeroGC_Mesh");
            Material sharedMat = CreateTestMaterial("__Phase2B_ZeroGC_Mat");
            VividMeshletCollectionAsset sharedCol = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
            sharedCol.SourceSubmeshIndex = 0;
            GPUDrivenMaterialProxy sharedProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            var sharedCols = new[] { sharedCol };
            var sharedProxies = new[] { sharedProxy };

            var objects = new List<GameObject>(count);
            var ids = new NativeArray<EntityId>(count, Allocator.TempJob);
            var matsA = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
            var matsB = new NativeArray<Matrix4x4>(count, Allocator.TempJob);

            try
            {
                world.BeginIngestionScope(1u);
                for (int i = 0; i < count; i++)
                {
                    var pos = new Vector3((i % 10) * 3f, 0f, (i / 10) * 3f);
                    var go = new GameObject($"__Phase2B_ZeroGC_{i}");
                    go.hideFlags = HideFlags.HideAndDontSave;
                    go.transform.position = pos;
                    go.AddComponent<MeshFilter>().sharedMesh = sharedMesh;
                    MeshRenderer mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = sharedMat;
                    MeshletRenderer meshletRenderer = go.AddComponent<MeshletRenderer>();
                    meshletRenderer.CaptureSourceFromRenderer(mr);
                    meshletRenderer.SetMeshletCollections(sharedCols);
                    meshletRenderer.SetMaterialProxies(sharedProxies);
                    objects.Add(go);

                    VividMeshletRendererRenderData data = database.UpdateRendererData(meshletRenderer);
                    database.TryGetRendererResources(meshletRenderer, out VividMeshletRendererResources res);

                    EntityId id = data.meshletRendererEntityId;
                    ids[i] = id;
                    matsA[i] = Matrix4x4.TRS(pos + new Vector3(0.5f, 0f, 0f), Quaternion.identity, Vector3.one);
                    matsB[i] = Matrix4x4.TRS(pos + new Vector3(-0.5f, 0.25f, 0f), Quaternion.identity, Vector3.one);

                    module.UpsertPrimitive(world, in data, in res, SceneEntityChangeFlags.Added);
                }
                world.EndIngestionScope();

                // Warmup adapter + GPU upload buffers + Burst parallel transform path + stationary advance.
                primitiveScene.BeginFrame(1);
                adapter.SynchronizeFromSceneEcs(primitiveScene, database, world, module, legacySceneData, false, false, false);
                bufferSet.Upload(primitiveScene);
                Assert.AreEqual(count, primitiveScene.GetStats().ActivePrimitiveCount);

                for (int w = 2; w <= 5; w++)
                {
                    world.BeginIngestionScope((uint)w);
                    module.ApplyMeshletTransformsDirect(world, ids, (w & 1) == 0 ? matsA : matsB, (uint)w, syncDatabaseMirror: false);
                    module.AdvanceRecentlyMovedStationaryFrames(world, (uint)w);
                    world.EndIngestionScope();

                    primitiveScene.BeginFrame(w);
                    adapter.SynchronizeFromSceneEcs(primitiveScene, database, world, module, legacySceneData, false, false, false);
                    bufferSet.Upload(primitiveScene);
                }

                // Settle one steady frame before measuring steady state.
                world.BeginIngestionScope(6u);
                module.AdvanceRecentlyMovedStationaryFrames(world, 6u);
                world.EndIngestionScope();
                primitiveScene.BeginFrame(6);
                adapter.SynchronizeFromSceneEcs(primitiveScene, database, world, module, legacySceneData, false, false, false);
                bufferSet.Upload(primitiveScene);

                int fullResyncBeforeMeasure = primitiveScene.GetStats().FullResyncCount;

                // 1) 64 steady frames (0 changes) -> 0 B GC!
                long steadyBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 10; f < 74; f++)
                {
                    world.BeginIngestionScope((uint)f);
                    module.AdvanceRecentlyMovedStationaryFrames(world, (uint)f);
                    world.EndIngestionScope();

                    primitiveScene.BeginFrame(f);
                    adapter.SynchronizeFromSceneEcs(primitiveScene, database, world, module, legacySceneData, false, false, false);
                    bufferSet.Upload(primitiveScene);
                }
                long steadyAlloc = GC.GetAllocatedBytesForCurrentThread() - steadyBefore;
                Assert.AreEqual(0L, steadyAlloc, "64 steady frames of SceneECS -> VividPrimitiveScene sync & upload must allocate 0 B.");

                // 2) 64 moving-primitive frames (80 primitives parallel Burst Transform Fast Path + journal + upload) -> 0 B GC!
                long movingBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int f = 100; f < 164; f++)
                {
                    world.BeginIngestionScope((uint)f);
                    module.ApplyMeshletTransformsDirect(world, ids, (f & 1) == 0 ? matsA : matsB, (uint)f, syncDatabaseMirror: false);
                    module.AdvanceRecentlyMovedStationaryFrames(world, (uint)f);
                    world.EndIngestionScope();

                    primitiveScene.BeginFrame(f);
                    adapter.SynchronizeFromSceneEcs(primitiveScene, database, world, module, legacySceneData, false, false, false);
                    bufferSet.Upload(primitiveScene);
                }
                long movingAlloc = GC.GetAllocatedBytesForCurrentThread() - movingBefore;
                Assert.AreEqual(0L, movingAlloc, "64 moving-primitive frames (80 meshlets parallel Burst + journal + GPU upload) must allocate 0 B.");
                Assert.AreEqual(fullResyncBeforeMeasure, primitiveScene.GetStats().FullResyncCount);
            }
            finally
            {
                ids.Dispose();
                matsA.Dispose();
                matsB.Dispose();
                for (int i = 0; i < objects.Count; i++)
                    Object.DestroyImmediate(objects[i]);
                Object.DestroyImmediate(sharedProxy);
                Object.DestroyImmediate(sharedCol);
                Object.DestroyImmediate(sharedMat);
                Object.DestroyImmediate(sharedMesh);
                ObjectDispatcherService.ForceSyncNow();
            }
        }
    }
}
