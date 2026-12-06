using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven.Meshlets
{
    internal static class VividGlobalSdfClipmap
    {
        // Keep the resolution and level count in sync with GlobalSdf.hlsl.
        internal const int Resolution = 128;
        internal const int LevelCount = 3;
        internal const int RegionsPerLevel = 3;
        internal const int BrickShift = 3;
        internal const int BrickSize = 1 << BrickShift;
        internal const int StoredBrickSize = BrickSize + 1;
        internal const int BrickResolution = Resolution >> BrickShift;
        internal const int AtlasResolution = BrickResolution * StoredBrickSize;
        internal const int PagesPerSlice = BrickResolution * BrickResolution;
        internal const int PagesPerLevel = PagesPerSlice * BrickResolution;
        internal const int PageCount = LevelCount * PagesPerLevel;
        internal const float Band = 8f;
        internal const int MipFactor = 4;
        internal const int MipResolution = Resolution / MipFactor;
        internal const int MipPropagationSteps = 5;
        internal const int ThinBrickShift = 3;
        // An unaligned 128-cell window can span one extra brick on each axis.
        internal const int ThinBrickResolution = (Resolution >> ThinBrickShift) + 1;
        internal const int ThinBrickWordsPerLevel =
            (ThinBrickResolution * ThinBrickResolution * ThinBrickResolution + 31) / 32;
        internal const int ThinBrickWordCount = LevelCount * ThinBrickWordsPerLevel;
        internal const float DefaultVoxelSize = 0.125f;

        internal static readonly Dictionary<EntityId, VividGlobalSdfCameraState> s_CommittedStates = new();

        internal static void RecordCommittedState(Camera camera, VividGlobalSdfCameraState state)
        {
            if (camera == null || state == null || !state.Valid)
                return;

            s_CommittedStates[camera.GetEntityId()] = state;
        }

        internal static void UnregisterCommittedState(VividGlobalSdfCameraState state)
        {
            if (state == null || state.CommittedCameraId == EntityId.None)
                return;

            if (s_CommittedStates.TryGetValue(state.CommittedCameraId, out var existing)
                && ReferenceEquals(existing, state))
            {
                s_CommittedStates.Remove(state.CommittedCameraId);
            }
            state.CommittedCameraId = EntityId.None;
        }

        internal static bool TryGetCommittedState(Camera camera, out VividGlobalSdfCameraState state)
        {
            state = null;
            if (camera == null)
                return false;

            if (!s_CommittedStates.TryGetValue(camera.GetEntityId(), out var candidate)
                || candidate == null
                || !candidate.Valid
                || candidate.Pages == null
                || !candidate.Pages.IsValid())
            {
                return false;
            }

            state = candidate;
            return true;
        }

        internal struct Region
        {
            public int3 Min;
            public int3 Size;
        }

        internal static void MarkRequiredPages(IReadOnlyList<VividMeshSdfGpuScene.Node> nodes, int3 origin,
            float voxel, uint layerMask, bool[] required)
        {
            Array.Clear(required, 0, PagesPerLevel);
            int3 last = origin + Resolution - 1;
            // Leave a small margin for the CPU/GPU world-position and box-distance arithmetic.
            float band = (Band + 0.001f) * voxel;
            float3 windowMin = (float3)origin * voxel;
            float3 windowMax = (float3)last * voxel;
            for (int index = 0; index < nodes.Count;)
            {
                var node = nodes[index];
                float3 min = node.Min;
                float3 max = node.Max;
                if ((node.LayerMask & layerMask) == 0 || math.any(min - band > windowMax)
                    || math.any(max + band < windowMin))
                {
                    index = (int)node.EscapeIndex;
                    continue;
                }
                index++;
                if (node.LeafCount == 0)
                    continue;

                // Composition limits distances by BVH leaf bounds, which can enclose multiple instances.
                // The upper sample face belongs to this page as well as the next page.
                int3 firstBrick = (int3)math.max(origin, math.floor((min - band) / voxel) - 1) >> BrickShift;
                int3 lastBrick = (int3)math.min(last, math.ceil((max + band) / voxel)) >> BrickShift;
                for (int z = firstBrick.z; z <= lastBrick.z; z++)
                for (int y = firstBrick.y; y <= lastBrick.y; y++)
                for (int x = firstBrick.x; x <= lastBrick.x; x++)
                {
                    int3 brick = new int3(x, y, z);
                    int3 physical = brick & (BrickResolution - 1);
                    int page = physical.x + BrickResolution * physical.y + PagesPerSlice * physical.z;
                    if (required[page])
                        continue;
                    int3 cell = brick << BrickShift;
                    float3 sampleMin = (float3)math.max(origin, cell) * voxel;
                    float3 sampleMax = (float3)math.min(last, cell + BrickSize) * voxel;
                    float3 gap = math.max(0f, math.max(min - sampleMax, sampleMin - max));
                    required[page] = math.lengthsq(gap) <= band * band;
                }
            }
        }

        internal static int GetUpdateRegions(int3 previous, int3 next, bool reset, Region[] regions, int offset,
            int resolution = Resolution)
        {
            int3 end = next + resolution;
            int3 overlapMin = math.max(previous, next);
            int3 overlapMax = math.min(previous + resolution, end);
            if (reset || math.any(overlapMin >= overlapMax))
            {
                regions[offset] = new Region { Min = next, Size = new int3(resolution) };
                return 1;
            }

            // Restrict each subsequent slab to the overlap on axes already processed.
            int count = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                if (next[axis] == previous[axis])
                    continue;
                int3 slabMin = next;
                int3 slabMax = end;
                if (next[axis] > previous[axis])
                    slabMin[axis] = overlapMax[axis];
                else
                    slabMax[axis] = overlapMin[axis];
                regions[offset + count++] = new Region { Min = slabMin, Size = slabMax - slabMin };
                next[axis] = overlapMin[axis];
                end[axis] = overlapMax[axis];
            }
            return count;
        }
    }

    internal sealed class VividGlobalSdfCameraState : CameraRelativeState
    {
        private const int GrowthReserve = VividGlobalSdfClipmap.PagesPerSlice / 2;
        private static readonly uint[] s_EmptyThinBricks = new uint[VividGlobalSdfClipmap.ThinBrickWordCount];
        internal readonly RTHandle[] Textures = new RTHandle[VividGlobalSdfClipmap.LevelCount];
        internal readonly int3[] Origins = new int3[VividGlobalSdfClipmap.LevelCount];
        internal readonly Vector4[] CommittedLevels = new Vector4[VividGlobalSdfClipmap.LevelCount];
        internal readonly Vector4[] CommittedScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        internal EntityId CommittedCameraId;
        internal readonly int[] NewPageCounts = new int[VividGlobalSdfClipmap.LevelCount];
        internal readonly int[] NewPages = new int[VividGlobalSdfClipmap.PageCount];
        private readonly int[] m_Capacities = new int[VividGlobalSdfClipmap.LevelCount];
        private readonly uint[] m_Pages = new uint[VividGlobalSdfClipmap.PageCount];
        private readonly bool[] m_Required = new bool[VividGlobalSdfClipmap.PagesPerLevel];
        private readonly bool[] m_UsedSlots = new bool[VividGlobalSdfClipmap.PagesPerLevel];
        internal GraphicsBuffer Pages;
        internal GraphicsBuffer ThinBricks;
        internal RTHandle Mip;
        internal bool Valid;
        internal uint SceneRevision;
        internal int LayerMask;
        internal float BaseVoxelSize;

        internal void EnsureBuffers()
        {
            if (Pages == null || !Pages.IsValid())
            {
                Valid = false;
                Pages?.Dispose();
                Pages = new GraphicsBuffer(GraphicsBuffer.Target.Structured, VividGlobalSdfClipmap.PageCount,
                    sizeof(uint)) { name = "Global SDF Page Table" };
                Pages.SetData(m_Pages);
            }
            if (ThinBricks == null || !ThinBricks.IsValid())
            {
                Valid = false;
                ThinBricks?.Dispose();
                ThinBricks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, VividGlobalSdfClipmap.ThinBrickWordCount,
                    sizeof(uint)) { name = "Global SDF Thin Shell Bricks" };
                ThinBricks.SetData(s_EmptyThinBricks);
            }
        }

        internal void EnsureMip(GraphicsFormat format)
        {
            if (Mip?.rt != null && Mip.rt.IsCreated() && Mip.rt.graphicsFormat == format)
                return;
            Valid = false;
            Mip?.Release();
            const int size = VividGlobalSdfClipmap.MipResolution;
            Mip = RTHandles.Alloc(size, size, slices: size * VividGlobalSdfClipmap.LevelCount,
                dimension: TextureDimension.Tex3D, colorFormat: format, filterMode: FilterMode.Bilinear,
                enableRandomWrite: true, name: "Global SDF Coarse Mip");
        }

        internal bool UpdateResidency(int level, int3 origin, float voxel, uint layerMask, GraphicsFormat format,
            bool rebuild, VividMeshSdfGpuScene scene)
        {
            const int pagesPerLevel = VividGlobalSdfClipmap.PagesPerLevel;
            const int pagesPerSlice = VividGlobalSdfClipmap.PagesPerSlice;
            const int brickSize = VividGlobalSdfClipmap.StoredBrickSize;
            VividGlobalSdfClipmap.MarkRequiredPages(scene.BvhNodes, origin, voxel, layerMask, m_Required);
            int required = 0;
            for (int page = 0; page < pagesPerLevel; page++)
                if (m_Required[page])
                    required++;

            int capacity = m_Capacities[level];
            bool resized = required > capacity || (rebuild && required < capacity / 2);
            if (resized)
                capacity = required == 0 ? 0 : math.min(pagesPerLevel,
                    CoreUtils.DivRoundUp(required + GrowthReserve, pagesPerSlice) * pagesPerSlice);
            if (resized || Textures[level]?.rt == null || !Textures[level].rt.IsCreated() || Textures[level].rt.graphicsFormat != format)
            {
                int size = capacity == 0 ? brickSize : VividGlobalSdfClipmap.AtlasResolution;
                int depth = math.max(1, capacity / pagesPerSlice) * brickSize;
                Textures[level]?.Release();
                Textures[level] = RTHandles.Alloc(size, size, slices: depth, dimension: TextureDimension.Tex3D,
                    colorFormat: format, filterMode: FilterMode.Bilinear, enableRandomWrite: true,
                    name: "Global SDF Brick Atlas " + level);
                m_Capacities[level] = capacity;
                rebuild = true;
            }

            int offset = level * pagesPerLevel;
            Array.Clear(m_UsedSlots, 0, pagesPerLevel);
            bool changed = false;
            // Page entries are one-based. Zero means every sample has the positive band value.
            for (int page = 0; page < pagesPerLevel; page++)
            {
                uint slot = m_Pages[offset + page];
                if (slot == 0)
                    continue;
                if (!m_Required[page] || slot > capacity)
                {
                    m_Pages[offset + page] = 0;
                    changed = true;
                }
                else
                    m_UsedSlots[(int)slot - 1] = true;
            }

            int nextFree = 0;
            int newCount = 0;
            for (int page = 0; page < pagesPerLevel; page++)
            {
                if (!m_Required[page] || m_Pages[offset + page] != 0)
                    continue;
                while (m_UsedSlots[nextFree])
                    nextFree++;
                NewPages[offset + newCount++] = nextFree;
                m_Pages[offset + page] = (uint)++nextFree;
                changed = true;
            }
            NewPageCounts[level] = rebuild ? 0 : newCount;
            if (changed)
                Pages.SetData(m_Pages, offset, offset, pagesPerLevel);
            return rebuild;
        }

        public override void Dispose()
        {
            VividGlobalSdfClipmap.UnregisterCommittedState(this);
            for (int i = 0; i < Textures.Length; i++)
            {
                Textures[i]?.Release();
                Textures[i] = null;
            }
            ThinBricks?.Dispose();
            ThinBricks = null;
            Pages?.Dispose();
            Pages = null;
            Valid = false;
            Mip?.Release();
            Mip = null;
        }
    }

    // Object identities belong to the gather scene. Keep its page table separate
    // from the distance atlas, whose bricks have a different lattice.
    internal sealed class VividGlobalSdfObjectGrid : IDisposable
    {
        internal const int Resolution = 36;
        private const int PagesPerLevel = Resolution * Resolution * Resolution;
        private readonly uint[] m_PageTable = new uint[PagesPerLevel * VividGlobalSdfClipmap.LevelCount];
        private readonly List<Vector4> m_Work = new();
        private readonly int3[] m_Origins = new int3[VividGlobalSdfClipmap.LevelCount];
        private uint m_Revision;
        private int m_LayerMask;
        internal GraphicsBuffer Table, PageWork, Objects;
        internal bool Dirty;
        internal int PageCount => m_Work.Count;

        internal void Prepare(Vector3 camera, VividMeshSdfGpuScene scene, int mask)
        {
            bool rebuild = Table == null || m_Revision != scene.Revision || m_LayerMask != mask;
            for (int level = 0; level < m_Origins.Length; ++level)
            {
                float size = (50f / Resolution) * (1 << level);
                int3 origin = (int3)math.floor((float3)camera / size + 0.5f) - Resolution / 2;
                rebuild |= math.any(origin != m_Origins[level]);
                m_Origins[level] = origin;
            }
            if (!rebuild) return;
            Dirty = true;
            m_Revision = scene.Revision;
            m_LayerMask = mask;
            Array.Clear(m_PageTable, 0, m_PageTable.Length);
            m_Work.Clear();
            var nodes = scene.BvhNodes;
            for (int level = 0; level < m_Origins.Length; ++level)
            {
                float pageSize = (50f / Resolution) * (1 << level);
                // Expand the BVH broad phase by the UE card interpolation range.
                float margin = 3f * (0.5f * pageSize / 7f) + pageSize;
                int3 origin = m_Origins[level], last = origin + (Resolution - 1);
                for (int n = 0; n < nodes.Count; ++n)
                {
                    var node = nodes[n];
                    if (node.LeafCount == 0 || (node.LayerMask & (uint)mask) == 0) continue;
                    int3 lo = math.max(origin, (int3)math.floor(((float3)node.Min - margin) / pageSize));
                    int3 hi = math.min(last, (int3)math.floor(((float3)node.Max + margin) / pageSize));
                    for (int z = lo.z; z <= hi.z; ++z)
                    for (int y = lo.y; y <= hi.y; ++y)
                    for (int x = lo.x; x <= hi.x; ++x)
                    {
                        int3 key = ((new int3(x, y, z) % Resolution) + Resolution) % Resolution;
                        int index = key.x + Resolution * (key.y + Resolution * key.z) + level * PagesPerLevel;
                        if (m_PageTable[index] != 0u) continue;
                        m_Work.Add(new Vector4(x, y, z, level));
                        m_PageTable[index] = (uint)m_Work.Count;
                    }
                }
            }
            Table ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_PageTable.Length, sizeof(uint));
            int count = Mathf.NextPowerOfTwo(math.max(1, m_Work.Count));
            if (PageWork == null || PageWork.count < count)
            {
                PageWork?.Dispose();
                Objects?.Dispose();
                PageWork = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
                Objects = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count * 64, 16);
            }
            Table.SetData(m_PageTable);
            if (m_Work.Count != 0) PageWork.SetData(m_Work);
        }

        public void Dispose()
        {
            Objects?.Dispose();
            PageWork?.Dispose();
            Table?.Dispose();
        }
    }

    internal sealed class VividGlobalSdfFrameData : ContextItem
    {
        internal readonly Vector4[] Levels = new Vector4[VividGlobalSdfClipmap.LevelCount];
        internal readonly Vector4[] Scroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        internal readonly int3[] Origins = new int3[VividGlobalSdfClipmap.LevelCount];
        internal VividGlobalSdfCameraState State;
        internal Camera Camera;
        internal RenderGraphTexture[] Outputs;
        internal RenderGraphTexture Mip;
        internal VividMeshSdfGpuScene MeshScene;
        internal RenderGraphBuffer ThinBricks;
        internal RenderGraphBuffer Pages;
        internal uint SceneRevision;
        internal int LayerMask;
        internal float BaseVoxelSize;
        internal bool Recorded;

        internal void Commit()
        {
            if (State == null || !Recorded)
                return;
            System.Array.Copy(Origins, State.Origins, Origins.Length);
            System.Array.Copy(Levels, State.CommittedLevels, Levels.Length);
            System.Array.Copy(Scroll, State.CommittedScroll, Scroll.Length);
            State.SceneRevision = SceneRevision;
            State.LayerMask = LayerMask;
            State.BaseVoxelSize = BaseVoxelSize;
            State.Valid = true;
            if (Camera != null)
            {
                State.CommittedCameraId = Camera.GetEntityId();
                VividGlobalSdfClipmap.RecordCommittedState(Camera, State);
            }
        }

        public override void Reset()
        {
            State = null;
            Camera = null;
            Outputs = null;
            Mip = null;
            MeshScene = null;
            ThinBricks = null;
            Pages = null;
            Recorded = false;
        }
    }
}
