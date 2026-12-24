using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime
{
#if UNITY_EDITOR
    [Flags]
    public enum VividTerrainOutdatedFlags : byte
    {
        None = 0,
        Geometry = 1 << 0,
        Surface = 1 << 1,
        All = Geometry | Surface,
    }
#endif

    /// <summary>
    /// Runtime owner and GPUDriven registration point for terrain data baked from a Unity Terrain.
    /// Can coexist on the same GameObject as a Unity Terrain to preserve built-in editing tools
    /// while arbitrating heightmap rendering between GPUDriven and built-in fallback paths.
    /// </summary>
    [AddComponentMenu("VividRP/Terrain/Vivid Terrain")]
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public sealed class VividTerrain : MonoBehaviour
    {
        private static readonly List<VividTerrain> s_ActiveTerrains = new();

        [SerializeField]
        private VividTerrainData m_Data;

        // Inverted flag so pre-existing scenes/prefabs default to GPUDriven enabled.
        [SerializeField]
        private bool m_DisableGPUDrivenRendering;

        [SerializeField]
        private ShadowCastingMode m_ShadowCastingMode = ShadowCastingMode.On;

        [SerializeField]
        private bool m_ReceiveShadows = true;

        [SerializeField]
        private uint m_RenderingLayerMask = 1u;

        [Header("Nanite Tessellation")]
        [SerializeField]
        private bool m_EnableNaniteTessellation;

        [SerializeField, Range(0.0f, 0.5f)]
        private float m_DisplacementMagnitude = 0.08f;

        [SerializeField, Range(0.0f, 1.0f)]
        private float m_DisplacementMidLevel = 0.70f;

        [SerializeField, Range(0.0f, 6.0f)]
        private float m_DisplacementMipLevel = 0.0f;

        [SerializeField, Min(0.0f)]
        private float m_DisplacementFadeDistance = 48.0f;

        [SerializeField, Range(0.5f, 4.0f)]
        private float m_TessellationDensity = 2.0f;

        [SerializeField]
        private bool m_InvertDisplacementHeight;

        [NonSerialized]
        private VividTerrainData m_TrackedData;

        [NonSerialized]
        private bool m_CachedDataValid;

        [NonSerialized]
        private UnityEngine.Terrain m_SourceTerrain;

        [NonSerialized]
        private UnityEngine.Terrain m_TrackedSourceTerrain;

        [NonSerialized]
        private VividPrimitiveHandle m_PrimitiveHandle = VividPrimitiveHandle.Invalid;

        [NonSerialized]
        private int m_TrackedGameObjectLayer = -1;

        [NonSerialized]
        private ShadowCastingMode m_TrackedShadowCastingMode = ShadowCastingMode.On;

        [NonSerialized]
        private uint m_TrackedRenderingLayerMask = 1u;

        [NonSerialized]
        private bool m_TrackedEnableNaniteTessellation;

        [NonSerialized]
        private float m_TrackedDisplacementMagnitude;

        [NonSerialized]
        private float m_TrackedDisplacementMidLevel;

        [NonSerialized]
        private float m_TrackedDisplacementMipLevel;

        [NonSerialized]
        private float m_TrackedDisplacementFadeDistance;

        [NonSerialized]
        private float m_TrackedTessellationDensity;

        [NonSerialized]
        private bool m_TrackedInvertDisplacementHeight;

        [NonSerialized]
        private bool m_IsUsingGPUDrivenRendering;

        [NonSerialized]
        private bool m_ControlsSourceTerrainHeightmap;

        [NonSerialized]
        private int m_ActiveListIndex = -1;

#if UNITY_EDITOR
        internal static event Action OutdatedStateChanged;

        private static bool s_LiveAlphamapPreviewEnabled = true;

        [NonSerialized]
        private VividTerrainOutdatedFlags m_OutdatedFlags;

        [NonSerialized]
        private bool m_AllGeometryChunksDirty;

        [NonSerialized]
        private readonly HashSet<int> m_DirtyGeometryChunkIndices = new();

        [NonSerialized]
        private bool m_HasDirtyHeightmapTexelBounds;

        [NonSerialized]
        private RectInt m_DirtyHeightmapTexelBounds;

        [NonSerialized]
        private uint m_GeometryEditRevision;

        [NonSerialized]
        private bool m_IsAlphamapOnlySurfaceEdit;

        [NonSerialized]
        private uint m_LiveAlphamapRevision;

        [NonSerialized]
        private string m_OutdatedReason = string.Empty;
#endif

        internal static IReadOnlyList<VividTerrain> ActiveTerrains => s_ActiveTerrains;

        public VividTerrainData Data => m_Data;

        public UnityEngine.Terrain SourceTerrain => ResolveSourceTerrain();

        public bool HasSourceTerrain => ResolveSourceTerrain() != null;

        public bool UseGPUDrivenRendering
        {
            get => !m_DisableGPUDrivenRendering;
            set
            {
                bool disable = !value;
                if (m_DisableGPUDrivenRendering == disable)
                {
                    return;
                }

                m_DisableGPUDrivenRendering = disable;
                UpdateRenderingMethod();
            }
        }

        public bool IsUsingGPUDrivenRendering => m_IsUsingGPUDrivenRendering;

        public bool HasBakedData => TryValidateData(out _);

        public Bounds LocalBounds => m_Data != null ? m_Data.LocalBounds : default;

        public ShadowCastingMode ShadowCastingMode
        {
            get
            {
                UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
                return sourceTerrain != null ? sourceTerrain.shadowCastingMode : m_ShadowCastingMode;
            }
        }

        public bool ReceiveShadows => m_ReceiveShadows;

        public uint RenderingLayerMask
        {
            get
            {
                UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
                return sourceTerrain != null ? sourceTerrain.renderingLayerMask : m_RenderingLayerMask;
            }
        }

        public bool EnableNaniteTessellation
        {
            get => m_EnableNaniteTessellation;
            set
            {
                if (m_EnableNaniteTessellation == value)
                    return;
                m_EnableNaniteTessellation = value;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public float DisplacementMagnitude
        {
            get => Mathf.Clamp(m_DisplacementMagnitude, 0.0f, 0.5f);
            set
            {
                float clamped = Mathf.Clamp(value, 0.0f, 0.5f);
                if (Mathf.Approximately(m_DisplacementMagnitude, clamped))
                    return;
                m_DisplacementMagnitude = clamped;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public float DisplacementMidLevel
        {
            get => Mathf.Clamp01(m_DisplacementMidLevel);
            set
            {
                float clamped = Mathf.Clamp01(value);
                if (Mathf.Approximately(m_DisplacementMidLevel, clamped))
                    return;
                m_DisplacementMidLevel = clamped;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public float DisplacementMipLevel
        {
            get => Mathf.Clamp(m_DisplacementMipLevel, 0.0f, 6.0f);
            set
            {
                float clamped = Mathf.Clamp(value, 0.0f, 6.0f);
                if (Mathf.Approximately(m_DisplacementMipLevel, clamped))
                    return;
                m_DisplacementMipLevel = clamped;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public float DisplacementFadeDistance
        {
            get => Mathf.Max(0.0f, m_DisplacementFadeDistance);
            set
            {
                float clamped = Mathf.Max(0.0f, value);
                if (Mathf.Approximately(m_DisplacementFadeDistance, clamped))
                    return;
                m_DisplacementFadeDistance = clamped;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public float TessellationDensity
        {
            get => m_TessellationDensity <= 0.0f ? 2.0f : Mathf.Clamp(m_TessellationDensity, 0.5f, 4.0f);
            set
            {
                float clamped = Mathf.Clamp(value, 0.5f, 4.0f);
                if (Mathf.Approximately(m_TessellationDensity, clamped))
                    return;
                m_TessellationDensity = clamped;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public bool InvertDisplacementHeight
        {
            get => m_InvertDisplacementHeight;
            set
            {
                if (m_InvertDisplacementHeight == value)
                    return;
                m_InvertDisplacementHeight = value;
                if (m_IsUsingGPUDrivenRendering)
                    VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
        }

        public bool IsNaniteTessellationActive =>
            m_EnableNaniteTessellation && DisplacementMagnitude > 1e-5f;

        internal Vector4 TerrainDisplacementParams => IsNaniteTessellationActive
            ? new Vector4(
                DisplacementMagnitude,
                DisplacementMidLevel,
                DisplacementMipLevel,
                DisplacementFadeDistance)
            : Vector4.zero;

#if UNITY_EDITOR
        public static bool LiveAlphamapPreviewEnabled
        {
            get => s_LiveAlphamapPreviewEnabled;
            set
            {
                if (s_LiveAlphamapPreviewEnabled == value)
                {
                    return;
                }

                s_LiveAlphamapPreviewEnabled = value;
                for (int i = s_ActiveTerrains.Count - 1; i >= 0; i--)
                {
                    VividTerrain terrain = s_ActiveTerrains[i];
                    if (terrain != null && terrain.IsSurfaceOutdated)
                    {
                        terrain.UpdateRenderingMethod();
                    }
                }

                OutdatedStateChanged?.Invoke();
            }
        }

        public VividTerrainOutdatedFlags OutdatedFlags => m_OutdatedFlags;

        public bool IsBakedDataOutdated => m_OutdatedFlags != VividTerrainOutdatedFlags.None;

        public bool IsGeometryOutdated => (m_OutdatedFlags & VividTerrainOutdatedFlags.Geometry) != 0;

        public bool IsSurfaceOutdated => (m_OutdatedFlags & VividTerrainOutdatedFlags.Surface) != 0;

        public bool IsUsingLiveAlphamapPreview =>
            m_IsUsingGPUDrivenRendering
            && IsSurfaceOutdated
            && !IsGeometryOutdated
            && CanUseLiveAlphamapPreview();

        public uint GeometryEditRevision => m_GeometryEditRevision;

        public uint LiveAlphamapRevision => m_LiveAlphamapRevision;

        public bool AllGeometryChunksDirty => m_AllGeometryChunksDirty;

        public int DirtyGeometryChunkCount
        {
            get
            {
                if (!IsGeometryOutdated)
                {
                    return 0;
                }

                if (m_AllGeometryChunksDirty)
                {
                    return m_Data != null ? m_Data.Chunks.Count : 0;
                }

                return m_DirtyGeometryChunkIndices.Count;
            }
        }

        public IReadOnlyCollection<int> DirtyGeometryChunkIndices => m_DirtyGeometryChunkIndices;

        internal bool HasDirtyHeightmapTexelBounds => m_HasDirtyHeightmapTexelBounds;

        internal RectInt DirtyHeightmapTexelBounds => m_DirtyHeightmapTexelBounds;

        public string OutdatedReason => m_OutdatedReason ?? string.Empty;
#endif

        internal bool TryGetLiveAlphamapOverride(
            out Texture2D control0,
            out Texture2D control1,
            out uint liveRevision)
        {
#if UNITY_EDITOR
            if (IsSurfaceOutdated && !IsGeometryOutdated && CanUseLiveAlphamapPreview())
            {
                UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
                Texture2D[] alphamaps = sourceTerrain.terrainData.alphamapTextures;
                control0 = alphamaps.Length > 0 ? alphamaps[0] : null;
                control1 = alphamaps.Length > 1 ? alphamaps[1] : null;
                liveRevision = m_LiveAlphamapRevision;
                return control0 != null;
            }
#endif
            control0 = null;
            control1 = null;
            liveRevision = 0u;
            return false;
        }

        public bool TryValidateData(out string reason)
        {
            if (m_Data == null)
            {
                reason = "No VividTerrainData asset is assigned.";
                return false;
            }

            return m_Data.TryValidate(out reason);
        }

        public void SetData(VividTerrainData data)
        {
            if (m_Data == data)
            {
                return;
            }

            m_Data = data;
            RefreshCachedDataValidity();
            UpdateRenderingMethod();
        }

        public void UpdateRenderingMethod()
        {
            UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
            RefreshCachedDataValidity();

            bool useGpuDriven = ShouldUseGPUDrivenRendering();
            if (useGpuDriven)
            {
                if (sourceTerrain != null)
                {
                    SetSourceTerrainHeightmapVisible(sourceTerrain, visible: false);
                    m_ControlsSourceTerrainHeightmap = true;
                }

                m_IsUsingGPUDrivenRendering = true;
                VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
            }
            else
            {
                m_IsUsingGPUDrivenRendering = false;
                VividMeshletRendererDatabase.instance.UnregisterTerrain(this);
                RestoreSourceTerrainHeightmapIfControlled(sourceTerrain);
            }

            SyncTrackedState(sourceTerrain);
        }

#if UNITY_EDITOR
        public void MarkBakedDataOutdated(string reason)
        {
            m_GeometryEditRevision = IncrementRevision(m_GeometryEditRevision);
            m_IsAlphamapOnlySurfaceEdit = false;
            MarkOutdatedInternal(VividTerrainOutdatedFlags.All, reason, markAllGeometryChunksDirty: true);
        }

        public void MarkGeometryOutdated(string reason)
        {
            m_GeometryEditRevision = IncrementRevision(m_GeometryEditRevision);
            MarkOutdatedInternal(VividTerrainOutdatedFlags.Geometry, reason, markAllGeometryChunksDirty: true);
        }

        public void MarkSurfaceOutdated(string reason, bool isAlphamapOnlyEdit = false)
        {
            bool wasSurfaceOutdated = IsSurfaceOutdated;
            if (isAlphamapOnlyEdit)
            {
                if (!wasSurfaceOutdated)
                {
                    m_IsAlphamapOnlySurfaceEdit = true;
                }

                m_LiveAlphamapRevision = IncrementRevision(m_LiveAlphamapRevision);
            }
            else
            {
                m_IsAlphamapOnlySurfaceEdit = false;
            }

            MarkOutdatedInternal(
                VividTerrainOutdatedFlags.Surface,
                reason,
                markAllGeometryChunksDirty: false,
                forceRenderRefresh: isAlphamapOnlyEdit);
        }

        public void MarkGeometryRegionOutdated(
            RectInt heightmapRegion,
            string reason,
            bool expandNormalNeighborhood = true)
        {
            string normalizedReason = string.IsNullOrEmpty(reason)
                ? "Source TerrainData geometry was modified."
                : reason;

            VividTerrainOutdatedFlags previousFlags = m_OutdatedFlags;
            int previousDirtyCount = m_DirtyGeometryChunkIndices.Count;
            bool previousAllDirty = m_AllGeometryChunksDirty;

            m_GeometryEditRevision = IncrementRevision(m_GeometryEditRevision);
            m_OutdatedFlags |= VividTerrainOutdatedFlags.Geometry;
            VividOceanShoreFieldSystem.Invalidate();
            m_OutdatedReason = CombineOutdatedReason(previousFlags, VividTerrainOutdatedFlags.Geometry, m_OutdatedReason, normalizedReason);

            UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
            TerrainData sourceTerrainData = sourceTerrain != null ? sourceTerrain.terrainData : null;
            int resolution = sourceTerrainData != null
                ? sourceTerrainData.heightmapResolution
                : m_Data != null
                    ? m_Data.SourceHeightmapResolution
                    : 0;

            if (resolution >= 2 && heightmapRegion.width > 0 && heightmapRegion.height > 0)
            {
                RectInt clampedRegion = ClampTexelRect(heightmapRegion, resolution);
                if (!m_HasDirtyHeightmapTexelBounds)
                {
                    m_DirtyHeightmapTexelBounds = clampedRegion;
                    m_HasDirtyHeightmapTexelBounds = true;
                }
                else
                {
                    m_DirtyHeightmapTexelBounds = UnionTexelRects(m_DirtyHeightmapTexelBounds, clampedRegion);
                }

                if (!m_AllGeometryChunksDirty)
                {
                    if (m_Data == null
                        || !m_Data.IsValid
                        || m_Data.SourceHeightmapResolution != resolution
                        || (sourceTerrainData != null && m_Data.Size != sourceTerrainData.size))
                    {
                        m_AllGeometryChunksDirty = true;
                        m_DirtyGeometryChunkIndices.Clear();
                    }
                    else
                    {
                        int padding = expandNormalNeighborhood ? 1 : 0;
                        int queryMinX = Mathf.Max(0, clampedRegion.xMin - padding);
                        int queryMinY = Mathf.Max(0, clampedRegion.yMin - padding);
                        int queryMaxX = Mathf.Min(resolution - 1, clampedRegion.xMax - 1 + padding);
                        int queryMaxY = Mathf.Min(resolution - 1, clampedRegion.yMax - 1 + padding);

                        IReadOnlyList<VividTerrainChunkData> chunks = m_Data.Chunks;
                        for (int chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
                        {
                            VividTerrainChunkData chunk = chunks[chunkIndex];
                            if (chunk.HeightmapSampleMax.x < queryMinX
                                || chunk.HeightmapSampleMin.x > queryMaxX
                                || chunk.HeightmapSampleMax.y < queryMinY
                                || chunk.HeightmapSampleMin.y > queryMaxY)
                            {
                                continue;
                            }

                            m_DirtyGeometryChunkIndices.Add(chunkIndex);
                        }
                    }
                }
            }
            else
            {
                m_AllGeometryChunksDirty = true;
                m_DirtyGeometryChunkIndices.Clear();
                m_HasDirtyHeightmapTexelBounds = false;
            }

            UpdateRenderingMethod();

            if (previousFlags != m_OutdatedFlags
                || previousAllDirty != m_AllGeometryChunksDirty
                || previousDirtyCount != m_DirtyGeometryChunkIndices.Count)
            {
                OutdatedStateChanged?.Invoke();
            }
        }

        public void ClearBakedDataOutdated()
        {
            if (m_OutdatedFlags == VividTerrainOutdatedFlags.None
                && !m_AllGeometryChunksDirty
                && m_DirtyGeometryChunkIndices.Count == 0
                && !m_HasDirtyHeightmapTexelBounds
                && string.IsNullOrEmpty(m_OutdatedReason))
            {
                return;
            }

            ResetOutdatedState();
            UpdateRenderingMethod();
            OutdatedStateChanged?.Invoke();
        }

        public void NotifyDataRebaked()
        {
            ResetOutdatedState();

            if (m_IsUsingGPUDrivenRendering)
            {
                // Force a full database and RVT re-registration when VividTerrainData is refreshed in place.
                VividMeshletRendererDatabase.instance.UnregisterTerrain(this);
                m_IsUsingGPUDrivenRendering = false;
            }

            UpdateRenderingMethod();
            VividOceanShoreFieldSystem.Invalidate();
            OutdatedStateChanged?.Invoke();
        }

        public void NotifyGeometryRebaked()
        {
            m_OutdatedFlags &= ~VividTerrainOutdatedFlags.Geometry;
            m_AllGeometryChunksDirty = false;
            m_DirtyGeometryChunkIndices.Clear();
            m_HasDirtyHeightmapTexelBounds = false;
            m_DirtyHeightmapTexelBounds = default;

            if (m_OutdatedFlags == VividTerrainOutdatedFlags.None)
            {
                m_OutdatedReason = string.Empty;
            }
            else if (IsSurfaceOutdated)
            {
                m_OutdatedReason = m_IsAlphamapOnlySurfaceEdit
                    ? "Terrain alphamap modified."
                    : "Source TerrainData surface differs from baked data.";
            }

            if (m_IsUsingGPUDrivenRendering)
            {
                VividMeshletRendererDatabase.instance.UnregisterTerrain(this);
                m_IsUsingGPUDrivenRendering = false;
            }

            UpdateRenderingMethod();
            VividOceanShoreFieldSystem.Invalidate();
            OutdatedStateChanged?.Invoke();
        }

        private void MarkOutdatedInternal(
            VividTerrainOutdatedFlags flags,
            string reason,
            bool markAllGeometryChunksDirty,
            bool forceRenderRefresh = false)
        {
            if (flags == VividTerrainOutdatedFlags.None)
            {
                return;
            }

            string normalizedReason = string.IsNullOrEmpty(reason)
                ? "Source TerrainData was modified."
                : reason;

            VividTerrainOutdatedFlags previousFlags = m_OutdatedFlags;
            bool previousAllDirty = m_AllGeometryChunksDirty;
            string previousReason = m_OutdatedReason;

            m_OutdatedFlags |= flags;
            if (markAllGeometryChunksDirty && (flags & VividTerrainOutdatedFlags.Geometry) != 0)
            {
                m_AllGeometryChunksDirty = true;
                m_DirtyGeometryChunkIndices.Clear();
                m_HasDirtyHeightmapTexelBounds = false;
            }

            m_OutdatedReason = CombineOutdatedReason(previousFlags, flags, m_OutdatedReason, normalizedReason);

            if (!forceRenderRefresh
                && previousFlags == m_OutdatedFlags
                && previousAllDirty == m_AllGeometryChunksDirty
                && string.Equals(previousReason, m_OutdatedReason, StringComparison.Ordinal))
            {
                return;
            }

            UpdateRenderingMethod();
            OutdatedStateChanged?.Invoke();
        }

        private void ResetOutdatedState()
        {
            m_OutdatedFlags = VividTerrainOutdatedFlags.None;
            m_AllGeometryChunksDirty = false;
            m_DirtyGeometryChunkIndices.Clear();
            m_HasDirtyHeightmapTexelBounds = false;
            m_DirtyHeightmapTexelBounds = default;
            m_IsAlphamapOnlySurfaceEdit = false;
            m_OutdatedReason = string.Empty;
        }

        private bool CanUseLiveAlphamapPreview()
        {
            if (!s_LiveAlphamapPreviewEnabled || !m_IsAlphamapOnlySurfaceEdit || m_Data == null)
            {
                return false;
            }

            int requiredControlMaps = m_Data.RequiredControlMapCount;
            if (m_Data.SupportedSurfaceLayerCount <= 1 || requiredControlMaps <= 0)
            {
                return false;
            }

            UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
            TerrainData sourceTerrainData = sourceTerrain != null ? sourceTerrain.terrainData : null;
            if (sourceTerrainData == null)
            {
                return false;
            }

            Texture2D[] alphamapTextures = sourceTerrainData.alphamapTextures;
            if (alphamapTextures == null || alphamapTextures.Length < requiredControlMaps)
            {
                return false;
            }

            for (int i = 0; i < requiredControlMaps; i++)
            {
                if (alphamapTextures[i] == null)
                {
                    return false;
                }
            }

            return true;
        }

        private static uint IncrementRevision(uint current)
        {
            unchecked
            {
                uint next = current + 1u;
                return next != 0u ? next : 1u;
            }
        }

        private static string CombineOutdatedReason(
            VividTerrainOutdatedFlags previousFlags,
            VividTerrainOutdatedFlags addedFlags,
            string previousReason,
            string addedReason)
        {
            if (previousFlags == VividTerrainOutdatedFlags.None || string.IsNullOrEmpty(previousReason))
            {
                return addedReason;
            }

            if ((previousFlags | addedFlags) == VividTerrainOutdatedFlags.All
                && previousFlags != VividTerrainOutdatedFlags.All)
            {
                return "Geometry and surface modified.";
            }

            return addedReason;
        }

        private static RectInt ClampTexelRect(RectInt rect, int resolution)
        {
            int xMin = Mathf.Clamp(rect.xMin, 0, resolution - 1);
            int yMin = Mathf.Clamp(rect.yMin, 0, resolution - 1);
            int xMax = Mathf.Clamp(rect.xMax, xMin + 1, resolution);
            int yMax = Mathf.Clamp(rect.yMax, yMin + 1, resolution);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        private static RectInt UnionTexelRects(RectInt a, RectInt b)
        {
            int xMin = Mathf.Min(a.xMin, b.xMin);
            int yMin = Mathf.Min(a.yMin, b.yMin);
            int xMax = Mathf.Max(a.xMax, b.xMax);
            int yMax = Mathf.Max(a.yMax, b.yMax);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }
#endif

        internal void NotifyTerrainDataSynchronized()
        {
            SyncTrackedState(ResolveSourceTerrain());
        }

        internal VividPrimitiveHandle primitiveHandle => m_PrimitiveHandle;

        internal void NotifyPrimitiveHandleAssigned(VividPrimitiveHandle handle)
        {
            m_PrimitiveHandle = handle;
        }

        internal void InvalidatePrimitiveHandle()
        {
            m_PrimitiveHandle = VividPrimitiveHandle.Invalid;
        }

        private void OnEnable()
        {
            RegisterInActiveList();
            UpdateRenderingMethod();
            VividOceanShoreFieldSystem.Invalidate();
        }

        private void LateUpdate()
        {
            if (!isActiveAndEnabled)
            {
                return;
            }

            UnityEngine.Terrain sourceTerrain = ResolveSourceTerrain();
            if (m_TrackedData != m_Data)
            {
                RefreshCachedDataValidity();
                UpdateRenderingMethod();
                return;
            }

            bool shouldUseGpuDriven = ShouldUseGPUDrivenRendering();
            if (shouldUseGpuDriven != m_IsUsingGPUDrivenRendering
                || m_TrackedSourceTerrain != sourceTerrain)
            {
                UpdateRenderingMethod();
                return;
            }

            if (!m_IsUsingGPUDrivenRendering)
            {
                return;
            }

            if (sourceTerrain != null && sourceTerrain.drawHeightmap)
            {
                SetSourceTerrainHeightmapVisible(sourceTerrain, visible: false);
                m_ControlsSourceTerrainHeightmap = true;
            }

            ShadowCastingMode currentShadowMode = ShadowCastingMode;
            uint currentRenderingLayerMask = RenderingLayerMask;
            bool tessellationChanged =
                m_TrackedEnableNaniteTessellation != m_EnableNaniteTessellation
                || !Mathf.Approximately(m_TrackedDisplacementMagnitude, DisplacementMagnitude)
                || !Mathf.Approximately(m_TrackedDisplacementMidLevel, DisplacementMidLevel)
                || !Mathf.Approximately(m_TrackedDisplacementMipLevel, DisplacementMipLevel)
                || !Mathf.Approximately(m_TrackedDisplacementFadeDistance, DisplacementFadeDistance)
                || !Mathf.Approximately(m_TrackedTessellationDensity, TessellationDensity)
                || m_TrackedInvertDisplacementHeight != InvertDisplacementHeight;
            if (tessellationChanged)
            {
                VividMeshletRendererDatabase.instance.UpdateTerrainData(this);
                SyncTrackedState(sourceTerrain);
                return;
            }

            if (m_TrackedGameObjectLayer != gameObject.layer
                || m_TrackedShadowCastingMode != currentShadowMode
                || m_TrackedRenderingLayerMask != currentRenderingLayerMask)
            {
                VividMeshletRendererDatabase.instance.UpdateTerrainRenderData(this);
                SyncTrackedState(sourceTerrain);
                return;
            }

            if (transform.hasChanged)
            {
                VividMeshletRendererDatabase.instance.UpdateTerrainTransformData(this);
            }
        }

        private void OnDisable()
        {
            UnregisterFromActiveList();
            m_IsUsingGPUDrivenRendering = false;
            VividMeshletRendererDatabase.instance.UnregisterTerrain(this);
            RestoreSourceTerrainHeightmapIfControlled(ResolveSourceTerrain());
            VividOceanShoreFieldSystem.Invalidate();
        }

        private void OnDestroy()
        {
            UnregisterFromActiveList();
            m_IsUsingGPUDrivenRendering = false;
            VividMeshletRendererDatabase.instance.UnregisterTerrain(this);
            RestoreSourceTerrainHeightmapIfControlled(ResolveSourceTerrain());
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            UpdateRenderingMethod();
        }
#endif

        private UnityEngine.Terrain ResolveSourceTerrain()
        {
            if (m_SourceTerrain != null)
            {
                return m_SourceTerrain;
            }

            if (TryGetComponent(out UnityEngine.Terrain terrain))
            {
                m_SourceTerrain = terrain;
                return terrain;
            }

            m_SourceTerrain = null;
            return null;
        }

        private void RefreshCachedDataValidity()
        {
            m_CachedDataValid = m_Data != null && m_Data.TryValidate(out _);
        }

        private bool ShouldUseGPUDrivenRendering()
        {
            if (!isActiveAndEnabled || m_DisableGPUDrivenRendering || !m_CachedDataValid)
            {
                return false;
            }

#if UNITY_EDITOR
            if (IsGeometryOutdated)
            {
                return false;
            }

            if (IsSurfaceOutdated && !CanUseLiveAlphamapPreview())
            {
                return false;
            }
#endif

            return true;
        }

        private void RestoreSourceTerrainHeightmapIfControlled(UnityEngine.Terrain sourceTerrain)
        {
            if (!m_ControlsSourceTerrainHeightmap)
            {
                return;
            }

            m_ControlsSourceTerrainHeightmap = false;
            if (sourceTerrain != null)
            {
                SetSourceTerrainHeightmapVisible(sourceTerrain, visible: true);
            }
        }

        private static void SetSourceTerrainHeightmapVisible(UnityEngine.Terrain sourceTerrain, bool visible)
        {
            if (sourceTerrain == null || sourceTerrain.drawHeightmap == visible)
            {
                return;
            }

            sourceTerrain.drawHeightmap = visible;
            VividUnityCasterEcsModule.NotifyTerrainCasterStateChanged(sourceTerrain);
        }

        private void SyncTrackedState(UnityEngine.Terrain sourceTerrain)
        {
            m_TrackedData = m_Data;
            m_TrackedSourceTerrain = sourceTerrain;
            m_TrackedGameObjectLayer = gameObject.layer;
            m_TrackedShadowCastingMode = sourceTerrain != null ? sourceTerrain.shadowCastingMode : m_ShadowCastingMode;
            m_TrackedRenderingLayerMask = sourceTerrain != null ? sourceTerrain.renderingLayerMask : m_RenderingLayerMask;
            m_TrackedEnableNaniteTessellation = m_EnableNaniteTessellation;
            m_TrackedDisplacementMagnitude = DisplacementMagnitude;
            m_TrackedDisplacementMidLevel = DisplacementMidLevel;
            m_TrackedDisplacementMipLevel = DisplacementMipLevel;
            m_TrackedDisplacementFadeDistance = DisplacementFadeDistance;
            m_TrackedTessellationDensity = TessellationDensity;
            m_TrackedInvertDisplacementHeight = InvertDisplacementHeight;
            transform.hasChanged = false;
        }

        private void RegisterInActiveList()
        {
            if (m_ActiveListIndex >= 0)
            {
                return;
            }

            m_ActiveListIndex = s_ActiveTerrains.Count;
            s_ActiveTerrains.Add(this);
        }

        private void UnregisterFromActiveList()
        {
            int index = m_ActiveListIndex;
            if (index < 0)
            {
                return;
            }

            int lastIndex = s_ActiveTerrains.Count - 1;
            if (index != lastIndex)
            {
                VividTerrain moved = s_ActiveTerrains[lastIndex];
                s_ActiveTerrains[index] = moved;
                moved.m_ActiveListIndex = index;
            }

            s_ActiveTerrains.RemoveAt(lastIndex);
            m_ActiveListIndex = -1;
        }
    }
}
