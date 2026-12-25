using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    internal static class VTVirtualTextureStreamRequestGate
    {
        internal const int DefaultMaxPendingReadCount = 64;

        private static int s_MaxPendingReadCount = DefaultMaxPendingReadCount;
        private static int s_PendingReadCount;
        private static int s_LastSaturatedRequestCount;

        internal static int PendingReadCount => s_PendingReadCount;

        internal static int LastSaturatedRequestCount => s_LastSaturatedRequestCount;

        internal static bool TryAcquire()
        {
            if (s_PendingReadCount >= s_MaxPendingReadCount)
            {
                s_LastSaturatedRequestCount += 1;
                return false;
            }

            s_PendingReadCount += 1;
            return true;
        }

        internal static void Release()
        {
            s_PendingReadCount = Mathf.Max(0, s_PendingReadCount - 1);
        }

        internal static void BeginFrame()
        {
            s_LastSaturatedRequestCount = 0;
        }

        internal static void SetMaxPendingReadCountForTesting(int maxPendingReadCount)
        {
            s_MaxPendingReadCount = Mathf.Max(1, maxPendingReadCount);
        }

        internal static void ResetForTesting()
        {
            s_MaxPendingReadCount = DefaultMaxPendingReadCount;
            s_PendingReadCount = 0;
            s_LastSaturatedRequestCount = 0;
        }
    }

    internal sealed class VividVirtualTextureAssetProducer :
        IVTPageProducer,
        IVTPrioritizedPageProducer,
        IVTPostPromotionRequestProducer,
        IVTPageRequestRetirement,
        IDisposable
    {
        private readonly struct TileKey : IEquatable<TileKey>
        {
            internal TileKey(in VirtualTexturePageCoord coord)
            {
                X = coord.X;
                Y = coord.Y;
                Mip = coord.Mip;
            }

            private int X { get; }

            private int Y { get; }

            private int Mip { get; }

            public bool Equals(TileKey other)
            {
                return X == other.X && Y == other.Y && Mip == other.Mip;
            }

            public override bool Equals(object obj)
            {
                return obj is TileKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(X, Y, Mip);
            }
        }

        private sealed class StreamTileTask : IVTPageProducerTask, IDisposable
        {
            internal bool IsLive;
            private readonly CancellationTokenSource m_CancellationTokenSource;
            private bool m_OwnsGlobalReadSlot;
            private bool m_IsDisposed;

            internal StreamTileTask(
                Task<byte[]> task,
                CancellationTokenSource cancellationTokenSource,
                bool ownsGlobalReadSlot)
            {
                Task = task ?? throw new ArgumentNullException(nameof(task));
                m_CancellationTokenSource = cancellationTokenSource;
                m_OwnsGlobalReadSlot = ownsGlobalReadSlot;
            }

            internal Task<byte[]> Task { get; }

            public bool IsCompleted => Task.IsCompleted;

            internal bool IsCompletedSuccessfully => Task.Status == TaskStatus.RanToCompletion;

            internal bool IsCanceledOrFaulted => Task.IsCanceled || Task.IsFaulted;

            internal void Cancel()
            {
                if (!Task.IsCompleted)
                    m_CancellationTokenSource?.Cancel();
            }

            public void Dispose()
            {
                if (m_IsDisposed)
                    return;

                Cancel();
                m_CancellationTokenSource?.Dispose();
                if (m_OwnsGlobalReadSlot)
                {
                    VTVirtualTextureStreamRequestGate.Release();
                    m_OwnsGlobalReadSlot = false;
                }

                m_IsDisposed = true;
            }
        }

        private sealed class Finalizer : IVTMultiLayerPageFinalizer
        {
            internal Finalizer NextFree;
            private VividVirtualTextureAssetProducer m_Owner;
            private VividVirtualTextureTilePayload m_Payload;
            private int m_ExpectedPixelCount;
            private IReadOnlyList<VTLayerDesc> m_Layers;
            private VTChunkLease m_Lease;

            internal void Initialize(
                VividVirtualTextureAssetProducer owner,
                in VividVirtualTextureTilePayload payload,
                int expectedPixelCount,
                IReadOnlyList<VTLayerDesc> layers,
                VTChunkLease lease = null)
            {
                m_Owner = owner ?? throw new ArgumentNullException(nameof(owner));
                m_Payload = payload;
                m_ExpectedPixelCount = expectedPixelCount;
                m_Layers = layers != null && layers.Count > 0
                    ? layers
                    : throw new ArgumentException("VT finalizer layers must be non-empty.", nameof(layers));
                m_Lease = lease;
            }

            public void FinalizeRender(CommandBuffer cmd)
            {
            }

            public int LayerCount => m_Layers.Count;

            public void FinalizeUpload(Texture2DArray stagingTexture, int slice, Color32[] scratchPixels)
            {
                FinalizeUploadLayer(stagingTexture, slice, 0, scratchPixels);
            }

            public void FinalizeUploadLayer(
                Texture2DArray stagingTexture,
                int slice,
                int layerIndex,
                Color32[] scratchPixels)
            {
                if (stagingTexture == null)
                    throw new ArgumentNullException(nameof(stagingTexture));
                if (scratchPixels == null)
                    throw new ArgumentNullException(nameof(scratchPixels));
                if (!m_Payload.IsValid)
                    throw new InvalidOperationException("[VividRP] Invalid virtual texture tile payload.");

                if (layerIndex < 0 || layerIndex >= m_Layers.Count)
                    throw new ArgumentOutOfRangeException(nameof(layerIndex));

                int pixelCount = Mathf.Min(m_ExpectedPixelCount, scratchPixels.Length);
                int layerByteSize = pixelCount * 4;
                int relativeLayerByteOffset = layerIndex * layerByteSize;
                if (m_Payload.ByteSize < relativeLayerByteOffset + layerByteSize)
                {
                    FillFallback(layerIndex, scratchPixels, pixelCount);
                    stagingTexture.SetPixels32(scratchPixels, slice, 0);
                    return;
                }

                byte[] data = m_Payload.Data;
                int byteOffset = m_Payload.ByteOffset + relativeLayerByteOffset;
                for (int pixelIndex = 0; pixelIndex < pixelCount; pixelIndex++)
                {
                    int sourceIndex = byteOffset + pixelIndex * 4;
                    scratchPixels[pixelIndex] = new Color32(
                        data[sourceIndex],
                        data[sourceIndex + 1],
                        data[sourceIndex + 2],
                        data[sourceIndex + 3]);
                }

                stagingTexture.SetPixels32(scratchPixels, slice, 0);
            }

            public void Dispose()
            {
                m_Lease?.Dispose();
                m_Lease = null;
                VividVirtualTextureAssetProducer owner = m_Owner;
                m_Owner = null;
                m_Payload = default;
                m_ExpectedPixelCount = 0;
                m_Layers = null;
                owner?.ReturnFinalizer(this);
            }

            private void FillFallback(int layerIndex, Color32[] scratchPixels, int pixelCount)
            {
                Color32 fallbackColor = m_Layers[layerIndex].FallbackColor;
                for (int pixelIndex = 0; pixelIndex < pixelCount; pixelIndex++)
                    scratchPixels[pixelIndex] = fallbackColor;
            }
        }

        // A ready request owns its lease through encoded upload, then returns to the request pool.
        private sealed class ChunkTileRequest : IVTPageProducerTask, IVTEncodedPageFinalizer
        {
            internal bool IsLive;
            internal ChunkTileRequest NextFree;
            private VividVirtualTextureAssetProducer m_Owner;
            private VTChunkLease m_Lease;
            private VividVirtualTextureTilePayload m_Payload;
            private IReadOnlyList<VTLayerDesc> m_Layers;
            private int m_PhysicalPageSize;

            internal void Initialize(
                VividVirtualTextureAssetProducer owner,
                VTChunkLease lease,
                in VividVirtualTextureTilePayloadLocation location)
            {
                m_Owner = owner;
                m_Lease = lease ?? throw new ArgumentNullException(nameof(lease));
                Location = location;
            }

            internal void InitializeUpload(
                in VividVirtualTextureTilePayload payload,
                IReadOnlyList<VTLayerDesc> layers,
                int physicalPageSize)
            {
                m_Payload = payload;
                m_Layers = layers;
                m_PhysicalPageSize = physicalPageSize;
            }

            internal VividVirtualTextureTilePayloadLocation Location { get; private set; }

            internal VTStreamChunkState State => m_Lease?.State ?? VTStreamChunkState.Failed;

            internal string Error => m_Lease?.Error;

            public bool IsCompleted => State is VTStreamChunkState.Ready or VTStreamChunkState.Failed;

            internal void PromotePriority(in VTRequestPriorityKey priorityKey)
            {
                m_Lease?.PromotePriority(priorityKey);
            }

            internal VTChunkLease DetachLease()
            {
                VTChunkLease lease = m_Lease;
                m_Lease = null;
                return lease;
            }

            internal bool TryGetPayload(out VividVirtualTextureTilePayload payload)
            {
                payload = default;
                return m_Lease != null && m_Lease.TryGetTilePayload(Location, out payload);
            }

            public int LayerCount => m_Layers.Count;

            public void FinalizeEncodedUploadLayer(Texture2DArray stagingTexture, int slice, int layerIndex)
            {
                if (stagingTexture == null)
                    throw new ArgumentNullException(nameof(stagingTexture));

                // SetPixelData(byte[]) calls Marshal.SizeOf<byte>(data[0]), boxing on Mono.
                NativeArray<byte> destination = stagingTexture.GetPixelData<byte>(0, slice);
                CopyEncodedUploadLayer(destination, 0, layerIndex);
            }

            public void CopyEncodedUploadLayer(NativeArray<byte> destination, int destinationByteOffset, int layerIndex)
            {
                if (!destination.IsCreated)
                    throw new ArgumentException("Destination buffer must be created.", nameof(destination));
                if (!m_Payload.IsValid)
                    throw new InvalidOperationException("[VividRP] Invalid encoded virtual texture tile payload.");
                if (layerIndex < 0 || layerIndex >= m_Layers.Count)
                    throw new ArgumentOutOfRangeException(nameof(layerIndex));

                int relativeOffset = 0;
                for (int index = 0; index < layerIndex; index++)
                    relativeOffset = checked(relativeOffset + GetLayerByteSize(m_Layers[index], m_PhysicalPageSize));
                int layerByteSize = GetLayerByteSize(m_Layers[layerIndex], m_PhysicalPageSize);
                if (relativeOffset > m_Payload.ByteSize - layerByteSize)
                    throw new InvalidOperationException("[VividRP] Encoded VT layer payload is truncated.");
                if (destinationByteOffset < 0 || destinationByteOffset > destination.Length - layerByteSize)
                    throw new ArgumentOutOfRangeException(nameof(destinationByteOffset));

                NativeArray<byte>.Copy(m_Payload.Data, m_Payload.ByteOffset + relativeOffset,
                    destination, destinationByteOffset, layerByteSize);
            }

            public void Dispose()
            {
                m_Lease?.Dispose();
                m_Lease = null;
                VividVirtualTextureAssetProducer owner = m_Owner;
                m_Owner = null;
                Location = default;
                m_Payload = default;
                m_Layers = null;
                m_PhysicalPageSize = 0;
                owner?.ReturnReleasedChunkRequest(this);
            }

            private static int GetLayerByteSize(in VTLayerDesc layer, int physicalPageSize)
            {
                uint blockWidth = Math.Max(
                    1u,
                    UnityEngine.Experimental.Rendering.GraphicsFormatUtility.GetBlockWidth(layer.GraphicsFormat));
                uint blockHeight = Math.Max(
                    1u,
                    UnityEngine.Experimental.Rendering.GraphicsFormatUtility.GetBlockHeight(layer.GraphicsFormat));
                uint blockSize = Math.Max(
                    1u,
                    UnityEngine.Experimental.Rendering.GraphicsFormatUtility.GetBlockSize(layer.GraphicsFormat));
                long blocksX = (physicalPageSize + blockWidth - 1) / blockWidth;
                long blocksY = (physicalPageSize + blockHeight - 1) / blockHeight;
                return checked((int)(blocksX * blocksY * blockSize));
            }
        }

        private static Func<string, int, int, CancellationToken, Task<byte[]>> s_StreamReadHandler = ReadRangeAsync;
        private static Func<string, int, int, byte[]> s_SynchronousStreamReadHandler = ReadRange;
        private static bool s_UseLegacyStreamReadHandlersForTesting;

        private readonly VividVirtualTextureAsset m_Asset;
        private readonly VividVirtualTextureBuiltData m_BuiltData;
        private readonly Dictionary<TileKey, StreamTileTask> m_StreamTasks = new();
        private readonly Dictionary<TileKey, ChunkTileRequest> m_ChunkRequests = new();
        private ChunkTileRequest m_FreeChunkRequest;
        private Finalizer m_FreeFinalizer;
        private readonly List<TileKey> m_RetiredStreamTaskKeys = new();
        private readonly string m_ResolvedStreamDataPath;
        private readonly bool m_HasValidStreamDataPath;
        private readonly bool m_StorageSupported;
        private readonly bool m_ContainerHeaderValid;
        private VTStreamChunkManager m_StreamPathOwner;
        private int m_StreamPathId;
        private IReadOnlyList<VTLayerDesc> m_ValidatedLayers;
        private bool m_HasValidatedDesc;
        private bool m_ChunkFailureWarningLogged;
        private bool m_HasPermanentFailure;
        private bool m_IsDisposed;

        internal VividVirtualTextureAssetProducer(VividVirtualTextureAsset asset)
        {
            m_Asset = asset != null
                ? asset
                : throw new ArgumentNullException(nameof(asset));
            m_BuiltData = asset.BuiltData != null
                ? asset.BuiltData
                : throw new ArgumentException("Virtual texture asset must contain built data.", nameof(asset));
            m_ResolvedStreamDataPath = ResolveStreamDataPath(
                m_BuiltData.StreamDataPath,
                m_BuiltData.RuntimeStreamDataPath);
            m_HasValidStreamDataPath = !string.IsNullOrWhiteSpace(m_ResolvedStreamDataPath);
            m_StorageSupported = IsStorageSupported(m_BuiltData, out string unsupportedStorageReason);
            if (!m_StorageSupported)
            {
                Debug.LogWarning(
                    $"[VividRP] Streamed VT asset '{asset.name}' cannot be registered: {unsupportedStorageReason} "
                    + "Material and page-table fallbacks remain active.",
                    asset);
            }
            m_ContainerHeaderValid = m_BuiltData.ContainerSchemaVersion < VividVirtualTextureBuiltData.CurrentContainerSchemaVersion
                                     || ValidateContainerHeader(m_ResolvedStreamDataPath, m_BuiltData);
            m_HasPermanentFailure = !m_StorageSupported || !m_ContainerHeaderValid;
            if (m_BuiltData.ContainerSchemaVersion >= VividVirtualTextureBuiltData.CurrentContainerSchemaVersion
                && !m_ContainerHeaderValid)
            {
                Debug.LogWarning(
                    $"[VividRP] Streamed VT asset '{asset.name}' has a missing, truncated, or mismatched v2 "
                    + "container header. The existing VT fallback remains active.",
                    asset);
            }

            if (!m_HasPermanentFailure && UsesSharedChunkManager)
            {
                int maxStoredByteSize = 0;
                if (m_BuiltData.ContainerSchemaVersion >= VividVirtualTextureBuiltData.CurrentContainerSchemaVersion)
                {
                    for (int index = 0; index < m_BuiltData.ChunkCount; index++)
                        maxStoredByteSize = Math.Max(maxStoredByteSize, m_BuiltData.Chunks[index].StoredByteSize);
                }
                else
                {
                    for (int index = 0; index < m_BuiltData.TileCount; index++)
                        maxStoredByteSize = Math.Max(maxStoredByteSize, m_BuiltData.Tiles[index].ByteSize);
                }
                VTStreamChunkManager chunkManager = VTStreamChunkManager.Shared;
                chunkManager.PrepareAsset(
                    m_ResolvedStreamDataPath, m_BuiltData.ContentVersion, m_BuiltData.ChunkCount, m_BuiltData.TileCount,
                    maxStoredByteSize);
                m_StreamPathOwner = chunkManager;
                m_StreamPathId = chunkManager.RegisterPath(m_ResolvedStreamDataPath);
                int requestCapacity = Math.Min(m_BuiltData.TileCount,
                    VTVirtualTextureStreamRequestGate.DefaultMaxPendingReadCount);
                m_ChunkRequests.EnsureCapacity(requestCapacity);
                for (int requestIndex = 0; requestIndex < requestCapacity; requestIndex++)
                    ReturnReleasedChunkRequest(new ChunkTileRequest());
            }

            string producerName = string.IsNullOrWhiteSpace(asset.name)
                ? nameof(VividVirtualTextureAsset)
                : asset.name;
            ProducerDesc = new VTProducerDesc(
                producerName,
                m_BuiltData.PageSize,
                m_BuiltData.BorderSize,
                m_BuiltData.VirtualPageCountX,
                m_BuiltData.VirtualPageCountY,
                m_BuiltData.MipCount,
                Mathf.Max(1, m_BuiltData.LayerCount),
                m_BuiltData.GraphicsFormat,
                m_BuiltData.LayerCount > 0 && m_BuiltData.Layers[0].SRGB,
                m_BuiltData.FallbackColor,
                producerPriority: 0,
                continuousUpdate: false,
                persistentLowestMip: true);
        }

        public string Name => $"{nameof(VividVirtualTextureAssetProducer)}({m_Asset.name})";

        public VTProducerDesc ProducerDesc { get; }

        public bool RequiresPostPromotionRequest(in VirtualTexturePageCoord coord) => false;

        internal void PrepareUploads(in VirtualTextureSpaceDesc desc)
        {
            if (!m_HasPermanentFailure && UsesSharedChunkManager
                && m_BuiltData.StorageProfile != VividVirtualTextureStorageProfile.LegacyRGBA32)
                VirtualTextureSystem.PrepareEncodedUploads(desc);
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

        private bool MatchesValidatedDesc(in VirtualTextureSpaceDesc desc)
        {
            if (m_HasValidatedDesc
                && ReferenceEquals(m_ValidatedLayers, desc.StackDesc.Layers)
                && desc.PageSize == m_BuiltData.PageSize
                && desc.BorderSize == m_BuiltData.BorderSize
                && desc.VirtualPageCountX == m_BuiltData.VirtualPageCountX
                && desc.VirtualPageCountY == m_BuiltData.VirtualPageCountY
                && desc.MipCount == m_BuiltData.MipCount)
            {
                return true;
            }

            if (!m_BuiltData.Matches(desc))
                return false;

            m_ValidatedLayers = desc.StackDesc.Layers;
            m_HasValidatedDesc = true;
            return true;
        }

        private int ResolveStreamPathId(VTStreamChunkManager manager)
        {
            if (!m_HasValidStreamDataPath || manager == null)
                return 0;

            if (ReferenceEquals(m_StreamPathOwner, manager) && m_StreamPathId > 0)
                return m_StreamPathId;

            m_StreamPathOwner = manager;
            m_StreamPathId = manager.RegisterPath(m_ResolvedStreamDataPath);
            return m_StreamPathId;
        }

        public VTPageRequestStatus RequestPageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request,
            in VTRequestPriorityKey priorityKey)
        {
            if (m_HasPermanentFailure)
                return VTPageRequestStatus.Invalid;

            if (!MatchesValidatedDesc(desc))
            {
                m_HasPermanentFailure = true;
                return VTPageRequestStatus.Invalid;
            }

            if (UsesSharedChunkManager)
            {
                TileKey chunkKey = new(request.PageCoord);
                if (m_ChunkRequests.TryGetValue(chunkKey, out ChunkTileRequest existingChunkRequest))
                {
                    existingChunkRequest.PromotePriority(priorityKey);
                    return EvaluateChunkRequestStatus(chunkKey, existingChunkRequest);
                }

                if (!m_BuiltData.TryGetTilePayloadLocation(
                        request.PageCoord,
                        out VividVirtualTextureTilePayloadLocation chunkLocation))
                {
                    m_HasPermanentFailure = true;
                    return VTPageRequestStatus.Invalid;
                }

                return RequestNewChunkData(chunkKey, request, chunkLocation, priorityKey);
            }

            if (!m_BuiltData.TryGetTilePayloadLocation(
                    request.PageCoord,
                    out VividVirtualTextureTilePayloadLocation location))
            {
                m_HasPermanentFailure = true;
                return VTPageRequestStatus.Invalid;
            }

            if (m_BuiltData.HasInlineRawData)
                return VTPageRequestStatus.Available;

            if (!m_BuiltData.HasStreamData || !m_HasValidStreamDataPath)
                return VTPageRequestStatus.Invalid;

            TileKey key = new(request.PageCoord);
            if (!TryGetOrStartStreamTask(
                    key,
                    location,
                    synchronous: request.PageCoord.Mip == m_BuiltData.MipCount - 1,
                    out StreamTileTask task))
            {
                return VTPageRequestStatus.Saturated;
            }

            if (task.IsCompletedSuccessfully)
                return VTPageRequestStatus.Available;

            if (task.IsCanceledOrFaulted)
            {
                RemoveStreamTask(key);
                return VTPageRequestStatus.Invalid;
            }

            return VTPageRequestStatus.Pending;
        }

        public IVTPageUploadFinalizer ProducePageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            if (!MatchesValidatedDesc(desc))
            {
                return null;
            }

            if (UsesSharedChunkManager)
                return ProduceEncodedPageData(desc, request);

            VividVirtualTextureTilePayload payload;
            if (m_BuiltData.HasInlineRawData)
            {
                if (!m_BuiltData.TryGetTilePayload(request.PageCoord, out payload))
                    return null;
            }
            else
            {
                TileKey key = new(request.PageCoord);
                if (!m_StreamTasks.TryGetValue(key, out StreamTileTask task) || !task.IsCompletedSuccessfully)
                    return null;

                byte[] data = task.Task.Result;
                RemoveStreamTask(key);
                payload = new VividVirtualTextureTilePayload(data, 0, data.Length);
            }

            int pixelCount = desc.PhysicalPageSize * desc.PhysicalPageSize;
            return RentFinalizer(
                payload,
                pixelCount,
                desc.StackDesc.Layers);
        }

        private VTPageRequestStatus RequestNewChunkData(
            in TileKey key,
            in VTRequest request,
            in VividVirtualTextureTilePayloadLocation location,
            in VTRequestPriorityKey requestPriorityKey)
        {
            if (!m_StorageSupported
                || !m_ContainerHeaderValid
                || !m_BuiltData.HasStreamData
                || !m_HasValidStreamDataPath)
            {
                m_HasPermanentFailure = true;
                return VTPageRequestStatus.Invalid;
            }

            bool mipTail = request.PageCoord.Mip == m_BuiltData.MipCount - 1
                           || (location.Flags & VividVirtualTextureChunkFlags.MipTail) != 0;
            VTRequestPriorityKey mipTailPriorityKey = VTRequestPriorityKey.FromRequest(
                request,
                locked: false,
                producerPriority: ProducerDesc.ProducerPriority,
                mipTail: mipTail);
            VTRequestPriorityKey priorityKey = VTRequestPriorityUtility.SelectHigher(
                requestPriorityKey,
                mipTailPriorityKey);
            VTStreamChunkManager chunkManager = VTStreamChunkManager.Shared;
            VTChunkLease lease = chunkManager.Acquire(
                ResolveStreamPathId(chunkManager),
                m_BuiltData.ContentVersion,
                location,
                priorityKey);
            if (lease == null)
                return VTPageRequestStatus.Saturated;

            ChunkTileRequest chunkRequest = RentChunkRequest(lease, location);
            m_ChunkRequests.Add(key, chunkRequest);
            return EvaluateChunkRequestStatus(key, chunkRequest);
        }

        private VTPageRequestStatus EvaluateChunkRequestStatus(
            in TileKey key,
            ChunkTileRequest chunkRequest)
        {
            if (chunkRequest.State == VTStreamChunkState.Ready)
                return VTPageRequestStatus.Available;
            if (chunkRequest.State == VTStreamChunkState.Failed)
            {
                m_HasPermanentFailure = true;
                if (!m_ChunkFailureWarningLogged)
                {
                    m_ChunkFailureWarningLogged = true;
                    Debug.LogWarning(
                        $"[VividRP] Streamed VT asset '{m_Asset.name}' rejected chunk {chunkRequest.Location.ChunkIndex}: "
                        + $"{chunkRequest.Error ?? "unknown read or decode failure"}. The existing VT fallback remains active.",
                        m_Asset);
                }

                RemoveChunkRequest(key);
                return VTPageRequestStatus.Invalid;
            }

            return VTPageRequestStatus.Pending;
        }

        private IVTPageUploadFinalizer ProduceEncodedPageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            TileKey key = new(request.PageCoord);
            if (!m_ChunkRequests.TryGetValue(key, out ChunkTileRequest chunkRequest)
                || chunkRequest.State != VTStreamChunkState.Ready
                || !chunkRequest.TryGetPayload(out VividVirtualTextureTilePayload payload))
            {
                return null;
            }

            m_ChunkRequests.Remove(key);
            if (m_BuiltData.StorageProfile == VividVirtualTextureStorageProfile.LegacyRGBA32)
            {
                VTChunkLease lease = chunkRequest.DetachLease();
                ReturnChunkRequest(chunkRequest);
                return RentFinalizer(
                    payload,
                    desc.PhysicalPageSize * desc.PhysicalPageSize,
                    desc.StackDesc.Layers,
                    lease);
            }

            chunkRequest.InitializeUpload(payload, desc.StackDesc.Layers, desc.PhysicalPageSize);
            return chunkRequest;
        }

        internal IVTEncodedPageFinalizer ProduceSharedEncodedPageData(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request,
            bool keepRequestActive)
        {
            if (!MatchesValidatedDesc(desc)
                || !UsesSharedChunkManager
                || m_BuiltData.StorageProfile != VividVirtualTextureStorageProfile.DesktopBCn)
            {
                return null;
            }

            TileKey key = new(request.PageCoord);
            if (!m_ChunkRequests.TryGetValue(key, out ChunkTileRequest chunkRequest)
                || chunkRequest.State != VTStreamChunkState.Ready
                || !chunkRequest.TryGetPayload(out VividVirtualTextureTilePayload payload))
            {
                return null;
            }

            if (!keepRequestActive)
            {
                m_ChunkRequests.Remove(key);
                chunkRequest.InitializeUpload(payload, desc.StackDesc.Layers, desc.PhysicalPageSize);
                return chunkRequest;
            }

            VTStreamChunkManager chunkManager = VTStreamChunkManager.Shared;
            VTChunkLease sharedLease = chunkManager.Acquire(
                ResolveStreamPathId(chunkManager),
                m_BuiltData.ContentVersion,
                chunkRequest.Location,
                default);
            if (sharedLease == null)
                return null;

            ChunkTileRequest sharedRequest = RentChunkRequest(sharedLease, chunkRequest.Location);
            if (!sharedRequest.TryGetPayload(out VividVirtualTextureTilePayload sharedPayload))
            {
                sharedRequest.Dispose();
                return null;
            }

            sharedRequest.InitializeUpload(sharedPayload, desc.StackDesc.Layers, desc.PhysicalPageSize);
            return sharedRequest;
        }

        public void GatherTasks(List<IVTPageProducerTask> tasks)
        {
            if (tasks == null)
                return;

            foreach (var pair in m_StreamTasks)
            {
                StreamTileTask task = pair.Value;
                if (!task.IsCompleted)
                    tasks.Add(task);
            }

            foreach (var pair in m_ChunkRequests)
            {
                ChunkTileRequest request = pair.Value;
                if (!request.IsCompleted)
                    tasks.Add(request);
            }
        }

        public void CancelRequest(
            in VirtualTextureSpaceDesc desc,
            in VTRequest request)
        {
            RemoveStreamTask(new TileKey(request.PageCoord));
            RemoveChunkRequest(new TileKey(request.PageCoord));
        }

        internal bool HasActiveRequests => m_StreamTasks.Count > 0 || m_ChunkRequests.Count > 0;

        public void RetireRequests(IReadOnlyList<VTRequest> liveRequests)
        {
            if (!HasActiveRequests)
                return;

            BeginRetireRequests();
            if (liveRequests != null)
            {
                for (int requestIndex = 0; requestIndex < liveRequests.Count; requestIndex++)
                    MarkRequestLive(liveRequests[requestIndex].PageCoord);
            }

            EndRetireRequests();
        }

        internal void BeginRetireRequests()
        {
            foreach (var pair in m_StreamTasks)
                pair.Value.IsLive = false;
            foreach (var pair in m_ChunkRequests)
                pair.Value.IsLive = false;
        }

        internal void MarkRequestLive(in VirtualTexturePageCoord pageCoord)
        {
            var key = new TileKey(pageCoord);
            if (m_StreamTasks.TryGetValue(key, out StreamTileTask task))
                task.IsLive = true;
            if (m_ChunkRequests.TryGetValue(key, out ChunkTileRequest request))
                request.IsLive = true;
        }

        internal void EndRetireRequests()
        {
            m_RetiredStreamTaskKeys.Clear();
            foreach (var pair in m_StreamTasks)
            {
                if (!pair.Value.IsLive)
                    m_RetiredStreamTaskKeys.Add(pair.Key);
            }

            foreach (var pair in m_ChunkRequests)
            {
                if (!pair.Value.IsLive)
                    m_RetiredStreamTaskKeys.Add(pair.Key);
            }

            for (int keyIndex = 0; keyIndex < m_RetiredStreamTaskKeys.Count; keyIndex++)
            {
                RemoveStreamTask(m_RetiredStreamTaskKeys[keyIndex]);
                RemoveChunkRequest(m_RetiredStreamTaskKeys[keyIndex]);
            }

            m_RetiredStreamTaskKeys.Clear();
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            foreach (StreamTileTask task in m_StreamTasks.Values)
                task.Dispose();

            foreach (ChunkTileRequest request in m_ChunkRequests.Values)
                request.Dispose();

            m_StreamTasks.Clear();
            m_ChunkRequests.Clear();
            m_RetiredStreamTaskKeys.Clear();
            m_FreeChunkRequest = null;
            m_FreeFinalizer = null;
        }

        internal int PendingStreamTaskCountForTesting => m_StreamTasks.Count + m_ChunkRequests.Count;

        internal bool HasPermanentFailure => m_HasPermanentFailure;

        internal static void SetStreamReadHandlersForTesting(
            Func<string, int, int, CancellationToken, Task<byte[]>> asyncReadHandler,
            Func<string, int, int, byte[]> synchronousReadHandler = null)
        {
            s_StreamReadHandler = asyncReadHandler ?? ReadRangeAsync;
            s_SynchronousStreamReadHandler = synchronousReadHandler ?? ReadRange;
            s_UseLegacyStreamReadHandlersForTesting = true;
        }

        internal static void ResetStreamReadHandlersForTesting()
        {
            s_StreamReadHandler = ReadRangeAsync;
            s_SynchronousStreamReadHandler = ReadRange;
            s_UseLegacyStreamReadHandlersForTesting = false;
            VTVirtualTextureStreamRequestGate.ResetForTesting();
        }

        internal static void SetMaxPendingStreamReadCountForTesting(int maxPendingReadCount)
        {
            VTVirtualTextureStreamRequestGate.SetMaxPendingReadCountForTesting(maxPendingReadCount);
        }

        internal static int GlobalPendingStreamReadCountForTesting =>
            VTVirtualTextureStreamRequestGate.PendingReadCount;

        private bool UsesSharedChunkManager =>
            m_BuiltData.ContainerSchemaVersion >= VividVirtualTextureBuiltData.CurrentContainerSchemaVersion
            || (!m_BuiltData.HasInlineRawData && !s_UseLegacyStreamReadHandlersForTesting);

        private bool TryGetOrStartStreamTask(
            in TileKey key,
            in VividVirtualTextureTilePayloadLocation location,
            bool synchronous,
            out StreamTileTask task)
        {
            if (m_StreamTasks.TryGetValue(key, out task))
                return true;

            if (!synchronous && !VTVirtualTextureStreamRequestGate.TryAcquire())
            {
                task = null;
                return false;
            }

            try
            {
                task = synchronous
                    ? CreateCompletedStreamTask(location)
                    : CreateAsyncStreamTask(location);
            }
            catch
            {
                if (!synchronous)
                    VTVirtualTextureStreamRequestGate.Release();
                throw;
            }

            m_StreamTasks.Add(key, task);
            return true;
        }

        private StreamTileTask CreateCompletedStreamTask(in VividVirtualTextureTilePayloadLocation location)
        {
            try
            {
                byte[] data = s_SynchronousStreamReadHandler(
                    m_ResolvedStreamDataPath,
                    location.ByteOffset,
                    location.ByteSize);
                return new StreamTileTask(Task.FromResult(data), null, ownsGlobalReadSlot: false);
            }
            catch (Exception exception)
            {
                return new StreamTileTask(
                    Task.FromException<byte[]>(exception),
                    null,
                    ownsGlobalReadSlot: false);
            }
        }

        private StreamTileTask CreateAsyncStreamTask(in VividVirtualTextureTilePayloadLocation location)
        {
            var cancellationTokenSource = new CancellationTokenSource();
            try
            {
                Task<byte[]> task = s_StreamReadHandler(
                    m_ResolvedStreamDataPath,
                    location.ByteOffset,
                    location.ByteSize,
                    cancellationTokenSource.Token);
                return new StreamTileTask(task, cancellationTokenSource, ownsGlobalReadSlot: true);
            }
            catch
            {
                cancellationTokenSource.Dispose();
                throw;
            }
        }

        private void RemoveStreamTask(in TileKey key)
        {
            if (!m_StreamTasks.TryGetValue(key, out StreamTileTask task))
                return;

            task.Dispose();
            m_StreamTasks.Remove(key);
        }

        private void RemoveChunkRequest(in TileKey key)
        {
            if (!m_ChunkRequests.TryGetValue(key, out ChunkTileRequest request))
                return;

            m_ChunkRequests.Remove(key);
            ReturnChunkRequest(request);
        }

        private ChunkTileRequest RentChunkRequest(
            VTChunkLease lease,
            in VividVirtualTextureTilePayloadLocation location)
        {
            ChunkTileRequest request = m_FreeChunkRequest;
            if (request != null)
            {
                m_FreeChunkRequest = request.NextFree;
                request.NextFree = null;
            }
            else
                request = new ChunkTileRequest();
            request.Initialize(this, lease, location);
            return request;
        }

        private void ReturnChunkRequest(ChunkTileRequest request)
        {
            if (request == null)
                return;

            request.Dispose();
        }

        private void ReturnReleasedChunkRequest(ChunkTileRequest request)
        {
            if (!m_IsDisposed)
            {
                request.NextFree = m_FreeChunkRequest;
                m_FreeChunkRequest = request;
            }
        }

        private Finalizer RentFinalizer(
            in VividVirtualTextureTilePayload payload,
            int expectedPixelCount,
            IReadOnlyList<VTLayerDesc> layers,
            VTChunkLease lease = null)
        {
            Finalizer finalizer = m_FreeFinalizer;
            if (finalizer != null)
            {
                m_FreeFinalizer = finalizer.NextFree;
                finalizer.NextFree = null;
            }
            else
                finalizer = new Finalizer();
            finalizer.Initialize(this, payload, expectedPixelCount, layers, lease);
            return finalizer;
        }

        private void ReturnFinalizer(Finalizer finalizer)
        {
            if (!m_IsDisposed && finalizer != null)
            {
                finalizer.NextFree = m_FreeFinalizer;
                m_FreeFinalizer = finalizer;
            }
        }

        private static bool IsStorageSupported(
            VividVirtualTextureBuiltData builtData,
            out string unsupportedReason)
        {
            if (builtData == null
                || builtData.StorageProfile == VividVirtualTextureStorageProfile.LegacyRGBA32)
            {
                unsupportedReason = null;
                return true;
            }

            CopyTextureSupport requiredCopySupport =
                CopyTextureSupport.Basic | CopyTextureSupport.DifferentTypes;
            if ((SystemInfo.copyTextureSupport & requiredCopySupport) != requiredCopySupport)
            {
                unsupportedReason =
                    "the active graphics device cannot CopyTexture compressed Texture2DArray slices into the 2D VT atlas";
                return false;
            }

            for (int layerIndex = 0; layerIndex < builtData.LayerCount; layerIndex++)
            {
                GraphicsFormat storageFormat = VTPhysicalPoolDesc.ResolveStorageFormat(builtData.Layers[layerIndex].Format);
                if (!SystemInfo.IsFormatSupported(storageFormat, GraphicsFormatUsage.Sample))
                {
                    unsupportedReason = $"physical layer {layerIndex} uses unsupported sample format {storageFormat}";
                    return false;
                }
            }

            unsupportedReason = null;
            return true;
        }

        internal static bool ValidateContainerHeader(string path, VividVirtualTextureBuiltData builtData)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return false;

            try
            {
                var header = new byte[32];
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length != builtData.StreamDataByteSize64 || stream.Read(header, 0, header.Length) != header.Length)
                    return false;

                return header[0] == (byte)'V'
                       && header[1] == (byte)'I'
                       && header[2] == (byte)'V'
                       && header[3] == (byte)'I'
                       && header[4] == (byte)'D'
                       && header[5] == (byte)'V'
                       && header[6] == (byte)'T'
                       && header[7] == (byte)'2'
                       && BitConverter.ToInt32(header, 8) == builtData.ContainerSchemaVersion
                       && BitConverter.ToUInt32(header, 12) == builtData.ContentVersion
                       && BitConverter.ToInt32(header, 16) == builtData.ChunkCount;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static string ResolveStreamDataPath(
            string streamDataPath,
            string runtimeStreamDataPath)
        {
            if (!Application.isEditor && !string.IsNullOrWhiteSpace(runtimeStreamDataPath))
            {
                return Path.GetFullPath(Path.Combine(
                    Application.streamingAssetsPath,
                    runtimeStreamDataPath.Replace('/', Path.DirectorySeparatorChar)));
            }

            if (string.IsNullOrWhiteSpace(streamDataPath))
                return string.Empty;

            string normalizedPath = streamDataPath.Replace('\\', '/');
            if (Path.IsPathRooted(normalizedPath))
                return Path.GetFullPath(normalizedPath);

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            return Path.GetFullPath(Path.Combine(projectRoot, normalizedPath));
        }

        private static byte[] ReadRange(string path, int byteOffset, int byteSize)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Stream data path must be non-empty.", nameof(path));
            if (byteOffset < 0)
                throw new ArgumentOutOfRangeException(nameof(byteOffset));
            if (byteSize < 0)
                throw new ArgumentOutOfRangeException(nameof(byteSize));

            byte[] data = new byte[byteSize];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            stream.Seek(byteOffset, SeekOrigin.Begin);
            int readBytes = 0;
            while (readBytes < byteSize)
            {
                int count = stream.Read(data, readBytes, byteSize - readBytes);
                if (count == 0)
                    throw new EndOfStreamException($"Unexpected end of VT stream data '{path}'.");

                readBytes += count;
            }

            return data;
        }

        private static async Task<byte[]> ReadRangeAsync(
            string path,
            int byteOffset,
            int byteSize,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Stream data path must be non-empty.", nameof(path));
            if (byteOffset < 0)
                throw new ArgumentOutOfRangeException(nameof(byteOffset));
            if (byteSize < 0)
                throw new ArgumentOutOfRangeException(nameof(byteSize));

            byte[] data = new byte[byteSize];
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            stream.Seek(byteOffset, SeekOrigin.Begin);
            int readBytes = 0;
            while (readBytes < byteSize)
            {
                int count = await stream.ReadAsync(
                    data,
                    readBytes,
                    byteSize - readBytes,
                    cancellationToken);
                if (count == 0)
                    throw new EndOfStreamException($"Unexpected end of VT stream data '{path}'.");

                readBytes += count;
            }

            return data;
        }
    }
}
