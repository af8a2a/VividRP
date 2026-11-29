using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using VividRP.Editor.GPUDriven;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.PrimitiveScene;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public class VividMeshletRendererDatabaseTests
    {
        private static readonly MethodInfo s_TerrainLateUpdateMethod =
            typeof(VividTerrain).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);

        [SetUp]
        public void SetUp()
        {
            VividMeshletRendererDatabase.instance.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            VividMeshletRendererDatabase.instance.Clear();
        }

        [Test]
        public void OnEnable_RegistersRendererData_WithoutCapturedSource()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_Database", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();

                Assert.That(VividMeshletRendererDatabase.instance.rendererCount, Is.EqualTo(1));
                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out var trackedData), Is.True);
                Assert.That(trackedData.meshletRendererEntityId, Is.EqualTo(meshletRenderer.GetEntityId()));
                Assert.That(trackedData.sourceRendererEntityId, Is.EqualTo(EntityId.None));
                Assert.That(trackedData.sourceMeshEntityId, Is.EqualTo(EntityId.None));
                Assert.That(trackedData.subMeshCount, Is.Zero);
                Assert.That(trackedData.materialCount, Is.Zero);
                Assert.That(trackedData.cameraLayerMask, Is.EqualTo(1u));
                Assert.That((trackedData.flags & VividMeshletRendererFlags.Enabled) != 0, Is.True);
                Assert.That((trackedData.flags & VividMeshletRendererFlags.Valid) != 0, Is.False);
            }
            finally
            {
                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void Revisions_TrackStructureResourceAndInstanceChanges()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;
            VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;

            try
            {
                uint structureBeforeRegistration = database.StructureRevision;
                uint resourceBeforeRegistration = database.ResourceRevision;
                uint instanceBeforeRegistration = database.InstanceRevision;

                gameObject = CreateMeshRendererObject("MeshletRenderer_Revisions", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();

                Assert.That(database.StructureRevision, Is.Not.EqualTo(structureBeforeRegistration));
                Assert.That(database.ResourceRevision, Is.Not.EqualTo(resourceBeforeRegistration));
                Assert.That(database.InstanceRevision, Is.Not.EqualTo(instanceBeforeRegistration));

                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());
                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                meshletCollection.SourceSubmeshIndex = 0;
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });

                uint structureBeforeResourceUpdate = database.StructureRevision;
                uint resourceBeforeResourceUpdate = database.ResourceRevision;
                uint instanceBeforeResourceUpdate = database.InstanceRevision;
                database.UpdateRendererData(meshletRenderer);

                Assert.That(database.StructureRevision, Is.EqualTo(structureBeforeResourceUpdate));
                Assert.That(database.ResourceRevision, Is.Not.EqualTo(resourceBeforeResourceUpdate));
                Assert.That(database.InstanceRevision, Is.Not.EqualTo(instanceBeforeResourceUpdate));

                uint structureBeforeTransformUpdate = database.StructureRevision;
                uint resourceBeforeTransformUpdate = database.ResourceRevision;
                uint instanceBeforeTransformUpdate = database.InstanceRevision;
                gameObject.transform.position = Vector3.one;
                database.UpdateRendererTransformData(meshletRenderer);

                Assert.That(database.StructureRevision, Is.EqualTo(structureBeforeTransformUpdate));
                Assert.That(database.ResourceRevision, Is.EqualTo(resourceBeforeTransformUpdate));
                Assert.That(database.InstanceRevision, Is.Not.EqualTo(instanceBeforeTransformUpdate));

                uint structureBeforeRemoval = database.StructureRevision;
                uint resourceBeforeRemoval = database.ResourceRevision;
                uint instanceBeforeRemoval = database.InstanceRevision;
                database.UnregisterRenderer(meshletRenderer);

                Assert.That(database.StructureRevision, Is.Not.EqualTo(structureBeforeRemoval));
                Assert.That(database.ResourceRevision, Is.Not.EqualTo(resourceBeforeRemoval));
                Assert.That(database.InstanceRevision, Is.Not.EqualTo(instanceBeforeRemoval));
            }
            finally
            {
                if (materialProxy != null)
                    Object.DestroyImmediate(materialProxy);
                if (meshletCollection != null)
                    Object.DestroyImmediate(meshletCollection);

                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void PrimitiveChangeJournal_RemoveThenRegisterKeepsFinalAddedState()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;
            var changes = new List<VividMeshletRendererChange>();

            try
            {
                database.ConsumePrimitiveChanges(changes, out bool initialFullResync);
                Assert.That(initialFullResync, Is.True);

                gameObject = CreateMeshRendererObject("MeshletRenderer_JournalReAdd", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                database.UnregisterRenderer(meshletRenderer);
                database.UpdateRendererData(meshletRenderer);

                database.ConsumePrimitiveChanges(changes, out bool requiresFullResync);

                Assert.That(requiresFullResync, Is.False);
                Assert.That(changes, Has.Count.EqualTo(1));
                Assert.That(changes[0].EntityId, Is.EqualTo(meshletRenderer.GetEntityId()));
                Assert.That((changes[0].Flags & VividMeshletRendererChangeFlags.Added) != 0, Is.True);
                Assert.That((changes[0].Flags & VividMeshletRendererChangeFlags.Removed) != 0, Is.False);
                Assert.That((changes[0].Flags & VividMeshletRendererChangeFlags.Resources) != 0, Is.True);
            }
            finally
            {
                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void PrimitiveChangeJournal_ClearRequestsFullReconciliation()
        {
            VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;
            var changes = new List<VividMeshletRendererChange>();
            database.ConsumePrimitiveChanges(changes, out _);

            database.Clear();
            database.ConsumePrimitiveChanges(changes, out bool requiresFullResync);

            Assert.That(requiresFullResync, Is.True);
            Assert.That(changes, Is.Empty);
        }

        [Test]
        public void Clear_InvalidatesAuthorPrimitiveHandle()
        {
            var gameObject = new GameObject("MeshletRenderer_ClearHandle");
            try
            {
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.NotifyPrimitiveHandleAssigned(new VividPrimitiveHandle(2, 3u, 4u));

                VividMeshletRendererDatabase.instance.Clear();

                Assert.That(meshletRenderer.primitiveHandle.IsValid, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }

        [Test]
        public void UpdateRendererData_CapturesResources_WhenSourceWasExplicitlyCaptured()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_ValidBinding", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());

                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                meshletCollection.SourceSubmeshIndex = 0;

                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out var trackedData), Is.True);
                Assert.That(trackedData.sourceRendererEntityId, Is.EqualTo(EntityId.None));
                Assert.That(trackedData.sourceMeshEntityId, Is.EqualTo(mesh.GetEntityId()));
                Assert.That((trackedData.flags & VividMeshletRendererFlags.Valid) != 0, Is.True);
                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var trackedResources), Is.True);
                Assert.That(trackedResources.MeshletRenderer, Is.SameAs(meshletRenderer));
                Assert.That(trackedResources.SourceRenderer, Is.Null);
                Assert.That(trackedResources.SourceMesh, Is.SameAs(mesh));
                Assert.That(trackedResources.SharedMaterials, Has.Length.EqualTo(1));
                Assert.That(trackedResources.SharedMaterials[0], Is.SameAs(material));
                Assert.That(trackedResources.MeshletCollections, Has.Length.EqualTo(1));
                Assert.That(trackedResources.MeshletCollections[0], Is.SameAs(meshletCollection));
                Assert.That(trackedResources.MaterialProxies, Has.Length.EqualTo(1));
                Assert.That(trackedResources.MaterialProxies[0], Is.SameAs(materialProxy));
            }
            finally
            {
                if (materialProxy != null)
                {
                    Object.DestroyImmediate(materialProxy);
                }

                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }

                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void UpdateRendererData_PreservesSourceMaterials_WhenMeshRendererWasRemoved()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_RendererlessResources", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());

                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                meshletCollection.SourceSubmeshIndex = 0;

                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                MeshletRendererEditorUtility.TakeOverAndRemoveSourceMeshRenderer(meshletRenderer);
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out var trackedData), Is.True);
                Assert.That(trackedData.sourceRendererEntityId, Is.EqualTo(EntityId.None));
                Assert.That((trackedData.flags & VividMeshletRendererFlags.SourceRendererEnabled) != 0, Is.True);
                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var trackedResources), Is.True);
                Assert.That(trackedResources.SourceRenderer, Is.Null);
                Assert.That(trackedResources.SharedMaterials, Has.Length.EqualTo(1));
                Assert.That(trackedResources.SharedMaterials[0], Is.SameAs(material));
            }
            finally
            {
                if (materialProxy != null)
                {
                    Object.DestroyImmediate(materialProxy);
                }

                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }

                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void MeshletRenderer_DoesNotDeclareLateUpdate()
        {
            MethodInfo lateUpdate = typeof(MeshletRenderer).GetMethod(
                "LateUpdate",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(lateUpdate, Is.Null);
        }

        [Test]
        public void SyncDirtyRenderers_RefreshesTrackedMatricesAndBounds_WhenTransformChanges()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_CentralSync", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());

                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                meshletCollection.SourceSubmeshIndex = 0;
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out var beforeData), Is.True);

                gameObject.transform.position = new Vector3(4.0f, 2.0f, -1.0f);
                VividMeshletRendererDatabase.instance.SyncDirtyRenderers();

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out var afterData), Is.True);
                Assert.That(afterData.objectToWorldMatrix.m03, Is.EqualTo(4.0f).Within(0.0001f));
                Assert.That(afterData.objectToWorldMatrix.m13, Is.EqualTo(2.0f).Within(0.0001f));
                Assert.That(afterData.objectToWorldMatrix.m23, Is.EqualTo(-1.0f).Within(0.0001f));
                Assert.That(afterData.worldBounds.center, Is.Not.EqualTo(beforeData.worldBounds.center));
                Assert.That(afterData.worldBounds.center.x, Is.EqualTo(4.5f).Within(0.0001f));
                Assert.That(afterData.worldBounds.center.y, Is.EqualTo(2.5f).Within(0.0001f));
                Assert.That(afterData.worldBounds.center.z, Is.EqualTo(-1.0f).Within(0.0001f));
            }
            finally
            {
                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }

                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void SyncDirtyRenderers_RefreshesTrackedMatricesAndBounds_WhenParentTransformChanges()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject parent = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                parent = new GameObject("MeshletRenderer_Parent");
                gameObject = CreateMeshRendererObject("MeshletRenderer_Child", out mesh, out material);
                gameObject.transform.SetParent(parent.transform, false);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());

                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                meshletCollection.SourceSubmeshIndex = 0;
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                uint beforeResourceRevision = VividMeshletRendererDatabase.instance.ResourceRevision;
                parent.transform.position = new Vector3(10.0f, -3.0f, 7.0f);
                VividMeshletRendererDatabase.instance.SyncDirtyRenderers();

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out var afterData), Is.True);
                Assert.That(afterData.objectToWorldMatrix.m03, Is.EqualTo(10.0f).Within(0.0001f));
                Assert.That(afterData.objectToWorldMatrix.m13, Is.EqualTo(-3.0f).Within(0.0001f));
                Assert.That(afterData.objectToWorldMatrix.m23, Is.EqualTo(7.0f).Within(0.0001f));
                Assert.That(afterData.worldBounds.center.x, Is.EqualTo(10.5f).Within(0.0001f));
                Assert.That(afterData.worldBounds.center.y, Is.EqualTo(-2.5f).Within(0.0001f));
                Assert.That(afterData.worldBounds.center.z, Is.EqualTo(7.0f).Within(0.0001f));
                Assert.That(VividMeshletRendererDatabase.instance.ResourceRevision, Is.EqualTo(beforeResourceRevision));
            }
            finally
            {
                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }

                DestroyTestObjects(gameObject, material, mesh);
                if (parent != null)
                {
                    Object.DestroyImmediate(parent);
                }
            }
        }

        [Test]
        public void SyncDirtyRenderers_PreservesTrackedResources_WhenOnlyTransformChanges()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_TransformOnlyResources", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());

                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                meshletCollection.SourceSubmeshIndex = 0;
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var beforeResources), Is.True);

                gameObject.transform.position = new Vector3(3.0f, -2.0f, 5.0f);
                VividMeshletRendererDatabase.instance.SyncDirtyRenderers();

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var afterResources), Is.True);
                Assert.That(afterResources.SharedMaterials, Is.SameAs(beforeResources.SharedMaterials));
                Assert.That(afterResources.MeshletCollections, Is.SameAs(beforeResources.MeshletCollections));
                Assert.That(afterResources.MaterialProxies, Is.SameAs(beforeResources.MaterialProxies));
            }
            finally
            {
                if (materialProxy != null)
                {
                    Object.DestroyImmediate(materialProxy);
                }

                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }

                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void SyncDirtyRenderers_RefreshesCameraLayerMaskWithoutResourceChange()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            var changes = new List<VividMeshletRendererChange>();

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_Layer", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;
                database.SyncDirtyRenderers();
                database.ConsumePrimitiveChanges(changes, out _);

                gameObject.layer = 12;
                database.SyncDirtyRenderers();

                Assert.That(database.TryGetRendererData(meshletRenderer, out var trackedData), Is.True);
                Assert.That(trackedData.cameraLayerMask, Is.EqualTo(1u << 12));
                database.ConsumePrimitiveChanges(changes, out _);
                Assert.That(changes, Has.Count.EqualTo(1));
                Assert.That((changes[0].Flags & VividMeshletRendererChangeFlags.RenderState) != 0, Is.True);
                Assert.That((changes[0].Flags & VividMeshletRendererChangeFlags.Resources) != 0, Is.False);
            }
            finally
            {
                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void SyncDirtyRenderers_RefreshesTrackedResources_WhenBindingsChangeThroughMeshletRenderer()
        {
            Material material = null;
            Material replacementMaterial = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            VividMeshletCollectionAsset firstMeshletCollection = null;
            VividMeshletCollectionAsset secondMeshletCollection = null;
            GPUDrivenMaterialProxy firstMaterialProxy = null;
            GPUDrivenMaterialProxy secondMaterialProxy = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_DirtyBindings", out mesh, out material);
                replacementMaterial = CreateTestMaterial();

                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());

                firstMeshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                firstMeshletCollection.SourceSubmeshIndex = 0;
                firstMaterialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                meshletRenderer.SetMeshletCollections(new[] { firstMeshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { firstMaterialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var beforeResources), Is.True);

                secondMeshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                secondMeshletCollection.SourceSubmeshIndex = 0;
                secondMaterialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();

                meshletRenderer.SetSourceMaterials(new[] { replacementMaterial });
                meshletRenderer.SetMeshletCollections(new[] { secondMeshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { secondMaterialProxy });

                VividMeshletRendererDatabase.instance.SyncDirtyRenderers();

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var afterResources), Is.True);
                Assert.That(afterResources.SharedMaterials, Is.Not.SameAs(beforeResources.SharedMaterials));
                Assert.That(afterResources.MeshletCollections, Is.Not.SameAs(beforeResources.MeshletCollections));
                Assert.That(afterResources.MaterialProxies, Is.Not.SameAs(beforeResources.MaterialProxies));
                Assert.That(afterResources.SharedMaterials[0], Is.SameAs(replacementMaterial));
                Assert.That(afterResources.MeshletCollections[0], Is.SameAs(secondMeshletCollection));
                Assert.That(afterResources.MaterialProxies[0], Is.SameAs(secondMaterialProxy));
            }
            finally
            {
                if (secondMaterialProxy != null)
                {
                    Object.DestroyImmediate(secondMaterialProxy);
                }

                if (firstMaterialProxy != null)
                {
                    Object.DestroyImmediate(firstMaterialProxy);
                }

                if (secondMeshletCollection != null)
                {
                    Object.DestroyImmediate(secondMeshletCollection);
                }

                if (firstMeshletCollection != null)
                {
                    Object.DestroyImmediate(firstMeshletCollection);
                }

                if (replacementMaterial != null)
                {
                    Object.DestroyImmediate(replacementMaterial);
                }

                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void SyncDirtyRenderers_AllocatesZeroManagedBytes_OnSteadyAndDirtyPaths()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;
            var changes = new List<VividMeshletRendererChange>(4);

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_ZeroAllocSync", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.CaptureSourceFromRenderer(gameObject.GetComponent<MeshRenderer>());
                VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;

                // Warm up dirty lists, primitive change journal, and ObjectDispatcher buffers.
                for (int warmup = 0; warmup < 4; warmup++)
                {
                    gameObject.transform.position = new Vector3(warmup, 0.0f, 0.0f);
                    meshletRenderer.SetShaderUserValue((uint)(warmup + 1));
                    database.SyncDirtyRenderers();
                    database.ConsumePrimitiveChanges(changes, out _);
                }

                // 1. Steady idle syncs
                long beforeIdle = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                {
                    database.SyncDirtyRenderers();
                }
                long idleAlloc = System.GC.GetAllocatedBytesForCurrentThread() - beforeIdle;
                Assert.That(idleAlloc, Is.Zero);

                // 2. Transform-move syncs
                long beforeTransform = System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; i++)
                {
                    gameObject.transform.position = new Vector3(10.0f + i, 1.0f, 2.0f);
                    database.SyncDirtyRenderers();
                    database.ConsumePrimitiveChanges(changes, out _);
                }
                long transformAlloc = System.GC.GetAllocatedBytesForCurrentThread() - beforeTransform;
                Assert.That(transformAlloc, Is.Zero);

                // 3. Managed render-state dirty syncs
                long beforeRenderData = System.GC.GetAllocatedBytesForCurrentThread();
                for (uint i = 0; i < 32; i++)
                {
                    meshletRenderer.SetShaderUserValue(100u + i);
                    database.SyncDirtyRenderers();
                    database.ConsumePrimitiveChanges(changes, out _);
                }
                long renderDataAlloc = System.GC.GetAllocatedBytesForCurrentThread() - beforeRenderData;
                Assert.That(renderDataAlloc, Is.Zero);
            }
            finally
            {
                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void OnDisable_UnregistersRendererData_WhenMeshletRendererIsDisabled()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject gameObject = null;

            try
            {
                gameObject = CreateMeshRendererObject("MeshletRenderer_Disable", out mesh, out material);
                var meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
                meshletRenderer.NotifyPrimitiveHandleAssigned(new VividPrimitiveHandle(3, 5u, 7u));

                Assert.That(VividMeshletRendererDatabase.instance.rendererCount, Is.EqualTo(1));

                meshletRenderer.enabled = false;

                Assert.That(VividMeshletRendererDatabase.instance.rendererCount, Is.Zero);
                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererData(meshletRenderer, out _), Is.False);
                Assert.That(meshletRenderer.primitiveHandle.IsValid, Is.False);
            }
            finally
            {
                DestroyTestObjects(gameObject, material, mesh);
            }
        }

        [Test]
        public void RegisterRenderer_DoesNotResolveChildRenderer_WhenSourceIsNotCaptured()
        {
            Material material = null;
            Mesh mesh = null;
            GameObject root = null;
            GameObject child = null;

            try
            {
                root = new GameObject("MeshletRenderer_Root");
                child = CreateMeshRendererObject("MeshletRenderer_Child", out mesh, out material);
                child.transform.SetParent(root.transform, false);

                var meshletRenderer = root.AddComponent<MeshletRenderer>();

                Assert.That(VividMeshletRendererDatabase.instance.TryGetRendererResources(meshletRenderer, out var trackedResources), Is.True);
                Assert.That(trackedResources.SourceRenderer, Is.Null);
                Assert.That(trackedResources.SourceMesh, Is.Null);
            }
            finally
            {
                if (root != null)
                {
                    Object.DestroyImmediate(root);
                }
                else if (child != null)
                {
                    Object.DestroyImmediate(child);
                }

                if (material != null)
                {
                    Object.DestroyImmediate(material);
                }

                if (mesh != null)
                {
                    Object.DestroyImmediate(mesh);
                }
            }
        }

        [Test]
        public void VividTerrain_RegistersBakedChunksAndTracksTransformUntilDisabled()
        {
            GameObject gameObject = null;
            VividTerrainData terrainData = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                meshletCollection.MeshLODLevelCount = VividTerrainData.MinimumChunkLODCount;
                var chunkBounds = new Bounds(new Vector3(8.0f, 2.0f, 8.0f), new Vector3(16.0f, 4.0f, 16.0f));
                terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
                terrainData.Initialize(
                    string.Empty,
                    "DatabaseTerrain",
                    17,
                    new Vector3(16.0f, 4.0f, 16.0f),
                    chunkBounds,
                    Vector2Int.one,
                    VividTerrainBakeSettings.Default,
                    null,
                    System.Array.Empty<VividTerrainLayerData>(),
                    new[]
                    {
                        new VividTerrainChunkData(
                            Vector2Int.zero,
                            Vector2Int.zero,
                            new Vector2Int(16, 16),
                            chunkBounds,
                            meshletCollection
                        ),
                    }
                );

                gameObject = new GameObject("GPUDriven Terrain");
                VividTerrain terrain = gameObject.AddComponent<VividTerrain>();
                terrain.SetData(terrainData);

                Assert.That(VividMeshletRendererDatabase.instance.rendererCount, Is.EqualTo(1));
                Assert.That(VividMeshletRendererDatabase.instance.TryGetTerrainData(terrain, out var trackedData), Is.True);
                Assert.That((trackedData.flags & VividMeshletRendererFlags.Valid) != 0, Is.True);
                Assert.That(trackedData.subMeshCount, Is.EqualTo(1));
                Assert.That(trackedData.shadowCastingMode, Is.EqualTo(UnityEngine.Rendering.ShadowCastingMode.On));
                Assert.That(VividMeshletRendererDatabase.instance.TryGetTerrainResources(terrain, out var resources), Is.True);
                Assert.That(resources.IsTerrain, Is.True);
                Assert.That(resources.TerrainData, Is.SameAs(terrainData));
                Assert.That(resources.MeshletCollections, Is.EqualTo(new[] { meshletCollection }));
                Assert.That(resources.LocalBounds, Is.EqualTo(new[] { chunkBounds }));

                gameObject.transform.position = new Vector3(3.0f, 4.0f, 5.0f);
                InvokeTerrainLateUpdate(terrain);

                Assert.That(VividMeshletRendererDatabase.instance.TryGetTerrainData(terrain, out trackedData), Is.True);
                Assert.That(trackedData.worldBounds.center, Is.EqualTo(chunkBounds.center + gameObject.transform.position));

                gameObject.layer = 10;
                InvokeTerrainLateUpdate(terrain);
                Assert.That(VividMeshletRendererDatabase.instance.TryGetTerrainData(terrain, out trackedData), Is.True);
                Assert.That(trackedData.cameraLayerMask, Is.EqualTo(1u << 10));

                terrain.enabled = false;
                Assert.That(VividMeshletRendererDatabase.instance.rendererCount, Is.Zero);
            }
            finally
            {
                if (gameObject != null)
                {
                    Object.DestroyImmediate(gameObject);
                }

                if (terrainData != null)
                {
                    Object.DestroyImmediate(terrainData);
                }

                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }
            }
        }

        private static GameObject CreateMeshRendererObject(string name, out Mesh mesh, out Material material)
        {
            var gameObject = new GameObject(name);
            mesh = CreateSingleSubMeshMesh(name + "_Mesh");
            material = CreateTestMaterial();

            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var meshRenderer = gameObject.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterial = material;
            return gameObject;
        }

        private static Material CreateTestMaterial()
        {
            Shader shader = Shader.Find("Hidden/InternalErrorShader");
            Assert.That(shader, Is.Not.Null);
            return new Material(shader);
        }

        private static Mesh CreateSingleSubMeshMesh(string meshName)
        {
            var mesh = new Mesh
            {
                name = meshName,
                vertices = new[]
                {
                    new Vector3(0.0f, 0.0f, 0.0f),
                    new Vector3(1.0f, 0.0f, 0.0f),
                    new Vector3(0.0f, 1.0f, 0.0f),
                    new Vector3(1.0f, 1.0f, 0.0f),
                },
                normals = new[]
                {
                    Vector3.forward,
                    Vector3.forward,
                    Vector3.forward,
                    Vector3.forward,
                },
                uv = new[]
                {
                    new Vector2(0.0f, 0.0f),
                    new Vector2(1.0f, 0.0f),
                    new Vector2(0.0f, 1.0f),
                    new Vector2(1.0f, 1.0f),
                },
            };

            mesh.SetTriangles(new[] { 0, 2, 1, 1, 2, 3 }, 0, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void DestroyTestObjects(GameObject gameObject, Material material, Mesh mesh)
        {
            if (gameObject != null)
            {
                Object.DestroyImmediate(gameObject);
            }

            if (material != null)
            {
                Object.DestroyImmediate(material);
            }

            if (mesh != null)
            {
                Object.DestroyImmediate(mesh);
            }
        }

        private static void InvokeTerrainLateUpdate(VividTerrain terrain)
        {
            Assert.That(s_TerrainLateUpdateMethod, Is.Not.Null);
            s_TerrainLateUpdateMethod.Invoke(terrain, null);
        }
    }
}
