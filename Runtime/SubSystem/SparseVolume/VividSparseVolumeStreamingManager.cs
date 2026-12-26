using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Streaming manager for offline Sparse Volume Texture (SVT / OpenVDB) sequences aligned with UE 5.7.4:
    ///   - Owns a fixed-budget shared 3D physical brick pool (<c>16x16x8</c> bricks of <c>18x18x18</c> <c>R16G16_SFloat</c>,
    ///     with brick <c>(0,0,0)</c> reserved as the all-zero Null Tile).
    ///   - Performs asynchronous background disk I/O + Deflate decompression with pre-allocated reusable buffers
    ///     and 1-frame lookahead prefetching.
    ///   - Maintains an LRU resident frame cache and per-component lightweight <c>R32_UInt</c> dual page tables
    ///     (<c>PageTableA</c> / <c>PageTableB</c>) for seamless sub-frame temporal interpolation.
    ///   - Zero managed heap allocations during steady-state cache-resident playback.
    /// </summary>
    public static class VividSparseVolumeStreamingManager
    {
        // Shared physical tile pool layout: 16 x 16 x 8 = 2048 bricks (brick 0 = Null Tile -> 2047 usable bricks)
        // Atlas texel resolution = 288 x 288 x 144 R16G16_SFloat (~47.8 MB fixed VRAM budget).
        public const int PoolBricksX = 16;
        public const int PoolBricksY = 16;
        public const int PoolBricksZ = 8;
        public const int TotalPoolBricks = PoolBricksX * PoolBricksY * PoolBricksZ; // 2048
        public const int UsablePoolBricks = TotalPoolBricks - 1; // 2047 (index 0 = Null Tile)
        public const int MaxUploadBricksPerDispatch = 512;

        public const int MinAsyncWorkerSlots = 2;
        public const int MaxAsyncWorkerSlots = 8;
        private const int DefaultMinScaledWorkerSlots = 4;
        private const int DefaultMaxScaledWorkerSlots = 6;
        private const int PendingQueueCapacity = 32;
        private const int PrefetchLookaheadFrames = 2;

        private const int SlotStateIdle = 0;
        private const int SlotStateReading = 1;
        private const int SlotStateReady = 2;
        private const int SlotStateFailed = 3;

        internal enum AsyncReadPriority : byte
        {
            UrgentFrameA = 0,
            UrgentFrameB = 1,
            UpgradeMip = 2,
            Lookahead = 3
        }

        /// <summary>
        /// Number of frames a resident frame must remain at a coarser camera Mip demand
        /// before its unused finer Mip bricks are reclaimed back to the shared physical tile pool.
        /// </summary>
        public static int MipTrimDelayFrames = 90;

        private static readonly ProfilingSampler s_UploadSampler = new("SparseVolume.UploadBricks");
        private static readonly ProfilingSampler s_PageTableSampler = new("SparseVolume.UpdatePageTable");

        private static readonly int SvtUploadParamsId = Shader.PropertyToID("_SvtUploadParams");
        private static readonly int SvtUploadPageCoordsId = Shader.PropertyToID("_SvtUploadPageCoords");
        private static readonly int SvtUploadPhysCoordsId = Shader.PropertyToID("_SvtUploadPhysCoords");
        private static readonly int SvtUploadBrickVoxelsId = Shader.PropertyToID("_SvtUploadBrickVoxels");
        private static readonly int RwSvtPageTableId = Shader.PropertyToID("_RWSvtPageTable");
        private static readonly int RwSvtPhysicalTileDataId = Shader.PropertyToID("_RWSvtPhysicalTileData");

        public struct SvtRenderBinding
        {
            public bool Valid;
            public RenderTexture PageTableA;
            public RenderTexture PageTableB;
            public RenderTexture PhysicalTileData;
            public VividSparseVolumeCB ConstantBuffer;
            public int FrameA;
            public int FrameB;
            public int ActiveBricksA;
            public int ActiveBricksB;
            public int MipLevelCount;
            public int HighestMipLevel;
            public int RequestedMinMipLevel;
            public int ResidentMinMipLevel;
        }

        private readonly struct FrameCacheKey : IEquatable<FrameCacheKey>
        {
            public readonly EntityId AssetId;
            public readonly int FrameIndex;

            public FrameCacheKey(EntityId assetId, int frameIndex)
            {
                AssetId = assetId;
                FrameIndex = frameIndex;
            }

            public bool Equals(FrameCacheKey other) => AssetId == other.AssetId && FrameIndex == other.FrameIndex;
            public override bool Equals(object obj) => obj is FrameCacheKey other && Equals(other);
            public override int GetHashCode() => (AssetId.GetHashCode() * 397) ^ FrameIndex;
        }

        private sealed class StreamFileState : IDisposable
        {
            public string FilePath;
            public VividSparseVolumeFormat.FileHeader Header;
            public int MipLevelCount;
            public VividSparseVolumeFormat.FrameDirectoryEntry[] Directory;
            public VividSparseVolumeFormat.MipSliceEntry[] MipSlices;
            public FileStream SyncStream;
            public bool Valid;

            public void Dispose()
            {
                if (SyncStream != null)
                {
                    SyncStream.Dispose();
                    SyncStream = null;
                }
                Valid = false;
            }
        }

        private sealed class ResidentMipData
        {
            public bool Loaded;
            public int BrickCount;
            public uint[] PageCoords;
            public uint[] PhysCoords;
            public int[] PoolIndices;

            public void Reset()
            {
                Loaded = false;
                BrickCount = 0;
                PageCoords = null;
                PhysCoords = null;
                PoolIndices = null;
            }
        }

        private sealed class ResidentFrameEntry
        {
            public FrameCacheKey Key;
            public int MipLevelCount;
            public ResidentMipData[] Mips;
            public int ResidentMinMip;
            public int TotalResidentBricks;
            public int LastUsedFrame = -1;
            public int CurrentFrameMinRequestedMip;
            public int LastRequestedMinMip;
            public int LastFineMipDemandFrame;
            public int Version;
        }

        private sealed class ComponentPageTableState : IDisposable
        {
            public Vector3Int TexturePageDims;
            public int MipLevelCount;
            public RenderTexture PageTableA;
            public RenderTexture PageTableB;
            public EntityId BoundAssetId;
            public int BoundFrameA = -1;
            public int BoundVersionA = -1;
            public int BoundFrameB = -1;
            public int BoundVersionB = -1;
            public int LastTouchedFrame = -1;

            public void EnsureTextures(Vector3Int pageRes0, int mipLevelCount)
            {
                var texDims = VividSparseVolumeFormat.GetPageTableTextureDimensions(pageRes0, mipLevelCount);
                if (TexturePageDims == texDims
                    && MipLevelCount == mipLevelCount
                    && PageTableA != null && PageTableA.IsCreated()
                    && PageTableB != null && PageTableB.IsCreated())
                {
                    return;
                }

                Dispose();
                PageTableA = CreatePageTableRT(texDims, mipLevelCount, "VividSVTPageTableA");
                PageTableB = CreatePageTableRT(texDims, mipLevelCount, "VividSVTPageTableB");
                TexturePageDims = texDims;
                MipLevelCount = mipLevelCount;
                BoundFrameA = -1;
                BoundVersionA = -1;
                BoundFrameB = -1;
                BoundVersionB = -1;
            }

            public void Dispose()
            {
                DestroyRT(ref PageTableA);
                DestroyRT(ref PageTableB);
                TexturePageDims = Vector3Int.zero;
                MipLevelCount = 0;
                BoundFrameA = -1;
                BoundVersionA = -1;
                BoundFrameB = -1;
                BoundVersionB = -1;
            }
        }

        private struct CachedWorkerStream
        {
            public string FilePath;
            public FileStream Stream;
        }

        private struct PendingAsyncReadRequest
        {
            public FrameCacheKey Key;
            public string FilePath;
            public VividSparseVolumeFormat.FileHeader Header;
            public VividSparseVolumeFormat.FrameDirectoryEntry Entry;
            public VividSparseVolumeFormat.MipSliceEntry[] MipSlices;
            public int MipLevelCount;
            public int RequestedMinMip;
            public int RequestedMaxMip;
            public AsyncReadPriority Priority;
            public byte LookaheadDistance;
            public long Sequence;
        }

        private sealed class AsyncReadSlot
        {
            public int State; // SlotStateIdle..SlotStateFailed (accessed via Volatile/Interlocked)
            public int CancelFlag; // 0 = active, 1 = cancelled/invalidated (accessed via Volatile)
            public readonly object StreamLock = new();
            public readonly Dictionary<EntityId, CachedWorkerStream> StreamCache = new(8);
            public FrameCacheKey Key;
            public string FilePath;
            public VividSparseVolumeFormat.FileHeader Header;
            public VividSparseVolumeFormat.FrameDirectoryEntry Entry;
            public VividSparseVolumeFormat.MipSliceEntry[] MipSlices;
            public int MipLevelCount;
            public int RequestedMinMip;
            public int RequestedMaxMip;
            public byte[] CompressedScratch;
            public byte[] UncompressedScratch;
            public uint[] PageCoords;
            public uint[] BrickVoxels;
            public int ActiveBrickCount;
            public int DiskBytesRead;
        }

        private static readonly Dictionary<EntityId, StreamFileState> s_OpenStreams = new(16);
        private static readonly Dictionary<FrameCacheKey, ResidentFrameEntry> s_ResidentFrames = new(64);
        private static readonly List<ResidentFrameEntry> s_ResidentList = new(64);
        private static readonly Dictionary<EntityId, ComponentPageTableState> s_ComponentStates = new(16);
        private static readonly List<EntityId> s_StaleCompIds = new(16);
        private static readonly Stack<int> s_FreePoolIndices = new(TotalPoolBricks);
        private static int s_ConfiguredAsyncWorkerSlotCount = ComputeDefaultAsyncWorkerSlotCount(Environment.ProcessorCount);
        private static AsyncReadSlot[] s_AsyncSlots = Array.Empty<AsyncReadSlot>();
        private static readonly PendingAsyncReadRequest[] s_PendingQueue = new PendingAsyncReadRequest[PendingQueueCapacity];
        private static int s_PendingCount;
        private static long s_PendingSequence;
        private static readonly WaitCallback s_AsyncReadWorkerDelegate = AsyncReadWorker;

        private static byte[] s_SyncCompressedScratch;
        private static byte[] s_SyncUncompressedScratch;
        private static uint[] s_SyncPageCoordsScratch;
        private static uint[] s_SyncBrickVoxelsScratch;
        private static readonly uint[] s_ChunkPageScratch = new uint[MaxUploadBricksPerDispatch];
        private static readonly uint[] s_ChunkPhysScratch = new uint[MaxUploadBricksPerDispatch];
        private static readonly int[] s_PerMipCountScratch = new int[VividSparseVolumeFormat.MaxMipLevels];
        private static readonly int[] s_PerMipFirstScratch = new int[VividSparseVolumeFormat.MaxMipLevels];
        private static readonly int[] s_PerMipLastScratch = new int[VividSparseVolumeFormat.MaxMipLevels];
        private static long s_TotalSyncDiskBytesRead;
        private static long s_TotalAsyncDiskBytesRead;
        private static long s_TotalAsyncUpgradesCompleted;
        private static long s_TotalBricksUploaded;
        private static long s_TotalMipTrims;
        private static long s_TotalDroppedPrefetches;
        private static long s_TotalCacheMissFallbackFrames;

        private static ComputeShader s_UploadCompute;
        private static int s_ClearPageTableKernel = -1;
        private static int s_ClearNullTileKernel = -1;
        private static int s_UploadBricksKernel = -1;
        private static int s_WritePageTableKernel = -1;

        private static RenderTexture s_PhysicalTilePool;
        private static bool s_NullTileCleared;
        private static GraphicsBuffer s_UploadPageCoordsBuffer;
        private static GraphicsBuffer s_UploadPhysCoordsBuffer;
        private static GraphicsBuffer s_UploadBrickVoxelsBuffer;

        private static bool s_Initialized;
        private static int s_NextFrameVersion = 1;
        private static int s_LastPruneFrame = -1;
#if UNITY_EDITOR
        private static int s_EditorUpdateTick;
        private static bool s_EditorTickHooked;
        private static readonly UnityEditor.EditorApplication.CallbackFunction s_EditorTickDelegate = OnEditorUpdateTick;

        private static void OnEditorUpdateTick()
        {
            s_EditorUpdateTick++;
        }

        private static void EnsureEditorTickHooked()
        {
            if (s_EditorTickHooked)
                return;
            s_EditorTickHooked = true;
            UnityEditor.EditorApplication.update += s_EditorTickDelegate;
        }
#endif

        private static int ResolveCurrentFrame(int explicitFrameClock)
        {
            if (explicitFrameClock >= 0)
                return explicitFrameClock;
            if (Application.isPlaying)
                return Time.frameCount;
#if UNITY_EDITOR
            EnsureEditorTickHooked();
            return s_EditorUpdateTick > 0 ? s_EditorUpdateTick : Time.frameCount;
#else
            return Time.frameCount;
#endif
        }

        public static bool IsReady =>
            s_UploadCompute != null
            && s_ClearPageTableKernel >= 0
            && s_ClearNullTileKernel >= 0
            && s_UploadBricksKernel >= 0
            && s_WritePageTableKernel >= 0;

        public static Vector3Int PhysicalAtlasTexelSize => new Vector3Int(
            PoolBricksX * VividSparseVolumeFormat.TileResPadded,
            PoolBricksY * VividSparseVolumeFormat.TileResPadded,
            PoolBricksZ * VividSparseVolumeFormat.TileResPadded);

        public static int ResidentBrickCount => s_Initialized ? Mathf.Max(UsablePoolBricks - s_FreePoolIndices.Count, 0) : 0;
        public static int ResidentFrameCount => s_ResidentFrames.Count;
        public static RenderTexture PhysicalTilePool => s_PhysicalTilePool;
        public static long TotalSyncDiskBytesRead => s_TotalSyncDiskBytesRead;
        public static long TotalAsyncDiskBytesRead => s_TotalAsyncDiskBytesRead;
        public static long TotalDiskBytesRead => s_TotalSyncDiskBytesRead + s_TotalAsyncDiskBytesRead;
        public static long TotalAsyncUpgradesCompleted => s_TotalAsyncUpgradesCompleted;
        public static long TotalBricksUploaded => s_TotalBricksUploaded;
        public static long TotalMipTrims => s_TotalMipTrims;
        public static long TotalDroppedPrefetches => s_TotalDroppedPrefetches;
        public static int PendingAsyncRequestCount => s_PendingCount;
        public static long TotalCacheMissFallbackFrames => s_TotalCacheMissFallbackFrames;

        /// <summary>
        /// Bounded configurable async worker slot count (<see cref="MinAsyncWorkerSlots"/> .. <see cref="MaxAsyncWorkerSlots"/>).
        /// Defaults to 4..6 slots scaled by CPU core count; applied on <see cref="Initialize"/>.
        /// </summary>
        public static int AsyncWorkerSlotCount
        {
            get => s_AsyncSlots != null && s_AsyncSlots.Length > 0 ? s_AsyncSlots.Length : s_ConfiguredAsyncWorkerSlotCount;
            set => s_ConfiguredAsyncWorkerSlotCount = Mathf.Clamp(value, MinAsyncWorkerSlots, MaxAsyncWorkerSlots);
        }

        internal static int ComputeDefaultAsyncWorkerSlotCount(int processorCount)
        {
            int scaled = Mathf.Max(processorCount / 2, DefaultMinScaledWorkerSlots);
            return Mathf.Clamp(scaled, DefaultMinScaledWorkerSlots, DefaultMaxScaledWorkerSlots);
        }

        public static void ResetTelemetry()
        {
            s_TotalSyncDiskBytesRead = 0;
            s_TotalAsyncDiskBytesRead = 0;
            s_TotalAsyncUpgradesCompleted = 0;
            s_TotalBricksUploaded = 0;
            s_TotalMipTrims = 0;
            s_TotalDroppedPrefetches = 0;
            s_TotalCacheMissFallbackFrames = 0;
        }

        /// <summary>
        /// Returns the highest valid MipLevel index (<c>mipLevelCount - 1</c>) for <paramref name="asset"/>
        /// without allocating managed memory on cache hits.
        /// </summary>
        public static int GetHighestMipLevel(VividSparseVolumeAsset asset)
        {
            if (asset == null || !asset.HasValidStream)
                return 0;

            var id = asset.GetEntityId();
            if (s_OpenStreams.TryGetValue(id, out var open) && open != null && open.Valid)
                return Mathf.Max(open.MipLevelCount - 1, 0);

            if (asset.mipLevelCount > 0)
                return Mathf.Clamp(asset.mipLevelCount - 1, 0, VividSparseVolumeFormat.MaxMipLevels - 1);

            if (TryGetOrOpenStream(asset, out var opened))
                return Mathf.Max(opened.MipLevelCount - 1, 0);

            return 0;
        }

        /// <summary>
        /// Explicitly trims resident bricks finer than <paramref name="targetMinMip"/> for all cached frames
        /// of <paramref name="asset"/>, immediately returning those bricks to the shared physical tile pool.
        /// </summary>
        public static int TrimAssetFinerMips(VividSparseVolumeAsset asset, int targetMinMip)
        {
            if (asset == null)
                return 0;

            var assetId = asset.GetEntityId();
            int totalFreed = 0;
            for (int i = 0; i < s_ResidentList.Count; i++)
            {
                var entry = s_ResidentList[i];
                if (entry.Key.AssetId == assetId && entry.ResidentMinMip < targetMinMip)
                    totalFreed += TrimEntryFinerMips(entry, targetMinMip);
            }
            return totalFreed;
        }

        /// <summary>
        /// Reclaims finer Mip bricks from resident frames whose active camera demand is coarser.
        /// Pass <paramref name="immediate"/> = true to bypass <see cref="MipTrimDelayFrames"/> hysteresis.
        /// </summary>
        public static int TrimUnusedFinerMips(bool immediate = false, int explicitFrameClock = -1)
        {
            int currentFrame = ResolveCurrentFrame(explicitFrameClock);
            int totalFreed = 0;
            for (int i = 0; i < s_ResidentList.Count; i++)
            {
                var entry = s_ResidentList[i];
                int targetMinMip = entry.LastUsedFrame == currentFrame
                    ? entry.CurrentFrameMinRequestedMip
                    : entry.LastRequestedMinMip;
                if (entry.ResidentMinMip >= targetMinMip)
                    continue;
                if (!immediate && currentFrame - entry.LastFineMipDemandFrame < MipTrimDelayFrames)
                    continue;
                totalFreed += TrimEntryFinerMips(entry, targetMinMip);
            }
            return totalFreed;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (s_Initialized && IsReady)
                return;

            s_UploadCompute = VividSparseVolumeResources.ResolveSparseVolumeUploadCompute();
            s_ClearPageTableKernel = FindKernel(s_UploadCompute, "ClearSvtPageTableCS");
            s_ClearNullTileKernel = FindKernel(s_UploadCompute, "ClearSvtNullTileCS");
            s_UploadBricksKernel = FindKernel(s_UploadCompute, "UploadSvtBricksCS");
            s_WritePageTableKernel = FindKernel(s_UploadCompute, "WriteSvtPageTableCS");

            EnsureAsyncSlots();
            EnsureFreePoolInitialized();
            EnsureGpuResources();
#if UNITY_EDITOR
            EnsureEditorTickHooked();
#endif
            s_Initialized = true;
        }

        public static void Deinitialize()
        {
            ClearPendingQueue();

            // Signal cancellation and wait for any active background I/O worker before closing files/buffers
            if (s_AsyncSlots != null)
            {
                for (int i = 0; i < s_AsyncSlots.Length; i++)
                {
                    var slot = s_AsyncSlots[i];
                    if (slot == null)
                        continue;
                    Volatile.Write(ref slot.CancelFlag, 1);
                }

                for (int i = 0; i < s_AsyncSlots.Length; i++)
                {
                    var slot = s_AsyncSlots[i];
                    if (slot == null)
                        continue;
                    int spin = 0;
                    while (Volatile.Read(ref slot.State) == SlotStateReading && spin < 1000)
                    {
                        Thread.Sleep(2);
                        spin++;
                    }

                    lock (slot.StreamLock)
                    {
                        DisposeAllSlotStreamsLocked(slot);
                        slot.FilePath = null;
                        slot.MipSlices = null;
                        if (Volatile.Read(ref slot.State) != SlotStateReading)
                        {
                            Volatile.Write(ref slot.State, SlotStateIdle);
                            Volatile.Write(ref slot.CancelFlag, 0);
                        }
                        else
                        {
                            // Orphan timed-out slot with CancelFlag=1 so late worker exits safely without opening files
                            s_AsyncSlots[i] = new AsyncReadSlot();
                        }
                    }
                }
            }

            foreach (var kvp in s_OpenStreams)
                kvp.Value?.Dispose();
            s_OpenStreams.Clear();

            s_ResidentFrames.Clear();
            s_ResidentList.Clear();

            foreach (var kvp in s_ComponentStates)
                kvp.Value?.Dispose();
            s_ComponentStates.Clear();
            s_StaleCompIds.Clear();

            s_FreePoolIndices.Clear();

            DestroyRT(ref s_PhysicalTilePool);
            ReleaseBuffer(ref s_UploadPageCoordsBuffer);
            ReleaseBuffer(ref s_UploadPhysCoordsBuffer);
            ReleaseBuffer(ref s_UploadBrickVoxelsBuffer);

            s_NullTileCleared = false;
            s_UploadCompute = null;
            s_ClearPageTableKernel = -1;
            s_ClearNullTileKernel = -1;
            s_UploadBricksKernel = -1;
            s_WritePageTableKernel = -1;
            s_Initialized = false;
            s_LastPruneFrame = -1;
            ResetTelemetry();
        }

        /// <summary>
        /// Invalidates cached streams and resident bricks for an asset (call after re-baking/re-importing in Editor).
        /// </summary>
        public static void InvalidateAsset(VividSparseVolumeAsset asset)
        {
            if (asset == null)
                return;

            InvalidateAssetInternal(asset.GetEntityId());
        }

        internal static void InvalidateAssetInternal(EntityId assetId)
        {
            PurgePendingQueueForAsset(assetId);

            if (s_AsyncSlots != null)
            {
                for (int i = 0; i < s_AsyncSlots.Length; i++)
                {
                    var slot = s_AsyncSlots[i];
                    if (slot == null)
                        continue;

                    if (Volatile.Read(ref slot.State) != SlotStateIdle && slot.Key.AssetId == assetId)
                        Volatile.Write(ref slot.CancelFlag, 1);

                    lock (slot.StreamLock)
                    {
                        if (slot.StreamCache.TryGetValue(assetId, out var cached))
                        {
                            cached.Stream?.Dispose();
                            slot.StreamCache.Remove(assetId);
                        }

                        if (slot.Key.AssetId == assetId)
                        {
                            if (Interlocked.CompareExchange(ref slot.State, SlotStateIdle, SlotStateReady) == SlotStateReady)
                                Volatile.Write(ref slot.CancelFlag, 0);
                            else if (Interlocked.CompareExchange(ref slot.State, SlotStateIdle, SlotStateFailed) == SlotStateFailed)
                                Volatile.Write(ref slot.CancelFlag, 0);
                        }
                    }
                }
            }

            if (s_OpenStreams.TryGetValue(assetId, out var streamState))
            {
                streamState.Dispose();
                s_OpenStreams.Remove(assetId);
            }

            for (int i = s_ResidentList.Count - 1; i >= 0; i--)
            {
                var entry = s_ResidentList[i];
                if (entry.Key.AssetId == assetId)
                {
                    ReleaseFrameBricks(entry);
                    s_ResidentFrames.Remove(entry.Key);
                    s_ResidentList.RemoveAt(i);
                }
            }

            foreach (var kvp in s_ComponentStates)
            {
                if (kvp.Value.BoundAssetId == assetId)
                {
                    kvp.Value.BoundFrameA = -1;
                    kvp.Value.BoundFrameB = -1;
                }
            }
        }

        /// <summary>
        /// Ensures required frames for <paramref name="component"/> are resident in the GPU tile pool (all Mips),
        /// forwarding to the demand-driven Mip overload with <c>requestedMinMip = 0</c>.
        /// </summary>
        public static bool TryPrepareRenderBinding(
            CommandBuffer cmd,
            VividSparseVolumeComponent component,
            out SvtRenderBinding binding,
            bool allowSyncLoad = true)
        {
            return TryPrepareRenderBinding(cmd, component, requestedMinMip: 0, out binding, allowSyncLoad, allowSyncUpgrade: false);
        }

        /// <summary>
        /// Demand-driven partial-Mip streaming entrypoint:
        ///   - Cold cache miss: controlled by <paramref name="allowSyncLoad"/> (default <c>true</c>) so Frame 0
        ///     and timeline scrubbing never drop out blank.
        ///   - Already-resident frame zooming closer (<c>requestedMinMip &lt; ResidentMinMip</c>): controlled by
        ///     <paramref name="allowSyncUpgrade"/> (default <c>false</c>) so the main thread never stalls on disk
        ///     I/O when approaching a volume; finer Mips stream asynchronously on a background worker while the
        ///     GPU continues rendering the resident coarser Mip cleanly.
        /// Zero managed allocations on steady-state cache hits.
        /// </summary>
        public static bool TryPrepareRenderBinding(
            CommandBuffer cmd,
            VividSparseVolumeComponent component,
            int requestedMinMip,
            out SvtRenderBinding binding,
            bool allowSyncLoad = true,
            bool allowSyncUpgrade = false,
            int frameClock = -1)
        {
            binding = default;
            if (cmd == null || component == null || component.asset == null || !component.asset.HasValidStream)
                return false;

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                    return false;
            }

            EnsureGpuResources();
            EnsureNullTileCleared(cmd);

            int currentFrame = ResolveCurrentFrame(frameClock);
            component.AdvancePlaybackIfNeeded(currentFrame);

            // 1. Drain any completed async background reads into the GPU tile pool first
            DrainCompletedAsyncReads(cmd, currentFrame);

            var asset = component.asset;
            var assetId = asset.GetEntityId();
            if (!TryGetOrOpenStream(asset, out var streamState))
                return false;

            int mipLevelCount = Mathf.Clamp(streamState.MipLevelCount, 1, VividSparseVolumeFormat.MaxMipLevels);
            int highestMipLevel = Mathf.Max(mipLevelCount - 1, 0);
            int clampedTargetMip = Mathf.Clamp(requestedMinMip, 0, highestMipLevel);

            component.ResolveFrameIndices(out int requestedFrameA, out int requestedFrameB, out float blendAlpha);
            requestedFrameA = Mathf.Clamp(requestedFrameA, 0, streamState.Header.FrameCount - 1);
            requestedFrameB = Mathf.Clamp(requestedFrameB, 0, streamState.Header.FrameCount - 1);
            bool originalNeedFrameB = requestedFrameB != requestedFrameA && blendAlpha > 1e-4f;
            bool needFrameB = originalNeedFrameB;
            int boundFrameA = requestedFrameA;
            int boundFrameB = requestedFrameB;

            var compId = component.GetEntityId();

            // 2. Ensure Frame A is resident at [clampedTargetMip .. highestMipLevel]
            var entryA = EnsureFrameResident(
                cmd,
                assetId,
                streamState,
                requestedFrameA,
                clampedTargetMip,
                currentFrame,
                allowSyncLoad,
                allowSyncUpgrade,
                AsyncReadPriority.UrgentFrameA);

            bool usedFallbackFrame = false;
            if (entryA == null)
            {
                if (s_ComponentStates.TryGetValue(compId, out var existingCompState)
                    && existingCompState.BoundAssetId == assetId
                    && existingCompState.BoundFrameA >= 0)
                {
                    var fallbackKey = new FrameCacheKey(assetId, existingCompState.BoundFrameA);
                    if (s_ResidentFrames.TryGetValue(fallbackKey, out var fallbackEntry) && fallbackEntry != null)
                    {
                        UpdateFrameDemandTracking(fallbackEntry, clampedTargetMip, currentFrame);
                        entryA = fallbackEntry;
                        boundFrameA = existingCompState.BoundFrameA;
                        needFrameB = false;
                        blendAlpha = 0.0f;
                        usedFallbackFrame = true;
                        s_TotalCacheMissFallbackFrames++;
                    }
                }

                if (entryA == null)
                {
                    if (originalNeedFrameB)
                    {
                        EnsureFrameResident(
                            cmd,
                            assetId,
                            streamState,
                            requestedFrameB,
                            clampedTargetMip,
                            currentFrame,
                            allowSyncLoad: false,
                            allowSyncUpgrade: false,
                            AsyncReadPriority.UrgentFrameB);
                    }
                    return false;
                }
            }

            // 3. Ensure Frame B is resident if temporal blending is active
            ResidentFrameEntry entryB = null;
            if (needFrameB)
            {
                entryB = EnsureFrameResident(
                    cmd,
                    assetId,
                    streamState,
                    requestedFrameB,
                    clampedTargetMip,
                    currentFrame,
                    allowSyncLoad,
                    allowSyncUpgrade,
                    AsyncReadPriority.UrgentFrameB);
                if (entryB == null)
                {
                    needFrameB = false;
                    blendAlpha = 0.0f;
                }
            }
            else if (usedFallbackFrame && originalNeedFrameB)
            {
                // Keep Frame B queued urgently alongside Frame A so temporal blending resumes promptly
                EnsureFrameResident(
                    cmd,
                    assetId,
                    streamState,
                    requestedFrameB,
                    clampedTargetMip,
                    currentFrame,
                    allowSyncLoad: false,
                    allowSyncUpgrade: false,
                    AsyncReadPriority.UrgentFrameB);
            }

            // 4. Schedule async prefetch for upcoming frames (N+1, N+2) at the current camera Mip demand
            if (component.isPlaying && streamState.Header.FrameCount > 1)
            {
                int dir = component.playbackSpeed >= 0.0f ? 1 : -1;
                int baseFrame = originalNeedFrameB ? requestedFrameB : requestedFrameA;
                for (int look = 1; look <= PrefetchLookaheadFrames; look++)
                {
                    int nextF = baseFrame + dir * look;
                    if (component.loop)
                    {
                        nextF %= streamState.Header.FrameCount;
                        if (nextF < 0) nextF += streamState.Header.FrameCount;
                    }
                    else if (nextF < 0 || nextF >= streamState.Header.FrameCount)
                    {
                        continue;
                    }
                    QueueAsyncPrefetch(assetId, streamState, nextF, clampedTargetMip, (byte)look);
                }
            }

            // 5. Ensure per-component PageTableA / PageTableB match bound resident frames & residency versions
            if (!s_ComponentStates.TryGetValue(compId, out var compState))
            {
                compState = new ComponentPageTableState();
                s_ComponentStates[compId] = compState;
            }

            var pageRes = new Vector3Int(
                Mathf.Max(streamState.Header.PageResX, 1),
                Mathf.Max(streamState.Header.PageResY, 1),
                Mathf.Max(streamState.Header.PageResZ, 1));
            compState.EnsureTextures(pageRes, mipLevelCount);
            compState.LastTouchedFrame = currentFrame;

            if (compState.BoundAssetId != assetId || compState.BoundFrameA != boundFrameA || compState.BoundVersionA != entryA.Version)
            {
                UpdatePageTableTexture(cmd, compState.PageTableA, compState.TexturePageDims, mipLevelCount, entryA);
                compState.BoundAssetId = assetId;
                compState.BoundFrameA = boundFrameA;
                compState.BoundVersionA = entryA.Version;
            }

            if (needFrameB && entryB != null)
            {
                if (compState.BoundAssetId != assetId || compState.BoundFrameB != boundFrameB || compState.BoundVersionB != entryB.Version)
                {
                    UpdatePageTableTexture(cmd, compState.PageTableB, compState.TexturePageDims, mipLevelCount, entryB);
                    compState.BoundFrameB = boundFrameB;
                    compState.BoundVersionB = entryB.Version;
                }
            }

            int residentMinMip = entryA.ResidentMinMip;
            if (needFrameB && entryB != null)
                residentMinMip = Mathf.Max(residentMinMip, entryB.ResidentMinMip);

            binding = new SvtRenderBinding
            {
                Valid = true,
                PageTableA = compState.PageTableA,
                PageTableB = needFrameB ? compState.PageTableB : compState.PageTableA,
                PhysicalTileData = s_PhysicalTilePool,
                ConstantBuffer = VividSparseVolumeCB.Create(
                    pageRes,
                    PhysicalAtlasTexelSize,
                    boundFrameA,
                    needFrameB,
                    blendAlpha,
                    highestMipLevel: highestMipLevel),
                FrameA = boundFrameA,
                FrameB = needFrameB ? boundFrameB : boundFrameA,
                ActiveBricksA = entryA.TotalResidentBricks,
                ActiveBricksB = needFrameB && entryB != null ? entryB.TotalResidentBricks : entryA.TotalResidentBricks,
                MipLevelCount = mipLevelCount,
                HighestMipLevel = highestMipLevel,
                RequestedMinMipLevel = clampedTargetMip,
                ResidentMinMipLevel = residentMinMip
            };

            PruneStaleComponentsIfNeeded(currentFrame);
            return true;
        }

        private static ResidentFrameEntry EnsureFrameResident(
            CommandBuffer cmd,
            EntityId assetId,
            StreamFileState streamState,
            int frameIndex,
            int requestedMinMip,
            int currentFrame,
            bool allowSyncLoad,
            bool allowSyncUpgrade,
            AsyncReadPriority missPriority = AsyncReadPriority.UrgentFrameA)
        {
            var key = new FrameCacheKey(assetId, frameIndex);
            int mipLevelCount = Mathf.Clamp(streamState.MipLevelCount, 1, VividSparseVolumeFormat.MaxMipLevels);
            int highestMip = Mathf.Max(mipLevelCount - 1, 0);
            requestedMinMip = Mathf.Clamp(requestedMinMip, 0, highestMip);

            if (s_ResidentFrames.TryGetValue(key, out var existing))
            {
                UpdateFrameDemandTracking(existing, requestedMinMip, currentFrame);

                // Already satisfies requested mip range: check zoom-out hysteresis trim on frame boundary
                if (existing.ResidentMinMip <= requestedMinMip)
                {
                    int safeTrimTarget = Mathf.Min(existing.LastRequestedMinMip, existing.CurrentFrameMinRequestedMip);
                    if (existing.ResidentMinMip < safeTrimTarget
                        && MipTrimDelayFrames >= 0
                        && currentFrame - existing.LastFineMipDemandFrame >= MipTrimDelayFrames)
                    {
                        TrimEntryFinerMips(existing, safeTrimTarget);
                    }
                    return existing;
                }

                // Need finer mips [requestedMinMip .. existing.ResidentMinMip - 1] (incremental upgrade!)
                // Default allowSyncUpgrade=false keeps main thread stall-free while rendering existing coarse mip.
                int upgradeMaxMip = existing.ResidentMinMip - 1;
                if (!allowSyncUpgrade)
                {
                    QueueAsyncMipRangeRead(assetId, streamState, frameIndex, requestedMinMip, upgradeMaxMip, AsyncReadPriority.UpgradeMip, lookaheadDistance: 0);
                    return existing; // Safe: caller clamps sampling to ResidentMinMipLevel until upgrade finishes
                }

                var upgradeEntry = streamState.Directory[frameIndex];
                if (VividSparseVolumeFormat.ReadFrameMipRangeIntoBuffers(
                        streamState.SyncStream,
                        streamState.Header,
                        upgradeEntry,
                        streamState.MipSlices,
                        frameIndex,
                        requestedMinMip,
                        upgradeMaxMip,
                        ref s_SyncCompressedScratch,
                        ref s_SyncUncompressedScratch,
                        ref s_SyncPageCoordsScratch,
                        ref s_SyncBrickVoxelsScratch,
                        out int upgradeBricks,
                        out int upgradeDiskBytes))
                {
                    s_TotalSyncDiskBytesRead += upgradeDiskBytes;
                    CommitMipsToTilePool(
                        cmd,
                        key,
                        mipLevelCount,
                        requestedMinMip,
                        upgradeMaxMip,
                        s_SyncPageCoordsScratch,
                        s_SyncBrickVoxelsScratch,
                        upgradeBricks,
                        currentFrame);
                }

                return existing;
            }

            if (!allowSyncLoad)
            {
                QueueAsyncMipRangeRead(assetId, streamState, frameIndex, requestedMinMip, highestMip, missPriority, lookaheadDistance: 0);
                return null;
            }

            var dirEntry = streamState.Directory[frameIndex];
            if (!VividSparseVolumeFormat.ReadFrameMipRangeIntoBuffers(
                    streamState.SyncStream,
                    streamState.Header,
                    dirEntry,
                    streamState.MipSlices,
                    frameIndex,
                    requestedMinMip,
                    highestMip,
                    ref s_SyncCompressedScratch,
                    ref s_SyncUncompressedScratch,
                    ref s_SyncPageCoordsScratch,
                    ref s_SyncBrickVoxelsScratch,
                    out int activeBrickCount,
                    out int diskBytesRead))
            {
                return null;
            }

            s_TotalSyncDiskBytesRead += diskBytesRead;
            var committed = CommitMipsToTilePool(
                cmd,
                key,
                mipLevelCount,
                requestedMinMip,
                highestMip,
                s_SyncPageCoordsScratch,
                s_SyncBrickVoxelsScratch,
                activeBrickCount,
                currentFrame);
            if (committed != null)
                UpdateFrameDemandTracking(committed, requestedMinMip, currentFrame);
            return committed;
        }

        private static void UpdateFrameDemandTracking(ResidentFrameEntry entry, int requestedMinMip, int currentFrame)
        {
            if (entry.LastUsedFrame != currentFrame)
            {
                if (entry.LastUsedFrame >= 0)
                    entry.LastRequestedMinMip = entry.CurrentFrameMinRequestedMip;
                else
                    entry.LastRequestedMinMip = requestedMinMip;
                entry.CurrentFrameMinRequestedMip = requestedMinMip;
                entry.LastUsedFrame = currentFrame;
            }
            else if (requestedMinMip < entry.CurrentFrameMinRequestedMip)
            {
                entry.CurrentFrameMinRequestedMip = requestedMinMip;
            }

            if (entry.CurrentFrameMinRequestedMip <= entry.ResidentMinMip)
                entry.LastFineMipDemandFrame = currentFrame;
        }

        private static ResidentFrameEntry CommitMipsToTilePool(
            CommandBuffer cmd,
            FrameCacheKey key,
            int mipLevelCount,
            int minMip,
            int maxMip,
            uint[] srcPageCoords,
            uint[] srcBrickVoxels,
            int brickCount,
            int currentFrame)
        {
            mipLevelCount = Mathf.Clamp(mipLevelCount, 1, VividSparseVolumeFormat.MaxMipLevels);
            minMip = Mathf.Clamp(minMip, 0, mipLevelCount - 1);
            maxMip = Mathf.Clamp(maxMip, minMip, mipLevelCount - 1);

            bool isNew = !s_ResidentFrames.TryGetValue(key, out var entry);
            if (isNew)
            {
                var mips = new ResidentMipData[VividSparseVolumeFormat.MaxMipLevels];
                for (int m = 0; m < mips.Length; m++)
                    mips[m] = new ResidentMipData();

                entry = new ResidentFrameEntry
                {
                    Key = key,
                    MipLevelCount = mipLevelCount,
                    Mips = mips,
                    ResidentMinMip = mipLevelCount,
                    TotalResidentBricks = 0,
                    LastUsedFrame = currentFrame,
                    CurrentFrameMinRequestedMip = minMip,
                    LastRequestedMinMip = minMip,
                    LastFineMipDemandFrame = currentFrame,
                    Version = s_NextFrameVersion++
                };
            }

            // Pass 1: count bricks & detect contiguous spans per mip level in [minMip..maxMip]
            for (int m = 0; m < VividSparseVolumeFormat.MaxMipLevels; m++)
            {
                s_PerMipCountScratch[m] = 0;
                s_PerMipFirstScratch[m] = -1;
                s_PerMipLastScratch[m] = -1;
            }

            for (int i = 0; i < brickCount; i++)
            {
                int m = (int)(srcPageCoords[i] >> 24);
                if (m < minMip || m > maxMip || m >= mipLevelCount)
                    continue;
                if (entry.Mips[m].Loaded)
                    continue;
                s_PerMipCountScratch[m]++;
                if (s_PerMipFirstScratch[m] < 0)
                    s_PerMipFirstScratch[m] = i;
                s_PerMipLastScratch[m] = i;
            }

            int totalNeeded = 0;
            for (int m = maxMip; m >= minMip; m--)
                totalNeeded += s_PerMipCountScratch[m];

            if (totalNeeded > 0)
                EnsureFreePoolCapacity(totalNeeded, currentFrame, key);

            // Pass 2: commit coarsest -> finest so VRAM exhaustion degrades cleanly to a complete coarser mip
            bool anyChanged = false;
            for (int m = maxMip; m >= minMip; m--)
            {
                var mipData = entry.Mips[m];
                if (mipData.Loaded)
                    continue;

                int count = s_PerMipCountScratch[m];
                if (count <= 0)
                {
                    mipData.Loaded = true;
                    mipData.BrickCount = 0;
                    mipData.PageCoords = Array.Empty<uint>();
                    mipData.PhysCoords = Array.Empty<uint>();
                    mipData.PoolIndices = Array.Empty<int>();
                    anyChanged = true;
                    continue;
                }

                if (s_FreePoolIndices.Count < count)
                    break;

                mipData.PageCoords = new uint[count];
                mipData.PhysCoords = new uint[count];
                mipData.PoolIndices = new int[count];
                mipData.BrickCount = count;

                int firstIdx = s_PerMipFirstScratch[m];
                int lastIdx = s_PerMipLastScratch[m];
                bool contiguous = (lastIdx - firstIdx + 1) == count;

                if (contiguous)
                {
                    for (int k = 0; k < count; k++)
                    {
                        int poolIdx = s_FreePoolIndices.Pop();
                        mipData.PoolIndices[k] = poolIdx;
                        mipData.PageCoords[k] = srcPageCoords[firstIdx + k];
                        mipData.PhysCoords[k] = PoolIndexToPackedCoord(poolIdx);
                    }

                    using (new ProfilingScope(cmd, s_UploadSampler))
                    {
                        int offset = 0;
                        while (offset < count)
                        {
                            int chunk = Mathf.Min(MaxUploadBricksPerDispatch, count - offset);
                            Array.Copy(mipData.PhysCoords, offset, s_ChunkPhysScratch, 0, chunk);
                            cmd.SetBufferData(s_UploadPhysCoordsBuffer, s_ChunkPhysScratch, 0, 0, chunk);
                            cmd.SetBufferData(
                                s_UploadBrickVoxelsBuffer,
                                srcBrickVoxels,
                                (firstIdx + offset) * VividSparseVolumeFormat.VoxelsPerPaddedBrick,
                                0,
                                chunk * VividSparseVolumeFormat.VoxelsPerPaddedBrick);
                            DispatchUploadBricksChunk(cmd, chunk);
                            offset += chunk;
                        }
                    }
                }
                else
                {
                    // Rare fallback for non-contiguous brick ordering: upload 1 brick per dispatch without extra RAM
                    int writeIdx = 0;
                    using (new ProfilingScope(cmd, s_UploadSampler))
                    {
                        for (int i = firstIdx; i <= lastIdx; i++)
                        {
                            if ((int)(srcPageCoords[i] >> 24) != m)
                                continue;
                            int poolIdx = s_FreePoolIndices.Pop();
                            uint physPacked = PoolIndexToPackedCoord(poolIdx);
                            mipData.PoolIndices[writeIdx] = poolIdx;
                            mipData.PageCoords[writeIdx] = srcPageCoords[i];
                            mipData.PhysCoords[writeIdx] = physPacked;
                            writeIdx++;

                            s_ChunkPhysScratch[0] = physPacked;
                            cmd.SetBufferData(s_UploadPhysCoordsBuffer, s_ChunkPhysScratch, 0, 0, 1);
                            cmd.SetBufferData(
                                s_UploadBrickVoxelsBuffer,
                                srcBrickVoxels,
                                i * VividSparseVolumeFormat.VoxelsPerPaddedBrick,
                                0,
                                VividSparseVolumeFormat.VoxelsPerPaddedBrick);
                            DispatchUploadBricksChunk(cmd, 1);
                        }
                    }
                }

                mipData.Loaded = true;
                entry.TotalResidentBricks += count;
                s_TotalBricksUploaded += count;
                anyChanged = true;
            }

            if (anyChanged)
            {
                RecomputeResidentMinMip(entry);
                entry.Version = s_NextFrameVersion++;
            }

            if (isNew)
            {
                if (entry.ResidentMinMip >= mipLevelCount)
                {
                    // Nothing fit at all (extreme pool exhaustion)
                    return null;
                }
                s_ResidentFrames[key] = entry;
                s_ResidentList.Add(entry);
            }

            return entry;
        }

        private static void DispatchUploadBricksChunk(CommandBuffer cmd, int chunk)
        {
            cmd.SetComputeIntParams(s_UploadCompute, SvtUploadParamsId, chunk, 0, 0, 0);
            cmd.SetComputeBufferParam(s_UploadCompute, s_UploadBricksKernel, SvtUploadPhysCoordsId, s_UploadPhysCoordsBuffer);
            cmd.SetComputeBufferParam(s_UploadCompute, s_UploadBricksKernel, SvtUploadBrickVoxelsId, s_UploadBrickVoxelsBuffer);
            cmd.SetComputeTextureParam(s_UploadCompute, s_UploadBricksKernel, RwSvtPhysicalTileDataId, s_PhysicalTilePool);
            // Each 18x18x18 brick = 3x3x3 groups of 6x6x6 threads (100% active lanes)
            cmd.DispatchCompute(s_UploadCompute, s_UploadBricksKernel, chunk * 3, 3, 3);
        }

        private static void RecomputeResidentMinMip(ResidentFrameEntry entry)
        {
            int minMip = entry.MipLevelCount;
            for (int m = entry.MipLevelCount - 1; m >= 0; m--)
            {
                if (entry.Mips[m].Loaded)
                    minMip = m;
                else
                    break;
            }
            entry.ResidentMinMip = minMip;
        }

        private static int TrimEntryFinerMips(ResidentFrameEntry entry, int targetMinMip)
        {
            int clampedTarget = Mathf.Clamp(targetMinMip, 0, Mathf.Max(entry.MipLevelCount - 1, 0));
            if (entry.ResidentMinMip >= clampedTarget)
                return 0;

            int freed = 0;
            for (int m = entry.ResidentMinMip; m < clampedTarget; m++)
            {
                var mipData = entry.Mips[m];
                if (!mipData.Loaded)
                    continue;

                if (mipData.PoolIndices != null)
                {
                    for (int i = 0; i < mipData.PoolIndices.Length; i++)
                        s_FreePoolIndices.Push(mipData.PoolIndices[i]);
                    freed += mipData.PoolIndices.Length;
                }
                mipData.Reset();
            }

            entry.TotalResidentBricks = Mathf.Max(entry.TotalResidentBricks - freed, 0);
            RecomputeResidentMinMip(entry);
            entry.Version = s_NextFrameVersion++;
            s_TotalMipTrims++;
            return freed;
        }

        private static void UpdatePageTableTexture(
            CommandBuffer cmd,
            RenderTexture pageTable,
            Vector3Int texPageDims,
            int mipLevelCount,
            ResidentFrameEntry entry)
        {
            using (new ProfilingScope(cmd, s_PageTableSampler))
            {
                for (int mip = 0; mip < mipLevelCount; mip++)
                {
                    var hwMipRes = VividSparseVolumeFormat.GetHardwareMipResolution(texPageDims, mip);
                    cmd.SetComputeIntParams(s_UploadCompute, SvtUploadParamsId, hwMipRes.x, hwMipRes.y, hwMipRes.z, mip);
                    cmd.SetComputeTextureParam(s_UploadCompute, s_ClearPageTableKernel, RwSvtPageTableId, pageTable, mip);
                    cmd.DispatchCompute(
                        s_UploadCompute,
                        s_ClearPageTableKernel,
                        CoreUtils.DivRoundUp(hwMipRes.x, 4),
                        CoreUtils.DivRoundUp(hwMipRes.y, 4),
                        CoreUtils.DivRoundUp(hwMipRes.z, 4));

                    if (entry == null || mip < entry.ResidentMinMip)
                        continue;

                    var mipData = entry.Mips[mip];
                    if (mipData == null || !mipData.Loaded || mipData.BrickCount <= 0)
                        continue;

                    int brickCount = mipData.BrickCount;
                    cmd.SetBufferData(s_UploadPageCoordsBuffer, mipData.PageCoords, 0, 0, brickCount);
                    cmd.SetBufferData(s_UploadPhysCoordsBuffer, mipData.PhysCoords, 0, 0, brickCount);

                    cmd.SetComputeIntParams(s_UploadCompute, SvtUploadParamsId, brickCount, mip, 0, 0);
                    cmd.SetComputeBufferParam(s_UploadCompute, s_WritePageTableKernel, SvtUploadPageCoordsId, s_UploadPageCoordsBuffer);
                    cmd.SetComputeBufferParam(s_UploadCompute, s_WritePageTableKernel, SvtUploadPhysCoordsId, s_UploadPhysCoordsBuffer);
                    cmd.SetComputeTextureParam(s_UploadCompute, s_WritePageTableKernel, RwSvtPageTableId, pageTable, mip);
                    cmd.DispatchCompute(s_UploadCompute, s_WritePageTableKernel, CoreUtils.DivRoundUp(brickCount, 64), 1, 1);
                }
            }
        }

        private static void QueueAsyncPrefetch(
            EntityId assetId,
            StreamFileState streamState,
            int frameIndex,
            int requestedMinMip,
            byte lookaheadDistance)
        {
            var key = new FrameCacheKey(assetId, frameIndex);
            int highestMip = Mathf.Max(streamState.MipLevelCount - 1, 0);
            int targetMin = Mathf.Clamp(requestedMinMip, 0, highestMip);
            int maxMip = highestMip;

            if (s_ResidentFrames.TryGetValue(key, out var existing))
            {
                if (existing.ResidentMinMip <= targetMin)
                    return;
                // Already partially resident: prefetch only the missing finer mips
                maxMip = existing.ResidentMinMip - 1;
            }

            QueueAsyncMipRangeRead(assetId, streamState, frameIndex, targetMin, maxMip, AsyncReadPriority.Lookahead, lookaheadDistance);
        }

        private static void QueueAsyncMipRangeRead(
            EntityId assetId,
            StreamFileState streamState,
            int frameIndex,
            int minMip,
            int maxMip,
            AsyncReadPriority priority,
            byte lookaheadDistance)
        {
            if (s_AsyncSlots == null || s_AsyncSlots.Length == 0)
                EnsureAsyncSlots();

            var key = new FrameCacheKey(assetId, frameIndex);

            // 1. Deduplicate against active worker slots (already reading/ready for this key)
            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var s = s_AsyncSlots[i];
                if (s != null && Volatile.Read(ref s.State) != SlotStateIdle && s.Key.Equals(key))
                    return;
            }

            var req = new PendingAsyncReadRequest
            {
                Key = key,
                FilePath = streamState.FilePath,
                Header = streamState.Header,
                Entry = streamState.Directory[frameIndex],
                MipSlices = streamState.MipSlices,
                MipLevelCount = streamState.MipLevelCount,
                RequestedMinMip = minMip,
                RequestedMaxMip = maxMip,
                Priority = priority,
                LookaheadDistance = lookaheadDistance,
                Sequence = ++s_PendingSequence
            };

            EnqueuePendingRequest(in req);
            PumpPendingAsyncReads();
        }

        private static bool IsHigherPriority(in PendingAsyncReadRequest a, in PendingAsyncReadRequest b)
        {
            if (a.Priority != b.Priority)
                return a.Priority < b.Priority;
            if (a.LookaheadDistance != b.LookaheadDistance)
                return a.LookaheadDistance < b.LookaheadDistance;
            return a.Sequence < b.Sequence;
        }

        private static bool IsLowerPriorityForEviction(in PendingAsyncReadRequest candidate, in PendingAsyncReadRequest currentWorst)
        {
            if (candidate.Priority != currentWorst.Priority)
                return candidate.Priority > currentWorst.Priority;
            if (candidate.LookaheadDistance != currentWorst.LookaheadDistance)
                return candidate.LookaheadDistance > currentWorst.LookaheadDistance;
            // Among equal priority & lookahead distance, evict the newest entry
            return candidate.Sequence > currentWorst.Sequence;
        }

        private static bool EnqueuePendingRequest(in PendingAsyncReadRequest req)
        {
            // Deduplicate in pending queue: promote priority & widen mip range if already queued
            for (int i = 0; i < s_PendingCount; i++)
            {
                if (!s_PendingQueue[i].Key.Equals(req.Key))
                    continue;

                if (req.Priority < s_PendingQueue[i].Priority
                    || (req.Priority == s_PendingQueue[i].Priority && req.LookaheadDistance < s_PendingQueue[i].LookaheadDistance))
                {
                    s_PendingQueue[i].Priority = req.Priority;
                    s_PendingQueue[i].LookaheadDistance = req.LookaheadDistance;
                }

                if (req.RequestedMinMip < s_PendingQueue[i].RequestedMinMip)
                    s_PendingQueue[i].RequestedMinMip = req.RequestedMinMip;
                if (req.RequestedMaxMip > s_PendingQueue[i].RequestedMaxMip)
                    s_PendingQueue[i].RequestedMaxMip = req.RequestedMaxMip;

                s_PendingQueue[i].FilePath = req.FilePath;
                s_PendingQueue[i].Header = req.Header;
                s_PendingQueue[i].Entry = req.Entry;
                s_PendingQueue[i].MipSlices = req.MipSlices;
                s_PendingQueue[i].MipLevelCount = req.MipLevelCount;
                return true;
            }

            if (s_PendingCount < PendingQueueCapacity)
            {
                s_PendingQueue[s_PendingCount++] = req;
                return true;
            }

            // Queue is full: locate lowest-priority / farthest-lookahead entry to evict
            int worstIdx = 0;
            for (int i = 1; i < s_PendingCount; i++)
            {
                if (IsLowerPriorityForEviction(in s_PendingQueue[i], in s_PendingQueue[worstIdx]))
                    worstIdx = i;
            }

            // Only evict if incoming request strictly outranks the worst queued entry
            bool incomingOutranksWorst = req.Priority < s_PendingQueue[worstIdx].Priority
                || (req.Priority == s_PendingQueue[worstIdx].Priority && req.LookaheadDistance < s_PendingQueue[worstIdx].LookaheadDistance);

            if (incomingOutranksWorst)
            {
                if (s_PendingQueue[worstIdx].Priority == AsyncReadPriority.Lookahead)
                    s_TotalDroppedPrefetches++;
                s_PendingQueue[worstIdx] = req;
                return true;
            }

            if (req.Priority == AsyncReadPriority.Lookahead)
                s_TotalDroppedPrefetches++;
            return false;
        }

        private static bool TryDequeueHighestPriorityPending(out PendingAsyncReadRequest best)
        {
            if (s_PendingCount <= 0)
            {
                best = default;
                return false;
            }

            int bestIdx = 0;
            for (int i = 1; i < s_PendingCount; i++)
            {
                if (IsHigherPriority(in s_PendingQueue[i], in s_PendingQueue[bestIdx]))
                    bestIdx = i;
            }

            best = s_PendingQueue[bestIdx];
            int lastIdx = --s_PendingCount;
            if (bestIdx != lastIdx)
                s_PendingQueue[bestIdx] = s_PendingQueue[lastIdx];
            s_PendingQueue[lastIdx] = default;
            return true;
        }

        private static void PumpPendingAsyncReads()
        {
            if (s_PendingCount <= 0 || s_AsyncSlots == null)
                return;

            for (int i = 0; i < s_AsyncSlots.Length && s_PendingCount > 0; i++)
            {
                var slot = s_AsyncSlots[i];
                if (slot == null || Volatile.Read(ref slot.State) != SlotStateIdle)
                    continue;

                if (!TryDequeueHighestPriorityPending(out var req))
                    break;

                DispatchToIdleSlot(slot, in req);
            }
        }

        private static void DispatchToIdleSlot(AsyncReadSlot slot, in PendingAsyncReadRequest req)
        {
            slot.Key = req.Key;
            slot.FilePath = req.FilePath;
            slot.Header = req.Header;
            slot.Entry = req.Entry;
            slot.MipSlices = req.MipSlices;
            slot.MipLevelCount = req.MipLevelCount;
            slot.RequestedMinMip = req.RequestedMinMip;
            slot.RequestedMaxMip = req.RequestedMaxMip;
            slot.ActiveBrickCount = 0;
            slot.DiskBytesRead = 0;
            Volatile.Write(ref slot.CancelFlag, 0);

            if (Interlocked.CompareExchange(ref slot.State, SlotStateReading, SlotStateIdle) == SlotStateIdle)
                ThreadPool.QueueUserWorkItem(s_AsyncReadWorkerDelegate, slot);
        }

        private static void ClearPendingQueue()
        {
            for (int i = 0; i < s_PendingCount; i++)
                s_PendingQueue[i] = default;
            s_PendingCount = 0;
        }

        private static void PurgePendingQueueForAsset(EntityId assetId)
        {
            int i = 0;
            while (i < s_PendingCount)
            {
                if (s_PendingQueue[i].Key.AssetId == assetId)
                {
                    int lastIdx = --s_PendingCount;
                    if (i != lastIdx)
                        s_PendingQueue[i] = s_PendingQueue[lastIdx];
                    s_PendingQueue[lastIdx] = default;
                }
                else
                {
                    i++;
                }
            }
        }

        private static FileStream GetOrOpenSlotStreamLocked(AsyncReadSlot slot, EntityId assetId, string filePath)
        {
            if (slot.StreamCache.TryGetValue(assetId, out var cached))
            {
                if (cached.Stream != null && cached.Stream.CanRead && string.Equals(cached.FilePath, filePath, StringComparison.Ordinal))
                    return cached.Stream;

                cached.Stream?.Dispose();
                slot.StreamCache.Remove(assetId);
            }

            var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            slot.StreamCache[assetId] = new CachedWorkerStream
            {
                FilePath = filePath,
                Stream = fs
            };
            return fs;
        }

        private static void DisposeAllSlotStreamsLocked(AsyncReadSlot slot)
        {
            if (slot.StreamCache.Count == 0)
                return;

            foreach (var kvp in slot.StreamCache)
                kvp.Value.Stream?.Dispose();
            slot.StreamCache.Clear();
        }

        private static void DisposeAllAsyncSlotStreams()
        {
            if (s_AsyncSlots == null)
                return;

            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var slot = s_AsyncSlots[i];
                if (slot == null)
                    continue;
                lock (slot.StreamLock)
                {
                    DisposeAllSlotStreamsLocked(slot);
                }
            }
        }

        private static void AsyncReadWorker(object stateObj)
        {
            var slot = (AsyncReadSlot)stateObj;
            lock (slot.StreamLock)
            {
                if (Volatile.Read(ref slot.CancelFlag) != 0)
                {
                    Interlocked.CompareExchange(ref slot.State, SlotStateFailed, SlotStateReading);
                    return;
                }

                try
                {
                    var fs = GetOrOpenSlotStreamLocked(slot, slot.Key.AssetId, slot.FilePath);
                    bool ok = VividSparseVolumeFormat.ReadFrameMipRangeIntoBuffers(
                        fs,
                        slot.Header,
                        slot.Entry,
                        slot.MipSlices,
                        slot.Key.FrameIndex,
                        slot.RequestedMinMip,
                        slot.RequestedMaxMip,
                        ref slot.CompressedScratch,
                        ref slot.UncompressedScratch,
                        ref slot.PageCoords,
                        ref slot.BrickVoxels,
                        out int count,
                        out int diskBytes);
                    slot.ActiveBrickCount = count;
                    slot.DiskBytesRead = diskBytes;
                    int nextState = (ok && Volatile.Read(ref slot.CancelFlag) == 0) ? SlotStateReady : SlotStateFailed;
                    Interlocked.CompareExchange(ref slot.State, nextState, SlotStateReading);
                }
                catch
                {
                    if (slot.StreamCache.TryGetValue(slot.Key.AssetId, out var broken))
                    {
                        broken.Stream?.Dispose();
                        slot.StreamCache.Remove(slot.Key.AssetId);
                    }
                    Interlocked.CompareExchange(ref slot.State, SlotStateFailed, SlotStateReading);
                }
            }
        }

        private static void DrainCompletedAsyncReads(CommandBuffer cmd, int currentFrame)
        {
            if (s_AsyncSlots == null)
                return;

            bool freedAnySlot = false;
            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var slot = s_AsyncSlots[i];
                if (slot == null)
                    continue;

                int state = Volatile.Read(ref slot.State);
                if (state == SlotStateReady)
                {
                    bool wasUpgrade = s_ResidentFrames.ContainsKey(slot.Key);
                    s_TotalAsyncDiskBytesRead += slot.DiskBytesRead;
                    CommitMipsToTilePool(
                        cmd,
                        slot.Key,
                        slot.MipLevelCount,
                        slot.RequestedMinMip,
                        slot.RequestedMaxMip,
                        slot.PageCoords,
                        slot.BrickVoxels,
                        slot.ActiveBrickCount,
                        currentFrame);
                    if (wasUpgrade)
                        s_TotalAsyncUpgradesCompleted++;
                    if (Interlocked.CompareExchange(ref slot.State, SlotStateIdle, SlotStateReady) == SlotStateReady)
                        freedAnySlot = true;
                }
                else if (state == SlotStateFailed)
                {
                    if (Interlocked.CompareExchange(ref slot.State, SlotStateIdle, SlotStateFailed) == SlotStateFailed)
                        freedAnySlot = true;
                }
            }

            if (freedAnySlot && s_PendingCount > 0)
                PumpPendingAsyncReads();
        }

        private static void EnsureFreePoolCapacity(int neededBricks, int currentFrame, FrameCacheKey protectedKey)
        {
            // Stage 1: Reclaim unneeded finer Mips from resident frames before evicting whole frames
            if (s_FreePoolIndices.Count < neededBricks)
            {
                for (int i = 0; i < s_ResidentList.Count && s_FreePoolIndices.Count < neededBricks; i++)
                {
                    var candidate = s_ResidentList[i];
                    if (candidate.Key.Equals(protectedKey))
                        continue;
                    int demandMinMip = candidate.LastUsedFrame == currentFrame
                        ? candidate.CurrentFrameMinRequestedMip
                        : candidate.LastRequestedMinMip;
                    if (candidate.ResidentMinMip < demandMinMip)
                        TrimEntryFinerMips(candidate, demandMinMip);
                }
            }

            // Stage 2: Evict least-recently-used resident frames
            while (s_FreePoolIndices.Count < neededBricks && s_ResidentList.Count > 0)
            {
                int lruIndex = -1;
                int oldestFrame = int.MaxValue;
                for (int i = 0; i < s_ResidentList.Count; i++)
                {
                    if (s_ResidentList[i].Key.Equals(protectedKey))
                        continue;
                    if (s_ResidentList[i].LastUsedFrame < oldestFrame)
                    {
                        oldestFrame = s_ResidentList[i].LastUsedFrame;
                        lruIndex = i;
                    }
                }

                if (lruIndex < 0)
                    break;

                var victim = s_ResidentList[lruIndex];
                ReleaseFrameBricks(victim);
                s_ResidentFrames.Remove(victim.Key);
                s_ResidentList.RemoveAt(lruIndex);
            }
        }

        private static void ReleaseFrameBricks(ResidentFrameEntry entry)
        {
            if (entry?.Mips == null)
                return;
            for (int m = 0; m < entry.Mips.Length; m++)
            {
                var mipData = entry.Mips[m];
                if (mipData?.PoolIndices == null)
                    continue;
                for (int i = 0; i < mipData.PoolIndices.Length; i++)
                    s_FreePoolIndices.Push(mipData.PoolIndices[i]);
                mipData.Reset();
            }
            entry.TotalResidentBricks = 0;
            entry.ResidentMinMip = entry.MipLevelCount;
        }

        private static uint PoolIndexToPackedCoord(int poolIndex)
        {
            int x = poolIndex % PoolBricksX;
            int rem = poolIndex / PoolBricksX;
            int y = rem % PoolBricksY;
            int z = rem / PoolBricksY;
            return VividSparseVolumeFormat.PackPageCoord(x, y, z, 0);
        }

        private static bool TryGetOrOpenStream(VividSparseVolumeAsset asset, out StreamFileState state)
        {
            var id = asset.GetEntityId();
            if (s_OpenStreams.TryGetValue(id, out state) && state != null && state.Valid)
                return true;

            var fullPath = asset.ResolveStreamFullPath();
            if (!VividSparseVolumeFormat.TryReadHeaderAndDirectory(fullPath, out var header, out var directory, out var mipSlices))
            {
                state = null;
                return false;
            }

            state?.Dispose();
            state = new StreamFileState
            {
                FilePath = fullPath,
                Header = header,
                MipLevelCount = VividSparseVolumeFormat.GetMipLevelCount(header),
                Directory = directory,
                MipSlices = mipSlices,
                SyncStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read),
                Valid = true
            };
            s_OpenStreams[id] = state;
            return true;
        }

        private static void EnsureNullTileCleared(CommandBuffer cmd)
        {
            if (s_NullTileCleared || s_PhysicalTilePool == null || !IsReady)
                return;

            cmd.SetComputeTextureParam(s_UploadCompute, s_ClearNullTileKernel, RwSvtPhysicalTileDataId, s_PhysicalTilePool);
            cmd.DispatchCompute(s_UploadCompute, s_ClearNullTileKernel, 3, 3, 3);
            s_NullTileCleared = true;
        }

        private static void EnsureAsyncSlots()
        {
            int targetCount = Mathf.Clamp(s_ConfiguredAsyncWorkerSlotCount, MinAsyncWorkerSlots, MaxAsyncWorkerSlots);
            if (s_AsyncSlots != null && s_AsyncSlots.Length == targetCount)
            {
                for (int i = 0; i < s_AsyncSlots.Length; i++)
                    s_AsyncSlots[i] ??= new AsyncReadSlot();
                return;
            }

            DisposeAllAsyncSlotStreams();
            s_AsyncSlots = new AsyncReadSlot[targetCount];
            for (int i = 0; i < targetCount; i++)
                s_AsyncSlots[i] = new AsyncReadSlot();
        }

        internal static int ActiveCachedWorkerStreamCount
        {
            get
            {
                if (s_AsyncSlots == null)
                    return 0;
                int total = 0;
                for (int i = 0; i < s_AsyncSlots.Length; i++)
                {
                    var slot = s_AsyncSlots[i];
                    if (slot == null)
                        continue;
                    lock (slot.StreamLock)
                    {
                        total += slot.StreamCache.Count;
                    }
                }
                return total;
            }
        }

        internal static bool EnqueuePendingForTesting(
            EntityId assetId,
            int frameIndex,
            int minMip,
            int maxMip,
            AsyncReadPriority priority,
            byte lookaheadDistance)
        {
            var req = new PendingAsyncReadRequest
            {
                Key = new FrameCacheKey(assetId, frameIndex),
                RequestedMinMip = minMip,
                RequestedMaxMip = maxMip,
                Priority = priority,
                LookaheadDistance = lookaheadDistance,
                Sequence = ++s_PendingSequence
            };
            return EnqueuePendingRequest(in req);
        }

        internal static bool TryDequeueHighestPriorityPendingForTesting(
            out EntityId assetId,
            out int frameIndex,
            out int minMip,
            out int maxMip,
            out AsyncReadPriority priority,
            out byte lookaheadDistance)
        {
            if (TryDequeueHighestPriorityPending(out var req))
            {
                assetId = req.Key.AssetId;
                frameIndex = req.Key.FrameIndex;
                minMip = req.RequestedMinMip;
                maxMip = req.RequestedMaxMip;
                priority = req.Priority;
                lookaheadDistance = req.LookaheadDistance;
                return true;
            }

            assetId = default;
            frameIndex = -1;
            minMip = 0;
            maxMip = 0;
            priority = AsyncReadPriority.Lookahead;
            lookaheadDistance = 0;
            return false;
        }

        internal static void ClearPendingQueueForTesting()
        {
            ClearPendingQueue();
        }

        internal static bool QueueFileReadForTesting(
            EntityId assetId,
            string filePath,
            int frameIndex,
            AsyncReadPriority priority = AsyncReadPriority.UrgentFrameA,
            byte lookaheadDistance = 0)
        {
            if (!VividSparseVolumeFormat.TryReadHeaderAndDirectory(filePath, out var header, out var directory, out var mipSlices))
                return false;
            if (frameIndex < 0 || frameIndex >= directory.Length)
                return false;

            EnsureAsyncSlots();
            int mipCount = VividSparseVolumeFormat.GetMipLevelCount(header);
            var key = new FrameCacheKey(assetId, frameIndex);
            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var s = s_AsyncSlots[i];
                if (s != null && Volatile.Read(ref s.State) != SlotStateIdle && s.Key.Equals(key))
                    return true;
            }

            var req = new PendingAsyncReadRequest
            {
                Key = key,
                FilePath = filePath,
                Header = header,
                Entry = directory[frameIndex],
                MipSlices = mipSlices,
                MipLevelCount = mipCount,
                RequestedMinMip = 0,
                RequestedMaxMip = Mathf.Max(mipCount - 1, 0),
                Priority = priority,
                LookaheadDistance = lookaheadDistance,
                Sequence = ++s_PendingSequence
            };
            EnqueuePendingRequest(in req);
            PumpPendingAsyncReads();
            return true;
        }

        internal static bool WaitAndRecycleCompletedWorkersForTesting(int timeoutMs, out int completedReads)
        {
            completedReads = 0;
            if (s_AsyncSlots == null)
                return true;

            int waited = 0;
            while (waited < timeoutMs)
            {
                bool anyReading = false;
                for (int i = 0; i < s_AsyncSlots.Length; i++)
                {
                    var slot = s_AsyncSlots[i];
                    if (slot == null)
                        continue;

                    int state = Volatile.Read(ref slot.State);
                    if (state == SlotStateReading)
                    {
                        anyReading = true;
                    }
                    else if (state == SlotStateReady)
                    {
                        s_TotalAsyncDiskBytesRead += slot.DiskBytesRead;
                        completedReads++;
                        Interlocked.CompareExchange(ref slot.State, SlotStateIdle, SlotStateReady);
                    }
                    else if (state == SlotStateFailed)
                    {
                        Interlocked.CompareExchange(ref slot.State, SlotStateIdle, SlotStateFailed);
                    }
                }

                if (s_PendingCount > 0)
                {
                    PumpPendingAsyncReads();
                    anyReading = true;
                }

                if (!anyReading && s_PendingCount == 0)
                    return true;

                Thread.Sleep(2);
                waited += 2;
            }

            return false;
        }

        private static void EnsureFreePoolInitialized()
        {
            if (s_FreePoolIndices.Count > 0 || s_ResidentFrames.Count > 0)
                return;

            // Index 0 is permanently reserved as UE Null Tile (0,0,0)
            for (int i = TotalPoolBricks - 1; i >= 1; i--)
                s_FreePoolIndices.Push(i);
        }

        private static void EnsureGpuResources()
        {
            if (s_PhysicalTilePool == null || !s_PhysicalTilePool.IsCreated())
            {
                DestroyRT(ref s_PhysicalTilePool);
                var size = PhysicalAtlasTexelSize;
                s_PhysicalTilePool = new RenderTexture(size.x, size.y, 0)
                {
                    name = "VividSVTPhysicalTilePool",
                    hideFlags = HideFlags.HideAndDontSave,
                    dimension = TextureDimension.Tex3D,
                    volumeDepth = size.z,
                    graphicsFormat = GraphicsFormat.R16G16_SFloat,
                    enableRandomWrite = true,
                    useMipMap = false,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                s_PhysicalTilePool.Create();
                s_NullTileCleared = false;
            }

            if (s_UploadPageCoordsBuffer == null || !s_UploadPageCoordsBuffer.IsValid())
            {
                ReleaseBuffer(ref s_UploadPageCoordsBuffer);
                s_UploadPageCoordsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, TotalPoolBricks, sizeof(uint))
                {
                    name = "VividSVTUploadPageCoords"
                };
            }

            if (s_UploadPhysCoordsBuffer == null || !s_UploadPhysCoordsBuffer.IsValid())
            {
                ReleaseBuffer(ref s_UploadPhysCoordsBuffer);
                s_UploadPhysCoordsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, TotalPoolBricks, sizeof(uint))
                {
                    name = "VividSVTUploadPhysCoords"
                };
            }

            if (s_UploadBrickVoxelsBuffer == null || !s_UploadBrickVoxelsBuffer.IsValid())
            {
                ReleaseBuffer(ref s_UploadBrickVoxelsBuffer);
                s_UploadBrickVoxelsBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    MaxUploadBricksPerDispatch * VividSparseVolumeFormat.VoxelsPerPaddedBrick,
                    sizeof(uint))
                {
                    name = "VividSVTUploadBrickVoxels"
                };
            }
        }

        private static void PruneStaleComponentsIfNeeded(int currentFrame)
        {
            if (currentFrame - s_LastPruneFrame < 120 || s_ComponentStates.Count == 0)
                return;

            s_LastPruneFrame = currentFrame;
            s_StaleCompIds.Clear();

            foreach (var kvp in s_ComponentStates)
            {
                if (currentFrame - kvp.Value.LastTouchedFrame > 180)
                    s_StaleCompIds.Add(kvp.Key);
            }

            for (int i = 0; i < s_StaleCompIds.Count; i++)
            {
                var id = s_StaleCompIds[i];
                if (s_ComponentStates.TryGetValue(id, out var st))
                {
                    st.Dispose();
                    s_ComponentStates.Remove(id);
                }
            }
        }

        private static RenderTexture CreatePageTableRT(Vector3Int texPageDims, int mipLevelCount, string name)
        {
            int clampedMips = Mathf.Clamp(mipLevelCount, 1, VividSparseVolumeFormat.MaxMipLevels);
            var desc = new RenderTextureDescriptor(texPageDims.x, texPageDims.y, GraphicsFormat.R32_UInt, 0, clampedMips)
            {
                dimension = TextureDimension.Tex3D,
                volumeDepth = texPageDims.z,
                enableRandomWrite = true,
                useMipMap = clampedMips > 1,
                autoGenerateMips = false,
                msaaSamples = 1
            };
            var rt = new RenderTexture(desc)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        private static int FindKernel(ComputeShader shader, string name)
        {
            return shader != null && shader.HasKernel(name) ? shader.FindKernel(name) : -1;
        }

        private static void DestroyRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                CoreUtils.Destroy(rt);
                rt = null;
            }
        }

        private static void ReleaseBuffer(ref GraphicsBuffer buf)
        {
            if (buf != null)
            {
                buf.Release();
                buf = null;
            }
        }
    }
}
