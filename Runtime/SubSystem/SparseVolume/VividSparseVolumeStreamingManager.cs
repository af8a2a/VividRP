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

        private const int AsyncWorkerSlots = 2;
        private const int PrefetchLookaheadFrames = 2;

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

        private sealed class ResidentFrameEntry
        {
            public FrameCacheKey Key;
            public int BrickCount;
            public uint[] PageCoords;
            public uint[] PhysCoords;
            public int[] PoolIndices;
            public int LastUsedFrame;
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

        private sealed class AsyncReadSlot
        {
            public volatile int State; // 0 = Idle, 1 = Reading, 2 = Ready, 3 = Failed
            public FrameCacheKey Key;
            public string FilePath;
            public VividSparseVolumeFormat.FileHeader Header;
            public VividSparseVolumeFormat.FrameDirectoryEntry Entry;
            public byte[] CompressedScratch;
            public byte[] UncompressedScratch;
            public uint[] PageCoords;
            public uint[] BrickVoxels;
            public int ActiveBrickCount;
        }

        private static readonly Dictionary<EntityId, StreamFileState> s_OpenStreams = new(16);
        private static readonly Dictionary<FrameCacheKey, ResidentFrameEntry> s_ResidentFrames = new(64);
        private static readonly List<ResidentFrameEntry> s_ResidentList = new(64);
        private static readonly Dictionary<EntityId, ComponentPageTableState> s_ComponentStates = new(16);
        private static readonly List<EntityId> s_StaleCompIds = new(16);
        private static readonly Stack<int> s_FreePoolIndices = new(TotalPoolBricks);
        private static readonly AsyncReadSlot[] s_AsyncSlots = new AsyncReadSlot[AsyncWorkerSlots];
        private static readonly WaitCallback s_AsyncReadWorkerDelegate = AsyncReadWorker;

        private static byte[] s_SyncCompressedScratch;
        private static byte[] s_SyncUncompressedScratch;
        private static uint[] s_SyncPageCoordsScratch;
        private static uint[] s_SyncBrickVoxelsScratch;
        private static readonly uint[] s_ChunkPageScratch = new uint[MaxUploadBricksPerDispatch];
        private static readonly uint[] s_ChunkPhysScratch = new uint[MaxUploadBricksPerDispatch];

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

        public static int ResidentBrickCount => UsablePoolBricks - s_FreePoolIndices.Count;
        public static int ResidentFrameCount => s_ResidentFrames.Count;
        public static RenderTexture PhysicalTilePool => s_PhysicalTilePool;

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
            s_Initialized = true;
        }

        public static void Deinitialize()
        {
            // Wait briefly for any active background I/O worker before closing files/buffers
            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var slot = s_AsyncSlots[i];
                if (slot == null)
                    continue;
                int spin = 0;
                while (slot.State == 1 && spin < 200)
                {
                    Thread.Sleep(2);
                    spin++;
                }
                slot.State = 0;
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
        }

        /// <summary>
        /// Invalidates cached streams and resident bricks for an asset (call after re-baking/re-importing in Editor).
        /// </summary>
        public static void InvalidateAsset(VividSparseVolumeAsset asset)
        {
            if (asset == null)
                return;

            var assetId = asset.GetEntityId();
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
        /// Ensures required frames for <paramref name="component"/> are resident in the GPU tile pool,
        /// updates its dual <c>R32_UInt</c> page tables when frame indices change, schedules async prefetch
        /// for upcoming frames, and outputs ready-to-bind GPU resources.
        /// Zero managed allocations on steady-state cache hits.
        /// </summary>
        public static bool TryPrepareRenderBinding(
            CommandBuffer cmd,
            VividSparseVolumeComponent component,
            out SvtRenderBinding binding,
            bool allowSyncLoad = true)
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

            int currentFrame = Time.frameCount;
            component.AdvancePlaybackIfNeeded(currentFrame);

            // 1. Drain any completed async background reads into the GPU tile pool first
            DrainCompletedAsyncReads(cmd, currentFrame);

            var asset = component.asset;
            var assetId = asset.GetEntityId();
            if (!TryGetOrOpenStream(asset, out var streamState))
                return false;

            component.ResolveFrameIndices(out int frameA, out int frameB, out float blendAlpha);
            frameA = Mathf.Clamp(frameA, 0, streamState.Header.FrameCount - 1);
            frameB = Mathf.Clamp(frameB, 0, streamState.Header.FrameCount - 1);
            bool needFrameB = frameB != frameA && blendAlpha > 1e-4f;

            // 2. Ensure Frame A is resident (sync fallback on cache miss so frame 0 / scrubbing is instant)
            var entryA = EnsureFrameResident(cmd, assetId, streamState, frameA, currentFrame, allowSyncLoad);
            if (entryA == null)
                return false;

            // 3. Ensure Frame B is resident if temporal blending is active
            ResidentFrameEntry entryB = null;
            if (needFrameB)
            {
                entryB = EnsureFrameResident(cmd, assetId, streamState, frameB, currentFrame, allowSyncLoad);
                if (entryB == null)
                {
                    needFrameB = false;
                    blendAlpha = 0.0f;
                }
            }

            // 4. Schedule async prefetch for upcoming frames (N+1, N+2) while playing
            if (component.isPlaying && streamState.Header.FrameCount > 1)
            {
                int dir = component.playbackSpeed >= 0.0f ? 1 : -1;
                int baseFrame = needFrameB ? frameB : frameA;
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
                    QueueAsyncPrefetch(assetId, streamState, nextF);
                }
            }

            // 5. Ensure per-component PageTableA / PageTableB match bound resident frames
            var compId = component.GetEntityId();
            if (!s_ComponentStates.TryGetValue(compId, out var compState))
            {
                compState = new ComponentPageTableState();
                s_ComponentStates[compId] = compState;
            }

            var pageRes = new Vector3Int(
                Mathf.Max(streamState.Header.PageResX, 1),
                Mathf.Max(streamState.Header.PageResY, 1),
                Mathf.Max(streamState.Header.PageResZ, 1));
            int mipLevelCount = Mathf.Clamp(streamState.MipLevelCount, 1, VividSparseVolumeFormat.MaxMipLevels);
            int highestMipLevel = Mathf.Max(mipLevelCount - 1, 0);
            compState.EnsureTextures(pageRes, mipLevelCount);
            compState.LastTouchedFrame = currentFrame;

            if (compState.BoundAssetId != assetId || compState.BoundFrameA != frameA || compState.BoundVersionA != entryA.Version)
            {
                UpdatePageTableTexture(cmd, compState.PageTableA, compState.TexturePageDims, mipLevelCount, entryA);
                compState.BoundAssetId = assetId;
                compState.BoundFrameA = frameA;
                compState.BoundVersionA = entryA.Version;
            }

            if (needFrameB && entryB != null)
            {
                if (compState.BoundAssetId != assetId || compState.BoundFrameB != frameB || compState.BoundVersionB != entryB.Version)
                {
                    UpdatePageTableTexture(cmd, compState.PageTableB, compState.TexturePageDims, mipLevelCount, entryB);
                    compState.BoundFrameB = frameB;
                    compState.BoundVersionB = entryB.Version;
                }
            }

            binding = new SvtRenderBinding
            {
                Valid = true,
                PageTableA = compState.PageTableA,
                PageTableB = needFrameB ? compState.PageTableB : compState.PageTableA,
                PhysicalTileData = s_PhysicalTilePool,
                ConstantBuffer = VividSparseVolumeCB.Create(
                    pageRes,
                    PhysicalAtlasTexelSize,
                    frameA,
                    needFrameB,
                    blendAlpha,
                    highestMipLevel: highestMipLevel),
                FrameA = frameA,
                FrameB = needFrameB ? frameB : frameA,
                ActiveBricksA = entryA.BrickCount,
                ActiveBricksB = needFrameB && entryB != null ? entryB.BrickCount : entryA.BrickCount,
                MipLevelCount = mipLevelCount,
                HighestMipLevel = highestMipLevel
            };

            PruneStaleComponentsIfNeeded(currentFrame);
            return true;
        }

        private static ResidentFrameEntry EnsureFrameResident(
            CommandBuffer cmd,
            EntityId assetId,
            StreamFileState streamState,
            int frameIndex,
            int currentFrame,
            bool allowSyncLoad)
        {
            var key = new FrameCacheKey(assetId, frameIndex);
            if (s_ResidentFrames.TryGetValue(key, out var existing))
            {
                existing.LastUsedFrame = currentFrame;
                return existing;
            }

            if (!allowSyncLoad)
            {
                QueueAsyncPrefetch(assetId, streamState, frameIndex);
                return null;
            }

            var entry = streamState.Directory[frameIndex];
            if (!VividSparseVolumeFormat.ReadFrameIntoBuffers(
                    streamState.SyncStream,
                    streamState.Header,
                    entry,
                    ref s_SyncCompressedScratch,
                    ref s_SyncUncompressedScratch,
                    ref s_SyncPageCoordsScratch,
                    ref s_SyncBrickVoxelsScratch,
                    out int activeBrickCount))
            {
                return null;
            }

            return CommitFrameToTilePool(cmd, key, s_SyncPageCoordsScratch, s_SyncBrickVoxelsScratch, activeBrickCount, currentFrame);
        }

        private static ResidentFrameEntry CommitFrameToTilePool(
            CommandBuffer cmd,
            FrameCacheKey key,
            uint[] srcPageCoords,
            uint[] srcBrickVoxels,
            int brickCount,
            int currentFrame)
        {
            if (s_ResidentFrames.TryGetValue(key, out var already))
            {
                already.LastUsedFrame = currentFrame;
                return already;
            }

            int clampedCount = Mathf.Min(brickCount, UsablePoolBricks);
            EnsureFreePoolCapacity(clampedCount, currentFrame);
            clampedCount = Mathf.Min(clampedCount, s_FreePoolIndices.Count);

            var entry = new ResidentFrameEntry
            {
                Key = key,
                BrickCount = clampedCount,
                PageCoords = clampedCount > 0 ? new uint[clampedCount] : Array.Empty<uint>(),
                PhysCoords = clampedCount > 0 ? new uint[clampedCount] : Array.Empty<uint>(),
                PoolIndices = clampedCount > 0 ? new int[clampedCount] : Array.Empty<int>(),
                LastUsedFrame = currentFrame,
                Version = s_NextFrameVersion++
            };

            for (int i = 0; i < clampedCount; i++)
            {
                int poolIdx = s_FreePoolIndices.Pop();
                entry.PoolIndices[i] = poolIdx;
                entry.PageCoords[i] = srcPageCoords[i];
                entry.PhysCoords[i] = PoolIndexToPackedCoord(poolIdx);
            }

            if (clampedCount > 0)
            {
                using (new ProfilingScope(cmd, s_UploadSampler))
                {
                    int offset = 0;
                    while (offset < clampedCount)
                    {
                        int chunk = Mathf.Min(MaxUploadBricksPerDispatch, clampedCount - offset);
                        Array.Copy(entry.PageCoords, offset, s_ChunkPageScratch, 0, chunk);
                        Array.Copy(entry.PhysCoords, offset, s_ChunkPhysScratch, 0, chunk);

                        cmd.SetBufferData(s_UploadPageCoordsBuffer, s_ChunkPageScratch, 0, 0, chunk);
                        cmd.SetBufferData(s_UploadPhysCoordsBuffer, s_ChunkPhysScratch, 0, 0, chunk);
                        cmd.SetBufferData(
                            s_UploadBrickVoxelsBuffer,
                            srcBrickVoxels,
                            offset * VividSparseVolumeFormat.VoxelsPerPaddedBrick,
                            0,
                            chunk * VividSparseVolumeFormat.VoxelsPerPaddedBrick);

                        cmd.SetComputeIntParams(s_UploadCompute, SvtUploadParamsId, chunk, 0, 0, 0);
                        cmd.SetComputeBufferParam(s_UploadCompute, s_UploadBricksKernel, SvtUploadPhysCoordsId, s_UploadPhysCoordsBuffer);
                        cmd.SetComputeBufferParam(s_UploadCompute, s_UploadBricksKernel, SvtUploadBrickVoxelsId, s_UploadBrickVoxelsBuffer);
                        cmd.SetComputeTextureParam(s_UploadCompute, s_UploadBricksKernel, RwSvtPhysicalTileDataId, s_PhysicalTilePool);
                        // Each 18x18x18 brick = 3x3x3 groups of 6x6x6 threads (100% active lanes)
                        cmd.DispatchCompute(s_UploadCompute, s_UploadBricksKernel, chunk * 3, 3, 3);

                        offset += chunk;
                    }
                }
            }

            s_ResidentFrames[key] = entry;
            s_ResidentList.Add(entry);
            return entry;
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
                bool hasBricks = entry != null && entry.BrickCount > 0;
                int brickCount = hasBricks ? entry.BrickCount : 0;

                // Upload all frame page/phys coords once in CommandBuffer order (capacity = TotalPoolBricks)
                if (hasBricks)
                {
                    cmd.SetBufferData(s_UploadPageCoordsBuffer, entry.PageCoords, 0, 0, brickCount);
                    cmd.SetBufferData(s_UploadPhysCoordsBuffer, entry.PhysCoords, 0, 0, brickCount);
                }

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

                    if (!hasBricks)
                        continue;

                    cmd.SetComputeIntParams(s_UploadCompute, SvtUploadParamsId, brickCount, mip, 0, 0);
                    cmd.SetComputeBufferParam(s_UploadCompute, s_WritePageTableKernel, SvtUploadPageCoordsId, s_UploadPageCoordsBuffer);
                    cmd.SetComputeBufferParam(s_UploadCompute, s_WritePageTableKernel, SvtUploadPhysCoordsId, s_UploadPhysCoordsBuffer);
                    cmd.SetComputeTextureParam(s_UploadCompute, s_WritePageTableKernel, RwSvtPageTableId, pageTable, mip);
                    cmd.DispatchCompute(s_UploadCompute, s_WritePageTableKernel, CoreUtils.DivRoundUp(brickCount, 64), 1, 1);
                }
            }
        }

        private static void QueueAsyncPrefetch(EntityId assetId, StreamFileState streamState, int frameIndex)
        {
            var key = new FrameCacheKey(assetId, frameIndex);
            if (s_ResidentFrames.ContainsKey(key))
                return;

            // Check if already queued/reading
            AsyncReadSlot idleSlot = null;
            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var s = s_AsyncSlots[i];
                if (s.State != 0 && s.Key.Equals(key))
                    return;
                if (s.State == 0 && idleSlot == null)
                    idleSlot = s;
            }

            if (idleSlot == null)
                return;

            idleSlot.Key = key;
            idleSlot.FilePath = streamState.FilePath;
            idleSlot.Header = streamState.Header;
            idleSlot.Entry = streamState.Directory[frameIndex];
            idleSlot.ActiveBrickCount = 0;
            idleSlot.State = 1; // Reading
            ThreadPool.QueueUserWorkItem(s_AsyncReadWorkerDelegate, idleSlot);
        }

        private static void AsyncReadWorker(object stateObj)
        {
            var slot = (AsyncReadSlot)stateObj;
            try
            {
                using var fs = new FileStream(slot.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                bool ok = VividSparseVolumeFormat.ReadFrameIntoBuffers(
                    fs,
                    slot.Header,
                    slot.Entry,
                    ref slot.CompressedScratch,
                    ref slot.UncompressedScratch,
                    ref slot.PageCoords,
                    ref slot.BrickVoxels,
                    out int count);
                slot.ActiveBrickCount = count;
                slot.State = ok ? 2 : 3;
            }
            catch
            {
                slot.State = 3;
            }
        }

        private static void DrainCompletedAsyncReads(CommandBuffer cmd, int currentFrame)
        {
            for (int i = 0; i < s_AsyncSlots.Length; i++)
            {
                var slot = s_AsyncSlots[i];
                if (slot == null)
                    continue;

                if (slot.State == 2)
                {
                    CommitFrameToTilePool(cmd, slot.Key, slot.PageCoords, slot.BrickVoxels, slot.ActiveBrickCount, currentFrame);
                    slot.State = 0;
                }
                else if (slot.State == 3)
                {
                    slot.State = 0;
                }
            }
        }

        private static void EnsureFreePoolCapacity(int neededBricks, int currentFrame)
        {
            while (s_FreePoolIndices.Count < neededBricks && s_ResidentList.Count > 0)
            {
                // Evict least-recently-used resident frame
                int lruIndex = -1;
                int oldestFrame = int.MaxValue;
                for (int i = 0; i < s_ResidentList.Count; i++)
                {
                    if (s_ResidentList[i].LastUsedFrame < oldestFrame)
                    {
                        oldestFrame = s_ResidentList[i].LastUsedFrame;
                        lruIndex = i;
                    }
                }

                if (lruIndex < 0)
                    break;

                // Avoid thrashing frames actively used on this very same frame unless unavoidable
                if (oldestFrame == currentFrame && s_ResidentList.Count == 1)
                    break;

                var victim = s_ResidentList[lruIndex];
                ReleaseFrameBricks(victim);
                s_ResidentFrames.Remove(victim.Key);
                s_ResidentList.RemoveAt(lruIndex);
            }
        }

        private static void ReleaseFrameBricks(ResidentFrameEntry entry)
        {
            if (entry?.PoolIndices == null)
                return;
            for (int i = 0; i < entry.PoolIndices.Length; i++)
                s_FreePoolIndices.Push(entry.PoolIndices[i]);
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
            if (!VividSparseVolumeFormat.TryReadHeaderAndDirectory(fullPath, out var header, out var directory))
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
            for (int i = 0; i < s_AsyncSlots.Length; i++)
                s_AsyncSlots[i] ??= new AsyncReadSlot();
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
