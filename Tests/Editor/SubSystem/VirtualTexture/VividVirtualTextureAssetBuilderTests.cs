using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using VividRP.Editor;
using VividRP.Editor.GPUDriven;
using VividRP.Editor.GPUDriven.Meshlets;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.VirtualTexture;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public sealed class VividVirtualTextureAssetBuilderTests
    {
        private const string TempFolder = "Assets/VividVirtualTextureImporterTests";
        private readonly List<string> m_TempFiles = new();

        [Test]
        public void EncodeBaseColorForSRGB_PreservesLinearReflectanceAndAlpha()
        {
            var pixels = new[] { new Color32(128, 64, 32, 123), new Color32(0, 255, 0, 17) };
            VividVirtualTextureAssetBuilder.EncodeBaseColorForSRGB(pixels, sourceIsSRGB: false);
            Assert.That(pixels[0], Is.EqualTo(new Color32(188, 137, 99, 123)));
            Assert.That(pixels[1], Is.EqualTo(new Color32(0, 255, 0, 17)));
            Color decoded = ((Color)pixels[0]).linear;
            Assert.That(decoded.r, Is.EqualTo(128f / 255f).Within(0.004f));
            Assert.That(decoded.g, Is.EqualTo(64f / 255f).Within(0.004f));
            Assert.That(decoded.b, Is.EqualTo(32f / 255f).Within(0.004f));
        }

        [Test]
        public void EncodeBaseColorForSRGB_LeavesSRGBSourceBytesUnchanged()
        {
            var pixels = new[] { new Color32(128, 64, 32, 123) };
            VividVirtualTextureAssetBuilder.EncodeBaseColorForSRGB(pixels, sourceIsSRGB: true);
            Assert.That(pixels[0], Is.EqualTo(new Color32(128, 64, 32, 123)));
        }

        [TearDown]
        public void TearDown()
        {
            VividVirtualTextureAssetProducer.ResetStreamReadHandlersForTesting();
            AssetDatabase.DeleteAsset(TempFolder);
            for (int index = 0; index < m_TempFiles.Count; index++)
            {
                string path = m_TempFiles[index];
                if (File.Exists(path))
                    File.Delete(path);
            }

            m_TempFiles.Clear();
        }

        [Test]
        public void Generate_BuildsTileChunkAndFallbackMetadata()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            var fallbackColor = new Color32(9, 8, 7, 255);

            try
            {
                asset.name = "BuiltMetadata";
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    SourceTextureGUID = "source-guid",
                    SourceTexturePath = "Assets/Source.png",
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = fallbackColor,
                });

                Assert.That(asset.BuiltData, Is.SameAs(builtData));
                Assert.That(asset.SourceTextureGUID, Is.EqualTo("source-guid"));
                Assert.That(asset.SourceTexturePath, Is.EqualTo("Assets/Source.png"));
                Assert.That(asset.PageSize, Is.EqualTo(2));
                Assert.That(asset.BorderSize, Is.EqualTo(1));
                Assert.That(asset.MipCount, Is.EqualTo(2));
                Assert.That(asset.VirtualPageCountX, Is.EqualTo(2));
                Assert.That(asset.VirtualPageCountY, Is.EqualTo(2));
                Assert.That(asset.ChunkCount, Is.EqualTo(2));
                Assert.That(asset.TileCount, Is.EqualTo(5));
                Assert.That(builtData.FallbackColor, Is.EqualTo(fallbackColor));
                Assert.That(builtData.GraphicsFormat, Is.EqualTo(GraphicsFormat.R8G8B8A8_UNorm));

                int tileByteSize = builtData.PhysicalPageSize * builtData.PhysicalPageSize * 4;
                Assert.That(builtData.RawDataByteSize, Is.EqualTo(asset.TileCount * tileByteSize));
                Assert.That(builtData.Chunks[0].FirstMip, Is.EqualTo(0));
                Assert.That(builtData.Chunks[0].ByteOffset, Is.EqualTo(0));
                Assert.That(builtData.Chunks[0].ByteSize, Is.EqualTo(4 * tileByteSize));
                Assert.That(builtData.Chunks[1].FirstMip, Is.EqualTo(1));
                Assert.That(builtData.Chunks[1].ByteOffset, Is.EqualTo(4 * tileByteSize));
                Assert.That(builtData.Chunks[1].ByteSize, Is.EqualTo(tileByteSize));

                Assert.That(builtData.TryGetTileDescriptor(
                    new VirtualTexturePageCoord(1, 0, 0),
                    out VividVirtualTextureTileDescriptor tile), Is.True);
                Assert.That(tile.Mip, Is.EqualTo(0));
                Assert.That(tile.X, Is.EqualTo(1));
                Assert.That(tile.Y, Is.EqualTo(0));
                Assert.That(tile.ChunkIndex, Is.EqualTo(0));
                Assert.That(tile.ByteOffset, Is.EqualTo(tileByteSize));
                Assert.That(tile.ByteSize, Is.EqualTo(tileByteSize));

                foreach (VividVirtualTextureTileDescriptor builtTile in builtData.Tiles)
                {
                    VividVirtualTextureChunkDescriptor chunk = builtData.Chunks[builtTile.ChunkIndex];
                    Assert.That(chunk.ContainsMip(builtTile.Mip), Is.True);
                    Assert.That(chunk.ContainsByteRange(builtTile.ByteOffset, builtTile.ByteSize), Is.True);
                }
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void Generate_WritesStreamDataToExternalFile_WhenStreamPathProvided()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    SourceTextureGUID = "stream-source-guid",
                    SourceTexturePath = "Assets/StreamSource.png",
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = new Color32(1, 2, 3, 255),
                    StreamDataPath = streamDataPath,
                });

                Assert.That(File.Exists(streamDataPath), Is.True);
                Assert.That(new FileInfo(streamDataPath).Length, Is.EqualTo(builtData.RawDataByteSize));
                Assert.That(builtData.HasStreamData, Is.True);
                Assert.That(builtData.HasInlineRawData, Is.False);
                Assert.That(builtData.StreamDataPath, Is.EqualTo(streamDataPath.Replace('\\', '/')));
                Assert.That(builtData.StreamDataByteSize, Is.EqualTo(builtData.RawDataByteSize));
                Assert.That(builtData.TryGetTilePayload(new VirtualTexturePageCoord(0, 0, 0), out _), Is.False);
                Assert.That(builtData.TryGetTilePayloadLocation(
                    new VirtualTexturePageCoord(1, 0, 0),
                    out VividVirtualTextureTilePayloadLocation location), Is.True);

                int tileByteSize = builtData.PhysicalPageSize * builtData.PhysicalPageSize * 4;
                Assert.That(location.ByteOffset, Is.EqualTo(tileByteSize));
                Assert.That(location.ByteSize, Is.EqualTo(tileByteSize));
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void Generate_GPUDrivenSurfaceProfile_BuildsFixedThreeLayerRectangularStack()
        {
            Texture2D sourceTexture = CreateSourceTexture(256, 128, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    PageSize = 16,
                    BorderSize = 0,
                    MipCount = 1,
                    StreamDataPath = streamDataPath,
                    BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface,
                });

                Assert.That(asset.BuildProfile, Is.EqualTo(VividVirtualTextureBuildProfile.GPUDrivenSurface));
                Assert.That(asset.PageSize, Is.EqualTo(128));
                Assert.That(asset.BorderSize, Is.EqualTo(4));
                Assert.That(asset.VirtualPageCountX, Is.EqualTo(2));
                Assert.That(asset.VirtualPageCountY, Is.EqualTo(1));
                Assert.That(asset.MipCount, Is.EqualTo(1));
                Assert.That(asset.ContentLayerMask, Is.EqualTo(1));
                Assert.That(asset.ContentVersion, Is.Not.Zero);
                Assert.That(asset.AddressMode, Is.EqualTo(VividVirtualTextureAddressMode.Repeat));
                Assert.That(builtData.LayerCount, Is.EqualTo(3));
                Assert.That(builtData.Layers[0].Semantic, Is.EqualTo(VTLayerSemantic.BaseColor));
                Assert.That(builtData.Layers[0].Format, Is.EqualTo(GraphicsFormat.R8G8B8A8_SRGB));
                Assert.That(builtData.Layers[0].SRGB, Is.True);
                Assert.That(builtData.Layers[1].Semantic, Is.EqualTo(VTLayerSemantic.Normal));
                Assert.That(builtData.Layers[1].FallbackColor, Is.EqualTo(new Color32(128, 128, 255, 128)));
                Assert.That(builtData.Layers[2].Semantic, Is.EqualTo(VTLayerSemantic.Mask));
                Assert.That(builtData.Layers[2].FallbackColor, Is.EqualTo(new Color32(255, 255, 255, 255)));
                Assert.That(builtData.HasStreamData, Is.True);
                Assert.That(builtData.HasInlineRawData, Is.False);

                int layerByteSize = builtData.PhysicalPageSize * builtData.PhysicalPageSize * 4;
                Assert.That(builtData.Tiles[0].ByteSize, Is.EqualTo(layerByteSize * 3));
                Assert.That(new FileInfo(streamDataPath).Length, Is.EqualTo(builtData.RawDataByteSize));
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void GPUDrivenProducer_TranslatesAtlasRequestsAndStreamsAssetPageData()
        {
            Texture2D sourceTexture = CreateSourceTexture(256, 128, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();
            GPUDrivenVirtualTextureProducer producer = null;

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    StreamDataPath = streamDataPath,
                    BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface,
                });
                byte[] streamBytes = File.ReadAllBytes(streamDataPath);
                Object.DestroyImmediate(sourceTexture);
                sourceTexture = null;

                var localCoord = new VirtualTexturePageCoord(1, 0, 0);
                Assert.That(builtData.TryGetTilePayloadLocation(localCoord, out VividVirtualTextureTilePayloadLocation location), Is.True);
                int capturedOffset = -1;
                int capturedSize = -1;
                var completionSource = new TaskCompletionSource<byte[]>();
                VividVirtualTextureAssetProducer.SetStreamReadHandlersForTesting(
                    (path, byteOffset, byteSize, cancellationToken) =>
                    {
                        capturedOffset = byteOffset;
                        capturedSize = byteSize;
                        return completionSource.Task;
                    });

                VirtualTextureSpaceDesc globalDesc = CreateGPUDrivenSpaceDesc();
                ComputeShader computeShader = PipelineResourceManager.Get<VividRPCoreResources>()
                    ?.GPUDrivenVirtualTexturePageProducerCompute;
                Assert.That(computeShader, Is.Not.Null);
                producer = new GPUDrivenVirtualTextureProducer("StreamedAtlas", globalDesc, computeShader);
                producer.RegisterStreamedEntry(new RectInt(4, 2, 2, 1), asset);
                var globalRequest = new VTRequest(
                    1,
                    new VirtualTexturePageCoord(5, 2, 0),
                    0,
                    1,
                    1,
                    0);

                Assert.That(producer.RequestPageData(globalDesc, globalRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(capturedOffset, Is.EqualTo(location.ByteOffset));
                Assert.That(capturedSize, Is.EqualTo(location.ByteSize));
                Assert.That(producer.PendingStreamTaskCount, Is.EqualTo(1));

                var payload = new byte[location.ByteSize];
                Array.Copy(streamBytes, location.ByteOffset, payload, 0, payload.Length);
                completionSource.SetResult(payload);

                Assert.That(producer.RequestPageData(globalDesc, globalRequest), Is.EqualTo(VTPageRequestStatus.Available));
                IVTPageUploadFinalizer finalizer = producer.ProducePageData(globalDesc, globalRequest);
                Assert.That(finalizer, Is.InstanceOf<IVTMultiLayerPageFinalizer>());
                Assert.That(finalizer, Is.Not.InstanceOf<IVTGpuPageFinalizer>());
                Assert.That(producer.PendingStreamTaskCount, Is.Zero);
                finalizer.Dispose();
            }
            finally
            {
                producer?.Dispose();
                VividVirtualTextureAssetProducer.ResetStreamReadHandlersForTesting();
                if (sourceTexture != null)
                    Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void GPUDrivenProducer_RetireRequests_RetiresOnlyStaleTasksAcrossMultipleEntriesWithoutAllocating()
        {
            Texture2D sourceTexture = CreateSourceTexture(256, 128, readable: true);
            VividVirtualTextureAsset activeAsset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData activeBuiltData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            VividVirtualTextureAsset idleAsset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData idleBuiltData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string activeStreamPath = CreateTempStreamDataPath();
            string idleStreamPath = CreateTempStreamDataPath();
            GPUDrivenVirtualTextureProducer producer = null;
            var pendingTasks = new List<TaskCompletionSource<byte[]>>();

            try
            {
                VividVirtualTextureAssetBuilder.Generate(activeAsset, activeBuiltData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    StreamDataPath = activeStreamPath,
                    BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface,
                });
                VividVirtualTextureAssetBuilder.Generate(idleAsset, idleBuiltData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    StreamDataPath = idleStreamPath,
                    BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface,
                });

                VividVirtualTextureAssetProducer.SetStreamReadHandlersForTesting(
                    (path, byteOffset, byteSize, cancellationToken) =>
                    {
                        var tcs = new TaskCompletionSource<byte[]>();
                        cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
                        pendingTasks.Add(tcs);
                        return tcs.Task;
                    });

                VirtualTextureSpaceDesc globalDesc = CreateGPUDrivenSpaceDesc();
                ComputeShader computeShader = PipelineResourceManager.Get<VividRPCoreResources>()
                    ?.GPUDrivenVirtualTexturePageProducerCompute;
                Assert.That(computeShader, Is.Not.Null);
                producer = new GPUDrivenVirtualTextureProducer("StreamedAtlasRetire", globalDesc, computeShader);
                producer.RegisterStreamedEntry(new RectInt(0, 0, 2, 1), idleAsset);
                producer.RegisterStreamedEntry(new RectInt(4, 2, 2, 1), activeAsset);

                var liveRequest = new VTRequest(1, new VirtualTexturePageCoord(4, 2, 0), 0, 1, 1, 0);
                var staleRequest = new VTRequest(1, new VirtualTexturePageCoord(5, 2, 0), 1, 2, 1, 0);
                Assert.That(producer.RequestPageData(globalDesc, liveRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(producer.RequestPageData(globalDesc, staleRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(producer.PendingStreamTaskCount, Is.EqualTo(2));

                var bothLive = new[] { liveRequest, staleRequest };
                producer.RetireRequests(bothLive);
                long before = System.GC.GetAllocatedBytesForCurrentThread();
                for (int iteration = 0; iteration < 256; iteration++)
                    producer.RetireRequests(bothLive);
                long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
                Assert.That(producer.PendingStreamTaskCount, Is.EqualTo(2));

                producer.RetireRequests(new[] { liveRequest });
                Assert.That(producer.PendingStreamTaskCount, Is.EqualTo(1));
                Assert.That(pendingTasks[1].Task.IsCanceled, Is.True);
                Assert.That(pendingTasks[0].Task.IsCanceled, Is.False);

                producer.RetireRequests(null);
                Assert.That(producer.PendingStreamTaskCount, Is.Zero);
                Assert.That(pendingTasks[0].Task.IsCanceled, Is.True);
            }
            finally
            {
                producer?.Dispose();
                VividVirtualTextureAssetProducer.ResetStreamReadHandlersForTesting();
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(activeAsset);
                Object.DestroyImmediate(activeBuiltData);
                Object.DestroyImmediate(idleAsset);
                Object.DestroyImmediate(idleBuiltData);
            }
        }

        [Test]
        public void Generate_BuildsBaseColorAndNormalLayers()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            Texture2D normalTexture = CreateOffsetSourceTexture(4, 4, readable: true, offset: 80);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            var baseFallback = new Color32(9, 8, 7, 255);
            var normalFallback = new Color32(128, 128, 255, 255);
            var coord = new VirtualTexturePageCoord(1, 0, 0);

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    NormalTexture = normalTexture,
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = baseFallback,
                    NormalFallbackColor = normalFallback,
                });

                Assert.That(builtData.LayerCount, Is.EqualTo(2));
                Assert.That(builtData.Layers[0].Semantic, Is.EqualTo(VTLayerSemantic.BaseColor));
                Assert.That(builtData.Layers[0].FallbackColor, Is.EqualTo(baseFallback));
                Assert.That(builtData.Layers[1].Semantic, Is.EqualTo(VTLayerSemantic.Normal));
                Assert.That(builtData.Layers[1].SRGB, Is.False);
                Assert.That(builtData.Layers[1].FallbackColor, Is.EqualTo(normalFallback));

                int layerByteSize = builtData.PhysicalPageSize * builtData.PhysicalPageSize * 4;
                Assert.That(builtData.RawDataByteSize, Is.EqualTo(asset.TileCount * layerByteSize * 2));
                Assert.That(builtData.TryGetTileDescriptor(coord, out VividVirtualTextureTileDescriptor tile), Is.True);
                Assert.That(tile.ByteSize, Is.EqualTo(layerByteSize * 2));

                VirtualTextureSpaceDesc desc = builtData.CreateSpaceDesc(
                    "LayeredRuntimeProducer",
                    cachePageCount: 2,
                    maxUploadsPerFrame: 1,
                    feedbackCapacity: 16);
                Assert.That(desc.StackDesc.LayerCount, Is.EqualTo(2));
                Assert.That(desc.StackDesc.TryGetLayerIndex(VTLayerSemantic.Normal, out int normalLayerIndex), Is.True);
                Assert.That(normalLayerIndex, Is.EqualTo(1));

                var request = new VTRequest(1, coord, 0, 1, 1, 0);
                var expectedBaseProducer = new VTTexture2DPageProducer(sourceTexture);
                var expectedNormalProducer = new VTTexture2DPageProducer(normalTexture);
                var expectedBasePixels = new Color32[desc.PhysicalPageSize * desc.PhysicalPageSize];
                var expectedNormalPixels = new Color32[expectedBasePixels.Length];
                expectedBaseProducer.WritePage(desc, request, expectedBasePixels);
                expectedNormalProducer.WritePage(desc, request, expectedNormalPixels);

                var producer = new VividVirtualTextureAssetProducer(asset);
                IVTPageFinalizer finalizer = (IVTPageFinalizer)producer.ProducePageData(desc, request);
                Assert.That(finalizer, Is.InstanceOf<IVTMultiLayerPageFinalizer>());
                var multiLayerFinalizer = (IVTMultiLayerPageFinalizer)finalizer;
                Assert.That(multiLayerFinalizer.LayerCount, Is.EqualTo(2));

                var stagingTexture = new Texture2DArray(
                    desc.PhysicalPageSize,
                    desc.PhysicalPageSize,
                    2,
                    desc.GraphicsFormat,
                    TextureCreationFlags.None);
                var scratchPixels = new Color32[expectedBasePixels.Length];

                try
                {
                    multiLayerFinalizer.FinalizeUploadLayer(stagingTexture, 0, 0, scratchPixels);
                    multiLayerFinalizer.FinalizeUploadLayer(stagingTexture, 1, 1, scratchPixels);
                    stagingTexture.Apply(false, false);

                    Assert.That(stagingTexture.GetPixels32(0, 0), Is.EqualTo(expectedBasePixels));
                    Assert.That(stagingTexture.GetPixels32(1, 0), Is.EqualTo(expectedNormalPixels));
                }
                finally
                {
                    finalizer.Dispose();
                    producer.Dispose();
                    Object.DestroyImmediate(stagingTexture);
                }
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(normalTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void AssetProducer_StreamsTilePayloadAsynchronously_AndDeduplicatesRequests()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();
            var coord = new VirtualTexturePageCoord(1, 0, 0);

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = new Color32(0, 0, 0, 255),
                    StreamDataPath = streamDataPath,
                });

                VirtualTextureSpaceDesc desc = builtData.CreateSpaceDesc(
                    "AsyncStreamProducer",
                    cachePageCount: 2,
                    maxUploadsPerFrame: 1,
                    feedbackCapacity: 16);
                var expectedProducer = new VTTexture2DPageProducer(sourceTexture);
                var request = new VTRequest(1, coord, 0, 1, 7, 0);
                var expectedPixels = new Color32[desc.PhysicalPageSize * desc.PhysicalPageSize];
                expectedProducer.WritePage(desc, request, expectedPixels);
                byte[] expectedBytes = ToRGBA32Bytes(expectedPixels);
                Object.DestroyImmediate(sourceTexture);
                sourceTexture = null;

                int readCount = 0;
                var completionSource = new TaskCompletionSource<byte[]>();
                VividVirtualTextureAssetProducer.SetStreamReadHandlersForTesting(
                    (path, byteOffset, byteSize, cancellationToken) =>
                    {
                        readCount += 1;
                        Assert.That(path, Is.EqualTo(Path.GetFullPath(streamDataPath)));
                        Assert.That(byteSize, Is.EqualTo(expectedBytes.Length));
                        cancellationToken.Register(() => completionSource.TrySetCanceled());
                        return completionSource.Task;
                    });

                var producer = new VividVirtualTextureAssetProducer(asset);
                Assert.That(producer.RequestPageData(desc, request), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(producer.RequestPageData(desc, request), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(readCount, Is.EqualTo(1));
                Assert.That(producer.PendingStreamTaskCountForTesting, Is.EqualTo(1));

                var tasks = new List<IVTPageProducerTask>();
                producer.GatherTasks(tasks);
                Assert.That(tasks, Has.Count.EqualTo(1));
                Assert.That(tasks[0].IsCompleted, Is.False);

                completionSource.SetResult(expectedBytes);
                Assert.That(producer.RequestPageData(desc, request), Is.EqualTo(VTPageRequestStatus.Available));
                IVTPageFinalizer finalizer = (IVTPageFinalizer)producer.ProducePageData(desc, request);
                Assert.That(finalizer, Is.Not.Null);
                Assert.That(producer.PendingStreamTaskCountForTesting, Is.EqualTo(0));

                var stagingTexture = new Texture2DArray(
                    desc.PhysicalPageSize,
                    desc.PhysicalPageSize,
                    1,
                    desc.GraphicsFormat,
                    TextureCreationFlags.None);
                var scratchPixels = new Color32[expectedPixels.Length];

                try
                {
                    finalizer.FinalizeUpload(stagingTexture, 0, scratchPixels);
                    stagingTexture.Apply(false, false);
                    Assert.That(stagingTexture.GetPixels32(0, 0), Is.EqualTo(expectedPixels));
                }
                finally
                {
                    finalizer.Dispose();
                    producer.Dispose();
                    Object.DestroyImmediate(stagingTexture);
                }
            }
            finally
            {
                if (sourceTexture != null)
                    Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void AssetProducer_RetiresStaleStreamTasks()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = new Color32(0, 0, 0, 255),
                    StreamDataPath = streamDataPath,
                });

                var pendingTasks = new List<TaskCompletionSource<byte[]>>();
                VividVirtualTextureAssetProducer.SetStreamReadHandlersForTesting(
                    (path, byteOffset, byteSize, cancellationToken) =>
                    {
                        var completionSource = new TaskCompletionSource<byte[]>();
                        cancellationToken.Register(() => completionSource.TrySetCanceled());
                        pendingTasks.Add(completionSource);
                        return completionSource.Task;
                    });

                VirtualTextureSpaceDesc desc = builtData.CreateSpaceDesc(
                    "RetireStreamProducer",
                    cachePageCount: 2,
                    maxUploadsPerFrame: 1,
                    feedbackCapacity: 16);
                var producer = new VividVirtualTextureAssetProducer(asset);
                var liveRequest = new VTRequest(1, new VirtualTexturePageCoord(0, 0, 0), 0, 1, 1, 0);
                var staleRequest = new VTRequest(1, new VirtualTexturePageCoord(1, 0, 0), 1, 2, 1, 0);

                try
                {
                    Assert.That(producer.RequestPageData(desc, liveRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                    Assert.That(producer.RequestPageData(desc, staleRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                    Assert.That(producer.PendingStreamTaskCountForTesting, Is.EqualTo(2));

                    var liveRequests = new[] { liveRequest, staleRequest, liveRequest };
                    // First non-empty retirement must not initialize a scratch set or Keys wrapper.
                    long before = System.GC.GetAllocatedBytesForCurrentThread();
                    producer.RetireRequests(liveRequests);
                    long allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                    Assert.That(allocated, Is.Zero);
                    Assert.That(producer.PendingStreamTaskCountForTesting, Is.EqualTo(2));

                    producer.RetireRequests(liveRequests);
                    before = System.GC.GetAllocatedBytesForCurrentThread();
                    for (int iteration = 0; iteration < 256; iteration++)
                        producer.RetireRequests(liveRequests);
                    allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;
                    Assert.That(allocated, Is.Zero);

                    producer.RetireRequests(new[] { liveRequest });

                    Assert.That(producer.PendingStreamTaskCountForTesting, Is.EqualTo(1));
                    Assert.That(pendingTasks[1].Task.IsCanceled, Is.True);
                    producer.RetireRequests(null);
                    Assert.That(producer.PendingStreamTaskCountForTesting, Is.Zero);
                    Assert.That(pendingTasks[0].Task.IsCanceled, Is.True);
                }
                finally
                {
                    producer.Dispose();
                }
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void AssetProducer_AppliesGlobalBackpressureAcrossStreamedAssets()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();
            VividVirtualTextureAssetProducer firstProducer = null;
            VividVirtualTextureAssetProducer secondProducer = null;

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = new Color32(0, 0, 0, 255),
                    StreamDataPath = streamDataPath,
                });

                var pendingTasks = new List<TaskCompletionSource<byte[]>>();
                VividVirtualTextureAssetProducer.SetMaxPendingStreamReadCountForTesting(1);
                VividVirtualTextureAssetProducer.SetStreamReadHandlersForTesting(
                    (path, byteOffset, byteSize, cancellationToken) =>
                    {
                        var completionSource = new TaskCompletionSource<byte[]>();
                        cancellationToken.Register(() => completionSource.TrySetCanceled());
                        pendingTasks.Add(completionSource);
                        return completionSource.Task;
                    });

                VirtualTextureSpaceDesc desc = builtData.CreateSpaceDesc(
                    "GlobalStreamBackpressure",
                    cachePageCount: 3,
                    maxUploadsPerFrame: 2,
                    feedbackCapacity: 16);
                firstProducer = new VividVirtualTextureAssetProducer(asset);
                secondProducer = new VividVirtualTextureAssetProducer(asset);
                var firstRequest = new VTRequest(
                    1,
                    new VirtualTexturePageCoord(0, 0, 0),
                    0,
                    1,
                    1,
                    0);
                var secondRequest = new VTRequest(
                    2,
                    new VirtualTexturePageCoord(1, 0, 0),
                    1,
                    1,
                    1,
                    0);

                Assert.That(firstProducer.RequestPageData(desc, firstRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(secondProducer.RequestPageData(desc, secondRequest), Is.EqualTo(VTPageRequestStatus.Saturated));
                Assert.That(pendingTasks, Has.Count.EqualTo(1));
                Assert.That(VividVirtualTextureAssetProducer.GlobalPendingStreamReadCountForTesting, Is.EqualTo(1));

                firstProducer.CancelRequest(desc, firstRequest);
                Assert.That(pendingTasks[0].Task.IsCanceled, Is.True);
                Assert.That(VividVirtualTextureAssetProducer.GlobalPendingStreamReadCountForTesting, Is.EqualTo(0));

                Assert.That(secondProducer.RequestPageData(desc, secondRequest), Is.EqualTo(VTPageRequestStatus.Pending));
                Assert.That(pendingTasks, Has.Count.EqualTo(2));
                Assert.That(VividVirtualTextureAssetProducer.GlobalPendingStreamReadCountForTesting, Is.EqualTo(1));
            }
            finally
            {
                firstProducer?.Dispose();
                secondProducer?.Dispose();
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void AssetProducer_WritesBakedPage_WhenSourceTextureIsGone()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            var coord = new VirtualTexturePageCoord(1, 0, 0);

            try
            {
                asset.name = "RuntimeProducer";
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = new Color32(0, 0, 0, 255),
                });

                VirtualTextureSpaceDesc desc = builtData.CreateSpaceDesc(
                    "RuntimeProducer",
                    cachePageCount: 2,
                    maxUploadsPerFrame: 1,
                    feedbackCapacity: 16);
                var expectedProducer = new VTTexture2DPageProducer(sourceTexture);
                var request = new VTRequest(1, coord, 0, 1, 1, 0);
                var expectedPixels = new Color32[desc.PhysicalPageSize * desc.PhysicalPageSize];
                expectedProducer.WritePage(desc, request, expectedPixels);

                Object.DestroyImmediate(sourceTexture);
                sourceTexture = null;

                var producer = new VividVirtualTextureAssetProducer(asset);
                Assert.That(producer.RequestPageData(desc, request), Is.EqualTo(VTPageRequestStatus.Available));

                IVTPageFinalizer finalizer = (IVTPageFinalizer)producer.ProducePageData(desc, request);
                Assert.That(finalizer, Is.Not.Null);

                var stagingTexture = new Texture2DArray(
                    desc.PhysicalPageSize,
                    desc.PhysicalPageSize,
                    1,
                    desc.GraphicsFormat,
                    TextureCreationFlags.None);
                var scratchPixels = new Color32[expectedPixels.Length];

                try
                {
                    finalizer.FinalizeUpload(stagingTexture, 0, scratchPixels);
                    stagingTexture.Apply(false, false);
                    Color32[] actualPixels = stagingTexture.GetPixels32(0, 0);
                    Assert.That(actualPixels, Is.EqualTo(expectedPixels));
                }
                finally
                {
                    finalizer.Dispose();
                    Object.DestroyImmediate(stagingTexture);
                }
            }
            finally
            {
                if (sourceTexture != null)
                    Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void Generate_BakesFromNonReadableSourceTexture()
        {
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: false);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();

            try
            {
                Assert.That(sourceTexture.isReadable, Is.False);
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    PageSize = 2,
                    BorderSize = 1,
                    MipCount = 2,
                    FallbackColor = new Color32(0, 0, 0, 255),
                });

                Assert.That(asset.BuiltData, Is.SameAs(builtData));
                Assert.That(builtData.TileCount, Is.EqualTo(5));
                Assert.That(builtData.RawDataByteSize, Is.GreaterThan(0));
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void Importer_BuildsVirtualTextureAsset_FromTextureAsset()
        {
            Directory.CreateDirectory(TempFolder);
            string texturePath = $"{TempFolder}/Source.png";
            Texture2D sourceTexture = CreateSourceTexture(4, 4, readable: true);
            File.WriteAllBytes(texturePath, sourceTexture.EncodeToPNG());
            Object.DestroyImmediate(sourceTexture);
            AssetDatabase.ImportAsset(texturePath, ImportAssetOptions.ForceSynchronousImport);
            Texture2D importedTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            Assert.That(importedTexture, Is.Not.Null);

            string vtAssetPath = VividVirtualTextureAssetImporter.CreateAssetForTexture(importedTexture);
            Assert.That(vtAssetPath, Is.Not.Empty);
            Assert.That(AssetImporter.GetAtPath(vtAssetPath), Is.TypeOf<VividVirtualTextureAssetImporter>());
            var importer = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtAssetPath);
            importer.PageSize = 2;
            importer.BorderSize = 1;
            importer.MipCount = 2;
            EditorUtility.SetDirty(importer);
            importer.SaveAndReimport();

            VividVirtualTextureAsset vtAsset = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtAssetPath);
            Assert.That(vtAsset, Is.Not.Null);
            Assert.That(vtAsset.BuiltData, Is.Not.Null);
            Assert.That(vtAsset.SourceTexturePath, Is.EqualTo(texturePath));
            Assert.That(vtAsset.SourceTextureGUID, Is.EqualTo(AssetDatabase.AssetPathToGUID(texturePath)));
            Assert.That(vtAsset.PageSize, Is.EqualTo(2));
            Assert.That(vtAsset.BorderSize, Is.EqualTo(1));
            Assert.That(vtAsset.MipCount, Is.EqualTo(2));
            Assert.That(vtAsset.TileCount, Is.EqualTo(5));
            Assert.That(vtAsset.BuiltData.HasStreamData, Is.True);
            Assert.That(vtAsset.BuiltData.HasInlineRawData, Is.False);
            Assert.That(File.Exists(vtAsset.BuiltData.StreamDataPath), Is.True);
            Assert.That(
                vtAsset.BuiltData.RuntimeStreamDataPath,
                Is.EqualTo(VividVirtualTextureAssetImporter.GetRuntimeStreamDataPath(
                    AssetDatabase.AssetPathToGUID(vtAssetPath))));
        }

        [Test]
        public void Generate_GPUDrivenSurfaceProfile_UsesEightTexelHighQualityBorder()
        {
            Texture2D sourceTexture = CreateSourceTexture(128, 128, readable: true);
            VividVirtualTextureAsset asset = ScriptableObject.CreateInstance<VividVirtualTextureAsset>();
            VividVirtualTextureBuiltData builtData = ScriptableObject.CreateInstance<VividVirtualTextureBuiltData>();
            string streamDataPath = CreateTempStreamDataPath();

            try
            {
                VividVirtualTextureAssetBuilder.Generate(asset, builtData, new VividVirtualTextureAssetBuilder.Parameters
                {
                    SourceTexture = sourceTexture,
                    BorderSize = 8,
                    StreamDataPath = streamDataPath,
                    BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface,
                });

                Assert.That(asset.BorderSize, Is.EqualTo(8));
                Assert.That(builtData.PhysicalPageSize, Is.EqualTo(144));
            }
            finally
            {
                Object.DestroyImmediate(sourceTexture);
                Object.DestroyImmediate(asset);
                Object.DestroyImmediate(builtData);
            }
        }

        [Test]
        public void Importer_GPUDrivenSurfaceProfile_UsesDesktopBCnWithoutVersion3Marker()
        {
            Directory.CreateDirectory(TempFolder);
            string texturePath = $"{TempFolder}/GPUDrivenSurfaceSource.png";
            Texture2D sourceTexture = CreateSourceTexture(256, 128, readable: true);
            File.WriteAllBytes(texturePath, sourceTexture.EncodeToPNG());
            Object.DestroyImmediate(sourceTexture);
            AssetDatabase.ImportAsset(texturePath, ImportAssetOptions.ForceSynchronousImport);
            Texture2D importedTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            Assert.That(importedTexture, Is.Not.Null);

            string vtAssetPath = $"{TempFolder}/GPUDrivenSurface.vividvt";
            File.WriteAllText(vtAssetPath, string.Empty);
            AssetDatabase.ImportAsset(vtAssetPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtAssetPath);
            Assert.That(importer, Is.Not.Null);
            importer.SourceTexture = importedTexture;
            importer.BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            importer.AddressMode = VividVirtualTextureAddressMode.Repeat;
            importer.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            importer.StreamCompression = VividVirtualTextureStreamCompression.None;
            EditorUtility.SetDirty(importer);
            importer.SaveAndReimport();

            VividVirtualTextureAsset vtAsset = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtAssetPath);
            Assert.That(vtAsset, Is.Not.Null);
            Assert.That(vtAsset.BuiltData, Is.Not.Null);
            Assert.That(vtAsset.BuildProfile, Is.EqualTo(VividVirtualTextureBuildProfile.GPUDrivenSurface));
            Assert.That(vtAsset.StorageProfile, Is.EqualTo(VividVirtualTextureStorageProfile.DesktopBCn));
            Assert.That(vtAsset.PageSize, Is.EqualTo(128));
            Assert.That(
                vtAsset.BorderSize,
                Is.EqualTo(VirtualTextureGPUDrivenTextureBackend
                    .ResolveDescriptorProfile(
                        VirtualTextureGPUDrivenTextureBackend.ResolveActivePhysicalPoolQuality())
                    .BorderSize));
            Assert.That(vtAsset.BuiltData.LayerCount, Is.EqualTo(4));
            Assert.That(vtAsset.AddressMode, Is.EqualTo(VividVirtualTextureAddressMode.Repeat));
            Assert.That(
                VirtualTextureGPUDrivenTextureBackend.IsCompatibleStreamedAsset(
                    vtAsset,
                    out string validationMessage),
                Is.True,
                validationMessage);
        }

        [Test]
        public void Importer_GPUDrivenSurfaceProfile_SkipsUnrelatedPipelineSaveAndTracksSourceTexture()
        {
            Directory.CreateDirectory(TempFolder);
            var previousQualityPipeline = QualitySettings.renderPipeline;
            var pipeline = ScriptableObject.CreateInstance<VividRenderPipelineAsset>();
            // Keep the project's effective border so this test does not invalidate other VTs.
            pipeline.GPUDrivenVirtualTexturePhysicalPoolQuality =
                VirtualTextureGPUDrivenTextureBackend.ResolveActivePhysicalPoolQuality();
            AssetDatabase.CreateAsset(pipeline, $"{TempFolder}/Pipeline.asset");

            try
            {
                QualitySettings.renderPipeline = pipeline;
                Assert.That(VividRenderPipelineAsset.GetActiveAsset(), Is.SameAs(pipeline));

                Texture2D texture = CreateSourceTexture(4, 4, readable: true);
                AssetDatabase.CreateAsset(texture, $"{TempFolder}/Source.asset");
                string vtPath = $"{TempFolder}/Surface.vividvt";
                File.WriteAllText(vtPath, VividVirtualTextureAssetImporter.Version3Marker);
                AssetDatabase.ImportAsset(vtPath, ImportAssetOptions.ForceSynchronousImport);
                var importer = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtPath);
                importer.SourceTexture = texture;
                importer.BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
                importer.StreamCompression = VividVirtualTextureStreamCompression.None;
                EditorUtility.SetDirty(importer);
                importer.SaveAndReimport();

                var vt = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtPath);
                Assert.That(vt.BuiltData.HasStreamData, Is.True);
                string streamPath = vt.BuiltData.StreamDataPath;
                Assert.That(streamPath, Does.StartWith(VividVirtualTextureDdcCache.LocalCacheRelativeFolder + "/"));
                string resolvedStreamPath = VividVirtualTextureDdcCache.ResolveAbsolutePath(streamPath);
                var sentinel = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(resolvedStreamPath, sentinel);

                pipeline.EnableGPUDrivenOcclusionCulling = !pipeline.EnableGPUDrivenOcclusionCulling;
                EditorUtility.SetDirty(pipeline);
                AssetDatabase.SaveAssetIfDirty(pipeline);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var vtAfterPipeline = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtPath);
                Assert.That(vtAfterPipeline.BuiltData.StreamDataPath, Is.EqualTo(streamPath));
                Assert.That(File.GetLastWriteTimeUtc(resolvedStreamPath), Is.EqualTo(sentinel));

                texture.SetPixel(0, 0, Color.magenta);
                texture.Apply();
                EditorUtility.SetDirty(texture);
                AssetDatabase.SaveAssetIfDirty(texture);
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
                var vtAfterTexture = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtPath);
                string updatedStreamPath = vtAfterTexture.BuiltData.StreamDataPath;
                string resolvedUpdatedStreamPath = VividVirtualTextureDdcCache.ResolveAbsolutePath(updatedStreamPath);
                Assert.That(File.Exists(resolvedUpdatedStreamPath), Is.True);
                bool contentUpdated = !string.Equals(updatedStreamPath, streamPath, StringComparison.OrdinalIgnoreCase)
                                      || File.GetLastWriteTimeUtc(resolvedUpdatedStreamPath) != sentinel;
                Assert.That(contentUpdated, Is.True);
            }
            finally
            {
                QualitySettings.renderPipeline = previousQualityPipeline;
            }
        }

        [Test]
        public void Importer_DdcCache_StoresStreamInLibrary_ReusesCacheAndSurvivesAssetMove()
        {
            Directory.CreateDirectory(TempFolder);
            string texturePath = $"{TempFolder}/DdcSource.png";
            Texture2D sourceTexture = CreateSourceTexture(128, 128, readable: true);
            File.WriteAllBytes(texturePath, sourceTexture.EncodeToPNG());
            Object.DestroyImmediate(sourceTexture);
            AssetDatabase.ImportAsset(texturePath, ImportAssetOptions.ForceSynchronousImport);
            Texture2D importedTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texturePath);
            Assert.That(importedTexture, Is.Not.Null);

            string vtPathA = $"{TempFolder}/First.vividvt";
            File.WriteAllText(vtPathA, VividVirtualTextureAssetImporter.Version3Marker);
            AssetDatabase.ImportAsset(vtPathA, ImportAssetOptions.ForceSynchronousImport);
            var importerA = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtPathA);
            importerA.SourceTexture = importedTexture;
            importerA.BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            importerA.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            importerA.StreamCompression = VividVirtualTextureStreamCompression.None;
            EditorUtility.SetDirty(importerA);
            importerA.SaveAndReimport();

            var vtA = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtPathA);
            Assert.That(vtA, Is.Not.Null);
            Assert.That(vtA.BuiltData.StreamDataPath, Does.StartWith(VividVirtualTextureDdcCache.LocalCacheRelativeFolder + "/"));
            Assert.That(Directory.GetFiles(TempFolder, "*.stream", SearchOption.AllDirectories), Is.Empty);

            string absStreamA = VividVirtualTextureDdcCache.ResolveAbsolutePath(vtA.BuiltData.StreamDataPath);
            Assert.That(File.Exists(absStreamA), Is.True);
            var sentinel = new DateTime(2005, 5, 5, 0, 0, 0, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(absStreamA, sentinel);

            // Second identical VT must hit the content-addressed DDC without rewriting the .stream file.
            string vtPathB = $"{TempFolder}/Duplicate.vividvt";
            File.WriteAllText(vtPathB, VividVirtualTextureAssetImporter.Version3Marker);
            AssetDatabase.ImportAsset(vtPathB, ImportAssetOptions.ForceSynchronousImport);
            var importerB = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtPathB);
            importerB.SourceTexture = importedTexture;
            importerB.BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            importerB.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            importerB.StreamCompression = VividVirtualTextureStreamCompression.None;
            EditorUtility.SetDirty(importerB);
            importerB.SaveAndReimport();

            var vtB = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtPathB);
            Assert.That(vtB.BuiltData.StreamDataPath, Is.EqualTo(vtA.BuiltData.StreamDataPath));
            Assert.That(File.GetLastWriteTimeUtc(absStreamA), Is.EqualTo(sentinel));

            // Moving/renaming the .vividvt asset must not break its stream path or container validation.
            AssetDatabase.CreateFolder(TempFolder, "MovedSubfolder");
            string movedPath = $"{TempFolder}/MovedSubfolder/Renamed.vividvt";
            Assert.That(AssetDatabase.MoveAsset(vtPathA, movedPath), Is.Empty);
            var vtMoved = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(movedPath);
            Assert.That(vtMoved, Is.Not.Null);
            Assert.That(vtMoved.BuiltData.StreamDataPath, Is.EqualTo(vtB.BuiltData.StreamDataPath));
            Assert.That(VividVirtualTextureAssetProducer.ValidateContainerHeader(absStreamA, vtMoved.BuiltData), Is.True);
        }

        [Test]
        public void BuildPlayerProcessor_Reachability_PackagesReferencedOnlyAndIgnoresUnreferencedBrokenVt()
        {
            Directory.CreateDirectory(TempFolder);
            string texRefPath = $"{TempFolder}/ReachableTex.png";
            string texBrokenPath = $"{TempFolder}/BrokenTex.png";

            Texture2D refTex = CreateSourceTexture(128, 128, readable: true);
            File.WriteAllBytes(texRefPath, refTex.EncodeToPNG());
            Object.DestroyImmediate(refTex);

            Texture2D brokenTex = CreateSourceTexture(128, 128, readable: true);
            brokenTex.SetPixel(0, 0, Color.cyan);
            brokenTex.Apply();
            File.WriteAllBytes(texBrokenPath, brokenTex.EncodeToPNG());
            Object.DestroyImmediate(brokenTex);

            AssetDatabase.ImportAsset(texRefPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(texBrokenPath, ImportAssetOptions.ForceSynchronousImport);

            string vtRefPath = $"{TempFolder}/Reachable.vividvt";
            File.WriteAllText(vtRefPath, VividVirtualTextureAssetImporter.Version3Marker);
            AssetDatabase.ImportAsset(vtRefPath, ImportAssetOptions.ForceSynchronousImport);
            var impRef = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtRefPath);
            impRef.SourceTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texRefPath);
            impRef.BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            impRef.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            impRef.StreamCompression = VividVirtualTextureStreamCompression.None;
            EditorUtility.SetDirty(impRef);
            impRef.SaveAndReimport();

            string vtBrokenPath = $"{TempFolder}/UnreferencedBroken.vividvt";
            File.WriteAllText(vtBrokenPath, VividVirtualTextureAssetImporter.Version3Marker);
            AssetDatabase.ImportAsset(vtBrokenPath, ImportAssetOptions.ForceSynchronousImport);
            var impBroken = (VividVirtualTextureAssetImporter)AssetImporter.GetAtPath(vtBrokenPath);
            impBroken.SourceTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(texBrokenPath);
            impBroken.BuildProfile = VividVirtualTextureBuildProfile.GPUDrivenSurface;
            impBroken.StorageProfile = VividVirtualTextureStorageProfile.DesktopBCn;
            impBroken.StreamCompression = VividVirtualTextureStreamCompression.None;
            EditorUtility.SetDirty(impBroken);
            impBroken.SaveAndReimport();

            var vtRef = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtRefPath);
            var vtBroken = AssetDatabase.LoadAssetAtPath<VividVirtualTextureAsset>(vtBrokenPath);
            Assert.That(vtRef.BuiltData.StreamDataPath, Is.Not.EqualTo(vtBroken.BuiltData.StreamDataPath));

            // Delete the unreferenced VT's stream binary to simulate a broken orphan asset.
            string brokenAbsStream = VividVirtualTextureDdcCache.ResolveAbsolutePath(vtBroken.BuiltData.StreamDataPath);
            if (File.Exists(brokenAbsStream))
                File.Delete(brokenAbsStream);

            // Create a MaterialProxy referencing ONLY the reachable VT.
            string proxyPath = $"{TempFolder}/RootProxy.asset";
            var proxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            proxy.StreamedVirtualTexture = vtRef;
            AssetDatabase.CreateAsset(proxy, proxyPath);
            AssetDatabase.SaveAssets();

            var packaged = new List<(string src, string dst)>();
            int count = VividVirtualTextureBuildPlayerProcessor.PrepareStreamsForRoots(
                new[] { proxyPath },
                (src, dst) => packaged.Add((src, dst)));

            Assert.That(count, Is.EqualTo(1));
            Assert.That(packaged.Count, Is.EqualTo(1));
            Assert.That(
                packaged[0].src,
                Is.EqualTo(VividVirtualTextureDdcCache.ResolveAbsolutePath(vtRef.BuiltData.StreamDataPath)));

            // If the broken VT IS reachable, PrepareStreamsForRoots must fail the build.
            Assert.Throws<BuildFailedException>(() =>
                VividVirtualTextureBuildPlayerProcessor.PrepareStreamsForRoots(
                    new[] { vtBrokenPath },
                    (_, _) => { }));
        }

        [Test]
        public void OrphanAuditUtility_DetectsAndCleansUnreferencedGeneratedAssetsAndLegacyStreams()
        {
            Directory.CreateDirectory(TempFolder);
            string genRoot = $"{TempFolder}/GPUDrivenGenerated";
            string meshletDir = $"{genRoot}/MeshletAsset";
            string proxyDir = $"{genRoot}/MaterialProxy";
            string legacyBinDir = $"{genRoot}/SVT/Bin";
            Directory.CreateDirectory(meshletDir);
            Directory.CreateDirectory(proxyDir);
            Directory.CreateDirectory(legacyBinDir);

            string keepMeshletPath = $"{meshletDir}/Keep.vmeshletcollection";
            string orphanMeshletPath = $"{meshletDir}/Orphan.vmeshletcollection";
            File.WriteAllText(keepMeshletPath, string.Empty);
            File.WriteAllText(orphanMeshletPath, string.Empty);

            string legacyStreamPath = $"{legacyBinDir}/Old.vividvt.stream";
            File.WriteAllBytes(legacyStreamPath, new byte[64]);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

            string orphanProxyPath = $"{proxyDir}/Orphan_GPUDriven.asset";
            var orphanProxy = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            AssetDatabase.CreateAsset(orphanProxy, orphanProxyPath);
            AssetDatabase.SaveAssets();

            GPUDrivenOrphanAuditReport report = GPUDrivenOrphanAssetAuditUtility.Audit(
                new[] { keepMeshletPath },
                TempFolder);

            Assert.That(report.OrphanMeshletCollections, Does.Contain(orphanMeshletPath));
            Assert.That(report.OrphanMeshletCollections, Does.Not.Contain(keepMeshletPath));
            Assert.That(report.OrphanMaterialProxies, Does.Contain(orphanProxyPath));
            Assert.That(report.LegacyAssetStreamFiles, Does.Contain(legacyStreamPath));
            Assert.That(report.ReclaimableBytes, Is.GreaterThanOrEqualTo(64L));

            GPUDrivenOrphanCleanupResult cleanup = GPUDrivenOrphanAssetAuditUtility.Clean(report);
            Assert.That(cleanup.FailedCount, Is.EqualTo(0));
            Assert.That(File.Exists(keepMeshletPath), Is.True);
            Assert.That(File.Exists(orphanMeshletPath), Is.False);
            Assert.That(File.Exists(orphanProxyPath), Is.False);
            Assert.That(File.Exists(legacyStreamPath), Is.False);
            Assert.That(Directory.Exists(legacyBinDir), Is.False);
        }

        [Test]
        public void PerLayerVirtualTextureBuilder_TwoMaterialsSharingTexture_CreateSingleDeduplicatedSvtAsset()
        {
            Directory.CreateDirectory(TempFolder);
            Shader shader = Shader.Find("VividRP/Material/StandardLitSlab");
            Assert.That(shader, Is.Not.Null);

            string baseAPath = $"{TempFolder}/BaseA.png";
            string baseBPath = $"{TempFolder}/BaseB.png";
            string normalPath = $"{TempFolder}/SharedNormal.png";

            Texture2D texA = CreateSourceTexture(128, 128, readable: true);
            texA.SetPixel(0, 0, Color.red);
            texA.Apply();
            File.WriteAllBytes(baseAPath, texA.EncodeToPNG());
            Object.DestroyImmediate(texA);

            Texture2D texB = CreateSourceTexture(128, 128, readable: true);
            texB.SetPixel(0, 0, Color.blue);
            texB.Apply();
            File.WriteAllBytes(baseBPath, texB.EncodeToPNG());
            Object.DestroyImmediate(texB);

            Texture2D texN = CreateSourceTexture(128, 128, readable: true);
            texN.SetPixel(0, 0, new Color(0.5f, 0.5f, 1.0f, 1.0f));
            texN.Apply();
            File.WriteAllBytes(normalPath, texN.EncodeToPNG());
            Object.DestroyImmediate(texN);

            AssetDatabase.ImportAsset(baseAPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(baseBPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(normalPath, ImportAssetOptions.ForceSynchronousImport);

            var importedBaseA = AssetDatabase.LoadAssetAtPath<Texture2D>(baseAPath);
            var importedBaseB = AssetDatabase.LoadAssetAtPath<Texture2D>(baseBPath);
            var importedNormal = AssetDatabase.LoadAssetAtPath<Texture2D>(normalPath);

            var matA = new Material(shader);
            matA.SetTexture("_BaseMap", importedBaseA);
            matA.SetTexture("_BumpMap", importedNormal);
            AssetDatabase.CreateAsset(matA, $"{TempFolder}/MatA.mat");

            var matB = new Material(shader);
            matB.SetTexture("_BaseMap", importedBaseB);
            matB.SetTexture("_BumpMap", importedNormal);
            AssetDatabase.CreateAsset(matB, $"{TempFolder}/MatB.mat");

            var proxyA = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            proxyA.SyncFromSourceMaterial(matA, GPUDrivenMaterialProxyTextureMode.VirtualTexture);
            AssetDatabase.CreateAsset(proxyA, $"{TempFolder}/MatA_GPUDriven.asset");

            var proxyB = ScriptableObject.CreateInstance<GPUDrivenMaterialProxy>();
            proxyB.SyncFromSourceMaterial(matB, GPUDrivenMaterialProxyTextureMode.VirtualTexture);
            AssetDatabase.CreateAsset(proxyB, $"{TempFolder}/MatB_GPUDriven.asset");
            AssetDatabase.SaveAssets();

            Assert.That(
                GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshStreamedVirtualTexture(
                    proxyA,
                    out _,
                    out _,
                    out string errA),
                Is.True,
                errA);
            Assert.That(
                GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshStreamedVirtualTexture(
                    proxyB,
                    out _,
                    out _,
                    out string errB),
                Is.True,
                errB);

            Assert.That(proxyA.StreamedVirtualTexture, Is.Null);
            Assert.That(proxyB.StreamedVirtualTexture, Is.Null);
            Assert.That(proxyA.BaseVirtualTexture, Is.Not.Null);
            Assert.That(proxyB.BaseVirtualTexture, Is.Not.Null);
            Assert.That(proxyA.BaseVirtualTexture, Is.Not.SameAs(proxyB.BaseVirtualTexture));
            Assert.That(proxyA.NormalVirtualTexture, Is.Not.Null);
            Assert.That(proxyA.NormalVirtualTexture, Is.SameAs(proxyB.NormalVirtualTexture));
            Assert.That(proxyA.NormalVirtualTexture.BuildProfile, Is.EqualTo(VividVirtualTextureBuildProfile.SingleTextureLayer));
            Assert.That(proxyA.NormalVirtualTexture.BuiltData.LayerCount, Is.EqualTo(1));
            Assert.That(proxyA.NormalVirtualTexture.BuiltData.StreamDataPath, Does.StartWith(VividVirtualTextureDdcCache.LocalCacheRelativeFolder + "/"));
        }

        private static Texture2D CreateSourceTexture(int width, int height, bool readable)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: true);
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = new Color32((byte)(16 + x * 40), (byte)(32 + y * 40), (byte)(x + y), 255);
            }

            texture.SetPixels32(pixels, 0);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: !readable);
            return texture;
        }

        private static Texture2D CreateOffsetSourceTexture(int width, int height, bool readable, byte offset)
        {
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: true);
            var pixels = new Color32[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    pixels[y * width + x] = new Color32(
                        (byte)(offset + x * 16),
                        (byte)(offset + y * 16),
                        (byte)(offset + x + y),
                        255);
                }
            }

            texture.SetPixels32(pixels, 0);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: !readable);
            return texture;
        }

        private string CreateTempStreamDataPath()
        {
            string path = Path.Combine(Path.GetTempPath(), $"VividVT_{Guid.NewGuid():N}.stream");
            m_TempFiles.Add(path);
            return path;
        }

        private static VirtualTextureSpaceDesc CreateGPUDrivenSpaceDesc()
        {
            var layers = new[]
            {
                new VTLayerDesc(
                    VTLayerSemantic.BaseColor,
                    GraphicsFormat.R8G8B8A8_SRGB,
                    true,
                    new Color32(255, 255, 255, 255)),
                new VTLayerDesc(
                    VTLayerSemantic.Normal,
                    GraphicsFormat.R8G8B8A8_UNorm,
                    false,
                    new Color32(128, 128, 255, 128)),
                new VTLayerDesc(
                    VTLayerSemantic.Mask,
                    GraphicsFormat.R8G8B8A8_UNorm,
                    false,
                    new Color32(255, 255, 255, 255)),
            };
            return new VirtualTextureSpaceDesc(
                "GPUDrivenStreamedTest",
                8,
                8,
                4,
                new VTStackDesc(
                    128,
                    4,
                    cachePageCount: 8,
                    layers,
                    maxUploadsPerFrame: 4,
                    feedbackCapacity: 64));
        }

        private static byte[] ToRGBA32Bytes(Color32[] pixels)
        {
            var bytes = new byte[pixels.Length * 4];
            for (int pixelIndex = 0; pixelIndex < pixels.Length; pixelIndex++)
            {
                int byteIndex = pixelIndex * 4;
                Color32 pixel = pixels[pixelIndex];
                bytes[byteIndex] = pixel.r;
                bytes[byteIndex + 1] = pixel.g;
                bytes[byteIndex + 2] = pixel.b;
                bytes[byteIndex + 3] = pixel.a;
            }

            return bytes;
        }
    }
}
