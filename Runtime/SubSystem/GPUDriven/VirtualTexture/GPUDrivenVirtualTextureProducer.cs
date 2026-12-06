using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven.VirtualTexture
{
    internal sealed class GPUDrivenVirtualTextureProducer :
        IVTPageProducer,
        IVTPrioritizedPageProducer,
        IVTPostPromotionRequestProducer,
        IVTPageRequestRetirement,
        IDisposable
    {
        internal const int BaseColorLayerIndex = 0;
        internal const int NormalLayerIndex = 1;
        internal const int MaskLayerIndex = 2;
        internal const int ScalarMaskLayerIndex = 3;
        internal const int HeightLayerIndex = 3;
        internal const int LayerCount = 4;

        private const int ThreadGroupSize = 8;
        private const int InitialEntryCapacity = 16;

        private static readonly int s_BaseColorTextureId = Shader.PropertyToID("_BaseColorTexture");
        private static readonly int s_NormalTextureId = Shader.PropertyToID("_NormalTexture");
        private static readonly int s_MaskTextureId = Shader.PropertyToID("_MaskTexture");
        private static readonly int s_OutputPagesId = Shader.PropertyToID("_OutputPages");
        private static readonly int s_PageCoordId = Shader.PropertyToID("_VTPageCoord");
        private static readonly int s_EntryPageRegionId = Shader.PropertyToID("_VTEntryPageRegion");
        private static readonly int s_PageLayoutId = Shader.PropertyToID("_VTPageLayout");
        private static readonly int s_SourceMipOffsetsId = Shader.PropertyToID("_VTSourceMipOffsets");
        private static readonly int s_BaseColorFallbackId = Shader.PropertyToID("_VTBaseColorFallback");
        private static readonly int s_NormalFallbackId = Shader.PropertyToID("_VTNormalFallback");
        private static readonly int s_MaskFallbackId = Shader.PropertyToID("_VTMaskFallback");
        private static readonly int s_HeightFallbackId = Shader.PropertyToID("_VTHeightFallback");

        private readonly struct SharedProducerKey : IEquatable<SharedProducerKey>
        {
            internal SharedProducerKey(VividVirtualTextureAsset asset)
            {
                AssetId = asset != null ? asset.GetEntityId() : EntityId.None;
                ContentVersion = asset != null ? asset.ContentVersion : 0u;
            }

            private EntityId AssetId { get; }

            private uint ContentVersion { get; }

            public bool Equals(SharedProducerKey other)
            {
                return AssetId == other.AssetId && ContentVersion == other.ContentVersion;
            }

            public override bool Equals(object obj)
            {
                return obj is SharedProducerKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(AssetId, ContentVersion);
            }
        }

        private sealed class SharedProducerSlot
        {
            internal readonly int SlotId;
            internal readonly SharedProducerKey Key;
            internal readonly VividVirtualTextureAsset Asset;
            internal readonly VirtualTextureSpaceDesc LocalDesc;
            internal readonly VividVirtualTextureAssetProducer Producer;
            internal int EntryRefCount;
            internal bool RetireBegun;

            internal SharedProducerSlot(
                int slotId,
                SharedProducerKey key,
                VividVirtualTextureAsset asset,
                in VirtualTextureSpaceDesc localDesc,
                VividVirtualTextureAssetProducer producer)
            {
                SlotId = slotId;
                Key = key;
                Asset = asset;
                LocalDesc = localDesc;
                Producer = producer;
                EntryRefCount = 1;
            }
        }

        private readonly struct EntryLayerRequestKey : IEquatable<EntryLayerRequestKey>
        {
            internal EntryLayerRequestKey(int entryId, int layerIndex, in VirtualTexturePageCoord localCoord)
            {
                EntryId = entryId;
                LayerIndex = layerIndex;
                LocalCoord = localCoord;
            }

            internal int EntryId { get; }

            internal int LayerIndex { get; }

            internal VirtualTexturePageCoord LocalCoord { get; }

            public bool Equals(EntryLayerRequestKey other)
            {
                return EntryId == other.EntryId
                       && LayerIndex == other.LayerIndex
                       && LocalCoord.Equals(other.LocalCoord);
            }

            public override bool Equals(object obj)
            {
                return obj is EntryLayerRequestKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(EntryId, LayerIndex, LocalCoord);
            }
        }

        private readonly struct SlotCoordKey : IEquatable<SlotCoordKey>
        {
            internal SlotCoordKey(int slotId, in VirtualTexturePageCoord localCoord)
            {
                SlotId = slotId;
                LocalCoord = localCoord;
            }

            private int SlotId { get; }

            private VirtualTexturePageCoord LocalCoord { get; }

            public bool Equals(SlotCoordKey other)
            {
                return SlotId == other.SlotId && LocalCoord.Equals(other.LocalCoord);
            }

            public override bool Equals(object obj)
            {
                return obj is SlotCoordKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(SlotId, LocalCoord);
            }
        }

        private sealed class CompositeEncodedPageFinalizer : IVTEncodedPageFinalizer
        {
            internal CompositeEncodedPageFinalizer NextFree;
            private GPUDrivenVirtualTextureProducer m_Owner;
            private IVTEncodedPageFinalizer m_Layer0;
            private IVTEncodedPageFinalizer m_Layer1;
            private IVTEncodedPageFinalizer m_Layer2;
            private IVTEncodedPageFinalizer m_Layer3;
            private VTConstantEncodedPageFinalizer m_Fallback;

            internal void Initialize(
                GPUDrivenVirtualTextureProducer owner,
                IVTEncodedPageFinalizer layer0,
                IVTEncodedPageFinalizer layer1,
                IVTEncodedPageFinalizer layer2,
                IVTEncodedPageFinalizer layer3,
                VTConstantEncodedPageFinalizer fallback)
            {
                m_Owner = owner;
                m_Layer0 = layer0;
                m_Layer1 = layer1;
                m_Layer2 = layer2;
                m_Layer3 = layer3;
                m_Fallback = fallback;
            }

            public int LayerCount => GPUDrivenVirtualTextureProducer.LayerCount;

            public void FinalizeEncodedUploadLayer(Texture2DArray stagingTexture, int slice, int layerIndex)
            {
                if (stagingTexture == null)
                    throw new ArgumentNullException(nameof(stagingTexture));

                NativeArray<byte> destination = stagingTexture.GetPixelData<byte>(0, slice);
                CopyEncodedUploadLayer(destination, 0, layerIndex);
            }

            public void CopyEncodedUploadLayer(NativeArray<byte> destination, int destinationByteOffset, int layerIndex)
            {
                IVTEncodedPageFinalizer layerFinalizer = layerIndex switch
                {
                    BaseColorLayerIndex => m_Layer0,
                    NormalLayerIndex => m_Layer1,
                    MaskLayerIndex => m_Layer2,
                    ScalarMaskLayerIndex => m_Layer3,
                    _ => throw new ArgumentOutOfRangeException(nameof(layerIndex)),
                };

                if (layerFinalizer != null)
                {
                    layerFinalizer.CopyEncodedUploadLayer(destination, destinationByteOffset, 0);
                }
                else
                {
                    m_Fallback.CopyEncodedUploadLayer(destination, destinationByteOffset, layerIndex);
                }
            }

            public void Dispose()
            {
                m_Layer0?.Dispose();
                m_Layer1?.Dispose();
                m_Layer2?.Dispose();
                m_Layer3?.Dispose();
                m_Layer0 = null;
                m_Layer1 = null;
                m_Layer2 = null;
                m_Layer3 = null;
                m_Fallback = null;
                GPUDrivenVirtualTextureProducer owner = m_Owner;
                m_Owner = null;
                owner?.ReturnCompositeFinalizer(this);
            }
        }

        private readonly struct AtlasEntry
        {
            internal AtlasEntry(
                int entryId,
                RectInt pageRegion,
                int maxMip,
                Texture2D baseColor,
                Texture2D normal,
                Texture2D mask,
                int pageSize,
                bool repeat)
            {
                EntryId = entryId;
                PageRegion = pageRegion;
                MaxMip = maxMip;
                Repeat = repeat;
                BaseColor = baseColor;
                Normal = normal;
                Mask = mask;
                BaseColorMipOffset = ComputeSourceMipOffset(baseColor, pageRegion.width, pageRegion.height, pageSize);
                NormalMipOffset = ComputeSourceMipOffset(normal, pageRegion.width, pageRegion.height, pageSize);
                MaskMipOffset = ComputeSourceMipOffset(mask, pageRegion.width, pageRegion.height, pageSize);
                ScalarMaskMipOffset = 0;
                PresenceMask = (baseColor != null ? 1 : 0)
                               | (normal != null ? 2 : 0)
                               | (mask != null ? 4 : 0);
                LocalDesc = default;
                StreamedProducer = null;
                RuntimeLevel = null;
                LayerSlot0 = null;
                LayerSlot1 = null;
                LayerSlot2 = null;
                LayerSlot3 = null;
            }

            internal AtlasEntry(
                int entryId,
                RectInt pageRegion,
                VividVirtualTextureAsset asset,
                in VirtualTextureSpaceDesc localDesc)
            {
                EntryId = entryId;
                PageRegion = pageRegion;
                MaxMip = asset.MipCount - 1;
                Repeat = true;
                BaseColor = null;
                Normal = null;
                Mask = null;
                BaseColorMipOffset = 0;
                NormalMipOffset = 0;
                MaskMipOffset = 0;
                ScalarMaskMipOffset = 0;
                PresenceMask = asset.ContentLayerMask;
                LocalDesc = localDesc;
                StreamedProducer = new VividVirtualTextureAssetProducer(asset);
                RuntimeLevel = null;
                LayerSlot0 = null;
                LayerSlot1 = null;
                LayerSlot2 = null;
                LayerSlot3 = null;
            }

            internal AtlasEntry(
                int entryId,
                RectInt pageRegion,
                int maxMip,
                SharedProducerSlot layerSlot0,
                int layer0MipOffset,
                SharedProducerSlot layerSlot1,
                int layer1MipOffset,
                SharedProducerSlot layerSlot2,
                int layer2MipOffset,
                SharedProducerSlot layerSlot3,
                int layer3MipOffset)
            {
                EntryId = entryId;
                PageRegion = pageRegion;
                MaxMip = maxMip;
                Repeat = true;
                BaseColor = null;
                Normal = null;
                Mask = null;
                BaseColorMipOffset = layer0MipOffset;
                NormalMipOffset = layer1MipOffset;
                MaskMipOffset = layer2MipOffset;
                ScalarMaskMipOffset = layer3MipOffset;
                PresenceMask = (layerSlot0 != null ? 1 : 0)
                               | (layerSlot1 != null ? 2 : 0)
                               | (layerSlot2 != null || layerSlot3 != null ? 4 : 0);
                LocalDesc = default;
                StreamedProducer = null;
                RuntimeLevel = null;
                LayerSlot0 = layerSlot0;
                LayerSlot1 = layerSlot1;
                LayerSlot2 = layerSlot2;
                LayerSlot3 = layerSlot3;
            }

            internal AtlasEntry(
                int entryId,
                RectInt pageRegion,
                TerrainRuntimeVirtualTextureClipmap.Level runtimeLevel)
            {
                EntryId = entryId;
                PageRegion = pageRegion;
                MaxMip = 0;
                Repeat = false;
                BaseColor = null;
                Normal = null;
                Mask = null;
                BaseColorMipOffset = 0;
                NormalMipOffset = 0;
                MaskMipOffset = 0;
                ScalarMaskMipOffset = 0;
                PresenceMask = 0;
                LocalDesc = default;
                StreamedProducer = null;
                RuntimeLevel = runtimeLevel;
                LayerSlot0 = null;
                LayerSlot1 = null;
                LayerSlot2 = null;
                LayerSlot3 = null;
            }

            internal int EntryId { get; }

            internal RectInt PageRegion { get; }

            internal int MaxMip { get; }

            internal bool Repeat { get; }

            internal Texture2D BaseColor { get; }

            internal Texture2D Normal { get; }

            internal Texture2D Mask { get; }

            internal int BaseColorMipOffset { get; }

            internal int NormalMipOffset { get; }

            internal int MaskMipOffset { get; }

            internal int ScalarMaskMipOffset { get; }

            internal int PresenceMask { get; }

            internal bool IsStackedStreamed =>
                LayerSlot0 != null || LayerSlot1 != null || LayerSlot2 != null || LayerSlot3 != null;

            internal bool IsStreamed => StreamedProducer != null || IsStackedStreamed;

            internal bool IsRuntime => RuntimeLevel != null;

            internal VirtualTextureSpaceDesc LocalDesc { get; }

            internal VividVirtualTextureAssetProducer StreamedProducer { get; }

            internal TerrainRuntimeVirtualTextureClipmap.Level RuntimeLevel { get; }

            internal SharedProducerSlot LayerSlot0 { get; }

            internal SharedProducerSlot LayerSlot1 { get; }

            internal SharedProducerSlot LayerSlot2 { get; }

            internal SharedProducerSlot LayerSlot3 { get; }

            internal SharedProducerSlot GetLayerSlot(int layerIndex)
            {
                return layerIndex switch
                {
                    BaseColorLayerIndex => LayerSlot0,
                    NormalLayerIndex => LayerSlot1,
                    MaskLayerIndex => LayerSlot2,
                    ScalarMaskLayerIndex => LayerSlot3,
                    _ => null,
                };
            }

            internal int GetLayerMipOffset(int layerIndex)
            {
                return layerIndex switch
                {
                    BaseColorLayerIndex => BaseColorMipOffset,
                    NormalLayerIndex => NormalMipOffset,
                    MaskLayerIndex => MaskMipOffset,
                    ScalarMaskLayerIndex => ScalarMaskMipOffset,
                    _ => 0,
                };
            }

            internal bool HasPermanentFailure
            {
                get
                {
                    if (StreamedProducer != null && StreamedProducer.HasPermanentFailure)
                        return true;
                    return (LayerSlot0 != null && LayerSlot0.Producer.HasPermanentFailure)
                           || (LayerSlot1 != null && LayerSlot1.Producer.HasPermanentFailure)
                           || (LayerSlot2 != null && LayerSlot2.Producer.HasPermanentFailure)
                           || (LayerSlot3 != null && LayerSlot3.Producer.HasPermanentFailure);
                }
            }

            public void Dispose()
            {
                StreamedProducer?.Dispose();
            }
        }

        private sealed class Finalizer : IVTGpuPageFinalizer
        {
            private readonly GPUDrivenVirtualTextureProducer m_Producer;
            private readonly AtlasEntry m_Entry;
            private readonly VirtualTextureSpaceDesc m_Desc;
            private readonly VTRequest m_Request;

            internal Finalizer(
                GPUDrivenVirtualTextureProducer producer,
                AtlasEntry entry,
                in VirtualTextureSpaceDesc desc,
                in VTRequest request)
            {
                m_Producer = producer;
                m_Entry = entry;
                m_Desc = desc;
                m_Request = request;
            }

            public int LayerCount => GPUDrivenVirtualTextureProducer.LayerCount;

            public void RecordGpuUpload(CommandBuffer cmd, RenderTexture stagingTexture, int baseSlice)
            {
                if (m_Entry.IsRuntime)
                {
                    m_Entry.RuntimeLevel.RecordPageUpload(cmd, stagingTexture, baseSlice, m_Request);
                    return;
                }

                m_Producer.RecordPageUpload(cmd, stagingTexture, baseSlice, m_Entry, m_Desc, m_Request);
            }

            public void Dispose()
            {
                if (m_Entry.IsRuntime)
                    m_Entry.RuntimeLevel.ReleasePageUploadDependencies(m_Request);
            }
        }

        private readonly List<AtlasEntry> m_Entries = new(InitialEntryCapacity);
        private readonly VirtualTextureSpaceDesc m_SpaceDesc;
        private readonly int[] m_EntryIndicesByBasePage;
        private readonly int m_BasePageWidth;
        private readonly int m_BasePageHeight;
        private readonly ComputeShader m_ComputeShader;
        private readonly int m_Kernel;
        private readonly List<int> m_ActiveRetireEntryIndices = new(InitialEntryCapacity);
        private readonly Dictionary<SharedProducerKey, SharedProducerSlot> m_SharedProducers = new(InitialEntryCapacity);
        private readonly List<SharedProducerSlot> m_SharedProducerList = new(InitialEntryCapacity);
        private readonly List<SharedProducerSlot> m_ActiveRetireSharedSlots = new(InitialEntryCapacity);
        private readonly HashSet<EntryLayerRequestKey> m_TrackedStackedRequests = new();
        private readonly HashSet<EntryLayerRequestKey> m_LiveStackedRequests = new();
        private readonly List<EntryLayerRequestKey> m_RetiredStackedRequests = new();
        private readonly Dictionary<SlotCoordKey, int> m_SharedCoordRefCounts = new();
        private VTConstantEncodedPageFinalizer m_FallbackEncodedFinalizer;
        private CompositeEncodedPageFinalizer m_FreeCompositeFinalizerHead;
        private int m_NextEntryId = 1;
        private int m_NextSharedSlotId = 1;
        private int m_RuntimeEntryCount;
        private bool m_IsDisposed;

        internal GPUDrivenVirtualTextureProducer(
            string name,
            in VirtualTextureSpaceDesc desc,
            ComputeShader computeShader)
        {
            Name = !string.IsNullOrWhiteSpace(name)
                ? name
                : throw new ArgumentException("Producer name must be non-empty.", nameof(name));
            m_ComputeShader = computeShader != null
                ? computeShader
                : throw new ArgumentNullException(nameof(computeShader));
            if (!m_ComputeShader.HasKernel("CS"))
                throw new ArgumentException("GPUDriven VT page producer compute shader is missing the 'CS' kernel.", nameof(computeShader));

            m_Kernel = m_ComputeShader.FindKernel("CS");
            m_SpaceDesc = desc;
            ProducerDesc = VTProducerDesc.FromSpaceDesc(Name, desc);
            m_BasePageWidth = desc.VirtualPageCountX;
            m_BasePageHeight = desc.VirtualPageCountY;
            m_EntryIndicesByBasePage = new int[m_BasePageWidth * m_BasePageHeight];
        }

        public string Name { get; }

        public VTProducerDesc ProducerDesc { get; }

        internal int EntryCount => m_Entries.Count;

        internal int StreamedEntryCount
        {
            get
            {
                int count = 0;
                for (int entryIndex = 0; entryIndex < m_Entries.Count; entryIndex++)
                {
                    if (m_Entries[entryIndex].IsStreamed)
                        count += 1;
                }

                return count;
            }
        }

        internal int SharedSingleLayerProducerCount => m_SharedProducerList.Count;

        internal int PendingStreamTaskCount
        {
            get
            {
                int count = 0;
                for (int entryIndex = 0; entryIndex < m_Entries.Count; entryIndex++)
                {
                    VividVirtualTextureAssetProducer producer = m_Entries[entryIndex].StreamedProducer;
                    if (producer != null)
                        count += producer.PendingStreamTaskCountForTesting;
                }

                for (int slotIndex = 0; slotIndex < m_SharedProducerList.Count; slotIndex++)
                {
                    count += m_SharedProducerList[slotIndex].Producer.PendingStreamTaskCountForTesting;
                }

                return count;
            }
        }

        internal bool HasPermanentStreamFailure(RectInt pageRegion)
        {
            if (pageRegion.width <= 0
                || pageRegion.xMin < 0
                || pageRegion.yMin < 0
                || pageRegion.xMax > m_BasePageWidth
                || pageRegion.yMax > m_BasePageHeight)
            {
                return false;
            }

            int encodedEntryIndex = m_EntryIndicesByBasePage[pageRegion.yMin * m_BasePageWidth + pageRegion.xMin];
            return encodedEntryIndex > 0
                   && m_Entries[encodedEntryIndex - 1].PageRegion.Equals(pageRegion)
                   && m_Entries[encodedEntryIndex - 1].HasPermanentFailure;
        }

        internal void RegisterEntry(
            RectInt pageRegion,
            int maxMip,
            Texture2D baseColor,
            Texture2D normal,
            Texture2D mask,
            int pageSize,
            bool repeat)
        {
            ValidatePageRegion(pageRegion, maxMip);
            ValidateAndReservePageRegion(pageRegion);

            var entry = new AtlasEntry(
                m_NextEntryId++,
                pageRegion,
                maxMip,
                baseColor,
                normal,
                mask,
                pageSize,
                repeat);
            StoreEntry(entry);
        }

        internal void RegisterStreamedEntry(RectInt pageRegion, VividVirtualTextureAsset asset)
        {
            if (asset == null)
                throw new ArgumentNullException(nameof(asset));
            if (asset.VirtualPageCountX != pageRegion.width || asset.VirtualPageCountY != pageRegion.height)
                throw new ArgumentException("The streamed VT asset dimensions must match its atlas page region.", nameof(asset));

            int maxMip = asset.MipCount - 1;
            ValidatePageRegion(pageRegion, maxMip);

            ValidateAndReservePageRegion(pageRegion);
            VirtualTextureSpaceDesc localDesc = asset.CreateSpaceDesc(
                $"{Name}.{asset.name}",
                cachePageCount: 2,
                maxUploadsPerFrame: 1,
                feedbackCapacity: 16);
            var entry = new AtlasEntry(m_NextEntryId++, pageRegion, asset, localDesc);
            entry.StreamedProducer.PrepareUploads(m_SpaceDesc);
            StoreEntry(entry);
        }

        internal void RegisterStackedStreamedEntry(
            RectInt pageRegion,
            int maxMip,
            VividVirtualTextureAsset baseColorAsset,
            int baseColorMipOffset,
            VividVirtualTextureAsset normalAsset,
            int normalMipOffset,
            VividVirtualTextureAsset maskAsset,
            int maskMipOffset,
            bool maskIsScalar)
        {
            if (baseColorAsset == null && normalAsset == null && maskAsset == null)
                throw new ArgumentException("At least one single-layer streamed VT asset is required.");

            ValidatePageRegion(pageRegion, maxMip);
            ValidateStackedLayerAsset(baseColorAsset, pageRegion, maxMip, baseColorMipOffset);
            ValidateStackedLayerAsset(normalAsset, pageRegion, maxMip, normalMipOffset);
            ValidateStackedLayerAsset(maskAsset, pageRegion, maxMip, maskMipOffset);
            ValidateAndReservePageRegion(pageRegion);

            m_FallbackEncodedFinalizer ??= new VTConstantEncodedPageFinalizer(m_SpaceDesc.StackDesc);

            SharedProducerSlot slot0 = null;
            SharedProducerSlot slot1 = null;
            SharedProducerSlot slot2 = null;
            SharedProducerSlot slot3 = null;
            try
            {
                slot0 = AcquireSharedProducerSlot(baseColorAsset);
                slot1 = AcquireSharedProducerSlot(normalAsset);
                if (maskAsset != null)
                {
                    if (maskIsScalar)
                        slot3 = AcquireSharedProducerSlot(maskAsset);
                    else
                        slot2 = AcquireSharedProducerSlot(maskAsset);
                }

                var entry = new AtlasEntry(
                    m_NextEntryId++,
                    pageRegion,
                    maxMip,
                    slot0,
                    baseColorMipOffset,
                    slot1,
                    normalMipOffset,
                    slot2,
                    maskIsScalar ? 0 : maskMipOffset,
                    slot3,
                    maskIsScalar ? maskMipOffset : 0);
                StoreEntry(entry);
            }
            catch
            {
                ReleaseSharedProducerSlot(slot0);
                ReleaseSharedProducerSlot(slot1);
                ReleaseSharedProducerSlot(slot2);
                ReleaseSharedProducerSlot(slot3);
                throw;
            }
        }

        internal void RegisterRuntimeEntry(
            RectInt pageRegion,
            TerrainRuntimeVirtualTextureClipmap.Level runtimeLevel)
        {
            if (runtimeLevel == null)
                throw new ArgumentNullException(nameof(runtimeLevel));
            if (pageRegion.width != TerrainRuntimeVirtualTextureClipmap.WindowPageCount
                || pageRegion.height != TerrainRuntimeVirtualTextureClipmap.WindowPageCount)
            {
                throw new ArgumentException("Terrain RVT levels require an 8x8 page region.", nameof(pageRegion));
            }

            ValidateAndReservePageRegion(pageRegion);
            StoreEntry(new AtlasEntry(m_NextEntryId++, pageRegion, runtimeLevel));
            m_RuntimeEntryCount += 1;
        }

        public bool RequiresPostPromotionRequest(in VirtualTexturePageCoord coord)
        {
            return m_RuntimeEntryCount > 0
                   && TryFindEntry(coord, out AtlasEntry entry, out _)
                   && entry.IsRuntime;
        }

        internal bool UnregisterEntry(RectInt pageRegion)
        {
            if (pageRegion.width <= 0
                || pageRegion.xMin < 0
                || pageRegion.yMin < 0
                || pageRegion.xMax > m_BasePageWidth
                || pageRegion.yMax > m_BasePageHeight)
            {
                return false;
            }

            int encodedEntryIndex = m_EntryIndicesByBasePage[pageRegion.yMin * m_BasePageWidth + pageRegion.xMin];
            if (encodedEntryIndex <= 0)
                return false;

            int entryIndex = encodedEntryIndex - 1;
            AtlasEntry entry = m_Entries[entryIndex];
            if (!entry.PageRegion.Equals(pageRegion))
                return false;

            for (int pageY = pageRegion.yMin; pageY < pageRegion.yMax; pageY++)
            {
                int rowOffset = pageY * m_BasePageWidth;
                for (int pageX = pageRegion.xMin; pageX < pageRegion.xMax; pageX++)
                {
                    if (m_EntryIndicesByBasePage[rowOffset + pageX] == encodedEntryIndex)
                        m_EntryIndicesByBasePage[rowOffset + pageX] = 0;
                }
            }

            int lastEntryIndex = m_Entries.Count - 1;
            if (entryIndex != lastEntryIndex)
            {
                AtlasEntry movedEntry = m_Entries[lastEntryIndex];
                m_Entries[entryIndex] = movedEntry;
                int movedEncodedEntryIndex = entryIndex + 1;
                RectInt movedPageRegion = movedEntry.PageRegion;
                for (int pageY = movedPageRegion.yMin; pageY < movedPageRegion.yMax; pageY++)
                {
                    int rowOffset = pageY * m_BasePageWidth;
                    for (int pageX = movedPageRegion.xMin; pageX < movedPageRegion.xMax; pageX++)
                        m_EntryIndicesByBasePage[rowOffset + pageX] = movedEncodedEntryIndex;
                }
            }

            m_Entries.RemoveAt(lastEntryIndex);
            if (entry.IsRuntime)
                m_RuntimeEntryCount = Mathf.Max(0, m_RuntimeEntryCount - 1);
            if (entry.IsStackedStreamed)
            {
                ReleaseStackedEntryResources(in entry);
            }
            entry.Dispose();
            return true;
        }

        public VTPageRequestStatus RequestPageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            VTRequestPriorityKey priorityKey = VTRequestPriorityKey.FromRequest(
                request,
                locked: false,
                producerPriority: ProducerDesc.ProducerPriority);
            return RequestPageData(desc, request, priorityKey);
        }

        public VTPageRequestStatus RequestPageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request,
            in VTRequestPriorityKey priorityKey)
        {
            if (!VirtualTextureSpaceUtility.IsCoordValid(desc, request.PageCoord))
                return VTPageRequestStatus.Invalid;

            if (!TryFindEntry(request.PageCoord, out AtlasEntry entry, out _))
                return VTPageRequestStatus.Invalid;

            if (entry.IsRuntime)
            {
                entry.RuntimeLevel.RecordFeedback(request.PageCoord, priorityKey);
                return entry.RuntimeLevel.GetPageUploadStatus(request.SpaceId, request);
            }

            if (!entry.IsStreamed)
                return VTPageRequestStatus.Available;

            if (entry.IsStackedStreamed)
                return RequestStackedPageData(in entry, request, priorityKey);

            VTRequest localRequest = TranslateRequest(entry, request);
            VTRequestPriorityKey localPriorityKey = VTRequestPriorityKey.FromRequest(
                localRequest,
                priorityKey.Locked,
                entry.StreamedProducer.ProducerDesc.ProducerPriority);
            localPriorityKey = VTRequestPriorityUtility.SelectHigher(
                priorityKey,
                localPriorityKey);
            return entry.StreamedProducer.RequestPageData(
                entry.LocalDesc,
                localRequest,
                localPriorityKey);
        }

        public IVTPageUploadFinalizer ProducePageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            if (!VirtualTextureSpaceUtility.IsCoordValid(desc, request.PageCoord))
                return null;

            if (!TryFindEntry(request.PageCoord, out AtlasEntry entry, out _))
                return null;

            if (!entry.IsStreamed)
                return new Finalizer(this, entry, desc, request);

            if (entry.IsStackedStreamed)
                return ProduceStackedPageData(in entry, request);

            VTRequest localRequest = TranslateRequest(entry, request);
            return entry.StreamedProducer.ProducePageData(entry.LocalDesc, localRequest);
        }

        public void GatherTasks(List<IVTPageProducerTask> tasks)
        {
            for (int entryIndex = 0; entryIndex < m_Entries.Count; entryIndex++)
            {
                VividVirtualTextureAssetProducer streamedProducer = m_Entries[entryIndex].StreamedProducer;
                if (streamedProducer != null && streamedProducer.HasActiveRequests)
                    streamedProducer.GatherTasks(tasks);
            }

            for (int slotIndex = 0; slotIndex < m_SharedProducerList.Count; slotIndex++)
            {
                VividVirtualTextureAssetProducer sharedProducer = m_SharedProducerList[slotIndex].Producer;
                if (sharedProducer.HasActiveRequests)
                    sharedProducer.GatherTasks(tasks);
            }
        }

        public void CancelRequest(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            if (!TryFindEntry(request.PageCoord, out AtlasEntry entry, out _))
                return;

            if (entry.IsRuntime)
            {
                entry.RuntimeLevel.CancelPageUpload(request);
                return;
            }
            if (!entry.IsStreamed)
                return;

            if (entry.IsStackedStreamed)
            {
                CancelStackedRequest(in entry, request);
                return;
            }

            VTRequest localRequest = TranslateRequest(entry, request);
            entry.StreamedProducer.CancelRequest(entry.LocalDesc, localRequest);
        }

        public void RetireRequests(IReadOnlyList<VTRequest> liveRequests)
        {
            m_ActiveRetireEntryIndices.Clear();
            m_ActiveRetireSharedSlots.Clear();
            for (int entryIndex = 0; entryIndex < m_Entries.Count; entryIndex++)
            {
                AtlasEntry entry = m_Entries[entryIndex];
                if (entry.IsRuntime)
                {
                    entry.RuntimeLevel.RetirePageUploadDependencies(liveRequests);
                    continue;
                }
                if (entry.StreamedProducer != null && entry.StreamedProducer.HasActiveRequests)
                {
                    entry.StreamedProducer.BeginRetireRequests();
                    m_ActiveRetireEntryIndices.Add(entryIndex);
                }
            }

            for (int slotIndex = 0; slotIndex < m_SharedProducerList.Count; slotIndex++)
            {
                SharedProducerSlot slot = m_SharedProducerList[slotIndex];
                if (slot.Producer.HasActiveRequests)
                {
                    slot.Producer.BeginRetireRequests();
                    slot.RetireBegun = true;
                    m_ActiveRetireSharedSlots.Add(slot);
                }
            }

            if (m_ActiveRetireEntryIndices.Count == 0 && m_ActiveRetireSharedSlots.Count == 0)
                return;

            bool pruneStackedTracking = m_ActiveRetireSharedSlots.Count > 0 && m_TrackedStackedRequests.Count > 0;
            if (pruneStackedTracking)
                m_LiveStackedRequests.Clear();

            if (liveRequests != null)
            {
                for (int requestIndex = 0; requestIndex < liveRequests.Count; requestIndex++)
                {
                    VirtualTexturePageCoord coord = liveRequests[requestIndex].PageCoord;
                    if (!TryFindEntry(coord, out AtlasEntry entry, out _))
                        continue;

                    if (entry.StreamedProducer != null && entry.StreamedProducer.HasActiveRequests)
                    {
                        entry.StreamedProducer.MarkRequestLive(TranslateCoord(in entry, coord));
                    }
                    else if (entry.IsStackedStreamed && m_ActiveRetireSharedSlots.Count > 0)
                    {
                        for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
                        {
                            SharedProducerSlot slot = entry.GetLayerSlot(layerIndex);
                            if (slot == null || !slot.RetireBegun)
                                continue;

                            VirtualTexturePageCoord localCoord = TranslateLayerCoord(
                                in entry,
                                coord,
                                entry.GetLayerMipOffset(layerIndex));
                            slot.Producer.MarkRequestLive(localCoord);
                            if (pruneStackedTracking)
                                m_LiveStackedRequests.Add(new EntryLayerRequestKey(entry.EntryId, layerIndex, localCoord));
                        }
                    }
                }
            }

            for (int activeIndex = 0; activeIndex < m_ActiveRetireEntryIndices.Count; activeIndex++)
                m_Entries[m_ActiveRetireEntryIndices[activeIndex]].StreamedProducer.EndRetireRequests();

            for (int activeIndex = 0; activeIndex < m_ActiveRetireSharedSlots.Count; activeIndex++)
            {
                SharedProducerSlot slot = m_ActiveRetireSharedSlots[activeIndex];
                slot.Producer.EndRetireRequests();
                slot.RetireBegun = false;
            }

            if (pruneStackedTracking)
            {
                m_RetiredStackedRequests.Clear();
                foreach (EntryLayerRequestKey trackedKey in m_TrackedStackedRequests)
                {
                    if (!m_LiveStackedRequests.Contains(trackedKey))
                        m_RetiredStackedRequests.Add(trackedKey);
                }

                for (int i = 0; i < m_RetiredStackedRequests.Count; i++)
                {
                    EntryLayerRequestKey retired = m_RetiredStackedRequests[i];
                    if (m_TrackedStackedRequests.Remove(retired))
                    {
                        DecrementSharedCoordRefCountForEntry(retired.EntryId, retired.LayerIndex, retired.LocalCoord);
                    }
                }

                m_RetiredStackedRequests.Clear();
                m_LiveStackedRequests.Clear();
            }

            m_ActiveRetireEntryIndices.Clear();
            m_ActiveRetireSharedSlots.Clear();
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            for (int entryIndex = 0; entryIndex < m_Entries.Count; entryIndex++)
                m_Entries[entryIndex].Dispose();

            for (int slotIndex = 0; slotIndex < m_SharedProducerList.Count; slotIndex++)
                m_SharedProducerList[slotIndex].Producer.Dispose();

            m_Entries.Clear();
            m_SharedProducers.Clear();
            m_SharedProducerList.Clear();
            m_ActiveRetireSharedSlots.Clear();
            m_TrackedStackedRequests.Clear();
            m_LiveStackedRequests.Clear();
            m_RetiredStackedRequests.Clear();
            m_SharedCoordRefCounts.Clear();
            m_FreeCompositeFinalizerHead = null;
            m_FallbackEncodedFinalizer = null;
            Array.Clear(m_EntryIndicesByBasePage, 0, m_EntryIndicesByBasePage.Length);
            m_ActiveRetireEntryIndices.Clear();
            m_RuntimeEntryCount = 0;
            m_IsDisposed = true;
        }

        private SharedProducerSlot AcquireSharedProducerSlot(VividVirtualTextureAsset asset)
        {
            if (asset == null)
                return null;

            var key = new SharedProducerKey(asset);
            if (m_SharedProducers.TryGetValue(key, out SharedProducerSlot existing))
            {
                existing.EntryRefCount += 1;
                return existing;
            }

            VirtualTextureSpaceDesc localDesc = asset.CreateSpaceDesc(
                $"{Name}.Shared.{asset.name}",
                cachePageCount: 2,
                maxUploadsPerFrame: 1,
                feedbackCapacity: 16);
            var producer = new VividVirtualTextureAssetProducer(asset);
            producer.PrepareUploads(m_SpaceDesc);
            var slot = new SharedProducerSlot(m_NextSharedSlotId++, key, asset, localDesc, producer);
            m_SharedProducers.Add(key, slot);
            m_SharedProducerList.Add(slot);
            return slot;
        }

        private void ReleaseSharedProducerSlot(SharedProducerSlot slot)
        {
            if (slot == null)
                return;

            slot.EntryRefCount -= 1;
            if (slot.EntryRefCount > 0)
                return;

            m_SharedProducers.Remove(slot.Key);
            m_SharedProducerList.Remove(slot);
            slot.Producer.Dispose();
        }

        private void ReleaseStackedEntryResources(in AtlasEntry entry)
        {
            if (m_TrackedStackedRequests.Count > 0)
            {
                m_RetiredStackedRequests.Clear();
                foreach (EntryLayerRequestKey key in m_TrackedStackedRequests)
                {
                    if (key.EntryId == entry.EntryId)
                        m_RetiredStackedRequests.Add(key);
                }

                for (int i = 0; i < m_RetiredStackedRequests.Count; i++)
                {
                    EntryLayerRequestKey key = m_RetiredStackedRequests[i];
                    m_TrackedStackedRequests.Remove(key);
                    SharedProducerSlot slot = entry.GetLayerSlot(key.LayerIndex);
                    if (slot != null && DecrementSharedCoordRefCount(slot.SlotId, key.LocalCoord) == 0)
                    {
                        var cancelReq = new VTRequest(0, key.LocalCoord, 0, 0, 0, 0);
                        slot.Producer.CancelRequest(slot.LocalDesc, cancelReq);
                    }
                }

                m_RetiredStackedRequests.Clear();
            }

            ReleaseSharedProducerSlot(entry.LayerSlot0);
            ReleaseSharedProducerSlot(entry.LayerSlot1);
            ReleaseSharedProducerSlot(entry.LayerSlot2);
            ReleaseSharedProducerSlot(entry.LayerSlot3);
        }

        private VTPageRequestStatus RequestStackedPageData(
            in AtlasEntry entry,
            in VTRequest request,
            in VTRequestPriorityKey priorityKey)
        {
            bool anyPending = false;
            bool anySaturated = false;

            for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
            {
                SharedProducerSlot slot = entry.GetLayerSlot(layerIndex);
                if (slot == null)
                    continue;

                VirtualTexturePageCoord localCoord = TranslateLayerCoord(
                    in entry,
                    request.PageCoord,
                    entry.GetLayerMipOffset(layerIndex));
                VTRequest localRequest = CreateLocalRequest(request, localCoord);
                VTRequestPriorityKey localPriorityKey = VTRequestPriorityKey.FromRequest(
                    localRequest,
                    priorityKey.Locked,
                    slot.Producer.ProducerDesc.ProducerPriority);
                localPriorityKey = VTRequestPriorityUtility.SelectHigher(priorityKey, localPriorityKey);

                VTPageRequestStatus status = slot.Producer.RequestPageData(
                    slot.LocalDesc,
                    localRequest,
                    localPriorityKey);
                if (status == VTPageRequestStatus.Invalid)
                    return VTPageRequestStatus.Invalid;

                if (status == VTPageRequestStatus.Saturated)
                {
                    if (!VTStreamChunkManager.Shared.HasAvailableInFlightSlot)
                        return VTPageRequestStatus.Saturated;

                    anySaturated = true;
                    continue;
                }

                TrackStackedRequest(entry.EntryId, layerIndex, slot.SlotId, localCoord);
                if (status == VTPageRequestStatus.Pending)
                    anyPending = true;
            }

            if (anySaturated)
                return VTPageRequestStatus.Saturated;
            return anyPending ? VTPageRequestStatus.Pending : VTPageRequestStatus.Available;
        }

        private IVTPageUploadFinalizer ProduceStackedPageData(
            in AtlasEntry entry,
            in VTRequest request)
        {
            IVTEncodedPageFinalizer layer0 = null;
            IVTEncodedPageFinalizer layer1 = null;
            IVTEncodedPageFinalizer layer2 = null;
            IVTEncodedPageFinalizer layer3 = null;

            for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
            {
                SharedProducerSlot slot = entry.GetLayerSlot(layerIndex);
                if (slot == null)
                    continue;

                VirtualTexturePageCoord localCoord = TranslateLayerCoord(
                    in entry,
                    request.PageCoord,
                    entry.GetLayerMipOffset(layerIndex));
                int remaining = UntrackStackedRequest(entry.EntryId, layerIndex, slot.SlotId, localCoord);
                VTRequest localRequest = CreateLocalRequest(request, localCoord);
                IVTEncodedPageFinalizer produced = slot.Producer.ProduceSharedEncodedPageData(
                    slot.LocalDesc,
                    localRequest,
                    keepRequestActive: remaining > 0);
                if (produced == null)
                {
                    layer0?.Dispose();
                    layer1?.Dispose();
                    layer2?.Dispose();
                    layer3?.Dispose();
                    return null;
                }

                switch (layerIndex)
                {
                    case BaseColorLayerIndex: layer0 = produced; break;
                    case NormalLayerIndex: layer1 = produced; break;
                    case MaskLayerIndex: layer2 = produced; break;
                    case ScalarMaskLayerIndex: layer3 = produced; break;
                }
            }

            CompositeEncodedPageFinalizer composite = RentCompositeFinalizer();
            composite.Initialize(this, layer0, layer1, layer2, layer3, m_FallbackEncodedFinalizer);
            return composite;
        }

        private void CancelStackedRequest(in AtlasEntry entry, in VTRequest request)
        {
            for (int layerIndex = 0; layerIndex < LayerCount; layerIndex++)
            {
                SharedProducerSlot slot = entry.GetLayerSlot(layerIndex);
                if (slot == null)
                    continue;

                VirtualTexturePageCoord localCoord = TranslateLayerCoord(
                    in entry,
                    request.PageCoord,
                    entry.GetLayerMipOffset(layerIndex));
                var entryKey = new EntryLayerRequestKey(entry.EntryId, layerIndex, localCoord);
                if (!m_TrackedStackedRequests.Remove(entryKey))
                    continue;

                if (DecrementSharedCoordRefCount(slot.SlotId, localCoord) == 0)
                {
                    VTRequest localRequest = CreateLocalRequest(request, localCoord);
                    slot.Producer.CancelRequest(slot.LocalDesc, localRequest);
                }
            }
        }

        private void TrackStackedRequest(
            int entryId,
            int layerIndex,
            int slotId,
            in VirtualTexturePageCoord localCoord)
        {
            var entryKey = new EntryLayerRequestKey(entryId, layerIndex, localCoord);
            if (!m_TrackedStackedRequests.Add(entryKey))
                return;

            var coordKey = new SlotCoordKey(slotId, localCoord);
            m_SharedCoordRefCounts.TryGetValue(coordKey, out int count);
            m_SharedCoordRefCounts[coordKey] = count + 1;
        }

        private int UntrackStackedRequest(
            int entryId,
            int layerIndex,
            int slotId,
            in VirtualTexturePageCoord localCoord)
        {
            var entryKey = new EntryLayerRequestKey(entryId, layerIndex, localCoord);
            if (m_TrackedStackedRequests.Remove(entryKey))
                return DecrementSharedCoordRefCount(slotId, localCoord);

            var coordKey = new SlotCoordKey(slotId, localCoord);
            m_SharedCoordRefCounts.TryGetValue(coordKey, out int current);
            return current;
        }

        private int DecrementSharedCoordRefCount(int slotId, in VirtualTexturePageCoord localCoord)
        {
            var coordKey = new SlotCoordKey(slotId, localCoord);
            if (!m_SharedCoordRefCounts.TryGetValue(coordKey, out int count))
                return 0;

            int remaining = count - 1;
            if (remaining <= 0)
            {
                m_SharedCoordRefCounts.Remove(coordKey);
                return 0;
            }

            m_SharedCoordRefCounts[coordKey] = remaining;
            return remaining;
        }

        private void DecrementSharedCoordRefCountForEntry(
            int entryId,
            int layerIndex,
            in VirtualTexturePageCoord localCoord)
        {
            for (int i = 0; i < m_Entries.Count; i++)
            {
                if (m_Entries[i].EntryId != entryId)
                    continue;
                SharedProducerSlot slot = m_Entries[i].GetLayerSlot(layerIndex);
                if (slot != null)
                    DecrementSharedCoordRefCount(slot.SlotId, localCoord);
                return;
            }
        }

        private CompositeEncodedPageFinalizer RentCompositeFinalizer()
        {
            CompositeEncodedPageFinalizer finalizer = m_FreeCompositeFinalizerHead;
            if (finalizer != null)
            {
                m_FreeCompositeFinalizerHead = finalizer.NextFree;
                finalizer.NextFree = null;
                return finalizer;
            }

            return new CompositeEncodedPageFinalizer();
        }

        private void ReturnCompositeFinalizer(CompositeEncodedPageFinalizer finalizer)
        {
            if (m_IsDisposed || finalizer == null)
                return;

            finalizer.NextFree = m_FreeCompositeFinalizerHead;
            m_FreeCompositeFinalizerHead = finalizer;
        }

        private static void ValidateStackedLayerAsset(
            VividVirtualTextureAsset asset,
            RectInt pageRegion,
            int maxMip,
            int mipOffset)
        {
            if (asset == null)
                return;
            if (mipOffset < 0)
                throw new ArgumentOutOfRangeException(nameof(mipOffset));
            if ((pageRegion.width << mipOffset) != asset.VirtualPageCountX
                || (pageRegion.height << mipOffset) != asset.VirtualPageCountY)
            {
                throw new ArgumentException(
                    $"Single-layer VT '{asset.name}' dimensions ({asset.VirtualPageCountX}x{asset.VirtualPageCountY}) "
                    + $"do not match atlas region ({pageRegion.width}x{pageRegion.height}) with mipOffset={mipOffset}.",
                    nameof(asset));
            }
            if (maxMip + mipOffset >= asset.MipCount)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(mipOffset),
                    $"Single-layer VT '{asset.name}' has {asset.MipCount} mip(s), insufficient for maxMip={maxMip} + mipOffset={mipOffset}.");
            }
        }

        private static VirtualTexturePageCoord TranslateLayerCoord(
            in AtlasEntry entry,
            in VirtualTexturePageCoord coord,
            int mipOffset)
        {
            int mip = coord.Mip;
            return new VirtualTexturePageCoord(
                coord.X - (entry.PageRegion.x >> mip),
                coord.Y - (entry.PageRegion.y >> mip),
                mip + mipOffset);
        }

        private static VTRequest CreateLocalRequest(in VTRequest request, in VirtualTexturePageCoord localCoord)
        {
            return new VTRequest(
                request.SpaceId,
                localCoord,
                request.PhysicalPageId,
                request.Generation,
                request.Priority,
                request.RequestFrame,
                request.CameraPriority,
                request.IsActiveView);
        }

        internal static int ComputeSourceMipOffset(
            Texture2D texture,
            int pageCountX,
            int pageCountY,
            int pageSize)
        {
            if (texture == null)
                return 0;

            int virtualWidth = Mathf.Max(1, pageCountX * pageSize);
            int virtualHeight = Mathf.Max(1, pageCountY * pageSize);
            float ratioX = texture.width / (float) virtualWidth;
            float ratioY = texture.height / (float) virtualHeight;
            float ratio = Mathf.Max(ratioX, ratioY);
            return Mathf.RoundToInt(Mathf.Log(ratio, 2.0f));
        }

        private void RecordPageUpload(
            CommandBuffer cmd,
            RenderTexture stagingTexture,
            int baseSlice,
            AtlasEntry entry,
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            if (cmd == null)
                throw new ArgumentNullException(nameof(cmd));
            if (stagingTexture == null)
                throw new ArgumentNullException(nameof(stagingTexture));

            Texture2D baseColor = entry.BaseColor;
            Texture2D normal = entry.Normal;
            Texture2D mask = entry.Mask;
            int presenceMask = (baseColor != null ? 1 : 0)
                               | (normal != null ? 2 : 0)
                               | (mask != null ? 4 : 0);
            Texture fallbackTexture = Texture2D.whiteTexture;
            cmd.SetComputeTextureParam(
                m_ComputeShader,
                m_Kernel,
                s_BaseColorTextureId,
                baseColor != null ? baseColor : fallbackTexture);
            cmd.SetComputeTextureParam(
                m_ComputeShader,
                m_Kernel,
                s_NormalTextureId,
                normal != null ? normal : fallbackTexture);
            cmd.SetComputeTextureParam(
                m_ComputeShader,
                m_Kernel,
                s_MaskTextureId,
                mask != null ? mask : fallbackTexture);
            cmd.SetComputeTextureParam(m_ComputeShader, m_Kernel, s_OutputPagesId, stagingTexture);

            VirtualTexturePageCoord coord = request.PageCoord;
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_PageCoordId,
                new Vector4(coord.X, coord.Y, coord.Mip, baseSlice));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_EntryPageRegionId,
                new Vector4(
                    entry.PageRegion.x,
                    entry.PageRegion.y,
                    entry.PageRegion.width,
                    entry.PageRegion.height));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_PageLayoutId,
                new Vector4(desc.PageSize, desc.BorderSize, desc.PhysicalPageSize, entry.Repeat ? 1.0f : 0.0f));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_SourceMipOffsetsId,
                new Vector4(
                    entry.BaseColorMipOffset,
                    entry.NormalMipOffset,
                    entry.MaskMipOffset,
                    presenceMask));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_BaseColorFallbackId,
                ToVector(desc.StackDesc.GetLayer(BaseColorLayerIndex).FallbackColor));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_NormalFallbackId,
                ToVector(desc.StackDesc.GetLayer(NormalLayerIndex).FallbackColor));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_MaskFallbackId,
                ToVector(desc.StackDesc.GetLayer(MaskLayerIndex).FallbackColor));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                s_HeightFallbackId,
                ToVector(desc.StackDesc.GetLayer(HeightLayerIndex).FallbackColor));

            int groupCount = Mathf.CeilToInt(desc.PhysicalPageSize / (float)ThreadGroupSize);
            cmd.DispatchCompute(m_ComputeShader, m_Kernel, groupCount, groupCount, 1);
        }

        private bool TryFindEntry(
            in VirtualTexturePageCoord coord,
            out AtlasEntry entry,
            out int entryIndex)
        {
            int basePageX = coord.X << coord.Mip;
            int basePageY = coord.Y << coord.Mip;
            if ((uint)basePageX >= (uint)m_BasePageWidth
                || (uint)basePageY >= (uint)m_BasePageHeight)
            {
                entry = default;
                entryIndex = -1;
                return false;
            }

            int encodedEntryIndex = m_EntryIndicesByBasePage[basePageY * m_BasePageWidth + basePageX];
            if (encodedEntryIndex <= 0)
            {
                entry = default;
                entryIndex = -1;
                return false;
            }

            entryIndex = encodedEntryIndex - 1;
            entry = m_Entries[entryIndex];
            if (coord.Mip > entry.MaxMip)
                return false;

            int entryX = entry.PageRegion.x >> coord.Mip;
            int entryY = entry.PageRegion.y >> coord.Mip;
            int entryWidth = Mathf.Max(1, entry.PageRegion.width >> coord.Mip);
            int entryHeight = Mathf.Max(1, entry.PageRegion.height >> coord.Mip);
            return coord.X >= entryX
                   && coord.Y >= entryY
                   && coord.X < entryX + entryWidth
                   && coord.Y < entryY + entryHeight;
        }

        private static void ValidatePageRegion(RectInt pageRegion, int maxMip)
        {
            if (pageRegion.width <= 0 || pageRegion.height <= 0)
                throw new ArgumentException("GPUDriven VT entries must be non-empty page regions.", nameof(pageRegion));
            if (!Mathf.IsPowerOfTwo(pageRegion.width) || !Mathf.IsPowerOfTwo(pageRegion.height))
                throw new ArgumentException("GPUDriven VT entry dimensions must be powers of two.", nameof(pageRegion));
            if (maxMip < 0 || maxMip != ComputeMaxMip(pageRegion.width, pageRegion.height))
                throw new ArgumentOutOfRangeException(nameof(maxMip));

            int alignment = 1 << maxMip;
            if ((pageRegion.x & (alignment - 1)) != 0 || (pageRegion.y & (alignment - 1)) != 0)
                throw new ArgumentException("GPUDriven VT entries must be aligned to their maximum mip.", nameof(pageRegion));
        }

        private static int ComputeMaxMip(int pageCountX, int pageCountY)
        {
            int pageCount = Mathf.Max(1, Mathf.Min(pageCountX, pageCountY));
            int maxMip = 0;
            while ((pageCount >>= 1) > 0)
                maxMip += 1;
            return maxMip;
        }

        private void ValidateAndReservePageRegion(RectInt pageRegion)
        {
            if (pageRegion.xMin < 0
                || pageRegion.yMin < 0
                || pageRegion.xMax > m_BasePageWidth
                || pageRegion.yMax > m_BasePageHeight)
            {
                throw new ArgumentOutOfRangeException(nameof(pageRegion));
            }

            for (int pageY = pageRegion.yMin; pageY < pageRegion.yMax; pageY++)
            {
                int rowOffset = pageY * m_BasePageWidth;
                for (int pageX = pageRegion.xMin; pageX < pageRegion.xMax; pageX++)
                {
                    if (m_EntryIndicesByBasePage[rowOffset + pageX] != 0)
                        throw new InvalidOperationException("GPUDriven VT atlas entries must not overlap.");
                }
            }
        }

        private void StoreEntry(AtlasEntry entry)
        {
            int encodedEntryIndex = m_Entries.Count + 1;
            RectInt pageRegion = entry.PageRegion;
            for (int pageY = pageRegion.yMin; pageY < pageRegion.yMax; pageY++)
            {
                int rowOffset = pageY * m_BasePageWidth;
                for (int pageX = pageRegion.xMin; pageX < pageRegion.xMax; pageX++)
                    m_EntryIndicesByBasePage[rowOffset + pageX] = encodedEntryIndex;
            }

            m_Entries.Add(entry);
        }

        private static VirtualTexturePageCoord TranslateCoord(
            in AtlasEntry entry,
            in VirtualTexturePageCoord coord)
        {
            int mip = coord.Mip;
            return new VirtualTexturePageCoord(
                coord.X - (entry.PageRegion.x >> mip),
                coord.Y - (entry.PageRegion.y >> mip),
                mip);
        }

        private static VTRequest TranslateRequest(AtlasEntry entry, in VTRequest request)
        {
            VirtualTexturePageCoord localCoord = TranslateCoord(in entry, request.PageCoord);
            return new VTRequest(
                request.SpaceId,
                localCoord,
                request.PhysicalPageId,
                request.Generation,
                request.Priority,
                request.RequestFrame,
                request.CameraPriority,
                request.IsActiveView);
        }

        private static Vector4 ToVector(Color32 color)
        {
            const float inverseByte = 1.0f / 255.0f;
            return new Vector4(
                color.r * inverseByte,
                color.g * inverseByte,
                color.b * inverseByte,
                color.a * inverseByte);
        }
    }
}
