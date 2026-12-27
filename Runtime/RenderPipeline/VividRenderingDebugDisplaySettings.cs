using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.RenderPass.Core;
using NameAndTooltip = UnityEngine.Rendering.DebugUI.Widget.NameAndTooltip;

namespace VividRP.Runtime
{
    public enum VirtualTextureDebugMode
    {
        None = 0,
        Residency = 1,
        MipBias = 2,
        PhysicalPageId = 3,
    }

    public enum TerrainRuntimeVirtualTextureDebugMode
    {
        None = 0,
        [InspectorName("Clipmap Level")]
        ClipmapLevel = 1,
        [InspectorName("Page Residency")]
        PageResidency = 2,
        [InspectorName("Resolved Surface")]
        ResolvedSurface = 3,
    }

    public enum VirtualTextureVisualizationMode
    {
        None = 0,
        [InspectorName("Physical Atlas")]
        PhysicalAtlas = 2,
        [Obsolete("Use PhysicalAtlas instead.")]
        PhysicalCache = PhysicalAtlas,
        [InspectorName("Page Table / Residency")]
        PageTableResidency = 3,
        [InspectorName("Physical Atlas + Residency")]
        PhysicalAtlasAndPageTableResidency = 4,
        [Obsolete("Use PhysicalAtlasAndPageTableResidency instead.")]
        PhysicalCacheAndPageTableResidency = PhysicalAtlasAndPageTableResidency,
        [InspectorName("Page Table / Resolved Mip")]
        PageTableResolvedMip = 5,
        [InspectorName("Page Table / Physical Page")]
        PageTablePhysicalPage = 6,
        [InspectorName("Resolved Page Content (World XZ)")]
        ResolvedWorldPosition = 7,
    }

    public enum VirtualTextureVisualizationTarget
    {
        [InspectorName("Auto (Prefer GPUDriven)")]
        Auto = 0,
        [InspectorName("GPUDriven Virtual Texture")]
        GPUDriven = 1,
        [InspectorName("First Public Space")]
        FirstPublic = 2,
        [InspectorName("First Available Space")]
        FirstAvailable = 3,
    }

    public enum VirtualTextureVisualizationLayer
    {
        BaseColor = 0,
        Normal = 1,
        Mask = 2,
    }

    internal sealed class VividRenderingDebugDisplaySettings
        : DebugDisplaySettings<VividRenderingDebugDisplaySettings>
    {
        internal static VividRenderingDebugSettingsData Data =>
            DebugDisplaySerializer.GetOrCreate<VividRenderingDebugSettingsData>();

        public override void Reset()
        {
            base.Reset();
            Add(Data);
        }
    }

    [Serializable]
    internal sealed class VividRenderingDebugSettingsData : IDebugDisplaySettingsData, ISerializedDebugDisplaySettings
    {
        internal const ReGIRDebugVisualizationMode DefaultReGIRDebugMode = ReGIRDebugVisualizationMode.None;
        internal const float DefaultReGIRDebugOpacity = 0.45f;
        internal const float DefaultVisibilityBufferWireframeThickness = 10f;
        internal const VSMReceiverDebugMode DefaultVSMReceiverDebugMode = VSMReceiverDebugMode.TexelFootprint;
        internal const int DefaultVSMDebugLocalLightIndex = -1;
        internal const float DefaultVirtualTextureVisualizationWorldPageSize = 1f;
        internal const float DefaultVirtualTextureAdaptiveMipBiasOverride = -1f;
        internal const int DefaultVirtualTextureFeedbackOverflowCountOverride = -1;
        internal const int DefaultVirtualTextureFallbackSampleCountOverride = -1;
        internal const ReferencedPathTracingTransportDebugMode
            DefaultReferencedPathTracingTransportDebugMode =
                ReferencedPathTracingTransportDebugMode.Combined;
        internal const ReferencedPathTracingEnvironmentDebugMode
            DefaultReferencedPathTracingEnvironmentDebugMode =
                ReferencedPathTracingEnvironmentDebugMode.Combined;

        [SerializeField]
        private TileClusterDebug m_TileClusterDebug = TileClusterDebug.None;

        [SerializeField]
        private TileClusterCategoryDebug m_TileClusterDebugByCategory = TileClusterCategoryDebug.Punctual;

        [SerializeField]
        private MaterialFeatureVariantDebug m_MaterialFeatureVariantDebug = MaterialFeatureVariantDebug.All;

        [SerializeField]
        private ClusterDebugMode m_ClusterDebugMode = ClusterDebugMode.VisualizeOpaque;

        [SerializeField]
        private float m_ClusterDebugDistance = 1f;

        [SerializeField]
        private ReGIRDebugVisualizationMode m_ReGIRDebugMode = DefaultReGIRDebugMode;

        [SerializeField]
        private float m_ReGIRDebugOpacity = DefaultReGIRDebugOpacity;

        internal const float DefaultDebugViewSliderSplit = 50f;
        internal const float DefaultDebugViewOverlaySize = 0.35f;
        internal const float DefaultDebugViewOpacity = 1f;

        [SerializeField]
        private DebugViewCategory m_DebugViewCategory = DebugViewCategory.None;

        [SerializeField]
        private ToonOutlineDebugMode m_ToonOutlineDebugMode;

        [SerializeField]
        private float m_ToonOutlineSplit = DefaultDebugViewSliderSplit;

        [SerializeField]
        private DebugViewPresentationMode m_DebugViewPresentationMode = DebugViewPresentationMode.Fullscreen;

        [SerializeField]
        private float m_DebugViewSliderSplit = DefaultDebugViewSliderSplit;

        [SerializeField]
        private float m_DebugViewOverlaySize = DefaultDebugViewOverlaySize;

        [SerializeField]
        private DebugViewOverlayCorner m_DebugViewOverlayCorner = DebugViewOverlayCorner.TopRight;

        [SerializeField]
        private float m_DebugViewOpacity = DefaultDebugViewOpacity;

        [SerializeField]
        private OverlayDebugChannelMode m_DebugViewChannelMode = OverlayDebugChannelMode.RGB;

        [SerializeField]
        private float m_DebugViewExposure;

        [SerializeField]
        private LumenDebugViewMode m_LumenDebugMode = LumenDebugViewMode.None;
        internal bool lumenCaptureVisualizationFeedback;

        [SerializeField]
        private ReferencedPathTracingTransportDebugMode
            m_ReferencedPathTracingTransportDebugMode =
                DefaultReferencedPathTracingTransportDebugMode;

        [SerializeField]
        private ReferencedPathTracingEnvironmentDebugMode
            m_ReferencedPathTracingEnvironmentDebugMode =
                DefaultReferencedPathTracingEnvironmentDebugMode;

        [SerializeField]
        private ExposureDebugMode m_ExposureMode = ExposureDebugMode.None;

        [SerializeField]
        private float m_DebugExposure;

        [SerializeField]
        private bool m_CenterHistogramAroundMiddleGrey;

        [SerializeField]
        private bool m_ShowTonemapCurveAlongHistogramView = true;

        [SerializeField]
        private bool m_DisplayMaskOnly;

        [SerializeField]
        private bool m_DisplayOnSceneOverlay = true;

        [SerializeField]
        private float m_OverlayAmount;

        [SerializeField]
        private int m_ArraySlice;

        [SerializeField]
        private float m_OverlayExposure;

        [SerializeField]
        private float m_OverlayOpacity = 1f;

        [SerializeField]
        private OverlayDebugVisualizationMode m_VisualizationMode = OverlayDebugVisualizationMode.Auto;

        [SerializeField]
        private OverlayDebugDepthMode m_DepthMode = OverlayDebugDepthMode.Raw;

        [SerializeField]
        private float m_DepthMipLevel;

        [SerializeField]
        private bool m_DepthRemapEnabled;

        [SerializeField]
        private float m_DepthRemapMin;

        [SerializeField]
        private float m_DepthRemapMax = 1f;

        [SerializeField]
        private OverlayDebugChannelMode m_ChannelMode = OverlayDebugChannelMode.RGB;

        [SerializeField]
        private MaterialDebugVisualizationMode m_MaterialDebugMode = MaterialDebugVisualizationMode.None;

        [SerializeField]
        private float m_MaterialDebugExposure;

        [SerializeField]
        private GPUDrivenDebugViewMode m_GPUDrivenDebugMode = GPUDrivenDebugViewMode.None;

        [SerializeField]
        private int m_GPUDrivenDebugHzbMip;

        [SerializeField]
        private VisibilityBufferDebugVisualizationMode m_VisibilityBufferDebugMode =
            VisibilityBufferDebugVisualizationMode.Cluster;

        [SerializeField]
        private float m_VisibilityBufferDebugExposure;

        [SerializeField]
        private float m_VisibilityBufferWireframeThickness =
            DefaultVisibilityBufferWireframeThickness;

        [SerializeField]
        private VSMReceiverDebugMode m_VSMReceiverDebugMode = DefaultVSMReceiverDebugMode;

        [SerializeField]
        private int m_VSMDebugLocalLightIndex = DefaultVSMDebugLocalLightIndex;

        [SerializeField]
        private bool m_TSRPairedShadingGuides;

        [SerializeField]
        private bool m_ForceMeshletCullingFromMainCamera;

        [SerializeField]
        private ReflectionProbeAtlasDebugMode m_ReflectionProbeAtlasDebugMode = ReflectionProbeAtlasDebugMode.None;

        [SerializeField]
        private int m_ReflectionProbeAtlasArraySlice;

        [SerializeField]
        private int m_ReflectionProbeAtlasMipLevel;

        [SerializeField]
        private float m_ReflectionProbeAtlasExposure;

        [SerializeField]
        private float m_Slider = 50f;

        [SerializeField]
        private VirtualTextureDebugMode m_VirtualTextureDebugMode = VirtualTextureDebugMode.None;

        [SerializeField]
        private TerrainRuntimeVirtualTextureDebugMode m_TerrainRuntimeVirtualTextureDebugMode =
            TerrainRuntimeVirtualTextureDebugMode.None;

        [SerializeField]
        private VirtualTextureVisualizationMode m_VirtualTextureVisualizationMode = VirtualTextureVisualizationMode.None;

        [SerializeField]
        private VirtualTextureVisualizationTarget m_VirtualTextureVisualizationTarget = VirtualTextureVisualizationTarget.Auto;

        [SerializeField]
        private VirtualTextureVisualizationLayer m_VirtualTextureVisualizationLayer = VirtualTextureVisualizationLayer.BaseColor;

        [SerializeField]
        private float m_VirtualTextureVisualizationWorldPageSize =
            DefaultVirtualTextureVisualizationWorldPageSize;

        [SerializeField]
        private float m_VirtualTextureAdaptiveMipBiasOverride =
            DefaultVirtualTextureAdaptiveMipBiasOverride;

        [SerializeField]
        private int m_VirtualTextureFeedbackOverflowCountOverride =
            DefaultVirtualTextureFeedbackOverflowCountOverride;

        [SerializeField]
        private int m_VirtualTextureFallbackSampleCountOverride =
            DefaultVirtualTextureFallbackSampleCountOverride;

        [SerializeField]
        private float m_VirtualTextureVisualizationOverlayAmount;

        [SerializeField]
        private float m_VirtualTextureVisualizationOpacity = 1f;

        [SerializeField]
        private VirtualTextureStatsViewMode m_VirtualTextureStatsViewMode = VirtualTextureStatsViewMode.Auto;

        [NonSerialized]
        private Camera m_VirtualTextureStatsCamera;

        internal TileClusterDebug tileClusterDebug
        {
            get => m_TileClusterDebug;
            set
            {
                m_TileClusterDebug = value;
                if (value != TileClusterDebug.None)
                    m_DebugViewCategory = DebugViewCategory.Cluster;
                else if (m_DebugViewCategory == DebugViewCategory.Cluster)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal TileClusterCategoryDebug tileClusterDebugByCategory
        {
            get => NormalizeTileClusterCategory(m_TileClusterDebugByCategory);
            set => m_TileClusterDebugByCategory = NormalizeTileClusterCategory(value);
        }

        internal MaterialFeatureVariantDebug materialFeatureVariantDebug
        {
            get => NormalizeMaterialFeatureVariantDebug(m_MaterialFeatureVariantDebug);
            set => m_MaterialFeatureVariantDebug = NormalizeMaterialFeatureVariantDebug(value);
        }

        internal ClusterDebugMode clusterDebugMode
        {
            get => m_ClusterDebugMode;
            set => m_ClusterDebugMode = value;
        }

        internal float clusterDebugDistance
        {
            get => m_ClusterDebugDistance;
            set => m_ClusterDebugDistance = value;
        }

        internal ReGIRDebugVisualizationMode reGIRDebugMode
        {
            get => DeferredDebugViewPass.NormalizeReGIRVisualizationMode(m_ReGIRDebugMode);
            set
            {
                var normalized = DeferredDebugViewPass.NormalizeReGIRVisualizationMode(value);
                m_ReGIRDebugMode = normalized;
                if (normalized != ReGIRDebugVisualizationMode.None)
                    m_DebugViewCategory = DebugViewCategory.ReGIR;
                else if (m_DebugViewCategory == DebugViewCategory.ReGIR)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal float reGIRDebugOpacity
        {
            get => m_ReGIRDebugOpacity;
            set => m_ReGIRDebugOpacity = value;
        }

        internal ReferencedPathTracingTransportDebugMode
            referencedPathTracingTransportDebugMode
        {
            get => NormalizeReferencedPathTracingTransportDebugMode(
                m_ReferencedPathTracingTransportDebugMode);
            set => m_ReferencedPathTracingTransportDebugMode =
                NormalizeReferencedPathTracingTransportDebugMode(value);
        }

        internal ReferencedPathTracingEnvironmentDebugMode
            referencedPathTracingEnvironmentDebugMode
        {
            get => NormalizeReferencedPathTracingEnvironmentDebugMode(
                m_ReferencedPathTracingEnvironmentDebugMode);
            set => m_ReferencedPathTracingEnvironmentDebugMode =
                NormalizeReferencedPathTracingEnvironmentDebugMode(value);
        }

        internal ExposureDebugMode exposureMode
        {
            get => m_ExposureMode;
            set
            {
                m_ExposureMode = value;
                if (value != ExposureDebugMode.None)
                    m_DebugViewCategory = DebugViewCategory.Exposure;
                else if (m_DebugViewCategory == DebugViewCategory.Exposure)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal float debugExposure
        {
            get => m_DebugExposure;
            set => m_DebugExposure = value;
        }

        internal bool centerHistogramAroundMiddleGrey
        {
            get => m_CenterHistogramAroundMiddleGrey;
            set => m_CenterHistogramAroundMiddleGrey = value;
        }

        internal bool showTonemapCurveAlongHistogramView
        {
            get => m_ShowTonemapCurveAlongHistogramView;
            set => m_ShowTonemapCurveAlongHistogramView = value;
        }

        internal bool displayMaskOnly
        {
            get => m_DisplayMaskOnly;
            set => m_DisplayMaskOnly = value;
        }

        internal bool displayOnSceneOverlay
        {
            get => m_DisplayOnSceneOverlay;
            set => m_DisplayOnSceneOverlay = value;
        }

        internal float overlayAmount
        {
            get => m_OverlayAmount;
            set => m_OverlayAmount = value;
        }

        internal int arraySlice
        {
            get => m_ArraySlice;
            set => m_ArraySlice = value;
        }

        internal float overlayExposure
        {
            get => m_OverlayExposure;
            set => m_OverlayExposure = value;
        }

        internal float overlayOpacity
        {
            get => m_OverlayOpacity;
            set => m_OverlayOpacity = value;
        }

        internal OverlayDebugVisualizationMode visualizationMode
        {
            get => OverlayDebugPass.NormalizeVisualizationMode(m_VisualizationMode);
            set => m_VisualizationMode = OverlayDebugPass.NormalizeVisualizationMode(value);
        }

        internal OverlayDebugDepthMode depthMode
        {
            get => m_DepthMode;
            set => m_DepthMode = value;
        }

        internal float depthMipLevel
        {
            get => Mathf.Clamp01(m_DepthMipLevel);
            set => m_DepthMipLevel = Mathf.Clamp01(value);
        }

        internal bool depthRemapEnabled
        {
            get => m_DepthRemapEnabled;
            set => m_DepthRemapEnabled = value;
        }

        internal float depthRemapMin
        {
            get => Mathf.Min(Mathf.Clamp01(m_DepthRemapMin), depthRemapMax);
            set => m_DepthRemapMin = Mathf.Min(Mathf.Clamp01(value), depthRemapMax);
        }

        internal float depthRemapMax
        {
            get => Mathf.Max(Mathf.Clamp(m_DepthRemapMax, 0.01f, 1f), Mathf.Clamp01(m_DepthRemapMin));
            set => m_DepthRemapMax = Mathf.Max(Mathf.Clamp(value, 0.01f, 1f), Mathf.Clamp01(m_DepthRemapMin));
        }

        internal OverlayDebugChannelMode channelMode
        {
            get => OverlayDebugPass.NormalizeChannelMode(m_ChannelMode);
            set => m_ChannelMode = OverlayDebugPass.NormalizeChannelMode(value);
        }

        internal MaterialDebugVisualizationMode materialDebugMode
        {
            get => m_MaterialDebugMode;
            set
            {
                m_MaterialDebugMode = value;
                if (value != MaterialDebugVisualizationMode.None)
                    m_DebugViewCategory = DebugViewCategory.Material;
                else if (m_DebugViewCategory == DebugViewCategory.Material)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal float materialDebugExposure
        {
            get => m_MaterialDebugExposure;
            set => m_MaterialDebugExposure = value;
        }

        internal DebugViewCategory debugViewCategory
        {
            get => NormalizeDebugViewCategory(m_DebugViewCategory);
            set
            {
                var normalized = NormalizeDebugViewCategory(value);
                m_DebugViewCategory = normalized;
                switch (normalized)
                {
                    case DebugViewCategory.GPUDriven:
                        if (m_GPUDrivenDebugMode == GPUDrivenDebugViewMode.None)
                            m_GPUDrivenDebugMode = GPUDrivenDebugViewMode.Overview;
                        break;
                    case DebugViewCategory.Lumen:
                        if (m_LumenDebugMode == LumenDebugViewMode.None)
                            m_LumenDebugMode = LumenDebugViewMode.Overview;
                        break;
                    case DebugViewCategory.Material:
                        if (m_MaterialDebugMode == MaterialDebugVisualizationMode.None)
                            m_MaterialDebugMode = MaterialDebugVisualizationMode.BaseColor;
                        break;
                    case DebugViewCategory.Cluster:
                        if (m_TileClusterDebug == TileClusterDebug.None)
                            m_TileClusterDebug = TileClusterDebug.Cluster;
                        break;
                    case DebugViewCategory.Exposure:
                        if (m_ExposureMode == ExposureDebugMode.None)
                            m_ExposureMode = ExposureDebugMode.SceneEV100Values;
                        break;
                    case DebugViewCategory.VirtualTexture:
                        if (m_VirtualTextureVisualizationMode == VirtualTextureVisualizationMode.None
                            && m_TerrainRuntimeVirtualTextureDebugMode == TerrainRuntimeVirtualTextureDebugMode.None)
                            m_VirtualTextureVisualizationMode = VirtualTextureVisualizationMode.PhysicalAtlas;
                        break;
                    case DebugViewCategory.ReflectionProbes:
                        if (m_ReflectionProbeAtlasDebugMode == ReflectionProbeAtlasDebugMode.None)
                            m_ReflectionProbeAtlasDebugMode = ReflectionProbeAtlasDebugMode.Atlas;
                        break;
                    case DebugViewCategory.ToonOutline:
                        if (toonOutlineDebugMode == ToonOutlineDebugMode.None)
                            m_ToonOutlineDebugMode = ToonOutlineDebugMode.Compare;
                        break;
                    case DebugViewCategory.ReGIR:
                        if (m_ReGIRDebugMode == ReGIRDebugVisualizationMode.None)
                            m_ReGIRDebugMode = ReGIRDebugVisualizationMode.Cells;
                        break;
                }
            }
        }

        internal ToonOutlineDebugMode toonOutlineDebugMode
        {
            get => ToonOutlineDebugViewPass.Normalize(m_ToonOutlineDebugMode);
            set
            {
                m_ToonOutlineDebugMode = ToonOutlineDebugViewPass.Normalize(value);
                if (m_ToonOutlineDebugMode != ToonOutlineDebugMode.None)
                    m_DebugViewCategory = DebugViewCategory.ToonOutline;
                else if (m_DebugViewCategory == DebugViewCategory.ToonOutline)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal float toonOutlineSplit
        {
            get => Mathf.Clamp(m_ToonOutlineSplit, 0f, 100f);
            set => m_ToonOutlineSplit = Mathf.Clamp(value, 0f, 100f);
        }

        internal DebugViewPresentationMode debugViewPresentationMode
        {
            get => NormalizeDebugViewPresentationMode(m_DebugViewPresentationMode);
            set => m_DebugViewPresentationMode = NormalizeDebugViewPresentationMode(value);
        }

        internal float debugViewSliderSplit
        {
            get => Mathf.Clamp(m_DebugViewSliderSplit, 0f, 100f);
            set => m_DebugViewSliderSplit = Mathf.Clamp(value, 0f, 100f);
        }

        internal float debugViewOverlaySize
        {
            get => Mathf.Clamp(m_DebugViewOverlaySize, 0.15f, 0.75f);
            set => m_DebugViewOverlaySize = Mathf.Clamp(value, 0.15f, 0.75f);
        }

        internal DebugViewOverlayCorner debugViewOverlayCorner
        {
            get => NormalizeDebugViewOverlayCorner(m_DebugViewOverlayCorner);
            set => m_DebugViewOverlayCorner = NormalizeDebugViewOverlayCorner(value);
        }

        internal float debugViewOpacity
        {
            get => Mathf.Clamp01(m_DebugViewOpacity);
            set => m_DebugViewOpacity = Mathf.Clamp01(value);
        }

        internal OverlayDebugChannelMode debugViewChannelMode
        {
            get => OverlayDebugPass.NormalizeChannelMode(m_DebugViewChannelMode);
            set => m_DebugViewChannelMode = OverlayDebugPass.NormalizeChannelMode(value);
        }

        internal float debugViewExposure
        {
            get => Mathf.Clamp(m_DebugViewExposure, -16f, 16f);
            set => m_DebugViewExposure = Mathf.Clamp(value, -16f, 16f);
        }

        internal LumenDebugViewMode lumenDebugMode
        {
            get => m_LumenDebugMode;
            set
            {
                m_LumenDebugMode = value;
                if (value != LumenDebugViewMode.None)
                    m_DebugViewCategory = DebugViewCategory.Lumen;
                else if (m_DebugViewCategory == DebugViewCategory.Lumen)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal float lumenDebugExposure
        {
            get => debugViewExposure;
            set => debugViewExposure = value;
        }

        internal GPUDrivenDebugViewMode EffectiveGPUDrivenDebugMode =>
            debugViewCategory == DebugViewCategory.GPUDriven
                ? gpuDrivenDebugMode
                : GPUDrivenDebugViewMode.None;

        internal LumenDebugViewMode EffectiveLumenDebugMode =>
            debugViewCategory == DebugViewCategory.Lumen
                ? lumenDebugMode
                : LumenDebugViewMode.None;

        internal MaterialDebugVisualizationMode EffectiveMaterialDebugMode =>
            debugViewCategory == DebugViewCategory.Material
                ? materialDebugMode
                : MaterialDebugVisualizationMode.None;

        internal TileClusterDebug EffectiveClusterDebugMode =>
            debugViewCategory == DebugViewCategory.Cluster
                ? tileClusterDebug
                : TileClusterDebug.None;

        internal ExposureDebugMode EffectiveExposureDebugMode =>
            debugViewCategory == DebugViewCategory.Exposure
                ? exposureMode
                : ExposureDebugMode.None;

        internal VirtualTextureVisualizationMode EffectiveVirtualTextureVisualizationMode =>
            debugViewCategory == DebugViewCategory.VirtualTexture
                ? virtualTextureVisualizationMode
                : VirtualTextureVisualizationMode.None;

        internal TerrainRuntimeVirtualTextureDebugMode EffectiveTerrainRVTDebugMode =>
            debugViewCategory == DebugViewCategory.VirtualTexture
                ? terrainRuntimeVirtualTextureDebugMode
                : TerrainRuntimeVirtualTextureDebugMode.None;

        internal ReflectionProbeAtlasDebugMode EffectiveReflectionProbeAtlasDebugMode =>
            debugViewCategory == DebugViewCategory.ReflectionProbes
                ? reflectionProbeAtlasDebugMode
                : ReflectionProbeAtlasDebugMode.None;

        internal ReGIRDebugVisualizationMode EffectiveReGIRDebugMode =>
            debugViewCategory == DebugViewCategory.ReGIR
                ? reGIRDebugMode
                : ReGIRDebugVisualizationMode.None;

        internal ToonOutlineDebugMode EffectiveToonOutlineDebugMode =>
            debugViewCategory == DebugViewCategory.ToonOutline
                ? toonOutlineDebugMode
                : ToonOutlineDebugMode.None;

        internal bool HasActiveUnifiedDebugView =>
            EffectiveGPUDrivenDebugMode != GPUDrivenDebugViewMode.None
            || EffectiveLumenDebugMode != LumenDebugViewMode.None
            || EffectiveMaterialDebugMode != MaterialDebugVisualizationMode.None
            || EffectiveClusterDebugMode != TileClusterDebug.None
            || EffectiveExposureDebugMode != ExposureDebugMode.None
            || EffectiveVirtualTextureVisualizationMode != VirtualTextureVisualizationMode.None
            || EffectiveTerrainRVTDebugMode != TerrainRuntimeVirtualTextureDebugMode.None
            || EffectiveReflectionProbeAtlasDebugMode != ReflectionProbeAtlasDebugMode.None
            || EffectiveReGIRDebugMode != ReGIRDebugVisualizationMode.None
            || EffectiveToonOutlineDebugMode != ToonOutlineDebugMode.None;

        internal bool IsActiveUnifiedDebugViewOverview =>
            GPUDrivenDebugViewPass.IsOverview(EffectiveGPUDrivenDebugMode)
            || LumenDebugViewPass.IsOverview(EffectiveLumenDebugMode);

        internal GPUDrivenDebugViewMode gpuDrivenDebugMode
        {
            get => NormalizeGPUDrivenDebugMode(m_GPUDrivenDebugMode);
            set
            {
                var normalized = NormalizeGPUDrivenDebugMode(value);
                m_GPUDrivenDebugMode = normalized;
                if (normalized != GPUDrivenDebugViewMode.None)
                    m_DebugViewCategory = DebugViewCategory.GPUDriven;
                else if (m_DebugViewCategory == DebugViewCategory.GPUDriven)
                    m_DebugViewCategory = DebugViewCategory.None;
                switch (normalized)
                {
                    case GPUDrivenDebugViewMode.Instance:
                        m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.Instance;
                        break;
                    case GPUDrivenDebugViewMode.Cluster:
                        m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.Cluster;
                        break;
                    case GPUDrivenDebugViewMode.ClusterLOD:
                        m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.ClusterLOD;
                        break;
                    case GPUDrivenDebugViewMode.Triangle:
                        m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.Triangle;
                        break;
                    case GPUDrivenDebugViewMode.Wireframe:
                        m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.Wireframe;
                        break;
                    case GPUDrivenDebugViewMode.BarycentricCoordinates:
                        m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.BarycentricCoordinates;
                        break;
                }
            }
        }

        internal float gpuDrivenDebugExposure
        {
            get => debugViewExposure;
            set => debugViewExposure = value;
        }

        internal int gpuDrivenDebugHzbMip
        {
            get => Mathf.Clamp(m_GPUDrivenDebugHzbMip, 0, GPUDriven.VividGPUDrivenOcclusionHistorySystem.MaxMipCount - 1);
            set => m_GPUDrivenDebugHzbMip = Mathf.Clamp(value, 0, GPUDriven.VividGPUDrivenOcclusionHistorySystem.MaxMipCount - 1);
        }

        internal VisibilityBufferDebugVisualizationMode visibilityBufferDebugMode
        {
            get => NormalizeVisibilityBufferDebugMode(m_VisibilityBufferDebugMode);
            set => m_VisibilityBufferDebugMode = NormalizeVisibilityBufferDebugMode(value);
        }

        internal float visibilityBufferDebugExposure
        {
            get => Mathf.Clamp(m_VisibilityBufferDebugExposure, -16f, 16f);
            set => m_VisibilityBufferDebugExposure = Mathf.Clamp(value, -16f, 16f);
        }

        internal float visibilityBufferWireframeThickness
        {
            get => Mathf.Max(0.1f, m_VisibilityBufferWireframeThickness);
            set => m_VisibilityBufferWireframeThickness = Mathf.Max(0.1f, value);
        }

        internal VSMReceiverDebugMode vsmReceiverDebugMode
        {
            get => VSMReceiverDebugPass.NormalizeMode(m_VSMReceiverDebugMode);
            set => m_VSMReceiverDebugMode = VSMReceiverDebugPass.NormalizeMode(value);
        }

        internal int vsmDebugLocalLightIndex
        {
            get => Mathf.Clamp(m_VSMDebugLocalLightIndex, -1, 255);
            set => m_VSMDebugLocalLightIndex = Mathf.Clamp(value, -1, 255);
        }

        internal bool forceMeshletCullingFromMainCamera
        {
            get => m_ForceMeshletCullingFromMainCamera;
            set => m_ForceMeshletCullingFromMainCamera = value;
        }

        internal bool tsrPairedShadingGuides
        {
            get => m_TSRPairedShadingGuides;
            set => m_TSRPairedShadingGuides = value;
        }

        internal ReflectionProbeAtlasDebugMode reflectionProbeAtlasDebugMode
        {
            get => ReflectionProbeAtlasDebugViewPass.NormalizeDebugMode(m_ReflectionProbeAtlasDebugMode);
            set
            {
                var normalized = ReflectionProbeAtlasDebugViewPass.NormalizeDebugMode(value);
                m_ReflectionProbeAtlasDebugMode = normalized;
                if (normalized != ReflectionProbeAtlasDebugMode.None)
                    m_DebugViewCategory = DebugViewCategory.ReflectionProbes;
                else if (m_DebugViewCategory == DebugViewCategory.ReflectionProbes)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal int reflectionProbeAtlasArraySlice
        {
            get => ClampReflectionProbeAtlasArraySlice(m_ReflectionProbeAtlasArraySlice);
            set => m_ReflectionProbeAtlasArraySlice = ClampReflectionProbeAtlasArraySlice(value);
        }

        internal int reflectionProbeAtlasMipLevel
        {
            get => ClampReflectionProbeAtlasMipLevel(m_ReflectionProbeAtlasMipLevel);
            set => m_ReflectionProbeAtlasMipLevel = ClampReflectionProbeAtlasMipLevel(value);
        }

        internal float reflectionProbeAtlasExposure
        {
            get => m_ReflectionProbeAtlasExposure;
            set => m_ReflectionProbeAtlasExposure = value;
        }

        internal float slider
        {
            get => m_Slider;
            set => m_Slider = value;
        }

        internal VirtualTextureDebugMode virtualTextureDebugMode
        {
            get => m_VirtualTextureDebugMode;
            set => m_VirtualTextureDebugMode = value;
        }

        internal TerrainRuntimeVirtualTextureDebugMode terrainRuntimeVirtualTextureDebugMode
        {
            get => NormalizeTerrainRuntimeVirtualTextureDebugMode(m_TerrainRuntimeVirtualTextureDebugMode);
            set
            {
                var normalized = NormalizeTerrainRuntimeVirtualTextureDebugMode(value);
                m_TerrainRuntimeVirtualTextureDebugMode = normalized;
                if (normalized != TerrainRuntimeVirtualTextureDebugMode.None)
                    m_DebugViewCategory = DebugViewCategory.VirtualTexture;
                else if (m_DebugViewCategory == DebugViewCategory.VirtualTexture
                    && m_VirtualTextureVisualizationMode == VirtualTextureVisualizationMode.None)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal VirtualTextureVisualizationMode virtualTextureVisualizationMode
        {
            get => NormalizeVirtualTextureVisualizationMode(m_VirtualTextureVisualizationMode);
            set
            {
                var normalized = NormalizeVirtualTextureVisualizationMode(value);
                m_VirtualTextureVisualizationMode = normalized;
                if (normalized != VirtualTextureVisualizationMode.None)
                    m_DebugViewCategory = DebugViewCategory.VirtualTexture;
                else if (m_DebugViewCategory == DebugViewCategory.VirtualTexture
                    && m_TerrainRuntimeVirtualTextureDebugMode == TerrainRuntimeVirtualTextureDebugMode.None)
                    m_DebugViewCategory = DebugViewCategory.None;
            }
        }

        internal VirtualTextureVisualizationTarget virtualTextureVisualizationTarget
        {
            get => NormalizeVirtualTextureVisualizationTarget(m_VirtualTextureVisualizationTarget);
            set => m_VirtualTextureVisualizationTarget = NormalizeVirtualTextureVisualizationTarget(value);
        }

        internal VirtualTextureVisualizationLayer virtualTextureVisualizationLayer
        {
            get => NormalizeVirtualTextureVisualizationLayer(m_VirtualTextureVisualizationLayer);
            set => m_VirtualTextureVisualizationLayer = NormalizeVirtualTextureVisualizationLayer(value);
        }

        internal float virtualTextureVisualizationWorldPageSize
        {
            get => Mathf.Max(m_VirtualTextureVisualizationWorldPageSize, 0.001f);
            set => m_VirtualTextureVisualizationWorldPageSize = Mathf.Max(value, 0.001f);
        }

        internal float virtualTextureAdaptiveMipBiasOverride
        {
            get => Mathf.Clamp(
                m_VirtualTextureAdaptiveMipBiasOverride,
                DefaultVirtualTextureAdaptiveMipBiasOverride,
                VTAdaptiveMipBiasController.MaxMipBias);
            set => m_VirtualTextureAdaptiveMipBiasOverride = Mathf.Clamp(
                value,
                DefaultVirtualTextureAdaptiveMipBiasOverride,
                VTAdaptiveMipBiasController.MaxMipBias);
        }

        internal int virtualTextureFeedbackOverflowCountOverride
        {
            get => Mathf.Max(
                DefaultVirtualTextureFeedbackOverflowCountOverride,
                m_VirtualTextureFeedbackOverflowCountOverride);
            set => m_VirtualTextureFeedbackOverflowCountOverride = Mathf.Max(
                DefaultVirtualTextureFeedbackOverflowCountOverride,
                value);
        }

        internal int virtualTextureFallbackSampleCountOverride
        {
            get => Mathf.Max(
                DefaultVirtualTextureFallbackSampleCountOverride,
                m_VirtualTextureFallbackSampleCountOverride);
            set => m_VirtualTextureFallbackSampleCountOverride = Mathf.Max(
                DefaultVirtualTextureFallbackSampleCountOverride,
                value);
        }

        [Obsolete("VT visualization now emits a dedicated full-screen debug output.")]
        internal float virtualTextureVisualizationOverlayAmount
        {
            get => Mathf.Clamp01(m_VirtualTextureVisualizationOverlayAmount);
            set => m_VirtualTextureVisualizationOverlayAmount = Mathf.Clamp01(value);
        }

        [Obsolete("VT visualization now emits a dedicated full-screen debug output.")]
        internal float virtualTextureVisualizationOpacity
        {
            get => Mathf.Clamp01(m_VirtualTextureVisualizationOpacity);
            set => m_VirtualTextureVisualizationOpacity = Mathf.Clamp01(value);
        }

        internal VirtualTextureStatsViewMode virtualTextureStatsViewMode
        {
            get => m_VirtualTextureStatsViewMode;
            set => m_VirtualTextureStatsViewMode = value;
        }

        internal Camera virtualTextureStatsCamera
        {
            get => m_VirtualTextureStatsCamera;
            set => m_VirtualTextureStatsCamera = value;
        }

        public bool AreAnySettingsActive =>
            m_TileClusterDebug != TileClusterDebug.None
            || tileClusterDebugByCategory != TileClusterCategoryDebug.Punctual
            || materialFeatureVariantDebug != MaterialFeatureVariantDebug.All
            || m_ClusterDebugMode != ClusterDebugMode.VisualizeOpaque
            || !Mathf.Approximately(m_ClusterDebugDistance, 1f)
            || reGIRDebugMode != DefaultReGIRDebugMode
            || m_DebugViewCategory != DebugViewCategory.None
            || toonOutlineDebugMode != ToonOutlineDebugMode.None
            || !Mathf.Approximately(m_ToonOutlineSplit, DefaultDebugViewSliderSplit)
            || m_DebugViewPresentationMode != DebugViewPresentationMode.Fullscreen
            || !Mathf.Approximately(m_DebugViewSliderSplit, DefaultDebugViewSliderSplit)
            || !Mathf.Approximately(m_DebugViewOverlaySize, DefaultDebugViewOverlaySize)
            || m_DebugViewOverlayCorner != DebugViewOverlayCorner.TopRight
            || !Mathf.Approximately(m_DebugViewOpacity, DefaultDebugViewOpacity)
            || m_DebugViewChannelMode != OverlayDebugChannelMode.RGB
            || !Mathf.Approximately(m_DebugViewExposure, 0f)
            || m_LumenDebugMode != LumenDebugViewMode.None
            || lumenCaptureVisualizationFeedback
            || !Mathf.Approximately(m_ReGIRDebugOpacity, DefaultReGIRDebugOpacity)
            || referencedPathTracingTransportDebugMode
                != DefaultReferencedPathTracingTransportDebugMode
            || referencedPathTracingEnvironmentDebugMode
                != DefaultReferencedPathTracingEnvironmentDebugMode
            || m_ExposureMode != ExposureDebugMode.None
            || !Mathf.Approximately(m_DebugExposure, 0f)
            || m_CenterHistogramAroundMiddleGrey
            || !m_ShowTonemapCurveAlongHistogramView
            || m_DisplayMaskOnly
            || !m_DisplayOnSceneOverlay
            || !Mathf.Approximately(m_OverlayAmount, 0f)
            || m_ArraySlice != 0
            || !Mathf.Approximately(m_OverlayExposure, 0f)
            || !Mathf.Approximately(m_OverlayOpacity, 1f)
            || visualizationMode != OverlayDebugVisualizationMode.Auto
            || m_DepthMode != OverlayDebugDepthMode.Raw
            || !Mathf.Approximately(depthMipLevel, 0f)
            || m_DepthRemapEnabled
            || !Mathf.Approximately(depthRemapMin, 0f)
            || !Mathf.Approximately(depthRemapMax, 1f)
            || channelMode != OverlayDebugChannelMode.RGB
            || m_MaterialDebugMode != MaterialDebugVisualizationMode.None
            || !Mathf.Approximately(m_MaterialDebugExposure, 0f)
            || m_GPUDrivenDebugMode != GPUDrivenDebugViewMode.None
            || m_GPUDrivenDebugHzbMip != 0
            || m_VisibilityBufferDebugMode != VisibilityBufferDebugVisualizationMode.Cluster
            || !Mathf.Approximately(m_VisibilityBufferDebugExposure, 0f)
            || !Mathf.Approximately(
                visibilityBufferWireframeThickness,
                DefaultVisibilityBufferWireframeThickness)
            || m_ForceMeshletCullingFromMainCamera
            || vsmReceiverDebugMode != DefaultVSMReceiverDebugMode
            || vsmDebugLocalLightIndex != DefaultVSMDebugLocalLightIndex
            || m_TSRPairedShadingGuides
            || reflectionProbeAtlasDebugMode != ReflectionProbeAtlasDebugMode.None
            || m_ReflectionProbeAtlasArraySlice != 0
            || m_ReflectionProbeAtlasMipLevel != 0
            || !Mathf.Approximately(m_ReflectionProbeAtlasExposure, 0f)
            || !Mathf.Approximately(m_Slider, 50f)
            || m_VirtualTextureDebugMode != VirtualTextureDebugMode.None
            || terrainRuntimeVirtualTextureDebugMode != TerrainRuntimeVirtualTextureDebugMode.None
            || virtualTextureVisualizationMode != VirtualTextureVisualizationMode.None
            || virtualTextureAdaptiveMipBiasOverride >= 0f
            || virtualTextureFeedbackOverflowCountOverride >= 0
            || virtualTextureFallbackSampleCountOverride >= 0
            || m_VirtualTextureStatsViewMode != VirtualTextureStatsViewMode.Auto
            || m_VirtualTextureStatsCamera != null;

        public IDebugDisplaySettingsPanelDisposable CreatePanel()
        {
            return new SettingsPanel(this);
        }

        public void Reset()
        {
            m_TileClusterDebug = TileClusterDebug.None;
            m_TileClusterDebugByCategory = TileClusterCategoryDebug.Punctual;
            m_MaterialFeatureVariantDebug = MaterialFeatureVariantDebug.All;
            m_ClusterDebugMode = ClusterDebugMode.VisualizeOpaque;
            m_ClusterDebugDistance = 1f;
            m_ReGIRDebugMode = DefaultReGIRDebugMode;
            m_ReGIRDebugOpacity = DefaultReGIRDebugOpacity;
            m_DebugViewCategory = DebugViewCategory.None;
            m_DebugViewPresentationMode = DebugViewPresentationMode.Fullscreen;
            m_ToonOutlineDebugMode = ToonOutlineDebugMode.None;
            m_ToonOutlineSplit = DefaultDebugViewSliderSplit;
            m_DebugViewSliderSplit = DefaultDebugViewSliderSplit;
            m_DebugViewOverlaySize = DefaultDebugViewOverlaySize;
            m_DebugViewOverlayCorner = DebugViewOverlayCorner.TopRight;
            m_DebugViewOpacity = DefaultDebugViewOpacity;
            m_DebugViewChannelMode = OverlayDebugChannelMode.RGB;
            m_DebugViewExposure = 0f;
            m_LumenDebugMode = LumenDebugViewMode.None;
            lumenCaptureVisualizationFeedback = false;
            m_ReferencedPathTracingTransportDebugMode =
                DefaultReferencedPathTracingTransportDebugMode;
            m_ReferencedPathTracingEnvironmentDebugMode =
                DefaultReferencedPathTracingEnvironmentDebugMode;
            m_ExposureMode = ExposureDebugMode.None;
            m_DebugExposure = 0f;
            m_CenterHistogramAroundMiddleGrey = false;
            m_ShowTonemapCurveAlongHistogramView = true;
            m_DisplayMaskOnly = false;
            m_DisplayOnSceneOverlay = true;
            m_OverlayAmount = 0f;
            m_ArraySlice = 0;
            m_OverlayExposure = 0f;
            m_OverlayOpacity = 1f;
            m_VisualizationMode = OverlayDebugVisualizationMode.Auto;
            m_DepthMode = OverlayDebugDepthMode.Raw;
            m_DepthMipLevel = 0f;
            m_DepthRemapEnabled = false;
            m_DepthRemapMin = 0f;
            m_DepthRemapMax = 1f;
            m_ChannelMode = OverlayDebugChannelMode.RGB;
            m_MaterialDebugMode = MaterialDebugVisualizationMode.None;
            m_MaterialDebugExposure = 0f;
            m_GPUDrivenDebugMode = GPUDrivenDebugViewMode.None;
            m_GPUDrivenDebugHzbMip = 0;
            m_VisibilityBufferDebugMode = VisibilityBufferDebugVisualizationMode.Cluster;
            m_VisibilityBufferDebugExposure = 0f;
            m_VisibilityBufferWireframeThickness =
                DefaultVisibilityBufferWireframeThickness;
            m_ForceMeshletCullingFromMainCamera = false;
            m_VSMReceiverDebugMode = DefaultVSMReceiverDebugMode;
            m_VSMDebugLocalLightIndex = DefaultVSMDebugLocalLightIndex;
            m_TSRPairedShadingGuides = false;
            m_ReflectionProbeAtlasDebugMode = ReflectionProbeAtlasDebugMode.None;
            m_ReflectionProbeAtlasArraySlice = 0;
            m_ReflectionProbeAtlasMipLevel = 0;
            m_ReflectionProbeAtlasExposure = 0f;
            m_Slider = 50f;
            m_VirtualTextureDebugMode = VirtualTextureDebugMode.None;
            m_TerrainRuntimeVirtualTextureDebugMode = TerrainRuntimeVirtualTextureDebugMode.None;
            m_VirtualTextureVisualizationMode = VirtualTextureVisualizationMode.None;
            m_VirtualTextureVisualizationTarget = VirtualTextureVisualizationTarget.Auto;
            m_VirtualTextureVisualizationLayer = VirtualTextureVisualizationLayer.BaseColor;
            m_VirtualTextureVisualizationWorldPageSize =
                DefaultVirtualTextureVisualizationWorldPageSize;
            m_VirtualTextureAdaptiveMipBiasOverride =
                DefaultVirtualTextureAdaptiveMipBiasOverride;
            m_VirtualTextureFeedbackOverflowCountOverride =
                DefaultVirtualTextureFeedbackOverflowCountOverride;
            m_VirtualTextureFallbackSampleCountOverride =
                DefaultVirtualTextureFallbackSampleCountOverride;
            m_VirtualTextureVisualizationOverlayAmount = 0f;
            m_VirtualTextureVisualizationOpacity = 1f;
            m_VirtualTextureStatsViewMode = VirtualTextureStatsViewMode.Auto;
            m_VirtualTextureStatsCamera = null;
        }

        private static VirtualTextureVisualizationMode NormalizeVirtualTextureVisualizationMode(
            VirtualTextureVisualizationMode value)
        {
            return value == VirtualTextureVisualizationMode.None
                || value is >= VirtualTextureVisualizationMode.PhysicalAtlas
                    and <= VirtualTextureVisualizationMode.ResolvedWorldPosition
                    ? value
                    : VirtualTextureVisualizationMode.None;
        }

        private static TerrainRuntimeVirtualTextureDebugMode
            NormalizeTerrainRuntimeVirtualTextureDebugMode(
                TerrainRuntimeVirtualTextureDebugMode value)
        {
            return value is >= TerrainRuntimeVirtualTextureDebugMode.None
                and <= TerrainRuntimeVirtualTextureDebugMode.ResolvedSurface
                    ? value
                    : TerrainRuntimeVirtualTextureDebugMode.None;
        }

        private static DebugViewCategory NormalizeDebugViewCategory(DebugViewCategory value)
        {
            return value is >= DebugViewCategory.None and <= DebugViewCategory.ToonOutline
                ? value
                : DebugViewCategory.None;
        }

        private static DebugViewPresentationMode NormalizeDebugViewPresentationMode(DebugViewPresentationMode value)
        {
            return value is >= DebugViewPresentationMode.Fullscreen and <= DebugViewPresentationMode.Overlay
                ? value
                : DebugViewPresentationMode.Fullscreen;
        }

        private static DebugViewOverlayCorner NormalizeDebugViewOverlayCorner(DebugViewOverlayCorner value)
        {
            return value is >= DebugViewOverlayCorner.TopRight and <= DebugViewOverlayCorner.BottomLeft
                ? value
                : DebugViewOverlayCorner.TopRight;
        }

        private static GPUDrivenDebugViewMode NormalizeGPUDrivenDebugMode(
            GPUDrivenDebugViewMode value)
        {
            return value is >= GPUDrivenDebugViewMode.None
                and <= GPUDrivenDebugViewMode.VisibilityDepth
                    ? value
                    : GPUDrivenDebugViewMode.None;
        }

        private static VisibilityBufferDebugVisualizationMode NormalizeVisibilityBufferDebugMode(
            VisibilityBufferDebugVisualizationMode value)
        {
            return value is >= VisibilityBufferDebugVisualizationMode.Instance
                and <= VisibilityBufferDebugVisualizationMode.BarycentricCoordinates
                    ? value
                    : VisibilityBufferDebugVisualizationMode.Cluster;
        }

        private static VirtualTextureVisualizationTarget NormalizeVirtualTextureVisualizationTarget(
            VirtualTextureVisualizationTarget value)
        {
            return value is >= VirtualTextureVisualizationTarget.Auto
                and <= VirtualTextureVisualizationTarget.FirstAvailable
                    ? value
                    : VirtualTextureVisualizationTarget.Auto;
        }

        private static VirtualTextureVisualizationLayer NormalizeVirtualTextureVisualizationLayer(
            VirtualTextureVisualizationLayer value)
        {
            return value is >= VirtualTextureVisualizationLayer.BaseColor
                and <= VirtualTextureVisualizationLayer.Mask
                    ? value
                    : VirtualTextureVisualizationLayer.BaseColor;
        }

        private static ReferencedPathTracingTransportDebugMode
            NormalizeReferencedPathTracingTransportDebugMode(
                ReferencedPathTracingTransportDebugMode value)
        {
            return value is >= ReferencedPathTracingTransportDebugMode.NeePdfs
                and <= ReferencedPathTracingTransportDebugMode
                    .StochasticTransparency
                    ? value
                    : ReferencedPathTracingTransportDebugMode.Combined;
        }

        private static ReferencedPathTracingEnvironmentDebugMode
            NormalizeReferencedPathTracingEnvironmentDebugMode(
                ReferencedPathTracingEnvironmentDebugMode value)
        {
            return value is
                ReferencedPathTracingEnvironmentDebugMode.EnvironmentOnly
                or ReferencedPathTracingEnvironmentDebugMode.PrimaryBackgroundOnly
                or ReferencedPathTracingEnvironmentDebugMode.IndirectMissOnly
                    ? value
                    : ReferencedPathTracingEnvironmentDebugMode.Combined;
        }

        private static TileClusterCategoryDebug NormalizeTileClusterCategory(TileClusterCategoryDebug value)
        {
            const int supportedMask =
                (int)TileClusterCategoryDebug.Punctual
                | (int)TileClusterCategoryDebug.Area
                | (int)TileClusterCategoryDebug.Environment
                | (int)TileClusterCategoryDebug.Decal;
            var normalized = (TileClusterCategoryDebug)((int)value & supportedMask);
            return normalized == 0
                ? TileClusterCategoryDebug.Punctual
                : normalized;
        }

        private static MaterialFeatureVariantDebug NormalizeMaterialFeatureVariantDebug(MaterialFeatureVariantDebug value)
        {
            return value switch
            {
                MaterialFeatureVariantDebug.All => MaterialFeatureVariantDebug.All,
                MaterialFeatureVariantDebug.FastSlab => MaterialFeatureVariantDebug.FastSlab,
                MaterialFeatureVariantDebug.GeneralSlab => MaterialFeatureVariantDebug.GeneralSlab,
                MaterialFeatureVariantDebug.DualSlab => MaterialFeatureVariantDebug.DualSlab,
                MaterialFeatureVariantDebug.CatchAll => MaterialFeatureVariantDebug.CatchAll,
                _ => MaterialFeatureVariantDebug.All,
            };
        }

        private static int ClampReflectionProbeAtlasArraySlice(int value)
        {
            var sliceCount = VividReflectionProbeAtlasSystem.GetAtlasDebugSliceCount();
            return sliceCount > 0
                ? Mathf.Clamp(value, 0, sliceCount - 1)
                : Mathf.Max(0, value);
        }

        private static int ClampReflectionProbeAtlasMipLevel(int value)
        {
            var mipCount = VividReflectionProbeAtlasSystem.GetAtlasDebugMipCount();
            return mipCount > 0
                ? Mathf.Clamp(value, 0, mipCount - 1)
                : Mathf.Max(0, value);
        }

        private static class Strings
        {
            public const string RootName = "VividRP Debug";
            public const string ClusterName = "Cluster";
            public const string ReGIRName = "ReGIR";
            public const string ReferencedPathTracingName =
                "Reference Path Tracing";
            public const string ExposureName = "Exposure";
            public const string OverlayName = "Overlay";
            public const string MaterialName = "Material";
            public const string VisibilityBufferName = "Visibility Buffer";
            public const string VirtualShadowMapName = "Virtual Shadow Map";

            public static readonly NameAndTooltip VSMReceiverMode = new()
            {
                name = "Receiver Mode",
                tooltip = "VSM receiver visualization shown by the connected VSMReceiverDebugPass output. Levels are zero-based. Cache State and Virtual Page inspect the preferred page. Local modes inspect Point/Spot VSM masks, mip levels, cache hits, and SMRT cost."
            };
            public static readonly NameAndTooltip VSMLocalLightIndex = new()
            {
                name = "Local Light Index",
                tooltip = "Filter Local VSM receiver debug modes to a specific PunctualLight index (-1 inspects all covering local lights)."
            };
            public const string ReflectionProbeAtlasName = "Reflection Probe Atlas";
            public const string SliderName = "Slider";
            public const string VirtualTextureName = "Virtual Texture";

            public static readonly NameAndTooltip TileClusterDebug = new()
            {
                name = "Mode",
                tooltip = "Select the cluster debug visualization mode."
            };

            public static readonly NameAndTooltip TileClusterDebugByCategory = new()
            {
                name = "Categories",
                tooltip = "Select which light categories are included in the cluster debug view."
            };

            public static readonly NameAndTooltip MaterialFeatureVariantDebug = new()
            {
                name = "Deferred Class",
                tooltip = "Select which deferred export class is shown in the material class tile view."
            };

            public static readonly NameAndTooltip ClusterDebugMode = new()
            {
                name = "Slice Mode",
                tooltip = "Choose how the cluster debug pass visualizes clustered lighting."
            };

            public static readonly NameAndTooltip ClusterDebugDistance = new()
            {
                name = "Distance",
                tooltip = "Distance used when visualizing cluster slices."
            };

            public static readonly NameAndTooltip ReGIRDebugMode = new()
            {
                name = "Mode",
                tooltip = "Select the ReGIR debug visualization mode."
            };

            public static readonly NameAndTooltip ReGIRDebugOpacity = new()
            {
                name = "Opacity",
                tooltip = "Opacity of the ReGIR debug overlay."
            };

            public static readonly NameAndTooltip
                ReferencedPathTracingTransportDebugMode = new()
                {
                    name = "Transport",
                    tooltip =
                        "Select the Reference Path Tracing transport diagnostic written to DebugTexture."
                };

            public static readonly NameAndTooltip
                ReferencedPathTracingEnvironmentDebugMode = new()
                {
                    name = "Environment",
                    tooltip =
                        "Select the Reference Path Tracing environment diagnostic written to DebugTexture."
                };

            public static readonly NameAndTooltip ExposureMode = new()
            {
                name = "Mode",
                tooltip = "Select the exposure debug visualization mode."
            };

            public static readonly NameAndTooltip DebugExposure = new()
            {
                name = "Debug Exposure",
                tooltip = "Exposure override used by the exposure debug views."
            };

            public static readonly NameAndTooltip CenterHistogramAroundMiddleGrey = new()
            {
                name = "Center Histogram Around Middle Grey",
                tooltip = "Center the histogram around middle grey."
            };

            public static readonly NameAndTooltip ShowTonemapCurveAlongHistogramView = new()
            {
                name = "Show Tonemap Curve Along Histogram View",
                tooltip = "Overlay the tonemap curve in histogram mode."
            };

            public static readonly NameAndTooltip DisplayMaskOnly = new()
            {
                name = "Display Mask Only",
                tooltip = "Only show the exposure metering mask."
            };

            public static readonly NameAndTooltip DisplayOnSceneOverlay = new()
            {
                name = "Display On Scene Overlay",
                tooltip = "Draw the exposure debug visualization as a scene overlay."
            };

            public static readonly NameAndTooltip OverlayAmount = new()
            {
                name = "Overlay Amount",
                tooltip = "Controls the size of the overlay viewport."
            };

            public static readonly NameAndTooltip ArraySlice = new()
            {
                name = "Array Slice",
                tooltip = "Slice index for texture array debug overlays."
            };

            public static readonly NameAndTooltip OverlayExposure = new()
            {
                name = "Exposure",
                tooltip = "Exposure compensation applied to the overlay."
            };

            public static readonly NameAndTooltip OverlayOpacity = new()
            {
                name = "Opacity",
                tooltip = "Opacity of the overlay debug image."
            };

            public static readonly NameAndTooltip VisualizationMode = new()
            {
                name = "Visualization Mode",
                tooltip = "Select how the overlay debug texture is visualized."
            };

            public static readonly NameAndTooltip DepthMode = new()
            {
                name = "Depth Mode",
                tooltip = "Select how depth textures are visualized in the overlay."
            };

            public static readonly NameAndTooltip DepthMipLevel = new()
            {
                name = "Depth Mip Level",
                tooltip = "Normalized mip level used when sampling depth pyramid debug textures."
            };

            public static readonly NameAndTooltip DepthRemapEnabled = new()
            {
                name = "Enable Depth Remap",
                tooltip = "Remap depth visualization to a normalized eye-depth range."
            };

            public static readonly NameAndTooltip DepthRemapMin = new()
            {
                name = "Depth Remap Min",
                tooltip = "Minimum normalized depth range used by depth remapping."
            };

            public static readonly NameAndTooltip DepthRemapMax = new()
            {
                name = "Depth Remap Max",
                tooltip = "Maximum normalized depth range used by depth remapping."
            };

            public static readonly NameAndTooltip ChannelMode = new()
            {
                name = "Channel Mode",
                tooltip = "Select which debug texture channel is displayed in the overlay."
            };

            public static readonly NameAndTooltip MaterialDebugMode = new()
            {
                name = "Mode",
                tooltip = "Select the material GBuffer value to visualize."
            };

            public static readonly NameAndTooltip MaterialDebugExposure = new()
            {
                name = "Exposure",
                tooltip = "Exposure compensation applied to HDR material debug values."
            };

            public static readonly NameAndTooltip DebugViewCategoryLabel = new()
            {
                name = "Category",
                tooltip = "Select which subsystem produces the active zero-graph-edit debug view (mutually exclusive)."
            };

            public static readonly NameAndTooltip ToonOutlineMode = new()
            {
                name = "Outline View",
                tooltip = "Compare the inverted hull and hand-drawn strokes on white paper or in two independently resolved TSR frames."
            };

            public static readonly NameAndTooltip DebugViewPresentationModeLabel = new()
            {
                name = "Display Mode",
                tooltip = "Choose how the debug view is composited over the rendered frame: Fullscreen, Slider split-compare, or corner Overlay (PiP)."
            };

            public static readonly NameAndTooltip DebugViewSliderSplitLabel = new()
            {
                name = "Slider Split (%)",
                tooltip = "Horizontal split position (0% = full debug view, 100% = full normal scene)."
            };

            public static readonly NameAndTooltip DebugViewOverlayCornerLabel = new()
            {
                name = "Overlay Corner",
                tooltip = "Screen corner where the Picture-in-Picture overlay is anchored."
            };

            public static readonly NameAndTooltip DebugViewOverlaySizeLabel = new()
            {
                name = "Overlay Size",
                tooltip = "Fraction of the viewport covered by the Picture-in-Picture debug overlay."
            };

            public static readonly NameAndTooltip DebugViewOpacityLabel = new()
            {
                name = "Opacity",
                tooltip = "Blend opacity of the debug view over the normal rendered scene."
            };

            public static readonly NameAndTooltip DebugViewChannelModeLabel = new()
            {
                name = "Channel",
                tooltip = "Isolate RGB or an individual R/G/B/A channel from the active debug view."
            };

            public static readonly NameAndTooltip DebugViewExposureLabel = new()
            {
                name = "Exposure (EV)",
                tooltip = "Exposure compensation applied to the active debug view."
            };

            public static readonly NameAndTooltip GPUDrivenDebugView = new()
            {
                name = "View",
                tooltip = "Visualize GPUDriven VisibilityBuffer, LOD, rasterizer paths, Nanite Tessellation, and HZB directly after post-processing without editing RenderGraph."
            };

            public static readonly NameAndTooltip GPUDrivenDebugExposure = new()
            {
                name = "Exposure (EV)",
                tooltip = "Exposure compensation applied to the GPUDriven debug view."
            };

            public static readonly NameAndTooltip GPUDrivenDebugHzbMip = new()
            {
                name = "HZB Mip Level",
                tooltip = "Mip level sampled from the current frame occluder depth pyramid (HZB)."
            };

            public static readonly NameAndTooltip VisibilityBufferDebugMode = new()
            {
                name = "Mode",
                tooltip = "Select how visibility buffer values are visualized."
            };

            public static readonly NameAndTooltip VisibilityBufferDebugExposure = new()
            {
                name = "Exposure",
                tooltip = "Exposure compensation applied to the visibility buffer debug view."
            };

            public static readonly NameAndTooltip VisibilityBufferWireframeThickness = new()
            {
                name = "Wireframe Thickness",
                tooltip = "Wire thickness in pixels when the resolve visualization mode is Wireframe."
            };

            public static readonly NameAndTooltip ForceMeshletCullingFromMainCamera = new()
            {
                name = "Force Culling From Main Camera",
                tooltip = "Use the scene MainCamera and its camera-relative HZB history when building meshlet GPU culling parameters."
            };

            public static readonly NameAndTooltip ReflectionProbeAtlasDebugMode = new()
            {
                name = "Mode",
                tooltip = "Select the reflection probe atlas debug visualization mode."
            };

            public static readonly NameAndTooltip ReflectionProbeAtlasArraySlice = new()
            {
                name = "Slice",
                tooltip = "Array slice sampled from the reflection probe atlas."
            };

            public static readonly NameAndTooltip ReflectionProbeAtlasMipLevel = new()
            {
                name = "Mip",
                tooltip = "Mip level sampled from the reflection probe atlas."
            };

            public static readonly NameAndTooltip ReflectionProbeAtlasExposure = new()
            {
                name = "Exposure",
                tooltip = "Exposure compensation applied to the reflection probe atlas debug view."
            };

            public static readonly NameAndTooltip Slider = new()
            {
                name = "Slider",
                tooltip = "Split position for the slider debug pass."
            };

            public static readonly NameAndTooltip VirtualTextureDebugMode = new()
            {
                name = "Mode",
                tooltip = "Select the virtual texture debug visualization mode."
            };

            public static readonly NameAndTooltip TerrainRuntimeVirtualTextureDebugMode = new()
            {
                name = "Terrain RVT Visualization",
                tooltip = "Clipmap Level uses red/green/blue for levels 0/1/2 and gray for Composite. Page Residency uses green for an exact hit, yellow for a coarser RVT fallback, red for a missing eligible page, and gray for intentional Composite fallback. Resolved Surface writes the selected resident RVT layer directly to the visualization output."
            };

            public static readonly NameAndTooltip VirtualTextureVisualizationMode = new()
            {
                name = "Visualization Mode",
                tooltip = "Select the virtual texture visualization. None disables the visualization pass output."
            };

            public static readonly NameAndTooltip VirtualTextureVisualizationTarget = new()
            {
                name = "Visualization Target",
                tooltip = "Select the virtual texture space visualized by the pass."
            };

            public static readonly NameAndTooltip VirtualTextureVisualizationLayer = new()
            {
                name = "Visualization Layer",
                tooltip = "Select the Base Color, Normal, or Mask layer displayed by atlas and resolved-page views. RVT Resolved Surface displays Mask as Metallic/AO/Smoothness in RGB."
            };

            public static readonly NameAndTooltip VirtualTextureVisualizationWorldPageSize = new()
            {
                name = "World Units Per Page",
                tooltip = "Set the XZ-world projection scale used by Resolved Page Content. One projected virtual page spans this many world units."
            };

            public static readonly NameAndTooltip VirtualTextureAdaptiveMipBiasOverride = new()
            {
                name = "Adaptive Mip Bias Override",
                tooltip = "Use -1 for adaptive control, or 0 through 4 to force a fixed mip bias for A/B validation."
            };

            public static readonly NameAndTooltip VirtualTextureFeedbackOverflowCountOverride = new()
            {
                name = "Feedback Overflow Count Override",
                tooltip = "Use -1 for measured fault overflow, or 0 and above to replace only the Adaptive Mip Bias controller input. Resident overflow and the displayed raw statistics remain unmodified. Set Adaptive Mip Bias Override to -1 for this input to affect rendering."
            };

            public static readonly NameAndTooltip VirtualTextureFallbackSampleCountOverride = new()
            {
                name = "Fallback Sample Count Override",
                tooltip = "Use -1 for measured nonresident fallback samples, or 0 and above to replace only the Adaptive Mip Bias controller input. Resident transition fallback and the displayed raw statistics remain unmodified. Set Adaptive Mip Bias Override to -1 for this input to affect rendering."
            };

            public static readonly NameAndTooltip VirtualTextureResetState = new()
            {
                name = "Reset VT State",
                tooltip = "Clear virtual texture residency, pending streaming work, feedback history, decoded chunks, and adaptive mip bias. Registered spaces and allocations are preserved."
            };

            public static readonly NameAndTooltip VirtualTextureStatsViewMode = new()
            {
                name = "Stats Source",
                tooltip = "Select which camera view supplies the virtual texture statistics."
            };

            public static readonly NameAndTooltip VirtualTextureStatsCamera = new()
            {
                name = "Stats Camera",
                tooltip = "Camera used when the virtual texture stats source is set to Selected Camera."
            };
        }

        [DisplayInfo(name = "Rendering", order = 6)]
        private sealed class SettingsPanel : DebugDisplaySettingsPanel<VividRenderingDebugSettingsData>
        {
            public SettingsPanel(VividRenderingDebugSettingsData data)
                : base(data)
            {
                AddWidget(CreateRootFoldout(data));
            }

            private static DebugUI.Foldout CreateRootFoldout(VividRenderingDebugSettingsData data)
            {
                var root = new DebugUI.Foldout
                {
                    displayName = Strings.RootName,
                    isHeader = true,
                    opened = true,
                };

                root.children.Add(CreateUnifiedDebugViewFoldout(data));
                root.children.Add(CreateGPUDrivenToolsFoldout(data));
                root.children.Add(
                    CreateReferencedPathTracingFoldout(data));
                root.children.Add(CreateVirtualShadowMapFoldout(data));
                root.children.Add(new DebugUI.BoolField
                {
                    displayName = "TSR Paired Shading Guides (Experimental)",
                    tooltip = "Compare low-frequency input and history guides when relaxing TSR history clipping. Adds GPU work, temporary textures and persistent guide history; disabled by default pending demonstrated quality benefit.",
                    getter = () => data.tsrPairedShadingGuides,
                    setter = value => data.tsrPairedShadingGuides = value,
                });
                root.children.Add(CreateVirtualTextureFoldout(data));
                root.children.Add(CreateOverlayFoldout(data));
                root.children.Add(CreateSliderFoldout(data));
                return root;
            }

            private static DebugUI.Foldout CreateUnifiedDebugViewFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = "Debug View",
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.DebugViewCategoryLabel,
                    () => data.debugViewCategory,
                    value => data.debugViewCategory = value));

                var gpuDrivenViewField = CreateEnumField(
                    Strings.GPUDrivenDebugView,
                    () => data.gpuDrivenDebugMode,
                    value => data.gpuDrivenDebugMode = value);
                gpuDrivenViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.GPUDriven;
                foldout.children.Add(gpuDrivenViewField);

                var lumenViewField = CreateEnumField(
                    new NameAndTooltip { name = "View", tooltip = "Visualize realtime GI and its tracing data after post-processing." },
                    () => data.lumenDebugMode,
                    value => data.lumenDebugMode = value);
                lumenViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.Lumen;
                foldout.children.Add(lumenViewField);

                var materialViewField = CreateEnumField(
                    Strings.MaterialDebugMode,
                    () => data.materialDebugMode,
                    value => data.materialDebugMode = value);
                materialViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.Material;
                foldout.children.Add(materialViewField);

                var clusterViewField = CreateEnumField(
                    Strings.TileClusterDebug,
                    () => data.tileClusterDebug,
                    value => data.tileClusterDebug = value);
                clusterViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.Cluster;
                foldout.children.Add(clusterViewField);

                var exposureViewField = CreateEnumField(
                    Strings.ExposureMode,
                    () => data.exposureMode,
                    value => data.exposureMode = value);
                exposureViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.Exposure;
                foldout.children.Add(exposureViewField);

                var vtViewField = CreateEnumField(
                    Strings.VirtualTextureVisualizationMode,
                    () => data.virtualTextureVisualizationMode,
                    value => data.virtualTextureVisualizationMode = value);
                vtViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.VirtualTexture;
                foldout.children.Add(vtViewField);

                var rvtViewField = CreateEnumField(
                    Strings.TerrainRuntimeVirtualTextureDebugMode,
                    () => data.terrainRuntimeVirtualTextureDebugMode,
                    value => data.terrainRuntimeVirtualTextureDebugMode = value);
                rvtViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.VirtualTexture;
                foldout.children.Add(rvtViewField);

                var probeAtlasViewField = CreateEnumField(
                    Strings.ReflectionProbeAtlasDebugMode,
                    () => data.reflectionProbeAtlasDebugMode,
                    value => data.reflectionProbeAtlasDebugMode = value);
                probeAtlasViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.ReflectionProbes;
                foldout.children.Add(probeAtlasViewField);

                var regirViewField = CreateEnumField(
                    Strings.ReGIRDebugMode,
                    () => data.reGIRDebugMode,
                    value => data.reGIRDebugMode = value);
                regirViewField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.ReGIR;
                foldout.children.Add(regirViewField);

                var toonOutlineField = CreateEnumField(
                    Strings.ToonOutlineMode,
                    () => data.toonOutlineDebugMode,
                    value => data.toonOutlineDebugMode = value);
                toonOutlineField.isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.ToonOutline;
                foldout.children.Add(toonOutlineField);
                foldout.children.Add(new DebugUI.FloatField
                {
                    displayName = "Hull / Ink Split (%)",
                    tooltip = "Drag across the same pose. 0% shows all hand-drawn strokes and 100% shows only the hull.",
                    getter = () => data.toonOutlineSplit,
                    setter = value => data.toonOutlineSplit = value,
                    min = () => 0f,
                    max = () => 100f,
                    isHiddenCallback = () => data.EffectiveToonOutlineDebugMode != ToonOutlineDebugMode.TsrCompare
                        && (data.EffectiveToonOutlineDebugMode != ToonOutlineDebugMode.Compare
                            || data.debugViewChannelMode != OverlayDebugChannelMode.RGB),
                });

                foldout.children.Add(new DebugUI.Value
                {
                    displayName = "Legend",
                    getter = () => GetActiveUnifiedDebugViewLegend(data),
                    isHiddenCallback = () => !data.HasActiveUnifiedDebugView,
                });

                // TSR comparison already has a full-frame wipe. Leave the other views' controls intact.
                bool HideCompositeControls() => !data.HasActiveUnifiedDebugView
                    || data.EffectiveToonOutlineDebugMode == ToonOutlineDebugMode.TsrCompare;

                var presentationField = CreateEnumField(
                    Strings.DebugViewPresentationModeLabel,
                    () => data.debugViewPresentationMode,
                    value => data.debugViewPresentationMode = value);
                presentationField.isHiddenCallback = () =>
                    HideCompositeControls() || data.IsActiveUnifiedDebugViewOverview;
                foldout.children.Add(presentationField);

                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DebugViewSliderSplitLabel,
                    getter = () => data.debugViewSliderSplit,
                    setter = value => data.debugViewSliderSplit = value,
                    min = () => 0f,
                    max = () => 100f,
                    isHiddenCallback = () =>
                        HideCompositeControls()
                        || data.IsActiveUnifiedDebugViewOverview
                        || data.debugViewPresentationMode != DebugViewPresentationMode.Slider,
                });

                var overlayCornerField = CreateEnumField(
                    Strings.DebugViewOverlayCornerLabel,
                    () => data.debugViewOverlayCorner,
                    value => data.debugViewOverlayCorner = value);
                overlayCornerField.isHiddenCallback = () =>
                    HideCompositeControls()
                    || data.IsActiveUnifiedDebugViewOverview
                    || data.debugViewPresentationMode != DebugViewPresentationMode.Overlay;
                foldout.children.Add(overlayCornerField);

                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DebugViewOverlaySizeLabel,
                    getter = () => data.debugViewOverlaySize,
                    setter = value => data.debugViewOverlaySize = value,
                    min = () => 0.15f,
                    max = () => 0.75f,
                    isHiddenCallback = () =>
                        HideCompositeControls()
                        || data.IsActiveUnifiedDebugViewOverview
                        || data.debugViewPresentationMode != DebugViewPresentationMode.Overlay,
                });

                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DebugViewOpacityLabel,
                    getter = () => data.debugViewOpacity,
                    setter = value => data.debugViewOpacity = value,
                    min = () => 0f,
                    max = () => 1f,
                    isHiddenCallback = HideCompositeControls,
                });

                var channelField = CreateEnumField(
                    Strings.DebugViewChannelModeLabel,
                    () => data.debugViewChannelMode,
                    value => data.debugViewChannelMode = value);
                channelField.isHiddenCallback = HideCompositeControls;
                foldout.children.Add(channelField);

                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DebugViewExposureLabel,
                    getter = () => data.debugViewExposure,
                    setter = value => data.debugViewExposure = value,
                    min = () => -16f,
                    max = () => 16f,
                    isHiddenCallback = HideCompositeControls,
                });

                // Category-specific parameters
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.VisibilityBufferWireframeThickness,
                    getter = () => data.visibilityBufferWireframeThickness,
                    setter = value => data.visibilityBufferWireframeThickness = value,
                    min = () => 0.5f,
                    max = () => 50f,
                    isHiddenCallback = () =>
                        data.EffectiveGPUDrivenDebugMode != GPUDrivenDebugViewMode.Wireframe,
                });
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.GPUDrivenDebugHzbMip,
                    getter = () => data.gpuDrivenDebugHzbMip,
                    setter = value => data.gpuDrivenDebugHzbMip = value,
                    min = () => 0,
                    max = () => GPUDrivenDebugViewPass.MaxHzbMipLevel,
                    isHiddenCallback = () =>
                        data.EffectiveGPUDrivenDebugMode != GPUDrivenDebugViewMode.OccluderDepthPyramid
                        && data.EffectiveGPUDrivenDebugMode != GPUDrivenDebugViewMode.Overview,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    displayName = "Capture Visualization Feedback",
                    tooltip = "Keep recording page accesses. Lumen Scene and Surface Cache also record high-resolution requests to the actual resident page.",
                    getter = () => data.lumenCaptureVisualizationFeedback,
                    setter = value => data.lumenCaptureVisualizationFeedback = value,
                    isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.Lumen,
                });

                // Cluster-specific parameters
                foldout.children.Add(new DebugUI.BitField
                {
                    nameAndTooltip = Strings.TileClusterDebugByCategory,
                    enumType = typeof(TileClusterCategoryDebug),
                    getter = () => data.tileClusterDebugByCategory,
                    setter = value => data.tileClusterDebugByCategory = (TileClusterCategoryDebug)value,
                    isHiddenCallback = () =>
                        data.debugViewCategory != DebugViewCategory.Cluster
                        || data.tileClusterDebug == TileClusterDebug.MaterialFeatureVariants,
                });
                var clusterMaterialFeatureField = CreateEnumField(
                    Strings.MaterialFeatureVariantDebug,
                    () => data.materialFeatureVariantDebug,
                    value => data.materialFeatureVariantDebug = value);
                clusterMaterialFeatureField.isHiddenCallback = () =>
                    data.debugViewCategory != DebugViewCategory.Cluster
                    || data.tileClusterDebug != TileClusterDebug.MaterialFeatureVariants;
                foldout.children.Add(clusterMaterialFeatureField);
                var clusterSliceModeField = CreateEnumField(
                    Strings.ClusterDebugMode,
                    () => data.clusterDebugMode,
                    value => data.clusterDebugMode = value);
                clusterSliceModeField.isHiddenCallback = () =>
                    data.debugViewCategory != DebugViewCategory.Cluster
                    || data.tileClusterDebug != TileClusterDebug.Cluster;
                foldout.children.Add(clusterSliceModeField);
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.ClusterDebugDistance,
                    getter = () => data.clusterDebugDistance,
                    setter = value => data.clusterDebugDistance = value,
                    min = () => 0f,
                    isHiddenCallback = () =>
                        data.debugViewCategory != DebugViewCategory.Cluster
                        || data.tileClusterDebug != TileClusterDebug.Cluster,
                });

                // Exposure-specific parameters
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.CenterHistogramAroundMiddleGrey,
                    getter = () => data.centerHistogramAroundMiddleGrey,
                    setter = value => data.centerHistogramAroundMiddleGrey = value,
                    isHiddenCallback = () => data.EffectiveExposureDebugMode != ExposureDebugMode.HistogramView,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.ShowTonemapCurveAlongHistogramView,
                    getter = () => data.showTonemapCurveAlongHistogramView,
                    setter = value => data.showTonemapCurveAlongHistogramView = value,
                    isHiddenCallback = () => data.EffectiveExposureDebugMode != ExposureDebugMode.HistogramView,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.DisplayMaskOnly,
                    getter = () => data.displayMaskOnly,
                    setter = value => data.displayMaskOnly = value,
                    isHiddenCallback = () => data.EffectiveExposureDebugMode != ExposureDebugMode.MeteringWeighted,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.DisplayOnSceneOverlay,
                    getter = () => data.displayOnSceneOverlay,
                    setter = value => data.displayOnSceneOverlay = value,
                    isHiddenCallback = () => data.EffectiveExposureDebugMode == ExposureDebugMode.None,
                });

                // VirtualTexture-specific parameters
                var vtTargetField = CreateEnumField(
                    Strings.VirtualTextureVisualizationTarget,
                    () => data.virtualTextureVisualizationTarget,
                    value => data.virtualTextureVisualizationTarget = value);
                vtTargetField.isHiddenCallback = () =>
                    data.debugViewCategory != DebugViewCategory.VirtualTexture
                    || data.virtualTextureVisualizationMode == VirtualTextureVisualizationMode.None;
                foldout.children.Add(vtTargetField);
                var vtLayerField = CreateEnumField(
                    Strings.VirtualTextureVisualizationLayer,
                    () => data.virtualTextureVisualizationLayer,
                    value => data.virtualTextureVisualizationLayer = value);
                vtLayerField.isHiddenCallback = () =>
                    data.debugViewCategory != DebugViewCategory.VirtualTexture
                    || (data.terrainRuntimeVirtualTextureDebugMode != TerrainRuntimeVirtualTextureDebugMode.ResolvedSurface
                        && data.virtualTextureVisualizationMode != VirtualTextureVisualizationMode.PhysicalAtlas
                        && data.virtualTextureVisualizationMode != VirtualTextureVisualizationMode.PhysicalAtlasAndPageTableResidency
                        && data.virtualTextureVisualizationMode != VirtualTextureVisualizationMode.ResolvedWorldPosition);
                foldout.children.Add(vtLayerField);
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.VirtualTextureVisualizationWorldPageSize,
                    getter = () => data.virtualTextureVisualizationWorldPageSize,
                    setter = value => data.virtualTextureVisualizationWorldPageSize = value,
                    min = () => 0.001f,
                    isHiddenCallback = () =>
                        data.EffectiveVirtualTextureVisualizationMode != VirtualTextureVisualizationMode.ResolvedWorldPosition,
                });

                // ReflectionProbeAtlas-specific parameters
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.ReflectionProbeAtlasArraySlice,
                    getter = () => data.reflectionProbeAtlasArraySlice,
                    setter = value => data.reflectionProbeAtlasArraySlice = value,
                    min = () => 0,
                    max = () => Mathf.Max(0, VividReflectionProbeAtlasSystem.GetAtlasDebugSliceCount() - 1),
                    isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.ReflectionProbes,
                });
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.ReflectionProbeAtlasMipLevel,
                    getter = () => data.reflectionProbeAtlasMipLevel,
                    setter = value => data.reflectionProbeAtlasMipLevel = value,
                    min = () => 0,
                    max = () => Mathf.Max(0, VividReflectionProbeAtlasSystem.GetAtlasDebugMipCount() - 1),
                    isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.ReflectionProbes,
                });

                // ReGIR-specific parameters
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.ReGIRDebugOpacity,
                    getter = () => data.reGIRDebugOpacity,
                    setter = value => data.reGIRDebugOpacity = value,
                    min = () => 0f,
                    max = () => 1f,
                    isHiddenCallback = () => data.debugViewCategory != DebugViewCategory.ReGIR,
                });

                return foldout;
            }

            private static object GetActiveUnifiedDebugViewLegend(VividRenderingDebugSettingsData data)
            {
                return data.debugViewCategory switch
                {
                    DebugViewCategory.GPUDriven => GPUDrivenDebugViewPass.ModeDescription(data.EffectiveGPUDrivenDebugMode),
                    DebugViewCategory.Lumen => LumenDebugViewPass.ModeDescription(data.EffectiveLumenDebugMode),
                    DebugViewCategory.Material or DebugViewCategory.Cluster or DebugViewCategory.VirtualTexture or DebugViewCategory.ReGIR =>
                        DeferredDebugViewPass.ModeDescription(data),
                    DebugViewCategory.Exposure => ExposureDebugViewPass.ModeDescription(data.EffectiveExposureDebugMode),
                    DebugViewCategory.ToonOutline => ToonOutlineDebugViewPass.ModeDescription(
                        data.EffectiveToonOutlineDebugMode, data.debugViewChannelMode),
                    DebugViewCategory.ReflectionProbes => ReflectionProbeAtlasDebugViewPass.ModeDescription(data.EffectiveReflectionProbeAtlasDebugMode),
                    _ => string.Empty,
                };
            }

            private static DebugUI.Foldout CreateClusterFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.ClusterName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.TileClusterDebug,
                    () => data.tileClusterDebug,
                    value => data.tileClusterDebug = value));
                foldout.children.Add(new DebugUI.BitField
                {
                    nameAndTooltip = Strings.TileClusterDebugByCategory,
                    enumType = typeof(TileClusterCategoryDebug),
                    getter = () => data.tileClusterDebugByCategory,
                    setter = value => data.tileClusterDebugByCategory = (TileClusterCategoryDebug)value,
                    isHiddenCallback = () => data.tileClusterDebug == TileClusterDebug.MaterialFeatureVariants,
                });
                var materialFeatureField = CreateEnumField(
                    Strings.MaterialFeatureVariantDebug,
                    () => data.materialFeatureVariantDebug,
                    value => data.materialFeatureVariantDebug = value);
                materialFeatureField.isHiddenCallback = () => data.tileClusterDebug != TileClusterDebug.MaterialFeatureVariants;
                foldout.children.Add(materialFeatureField);

                var clusterModeField = CreateEnumField(
                    Strings.ClusterDebugMode,
                    () => data.clusterDebugMode,
                    value => data.clusterDebugMode = value);
                clusterModeField.isHiddenCallback = () => data.tileClusterDebug != TileClusterDebug.Cluster;
                foldout.children.Add(clusterModeField);
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.ClusterDebugDistance,
                    getter = () => data.clusterDebugDistance,
                    setter = value => data.clusterDebugDistance = value,
                    min = () => 0f,
                    isHiddenCallback = () => data.tileClusterDebug != TileClusterDebug.Cluster,
                });
                return foldout;
            }

            private static DebugUI.Foldout
                CreateReferencedPathTracingFoldout(
                    VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.ReferencedPathTracingName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.ReferencedPathTracingTransportDebugMode,
                    () => data.referencedPathTracingTransportDebugMode,
                    value =>
                        data.referencedPathTracingTransportDebugMode = value));
                foldout.children.Add(CreateEnumField(
                    Strings.ReferencedPathTracingEnvironmentDebugMode,
                    () => data.referencedPathTracingEnvironmentDebugMode,
                    value =>
                        data.referencedPathTracingEnvironmentDebugMode = value));
                return foldout;
            }

            private static DebugUI.Foldout CreateReGIRFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.ReGIRName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.ReGIRDebugMode,
                    () => data.reGIRDebugMode,
                    value => data.reGIRDebugMode = value));
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.ReGIRDebugOpacity,
                    getter = () => data.reGIRDebugOpacity,
                    setter = value => data.reGIRDebugOpacity = value,
                    min = () => 0f,
                    max = () => 1f,
                });
                return foldout;
            }

            private static DebugUI.Foldout CreateExposureFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.ExposureName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.ExposureMode,
                    () => data.exposureMode,
                    value => data.exposureMode = value));
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DebugExposure,
                    getter = () => data.debugExposure,
                    setter = value => data.debugExposure = value,
                    min = () => -16f,
                    max = () => 16f,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.CenterHistogramAroundMiddleGrey,
                    getter = () => data.centerHistogramAroundMiddleGrey,
                    setter = value => data.centerHistogramAroundMiddleGrey = value,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.ShowTonemapCurveAlongHistogramView,
                    getter = () => data.showTonemapCurveAlongHistogramView,
                    setter = value => data.showTonemapCurveAlongHistogramView = value,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.DisplayMaskOnly,
                    getter = () => data.displayMaskOnly,
                    setter = value => data.displayMaskOnly = value,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.DisplayOnSceneOverlay,
                    getter = () => data.displayOnSceneOverlay,
                    setter = value => data.displayOnSceneOverlay = value,
                });
                return foldout;
            }

            private static DebugUI.Foldout CreateOverlayFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = "Custom Port Overlay (Graph Node)",
                    opened = false,
                };

                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.OverlayAmount,
                    getter = () => data.overlayAmount,
                    setter = value => data.overlayAmount = value,
                    min = () => 0f,
                    max = () => 1f,
                });
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.ArraySlice,
                    getter = () => data.arraySlice,
                    setter = value => data.arraySlice = value,
                    min = () => 0,
                });
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.OverlayExposure,
                    getter = () => data.overlayExposure,
                    setter = value => data.overlayExposure = value,
                    min = () => -16f,
                    max = () => 16f,
                });
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.OverlayOpacity,
                    getter = () => data.overlayOpacity,
                    setter = value => data.overlayOpacity = value,
                    min = () => 0f,
                    max = () => 1f,
                });
                foldout.children.Add(CreateEnumField(
                    Strings.VisualizationMode,
                    () => data.visualizationMode,
                    value => data.visualizationMode = value));
                foldout.children.Add(CreateEnumField(
                    Strings.DepthMode,
                    () => data.depthMode,
                    value => data.depthMode = value));
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DepthMipLevel,
                    getter = () => data.depthMipLevel,
                    setter = value => data.depthMipLevel = value,
                    min = () => 0f,
                    max = () => 1f,
                });
                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.DepthRemapEnabled,
                    getter = () => data.depthRemapEnabled,
                    setter = value => data.depthRemapEnabled = value,
                });
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DepthRemapMin,
                    getter = () => data.depthRemapMin,
                    setter = value => data.depthRemapMin = value,
                    min = () => 0f,
                    max = () => data.depthRemapMax,
                    isHiddenCallback = () => !data.depthRemapEnabled,
                });
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.DepthRemapMax,
                    getter = () => data.depthRemapMax,
                    setter = value => data.depthRemapMax = value,
                    min = () => data.depthRemapMin,
                    max = () => 1f,
                    isHiddenCallback = () => !data.depthRemapEnabled,
                });
                foldout.children.Add(CreateEnumField(
                    Strings.ChannelMode,
                    () => data.channelMode,
                    value => data.channelMode = value));
                return foldout;
            }

            private static DebugUI.Foldout CreateMaterialFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.MaterialName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.MaterialDebugMode,
                    () => data.materialDebugMode,
                    value => data.materialDebugMode = value));
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.MaterialDebugExposure,
                    getter = () => data.materialDebugExposure,
                    setter = value => data.materialDebugExposure = value,
                    min = () => -16f,
                    max = () => 16f,
                });
                return foldout;
            }

            private static DebugUI.Foldout CreateVirtualShadowMapFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.VirtualShadowMapName,
                    opened = true,
                };
                foldout.children.Add(CreateEnumField(
                    Strings.VSMReceiverMode,
                    () => data.vsmReceiverDebugMode,
                    value => data.vsmReceiverDebugMode = value));
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.VSMLocalLightIndex,
                    getter = () => data.vsmDebugLocalLightIndex,
                    setter = value => data.vsmDebugLocalLightIndex = value,
                    min = () => -1,
                    max = () => 255,
                });
                return foldout;
            }

            private static DebugUI.Foldout CreateGPUDrivenToolsFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = "GPU Driven Tools & Status",
                    opened = false,
                };

                foldout.children.Add(new DebugUI.BoolField
                {
                    nameAndTooltip = Strings.ForceMeshletCullingFromMainCamera,
                    getter = () => data.forceMeshletCullingFromMainCamera,
                    setter = value => data.forceMeshletCullingFromMainCamera = value,
                });
                foldout.children.Add(new DebugUI.Value
                {
                    displayName = "Occlusion Observation",
                    getter = GetGPUDrivenOcclusionObservationStatus,
                    isHiddenCallback = () => !data.forceMeshletCullingFromMainCamera,
                });
                foldout.children.Add(new DebugUI.Value
                {
                    displayName = "Pipeline Features",
                    getter = GPUDrivenDebugViewPass.GetRuntimeFeaturesSummary,
                });
                foldout.children.Add(new DebugUI.Value
                {
                    displayName = "Scene Geometry",
                    getter = GetGPUDrivenSceneGeometrySummary,
                });
                foldout.children.Add(new DebugUI.Value
                {
                    displayName = "Texture Backend",
                    getter = GetGPUDrivenTextureBackendSummary,
                });
                return foldout;
            }

            private static object GetGPUDrivenSceneGeometrySummary()
            {
                var stats = GPUDriven.VividGPUDrivenStatsRegistry.LastStats;
                if (!stats.IsAvailable)
                    return string.IsNullOrEmpty(stats.StatusMessage) ? "Inactive" : stats.StatusMessage;

                return $"{stats.InstanceCount} inst | {stats.MeshletCount} meshlets | {stats.MeshLODNodeCount} LOD nodes | {stats.MaterialCount} mats";
            }

            private static object GetGPUDrivenTextureBackendSummary()
            {
                var stats = GPUDriven.VividGPUDrivenStatsRegistry.LastStats;
                if (!stats.IsAvailable)
                    return "Inactive";

                string name = string.IsNullOrEmpty(stats.TextureBackendName) ? "Unknown" : stats.TextureBackendName;
                return stats.TextureBackendAvailable ? $"{name} (Ready)" : $"{name} (Unavailable)";
            }

            private static object GetGPUDrivenOcclusionObservationStatus()
            {
                var asset = VividRenderPipelineAsset.GetActiveAsset();
                if (asset == null || !asset.EnableGPUDrivenOcclusionCulling)
                    return "Disabled in Pipeline Asset";

                Camera mainCamera = Camera.main;
                if (mainCamera == null)
                    mainCamera = UnityEngine.Object.FindFirstObjectByType<Camera>(FindObjectsInactive.Exclude);
                if (mainCamera == null)
                    return "Waiting for culling camera";

                string cameraName = string.IsNullOrEmpty(mainCamera.name) ? "Camera" : mainCamera.name;
                return GPUDriven.VividGPUDrivenOcclusionHistorySystem.TryGetObservationParameters(
                    mainCamera,
                    out _,
                    out _)
                    ? $"Ready ({cameraName} HZB pair)"
                    : $"Waiting for two HZB frames ({cameraName})";
            }

            private static DebugUI.Foldout CreateReflectionProbeAtlasFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.ReflectionProbeAtlasName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.ReflectionProbeAtlasDebugMode,
                    () => data.reflectionProbeAtlasDebugMode,
                    value => data.reflectionProbeAtlasDebugMode = value));
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.ReflectionProbeAtlasArraySlice,
                    getter = () => data.reflectionProbeAtlasArraySlice,
                    setter = value => data.reflectionProbeAtlasArraySlice = value,
                    min = () => 0,
                    max = () => Mathf.Max(0, VividReflectionProbeAtlasSystem.GetAtlasDebugSliceCount() - 1),
                });
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.ReflectionProbeAtlasMipLevel,
                    getter = () => data.reflectionProbeAtlasMipLevel,
                    setter = value => data.reflectionProbeAtlasMipLevel = value,
                    min = () => 0,
                    max = () => Mathf.Max(0, VividReflectionProbeAtlasSystem.GetAtlasDebugMipCount() - 1),
                });
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.ReflectionProbeAtlasExposure,
                    getter = () => data.reflectionProbeAtlasExposure,
                    setter = value => data.reflectionProbeAtlasExposure = value,
                    min = () => -16f,
                    max = () => 16f,
                });
                return foldout;
            }

            private static DebugUI.Foldout CreateSliderFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = "Custom Port Slider (Graph Node)",
                    opened = false,
                };

                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.Slider,
                    getter = () => data.slider,
                    setter = value => data.slider = value,
                    min = () => 0f,
                    max = () => 100f,
                });
                return foldout;
            }

            private static DebugUI.Foldout CreateVirtualTextureFoldout(VividRenderingDebugSettingsData data)
            {
                var foldout = new DebugUI.Foldout
                {
                    displayName = Strings.VirtualTextureName,
                    opened = true,
                };

                foldout.children.Add(CreateEnumField(
                    Strings.VirtualTextureDebugMode,
                    () => data.virtualTextureDebugMode,
                    value => data.virtualTextureDebugMode = value));
                foldout.children.Add(CreateEnumField(
                    Strings.TerrainRuntimeVirtualTextureDebugMode,
                    () => data.terrainRuntimeVirtualTextureDebugMode,
                    value => data.terrainRuntimeVirtualTextureDebugMode = value));
                foldout.children.Add(CreateEnumField(
                    Strings.VirtualTextureVisualizationMode,
                    () => data.virtualTextureVisualizationMode,
                    value => data.virtualTextureVisualizationMode = value));
                var targetField = CreateEnumField(
                    Strings.VirtualTextureVisualizationTarget,
                    () => data.virtualTextureVisualizationTarget,
                    value => data.virtualTextureVisualizationTarget = value);
                targetField.isHiddenCallback = () =>
                    data.virtualTextureVisualizationMode == VirtualTextureVisualizationMode.None;
                foldout.children.Add(targetField);
                var layerField = CreateEnumField(
                    Strings.VirtualTextureVisualizationLayer,
                    () => data.virtualTextureVisualizationLayer,
                    value => data.virtualTextureVisualizationLayer = value);
                layerField.isHiddenCallback = () =>
                    data.terrainRuntimeVirtualTextureDebugMode
                        != TerrainRuntimeVirtualTextureDebugMode.ResolvedSurface
                    && data.virtualTextureVisualizationMode != VirtualTextureVisualizationMode.PhysicalAtlas
                    && data.virtualTextureVisualizationMode
                        != VirtualTextureVisualizationMode.PhysicalAtlasAndPageTableResidency
                    && data.virtualTextureVisualizationMode
                        != VirtualTextureVisualizationMode.ResolvedWorldPosition;
                foldout.children.Add(layerField);
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.VirtualTextureVisualizationWorldPageSize,
                    getter = () => data.virtualTextureVisualizationWorldPageSize,
                    setter = value => data.virtualTextureVisualizationWorldPageSize = value,
                    min = () => 0.001f,
                    isHiddenCallback = () =>
                        data.virtualTextureVisualizationMode
                            != VirtualTextureVisualizationMode.ResolvedWorldPosition,
                });
                foldout.children.Add(new DebugUI.FloatField
                {
                    nameAndTooltip = Strings.VirtualTextureAdaptiveMipBiasOverride,
                    getter = () => data.virtualTextureAdaptiveMipBiasOverride,
                    setter = value => data.virtualTextureAdaptiveMipBiasOverride = value,
                    min = () => VividRenderingDebugSettingsData.DefaultVirtualTextureAdaptiveMipBiasOverride,
                    max = () => VTAdaptiveMipBiasController.MaxMipBias,
                });
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.VirtualTextureFeedbackOverflowCountOverride,
                    getter = () => data.virtualTextureFeedbackOverflowCountOverride,
                    setter = value => data.virtualTextureFeedbackOverflowCountOverride = value,
                    min = () => VividRenderingDebugSettingsData.DefaultVirtualTextureFeedbackOverflowCountOverride,
                });
                foldout.children.Add(new DebugUI.IntField
                {
                    nameAndTooltip = Strings.VirtualTextureFallbackSampleCountOverride,
                    getter = () => data.virtualTextureFallbackSampleCountOverride,
                    setter = value => data.virtualTextureFallbackSampleCountOverride = value,
                    min = () => VividRenderingDebugSettingsData.DefaultVirtualTextureFallbackSampleCountOverride,
                });
                foldout.children.Add(new DebugUI.Button
                {
                    nameAndTooltip = Strings.VirtualTextureResetState,
                    action = VirtualTextureSystem.RequestRuntimeStateReset,
                });
                foldout.children.Add(CreateEnumField(
                    Strings.VirtualTextureStatsViewMode,
                    () => data.virtualTextureStatsViewMode,
                    value => data.virtualTextureStatsViewMode = value));
                foldout.children.Add(CreateVirtualTextureStatsCameraSelector(data));
                foldout.children.Add(CreateStatsValue("View", () => GetVirtualTextureDisplayStats(data).ViewLabel));
                foldout.children.Add(CreateStatsValue("Camera Frame", () => FormatFrameIndex(GetVirtualTextureDisplayStats(data).CameraFrameIndex)));
                foldout.children.Add(CreateStatsValue("Last Readback Frame", () => FormatFrameIndex(GetVirtualTextureDisplayStats(data).LastReadbackFrame)));
                foldout.children.Add(CreateStatsValue("Render Size", () => GetVirtualTextureDisplayStats(data).RenderSizeLabel));
                foldout.children.Add(CreateStatsValue("Pixel Size", () => GetVirtualTextureDisplayStats(data).PixelSizeLabel));
                foldout.children.Add(CreateStatsValue("Feedback Supported", () => GetVirtualTextureDisplayStats(data).FeedbackSupported));
                foldout.children.Add(CreateStatsValue("Feedback Capacity", () => GetVirtualTextureDisplayStats(data).FeedbackCapacity));
                foldout.children.Add(CreateStatsValue("Physical Pools", () => GetVirtualTextureDisplayStats(data).PhysicalPoolCount));
                foldout.children.Add(CreateStatsValue("GPU VT Allocated", () => FormatBytes(GetVirtualTextureDisplayStats(data).GpuAllocatedByteCount)));
                foldout.children.Add(CreateStatsValue("Physical Atlas Allocated", () => FormatBytes(GetVirtualTextureDisplayStats(data).PhysicalPoolAllocatedByteCount)));
                foldout.children.Add(CreateStatsValue("Physical Atlas Resident", () => FormatBytes(GetVirtualTextureDisplayStats(data).PhysicalPoolResidentByteCount)));
                foldout.children.Add(CreateStatsValue("Page Tables", () => FormatBytes(GetVirtualTextureDisplayStats(data).PageTableByteCount)));
                foldout.children.Add(CreateStatsValue(
                    "Decoded Stream Cache",
                    () => $"{FormatBytes(GetVirtualTextureDisplayStats(data).DecodedStreamCacheByteCount)} / "
                          + FormatBytes(GetVirtualTextureDisplayStats(data).DecodedStreamCacheBudgetByteCount)));
                foldout.children.Add(CreateStatsValue("Pool Resident Pages", () => GetVirtualTextureDisplayStats(data).PhysicalPoolResidentPageCount));
                foldout.children.Add(CreateStatsValue("Pool Free Pages", () => GetVirtualTextureDisplayStats(data).PhysicalPoolFreePageCount));
                foldout.children.Add(CreateStatsValue("Pool Locked Pages", () => GetVirtualTextureDisplayStats(data).PhysicalPoolLockedPageCount));
                foldout.children.Add(CreateStatsValue("Pool Evicted Pages", () => GetVirtualTextureDisplayStats(data).PhysicalPoolEvictedPageCount));
                foldout.children.Add(CreateStatsValue("Resident Pages", () => GetVirtualTextureDisplayStats(data).ResidentPageCount));
                foldout.children.Add(CreateStatsValue("Free Pages", () => GetVirtualTextureDisplayStats(data).FreePageCount));
                foldout.children.Add(CreateStatsValue("Pending Requests", () => GetVirtualTextureDisplayStats(data).PendingUploadCount));
                foldout.children.Add(CreateStatsValue("Pending Data", () => GetVirtualTextureDisplayStats(data).PendingDataCount));
                foldout.children.Add(CreateStatsValue("Pending Uploads", () => GetVirtualTextureDisplayStats(data).PhysicalPendingUploadCount));
                foldout.children.Add(CreateStatsValue("Evictions", () => GetVirtualTextureDisplayStats(data).EvictionCount));
                foldout.children.Add(CreateStatsValue("Faults", () => GetVirtualTextureDisplayStats(data).FaultCount));
                foldout.children.Add(CreateStatsValue("Deduplicated Requests", () => GetVirtualTextureDisplayStats(data).DeduplicatedRequestCount));
                foldout.children.Add(CreateStatsValue("Feedback Overflow", () => GetVirtualTextureDisplayStats(data).FeedbackOverflowCount));
                foldout.children.Add(CreateStatsValue("Feedback Fault Overflow (Global)", () => VirtualTextureSystem.AdaptiveMeasuredFaultOverflowCount));
                foldout.children.Add(CreateStatsValue("Feedback Resident Overflow (Global)", () => VirtualTextureSystem.AdaptiveMeasuredResidentOverflowCount));
                foldout.children.Add(CreateStatsValue("Accepted Fault Requests (Global)", () => VirtualTextureSystem.AdaptiveMeasuredAcceptedFaultRequestCount));
                foldout.children.Add(CreateStatsValue("Accepted Resident Requests (Global)", () => VirtualTextureSystem.AdaptiveMeasuredAcceptedResidentRequestCount));
                foldout.children.Add(CreateStatsValue("Feedback Request Readback Errors (Global)", () => VirtualTextureSystem.FeedbackRequestReadbackErrorCount));
                foldout.children.Add(CreateStatsValue("Feedback Counter Readback Errors (Global)", () => VirtualTextureSystem.FeedbackCounterReadbackErrorCount));
                foldout.children.Add(CreateStatsValue("Feedback Last Readback Error Frame (Global)", () => FormatFrameIndex(VirtualTextureSystem.FeedbackLastReadbackErrorFrameIndex)));
                foldout.children.Add(CreateStatsValue("Pending Mip Gap Avg", () => GetVirtualTextureDisplayStats(data).PendingMipGapAverage));
                foldout.children.Add(CreateStatsValue("Pending Mip Gap Max", () => GetVirtualTextureDisplayStats(data).PendingMipGapMax));
                foldout.children.Add(CreateStatsValue("Prefetch Requests", () => GetVirtualTextureDisplayStats(data).PrefetchRequestCount));
                foldout.children.Add(CreateStatsValue("In-Flight Upload Batches", () => GetVirtualTextureDisplayStats(data).InFlightUploadBatchCount));
                foldout.children.Add(CreateStatsValue("CPU-Produced Pages", () => GetVirtualTextureDisplayStats(data).CpuProducedPageCount));
                foldout.children.Add(CreateStatsValue("GPU-Produced Pages", () => GetVirtualTextureDisplayStats(data).GpuProducedPageCount));
                foldout.children.Add(CreateStatsValue("GPU Page Dispatches", () => GetVirtualTextureDisplayStats(data).GpuDispatchCount));
                foldout.children.Add(CreateStatsValue("Stream Saturated Requests", () => GetVirtualTextureDisplayStats(data).StreamSaturatedRequestCount));
                foldout.children.Add(CreateStatsValue("Duplicate Uploads", () => GetVirtualTextureDisplayStats(data).DuplicateUploadCount));
                foldout.children.Add(CreateStatsValue("Skipped Uploads", () => GetVirtualTextureDisplayStats(data).SkippedUploadCount));
                foldout.children.Add(CreateStatsValue("Fallback Samples", () => GetVirtualTextureDisplayStats(data).FallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Fallback Nonresident Samples (Global)", () => VirtualTextureSystem.AdaptiveMeasuredNonResidentFallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Fallback Resident Samples (Global)", () => VirtualTextureSystem.AdaptiveMeasuredResidentFallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Resolved VT Samples (Global)", () => VirtualTextureSystem.AdaptiveMeasuredWeightedResolvedSampleCount));
                foldout.children.Add(CreateStatsValue("Adaptive Fresh Feedback (Global)", () => VirtualTextureSystem.AdaptiveFeedbackMeasurementWasFresh));
                foldout.children.Add(CreateStatsValue("Adaptive Measured Overflow (Global)", () => VirtualTextureSystem.AdaptiveMeasuredFeedbackOverflowCount));
                foldout.children.Add(CreateStatsValue("Adaptive Overflow Input (Global)", () => VirtualTextureSystem.AdaptiveFeedbackOverflowInputCount));
                foldout.children.Add(CreateStatsValue("Adaptive Overflow Pressure (Global)", () => VirtualTextureSystem.AdaptiveFeedbackOverflowPressure));
                foldout.children.Add(CreateStatsValue("Adaptive Measured Fallback (Global)", () => VirtualTextureSystem.AdaptiveMeasuredFallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Adaptive Fallback Input (Global)", () => VirtualTextureSystem.AdaptiveFallbackSampleInputCount));
                foldout.children.Add(CreateStatsValue("Adaptive Fallback Coverage (Global)", () => VirtualTextureSystem.AdaptiveFallbackCoverage));
                foldout.children.Add(CreateStatsValue("Adaptive Recent Visible Pages (Worst Pool)", () => VirtualTextureSystem.AdaptiveRecentVisiblePhysicalPageCount));
                foldout.children.Add(CreateStatsValue("Adaptive Predicted Pages (Worst Pool)", () => VirtualTextureSystem.AdaptivePredictedPhysicalPageCount));
                foldout.children.Add(CreateStatsValue("Adaptive Pool Pages (Worst Pool)", () => VirtualTextureSystem.AdaptiveProspectivePhysicalPoolPageCount));
                foldout.children.Add(CreateStatsValue("Adaptive Locked Pages (Worst Pool)", () => VirtualTextureSystem.AdaptiveLockedPhysicalPageCount));
                foldout.children.Add(CreateStatsValue("Adaptive Locked Residency (Worst Pool)", () => VirtualTextureSystem.AdaptiveLockedPhysicalPageResidency));
                foldout.children.Add(CreateStatsValue("Adaptive Projected Residency (Worst Pool)", () => VirtualTextureSystem.AdaptiveProspectiveResidency));
                foldout.children.Add(CreateStatsValue("Adaptive Prospective Pressure (Worst Pool)", () => VirtualTextureSystem.AdaptiveProspectiveResidencyPressure));
                foldout.children.Add(CreateStatsValue("Adaptive Total Pressure (Global)", () => VirtualTextureSystem.AdaptiveTotalPressure));
                foldout.children.Add(CreateStatsValue("Adaptive Target Mip Bias (Global)", () => VirtualTextureSystem.AdaptiveTargetMipBias));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Frame (Global)", () => FormatFrameIndex(VirtualTextureSystem.AdaptiveLastFreshFeedbackFrameIndex)));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Overflow (Global)", () => VirtualTextureSystem.AdaptiveLastFreshFeedbackOverflowCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Fault Overflow (Global)", () => VirtualTextureSystem.AdaptiveLastFreshFaultOverflowCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Resident Overflow (Global)", () => VirtualTextureSystem.AdaptiveLastFreshResidentOverflowCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Effective Overflow Pressure (Global)", () => VirtualTextureSystem.AdaptiveLastFreshFeedbackOverflowPressure));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Fallback (Global)", () => VirtualTextureSystem.AdaptiveLastFreshFallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Nonresident Fallback (Global)", () => VirtualTextureSystem.AdaptiveLastFreshNonResidentFallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Resident Fallback (Global)", () => VirtualTextureSystem.AdaptiveLastFreshResidentFallbackSampleCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Resolved VT Samples (Global)", () => VirtualTextureSystem.AdaptiveLastFreshWeightedResolvedSampleCount));
                foldout.children.Add(CreateStatsValue("Adaptive Last Fresh Effective Fallback Pressure (Global)", () => VirtualTextureSystem.AdaptiveLastFreshFallbackPressure));
                foldout.children.Add(CreateStatsValue("Adaptive Mip Bias (Worst Pool)", () => GetVirtualTextureDisplayStats(data).AdaptiveMipBias));
                foldout.children.Add(new DebugUI.Value
                {
                    displayName = "Status",
                    getter = () =>
                    {
                        string status = GetVirtualTextureDisplayStats(data).StatusMessage;
                        return string.IsNullOrEmpty(status) ? "OK" : status;
                    },
                });
                return foldout;
            }

            private static DebugUI.CameraSelector CreateVirtualTextureStatsCameraSelector(
                VividRenderingDebugSettingsData data)
            {
                return new DebugUI.CameraSelector
                {
                    nameAndTooltip = Strings.VirtualTextureStatsCamera,
                    getter = () => data.virtualTextureStatsCamera,
                    setter = value => data.virtualTextureStatsCamera = value as Camera,
                    isHiddenCallback = () => data.virtualTextureStatsViewMode != VirtualTextureStatsViewMode.SelectedCamera,
                };
            }

            private static DebugUI.EnumField CreateEnumField<TEnum>(
                NameAndTooltip nameAndTooltip,
                Func<TEnum> getter,
                Action<TEnum> setter)
                where TEnum : Enum
            {
                var enumType = typeof(TEnum);
                var values = GetEnumValuesInDisplayOrder<TEnum>();

                return new DebugUI.EnumField
                {
                    nameAndTooltip = nameAndTooltip,
                    autoEnum = enumType,
                    getter = () => Convert.ToInt32(getter()),
                    setter = value => setter((TEnum)Enum.ToObject(enumType, value)),
                    getIndex = () => Mathf.Max(0, Array.IndexOf(values, getter())),
                    setIndex = value => setter(values[Mathf.Clamp(value, 0, values.Length - 1)]),
                };
            }

            private static TEnum[] GetEnumValuesInDisplayOrder<TEnum>()
                where TEnum : Enum
            {
                var enumType = typeof(TEnum);
                var values = new List<TEnum>();
                var fields = enumType.GetFields(BindingFlags.Public | BindingFlags.Static);
                foreach (var field in fields)
                {
                    if (field.IsDefined(typeof(ObsoleteAttribute), false)
                        || field.IsDefined(typeof(HideInInspector), false))
                    {
                        continue;
                    }

                    values.Add((TEnum)field.GetValue(null));
                }

                return values.ToArray();
            }

            private static object FormatFrameIndex(int frameIndex)
            {
                return frameIndex >= 0 ? frameIndex : "N/A";
            }

            internal static string FormatBytes(long byteCount)
            {
                double value = Math.Max(0L, byteCount);
                string[] units = { "B", "KiB", "MiB", "GiB" };
                int unitIndex = 0;
                while (value >= 1024.0 && unitIndex < units.Length - 1)
                {
                    value /= 1024.0;
                    unitIndex += 1;
                }

                return unitIndex == 0
                    ? $"{value:0} {units[unitIndex]}"
                    : $"{value:0.00} {units[unitIndex]}";
            }

            private static VirtualTextureStats GetVirtualTextureDisplayStats(
                VividRenderingDebugSettingsData data)
            {
                return VirtualTextureStatsRegistry.GetDisplayStats(
                    data.virtualTextureStatsViewMode,
                    data.virtualTextureStatsCamera);
            }

            private static DebugUI.Value CreateStatsValue(string displayName, Func<object> getter)
            {
                return new DebugUI.Value
                {
                    displayName = displayName,
                    getter = getter,
                };
            }
        }
    }
}
