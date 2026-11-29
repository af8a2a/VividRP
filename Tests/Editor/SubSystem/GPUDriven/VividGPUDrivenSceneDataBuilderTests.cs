using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Editor.GPUDriven;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Bindless;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.PrimitiveScene;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public class VividGPUDrivenSceneDataBuilderTests
    {
        [SetUp]
        public void SetUp()
        {
            VividMeshletRendererDatabase.instance.Clear();
            VividGPUDrivenSystem.Shutdown();
        }

        [TearDown]
        public void TearDown()
        {
            VividMeshletRendererDatabase.instance.Clear();
            VividGPUDrivenSystem.Shutdown();
        }

        [Test]
        public void ConvertMaterialColorForGPU_MatchesShaderColorSpaceAndPreservesAlpha()
        {
            var source = new Color(0.25f, 0.5f, 0.75f, 0.35f);
            float4 converted = VividGPUDrivenSceneDataBuilder.ConvertMaterialColorForGPU(source);
            Color expected = QualitySettings.activeColorSpace == ColorSpace.Linear
                ? source.linear
                : source;

            Assert.That(converted.x, Is.EqualTo(expected.r).Within(0.000001f));
            Assert.That(converted.y, Is.EqualTo(expected.g).Within(0.000001f));
            Assert.That(converted.z, Is.EqualTo(expected.b).Within(0.000001f));
            Assert.That(converted.w, Is.EqualTo(source.a).Within(0.000001f));
        }

        [Test]
        public void AddInstance_ClassifiesActiveRendererBatchKeysByPass()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                RendererListID = VividRendererListID.Default,
            });
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                RendererListID = VividRendererListID.CullOff | VividRendererListID.AlphaTest,
            });
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                RendererListID = VividRendererListID.AlphaTest,
            });
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                RendererListID = VividRendererListID.CullOff,
            });

            sceneData.AddInstance(
                new VividInstanceData
                {
                    MaterialIndex = 0,
                    PassMask = VividInstancePassMask.Main,
                    Flags = VividInstanceFlags.FlipWindingOrder,
                },
                maxVisibleMeshletRenderRequestCount: 1);
            sceneData.AddInstance(
                new VividInstanceData
                {
                    MaterialIndex = 1,
                    PassMask = VividInstancePassMask.Main,
                    Flags = VividInstanceFlags.FlipWindingOrder,
                },
                maxVisibleMeshletRenderRequestCount: 1);
            sceneData.AddInstance(
                new VividInstanceData
                {
                    MaterialIndex = 3,
                    PassMask = VividInstancePassMask.Main | VividInstancePassMask.Shadows,
                },
                maxVisibleMeshletRenderRequestCount: 1);
            sceneData.AddInstance(
                new VividInstanceData
                {
                    MaterialIndex = 2,
                    PassMask = VividInstancePassMask.Shadows,
                    Flags = VividInstanceFlags.FlipWindingOrder,
                },
                maxVisibleMeshletRenderRequestCount: 1);
            sceneData.AddInstance(
                new VividInstanceData
                {
                    MaterialIndex = 2,
                    PassMask = VividInstancePassMask.Main,
                    Flags = VividInstanceFlags.Disabled,
                },
                maxVisibleMeshletRenderRequestCount: 1);

            Assert.That(sceneData.IsMainViewRendererBatchActive(VividRendererListID.CullFront), Is.True);
            Assert.That(
                sceneData.IsMainViewRendererBatchActive(VividRendererListID.CullOff | VividRendererListID.AlphaTest),
                Is.True);
            Assert.That(sceneData.IsMainViewRendererBatchActive(VividRendererListID.CullOff), Is.True);
            Assert.That(sceneData.IsMainViewRendererBatchActive(VividRendererListID.Default), Is.False);
            Assert.That(sceneData.IsMainViewRendererBatchActive(VividRendererListID.AlphaTest), Is.False);
            Assert.That(
                sceneData.IsShadowRendererBatchActive(VividRendererListID.CullFront | VividRendererListID.AlphaTest),
                Is.True);
            Assert.That(sceneData.IsShadowRendererBatchActive(VividRendererListID.CullOff), Is.True);
            Assert.That(sceneData.IsShadowRendererBatchActive(VividRendererListID.CullFront), Is.False);
            Assert.That(
                sceneData.IsShadowRendererBatchActive(VividRendererListID.CullOff | VividRendererListID.AlphaTest),
                Is.False);

            sceneData.ClearInstances();

            Assert.That(sceneData.IsMainViewRendererBatchActive(VividRendererListID.CullFront), Is.False);
            Assert.That(
                sceneData.IsMainViewRendererBatchActive(VividRendererListID.CullOff | VividRendererListID.AlphaTest),
                Is.False);
            Assert.That(
                sceneData.IsShadowRendererBatchActive(VividRendererListID.CullFront | VividRendererListID.AlphaTest),
                Is.False);
        }

        [Test]
        public void AddInstance_TwoSidedShadowUsesCullOffWithoutChangingMainViewCulling()
        {
            var sceneData = new VividGPUDrivenSceneData();
            sceneData.AddLegacyMaterial(new VividMaterialData
            {
                RendererListID = VividRendererListID.AlphaTest,
            });
            sceneData.AddInstance(
                new VividInstanceData
                {
                    MaterialIndex = 0,
                    PassMask = VividInstancePassMask.Main | VividInstancePassMask.Shadows,
                    Flags = VividInstanceFlags.TwoSidedShadows,
                },
                maxVisibleMeshletRenderRequestCount: 1);

            Assert.That(
                sceneData.IsMainViewRendererBatchActive(VividRendererListID.AlphaTest),
                Is.True);
            Assert.That(
                sceneData.IsMainViewRendererBatchActive(
                    VividRendererListID.CullOff | VividRendererListID.AlphaTest),
                Is.False);
            Assert.That(
                sceneData.IsShadowRendererBatchActive(VividRendererListID.AlphaTest),
                Is.False);
            Assert.That(
                sceneData.IsShadowRendererBatchActive(
                    VividRendererListID.CullOff | VividRendererListID.AlphaTest),
                Is.True);
        }

        [Test]
        public void Build_DeduplicatesSharedMaterialAndMeshletData_WhenTwoRenderersReferenceSameAssets()
        {
            GameObject first = null;
            GameObject second = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("SharedMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "SharedCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );

                first = CreateMeshletRendererObject("Renderer_A", mesh, new[] { material }, out MeshletRenderer firstRenderer);
                second = CreateMeshletRendererObject("Renderer_B", mesh, new[] { material }, out MeshletRenderer secondRenderer);
                firstRenderer.SetMeshletCollections(new[] { meshletCollection });
                secondRenderer.SetMeshletCollections(new[] { meshletCollection });
                VividMeshletRendererDatabase.instance.UpdateRendererData(firstRenderer);
                VividMeshletRendererDatabase.instance.UpdateRendererData(secondRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);

                Assert.That(sceneData.InstanceCount, Is.EqualTo(2));
                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.MaterialParameterLaneCount, Is.EqualTo(4));
                Assert.That(sceneData.MaterialResourceCount, Is.EqualTo(1));
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshLODNodeCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshletCount, Is.EqualTo(1));
                Assert.That(sceneData.VertexCount, Is.EqualTo(3));
                Assert.That(sceneData.IndexCount, Is.EqualTo(3));
                Assert.That(sceneData.MutableMeshlets.Capacity, Is.EqualTo(sceneData.MeshletCount));
                Assert.That(sceneData.MutableMeshLODNodes.Capacity, Is.EqualTo(sceneData.MeshLODNodeCount));
                Assert.That(sceneData.MutableVertices.Capacity, Is.EqualTo(sceneData.VertexCount));
                Assert.That(sceneData.MutableIndices.Capacity, Is.EqualTo(sceneData.IndexCount));
                Assert.That(sceneData.MaxMeshletListBuildJobCount, Is.EqualTo(2));
                Assert.That(sceneData.MaxVisibleMeshletRenderRequestCount, Is.EqualTo(2));
                Assert.That(sceneData.Instances[0].MaterialIndex, Is.EqualTo(sceneData.Instances[1].MaterialIndex));
                Assert.That(sceneData.Instances[0].TopMeshLODStartIndex, Is.EqualTo(sceneData.Instances[1].TopMeshLODStartIndex));
                Assert.That(sceneData.IsMainViewRendererBatchActive(VividRendererListID.Default), Is.True);
            }
            finally
            {
                DestroyTestObjects(first, second, material, mesh, meshletCollection);
            }
        }

        [Test]
        public void Build_PreservesTwoSidedShadowCastingForGpuAndPrimitiveScene()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("TwoSidedShadowMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "TwoSidedShadowCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 });
                gameObject = CreateMeshletRendererObject(
                    "Renderer_TwoSidedShadow",
                    mesh,
                    new[] { material },
                    out MeshletRenderer meshletRenderer);
                MeshRenderer sourceRenderer = gameObject.GetComponent<MeshRenderer>();
                sourceRenderer.shadowCastingMode = ShadowCastingMode.TwoSided;
                meshletRenderer.CaptureSourceFromRenderer(sourceRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(
                    new FakeBindlessTextureDescriptorAllocator(16));
                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend,
                    out bool materialDataChanged,
                    out _);

                Assert.That(sceneData.InstanceCount, Is.EqualTo(1));
                Assert.That(
                    sceneData.Instances[0].Flags & VividInstanceFlags.TwoSidedShadows,
                    Is.EqualTo(VividInstanceFlags.TwoSidedShadows));

                using var primitiveScene = new VividPrimitiveScene();
                var primitiveAdapter = new VividPrimitiveSceneAdapter();
                primitiveAdapter.Synchronize(
                    primitiveScene,
                    VividMeshletRendererDatabase.instance,
                    sceneData,
                    staticDataChanged,
                    materialDataChanged,
                    0);

                Assert.That(primitiveScene.ActiveCullRecords.Length, Is.EqualTo(1));
                Assert.That(
                    primitiveScene.ActiveCullRecords[0].Flags
                        & VividPrimitiveFlags.TwoSidedShadows,
                    Is.EqualTo(VividPrimitiveFlags.TwoSidedShadows));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection);
            }
        }

        [Test]
        public void Build_CompilesDualSlabIntoTwoSurfaceBindings()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy baseProxy = null;
            GPUDrivenMaterialProxy topProxy = null;
            GPUDrivenDualSlabMaterialDefinition definition = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("DualSlabMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "DualSlabCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 });
                gameObject = CreateMeshletRendererObject(
                    "DualSlabRenderer",
                    mesh,
                    new[] { material },
                    out MeshletRenderer meshletRenderer);
                baseProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                topProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                definition =
                    ScriptableObject.CreateInstance<GPUDrivenDualSlabMaterialDefinition>();
                baseProxy.Model = GPUDrivenMaterialProxyModel.DualSlab;
                baseProxy.LayerWeight = 0.6f;
                topProxy.Metallic = 0.9f;
                definition.TopSlab = topProxy;
                definition.Operator = VividDualSlabOperator.VerticalLayer;
                baseProxy.DualSlabDefinition = definition;
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { baseProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(
                    new FakeBindlessTextureDescriptorAllocator(16));
                builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend);

                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.DualSlabMaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.MaterialParameterLaneCount, Is.EqualTo(6));
                Assert.That(sceneData.MaterialResourceCount, Is.EqualTo(2));
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(2));
                Assert.That(
                    sceneData.MaterialRuntimeHeaders[0].ProgramID,
                    Is.EqualTo(VividMaterialProgramID.DualSlabVerticalLayer));
                Assert.That(sceneData.MaterialRuntimeHeaders[0].ParameterAddress, Is.Zero);
                Assert.That(sceneData.MaterialRuntimeHeaders[0].ResourceBindingAddress, Is.Zero);
                Assert.That(sceneData.DualSlabMaterials[0].TopMetallic, Is.EqualTo(0.9f));
                Assert.That(
                    sceneData.DualSlabMaterials[0].LayerOperator,
                    Is.EqualTo(VividDualSlabOperator.VerticalLayer));
                Assert.That(sceneData.DualSlabMaterials[0].LayerWeight, Is.EqualTo(0.6f));
                Assert.That(sceneData.RequiresDualSlabSidecar(0u), Is.True);

                VividMaterialRuntimeHeader unlitHeader =
                    sceneData.MaterialRuntimeHeaders[0];
                unlitHeader.Flags |= VividMaterialRuntimeFlags.Unlit;
                sceneData.MutableMaterialRuntimeHeaders[0] = unlitHeader;
                Assert.That(sceneData.RequiresDualSlabSidecar(0u), Is.False);
            }
            finally
            {
                DestroyTestObjects(
                    gameObject,
                    null,
                    material,
                    mesh,
                    meshletCollection,
                    definition,
                    topProxy,
                    baseProxy);
            }
        }

        [Test]
        public void Build_CullsRendererWhenBoundProxyBecomesInvalidAndRestoresWhenValid()
        {
            GameObject gameObject = null;
            GameObject sharedProxyGameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("DynamicProxyValidationMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "DynamicProxyValidationCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 });
                gameObject = CreateMeshletRendererObject(
                    "DynamicProxyValidationRenderer",
                    mesh,
                    new[] { material },
                    out MeshletRenderer meshletRenderer);
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase database =
                    VividMeshletRendererDatabase.instance;
                database.UpdateRendererData(meshletRenderer);

                sharedProxyGameObject = CreateMeshletRendererObject(
                    "DynamicProxyValidationSharedRenderer",
                    mesh,
                    new[] { material },
                    out MeshletRenderer sharedProxyRenderer);
                sharedProxyRenderer.SetMeshletCollections(new[] { meshletCollection });
                sharedProxyRenderer.SetMaterialProxies(new[] { materialProxy });
                database.UpdateRendererData(sharedProxyRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new ThrowOnceTextureBackend();

                builder.Build(
                    sceneData,
                    database,
                    textureBackend);
                Assert.That(sceneData.InstanceCount, Is.EqualTo(2));

                materialProxy.Model = GPUDrivenMaterialProxyModel.DualSlab;
                Assert.That(
                    database.TryGetRendererData(
                        meshletRenderer,
                        out VividMeshletRendererRenderData staleRendererData),
                    Is.True);
                Assert.That(
                    staleRendererData.flags & VividMeshletRendererFlags.Valid,
                    Is.EqualTo(VividMeshletRendererFlags.Valid));

                Assert.DoesNotThrow(() => builder.Build(
                    sceneData,
                    database,
                    textureBackend));
                Assert.That(sceneData.InstanceCount, Is.Zero);

                Assert.DoesNotThrow(() => builder.Build(
                    sceneData,
                    database,
                    textureBackend));
                Assert.That(sceneData.InstanceCount, Is.Zero);

                materialProxy.Model = GPUDrivenMaterialProxyModel.StandardLit;
                textureBackend.ThrowOnNextSurfaceBinding = true;

                Assert.Throws<InvalidOperationException>(() => builder.Build(
                    sceneData,
                    database,
                    textureBackend));

                Assert.DoesNotThrow(() => builder.Build(
                    sceneData,
                    database,
                    textureBackend));
                Assert.That(sceneData.InstanceCount, Is.EqualTo(2));
            }
            finally
            {
                DestroyTestObjects(
                    gameObject,
                    sharedProxyGameObject,
                    material,
                    mesh,
                    meshletCollection,
                    materialProxy);
            }
        }

        [Test]
        public void PrimitiveSceneAdapter_BuildsRendererSectionsBridgeAndIncrementalTransformUpdate()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset firstCollection = null;
            VividMeshletCollectionAsset secondCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateTwoSubMeshMesh("PrimitiveSceneAdapterMesh");
                material = CreateTestMaterial();
                firstCollection = CreateMeshletCollectionAsset(
                    "PrimitiveSceneAdapterCollection0",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 });
                secondCollection = CreateMeshletCollectionAsset(
                    "PrimitiveSceneAdapterCollection1",
                    1,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 });
                gameObject = CreateMeshletRendererObject(
                    "PrimitiveSceneAdapterRenderer",
                    mesh,
                    new[] { material },
                    out MeshletRenderer meshletRenderer);
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;
                meshletRenderer.SetMeshletCollections(new[] { firstCollection, secondCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                gameObject.layer = 6;
                VividMeshletRendererDatabase database = VividMeshletRendererDatabase.instance;
                database.UpdateRendererData(meshletRenderer);

                var legacyScene = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var primitiveScene = new VividPrimitiveScene();
                var adapter = new VividPrimitiveSceneAdapter();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(
                    new FakeBindlessTextureDescriptorAllocator(16));
                bool staticDataChanged = builder.Build(
                    legacyScene,
                    database,
                    textureBackend,
                    out bool materialDataChanged,
                    out _);
                adapter.Synchronize(
                    primitiveScene,
                    database,
                    legacyScene,
                    staticDataChanged,
                    materialDataChanged,
                    0);

                Assert.That(legacyScene.InstanceCount, Is.EqualTo(2));
                Assert.That(legacyScene.InstanceSources, Has.Count.EqualTo(2));
                Assert.That(primitiveScene.GetStats().ActivePrimitiveCount, Is.EqualTo(1));
                Assert.That(primitiveScene.GetStats().ActiveDrawSectionCount, Is.EqualTo(2));
                Assert.That(primitiveScene.GetStats().ActiveGeometryCount, Is.EqualTo(2));
                Assert.That(primitiveScene.GetStats().ActiveMaterialCount, Is.EqualTo(1));
                Assert.That(primitiveScene.TryGetHandle(
                    meshletRenderer.GetEntityId(),
                    out VividPrimitiveHandle handle), Is.True);
                Assert.That(meshletRenderer.primitiveHandle, Is.EqualTo(handle));
                Assert.That(primitiveScene.ActiveCullRecords.Length, Is.EqualTo(1));
                Assert.That(primitiveScene.ActiveCullRecords[0].Handle, Is.EqualTo(handle));
                Assert.That(primitiveScene.ActiveCullRecords[0].CameraLayerMask, Is.EqualTo(1u << 6));
                VividPrimitiveData primitive = primitiveScene.PrimitiveTable[handle.Index];
                Assert.That(primitive.DrawSectionCount, Is.EqualTo(2u));
                for (int instanceIndex = 0; instanceIndex < legacyScene.InstanceCount; instanceIndex++)
                {
                    VividGPUDrivenInstanceSourceData source = legacyScene.InstanceSources[instanceIndex];
                    VividLegacyInstanceMappingData mapping =
                        primitiveScene.LegacyInstanceMappingTable[instanceIndex];
                    Assert.That(source.PrimitiveEntityId, Is.EqualTo(meshletRenderer.GetEntityId()));
                    Assert.That(source.SourceSectionIndex, Is.EqualTo(instanceIndex));
                    Assert.That(mapping.PrimitiveIndex, Is.EqualTo((uint) handle.Index));
                    Assert.That(mapping.PrimitiveGeneration, Is.EqualTo(handle.Generation));
                    Assert.That(mapping.DrawSectionIndex, Is.EqualTo(
                        primitive.DrawSectionOffset + (uint) instanceIndex));
                }
                VividPrimitiveDrawSectionData firstSection =
                    primitiveScene.DrawSectionTable[(int) primitive.DrawSectionOffset];
                VividPrimitiveDrawSectionData secondSection =
                    primitiveScene.DrawSectionTable[(int) primitive.DrawSectionOffset + 1];
                Assert.That(firstSection.GeometryIndex, Is.Not.EqualTo(secondSection.GeometryIndex));
                Assert.That(firstSection.MaterialIndex, Is.EqualTo(secondSection.MaterialIndex));

                using var buffers = new VividPrimitiveSceneBufferSet();
                buffers.Upload(primitiveScene);
                gameObject.transform.position = new Vector3(3.0f, 1.0f, -2.0f);
                database.UpdateRendererTransformData(meshletRenderer);
                staticDataChanged = builder.Build(
                    legacyScene,
                    database,
                    textureBackend,
                    out materialDataChanged,
                    out _);
                adapter.Synchronize(
                    primitiveScene,
                    database,
                    legacyScene,
                    staticDataChanged,
                    materialDataChanged,
                    1);

                Assert.That(primitiveScene.PrimitiveTable.DirtyPageCount, Is.EqualTo(1));
                Assert.That(primitiveScene.TransformTable.DirtyPageCount, Is.EqualTo(1));
                Assert.That(primitiveScene.PreviousTransformTable.DirtyPageCount, Is.EqualTo(1));
                Assert.That(primitiveScene.DrawSectionTable.DirtyPageCount, Is.Zero);
                Assert.That(primitiveScene.GeometryTable.DirtyPageCount, Is.Zero);
                Assert.That(primitiveScene.MaterialTable.DirtyPageCount, Is.Zero);
                Assert.That(primitiveScene.LegacyInstanceMappingTable.DirtyPageCount, Is.Zero);
                Assert.That(meshletRenderer.primitiveHandle, Is.EqualTo(handle));

                database.UnregisterRenderer(meshletRenderer);
                Assert.That(meshletRenderer.primitiveHandle.IsValid, Is.False);
                Assert.That(primitiveScene.IsValid(handle), Is.True);
                staticDataChanged = builder.Build(
                    legacyScene,
                    database,
                    textureBackend,
                    out materialDataChanged,
                    out _);
                adapter.Synchronize(
                    primitiveScene,
                    database,
                    legacyScene,
                    staticDataChanged,
                    materialDataChanged,
                    2);
                Assert.That(primitiveScene.GetStats().ActivePrimitiveCount, Is.Zero);
                Assert.That(primitiveScene.ActiveCullRecords.Length, Is.Zero);
                Assert.That(primitiveScene.LegacyInstanceMappingTable.Count, Is.Zero);
                Assert.That(primitiveScene.IsValid(handle), Is.False);
            }
            finally
            {
                DestroyTestObjects(
                    gameObject,
                    null,
                    material,
                    mesh,
                    firstCollection,
                    secondCollection,
                    materialProxy);
            }
        }

        [Test]
        public void Build_ReusesStaticAndFallbackMaterialData_WhenSceneIsUnchanged()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("StaticReuseMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "StaticReuseCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );

                gameObject = CreateMeshletRendererObject("Renderer_StaticReuse", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                bool firstStaticDataChanged = builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);
                Assert.That(firstStaticDataChanged, Is.True);
                Assert.That(sceneData.InstanceCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshLODNodeCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshletCount, Is.EqualTo(1));
                Assert.That(sceneData.VertexCount, Is.EqualTo(3));
                Assert.That(sceneData.IndexCount, Is.EqualTo(3));

                bool secondStaticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool secondMaterialDataChanged);
                Assert.That(secondStaticDataChanged, Is.False);
                Assert.That(secondMaterialDataChanged, Is.False);
                Assert.That(sceneData.InstanceCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshLODNodeCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshletCount, Is.EqualTo(1));
                Assert.That(sceneData.VertexCount, Is.EqualTo(3));
                Assert.That(sceneData.IndexCount, Is.EqualTo(3));

                material.renderQueue += 1;
                bool thirdStaticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool thirdMaterialDataChanged);
                Assert.That(thirdStaticDataChanged, Is.False);
                Assert.That(thirdMaterialDataChanged, Is.True);
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection);
            }
        }

        [Test]
        public void Build_ReusesMaterialData_WhenProxyRevisionIsUnchanged()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("MaterialReuseMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "MaterialReuseCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;
                materialProxy.BaseColor = new Color(0.2f, 0.4f, 0.6f, 1.0f);

                gameObject = CreateMeshletRendererObject("Renderer_MaterialReuse", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                bool firstStaticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool firstMaterialDataChanged
                );
                Assert.That(firstStaticDataChanged, Is.True);
                Assert.That(firstMaterialDataChanged, Is.True);

                bool secondStaticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool secondMaterialDataChanged
                );
                Assert.That(secondStaticDataChanged, Is.False);
                Assert.That(secondMaterialDataChanged, Is.False);
                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);
            }
        }

        [Test]
        public void Build_ReusesInstanceData_WhenRendererDataIsUnchanged()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("InstanceReuseMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "InstanceReuseCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                gameObject = CreateMeshletRendererObject("Renderer_InstanceReuse", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool firstMaterialDataChanged,
                    out bool firstInstanceDataChanged
                );
                Assert.That(firstMaterialDataChanged, Is.True);
                Assert.That(firstInstanceDataChanged, Is.True);
                Assert.That(sceneData.MaxMeshletListBuildJobCount, Is.EqualTo(1));
                Assert.That(sceneData.MaxVisibleMeshletRenderRequestCount, Is.EqualTo(1));

                VividInstanceData retainedInstanceData = sceneData.MutableInstances[0];
                retainedInstanceData.ShaderUserValue = 123u;
                sceneData.MutableInstances[0] = retainedInstanceData;

                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool materialDataChanged,
                    out bool instanceDataChanged
                );

                Assert.That(staticDataChanged, Is.False);
                Assert.That(materialDataChanged, Is.False);
                Assert.That(instanceDataChanged, Is.False);
                Assert.That(sceneData.MaxMeshletListBuildJobCount, Is.EqualTo(1));
                Assert.That(sceneData.MaxVisibleMeshletRenderRequestCount, Is.EqualTo(1));
                Assert.That(sceneData.Instances[0].ShaderUserValue, Is.EqualTo(123u));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);
            }
        }

        [Test]
        public void Build_UpdatesOnlyInstances_WhenShaderUserValueChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset collection = null;
            try
            {
                mesh = CreateSingleSubMeshMesh("UserValueMesh");
                material = CreateTestMaterial();
                collection = CreateMeshletCollectionAsset("UserValueCollection", 0, 1,
                    new[] { CreateMeshLODNode(0, 1, 0) }, new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0, 0, 0), CreateVertex(1, 0, 0), CreateVertex(0, 1, 0) },
                    new byte[] { 0, 1, 2 });
                gameObject = CreateMeshletRendererObject("Renderer_UserValue", mesh,
                    new[] { material }, out MeshletRenderer renderer);
                renderer.SetMeshletCollections(new[] { collection });
                renderer.SetShaderUserValue(0xA1234567u);
                var database = VividMeshletRendererDatabase.instance;
                database.UpdateRendererData(renderer);
                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textures = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));
                builder.Build(sceneData, database, textures);
                Assert.That(sceneData.Instances[0].ShaderUserValue, Is.EqualTo(0xA1234567u));

                foreach (uint value in new[] { uint.MaxValue, 0u })
                {
                    renderer.SetShaderUserValue(value);
                    database.UpdateRendererRenderData(renderer);
                    bool geometryChanged = builder.Build(sceneData, database, textures,
                        out bool materialsChanged, out bool instancesChanged);
                    Assert.That(geometryChanged, Is.False);
                    Assert.That(materialsChanged, Is.False);
                    Assert.That(instancesChanged, Is.True);
                    Assert.That(sceneData.Instances[0].ShaderUserValue, Is.EqualTo(value));
                    using var buffers = new VividGPUDrivenBufferSet();
                    buffers.Upload(sceneData);
                    var uploaded = new VividInstanceData[1];
                    buffers.InstanceDataBuffer.GetData(uploaded);
                    Assert.That(uploaded[0].ShaderUserValue, Is.EqualTo(value));

                    builder.Build(sceneData, database, textures, out materialsChanged, out instancesChanged);
                    Assert.That(materialsChanged, Is.False);
                    Assert.That(instancesChanged, Is.False);
                }
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, collection);
            }
        }

        [Test]
        public void Build_RebuildsInstanceData_WhenRendererTransformChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("InstanceChangeMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "InstanceChangeCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                gameObject = CreateMeshletRendererObject("Renderer_InstanceChange", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out _,
                    out _
                );

                gameObject.transform.position = new Vector3(4.0f, 2.0f, -1.0f);
                VividMeshletRendererDatabase.instance.UpdateRendererTransformData(meshletRenderer);

                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool materialDataChanged,
                    out bool instanceDataChanged
                );

                Assert.That(staticDataChanged, Is.False);
                Assert.That(materialDataChanged, Is.False);
                Assert.That(instanceDataChanged, Is.True);
                Assert.That(sceneData.Instances[0].ObjectToWorldMatrix.c3.x, Is.EqualTo(4.0f).Within(0.0001f));
                Assert.That(sceneData.Instances[0].ObjectToWorldMatrix.c3.y, Is.EqualTo(2.0f).Within(0.0001f));
                Assert.That(sceneData.Instances[0].ObjectToWorldMatrix.c3.z, Is.EqualTo(-1.0f).Within(0.0001f));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);
            }
        }

        [Test]
        public void Build_RebuildsMaterialData_WhenProxyRevisionChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("MaterialChangeMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "MaterialChangeCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;
                materialProxy.BaseColor = new Color(0.1f, 0.2f, 0.3f, 1.0f);

                gameObject = CreateMeshletRendererObject("Renderer_MaterialChange", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer, out _);
                materialProxy.BaseColor = new Color(0.8f, 0.7f, 0.6f, 1.0f);

                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool materialDataChanged
                );
                Assert.That(staticDataChanged, Is.False);
                Assert.That(materialDataChanged, Is.True);
                float4 expectedColor = VividGPUDrivenSceneDataBuilder.ConvertMaterialColorForGPU(
                    new Color(0.8f, 0.7f, 0.6f, 1.0f));
                Assert.That(sceneData.Materials[0].AlbedoColor.x, Is.EqualTo(expectedColor.x).Within(0.0001f));
                Assert.That(sceneData.Materials[0].AlbedoColor.y, Is.EqualTo(expectedColor.y).Within(0.0001f));
                Assert.That(sceneData.Materials[0].AlbedoColor.z, Is.EqualTo(expectedColor.z).Within(0.0001f));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);
            }
        }

        [Test]
        public void Build_RebuildsMaterialData_WhenBindlessTextureBindingRevisionChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;
            Texture2D texture = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("MaterialTextureBindingChangeMesh");
                material = CreateTestMaterial();
                texture = new Texture2D(1, 1);
                meshletCollection = CreateMeshletCollectionAsset(
                    "MaterialTextureBindingChangeCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;
                materialProxy.BaseMap = texture;

                gameObject = CreateMeshletRendererObject("Renderer_MaterialTextureBindingChange", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));
                EntityId textureId = texture.GetEntityId();

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer, out _);
                Object.DestroyImmediate(texture);
                texture = null;

                bindlessTextureContainer.TextureContainer.MarkTextureDestroyed(textureId);
                bindlessTextureContainer.PrepareFrame();

                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool materialDataChanged
                );

                Assert.That(staticDataChanged, Is.False);
                Assert.That(materialDataChanged, Is.True);
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(1));
                Assert.That(sceneData.Materials[0].SurfaceBindingIndex, Is.EqualTo(0u));
                Assert.That(sceneData.SurfaceBindings[0].BaseColorResource, Is.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(sceneData.SurfaceBindings[0].NormalResource, Is.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(sceneData.SurfaceBindings[0].MaskResource, Is.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(sceneData.SurfaceBindings[0].Flags & VividSurfaceBindingFlags.BaseColor, Is.EqualTo(VividSurfaceBindingFlags.None));
                Assert.That(sceneData.SurfaceBindings[0].UVScaleBias, Is.EqualTo(new float4(1.0f, 1.0f, 0.0f, 0.0f)));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy, texture);
            }
        }

        [Test]
        public void Build_RebuildsStaticMeshletData_WhenTrackedMeshletAssetChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("TrackedAssetMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "TrackedAssetCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                gameObject = CreateMeshletRendererObject("Renderer_TrackedAsset", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                bool firstStaticDataChanged = builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);
                Assert.That(firstStaticDataChanged, Is.True);
                Assert.That(sceneData.VertexCount, Is.EqualTo(3));
                Assert.That(sceneData.IndexCount, Is.EqualTo(3));

                meshletCollection.Meshlets = new[] { CreateMeshlet(0, 0, 6, 2) };
                meshletCollection.SetMeshData(meshletCollection.MeshLODLevelNodeCounts, new[] { CreateMeshLODNode(0, 1, 0) },
                    meshletCollection.Meshlets, meshletCollection.VertexBuffer, meshletCollection.IndexBuffer);
                meshletCollection.VertexBuffer = new[]
                {
                    CreateVertex(0.0f, 0.0f, 0.0f),
                    CreateVertex(1.0f, 0.0f, 0.0f),
                    CreateVertex(0.0f, 1.0f, 0.0f),
                    CreateVertex(1.0f, 1.0f, 0.0f),
                    CreateVertex(2.0f, 0.0f, 0.0f),
                    CreateVertex(2.0f, 1.0f, 0.0f),
                };
                meshletCollection.IndexBuffer = new byte[] { 0, 1, 2, 3, 4, 5 };
                meshletCollection.MarkChanged();

                bool secondStaticDataChanged = builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);
                Assert.That(secondStaticDataChanged, Is.True);
                Assert.That(sceneData.VertexCount, Is.EqualTo(6));
                Assert.That(sceneData.IndexCount, Is.EqualTo(6));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);
            }
        }

        [Test]
        public void Build_SkipsSceneRebuild_WhenUntrackedMeshletAssetChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset trackedMeshletCollection = null;
            VividMeshletCollectionAsset untrackedMeshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("UntrackedAssetChangeMesh");
                material = CreateTestMaterial();
                trackedMeshletCollection = CreateMeshletCollectionAsset(
                    "TrackedCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                gameObject = CreateMeshletRendererObject("Renderer_UntrackedAssetChange", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { trackedMeshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);
                VividInstanceData retainedInstanceData = sceneData.MutableInstances[0];
                retainedInstanceData.ShaderUserValue = 123u;
                sceneData.MutableInstances[0] = retainedInstanceData;

                untrackedMeshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                untrackedMeshletCollection.MarkChanged();

                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    bindlessTextureContainer,
                    out bool materialDataChanged,
                    out bool instanceDataChanged
                );

                Assert.That(staticDataChanged, Is.False);
                Assert.That(materialDataChanged, Is.False);
                Assert.That(instanceDataChanged, Is.False);
                Assert.That(sceneData.Instances[0].ShaderUserValue, Is.EqualTo(123u));
            }
            finally
            {
                DestroyTestObjects(
                    gameObject,
                    null,
                    material,
                    mesh,
                    trackedMeshletCollection,
                    untrackedMeshletCollection,
                    materialProxy);
            }
        }

        [Test]
        public void Build_CreatesOneInstancePerSubmeshAndPatchesOffsets_WhenMeshletAssetsAreUnique()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material0 = null;
            Material material1 = null;
            VividMeshletCollectionAsset meshletCollection0 = null;
            VividMeshletCollectionAsset meshletCollection1 = null;

            try
            {
                mesh = CreateTwoSubMeshMesh("MultiSubMesh");
                material0 = CreateTestMaterial();
                material1 = CreateTestMaterial();
                meshletCollection0 = CreateMeshletCollectionAsset(
                    "Collection_0",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                meshletCollection1 = CreateMeshletCollectionAsset(
                    "Collection_1",
                    1,
                    2,
                    new[]
                    {
                        CreateMeshLODNode(0, 1, 0),
                        CreateMeshLODNode(1, 1, 1),
                    },
                    new[]
                    {
                        CreateMeshlet(0, 0, 3, 1),
                        CreateMeshlet(3, 3, 3, 1),
                    },
                    new[]
                    {
                        CreateVertex(2.0f, 0.0f, 0.0f),
                        CreateVertex(2.0f, 1.0f, 0.0f),
                        CreateVertex(3.0f, 0.0f, 0.0f),
                        CreateVertex(3.0f, 1.0f, 0.0f),
                        CreateVertex(4.0f, 0.0f, 0.0f),
                        CreateVertex(4.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2, 3, 4, 5 }
                );

                // The two assets both use local group index zero, but refer to
                // different bounds/errors. The child must follow its own parent
                // after scene rebasing, and the root sentinel must stay intact.
                var groups1 = new[] {
                    new VividMeshLODGroup { Bounds = new float4(3, 2, 1, 4), Error = .25f },
                    new VividMeshLODGroup { Bounds = new float4(3, 2, 1, 1), Error = 0 },
                };
                var nodes1 = new[] {
                    new VividMeshLODNodePacked { GroupIndex = 0, ParentGroupIndex = uint.MaxValue, MeshletCount = 1 },
                    new VividMeshLODNodePacked { GroupIndex = 1, ParentGroupIndex = 0, MeshletStartIndex = 1, MeshletCount = 1, LevelIndex = 1 },
                };
                meshletCollection1.SetMeshData(new[] { 1, 1 }, nodes1, groups1, meshletCollection1.Meshlets,
                    meshletCollection1.VertexBuffer, meshletCollection1.IndexBuffer);

                gameObject = CreateMeshletRendererObject(
                    "Renderer_MultiSubMesh",
                    mesh,
                    new[] { material0, material1 },
                    out MeshletRenderer meshletRenderer
                );
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection0, meshletCollection1 });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);

                Assert.That(sceneData.InstanceCount, Is.EqualTo(2));
                Assert.That(sceneData.MaterialCount, Is.EqualTo(2));
                Assert.That(sceneData.MeshLODNodeCount, Is.EqualTo(3));
                Assert.That(sceneData.MeshletCount, Is.EqualTo(3));
                Assert.That(sceneData.VertexCount, Is.EqualTo(9));
                Assert.That(sceneData.IndexCount, Is.EqualTo(9));
                Assert.That(sceneData.Instances[0].TopMeshLODStartIndex, Is.EqualTo(0u));
                Assert.That(sceneData.Instances[0].TotalMeshLODCount, Is.EqualTo(1u));
                Assert.That(sceneData.Instances[1].TopMeshLODStartIndex, Is.EqualTo(1u));
                Assert.That(sceneData.Instances[1].TotalMeshLODCount, Is.EqualTo(2u));
                Assert.That(sceneData.MaxMeshletListBuildJobCount, Is.EqualTo(2));
                Assert.That(sceneData.MaxVisibleMeshletRenderRequestCount, Is.EqualTo(3));
                Assert.That(sceneData.MeshLODNodes[1].MeshletStartIndex, Is.EqualTo(1u));
                Assert.That(sceneData.MeshLODNodes[2].MeshletStartIndex, Is.EqualTo(2u));
                Assert.That(sceneData.MeshLODGroupCount, Is.EqualTo(3));
                Assert.That(sceneData.MeshLODNodes[0].GroupIndex, Is.Zero);
                Assert.That(sceneData.MeshLODNodes[1].GroupIndex, Is.EqualTo(1u));
                Assert.That(sceneData.MeshLODNodes[1].ParentGroupIndex, Is.EqualTo(uint.MaxValue));
                Assert.That(sceneData.MeshLODNodes[2].GroupIndex, Is.EqualTo(2u));
                Assert.That(sceneData.MeshLODNodes[2].ParentGroupIndex, Is.EqualTo(sceneData.MeshLODNodes[1].GroupIndex));
                Assert.That(sceneData.MeshLODGroups[1], Is.EqualTo(groups1[0]));
                Assert.That(sceneData.MeshLODGroups[2], Is.EqualTo(groups1[1]));
                Assert.That(nodes1[0].GroupIndex, Is.Zero, "Scene assembly must not mutate asset-local indices.");
                Assert.That(nodes1[1].ParentGroupIndex, Is.Zero);
                Assert.That(sceneData.Meshlets[1].VertexOffset, Is.EqualTo(3u));
                Assert.That(sceneData.Meshlets[1].TriangleOffset, Is.EqualTo(3u));
                Assert.That(sceneData.Meshlets[2].VertexOffset, Is.EqualTo(6u));
                Assert.That(sceneData.Meshlets[2].TriangleOffset, Is.EqualTo(6u));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material0, material1, mesh, meshletCollection0, meshletCollection1);
            }
        }

        [Test]
        public void Build_InternsSharedGroupsAcrossAssets_AndInvalidatesOnlyForReferencedGeometryChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset first = null, second = null, untracked = null;
            try
            {
                mesh = CreateTwoSubMeshMesh("SharedGroups");
                material = CreateTestMaterial();
                first = CreateMeshletCollectionAsset("First", 0, 1,
                    new[] { CreateMeshLODNode(0, 1, 0) }, new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0, 0, 0), CreateVertex(1, 0, 0), CreateVertex(0, 1, 0) }, new byte[] { 0, 1, 2 });
                second = CreateMeshletCollectionAsset("Second", 1, 2,
                    new[] { CreateMeshLODNode(0, 1, 0), CreateMeshLODNode(1, 1, 1) },
                    new[] { CreateMeshlet(0, 0, 3, 1), CreateMeshlet(0, 0, 3, 1) },
                    first.VertexBuffer, new byte[] { 0, 1, 2 });
                var shared = new VividMeshLODGroup { Bounds = new float4(1, 2, 3, 4), Error = .25f };
                var near = shared; near.Error = math.asfloat(math.asuint(shared.Error) + 1);
                var groups = new[] {
                    new VividMeshLODGroup { Bounds = new float4(1, 2, 3, 1), Error = 0 },
                    shared, shared, near,
                };
                var secondNodes = new[] {
                    new VividMeshLODNodePacked { GroupIndex = 2, ParentGroupIndex = uint.MaxValue, MeshletCount = 1 },
                    new VividMeshLODNodePacked { GroupIndex = 0, ParentGroupIndex = 1, MeshletStartIndex = 1, MeshletCount = 1, LevelIndex = 1 },
                };
                first.SetMeshData(new[] { 1 }, first.MeshLODNodes, new[] { shared }, first.Meshlets, first.VertexBuffer, first.IndexBuffer);
                second.SetMeshData(new[] { 1, 1 }, secondNodes, groups, second.Meshlets, second.VertexBuffer, second.IndexBuffer);
                gameObject = CreateMeshletRendererObject("Renderer_SharedGroups", mesh, new[] { material, material }, out var renderer);
                renderer.SetMeshletCollections(new[] { first, second });
                var database = VividMeshletRendererDatabase.instance;
                database.UpdateRendererData(renderer);
                var scene = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textures = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));
                Assert.That(builder.Build(scene, database, textures), Is.True);
                Assert.That(scene.MeshLODGroupCount, Is.EqualTo(3)); // 5 input records, 3 exact values
                Assert.That(scene.MeshLODNodes[0].GroupIndex, Is.EqualTo(scene.MeshLODNodes[1].GroupIndex));
                Assert.That(scene.MeshLODNodes[2].ParentGroupIndex, Is.EqualTo(scene.MeshLODNodes[1].GroupIndex));
                Assert.That(scene.MeshLODNodes[1].ParentGroupIndex, Is.EqualTo(uint.MaxValue));
                Assert.That(scene.MeshLODNodes[1].MeshletStartIndex, Is.EqualTo(1u));
                Assert.That(scene.MeshLODNodes[2].MeshletStartIndex, Is.EqualTo(2u));
                Assert.That(scene.MeshLODGroups[2].Bounds, Is.EqualTo(near.Bounds));
                Assert.That(scene.MeshLODGroups[2].Error, Is.EqualTo(VividMeshLODGroupQuantizer.RoundUpHalf(near.Error)));
                Assert.That(scene.MeshLODGroups[2].Error, Is.GreaterThan(shared.Error), "Values across a half boundary must remain distinct.");
                Assert.That(secondNodes[0].GroupIndex, Is.EqualTo(2u));
                Assert.That(secondNodes[1].ParentGroupIndex, Is.EqualTo(1u));
                var savedNodes = scene.MutableMeshLODNodes.ToArray();
                var savedGroups = scene.MutableMeshLODGroups.ToArray();

                for (int i = 0; i < 8; i++) builder.Build(scene, database, textures);
                int rebuilds = 0;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++) if (builder.Build(scene, database, textures)) rebuilds++;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(rebuilds, Is.Zero);
                Assert.That(allocated, Is.Zero);
                gameObject.transform.position = Vector3.one;
                database.UpdateRendererData(renderer);
                Assert.That(builder.Build(scene, database, textures, out _, out bool instancesChanged), Is.False);
                Assert.That(instancesChanged, Is.True);
                material.renderQueue += 1;
                Assert.That(builder.Build(scene, database, textures, out bool materialsChanged), Is.False);
                Assert.That(materialsChanged, Is.True);
                untracked = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                untracked.MarkChanged();
                Assert.That(builder.Build(scene, database, textures), Is.False);
                CollectionAssert.AreEqual(savedNodes, scene.MeshLODNodes);
                CollectionAssert.AreEqual(savedGroups, scene.MeshLODGroups);

                // Same-size edits must invalidate the exact-value map. Change both
                // sides of this asset's transition without touching the other asset.
                var changed = shared; changed.Bounds.x += 1;
                groups[1] = groups[2] = changed;
                second.MarkChanged();
                Assert.That(builder.Build(scene, database, textures), Is.True);
                Assert.That(scene.MeshLODGroupCount, Is.EqualTo(4));
                Assert.That(scene.MeshLODNodes[1].GroupIndex, Is.Not.EqualTo(scene.MeshLODNodes[0].GroupIndex));
                Assert.That(scene.MeshLODNodes[2].ParentGroupIndex, Is.EqualTo(scene.MeshLODNodes[1].GroupIndex));
                Assert.That(scene.MeshLODGroups[(int)scene.MeshLODNodes[1].GroupIndex], Is.EqualTo(changed));
                groups[1] = groups[2] = shared;
                second.MarkChanged();
                Assert.That(builder.Build(scene, database, textures), Is.True);
                CollectionAssert.AreEqual(savedNodes, scene.MeshLODNodes);
                CollectionAssert.AreEqual(savedGroups, scene.MeshLODGroups);
                renderer.SetMeshletCollections(new[] { first, (VividMeshletCollectionAsset)null });
                database.UpdateRendererData(renderer);
                Assert.That(builder.Build(scene, database, textures), Is.True);
                Assert.That(scene.MeshLODGroupCount, Is.EqualTo(1));
                renderer.SetMeshletCollections(new[] { first, second });
                database.UpdateRendererData(renderer);
                Assert.That(builder.Build(scene, database, textures), Is.True);
                CollectionAssert.AreEqual(savedNodes, scene.MeshLODNodes);
                CollectionAssert.AreEqual(savedGroups, scene.MeshLODGroups);
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, first, second, untracked);
            }
        }

        [Test]
        public void Build_UsesMaterialProxyAndCatalogedGraphProgram_WhenAssigned()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            Texture2D baseMap = null;
            Texture2D bumpMap = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;
            MaterialGraphImportAsset materialGraph = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("ProxyMaterialMesh");
                material = CreateTestMaterial();
                baseMap = new Texture2D(1, 1);
                bumpMap = new Texture2D(1, 1);
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialGraph =
                    ScriptableObject.CreateInstance<MaterialGraphImportAsset>();
                VividMaterialProgramID genericProgramID =
                    (VividMaterialProgramID)
                        MaterialProgramContract.BuiltinProgramCount;
                materialGraph.Apply(
                    CreateCompilationResult(
                        GPUDrivenMaterialCompiler.GetMaterialProgram(
                            genericProgramID)),
                    GPUDrivenMaterialCompiler.ProgramVersion,
                    GPUDrivenMaterialCompiler.ProgramCatalog);
                materialProxy.SourceMaterial = material;
                materialProxy.MaterialGraph = materialGraph;
                materialProxy.BaseMap = baseMap;
                materialProxy.BaseColor = new Color(0.8f, 0.6f, 0.4f, 1.0f);
                materialProxy.TextureTilingOffset = new Vector4(4.0f, 5.0f, 0.25f, 0.5f);
                materialProxy.BumpMap = bumpMap;
                materialProxy.BumpScale = 0.4f;
                materialProxy.Metallic = 0.75f;
                materialProxy.Roughness = 0.35f;
                materialProxy.MetallicRemap = new Vector2(0.1f, 0.8f);
                materialProxy.SmoothnessRemap = new Vector2(0.2f, 0.9f);
                materialProxy.AmbientOcclusionRemap = new Vector2(0.3f, 0.7f);
                materialProxy.EmissionColor = new Color(0.1f, 0.2f, 0.3f, 1.0f);
                materialProxy.AlphaClip = true;
                materialProxy.Cutoff = 0.4f;
                materialProxy.CullMode = CullMode.Off;
                materialProxy.DisableLighting = true;

                meshletCollection = CreateMeshletCollectionAsset(
                    "ProxyMaterialCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );

                gameObject = CreateMeshletRendererObject("Renderer_ProxyMaterial", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);

                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.MaterialRuntimeHeaderCount, Is.EqualTo(1));
                Assert.That(sceneData.MaterialParameterLaneCount, Is.EqualTo(4));
                Assert.That(sceneData.MaterialResourceCount, Is.EqualTo(1));
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(1));
                VividMaterialData materialData = sceneData.Materials[0];
                VividMaterialRuntimeHeader runtimeHeader = sceneData.MaterialRuntimeHeaders[0];
                VividSurfaceBindingData surfaceBindingData = sceneData.SurfaceBindings[(int) materialData.SurfaceBindingIndex];
                Assert.That(runtimeHeader.ProgramID, Is.EqualTo(genericProgramID));
                Assert.That(runtimeHeader.ParameterAddress, Is.Zero);
                Assert.That(runtimeHeader.ResourceBindingAddress, Is.EqualTo(materialData.SurfaceBindingIndex));
                Assert.That(
                    runtimeHeader.Flags,
                    Is.EqualTo(VividMaterialRuntimeFlags.AlphaClip | VividMaterialRuntimeFlags.Unlit));
                Assert.That(sceneData.RequiresDualSlabSidecar(0u), Is.False);
                float4 expectedAlbedo = VividGPUDrivenSceneDataBuilder.ConvertMaterialColorForGPU(
                    materialProxy.BaseColor);
                Assert.That(materialData.AlbedoColor.x, Is.EqualTo(expectedAlbedo.x).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.y, Is.EqualTo(5.0f).Within(0.0001f));
                Assert.That(surfaceBindingData.Flags & VividSurfaceBindingFlags.BaseColor, Is.Not.EqualTo(VividSurfaceBindingFlags.None));
                Assert.That(surfaceBindingData.Flags & VividSurfaceBindingFlags.Normal, Is.Not.EqualTo(VividSurfaceBindingFlags.None));
                Assert.That(surfaceBindingData.Flags & VividSurfaceBindingFlags.Mask, Is.EqualTo(VividSurfaceBindingFlags.None));
                Assert.That(surfaceBindingData.BaseColorResource, Is.EqualTo(15u));
                Assert.That(surfaceBindingData.NormalResource, Is.EqualTo(14u));
                Assert.That(surfaceBindingData.MaskResource, Is.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(
                    sceneData.MaterialResources[0].SurfaceBinding.BaseColorResource,
                    Is.EqualTo(surfaceBindingData.BaseColorResource));
                Assert.That(
                    sceneData.MaterialResources[0].TextureTilingOffset,
                    Is.EqualTo(materialData.TextureTilingOffset));
                Assert.That(materialData.NormalsStrength, Is.EqualTo(0.4f).Within(0.0001f));
                Assert.That(materialData.Metallic, Is.EqualTo(0.75f).Within(0.0001f));
                Assert.That(materialData.Roughness, Is.EqualTo(0.35f).Within(0.0001f));
                Assert.That(materialData.MetallicSmoothnessRemap.x, Is.EqualTo(0.1f).Within(0.0001f));
                Assert.That(materialData.MetallicSmoothnessRemap.y, Is.EqualTo(0.8f).Within(0.0001f));
                Assert.That(materialData.MetallicSmoothnessRemap.z, Is.EqualTo(0.2f).Within(0.0001f));
                Assert.That(materialData.MetallicSmoothnessRemap.w, Is.EqualTo(0.9f).Within(0.0001f));
                Assert.That(materialData.AmbientOcclusionRemap.x, Is.EqualTo(0.3f).Within(0.0001f));
                Assert.That(materialData.AmbientOcclusionRemap.y, Is.EqualTo(0.7f).Within(0.0001f));
                Assert.That(materialData.MaterialFlags, Is.EqualTo(VividMaterialFlags.Unlit));
                Assert.That(materialData.RendererListID, Is.EqualTo(VividRendererListID.CullOff | VividRendererListID.AlphaTest));
                Assert.That(materialData.AlphaClipThreshold, Is.EqualTo(0.4f).Within(0.0001f));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);

                if (materialGraph != null)
                {
                    Object.DestroyImmediate(materialGraph);
                }

                if (baseMap != null)
                {
                    Object.DestroyImmediate(baseMap);
                }

                if (bumpMap != null)
                {
                    Object.DestroyImmediate(bumpMap);
                }
            }
        }

        [Test]
        public void Build_VirtualTextureMaterialProxy_PassesOnlyStreamedVirtualTextureToTextureBackend()
        {
            GPUDrivenMaterialProxy materialProxy = null;
            VividVirtualTextureAsset streamedVirtualTexture = null;

            try
            {
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                streamedVirtualTexture = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
                materialProxy.StreamedVirtualTexture = streamedVirtualTexture;
                using var textureBackend = new CapturingVirtualTextureBackend();

                GPUDrivenSurfaceTextureSet capturedTextures =
                    BuildAndCaptureMaterialProxyTextures(materialProxy, textureBackend);

                Assert.That(materialProxy.TextureMode, Is.EqualTo(GPUDrivenMaterialProxyTextureMode.VirtualTexture));
                Assert.That(capturedTextures.StreamedVirtualTexture, Is.SameAs(streamedVirtualTexture));
                Assert.That(capturedTextures.BaseColor, Is.Null);
                Assert.That(capturedTextures.Normal, Is.Null);
                Assert.That(capturedTextures.Mask, Is.Null);
            }
            finally
            {
                DestroyTestObjects(null, null, materialProxy, streamedVirtualTexture);
            }
        }

        [Test]
        public void Build_BindlessMaterialProxy_PassesOnlyRawMapsToTextureBackend()
        {
            GPUDrivenMaterialProxy materialProxy = null;
            Texture2D baseMap = null;
            Texture2D bumpMap = null;
            Texture2D maskMap = null;

            try
            {
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                baseMap = new Texture2D(1, 1);
                bumpMap = new Texture2D(1, 1);
                maskMap = new Texture2D(1, 1);
                materialProxy.BaseMap = baseMap;
                materialProxy.BumpMap = bumpMap;
                materialProxy.MaskMap = maskMap;
                using var textureBackend = new CapturingTextureBackend();

                GPUDrivenSurfaceTextureSet capturedTextures =
                    BuildAndCaptureMaterialProxyTextures(materialProxy, textureBackend);

                Assert.That(materialProxy.TextureMode, Is.EqualTo(GPUDrivenMaterialProxyTextureMode.Bindless));
                Assert.That(capturedTextures.StreamedVirtualTexture, Is.Null);
                Assert.That(capturedTextures.BaseColor, Is.SameAs(baseMap));
                Assert.That(capturedTextures.Normal, Is.SameAs(bumpMap));
                Assert.That(capturedTextures.Mask, Is.SameAs(maskMap));
            }
            finally
            {
                DestroyTestObjects(null, null, materialProxy, baseMap, bumpMap, maskMap);
            }
        }

        [TestCase(
            (int)MaterialTextureSampleClass.Raw,
            VividSurfaceBindingFlags.Mask)]
        [TestCase(
            (int)MaterialTextureSampleClass.Color,
            VividSurfaceBindingFlags.BaseColor)]
        [TestCase(
            (int)MaterialTextureSampleClass.Normal,
            VividSurfaceBindingFlags.Normal)]
        [TestCase(
            (int)MaterialTextureSampleClass.Mask,
            VividSurfaceBindingFlags.Mask)]
        public void NamedTextureOverride_UsesSampleClassPhysicalCarrier(
            int sampleClassValue,
            VividSurfaceBindingFlags expectedFlag)
        {
            var sampleClass = (MaterialTextureSampleClass)sampleClassValue;
            GPUDrivenMaterialProxy materialProxy = null;
            Texture2D texture = null;
            try
            {
                materialProxy = ScriptableObject.CreateInstance<
                    GPUDrivenMaterialProxy>();
                texture = new Texture2D(1, 1);
                var textureOverride = new GPUDrivenMaterialTextureOverride(
                    "ArtistPattern",
                    texture,
                    new Vector4(2.0f, 3.0f, 0.25f, 0.5f));
                var declaration = new MaterialResourceDeclaration(
                    "ArtistPattern",
                    MaterialValueType.Texture2D,
                    sampleClass);
                var expectedBinding = new VividSurfaceBindingData
                {
                    BaseColorResource = sampleClass
                        == MaterialTextureSampleClass.Color
                            ? 41u
                            : VividSurfaceBindingData.InvalidResource,
                    NormalResource = sampleClass
                        == MaterialTextureSampleClass.Normal
                            ? 41u
                            : VividSurfaceBindingData.InvalidResource,
                    MaskResource = sampleClass
                            == MaterialTextureSampleClass.Raw
                        || sampleClass == MaterialTextureSampleClass.Mask
                            ? 41u
                            : VividSurfaceBindingData.InvalidResource,
                    Flags = expectedFlag,
                };
                using var textureBackend = new SentinelTextureBackend(
                    expectedBinding);

                VividMaterialResourceData resource =
                    VividGPUDrivenSceneDataBuilder.CreateTextureOverrideResource(
                        declaration,
                        textureOverride,
                        materialProxy,
                        null,
                        textureBackend);

                Assert.That(textureBackend.LastTextures.BaseColor,
                    sampleClass == MaterialTextureSampleClass.Color
                        ? Is.SameAs(texture)
                        : Is.Null);
                Assert.That(textureBackend.LastTextures.Normal,
                    sampleClass == MaterialTextureSampleClass.Normal
                        ? Is.SameAs(texture)
                        : Is.Null);
                Assert.That(textureBackend.LastTextures.Mask,
                    sampleClass == MaterialTextureSampleClass.Raw
                        || sampleClass == MaterialTextureSampleClass.Mask
                            ? Is.SameAs(texture)
                            : Is.Null);
                Assert.That(resource.SurfaceBinding.Flags,
                    Is.EqualTo(expectedFlag));
                Assert.That(resource.TextureTilingOffset,
                    Is.EqualTo(new float4(2.0f, 3.0f, 0.25f, 0.5f)));
            }
            finally
            {
                DestroyTestObjects(null, null, materialProxy, texture);
            }
        }

        [Test]
        public void NamedTextureOverride_RejectsRawTextureOnVirtualTextureBackend()
        {
            GPUDrivenMaterialProxy materialProxy = null;
            Texture2D texture = null;
            try
            {
                materialProxy = ScriptableObject.CreateInstance<
                    GPUDrivenMaterialProxy>();
                texture = new Texture2D(1, 1);
                var textureOverride = new GPUDrivenMaterialTextureOverride(
                    "ArtistPattern",
                    texture,
                    Vector4.one);
                var declaration = new MaterialResourceDeclaration(
                    "ArtistPattern",
                    MaterialValueType.Texture2D);
                using var textureBackend = new CapturingVirtualTextureBackend();

                NotSupportedException exception = Assert.Throws<
                    NotSupportedException>(() =>
                        VividGPUDrivenSceneDataBuilder.CreateTextureOverrideResource(
                            declaration,
                            textureOverride,
                            materialProxy,
                            null,
                            textureBackend));

                Assert.That(exception.Message,
                    Does.Contain("Virtual Texture backend"));
                Assert.That(textureBackend.CreateSurfaceBindingCallCount,
                    Is.Zero);
            }
            finally
            {
                DestroyTestObjects(null, null, materialProxy, texture);
            }
        }

        [Test]
        public void NamedVirtualTextureOverride_UsesStreamedAssetOnVirtualTextureBackend()
        {
            GPUDrivenMaterialProxy materialProxy = null;
            VividVirtualTextureAsset virtualTexture = null;
            try
            {
                materialProxy = ScriptableObject.CreateInstance<
                    GPUDrivenMaterialProxy>();
                virtualTexture = ScriptableObject.CreateInstance<
                    VividVirtualTextureAsset>();
                GPUDrivenMaterialTextureOverride textureOverride =
                    GPUDrivenMaterialTextureOverride.ForVirtualTexture(
                        "ArtistPattern",
                        virtualTexture,
                        new Vector4(2.0f, 3.0f, 0.25f, 0.5f));
                var declaration = new MaterialResourceDeclaration(
                    "ArtistPattern",
                    MaterialValueType.Texture2D,
                    MaterialTextureSampleClass.Raw);
                using var textureBackend =
                    new CapturingVirtualTextureBackend();

                VividMaterialResourceData resource =
                    VividGPUDrivenSceneDataBuilder.CreateTextureOverrideResource(
                        declaration,
                        textureOverride,
                        materialProxy,
                        null,
                        textureBackend);

                Assert.That(
                    textureBackend.CreateSurfaceBindingCallCount,
                    Is.EqualTo(1));
                Assert.That(
                    textureBackend.LastTextures.StreamedVirtualTexture,
                    Is.SameAs(virtualTexture));
                Assert.That(textureBackend.LastTextures.BaseColor, Is.Null);
                Assert.That(textureBackend.LastTextures.Normal, Is.Null);
                Assert.That(textureBackend.LastTextures.Mask, Is.Null);
                Assert.That(
                    resource.TextureTilingOffset,
                    Is.EqualTo(new float4(2.0f, 3.0f, 0.25f, 0.5f)));
            }
            finally
            {
                if (virtualTexture != null)
                    Object.DestroyImmediate(virtualTexture);
                if (materialProxy != null)
                    Object.DestroyImmediate(materialProxy);
            }
        }

        [Test]
        public void Build_LegacyDualPayload_SelectsResourcesForEachTextureBackend()
        {
            GPUDrivenMaterialProxy materialProxy = null;
            Texture2D baseMap = null;
            Texture2D bumpMap = null;
            Texture2D maskMap = null;
            VividVirtualTextureAsset streamedVirtualTexture = null;

            try
            {
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                baseMap = new Texture2D(1, 1);
                bumpMap = new Texture2D(1, 1);
                maskMap = new Texture2D(1, 1);
                streamedVirtualTexture = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
                SetLegacyDualTexturePayload(
                    materialProxy,
                    baseMap,
                    bumpMap,
                    maskMap,
                    streamedVirtualTexture);

                using var virtualTextureBackend = new CapturingVirtualTextureBackend();
                GPUDrivenSurfaceTextureSet virtualTexturePayload =
                    BuildAndCaptureMaterialProxyTextures(materialProxy, virtualTextureBackend);
                using var bindlessBackend = new CapturingTextureBackend();
                GPUDrivenSurfaceTextureSet bindlessPayload =
                    BuildAndCaptureMaterialProxyTextures(materialProxy, bindlessBackend);

                Assert.That(virtualTexturePayload.StreamedVirtualTexture, Is.SameAs(streamedVirtualTexture));
                Assert.That(virtualTexturePayload.BaseColor, Is.Null);
                Assert.That(virtualTexturePayload.Normal, Is.Null);
                Assert.That(virtualTexturePayload.Mask, Is.Null);
                Assert.That(bindlessPayload.StreamedVirtualTexture, Is.Null);
                Assert.That(bindlessPayload.BaseColor, Is.SameAs(baseMap));
                Assert.That(bindlessPayload.Normal, Is.SameAs(bumpMap));
                Assert.That(bindlessPayload.Mask, Is.SameAs(maskMap));
            }
            finally
            {
                DestroyTestObjects(
                    null,
                    null,
                    materialProxy,
                    baseMap,
                    bumpMap,
                    maskMap,
                    streamedVirtualTexture);
            }
        }

        [Test]
        public void Build_TextureBackendInstanceChange_InvalidatesDynamicData()
        {
            var sceneData = new VividGPUDrivenSceneData();
            var builder = new VividGPUDrivenSceneDataBuilder();
            using var firstBackend = new CapturingTextureBackend();
            using var secondBackend = new CapturingTextureBackend();

            bool staticDataChanged = builder.Build(
                sceneData,
                VividMeshletRendererDatabase.instance,
                firstBackend,
                out bool materialDataChanged);

            Assert.That(staticDataChanged, Is.True);
            Assert.That(materialDataChanged, Is.True);

            staticDataChanged = builder.Build(
                sceneData,
                VividMeshletRendererDatabase.instance,
                firstBackend,
                out materialDataChanged);

            Assert.That(staticDataChanged, Is.False);
            Assert.That(materialDataChanged, Is.False);

            staticDataChanged = builder.Build(
                sceneData,
                VividMeshletRendererDatabase.instance,
                secondBackend,
                out materialDataChanged);

            Assert.That(staticDataChanged, Is.False);
            Assert.That(materialDataChanged, Is.True);
        }

        [Test]
        public void Build_UsesMaterialProxyData_WhenMeshRendererWasRemoved()
        {
            Shader shader = Shader.Find("VividRP/Material/StandardLitSlab");
            if (shader == null)
            {
                Assert.Ignore("VividRP/Material/StandardLit shader is not available.");
            }

            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            Texture2D baseMap = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("RendererlessProxyMesh");
                material = new Material(shader);
                baseMap = new Texture2D(1, 1);
                material.SetColor("_BaseColor", new Color(0.3f, 0.4f, 0.5f, 1.0f));
                material.SetTexture("_BaseMap", baseMap);
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                meshletCollection = CreateMeshletCollectionAsset(
                    "RendererlessProxyCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );

                gameObject = CreateMeshletRendererObject("Renderer_RendererlessProxy", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                MeshletRendererEditorUtility.TakeOverAndRemoveSourceMeshRenderer(meshletRenderer);
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);
                GPUDrivenMaterialProxy syncedProxy = meshletRenderer.GetMaterialProxy(0);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var bindlessTextureContainer = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, bindlessTextureContainer);

                Assert.That(gameObject.GetComponent<MeshRenderer>(), Is.Null);
                Assert.That(sceneData.InstanceCount, Is.EqualTo(1));
                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                float4 expectedAlbedo = VividGPUDrivenSceneDataBuilder.ConvertMaterialColorForGPU(
                    syncedProxy.BaseColor);
                Assert.That(sceneData.Materials[0].AlbedoColor.x, Is.EqualTo(expectedAlbedo.x).Within(0.0001f));
                VividSurfaceBindingData surfaceBindingData = sceneData.SurfaceBindings[(int) sceneData.Materials[0].SurfaceBindingIndex];
                Assert.That(surfaceBindingData.Flags & VividSurfaceBindingFlags.BaseColor, Is.Not.EqualTo(VividSurfaceBindingFlags.None));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection, materialProxy);

                if (baseMap != null)
                {
                    Object.DestroyImmediate(baseMap);
                }
            }
        }

        [Test]
        public void PrepareFrame_ExtractsVividMaterialProperties_WhenGpuDrivenSystemBuildsSceneData()
        {
            Shader shader = Shader.Find("VividRP/Material/StandardLitSlab");
            if (shader == null)
            {
                Assert.Ignore("VividRP/Material/StandardLit shader is not available.");
            }

            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            Texture2D baseMap = null;
            Texture2D normalMap = null;
            Texture2D metallicMap = null;
            Texture2D emissionMap = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("MaterialMesh");
                baseMap = new Texture2D(1, 1);
                normalMap = new Texture2D(1, 1);
                metallicMap = new Texture2D(1, 1);
                material = new Material(shader);
                material.SetColor("_BaseColor", new Color(0.25f, 0.5f, 0.75f, 1.0f));
                material.SetTexture("_BaseMap", baseMap);
                material.SetTextureScale("_BaseMap", new Vector2(2.0f, 3.0f));
                material.SetTextureOffset("_BaseMap", new Vector2(0.1f, 0.2f));
                material.SetTexture("_BumpMap", normalMap);
                material.SetFloat("_BumpScale", 0.75f);
                material.SetTexture("_MetallicGlossMap", metallicMap);
                material.SetFloat("_Metallic", 0.4f);
                material.SetFloat("_Smoothness", 0.2f);
                material.SetColor("_EmissionColor", new Color(1.0f, 0.5f, 0.0f, 0.25f));
                emissionMap = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                emissionMap.SetPixel(0, 0, Color.white);
                emissionMap.Apply();
                material.SetTexture("_EmissionMap", emissionMap);
                material.EnableKeyword("_EMISSION");
                material.SetFloat("_AlphaClip", 1.0f);
                material.SetFloat("_Cutoff", 0.33f);
                material.SetFloat("_Cull", 0.0f);

                meshletCollection = CreateMeshletCollectionAsset(
                    "MaterialCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );

                gameObject = CreateMeshletRendererObject("Renderer_Material", mesh, new[] { material }, out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                using var system = new VividGPUDrivenSystem(new FakeBindlessTextureDescriptorAllocator(16));
                system.PrepareFrame();

                Assert.That(system.SceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(system.SceneData.MaterialRuntimeHeaderCount, Is.EqualTo(1));
                Assert.That(system.SceneData.MaterialParameterLaneCount, Is.EqualTo(4));
                Assert.That(system.SceneData.MaterialResourceCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.InstanceCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.MaterialCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.MaterialRuntimeHeaderCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.MaterialParameterLaneCount, Is.EqualTo(4));
                Assert.That(system.BufferSet.MaterialResourceCount, Is.EqualTo(1));
                Assert.That(
                    system.BufferSet.MaterialProgramCount,
                    Is.EqualTo(
                        MaterialProgramContract.ProductionCatalogProgramCount));
                Assert.That(system.BufferSet.SurfaceBindingCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.MeshLODNodeCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.MeshletCount, Is.EqualTo(1));
                Assert.That(system.BufferSet.SharedVertexCount, Is.EqualTo(3));
                Assert.That(system.BufferSet.SharedIndexCount, Is.EqualTo(3));
                VividMaterialData materialData = system.SceneData.Materials[0];
                VividMaterialRuntimeHeader runtimeHeader = system.SceneData.MaterialRuntimeHeaders[0];
                Assert.That(
                    runtimeHeader.ProgramID,
                    Is.EqualTo(VividMaterialProgramID.StandardSingleSlab));
                Assert.That(runtimeHeader.ParameterAddress, Is.Zero);
                Assert.That(runtimeHeader.ResourceBindingAddress, Is.EqualTo(materialData.SurfaceBindingIndex));
                Assert.That(
                    runtimeHeader.Flags,
                    Is.EqualTo(VividMaterialRuntimeFlags.AlphaClip));
                VividSurfaceBindingData surfaceBindingData = system.SceneData.SurfaceBindings[(int) materialData.SurfaceBindingIndex];
                float4 expectedAlbedo = VividGPUDrivenSceneDataBuilder.ConvertMaterialColorForGPU(
                    new Color(0.25f, 0.5f, 0.75f, 1.0f));
                Assert.That(materialData.AlbedoColor.x, Is.EqualTo(expectedAlbedo.x).Within(0.0001f));
                Assert.That(materialData.AlbedoColor.y, Is.EqualTo(expectedAlbedo.y).Within(0.0001f));
                Assert.That(materialData.AlbedoColor.z, Is.EqualTo(expectedAlbedo.z).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.x, Is.EqualTo(2.0f).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.y, Is.EqualTo(3.0f).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.z, Is.EqualTo(0.1f).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.w, Is.EqualTo(0.2f).Within(0.0001f));
                Assert.That(surfaceBindingData.Flags, Is.EqualTo(
                    VividSurfaceBindingFlags.BaseColor | VividSurfaceBindingFlags.Normal | VividSurfaceBindingFlags.Mask));
                Assert.That(surfaceBindingData.BaseColorResource, Is.EqualTo(15u));
                Assert.That(surfaceBindingData.NormalResource, Is.EqualTo(14u));
                Assert.That(surfaceBindingData.MaskResource, Is.EqualTo(13u));
                Assert.That(materialData.NormalsStrength, Is.EqualTo(0.75f).Within(0.0001f));
                Assert.That(materialData.Metallic, Is.EqualTo(0.4f).Within(0.0001f));
                Assert.That(materialData.Roughness, Is.EqualTo(0.8f).Within(0.0001f));
                float4 expectedEmission = VividGPUDrivenSceneDataBuilder.ConvertMaterialColorForGPU(
                    new Color(1.0f, 0.5f, 0.0f, 0.25f));
                Assert.That(materialData.Emission.x, Is.EqualTo(expectedEmission.x).Within(0.0001f));
                Assert.That(materialData.Emission.y, Is.EqualTo(expectedEmission.y).Within(0.0001f));
                Assert.That(materialData.Emission.w, Is.EqualTo(0.25f).Within(0.0001f));
                Assert.That(materialData.RendererListID, Is.EqualTo(VividRendererListID.CullOff | VividRendererListID.AlphaTest));
                Assert.That(materialData.AlphaClipThreshold, Is.EqualTo(0.33f).Within(0.0001f));

                emissionMap.SetPixel(0, 0, Color.black);
                emissionMap.Apply();
                system.PrepareFrame();
                Assert.That(system.SceneData.Materials[0].Emission.xyz, Is.EqualTo(new float3(0f)));
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection);

                if (baseMap != null)
                {
                    Object.DestroyImmediate(baseMap);
                }

                if (normalMap != null)
                {
                    Object.DestroyImmediate(normalMap);
                }

                if (metallicMap != null)
                {
                    Object.DestroyImmediate(metallicMap);
                }

                if (emissionMap != null)
                {
                    Object.DestroyImmediate(emissionMap);
                }
            }
        }

        [Test]
        public void Build_AppendsTerrainChunksWithSharedFirstLayerSurfaceBinding()
        {
            GameObject gameObject = null;
            VividTerrainData terrainData = null;
            VividMeshletCollectionAsset firstCollection = null;
            VividMeshletCollectionAsset secondCollection = null;
            Texture2D baseMap = null;
            Texture2D normalMap = null;
            Texture2D maskMap = null;

            try
            {
                firstCollection = CreateMeshletCollectionAsset(
                    "TerrainChunk0",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                secondCollection = CreateMeshletCollectionAsset(
                    "TerrainChunk1",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(8.0f, 0.0f, 0.0f), CreateVertex(9.0f, 0.0f, 0.0f), CreateVertex(8.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );

                baseMap = new Texture2D(4, 4) { name = "Terrain Base" };
                normalMap = new Texture2D(4, 4) { name = "Terrain Normal" };
                maskMap = new Texture2D(4, 4) { name = "Terrain Mask" };
                var firstLayer = new VividTerrainLayerData(
                    baseMap,
                    normalMap,
                    maskMap,
                    new Vector2(4.0f, 8.0f),
                    new Vector2(1.0f, 2.0f),
                    Color.white,
                    0.35f,
                    0.75f,
                    0.6f
                );
                var firstBounds = new Bounds(new Vector3(4.0f, 1.0f, 16.0f), new Vector3(8.0f, 2.0f, 32.0f));
                var secondBounds = new Bounds(new Vector3(12.0f, 1.0f, 16.0f), new Vector3(8.0f, 2.0f, 32.0f));
                Bounds expectedTerrainBounds = firstBounds;
                expectedTerrainBounds.Encapsulate(secondBounds);
                terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
                terrainData.Initialize(
                    string.Empty,
                    "SceneBuilderTerrain",
                    33,
                    new Vector3(16.0f, 4.0f, 32.0f),
                    firstBounds,
                    new Vector2Int(2, 1),
                    VividTerrainBakeSettings.Default,
                    null,
                    new[] { firstLayer },
                    new[]
                    {
                        new VividTerrainChunkData(Vector2Int.zero, Vector2Int.zero, new Vector2Int(16, 32), firstBounds, firstCollection),
                        new VividTerrainChunkData(new Vector2Int(1, 0), new Vector2Int(16, 0), new Vector2Int(32, 32), secondBounds, secondCollection),
                    }
                );

                gameObject = new GameObject("Terrain Scene Builder");
                gameObject.layer = 9;
                VividTerrain terrain = gameObject.AddComponent<VividTerrain>();
                terrain.SetData(terrainData);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));
                bool staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend,
                    out bool materialDataChanged,
                    out bool instanceDataChanged
                );

                Assert.That(staticDataChanged, Is.True);
                Assert.That(materialDataChanged, Is.True);
                Assert.That(instanceDataChanged, Is.True);
                Assert.That(sceneData.InstanceCount, Is.EqualTo(2));
                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.MaterialRuntimeHeaderCount, Is.EqualTo(1));
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(1));
                Assert.That(
                    sceneData.MaterialRuntimeHeaders[0].ProgramID,
                    Is.EqualTo(VividMaterialProgramID.Invalid));
                Assert.That(sceneData.MaterialRuntimeHeaders[0].ParameterAddress, Is.Zero);
                Assert.That(sceneData.MeshletCount, Is.EqualTo(2));
                Assert.That(sceneData.Instances[0].MaterialIndex, Is.EqualTo(sceneData.Instances[1].MaterialIndex));
                Assert.That(sceneData.Instances[0].AABBMin.x, Is.EqualTo(firstBounds.min.x).Within(0.0001f));
                Assert.That(sceneData.Instances[1].AABBMin.x, Is.EqualTo(secondBounds.min.x).Within(0.0001f));
                Assert.That(sceneData.Instances[0].PassMask,
                    Is.EqualTo(VividInstancePassMask.Main | VividInstancePassMask.Shadows));

                using var primitiveScene = new VividPrimitiveScene();
                var primitiveAdapter = new VividPrimitiveSceneAdapter();
                primitiveAdapter.Synchronize(
                    primitiveScene,
                    VividMeshletRendererDatabase.instance,
                    sceneData,
                    staticDataChanged,
                    materialDataChanged,
                    0);
                Assert.That(primitiveScene.TryGetHandle(
                    terrain.GetEntityId(),
                    out VividPrimitiveHandle terrainHandle), Is.True);
                Assert.That(terrain.primitiveHandle, Is.EqualTo(terrainHandle));
                Assert.That(primitiveScene.ActiveCullRecords.Length, Is.EqualTo(1));
                Assert.That(primitiveScene.ActiveCullRecords[0].Handle, Is.EqualTo(terrainHandle));
                Assert.That(primitiveScene.ActiveCullRecords[0].CameraLayerMask, Is.EqualTo(1u << 9));
                Assert.That(primitiveScene.ActiveCullRecords[0].BoundsMin.x,
                    Is.EqualTo(expectedTerrainBounds.min.x).Within(0.0001f));
                Assert.That(primitiveScene.ActiveCullRecords[0].BoundsMax.x,
                    Is.EqualTo(expectedTerrainBounds.max.x).Within(0.0001f));
                Assert.That(primitiveScene.GetStats().ActivePrimitiveCount, Is.EqualTo(1));
                Assert.That(primitiveScene.GetStats().ActiveDrawSectionCount, Is.EqualTo(2));
                Assert.That(primitiveScene.GetStats().ActiveGeometryCount, Is.EqualTo(2));
                Assert.That(primitiveScene.GetStats().ActiveMaterialCount, Is.EqualTo(1));
                VividPrimitiveData terrainPrimitive = primitiveScene.PrimitiveTable[terrainHandle.Index];
                VividPrimitiveDrawSectionData firstTerrainSection =
                    primitiveScene.DrawSectionTable[(int) terrainPrimitive.DrawSectionOffset];
                VividPrimitiveDrawSectionData secondTerrainSection =
                    primitiveScene.DrawSectionTable[(int) terrainPrimitive.DrawSectionOffset + 1];
                Assert.That(terrainPrimitive.DrawSectionCount, Is.EqualTo(2u));
                Assert.That((terrainPrimitive.Flags & VividPrimitiveFlags.Terrain) != 0, Is.True);
                Assert.That(firstTerrainSection.GeometryIndex, Is.Not.EqualTo(secondTerrainSection.GeometryIndex));
                Assert.That(firstTerrainSection.MaterialIndex, Is.EqualTo(secondTerrainSection.MaterialIndex));
                Assert.That(firstTerrainSection.MaterialGeneration, Is.EqualTo(secondTerrainSection.MaterialGeneration));
                for (int instanceIndex = 0; instanceIndex < sceneData.InstanceCount; instanceIndex++)
                {
                    VividGPUDrivenInstanceSourceData source = sceneData.InstanceSources[instanceIndex];
                    Assert.That(source.PrimitiveEntityId, Is.EqualTo(terrain.GetEntityId()));
                    Assert.That(source.MaterialEntityId, Is.EqualTo(terrain.GetEntityId()));
                    Assert.That((source.Flags & VividGPUDrivenInstanceSourceFlags.TerrainGeometry) != 0, Is.True);
                    Assert.That((source.Flags & VividGPUDrivenInstanceSourceFlags.TerrainMaterial) != 0, Is.True);
                    VividLegacyInstanceMappingData mapping =
                        primitiveScene.LegacyInstanceMappingTable[instanceIndex];
                    Assert.That(mapping.PrimitiveIndex, Is.EqualTo((uint) terrainHandle.Index));
                    Assert.That(mapping.PrimitiveGeneration, Is.EqualTo(terrainHandle.Generation));
                    Assert.That(mapping.DrawSectionIndex, Is.EqualTo(
                        terrainPrimitive.DrawSectionOffset + (uint) instanceIndex));
                }

                VividMaterialData materialData = sceneData.Materials[0];
                Assert.That(materialData.TextureTilingOffset.x, Is.EqualTo(4.0f).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.y, Is.EqualTo(4.0f).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.z, Is.EqualTo(-0.25f).Within(0.0001f));
                Assert.That(materialData.TextureTilingOffset.w, Is.EqualTo(-0.25f).Within(0.0001f));
                Assert.That(materialData.NormalsStrength, Is.EqualTo(0.6f).Within(0.0001f));
                Assert.That(materialData.Metallic, Is.EqualTo(0.35f).Within(0.0001f));
                Assert.That(materialData.Roughness, Is.EqualTo(0.25f).Within(0.0001f));
                Assert.That(materialData.Padding0,
                    Is.EqualTo((uint) GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness));

                VividSurfaceBindingData binding = sceneData.SurfaceBindings[(int) materialData.SurfaceBindingIndex];
                Assert.That(binding.Flags, Is.EqualTo(
                    VividSurfaceBindingFlags.BaseColor | VividSurfaceBindingFlags.Normal | VividSurfaceBindingFlags.Mask));
                Assert.That(binding.BaseColorResource, Is.Not.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(binding.NormalResource, Is.Not.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(binding.MaskResource, Is.Not.EqualTo(VividSurfaceBindingData.InvalidResource));

                staticDataChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend,
                    out materialDataChanged,
                    out instanceDataChanged
                );
                Assert.That(staticDataChanged, Is.False);
                Assert.That(materialDataChanged, Is.False);
                Assert.That(instanceDataChanged, Is.False);
                Assert.That(sceneData.InstanceCount, Is.EqualTo(2));
                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(1));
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

                if (firstCollection != null)
                {
                    Object.DestroyImmediate(firstCollection);
                }

                if (secondCollection != null)
                {
                    Object.DestroyImmediate(secondCollection);
                }

                if (baseMap != null)
                {
                    Object.DestroyImmediate(baseMap);
                }

                if (normalMap != null)
                {
                    Object.DestroyImmediate(normalMap);
                }

                if (maskMap != null)
                {
                    Object.DestroyImmediate(maskMap);
                }
            }
        }

        [Test]
        public void Build_AppendsTerrainLayerAndControlBindingsForMultiLayerTerrain()
        {
            GameObject gameObject = null;
            VividTerrainData terrainData = null;
            VividVirtualTextureAsset compositeVirtualTexture = null;
            VividVirtualTextureBuiltData compositeBuiltData = null;
            VividMeshletCollectionAsset meshletCollection = null;
            var textures = new List<Texture2D>();

            try
            {
                meshletCollection = CreateMeshletCollectionAsset(
                    "TerrainControlBlendChunk",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 }
                );

                Texture2D baseMap0 = CreateTerrainTexture("Terrain Base 0", textures);
                Texture2D normalMap0 = CreateTerrainTexture("Terrain Normal 0", textures);
                Texture2D maskMap0 = CreateTerrainTexture("Terrain Mask 0", textures);
                Texture2D baseMap1 = CreateTerrainTexture("Terrain Base 1", textures);
                Texture2D normalMap1 = CreateTerrainTexture("Terrain Normal 1", textures);
                Texture2D controlMap = CreateTerrainTexture("Terrain Control 0", textures);
                controlMap.wrapMode = TextureWrapMode.Clamp;

                var layers = new[]
                {
                    new VividTerrainLayerData(
                        baseMap0,
                        normalMap0,
                        maskMap0,
                        new Vector2(4.0f, 8.0f),
                        Vector2.zero,
                        Color.white,
                        0.25f,
                        0.7f,
                        0.5f),
                    new VividTerrainLayerData(
                        baseMap1,
                        normalMap1,
                        null,
                        new Vector2(8.0f, 16.0f),
                        new Vector2(2.0f, 4.0f),
                        Color.white,
                        0.6f,
                        0.2f,
                        0.8f),
                };
                var chunkBounds = new Bounds(
                    new Vector3(8.0f, 2.0f, 16.0f),
                    new Vector3(16.0f, 4.0f, 32.0f));
                terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
                terrainData.Initialize(
                    string.Empty,
                    "TerrainControlBlend",
                    33,
                    new Vector3(16.0f, 4.0f, 32.0f),
                    chunkBounds,
                    Vector2Int.one,
                    VividTerrainBakeSettings.Default,
                    null,
                    layers,
                    new[]
                    {
                        new VividTerrainChunkData(
                            Vector2Int.zero,
                            Vector2Int.zero,
                            new Vector2Int(32, 32),
                            chunkBounds,
                            meshletCollection),
                    },
                    new[] { controlMap }
                );
                compositeVirtualTexture = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
                compositeVirtualTexture.name = "Terrain Composite Surface";
                compositeBuiltData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
                InitializeCompositeBuiltData(compositeBuiltData, contentVersion: 1u);
                compositeVirtualTexture.Initialize(compositeBuiltData);
                terrainData.SetCompositeVirtualTexture(compositeVirtualTexture);

                gameObject = new GameObject("Terrain Control Blend Scene Builder");
                VividTerrain terrain = gameObject.AddComponent<VividTerrain>();
                terrain.SetData(terrainData);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(
                    new FakeBindlessTextureDescriptorAllocator(16));

                builder.Build(sceneData, VividMeshletRendererDatabase.instance, textureBackend);

                Assert.That(sceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.SurfaceBindingCount, Is.EqualTo(3));
                Assert.That(sceneData.TerrainMaterialCount, Is.EqualTo(1));
                Assert.That(sceneData.TerrainLayerCount, Is.EqualTo(2));

                VividMaterialData materialData = sceneData.Materials[0];
                Assert.That(
                    materialData.MaterialFlags & VividMaterialFlags.Terrain,
                    Is.EqualTo(VividMaterialFlags.Terrain));
                Assert.That(materialData.SurfaceBindingIndex, Is.EqualTo(0u));
                Assert.That(materialData.Padding1, Is.EqualTo(0u));

                VividTerrainMaterialData terrainMaterialData = sceneData.TerrainMaterials[0];
                Assert.That(terrainMaterialData.LayerStartIndex, Is.EqualTo(0u));
                Assert.That(terrainMaterialData.LayerCount, Is.EqualTo(2u));
                Assert.That(terrainMaterialData.ControlBindingIndex0, Is.EqualTo(2u));
                Assert.That(
                    terrainMaterialData.ControlBindingIndex1,
                    Is.EqualTo(VividSurfaceBindingData.InvalidResource));

                Assert.That(sceneData.TerrainLayers[0].SurfaceBindingIndex, Is.EqualTo(0u));
                Assert.That(sceneData.TerrainLayers[1].SurfaceBindingIndex, Is.EqualTo(1u));
                Assert.That(sceneData.TerrainLayers[1].TextureTilingOffset.x, Is.EqualTo(2.0f).Within(0.0001f));
                Assert.That(sceneData.TerrainLayers[1].TextureTilingOffset.y, Is.EqualTo(2.0f).Within(0.0001f));
                Assert.That(sceneData.TerrainLayers[1].TextureTilingOffset.z, Is.EqualTo(-0.25f).Within(0.0001f));
                Assert.That(sceneData.TerrainLayers[1].TextureTilingOffset.w, Is.EqualTo(-0.25f).Within(0.0001f));

                VividSurfaceBindingData controlBinding = sceneData.SurfaceBindings[2];
                Assert.That(controlBinding.Flags, Is.EqualTo(VividSurfaceBindingFlags.Mask));
                Assert.That(controlBinding.BaseColorResource, Is.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(controlBinding.NormalResource, Is.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(controlBinding.MaskResource, Is.Not.EqualTo(VividSurfaceBindingData.InvalidResource));
                Assert.That(controlBinding.UVScaleBias.x, Is.LessThan(0.0f));

                var compositeSceneData = new VividGPUDrivenSceneData();
                var compositeBuilder = new VividGPUDrivenSceneDataBuilder();
                using var compositeBackend = new CompositeCapableTextureBackend(compositeVirtualTexture);
                compositeBuilder.Build(
                    compositeSceneData,
                    VividMeshletRendererDatabase.instance,
                    compositeBackend);

                Assert.That(compositeSceneData.MaterialCount, Is.EqualTo(1));
                Assert.That(compositeSceneData.SurfaceBindingCount, Is.EqualTo(1));
                Assert.That(compositeSceneData.TerrainMaterialCount, Is.EqualTo(0));
                Assert.That(compositeSceneData.TerrainLayerCount, Is.EqualTo(0));
                VividMaterialData compositeMaterial = compositeSceneData.Materials[0];
                Assert.That(
                    compositeMaterial.MaterialFlags & VividMaterialFlags.Terrain,
                    Is.EqualTo(VividMaterialFlags.None));
                Assert.That(compositeMaterial.TextureTilingOffset, Is.EqualTo(new float4(1.0f, 1.0f, 0.0f, 0.0f)));
                Assert.That(compositeMaterial.NormalsStrength, Is.EqualTo(1.0f));
                Assert.That(
                    compositeMaterial.Padding0,
                    Is.EqualTo((uint) GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness));

                var terrainRVTSceneData = new VividGPUDrivenSceneData();
                var terrainRVTBuilder = new VividGPUDrivenSceneDataBuilder();
                using var terrainRVTBackend = new CompositeCapableTextureBackend(
                    compositeVirtualTexture,
                    terrainRVTRecordIndex: 17u);
                terrainRVTBuilder.Build(
                    terrainRVTSceneData,
                    VividMeshletRendererDatabase.instance,
                    terrainRVTBackend);

                Assert.That(terrainRVTSceneData.SurfaceBindingCount, Is.EqualTo(1));
                Assert.That(terrainRVTSceneData.TerrainMaterialCount, Is.Zero);
                Assert.That(terrainRVTSceneData.TerrainLayerCount, Is.Zero);
                VividMaterialData terrainRVTMaterial = terrainRVTSceneData.Materials[0];
                Assert.That(
                    terrainRVTMaterial.MaterialFlags & VividMaterialFlags.TerrainRuntimeVirtualTexture,
                    Is.EqualTo(VividMaterialFlags.TerrainRuntimeVirtualTexture));
                Assert.That(
                    terrainRVTMaterial.MaterialFlags & VividMaterialFlags.Terrain,
                    Is.EqualTo(VividMaterialFlags.None));
                Assert.That(terrainRVTMaterial.Padding1, Is.EqualTo(17u));

                compositeBuilder.Build(
                    compositeSceneData,
                    VividMeshletRendererDatabase.instance,
                    compositeBackend,
                    out bool unchangedMaterialData);
                Assert.That(unchangedMaterialData, Is.False);

                InitializeCompositeBuiltData(compositeBuiltData, contentVersion: 2u);
                compositeBuilder.Build(
                    compositeSceneData,
                    VividMeshletRendererDatabase.instance,
                    compositeBackend,
                    out bool changedMaterialData);
                Assert.That(changedMaterialData, Is.True);
            }
            finally
            {
                if (gameObject != null)
                    Object.DestroyImmediate(gameObject);
                if (terrainData != null)
                    Object.DestroyImmediate(terrainData);
                if (compositeVirtualTexture != null)
                    Object.DestroyImmediate(compositeVirtualTexture);
                if (compositeBuiltData != null)
                    Object.DestroyImmediate(compositeBuiltData);
                if (meshletCollection != null)
                    Object.DestroyImmediate(meshletCollection);
                for (int textureIndex = 0; textureIndex < textures.Count; textureIndex++)
                {
                    if (textures[textureIndex] != null)
                        Object.DestroyImmediate(textures[textureIndex]);
                }
            }
        }

        private static void InitializeCompositeBuiltData(
            VividVirtualTextureBuiltData builtData,
            uint contentVersion)
        {
            builtData.Initialize(
                string.Empty,
                string.Empty,
                pageSize: 128,
                borderSize: 4,
                virtualPageCountX: 1,
                virtualPageCountY: 1,
                mipCount: 1,
                Array.Empty<VividVirtualTextureLayerDescriptor>(),
                Array.Empty<VividVirtualTextureChunkDescriptor>(),
                Array.Empty<VividVirtualTextureTileDescriptor>(),
                new[] { 0 },
                new byte[] { 0 },
                buildProfile: VividVirtualTextureBuildProfile.GPUDrivenSurface,
                contentLayerMask: 7,
                contentVersion: contentVersion,
                addressMode: VividVirtualTextureAddressMode.Clamp);
        }

        private sealed class CompositeCapableTextureBackend :
            IGPUDrivenTextureBackend,
            IGPUDrivenTerrainRuntimeVirtualTextureBackend
        {
            private readonly VividVirtualTextureAsset m_CompositeAsset;
            private readonly uint m_TerrainRVTRecordIndex;

            internal CompositeCapableTextureBackend(
                VividVirtualTextureAsset compositeAsset,
                uint terrainRVTRecordIndex = VividSurfaceBindingData.InvalidResource)
            {
                m_CompositeAsset = compositeAsset;
                m_TerrainRVTRecordIndex = terrainRVTRecordIndex;
            }

            public string DisplayName => "Composite Test";

            public bool IsAvailable => true;

            public string UnavailableReason => string.Empty;

            public uint BindingRevision => 0u;

            public bool TerrainRuntimeVirtualTextureEnabled =>
                m_TerrainRVTRecordIndex != VividSurfaceBindingData.InvalidResource;

            public void PrepareFrame()
            {
            }

            public void ResetPerFrameStats()
            {
            }

            public bool CanUseStreamedVirtualTexture(VividVirtualTextureAsset asset)
            {
                return asset == m_CompositeAsset;
            }

            public bool TryGetOrCreateTerrainRuntimeVirtualTexture(
                VividTerrain terrain,
                VividTerrainData terrainData,
                uint revision,
                out uint recordIndex)
            {
                recordIndex = m_TerrainRVTRecordIndex;
                return TerrainRuntimeVirtualTextureEnabled;
            }

            public void UpdateTerrainRuntimeVirtualTextures(Camera renderingCamera, int frameIndex)
            {
            }

            public void BindTerrainRuntimeVirtualTextureGlobals(CommandBuffer cmd)
            {
            }

            public VividSurfaceBindingData CreateSurfaceBinding(in GPUDrivenSurfaceTextureSet textures)
            {
                bool composite = textures.StreamedVirtualTexture == m_CompositeAsset;
                return new VividSurfaceBindingData
                {
                    BaseColorResource = composite ? 1u : VividSurfaceBindingData.InvalidResource,
                    NormalResource = composite ? 2u : VividSurfaceBindingData.InvalidResource,
                    MaskResource = composite ? 3u : VividSurfaceBindingData.InvalidResource,
                    Flags = composite
                        ? VividSurfaceBindingFlags.BaseColor
                          | VividSurfaceBindingFlags.Normal
                          | VividSurfaceBindingFlags.Mask
                        : VividSurfaceBindingFlags.None,
                    UVScaleBias = new float4(-1.0f, -1.0f, 0.0f, 0.0f),
                };
            }

            public GPUDrivenTextureBackendStats GetStats()
            {
                return default;
            }

            public void Dispose()
            {
            }
        }

        [Test]
        public void Build_RejectsTerrainWhenChunkChangesToUnsupportedLODCount()
        {
            GameObject gameObject = null;
            VividTerrainData terrainData = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                meshletCollection = CreateMeshletCollectionAsset(
                    "TerrainChunk",
                    0,
                    VividTerrainData.MinimumChunkLODCount,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 }
                );
                var chunkBounds = new Bounds(
                    new Vector3(8.0f, 2.0f, 8.0f),
                    new Vector3(16.0f, 4.0f, 16.0f)
                );
                terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
                terrainData.Initialize(
                    string.Empty,
                    "RuntimeLODMutation",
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

                gameObject = new GameObject("Terrain Unsupported LOD");
                VividTerrain terrain = gameObject.AddComponent<VividTerrain>();
                terrain.SetData(terrainData);
                Assert.That(
                    VividMeshletRendererDatabase.instance.TryGetTerrainData(terrain, out var trackedData),
                    Is.True
                );
                Assert.That((trackedData.flags & VividMeshletRendererFlags.Valid) != 0, Is.True);

                meshletCollection.MeshLODLevelCount = terrainData.BakeSettings.MaxMeshLODLevelCount + 1;

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(
                    new FakeBindlessTextureDescriptorAllocator(16)
                );
                builder.Build(sceneData, VividMeshletRendererDatabase.instance, textureBackend);

                Assert.That(terrainData.TryValidate(out string reason), Is.False);
                Assert.That(reason, Does.Contain("exceeding its baked limit"));
                Assert.That(sceneData.InstanceCount, Is.Zero);
                Assert.That(sceneData.MeshletCount, Is.Zero);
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

        [Test]
        public void Build_AppendsTerrainChunkLODHierarchyForGPUSelection()
        {
            GameObject gameObject = null;
            VividTerrainData terrainData = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                meshletCollection = CreateMeshletCollectionAsset(
                    "TerrainChunkLODHierarchy",
                    0,
                    2,
                    new[]
                    {
                        CreateMeshLODNode(0, 1, 0),
                        CreateMeshLODNode(1, 1, 1),
                    },
                    new[]
                    {
                        CreateMeshlet(0, 0, 3, 1),
                        CreateMeshlet(3, 3, 3, 1),
                    },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2, 0, 1, 2 }
                );
                var chunkBounds = new Bounds(
                    new Vector3(8.0f, 2.0f, 8.0f),
                    new Vector3(16.0f, 4.0f, 16.0f)
                );
                terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
                terrainData.Initialize(
                    string.Empty,
                    "TerrainLODHierarchy",
                    17,
                    new Vector3(16.0f, 4.0f, 16.0f),
                    chunkBounds,
                    Vector2Int.one,
                    new VividTerrainBakeSettings(
                        1,
                        16,
                        optimizeVertexCache: true,
                        maxMeshLODLevelCount: 2
                    ),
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

                gameObject = new GameObject("Terrain LOD Hierarchy");
                VividTerrain terrain = gameObject.AddComponent<VividTerrain>();
                terrain.SetData(terrainData);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(
                    new FakeBindlessTextureDescriptorAllocator(16)
                );
                builder.Build(sceneData, VividMeshletRendererDatabase.instance, textureBackend);

                Assert.That(terrainData.IsValid, Is.True);
                Assert.That(terrainData.GeometryChunkLODRange, Is.EqualTo(new Vector2Int(2, 2)));
                Assert.That(sceneData.InstanceCount, Is.EqualTo(1));
                Assert.That(sceneData.MeshLODNodeCount, Is.EqualTo(2));
                Assert.That(sceneData.MeshletCount, Is.EqualTo(2));
                Assert.That(sceneData.Instances[0].MeshLODLevelCount, Is.EqualTo(2u));
                Assert.That(sceneData.Instances[0].TotalMeshLODCount, Is.EqualTo(2u));
                Assert.That(sceneData.MeshLODNodes[0].LevelIndex, Is.EqualTo(0u));
                Assert.That(sceneData.MeshLODNodes[1].LevelIndex, Is.EqualTo(1u));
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

        [TestCase(1)]
        [TestCase(16)]
        public void PrepareFrame_DoesNotAllocate_WhenFallbackAndProxyMaterialSceneIsStable(int rendererCount)
        {
            var gameObjects = new GameObject[rendererCount];
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset firstMeshletCollection = null;
            VividMeshletCollectionAsset secondMeshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateTwoSubMeshMesh("StablePrepareFrameMesh");
                material = CreateTestMaterial();
                firstMeshletCollection = CreateMeshletCollectionAsset(
                    "StablePrepareFrameCollection0",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                secondMeshletCollection = CreateMeshletCollectionAsset(
                    "StablePrepareFrameCollection1",
                    1,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
                {
                    gameObjects[rendererIndex] = CreateMeshletRendererObject(
                        "Renderer_StablePrepareFrame",
                        mesh,
                        new[] { material, material },
                        out MeshletRenderer meshletRenderer);
                    meshletRenderer.SetMeshletCollections(
                        new[] { firstMeshletCollection, secondMeshletCollection });
                    meshletRenderer.SetMaterialProxies(
                        new[] { materialProxy, null });
                    VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);
                }

                using var system = new VividGPUDrivenSystem(new FakeBindlessTextureDescriptorAllocator(16));
                system.PrepareFrame(reportStats: false);
                system.PrepareFrame(reportStats: false);

                var allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
                for (int index = 0; index < 32; index++)
                {
                    system.PrepareFrame(reportStats: false);
                }

                var allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                Assert.That(allocatedBytes, Is.Zero);
            }
            finally
            {
                for (int rendererIndex = 0; rendererIndex < gameObjects.Length; rendererIndex++)
                {
                    if (gameObjects[rendererIndex] != null)
                        Object.DestroyImmediate(gameObjects[rendererIndex]);
                }
                DestroyTestObjects(
                    null,
                    null,
                    material,
                    mesh,
                    firstMeshletCollection,
                    secondMeshletCollection,
                    materialProxy);
            }
        }

        [Test]
        public void CanSkipBuild_SkipsWithoutAllocatingAndInvalidatesOnProxyOrMeshChanges()
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;
            GPUDrivenMaterialProxy materialProxy = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("CanSkipBuild_Mesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "CanSkipBuild_Collection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0.0f, 0.0f, 0.0f), CreateVertex(1.0f, 0.0f, 0.0f), CreateVertex(0.0f, 1.0f, 0.0f) },
                    new byte[] { 0, 1, 2 }
                );
                materialProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                materialProxy.SourceMaterial = material;

                gameObject = CreateMeshletRendererObject(
                    "Renderer_CanSkipBuildGate",
                    mesh,
                    new[] { material },
                    out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var builder = new VividGPUDrivenSceneDataBuilder();
                var sceneData = new VividGPUDrivenSceneData();
                using var textureBackend = new BindlessGPUDrivenTextureBackend(new FakeBindlessTextureDescriptorAllocator(16));

                bool staticChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend,
                    out bool materialChanged,
                    out bool instanceChanged);
                Assert.That(staticChanged, Is.True);
                Assert.That(sceneData.Instances.Count, Is.EqualTo(1));

                // Warm up steady skip path
                builder.Build(sceneData, VividMeshletRendererDatabase.instance, textureBackend, out materialChanged, out instanceChanged);
                Assert.That(materialChanged, Is.False);
                Assert.That(instanceChanged, Is.False);

                long before = global::System.GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 64; i++)
                {
                    bool s = builder.Build(
                        sceneData,
                        VividMeshletRendererDatabase.instance,
                        textureBackend,
                        out bool m,
                        out bool inst);
                    Assert.That(s, Is.False);
                    Assert.That(m, Is.False);
                    Assert.That(inst, Is.False);
                }
                long allocated = global::System.GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);

                // Proxy mutation must immediately break ProxyRevision skip gate
                materialProxy.BaseColor = new Color(0.25f, 0.5f, 0.75f, 1.0f);
                staticChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend,
                    out materialChanged,
                    out instanceChanged);
                Assert.That(staticChanged, Is.False);
                Assert.That(materialChanged, Is.True);

                // Mesh destruction must immediately break Renderability skip gate synchronously
                Object.DestroyImmediate(mesh);
                mesh = null;
                staticChanged = builder.Build(
                    sceneData,
                    VividMeshletRendererDatabase.instance,
                    textureBackend,
                    out materialChanged,
                    out instanceChanged);
                Assert.That(staticChanged, Is.True);
                Assert.That(sceneData.Instances.Count, Is.Zero);
            }
            finally
            {
                DestroyTestObjects(
                    gameObject,
                    null,
                    material,
                    mesh,
                    meshletCollection,
                    null,
                    materialProxy);
            }
        }

        [TestCase(0, false)] // Only B's tracked content changes.
        [TestCase(1, true)]  // A stops drawing while B's content changes.
        [TestCase(2, true)]  // B's resource journal does not cover A.
        [TestCase(3, false)] // A's own resource journal covers its old bounds.
        [TestCase(4, false)] // A's removal is covered, even after database compaction.
        public void PrepareFrame_StaticShadowInvalidationRequiresCompleteCoverage(
            int changeMode, bool requiresFullRefresh)
        {
            GameObject firstObject = null;
            GameObject secondObject = null;
            Mesh mesh = null;
            Material material = null;
            GPUDrivenMaterialProxy firstProxy = null;
            GPUDrivenMaterialProxy secondProxy = null;
            VividMeshletCollectionAsset collection = null;
            try
            {
                mesh = CreateSingleSubMeshMesh("ShadowCoverageMesh");
                material = CreateTestMaterial();
                collection = CreateMeshletCollectionAsset("ShadowCoverageCollection", 0, 1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[] { CreateVertex(0, 0, 0), CreateVertex(1, 0, 0), CreateVertex(0, 1, 0) },
                    new byte[] { 0, 1, 2 });
                firstProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                secondProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
                firstProxy.SourceMaterial = material;
                secondProxy.SourceMaterial = material;
                firstObject = CreateMeshletRendererObject("ShadowCoverageA", mesh,
                    new[] { material }, out MeshletRenderer firstRenderer);
                secondObject = CreateMeshletRendererObject("ShadowCoverageB", mesh,
                    new[] { material }, out MeshletRenderer secondRenderer);
                firstObject.isStatic = true;
                secondObject.isStatic = true;
                secondObject.transform.position = new Vector3(100, 0, 0);
                firstRenderer.SetMeshletCollections(new[] { collection });
                secondRenderer.SetMeshletCollections(new[] { collection });
                firstRenderer.SetMaterialProxies(new[] { firstProxy });
                secondRenderer.SetMaterialProxies(new[] { secondProxy });
                var database = VividMeshletRendererDatabase.instance;
                database.UpdateRendererData(firstRenderer);
                database.UpdateRendererData(secondRenderer);
                using var system = new VividGPUDrivenSystem(new FakeBindlessTextureDescriptorAllocator(16));
                system.PrepareFrame(reportStats: false);
                var scene = system.PrimitiveScene;
                Assert.That(system.SceneData.InstanceCount, Is.EqualTo(2));
                scene.AcknowledgeStaticShadowInvalidations(scene.StaticShadowRevision);
                uint cachedRevision = scene.StaticShadowRevision;
                uint bindingRevision = system.TextureBindingRevision;

                secondProxy.Cutoff += 0.125f;
                if (changeMode >= 1 && changeMode <= 3)
                    firstProxy.Model = GPUDrivenMaterialProxyModel.DualSlab; // Missing definition: fail closed.
                if (changeMode == 2)
                    database.UpdateRendererData(secondRenderer);
                if (changeMode == 3)
                    database.UpdateRendererData(firstRenderer);
                if (changeMode == 4)
                    firstObject.SetActive(false);

                system.PrepareFrame(reportStats: false);
                Assert.That(system.SceneData.InstanceCount, Is.EqualTo(changeMode == 0 ? 2 : 1));
                Assert.That(system.TextureBindingRevision, Is.EqualTo(bindingRevision));
                Assert.That(scene.StaticShadowRevision, Is.Not.EqualTo(cachedRevision));
                Assert.That(scene.StaticShadowInvalidationRequiresFullRefresh, Is.EqualTo(requiresFullRefresh));
                if (!requiresFullRefresh)
                {
                    bool coversFirst = false;
                    bool coversSecond = false;
                    foreach (var bounds in scene.PendingStaticShadowInvalidationBounds)
                    {
                        coversFirst |= bounds.BoundsMin.x < 10f;
                        coversSecond |= bounds.BoundsMin.x > 90f;
                    }
                    Assert.That(coversFirst, Is.EqualTo(changeMode != 0));
                    Assert.That(coversSecond, Is.True);
                }
            }
            finally
            {
                DestroyTestObjects(firstObject, secondObject, mesh, material, firstProxy, secondProxy, collection);
            }
        }

        [Test]
        public void ShadowSourceSnapshots_TrackExactSectionsAndReuseStorageWithoutAllocations()
        {
            var first = new GameObject("ShadowSourceSnapshotA");
            var second = new GameObject("ShadowSourceSnapshotB");
            try
            {
                EntityId a = first.GetEntityId();
                EntityId b = second.GetEntityId();
                var a0 = new VividGPUDrivenInstanceSourceData(a, a, a, 0, VividGPUDrivenInstanceSourceFlags.MaterialProxy);
                var a1 = new VividGPUDrivenInstanceSourceData(a, a, a, 1, VividGPUDrivenInstanceSourceFlags.MaterialProxy);
                var b0 = new VividGPUDrivenInstanceSourceData(b, b, b, 0, VividGPUDrivenInstanceSourceFlags.MaterialProxy);
                var baseline = new[] { a0, a1, b0 };
                var reordered = new[] { b0, a1, a0 };
                var changed = new[] { a0,
                    new VividGPUDrivenInstanceSourceData(a, a, b, 1, VividGPUDrivenInstanceSourceFlags.MaterialProxy),
                    new VividGPUDrivenInstanceSourceData(b, a, b, 0, VividGPUDrivenInstanceSourceFlags.MaterialProxy) };
                var flagsChanged = new[] { a0, a1,
                    new VividGPUDrivenInstanceSourceData(b, b, b, 0, VividGPUDrivenInstanceSourceFlags.TerrainMaterial) };
                var removed = new[] { a0 };
                var builder = new VividGPUDrivenSceneDataBuilder();
                var changedIds = (HashSet<EntityId>)typeof(VividGPUDrivenSceneDataBuilder)
                    .GetField("m_ChangedShadowSourceIds", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(builder);
                builder.TrackShadowSourceChanges(baseline);
                builder.TrackShadowSourceChanges(reordered);
                Assert.That(changedIds, Is.Empty);
                builder.TrackShadowSourceChanges(changed);
                Assert.That(changedIds, Is.EquivalentTo(new[] { a, b }));
                builder.TrackShadowSourceChanges(baseline);
                builder.TrackShadowSourceChanges(flagsChanged);
                Assert.That(changedIds, Is.EquivalentTo(new[] { b }));
                builder.TrackShadowSourceChanges(removed);
                Assert.That(changedIds, Is.EquivalentTo(new[] { a, b }));

                // Both dictionary snapshots and the changed-ID set are warmed,
                // including removal/reappearance, before measuring steady reuse.
                for (int index = 0; index < 8; index++)
                {
                    builder.TrackShadowSourceChanges(baseline);
                    builder.TrackShadowSourceChanges(changed);
                    builder.TrackShadowSourceChanges(removed);
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int index = 0; index < 256; index++)
                {
                    builder.TrackShadowSourceChanges(baseline);
                    builder.TrackShadowSourceChanges(changed);
                    builder.TrackShadowSourceChanges(removed);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
            }
            finally
            {
                DestroyTestObjects(first, second);
            }
        }

        private static MaterialGraphCompilationResult CreateCompilationResult(
            CompiledMaterialProgram program)
        {
            return new MaterialGraphCompilationResult(
                program,
                program.Module,
                new MaterialGraphProvenance(
                    new Dictionary<string, HashSet<int>>(),
                    new Dictionary<string, HashSet<int>>()),
                Array.Empty<MaterialGraphDiagnostic>());
        }

        private static GameObject CreateMeshletRendererObject(
            string name,
            Mesh mesh,
            Material[] materials,
            out MeshletRenderer meshletRenderer
        )
        {
            var gameObject = new GameObject(name);
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer meshRenderer = gameObject.AddComponent<MeshRenderer>();
            meshRenderer.sharedMaterials = materials;
            meshletRenderer = gameObject.AddComponent<MeshletRenderer>();
            meshletRenderer.CaptureSourceFromRenderer(meshRenderer);
            return gameObject;
        }

        private static GPUDrivenSurfaceTextureSet BuildAndCaptureMaterialProxyTextures(
            GPUDrivenMaterialProxy materialProxy,
            CapturingTextureBackend textureBackend)
        {
            GameObject gameObject = null;
            Mesh mesh = null;
            Material material = null;
            VividMeshletCollectionAsset meshletCollection = null;

            try
            {
                mesh = CreateSingleSubMeshMesh("CapturedProxyTextureMesh");
                material = CreateTestMaterial();
                meshletCollection = CreateMeshletCollectionAsset(
                    "CapturedProxyTextureCollection",
                    0,
                    1,
                    new[] { CreateMeshLODNode(0, 1, 0) },
                    new[] { CreateMeshlet(0, 0, 3, 1) },
                    new[]
                    {
                        CreateVertex(0.0f, 0.0f, 0.0f),
                        CreateVertex(1.0f, 0.0f, 0.0f),
                        CreateVertex(0.0f, 1.0f, 0.0f),
                    },
                    new byte[] { 0, 1, 2 });
                gameObject = CreateMeshletRendererObject(
                    "Renderer_CapturedProxyTextures",
                    mesh,
                    new[] { material },
                    out MeshletRenderer meshletRenderer);
                meshletRenderer.SetMeshletCollections(new[] { meshletCollection });
                meshletRenderer.SetMaterialProxies(new[] { materialProxy });
                VividMeshletRendererDatabase.instance.UpdateRendererData(meshletRenderer);

                var sceneData = new VividGPUDrivenSceneData();
                var builder = new VividGPUDrivenSceneDataBuilder();
                builder.Build(sceneData, VividMeshletRendererDatabase.instance, textureBackend);

                Assert.That(textureBackend.CreateSurfaceBindingCallCount, Is.EqualTo(1));
                return textureBackend.LastTextures;
            }
            finally
            {
                DestroyTestObjects(gameObject, null, material, mesh, meshletCollection);
            }
        }

        private static void SetLegacyDualTexturePayload(
            GPUDrivenMaterialProxy materialProxy,
            Texture2D baseMap,
            Texture2D bumpMap,
            Texture2D maskMap,
            VividVirtualTextureAsset streamedVirtualTexture)
        {
            var serializedProxy = new SerializedObject(materialProxy);
            serializedProxy.FindProperty("m_TextureMode").enumValueIndex =
                (int) GPUDrivenMaterialProxyTextureMode.Bindless;
            serializedProxy.FindProperty("m_BaseMap").objectReferenceValue = baseMap;
            serializedProxy.FindProperty("m_BumpMap").objectReferenceValue = bumpMap;
            serializedProxy.FindProperty("m_MaskMap").objectReferenceValue = maskMap;
            serializedProxy.FindProperty("m_StreamedVirtualTexture").objectReferenceValue =
                streamedVirtualTexture;
            serializedProxy.ApplyModifiedPropertiesWithoutUndo();

            MethodInfo onValidateMethod = typeof(GPUDrivenMaterialProxy).GetMethod(
                "OnValidate",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(onValidateMethod, Is.Not.Null);
            onValidateMethod.Invoke(materialProxy, null);

            Assert.That(materialProxy.TextureMode, Is.EqualTo(GPUDrivenMaterialProxyTextureMode.Bindless));
            Assert.That(materialProxy.BaseMap, Is.SameAs(baseMap));
            Assert.That(materialProxy.BumpMap, Is.SameAs(bumpMap));
            Assert.That(materialProxy.MaskMap, Is.SameAs(maskMap));
            Assert.That(materialProxy.StreamedVirtualTexture, Is.SameAs(streamedVirtualTexture));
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
                tangents = new[]
                {
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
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

        private static Mesh CreateTwoSubMeshMesh(string meshName)
        {
            var mesh = CreateSingleSubMeshMesh(meshName);
            mesh.subMeshCount = 2;
            mesh.SetTriangles(new[] { 0, 2, 1 }, 0, true);
            mesh.SetTriangles(new[] { 1, 2, 3 }, 1, true);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static VividMeshletCollectionAsset CreateMeshletCollectionAsset(
            string name,
            int sourceSubmeshIndex,
            int meshLODLevelCount,
            VividMeshLODNode[] meshLODNodes,
            VividMeshlet[] meshlets,
            VividMeshletVertex[] vertices,
            byte[] indices
        )
        {
            var asset = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
            var meshLODLevelNodeCounts = new int[Mathf.Max(1, meshLODLevelCount)];
            for (int nodeIndex = 0; nodeIndex < meshLODNodes.Length; nodeIndex++)
            {
                int levelIndex = Mathf.Clamp((int) meshLODNodes[nodeIndex].LevelIndex, 0, meshLODLevelNodeCounts.Length - 1);
                meshLODLevelNodeCounts[levelIndex]++;
            }

            asset.name = name;
            asset.SourceSubmeshIndex = sourceSubmeshIndex;
            asset.Bounds = new Bounds(Vector3.zero, Vector3.one);
            asset.MeshLODLevelCount = meshLODLevelCount;
            asset.LeafMeshletCount = meshlets.Length;
            asset.MeshLODLevelNodeCounts = meshLODLevelNodeCounts;
            asset.SetMeshData(meshLODLevelNodeCounts, meshLODNodes, meshlets, vertices, indices);
            asset.Meshlets = meshlets;
            asset.VertexBuffer = vertices;
            asset.IndexBuffer = indices;
            return asset;
        }

        private static Texture2D CreateTerrainTexture(string name, List<Texture2D> textures)
        {
            var texture = new Texture2D(4, 4)
            {
                name = name,
            };
            textures.Add(texture);
            return texture;
        }

        private static VividMeshLODNode CreateMeshLODNode(uint meshletStartIndex, uint meshletCount, uint levelIndex)
        {
            return new VividMeshLODNode
            {
                MeshletStartIndex = meshletStartIndex,
                MeshletCount = meshletCount,
                LevelIndex = levelIndex,
                Bounds = new float4(0.0f, 0.0f, 0.0f, 1.0f),
                ParentBounds = new float4(0.0f, 0.0f, 0.0f, 1.0f),
                ParentError = -1.0f,
                Error = 0.0f,
            };
        }

        private static VividMeshlet CreateMeshlet(uint vertexOffset, uint triangleOffset, uint vertexCount, uint triangleCount)
        {
            return new VividMeshlet
            {
                VertexOffset = vertexOffset,
                TriangleOffset = triangleOffset,
                VertexCount = vertexCount,
                TriangleCount = triangleCount,
                BoundingSphere = new float4(0.0f, 0.0f, 0.0f, 1.0f),
                ConeApexCutoff = new float4(0.0f, 0.0f, 1.0f, 0.0f),
                ConeAxis = new float4(0.0f, 0.0f, 1.0f, 0.0f),
            };
        }

        private static VividMeshletVertex CreateVertex(float x, float y, float z)
        {
            return VividMeshletVertexPacking.Pack(
                new float3(x, y, z),
                new float3(0.0f, 0.0f, 1.0f),
                new float4(1.0f, 0.0f, 0.0f, 1.0f),
                new float2(x, y)
            );
        }

        private static void DestroyTestObjects(
            GameObject firstGameObject,
            GameObject secondGameObject,
            params Object[] objects
        )
        {
            if (firstGameObject != null)
            {
                Object.DestroyImmediate(firstGameObject);
            }

            if (secondGameObject != null)
            {
                Object.DestroyImmediate(secondGameObject);
            }

            foreach (Object instance in objects)
            {
                if (instance != null)
                {
                    Object.DestroyImmediate(instance);
                }
            }
        }

        private sealed class FakeBindlessTextureDescriptorAllocator : IBindlessTextureDescriptorAllocator
        {
            public FakeBindlessTextureDescriptorAllocator(uint descriptorHeapCount)
            {
                DescriptorHeapCount = descriptorHeapCount;
                DescriptorCapacity = descriptorHeapCount;
            }

            public bool IsAvailable => true;

            public uint DescriptorHeapCount { get; }
            public uint DescriptorStartIndex { get; }
            public uint DescriptorCapacity { get; }

            public ulong CompletedFrameFenceValue => 0ul;

            public ulong PendingFrameFenceValue => 1ul;

            public string UnavailableReason => string.Empty;

            public uint CreateSRVDescriptorCallCountThisFrame { get; private set; }

            public void ResetPerFrameStats()
            {
                CreateSRVDescriptorCallCountThisFrame = 0;
            }

            public bool TryCreateTextureDescriptor(Texture texture, uint index)
            {
                CreateSRVDescriptorCallCountThisFrame++;
                return true;
            }
        }

        private class CapturingTextureBackend : IGPUDrivenTextureBackend
        {
            public string DisplayName => "Capturing";

            public bool IsAvailable => true;

            public string UnavailableReason => string.Empty;

            public uint BindingRevision => 0u;

            internal int CreateSurfaceBindingCallCount { get; private set; }

            internal GPUDrivenSurfaceTextureSet LastTextures { get; private set; }

            public void PrepareFrame()
            {
            }

            public void ResetPerFrameStats()
            {
            }

            public virtual bool CanUseStreamedVirtualTexture(
                VividVirtualTextureAsset asset)
            {
                return false;
            }

            public virtual VividSurfaceBindingData CreateSurfaceBinding(in GPUDrivenSurfaceTextureSet textures)
            {
                CreateSurfaceBindingCallCount++;
                LastTextures = textures;
                return default;
            }

            public GPUDrivenTextureBackendStats GetStats()
            {
                return default;
            }

            public void Dispose()
            {
            }
        }

        private sealed class ThrowOnceTextureBackend : CapturingTextureBackend
        {
            internal bool ThrowOnNextSurfaceBinding { get; set; }

            public override VividSurfaceBindingData CreateSurfaceBinding(
                in GPUDrivenSurfaceTextureSet textures)
            {
                if (ThrowOnNextSurfaceBinding)
                {
                    ThrowOnNextSurfaceBinding = false;
                    throw new InvalidOperationException("Intentional surface binding failure.");
                }

                return base.CreateSurfaceBinding(textures);
            }
        }

        private sealed class CapturingVirtualTextureBackend :
            CapturingTextureBackend,
            IGPUDrivenVirtualTextureBackend
        {
            public int VirtualTextureSpaceId => 1;

            public int VirtualTextureAllocationId => 1;

            public override bool CanUseStreamedVirtualTexture(
                VividVirtualTextureAsset asset)
            {
                return asset != null;
            }
        }

        private sealed class SentinelTextureBackend : CapturingTextureBackend
        {
            private readonly VividSurfaceBindingData m_Binding;

            internal SentinelTextureBackend(in VividSurfaceBindingData binding)
            {
                m_Binding = binding;
            }

            public override VividSurfaceBindingData CreateSurfaceBinding(
                in GPUDrivenSurfaceTextureSet textures)
            {
                base.CreateSurfaceBinding(textures);
                return m_Binding;
            }
        }

    }
}
