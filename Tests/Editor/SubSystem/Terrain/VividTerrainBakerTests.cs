using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using VividRP.Editor.TerrainTools;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.VirtualShadowMap;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public sealed class VividTerrainBakerTests
    {
        private const string TempFolder = "Assets/VividTerrainBakerTests";
        private readonly List<GameObject> m_GameObjects = new();

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(TempFolder))
            {
                AssetDatabase.CreateFolder("Assets", nameof(VividTerrainBakerTests));
            }
        }

        [TearDown]
        public void TearDown()
        {
            for (int index = 0; index < m_GameObjects.Count; index++)
            {
                if (m_GameObjects[index] != null)
                {
                    Object.DestroyImmediate(m_GameObjects[index]);
                }
            }

            m_GameObjects.Clear();
            AssetDatabase.DeleteAsset(TempFolder);
        }

        [Test]
        public void TerrainData_PreviousBakeVersionRendersBaseTerrainButRejectsRuntimeDecals()
        {
            var data = ScriptableObject.CreateInstance<VividTerrainData>();

            try
            {
                data.Initialize(
                    string.Empty,
                    "Legacy Terrain",
                    2,
                    Vector3.one,
                    new Bounds(Vector3.one * 0.5f, Vector3.one),
                    Vector2Int.one,
                    VividTerrainBakeSettings.Default,
                    null,
                    System.Array.Empty<VividTerrainLayerData>(),
                    new[]
                    {
                        new VividTerrainChunkData(
                            Vector2Int.zero,
                            Vector2Int.zero,
                            Vector2Int.one,
                            new Bounds(Vector3.one * 0.5f, Vector3.one),
                            null),
                    });
                FieldInfo bakeVersionField = typeof(VividTerrainData).GetField(
                    "m_BakeVersion",
                    BindingFlags.Instance | BindingFlags.NonPublic
                );
                Assert.That(bakeVersionField, Is.Not.Null);
                bakeVersionField.SetValue(data, VividTerrainData.CurrentBakeVersion - 1u);

                Assert.That(data.TryValidate(out string baseReason), Is.True, baseReason);
                Assert.That(data.TryValidateRuntimeDecalProjection(out string decalReason), Is.False);
                Assert.That(decalReason, Does.Contain("can render the base terrain"));
                Assert.That(decalReason, Does.Contain($"require version {VividTerrainData.CurrentBakeVersion}"));
            }
            finally
            {
                Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void CompositeBuilder_ResolvesAspectRatioToPowerOfTwoVirtualPages()
        {
            var source = new VividTerrainCompositeSource(
                string.Empty,
                new Vector3(1024.0f, 128.0f, 512.0f),
                VividTerrainCompositeSource.DefaultMaxResolution,
                new VividTerrainCompositeLayerSource[2],
                Array.Empty<Texture2D>());

            VividTerrainCompositeVirtualTextureBuilder.ResolveDimensions(
                source,
                out int width,
                out int height,
                out int mipCount);

            Assert.That(width, Is.EqualTo(4096));
            Assert.That(height, Is.EqualTo(2048));
            Assert.That(mipCount, Is.EqualTo(6));
        }

        [Test]
        public void CompositeBuilder_BlendsCurrentTerrainSurfaceSemantics()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Terrain composite GPU baking is unavailable on this editor device.");

            Texture2D red = CreateSolidTexture(new Color32(255, 0, 0, 255), linear: false);
            Texture2D blue = CreateSolidTexture(new Color32(0, 0, 255, 255), linear: false);
            Texture2D tiltedNormal = CreateSolidTexture(new Color32(0, 128, 0, 255), linear: true);
            Texture2D firstMask = CreateSolidTexture(new Color32(51, 102, 0, 153), linear: true);
            Texture2D control = CreateSolidTexture(new Color32(64, 191, 0, 0), linear: true);
            try
            {
                var firstLayer = new VividTerrainLayerData(
                    red,
                    null,
                    firstMask,
                    Vector2.one,
                    Vector2.zero,
                    Color.white,
                    0.1f,
                    0.9f,
                    1.0f);
                var secondLayer = new VividTerrainLayerData(
                    blue,
                    tiltedNormal,
                    null,
                    Vector2.one,
                    Vector2.zero,
                    Color.white,
                    0.8f,
                    0.2f,
                    0.5f);
                var source = new VividTerrainCompositeSource(
                    string.Empty,
                    Vector3.one,
                    256,
                    new[]
                    {
                        new VividTerrainCompositeLayerSource(firstLayer, Vector3.one),
                        new VividTerrainCompositeLayerSource(secondLayer, Vector3.one),
                    },
                    new[] { control });

                using VividTerrainCompositeTextureSet composite =
                    VividTerrainCompositeVirtualTextureBuilder.Generate(source);
                int pixelIndex = 128 * 256 + 128;
                Color32 baseColor = composite.BaseColor.GetPixels32(0)[pixelIndex];
                Color32 normal = composite.Normal.GetPixels32(0)[pixelIndex];
                Color32 mask = composite.Mask.GetPixels32(0)[pixelIndex];

                float firstWeight = 64.0f / (64.0f + 191.0f);
                float secondWeight = 1.0f - firstWeight;
                Assert.That(
                    baseColor.r,
                    Is.EqualTo(Mathf.RoundToInt(Mathf.LinearToGammaSpace(firstWeight) * 255.0f)).Within(2));
                Assert.That(baseColor.g, Is.EqualTo(0).Within(1));
                Assert.That(
                    baseColor.b,
                    Is.EqualTo(Mathf.RoundToInt(Mathf.LinearToGammaSpace(secondWeight) * 255.0f)).Within(2));

                Vector3 blendedNormal = new Vector3(
                    secondWeight * 0.5f,
                    0.0f,
                    firstWeight + secondWeight * Mathf.Sqrt(0.75f)).normalized;
                Assert.That(normal.a, Is.EqualTo(Mathf.RoundToInt((blendedNormal.x * 0.5f + 0.5f) * 255.0f)).Within(2));
                Assert.That(normal.g, Is.EqualTo(128).Within(2));

                float expectedMetallic = firstWeight * (51.0f / 255.0f) + secondWeight * 0.8f;
                float expectedOcclusion = firstWeight * (102.0f / 255.0f) + secondWeight;
                float expectedSmoothness = firstWeight * (153.0f / 255.0f) + secondWeight * 0.2f;
                Assert.That(mask.r, Is.EqualTo(Mathf.RoundToInt(expectedMetallic * 255.0f)).Within(2));
                Assert.That(mask.g, Is.EqualTo(Mathf.RoundToInt(expectedOcclusion * 255.0f)).Within(2));
                Assert.That(mask.a, Is.EqualTo(Mathf.RoundToInt(expectedSmoothness * 255.0f)).Within(2));

                Color32 mipBaseColor = composite.BaseColor.GetPixels32(1)[64 * 128 + 64];
                Assert.That(mipBaseColor.r, Is.EqualTo(baseColor.r).Within(1));
                Assert.That(mipBaseColor.b, Is.EqualTo(baseColor.b).Within(1));
            }
            finally
            {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(blue);
                Object.DestroyImmediate(tiltedNormal);
                Object.DestroyImmediate(firstMask);
                Object.DestroyImmediate(control);
            }
        }

        [Test]
        public void CompositeBuilder_SupersamplesSourceFootprintBeforeEncoding()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Terrain composite GPU baking is unavailable on this editor device.");

            var checker = new Texture2D(4, 4, TextureFormat.RGBA32, mipChain: true, linear: false);
            var mipZero = new Color32[16];
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    byte value = (byte)(((x + y) & 1) == 0 ? 0 : 255);
                    mipZero[y * 4 + x] = new Color32(value, value, value, 255);
                }
            }

            checker.SetPixels32(mipZero, 0);
            checker.SetPixels32(new Color32[4], 1);
            checker.SetPixels32(new Color32[1], 2);
            checker.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            Texture2D control = CreateSolidTexture(new Color32(255, 0, 0, 0), linear: true);
            try
            {
                var firstLayer = new VividTerrainLayerData(
                    checker,
                    null,
                    null,
                    Vector2.one / 64.0f,
                    Vector2.zero,
                    Color.white,
                    0.0f,
                    0.0f,
                    1.0f);
                var secondLayer = new VividTerrainLayerData(
                    null,
                    null,
                    null,
                    Vector2.one,
                    Vector2.zero,
                    Color.white,
                    0.0f,
                    0.0f,
                    1.0f);
                var source = new VividTerrainCompositeSource(
                    string.Empty,
                    Vector3.one,
                    128,
                    new[]
                    {
                        new VividTerrainCompositeLayerSource(firstLayer, Vector3.one),
                        new VividTerrainCompositeLayerSource(secondLayer, Vector3.one),
                    },
                    new[] { control });

                using VividTerrainCompositeTextureSet composite =
                    VividTerrainCompositeVirtualTextureBuilder.Generate(source);
                Color32 baseColor = composite.BaseColor.GetPixels32(0)[0];
                int expected = Mathf.RoundToInt(Mathf.LinearToGammaSpace(0.5f) * 255.0f);

                Assert.That(baseColor.r, Is.EqualTo(expected).Within(3));
                Assert.That(baseColor.g, Is.EqualTo(expected).Within(3));
                Assert.That(baseColor.b, Is.EqualTo(expected).Within(3));
            }
            finally
            {
                Object.DestroyImmediate(checker);
                Object.DestroyImmediate(control);
            }
        }

        [Test]
        public void CompositeBuilder_ZeroWeightsFallBackToFirstLayerDefaults()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Terrain composite GPU baking is unavailable on this editor device.");

            Texture2D red = CreateSolidTexture(new Color32(255, 0, 0, 255), linear: false);
            Texture2D zeroControl = CreateSolidTexture(new Color32(0, 0, 0, 0), linear: true);
            try
            {
                var firstLayer = new VividTerrainLayerData(
                    null,
                    null,
                    null,
                    Vector2.one,
                    Vector2.zero,
                    Color.white,
                    0.25f,
                    0.75f,
                    2.0f);
                var secondLayer = new VividTerrainLayerData(
                    red,
                    null,
                    null,
                    Vector2.one,
                    Vector2.zero,
                    Color.white,
                    1.0f,
                    0.0f,
                    1.0f);
                var source = new VividTerrainCompositeSource(
                    string.Empty,
                    Vector3.one,
                    128,
                    new[]
                    {
                        new VividTerrainCompositeLayerSource(firstLayer, Vector3.one),
                        new VividTerrainCompositeLayerSource(secondLayer, Vector3.one),
                    },
                    new[] { zeroControl });

                using VividTerrainCompositeTextureSet composite =
                    VividTerrainCompositeVirtualTextureBuilder.Generate(source);
                Color32 baseColor = composite.BaseColor.GetPixels32(0)[0];
                Color32 normal = composite.Normal.GetPixels32(0)[0];
                Color32 mask = composite.Mask.GetPixels32(0)[0];

                Assert.That(baseColor, Is.EqualTo(new Color32(255, 255, 255, 255)));
                Assert.That(normal.a, Is.EqualTo(128).Within(1));
                Assert.That(normal.g, Is.EqualTo(128).Within(1));
                Assert.That(mask.r, Is.EqualTo(64).Within(1));
                Assert.That(mask.g, Is.EqualTo(255));
                Assert.That(mask.a, Is.EqualTo(191).Within(1));
            }
            finally
            {
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(zeroControl);
            }
        }

        [Test]
        public void CompositeUpgrade_AddsMissingAssetAndSkipsCompatibleTerrain()
        {
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                Assert.Ignore("Terrain composite GPU baking is unavailable on this editor device.");

            Texture2D controlMap = CreateSolidTexture(new Color32(128, 127, 0, 0), linear: true);
            string controlMapPath = TempFolder + "/LegacyCompositeControl.asset";
            string terrainDataPath = TempFolder + "/LegacyCompositeTerrain.asset";
            AssetDatabase.CreateAsset(controlMap, controlMapPath);

            var terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
            terrainData.Initialize(
                string.Empty,
                "LegacyCompositeTerrain",
                sourceHeightmapResolution: 2,
                new Vector3(128.0f, 1.0f, 128.0f),
                new Bounds(new Vector3(64.0f, 0.5f, 64.0f), new Vector3(128.0f, 1.0f, 128.0f)),
                Vector2Int.zero,
                VividTerrainBakeSettings.Default,
                null,
                new[]
                {
                    new VividTerrainLayerData(
                        null,
                        null,
                        null,
                        Vector2.one,
                        Vector2.zero,
                        Color.white,
                        0.0f,
                        0.5f,
                        1.0f),
                    new VividTerrainLayerData(
                        null,
                        null,
                        null,
                        Vector2.one,
                        Vector2.zero,
                        Color.white,
                        1.0f,
                        0.25f,
                        1.0f),
                },
                Array.Empty<VividTerrainChunkData>(),
                new[] { controlMap });
            AssetDatabase.CreateAsset(terrainData, terrainDataPath);
            AssetDatabase.SaveAssets();

            bool success = VividTerrainCompositeUpgradeUtility.TryUpgrade(
                terrainData,
                maxResolution: 128,
                progressHandler: null,
                out bool upgraded,
                out string errorMessage);

            Assert.That(success, Is.True, errorMessage);
            Assert.That(upgraded, Is.True);
            Assert.That(terrainData.CompositeVirtualTexture, Is.Not.Null);
            Assert.That(
                AssetDatabase.GetAssetPath(terrainData.CompositeVirtualTexture),
                Does.EndWith("LegacyCompositeTerrain_CompositeSurface.vividvt"));
            Assert.That(
                VividTerrainCompositeUpgradeUtility.IsCompatibleComposite(
                    terrainData.CompositeVirtualTexture),
                Is.True);
            Assert.That(File.Exists(terrainData.CompositeVirtualTexture.BuiltData.StreamDataPath), Is.True);

            VividTerrainData reloaded = AssetDatabase.LoadAssetAtPath<VividTerrainData>(terrainDataPath);
            Assert.That(reloaded.CompositeVirtualTexture, Is.SameAs(terrainData.CompositeVirtualTexture));

            VividVirtualTextureAsset firstComposite = terrainData.CompositeVirtualTexture;
            success = VividTerrainCompositeUpgradeUtility.TryUpgrade(
                terrainData,
                maxResolution: 128,
                progressHandler: null,
                out upgraded,
                out errorMessage);
            Assert.That(success, Is.True, errorMessage);
            Assert.That(upgraded, Is.False);
            Assert.That(terrainData.CompositeVirtualTexture, Is.SameAs(firstComposite));
        }

        [Test]
        public void CompositeUpgrade_RejectsTerrainWithMissingControlMaps()
        {
            var terrainData = ScriptableObject.CreateInstance<VividTerrainData>();
            terrainData.Initialize(
                string.Empty,
                "MissingControls",
                sourceHeightmapResolution: 2,
                Vector3.one,
                new Bounds(Vector3.one * 0.5f, Vector3.one),
                Vector2Int.zero,
                VividTerrainBakeSettings.Default,
                null,
                new[] { default(VividTerrainLayerData), default(VividTerrainLayerData) },
                Array.Empty<VividTerrainChunkData>());
            AssetDatabase.CreateAsset(terrainData, TempFolder + "/MissingControls.asset");

            Assert.That(
                VividTerrainCompositeUpgradeUtility.CanUpgrade(terrainData, out string reason),
                Is.False);
            Assert.That(reason, Does.Contain("persistent control maps"));
        }

        [Test]
        public void BakeToAsset_SamplesHeightmapAndPersistsCompressedMeshletSubAssets()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("HeightSource", out float expectedMaximumHeight);
            string sourcePath = TempFolder + "/HeightSource.asset";
            string bakedPath = TempFolder + "/HeightSource_VividTerrain.asset";
            AssetDatabase.CreateAsset(source, sourcePath);
            string sourceGuid = AssetDatabase.AssetPathToGUID(sourcePath);

            var progressValues = new List<float>();
            VividTerrainData baked = VividTerrainBaker.BakeToAsset(
                bakedPath,
                new VividTerrainBaker.Parameters
                {
                    SourceTerrainData = source,
                    SourceTerrainDataGUID = sourceGuid,
                    Settings = new VividTerrainBakeSettings(
                        1,
                        16,
                        optimizeVertexCache: true,
                        maxMeshLODLevelCount: 4
                    ),
                    ProgressHandler = (progress, _) => progressValues.Add(progress),
                    LogErrorHandler = Assert.Fail,
                }
            );

            Assert.That(baked, Is.Not.Null);
            Assert.That(baked.IsValid, Is.True);
            Assert.That(baked.SourceTerrainDataGUID, Is.EqualTo(sourceGuid));
            Assert.That(baked.SourceHeightmapResolution, Is.EqualTo(33));
            Assert.That(baked.Size, Is.EqualTo(new Vector3(32.0f, 10.0f, 32.0f)));
            Assert.That(baked.ChunkGridSize, Is.EqualTo(new Vector2Int(2, 2)));
            Assert.That(baked.Chunks, Has.Count.EqualTo(4));
            Assert.That(baked.GeometryChunkCount, Is.EqualTo(4));
            Assert.That(baked.BakeSettings.MaxMeshLODLevelCount, Is.EqualTo(4));
            Assert.That(baked.GeometryChunkLODRange.x, Is.GreaterThanOrEqualTo(1));
            Assert.That(baked.GeometryChunkLODRange.y, Is.LessThanOrEqualTo(4));
            Assert.That(baked.LocalBounds.min.y, Is.EqualTo(0.0f).Within(0.0001f));
            Assert.That(baked.LocalBounds.max.y, Is.EqualTo(expectedMaximumHeight).Within(0.0001f));
            Assert.That(progressValues, Is.Not.Empty);
            Assert.That(progressValues[^1], Is.EqualTo(1.0f));

            VividTerrainChunkData firstChunk = baked.Chunks[0];
            Assert.That(firstChunk.Coordinate, Is.EqualTo(Vector2Int.zero));
            Assert.That(firstChunk.HeightmapSampleMin, Is.EqualTo(Vector2Int.zero));
            Assert.That(firstChunk.HeightmapSampleMax, Is.EqualTo(new Vector2Int(16, 16)));

            foreach (VividTerrainChunkData chunk in baked.Chunks)
            {
                Assert.That(chunk.MeshletCollection, Is.Not.Null);
                Assert.That(chunk.LODCount, Is.InRange(1, baked.BakeSettings.MaxMeshLODLevelCount));
                Assert.That(chunk.UsesSupportedLODCount, Is.True);
                Assert.That(chunk.MeshletCollection.Meshlets, Is.Not.Empty);
                Assert.That(chunk.MeshletCollection.VertexBuffer, Is.Not.Empty);
                Assert.That(chunk.MeshletCollection.IndexBuffer, Is.Not.Empty);
                Assert.That(ReadMeshletBlob(chunk.MeshletCollection), Is.Not.Empty);
            }

            VividMeshletCollectionAsset[] persistedMeshlets = AssetDatabase.LoadAllAssetsAtPath(bakedPath)
                .OfType<VividMeshletCollectionAsset>()
                .ToArray();
            Assert.That(persistedMeshlets, Has.Length.EqualTo(4));

            VividTerrainData reloaded = AssetDatabase.LoadAssetAtPath<VividTerrainData>(bakedPath);
            Assert.That(reloaded, Is.Not.Null);
            Assert.That(reloaded.Chunks, Has.Count.EqualTo(4));
            Assert.That(reloaded.Chunks.All(chunk => chunk.HasGeometry), Is.True);
        }

        [Test]
        public void BakeToAsset_PersistsTerrainControlMapBeforeBuildingStreamedVirtualTexture()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("StreamedControlSource", out _);
            string sourcePath = TempFolder + "/StreamedControlSource.asset";
            string bakedPath = TempFolder + "/StreamedControlSource_VividTerrain.asset";
            string firstLayerPath = TempFolder + "/StreamedControlLayer0.terrainlayer";
            string secondLayerPath = TempFolder + "/StreamedControlLayer1.terrainlayer";
            AssetDatabase.CreateAsset(source, sourcePath);

            var firstLayer = new TerrainLayer { name = "Streamed Control Layer 0" };
            var secondLayer = new TerrainLayer { name = "Streamed Control Layer 1" };
            AssetDatabase.CreateAsset(firstLayer, firstLayerPath);
            AssetDatabase.CreateAsset(secondLayer, secondLayerPath);
            source.terrainLayers = new[] { firstLayer, secondLayer };
            source.alphamapResolution = 8;

            var alphamaps = new float[8, 8, 2];
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    float secondLayerWeight = x / 7.0f;
                    alphamaps[y, x, 0] = 1.0f - secondLayerWeight;
                    alphamaps[y, x, 1] = secondLayerWeight;
                }
            }

            source.SetAlphamaps(0, 0, alphamaps);
            EditorUtility.SetDirty(source);
            AssetDatabase.SaveAssets();

            VividTerrainData baked = VividTerrainBaker.BakeToAsset(
                bakedPath,
                new VividTerrainBaker.Parameters
                {
                    SourceTerrainData = source,
                    SourceTerrainDataGUID = AssetDatabase.AssetPathToGUID(sourcePath),
                    Settings = new VividTerrainBakeSettings(1, 32, optimizeVertexCache: false),
                    CompositeMaxResolution = 128,
                    LogErrorHandler = Assert.Fail,
                });

            Assert.That(baked.ControlMaps, Has.Count.EqualTo(1));
            Texture2D controlMap = baked.ControlMaps[0];
            Assert.That(controlMap, Is.Not.Null);
            Assert.That(EditorUtility.IsPersistent(controlMap), Is.True);
            Assert.That(AssetDatabase.GetAssetPath(controlMap), Does.EndWith("_Control0_Source.asset"));
            Assert.That(controlMap, Is.Not.SameAs(source.alphamapTextures[0]));
            Assert.That(baked.ControlVirtualTextures, Has.Count.EqualTo(1));
            Assert.That(baked.ControlVirtualTextures[0], Is.Not.Null);
            Assert.That(baked.CompositeVirtualTexture, Is.Not.Null);
            Assert.That(
                baked.CompositeVirtualTexture.BuildProfile,
                Is.EqualTo(VividVirtualTextureBuildProfile.GPUDrivenSurface));
            Assert.That(
                baked.CompositeVirtualTexture.AddressMode,
                Is.EqualTo(VividVirtualTextureAddressMode.Clamp));
            Assert.That(baked.CompositeVirtualTexture.VirtualPageCountX, Is.EqualTo(1));
            Assert.That(baked.CompositeVirtualTexture.VirtualPageCountY, Is.EqualTo(1));
            Assert.That(baked.CompositeVirtualTexture.ContentLayerMask, Is.EqualTo(7));
            Assert.That(baked.NormalizedHeightTexture, Is.Not.Null);
            Assert.That(EditorUtility.IsPersistent(baked.NormalizedHeightTexture), Is.True);
            Assert.That(
                AssetDatabase.GetAssetPath(baked.NormalizedHeightTexture),
                Is.EqualTo(bakedPath));
            Assert.That(
                baked.CompositeVirtualTexture.StorageProfile,
                Is.EqualTo(VividVirtualTextureStorageProfile.DesktopBCn));
            Assert.That(
                baked.CompositeVirtualTexture.BuiltData.Layers.Select(layer => layer.Semantic),
                Is.EqualTo(new[]
                {
                    VTLayerSemantic.BaseColor,
                    VTLayerSemantic.Normal,
                    VTLayerSemantic.Mask,
                    VTLayerSemantic.Height,
                }));
            Assert.That(File.Exists(baked.CompositeVirtualTexture.BuiltData.StreamDataPath), Is.True);

            string compositePath = AssetDatabase.GetAssetPath(baked.CompositeVirtualTexture);
            var compositeImporter = (VividVirtualTextureAssetImporter) AssetImporter.GetAtPath(compositePath);
            Assert.That(compositeImporter.BCQuality, Is.EqualTo(VividVirtualTextureBCQuality.High));
            var serializedImporter = new SerializedObject(compositeImporter);
            Vector2Int capturedResolution = serializedImporter
                .FindProperty("m_TerrainCompositeSource")
                .FindPropertyRelative("m_OutputResolution")
                .vector2IntValue;
            Assert.That(capturedResolution, Is.EqualTo(new Vector2Int(128, 128)));

            VividTerrainData reloaded = AssetDatabase.LoadAssetAtPath<VividTerrainData>(bakedPath);
            Assert.That(reloaded.ControlMaps, Has.Count.EqualTo(1));
            Assert.That(reloaded.ControlMaps[0], Is.Not.Null);
            Assert.That(reloaded.ControlVirtualTextures, Has.Count.EqualTo(1));
            Assert.That(reloaded.ControlVirtualTextures[0], Is.Not.Null);
            Assert.That(reloaded.CompositeVirtualTexture, Is.Not.Null);
        }

        [Test]
        public void Generate_BuildsMultipleLODLevelsAndPreservesChunkBorders()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("LODSource", out _);
            var baked = ScriptableObject.CreateInstance<VividTerrainData>();

            try
            {
                VividTerrainBaker.Generate(
                    baked,
                    new VividTerrainBaker.Parameters
                    {
                        SourceTerrainData = source,
                        Settings = new VividTerrainBakeSettings(
                            1,
                            32,
                            optimizeVertexCache: true,
                            maxMeshLODLevelCount: 4
                        ),
                        LogErrorHandler = Assert.Fail,
                    }
                );

                Assert.That(baked.ChunkGridSize, Is.EqualTo(Vector2Int.one));
                Assert.That(baked.GeometryChunkLODRange.x, Is.GreaterThan(1));
                Assert.That(baked.GeometryChunkLODRange.y, Is.LessThanOrEqualTo(4));
                VividTerrainChunkData chunk = baked.Chunks[0];
                Assert.That(
                    chunk.MeshletCollection.MeshLODLevelNodeCounts[^1],
                    Is.EqualTo(chunk.MeshletCollection.LeafMeshletCount)
                );
                AssertChunkBordersArePreservedAcrossLODs(chunk, expectedQuadCount: 32);
            }
            finally
            {
                DestroyGeneratedData(baked);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void Generate_CapturesTerrainLayersAndControlMapsForGPUDrivenBlending()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("ControlMapSource", out _);
            var firstLayer = new TerrainLayer { name = "Control Layer 0" };
            var secondLayer = new TerrainLayer { name = "Control Layer 1" };
            var baked = ScriptableObject.CreateInstance<VividTerrainData>();

            try
            {
                source.terrainLayers = new[] { firstLayer, secondLayer };
                source.alphamapResolution = 8;
                var alphamaps = new float[8, 8, 2];
                for (int y = 0; y < 8; y++)
                {
                    for (int x = 0; x < 8; x++)
                    {
                        float secondLayerWeight = x / 7.0f;
                        alphamaps[y, x, 0] = 1.0f - secondLayerWeight;
                        alphamaps[y, x, 1] = secondLayerWeight;
                    }
                }
                source.SetAlphamaps(0, 0, alphamaps);

                VividTerrainBaker.Generate(
                    baked,
                    new VividTerrainBaker.Parameters
                    {
                        SourceTerrainData = source,
                        Settings = new VividTerrainBakeSettings(1, 32, optimizeVertexCache: false),
                        LogErrorHandler = Assert.Fail,
                    }
                );

                Assert.That(baked.Layers, Has.Count.EqualTo(2));
                Assert.That(baked.ControlMaps, Has.Count.EqualTo(1));
                Assert.That(baked.ControlMaps[0], Is.SameAs(source.alphamapTextures[0]));
                Assert.That(baked.SupportedSurfaceLayerCount, Is.EqualTo(2));
                Assert.That(baked.RequiredControlMapCount, Is.EqualTo(1));
                Assert.That(baked.HasCompleteControlMapData, Is.True);
                Texture2D heightTexture = baked.NormalizedHeightTexture;
                Assert.That(heightTexture, Is.Not.Null);
                Assert.That(heightTexture.width, Is.EqualTo(source.heightmapResolution));
                Assert.That(heightTexture.height, Is.EqualTo(source.heightmapResolution));
                Assert.That(heightTexture.graphicsFormat, Is.EqualTo(GraphicsFormat.R16_UNorm));
                Assert.That(heightTexture.wrapMode, Is.EqualTo(TextureWrapMode.Clamp));
                var heightSamples = heightTexture.GetPixelData<ushort>(0);
                Assert.That(heightSamples[0], Is.Zero);
                Assert.That(
                    heightSamples[heightSamples.Length - 1] / (float)ushort.MaxValue * source.size.y,
                    Is.EqualTo(5.0f).Within(0.001f));
                Assert.That(baked.TryValidateRuntimeDecalProjection(out string reason), Is.True, reason);
            }
            finally
            {
                DestroyGeneratedData(baked);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(firstLayer);
                Object.DestroyImmediate(secondLayer);
            }
        }

        [Test]
        public void Generate_UsesSampleStrideAndRetainsLastHeightmapEdge()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("StrideSource", out _);
            var baked = ScriptableObject.CreateInstance<VividTerrainData>();

            try
            {
                VividTerrainBaker.Generate(
                    baked,
                    new VividTerrainBaker.Parameters
                    {
                        SourceTerrainData = source,
                        Settings = new VividTerrainBakeSettings(6, 4, optimizeVertexCache: false),
                        LogErrorHandler = Assert.Fail,
                    }
                );

                Assert.That(baked.ChunkGridSize, Is.EqualTo(new Vector2Int(2, 2)));
                Assert.That(baked.Chunks[^1].HeightmapSampleMax, Is.EqualTo(new Vector2Int(32, 32)));
                Assert.That(baked.Chunks[^1].LocalBounds.max.x, Is.EqualTo(source.size.x).Within(0.0001f));
                Assert.That(baked.Chunks[^1].LocalBounds.max.z, Is.EqualTo(source.size.z).Within(0.0001f));
            }
            finally
            {
                DestroyGeneratedData(baked);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void Generate_DoesNotCreateMeshletCollectionsForFullyHoledTerrain()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("HoledSource", out _);
            var holes = new bool[source.holesResolution, source.holesResolution];
            source.SetHoles(0, 0, holes);
            var baked = ScriptableObject.CreateInstance<VividTerrainData>();

            try
            {
                VividTerrainBaker.Generate(
                    baked,
                    new VividTerrainBaker.Parameters
                    {
                        SourceTerrainData = source,
                        Settings = new VividTerrainBakeSettings(1, 16, optimizeVertexCache: true),
                        LogErrorHandler = Assert.Fail,
                    }
                );

                Assert.That(baked.IsValid, Is.True);
                Assert.That(baked.Chunks, Has.Count.EqualTo(4));
                Assert.That(baked.GeometryChunkCount, Is.Zero);
                Assert.That(baked.Chunks.All(chunk => chunk.MeshletCollection == null), Is.True);
            }
            finally
            {
                DestroyGeneratedData(baked);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void TerrainData_RejectsChunkExceedingBakedLODLimit()
        {
            VividTerrainData data = null;
            VividMeshletCollectionAsset meshlets = null;

            try
            {
                meshlets = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                meshlets.MeshLODLevelCount = 3;
                data = ScriptableObject.CreateInstance<VividTerrainData>();
                data.Initialize(
                    string.Empty,
                    "UnsupportedLOD",
                    17,
                    new Vector3(16.0f, 4.0f, 16.0f),
                    new Bounds(new Vector3(8.0f, 2.0f, 8.0f), new Vector3(16.0f, 4.0f, 16.0f)),
                    Vector2Int.one,
                    new VividTerrainBakeSettings(
                        1,
                        16,
                        optimizeVertexCache: true,
                        maxMeshLODLevelCount: 2
                    ),
                    null,
                    Array.Empty<VividTerrainLayerData>(),
                    new[]
                    {
                        new VividTerrainChunkData(
                            Vector2Int.zero,
                            Vector2Int.zero,
                            new Vector2Int(16, 16),
                            new Bounds(new Vector3(8.0f, 2.0f, 8.0f), new Vector3(16.0f, 4.0f, 16.0f)),
                            meshlets
                        ),
                    }
                );

                Assert.That(data.IsValid, Is.False);
                Assert.That(data.TryValidate(out string reason), Is.False);
                Assert.That(reason, Does.Contain("exceeding its baked limit of 2"));
                Assert.That(data.Chunks[0].UsesSupportedLODCount, Is.True);
            }
            finally
            {
                if (data != null)
                {
                    Object.DestroyImmediate(data);
                }

                if (meshlets != null)
                {
                    Object.DestroyImmediate(meshlets);
                }
            }
        }

        [Test]
        public void BakeSettings_PreserveLegacySingleLODAndDefaultNewBakesToFourLODs()
        {
            Assert.That(
                default(VividTerrainBakeSettings).MaxMeshLODLevelCount,
                Is.EqualTo(VividTerrainBakeSettings.LegacyMaxMeshLODLevelCount)
            );
            Assert.That(
                VividTerrainBakeSettings.Default.MaxMeshLODLevelCount,
                Is.EqualTo(VividTerrainBakeSettings.DefaultMaxMeshLODLevelCount)
            );
            Assert.That(
                new VividTerrainBakeSettings(1, 64, maxMeshLODLevelCount: 3).MaxMeshLODLevelCount,
                Is.EqualTo(3)
            );
        }

        [Test]
        public void CreateCopy_CreatesVividTerrainWithoutChangingSourceTerrain()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("ConversionSource", out _);
            string sourcePath = TempFolder + "/ConversionSource.asset";
            string bakedPath = TempFolder + "/ConversionSource_VividTerrain.asset";
            AssetDatabase.CreateAsset(source, sourcePath);

            var gameObject = new GameObject("Terrain To Convert");
            m_GameObjects.Add(gameObject);
            gameObject.transform.SetLocalPositionAndRotation(
                new Vector3(3.0f, 4.0f, 5.0f),
                Quaternion.Euler(0.0f, 25.0f, 0.0f)
            );
            gameObject.transform.localScale = new Vector3(2.0f, 1.0f, 2.0f);
            UnityEngine.Terrain terrain = gameObject.AddComponent<UnityEngine.Terrain>();
            terrain.terrainData = source;
            TerrainCollider sourceCollider = gameObject.AddComponent<TerrainCollider>();
            sourceCollider.terrainData = source;
            float sourceHeightBeforeConversion = source.GetHeight(16, 16);

            VividTerrainConversionUtility.Result result = VividTerrainConversionUtility.CreateCopy(
                terrain,
                bakedPath,
                new VividTerrainBakeSettings(1, 32, optimizeVertexCache: true)
            );

            GameObject convertedObject = result.Component.gameObject;
            m_GameObjects.Add(convertedObject);

            Assert.That(convertedObject, Is.Not.SameAs(gameObject));
            Assert.That(convertedObject.name, Is.EqualTo(gameObject.name + " VividTerrain"));
            Assert.That(gameObject.GetComponent<UnityEngine.Terrain>(), Is.SameAs(terrain));
            Assert.That(terrain.terrainData, Is.SameAs(source));
            Assert.That(gameObject.GetComponent<TerrainCollider>(), Is.SameAs(sourceCollider));
            Assert.That(sourceCollider.terrainData, Is.SameAs(source));
            Assert.That(source.GetHeight(16, 16), Is.EqualTo(sourceHeightBeforeConversion));
            Assert.That(gameObject.GetComponent<VividTerrain>(), Is.Null);
            Assert.That(convertedObject.GetComponent<UnityEngine.Terrain>(), Is.Null);
            Assert.That(convertedObject.GetComponent<TerrainCollider>().terrainData, Is.SameAs(source));
            Assert.That(convertedObject.GetComponent<VividTerrain>(), Is.SameAs(result.Component));
            Assert.That(convertedObject.transform.position, Is.EqualTo(gameObject.transform.position));
            Assert.That(convertedObject.transform.rotation, Is.EqualTo(gameObject.transform.rotation));
            Assert.That(convertedObject.transform.localScale, Is.EqualTo(gameObject.transform.localScale));
            Assert.That(result.Component.Data, Is.SameAs(result.Data));
            Assert.That(result.Component.HasBakedData, Is.True);
            Assert.That(result.Data.SourceTerrainDataGUID, Is.EqualTo(AssetDatabase.AssetPathToGUID(sourcePath)));
            Assert.That(AssetDatabase.LoadAssetAtPath<VividTerrainData>(bakedPath), Is.SameAs(result.Data));
        }

        [Test]
        public void EnableOnTerrain_CoexistsWithBuiltInTerrainArbitratesVSMAndSyncsEdits()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("CoexistSource", out _);
            string sourcePath = TempFolder + "/CoexistSource.asset";
            string bakedPath = TempFolder + "/CoexistSource_VividTerrain.asset";
            AssetDatabase.CreateAsset(source, sourcePath);

            var gameObject = new GameObject("Editable VividTerrain");
            m_GameObjects.Add(gameObject);
            UnityEngine.Terrain terrain = gameObject.AddComponent<UnityEngine.Terrain>();
            terrain.terrainData = source;
            TerrainCollider collider = gameObject.AddComponent<TerrainCollider>();
            collider.terrainData = source;

            Assert.That(terrain.drawHeightmap, Is.True);
            Assert.That(VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain), Is.True);

            VividTerrainConversionUtility.Result enabled = VividTerrainConversionUtility.EnableOnTerrain(
                terrain,
                bakedPath,
                new VividTerrainBakeSettings(1, 32, optimizeVertexCache: true)
            );

            Assert.That(enabled.Component.gameObject, Is.SameAs(gameObject));
            Assert.That(gameObject.GetComponent<UnityEngine.Terrain>(), Is.SameAs(terrain));
            Assert.That(gameObject.GetComponent<TerrainCollider>(), Is.SameAs(collider));
            Assert.That(enabled.Component.HasSourceTerrain, Is.True);
            Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.True);
            Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
            Assert.That(terrain.drawHeightmap, Is.False);
            Assert.That(
                VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain),
                Is.False,
                "Built-in Terrain heightmap must not cast VSM shadows while VividTerrain owns heightmap rendering."
            );

            // Editing the source TerrainData triggers TerrainCallbacks and immediately falls back to built-in rendering.
            float[,] editedHeights = source.GetHeights(0, 0, source.heightmapResolution, source.heightmapResolution);
            editedHeights[16, 16] = 0.9f;
            source.SetHeights(0, 0, editedHeights);

            Assert.That(enabled.Component.IsBakedDataOutdated, Is.True);
            Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.False);
            Assert.That(terrain.drawHeightmap, Is.True);
            Assert.That(VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain), Is.True);

            // Rebuilding in place updates the same VividTerrainData asset and restores GPUDriven ownership.
            string originalDataGuid = AssetDatabase.AssetPathToGUID(bakedPath);
            VividTerrainConversionUtility.Result rebuilt = VividTerrainConversionUtility.RebuildTerrain(enabled.Component);

            Assert.That(rebuilt.Data, Is.SameAs(enabled.Data));
            Assert.That(AssetDatabase.AssetPathToGUID(rebuilt.AssetPath), Is.EqualTo(originalDataGuid));
            Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
            Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.True);
            Assert.That(terrain.drawHeightmap, Is.False);
            Assert.That(rebuilt.Data.LocalBounds.max.y, Is.EqualTo(9.0f).Within(0.01f));

            // Disabling VividTerrain restores built-in Terrain heightmap rendering and VSM casting.
            enabled.Component.enabled = false;
            Assert.That(terrain.drawHeightmap, Is.True);
            Assert.That(VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain), Is.True);
        }

        [Test]
        public void RebuildAssetInPlace_UpdatesGeometryAndControlMapsWithoutDuplicatingSiblingAssets()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("InPlaceRebuildSource", out _);
            string sourcePath = TempFolder + "/InPlaceRebuildSource.asset";
            string bakedPath = TempFolder + "/InPlaceRebuildSource_VividTerrain.asset";
            string firstLayerPath = TempFolder + "/InPlaceLayer0.terrainlayer";
            string secondLayerPath = TempFolder + "/InPlaceLayer1.terrainlayer";
            AssetDatabase.CreateAsset(source, sourcePath);

            var firstLayer = new TerrainLayer { name = "InPlace Layer 0" };
            var secondLayer = new TerrainLayer { name = "InPlace Layer 1" };
            AssetDatabase.CreateAsset(firstLayer, firstLayerPath);
            AssetDatabase.CreateAsset(secondLayer, secondLayerPath);
            source.terrainLayers = new[] { firstLayer, secondLayer };
            source.alphamapResolution = 8;

            var initialAlphamaps = new float[8, 8, 2];
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    initialAlphamaps[y, x, 0] = 1.0f;
                    initialAlphamaps[y, x, 1] = 0.0f;
                }
            }

            source.SetAlphamaps(0, 0, initialAlphamaps);
            EditorUtility.SetDirty(source);
            AssetDatabase.SaveAssets();

            var bakeParams = new VividTerrainBaker.Parameters
            {
                SourceTerrainData = source,
                SourceTerrainDataGUID = AssetDatabase.AssetPathToGUID(sourcePath),
                Settings = new VividTerrainBakeSettings(1, 16, optimizeVertexCache: false),
                CompositeMaxResolution = 128,
                LogErrorHandler = Assert.Fail,
            };

            VividTerrainData baked = VividTerrainBaker.BakeToAsset(bakedPath, bakeParams);
            string initialControlPath = AssetDatabase.GetAssetPath(baked.ControlMaps[0]);
            string initialControlVtPath = AssetDatabase.GetAssetPath(baked.ControlVirtualTextures[0]);
            string initialCompositeVtPath = AssetDatabase.GetAssetPath(baked.CompositeVirtualTexture);

            // Modify both heights and alphamaps, then rebuild in place.
            float[,] updatedHeights = source.GetHeights(0, 0, source.heightmapResolution, source.heightmapResolution);
            updatedHeights[8, 8] = 0.8f;
            source.SetHeights(0, 0, updatedHeights);

            var updatedAlphamaps = new float[8, 8, 2];
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    updatedAlphamaps[y, x, 0] = 0.0f;
                    updatedAlphamaps[y, x, 1] = 1.0f;
                }
            }

            source.SetAlphamaps(0, 0, updatedAlphamaps);
            EditorUtility.SetDirty(source);
            AssetDatabase.SaveAssets();

            VividTerrainData rebuilt = VividTerrainBaker.RebuildAssetInPlace(baked, bakeParams);

            Assert.That(rebuilt, Is.SameAs(baked));
            Assert.That(rebuilt.LocalBounds.max.y, Is.EqualTo(8.0f).Within(0.01f));
            Assert.That(AssetDatabase.GetAssetPath(rebuilt.ControlMaps[0]), Is.EqualTo(initialControlPath));
            Assert.That(AssetDatabase.GetAssetPath(rebuilt.ControlVirtualTextures[0]), Is.EqualTo(initialControlVtPath));
            Assert.That(AssetDatabase.GetAssetPath(rebuilt.CompositeVirtualTexture), Is.EqualTo(initialCompositeVtPath));

            Color32 updatedControlPixel = rebuilt.ControlMaps[0].GetPixels32(0)[0];
            Assert.That(updatedControlPixel.r, Is.EqualTo(0));
            Assert.That(updatedControlPixel.g, Is.EqualTo(255));

            VividMeshletCollectionAsset[] persistedMeshlets = AssetDatabase.LoadAllAssetsAtPath(bakedPath)
                .OfType<VividMeshletCollectionAsset>()
                .ToArray();
            Assert.That(persistedMeshlets, Has.Length.EqualTo(4));

            Texture2D[] persistedHeightTextures = AssetDatabase.LoadAllAssetsAtPath(bakedPath)
                .OfType<Texture2D>()
                .ToArray();
            Assert.That(persistedHeightTextures, Has.Length.EqualTo(1));
        }

        [Test]
        public void RebuildIncremental_HeightEditOnlyRebuildsDirtyChunkAndPreservesSurface()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("IncrementalGeomSource", out _);
            string sourcePath = TempFolder + "/IncrementalGeomSource.asset";
            string bakedPath = TempFolder + "/IncrementalGeomSource_VividTerrain.asset";
            AssetDatabase.CreateAsset(source, sourcePath);

            var gameObject = new GameObject("Incremental Geom Terrain");
            m_GameObjects.Add(gameObject);
            UnityEngine.Terrain terrain = gameObject.AddComponent<UnityEngine.Terrain>();
            terrain.terrainData = source;
            gameObject.AddComponent<TerrainCollider>().terrainData = source;

            VividTerrainConversionUtility.Result enabled = VividTerrainConversionUtility.EnableOnTerrain(
                terrain,
                bakedPath,
                new VividTerrainBakeSettings(1, 16, optimizeVertexCache: false)
            );

            VividTerrainData data = enabled.Data;
            Assert.That(data.HasContentHashes, Is.True);
            string initialGeometryHash = data.GeometryContentHash;
            string initialSurfaceHash = data.SurfaceContentHash;
            Texture2D initialHeightTexture = data.NormalizedHeightTexture;
            var initialMeshlets = new VividMeshletCollectionAsset[4];
            for (int i = 0; i < 4; i++)
            {
                initialMeshlets[i] = data.Chunks[i].MeshletCollection;
                Assert.That(data.Chunks[i].ContentHash, Is.Not.EqualTo(0UL));
            }

            // Modify an interior height sample inside chunk (0, 0) away from the chunk border at 16.
            source.SetHeights(4, 4, new float[,] { { 0.85f } });

            Assert.That(enabled.Component.OutdatedFlags, Is.EqualTo(VividTerrainOutdatedFlags.Geometry));
            Assert.That(enabled.Component.IsSurfaceOutdated, Is.False);
            Assert.That(enabled.Component.AllGeometryChunksDirty, Is.False);
            Assert.That(enabled.Component.DirtyGeometryChunkCount, Is.EqualTo(1));
            Assert.That(enabled.Component.DirtyGeometryChunkIndices, Does.Contain(0));
            Assert.That(terrain.drawHeightmap, Is.True);

            VividTerrainConversionUtility.IncrementalResult result =
                VividTerrainConversionUtility.RebuildTerrainIncremental(enabled.Component);

            Assert.That(result.RebuiltChunkCount, Is.EqualTo(1));
            Assert.That(result.ReusedChunkCount, Is.EqualTo(3));
            Assert.That(result.RebuiltSurface, Is.False);
            Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
            Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.True);
            Assert.That(terrain.drawHeightmap, Is.False);

            Assert.That(result.Data.Chunks[0].MeshletCollection, Is.Not.SameAs(initialMeshlets[0]));
            Assert.That(result.Data.Chunks[1].MeshletCollection, Is.SameAs(initialMeshlets[1]));
            Assert.That(result.Data.Chunks[2].MeshletCollection, Is.SameAs(initialMeshlets[2]));
            Assert.That(result.Data.Chunks[3].MeshletCollection, Is.SameAs(initialMeshlets[3]));
            Assert.That(result.Data.NormalizedHeightTexture, Is.SameAs(initialHeightTexture));
            Assert.That(result.Data.GeometryContentHash, Is.Not.EqualTo(initialGeometryHash));
            Assert.That(result.Data.SurfaceContentHash, Is.EqualTo(initialSurfaceHash));

            var heightSamples = result.Data.NormalizedHeightTexture.GetPixelData<ushort>(0);
            float bakedSampleHeight = heightSamples[4 * source.heightmapResolution + 4] / (float) ushort.MaxValue;
            Assert.That(bakedSampleHeight, Is.EqualTo(0.85f).Within(0.001f));

            VividMeshletCollectionAsset[] persistedMeshlets = AssetDatabase.LoadAllAssetsAtPath(bakedPath)
                .OfType<VividMeshletCollectionAsset>()
                .ToArray();
            Assert.That(persistedMeshlets, Has.Length.EqualTo(4));
        }

        [Test]
        public void RebuildIncremental_AlphamapEditOnlyRefreshesSurfaceAndSkipsGeometry()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("IncrementalSurfaceSource", out _);
            string sourcePath = TempFolder + "/IncrementalSurfaceSource.asset";
            string bakedPath = TempFolder + "/IncrementalSurfaceSource_VividTerrain.asset";
            string layer0Path = TempFolder + "/IncrementalLayer0.terrainlayer";
            string layer1Path = TempFolder + "/IncrementalLayer1.terrainlayer";
            AssetDatabase.CreateAsset(source, sourcePath);

            var layer0 = new TerrainLayer { name = "Inc Layer 0" };
            var layer1 = new TerrainLayer { name = "Inc Layer 1" };
            AssetDatabase.CreateAsset(layer0, layer0Path);
            AssetDatabase.CreateAsset(layer1, layer1Path);
            source.terrainLayers = new[] { layer0, layer1 };
            source.alphamapResolution = 8;

            var initialWeights = new float[8, 8, 2];
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    initialWeights[y, x, 0] = 1.0f;
                    initialWeights[y, x, 1] = 0.0f;
                }
            }
            source.SetAlphamaps(0, 0, initialWeights);

            var gameObject = new GameObject("Incremental Surface Terrain");
            m_GameObjects.Add(gameObject);
            UnityEngine.Terrain terrain = gameObject.AddComponent<UnityEngine.Terrain>();
            terrain.terrainData = source;

            VividTerrainConversionUtility.Result enabled = VividTerrainConversionUtility.EnableOnTerrain(
                terrain,
                bakedPath,
                new VividTerrainBakeSettings(1, 16, optimizeVertexCache: false)
            );

            string initialGeometryHash = enabled.Data.GeometryContentHash;
            string initialSurfaceHash = enabled.Data.SurfaceContentHash;
            var initialMeshlets = enabled.Data.Chunks.Select(chunk => chunk.MeshletCollection).ToArray();

            bool previousLivePreview = VividTerrainEditorSyncManager.LiveAlphamapPreviewEnabled;
            try
            {
                VividTerrainEditorSyncManager.LiveAlphamapPreviewEnabled = true;

                var updatedWeights = new float[8, 8, 2];
                for (int y = 0; y < 8; y++)
                {
                    for (int x = 0; x < 8; x++)
                    {
                        updatedWeights[y, x, 0] = 0.25f;
                        updatedWeights[y, x, 1] = 0.75f;
                    }
                }
                source.SetAlphamaps(0, 0, updatedWeights);

                Assert.That(enabled.Component.OutdatedFlags, Is.EqualTo(VividTerrainOutdatedFlags.Surface));
                Assert.That(enabled.Component.IsGeometryOutdated, Is.False);
                Assert.That(enabled.Component.DirtyGeometryChunkCount, Is.Zero);
                // With Live Alphamap Preview enabled, GPUDriven stays active and binds live alphamapTextures[0].
                Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.True);
                Assert.That(enabled.Component.IsUsingLiveAlphamapPreview, Is.True);
                Assert.That(terrain.drawHeightmap, Is.False);
                Assert.That(
                    enabled.Component.TryGetLiveAlphamapOverride(out Texture2D liveControl0, out _, out uint liveRevision),
                    Is.True);
                Assert.That(liveControl0, Is.SameAs(source.alphamapTextures[0]));
                Assert.That(liveRevision, Is.GreaterThan(0u));

                // Toggling Live Alphamap Preview off immediately falls back to built-in Terrain rendering.
                VividTerrainEditorSyncManager.LiveAlphamapPreviewEnabled = false;
                Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.False);
                Assert.That(enabled.Component.IsUsingLiveAlphamapPreview, Is.False);
                Assert.That(terrain.drawHeightmap, Is.True);

                VividTerrainConversionUtility.IncrementalResult result =
                    VividTerrainConversionUtility.RebuildTerrainIncremental(enabled.Component);

                Assert.That(result.RebuiltChunkCount, Is.Zero);
                Assert.That(result.ReusedChunkCount, Is.EqualTo(4));
                Assert.That(result.RebuiltSurface, Is.True);
                Assert.That(result.Data.GeometryContentHash, Is.EqualTo(initialGeometryHash));
                Assert.That(result.Data.SurfaceContentHash, Is.Not.EqualTo(initialSurfaceHash));
                for (int i = 0; i < 4; i++)
                {
                    Assert.That(result.Data.Chunks[i].MeshletCollection, Is.SameAs(initialMeshlets[i]));
                }

                Color32 updatedControlPixel = result.Data.ControlMaps[0].GetPixels32(0)[0];
                Assert.That(updatedControlPixel.r, Is.EqualTo(64).Within(1));
                Assert.That(updatedControlPixel.g, Is.EqualTo(191).Within(1));
            }
            finally
            {
                VividTerrainEditorSyncManager.LiveAlphamapPreviewEnabled = previousLivePreview;
            }
        }

        [Test]
        public void SaveAndBuildGates_ReconcileAutoRebuildAndEnforceStrictFailure()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("GateSource", out _);
            string sourcePath = TempFolder + "/GateSource.asset";
            string bakedPath = TempFolder + "/GateSource_VividTerrain.asset";
            AssetDatabase.CreateAsset(source, sourcePath);

            var gameObject = new GameObject("Gate VividTerrain");
            m_GameObjects.Add(gameObject);
            UnityEngine.Terrain terrain = gameObject.AddComponent<UnityEngine.Terrain>();
            terrain.terrainData = source;

            VividTerrainConversionUtility.Result enabled = VividTerrainConversionUtility.EnableOnTerrain(
                terrain,
                bakedPath,
                new VividTerrainBakeSettings(1, 16, optimizeVertexCache: false)
            );

            bool previousAutoSave = VividTerrainEditorSyncManager.AutoBuildOnSceneSave;
            try
            {
                VividTerrainEditorSyncManager.AutoBuildOnSceneSave = true;

                // Edit height inside chunk (0, 0).
                source.SetHeights(4, 4, new float[,] { { 0.75f } });
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.True);

                // Temp/AutoSave paths must be skipped.
                int skippedCount = VividTerrainEditorSyncManager.HandleSceneSaving(gameObject.scene, "Temp/AutoSave.unity");
                Assert.That(skippedCount, Is.Zero);
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.True);

                // Strict Player Build gate must reject outdated terrains when autoRebuild is false.
                Assert.Throws<BuildFailedException>(() =>
                    VividTerrainBuildPreprocessor.ValidateAndSyncTerrainsForBuild(
                        autoRebuild: false,
                        searchFolder: TempFolder));

                // Normal scene save auto-rebuilds outdated terrain incrementally.
                int rebuiltOnSave = VividTerrainEditorSyncManager.HandleSceneSaving(
                    gameObject.scene,
                    TempFolder + "/GateScene.unity");
                Assert.That(rebuiltOnSave, Is.EqualTo(1));
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
                Assert.That(terrain.drawHeightmap, Is.False);

                // Edit again and verify BuildPreprocessor auto-rebuild repairs it.
                source.SetHeights(20, 20, new float[,] { { 0.9f } });
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.True);

                int rebuiltOnBuild = VividTerrainBuildPreprocessor.ValidateAndSyncTerrainsForBuild(
                    autoRebuild: true,
                    searchFolder: TempFolder);
                Assert.That(rebuiltOnBuild, Is.EqualTo(1));
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
                Assert.That(terrain.drawHeightmap, Is.False);
            }
            finally
            {
                VividTerrainEditorSyncManager.AutoBuildOnSceneSave = previousAutoSave;
            }
        }

        [Test]
        public void AsyncGeometryRebuild_RunsOnWorkerThreadReusesCleanChunksAndRejectsStaleRevision()
        {
            EnsureSupportedPlatform();
            TerrainData source = CreateTerrainData("AsyncRebuildSource", out _);
            string sourcePath = TempFolder + "/AsyncRebuildSource.asset";
            string bakedPath = TempFolder + "/AsyncRebuildSource_VividTerrain.asset";
            AssetDatabase.CreateAsset(source, sourcePath);

            var gameObject = new GameObject("Async VividTerrain");
            m_GameObjects.Add(gameObject);
            UnityEngine.Terrain terrain = gameObject.AddComponent<UnityEngine.Terrain>();
            terrain.terrainData = source;

            bool previousAutoAsync = VividTerrainAsyncRebuildManager.AutoAsyncRebuildEnabled;
            try
            {
                VividTerrainAsyncRebuildManager.AutoAsyncRebuildEnabled = false;
                VividTerrainConversionUtility.Result enabled = VividTerrainConversionUtility.EnableOnTerrain(
                    terrain,
                    bakedPath,
                    new VividTerrainBakeSettings(1, 16, optimizeVertexCache: false)
                );

                var initialMeshlets = enabled.Data.Chunks.Select(chunk => chunk.MeshletCollection).ToArray();
                Texture2D initialHeightTexture = enabled.Data.NormalizedHeightTexture;

                // 1. Dispatch background rebuild for an interior edit in chunk (0, 0).
                source.SetHeights(4, 4, new float[,] { { 0.8f } });
                Assert.That(enabled.Component.IsGeometryOutdated, Is.True);
                Assert.That(terrain.drawHeightmap, Is.True);

                Assert.That(VividTerrainAsyncRebuildManager.TryDispatchAsyncGeometryRebuildNow(enabled.Component), Is.True);
                Assert.That(VividTerrainAsyncRebuildManager.WaitForInFlightJobForTests(enabled.Component), Is.True);
                int committed = VividTerrainAsyncRebuildManager.ProcessCompletedJobsNow();

                Assert.That(committed, Is.EqualTo(1));
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
                Assert.That(enabled.Component.IsUsingGPUDrivenRendering, Is.True);
                Assert.That(terrain.drawHeightmap, Is.False);
                Assert.That(enabled.Data.Chunks[0].MeshletCollection, Is.Not.SameAs(initialMeshlets[0]));
                Assert.That(enabled.Data.Chunks[0].MeshletCollection.Meshlets, Is.Not.Empty);
                Assert.That(enabled.Data.Chunks[1].MeshletCollection, Is.SameAs(initialMeshlets[1]));
                Assert.That(enabled.Data.Chunks[2].MeshletCollection, Is.SameAs(initialMeshlets[2]));
                Assert.That(enabled.Data.Chunks[3].MeshletCollection, Is.SameAs(initialMeshlets[3]));
                Assert.That(enabled.Data.NormalizedHeightTexture, Is.SameAs(initialHeightTexture));

                // 2. Race-condition guard: advancing GeometryEditRevision before commit discards stale payload.
                source.SetHeights(4, 4, new float[,] { { 0.6f } });
                Assert.That(VividTerrainAsyncRebuildManager.TryDispatchAsyncGeometryRebuildNow(enabled.Component), Is.True);
                Assert.That(VividTerrainAsyncRebuildManager.WaitForInFlightJobForTests(enabled.Component), Is.True);

                // Simulate a newer brush stroke arriving before the completed job commits on the main thread.
                source.SetHeights(4, 4, new float[,] { { 0.95f } });
                int staleCommitted = VividTerrainAsyncRebuildManager.ProcessCompletedJobsNow();
                Assert.That(staleCommitted, Is.Zero);
                Assert.That(enabled.Component.IsGeometryOutdated, Is.True);
                Assert.That(terrain.drawHeightmap, Is.True);

                // 3. Re-dispatching at the latest revision commits the 0.95f edit and restores GPUDriven.
                Assert.That(VividTerrainAsyncRebuildManager.TryDispatchAsyncGeometryRebuildNow(enabled.Component), Is.True);
                Assert.That(VividTerrainAsyncRebuildManager.WaitForInFlightJobForTests(enabled.Component), Is.True);
                Assert.That(VividTerrainAsyncRebuildManager.ProcessCompletedJobsNow(), Is.EqualTo(1));
                Assert.That(enabled.Component.IsBakedDataOutdated, Is.False);
                Assert.That(terrain.drawHeightmap, Is.False);

                var heightSamples = enabled.Data.NormalizedHeightTexture.GetPixelData<ushort>(0);
                float committedHeight = heightSamples[4 * source.heightmapResolution + 4] / (float) ushort.MaxValue;
                Assert.That(committedHeight, Is.EqualTo(0.95f).Within(0.001f));
            }
            finally
            {
                VividTerrainAsyncRebuildManager.CancelAllPendingAndInFlight();
                VividTerrainAsyncRebuildManager.AutoAsyncRebuildEnabled = previousAutoAsync;
            }
        }

        private static TerrainData CreateTerrainData(string name, out float expectedMaximumHeight)
        {
            const int resolution = 33;
            var terrainData = new TerrainData
            {
                name = name,
                heightmapResolution = resolution,
                size = new Vector3(32.0f, 10.0f, 32.0f),
            };
            var heights = new float[resolution, resolution];
            for (int y = 0; y < resolution; y++)
            {
                for (int x = 0; x < resolution; x++)
                {
                    heights[y, x] = (x + y) / (float) ((resolution - 1) * 2) * 0.5f;
                }
            }

            terrainData.SetHeights(0, 0, heights);
            expectedMaximumHeight = 5.0f;
            return terrainData;
        }

        private static Texture2D CreateSolidTexture(Color32 color, bool linear)
        {
            var texture = new Texture2D(4, 4, TextureFormat.RGBA32, mipChain: true, linear: linear);
            var pixels = new Color32[16];
            for (int pixelIndex = 0; pixelIndex < pixels.Length; pixelIndex++)
                pixels[pixelIndex] = color;
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: false);
            return texture;
        }

        private static void AssertChunkBordersArePreservedAcrossLODs(
            in VividTerrainChunkData chunk,
            int expectedQuadCount)
        {
            VividMeshletCollectionAsset collection = chunk.MeshletCollection;
            Assert.That(collection, Is.Not.Null);
            Assert.That(collection.MeshLODLevelCount, Is.GreaterThan(1));

            Bounds bounds = chunk.LocalBounds;
            float stepX = bounds.size.x / expectedQuadCount;
            float stepZ = bounds.size.z / expectedQuadCount;
            for (int levelIndex = 0; levelIndex < collection.MeshLODLevelCount; levelIndex++)
            {
                var borderCoordinates = new HashSet<Vector2Int>();
                foreach (var node in collection.MeshLODNodes)
                {
                    if (node.LevelIndex != (uint) levelIndex)
                    {
                        continue;
                    }

                    for (uint meshletOffset = 0; meshletOffset < node.MeshletCount; meshletOffset++)
                    {
                        VividMeshlet meshlet = collection.Meshlets[(int) (node.MeshletStartIndex + meshletOffset)];
                        for (uint vertexOffset = 0; vertexOffset < meshlet.VertexCount; vertexOffset++)
                        {
                            var position = collection.VertexBuffer[(int) (meshlet.VertexOffset + vertexOffset)].Position;
                            int x = Mathf.RoundToInt((position.x - bounds.min.x) / stepX);
                            int y = Mathf.RoundToInt((position.z - bounds.min.z) / stepZ);
                            if (x == 0 || y == 0 || x == expectedQuadCount || y == expectedQuadCount)
                            {
                                borderCoordinates.Add(new Vector2Int(x, y));
                            }
                        }
                    }
                }

                for (int coordinate = 0; coordinate <= expectedQuadCount; coordinate++)
                {
                    Assert.That(
                        borderCoordinates,
                        Does.Contain(new Vector2Int(coordinate, 0)),
                        $"LOD {levelIndex} removed a bottom border vertex."
                    );
                    Assert.That(
                        borderCoordinates,
                        Does.Contain(new Vector2Int(coordinate, expectedQuadCount)),
                        $"LOD {levelIndex} removed a top border vertex."
                    );
                    Assert.That(
                        borderCoordinates,
                        Does.Contain(new Vector2Int(0, coordinate)),
                        $"LOD {levelIndex} removed a left border vertex."
                    );
                    Assert.That(
                        borderCoordinates,
                        Does.Contain(new Vector2Int(expectedQuadCount, coordinate)),
                        $"LOD {levelIndex} removed a right border vertex."
                    );
                }
            }
        }

        private static byte[] ReadMeshletBlob(VividMeshletCollectionAsset meshlets)
        {
            FieldInfo blobField = typeof(VividMeshletCollectionAsset).GetField(
                "m_MeshDataBlob",
                BindingFlags.Instance | BindingFlags.NonPublic
            );
            Assert.That(blobField, Is.Not.Null);
            return (byte[]) blobField.GetValue(meshlets);
        }

        private static void DestroyGeneratedData(VividTerrainData data)
        {
            if (data == null)
            {
                return;
            }

            foreach (VividTerrainChunkData chunk in data.Chunks)
            {
                if (chunk.MeshletCollection != null)
                {
                    Object.DestroyImmediate(chunk.MeshletCollection);
                }
            }

            if (data.NormalizedHeightTexture != null)
                Object.DestroyImmediate(data.NormalizedHeightTexture);

            Object.DestroyImmediate(data);
        }

        private static void EnsureSupportedPlatform()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
            {
                Assert.Ignore("Meshoptimizer native plugins are currently configured for Windows Editor only.");
            }
        }
    }
}
