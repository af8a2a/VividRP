using VividRP.Runtime.VirtualShadowMap;
using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.VirtualTexture;
using VividRP.Runtime.PrimitiveScene;

namespace VividRP.Runtime.RenderPass.Core
{
    [FrameResourceSlot(FrameResourceSlots.SubstrateClosureBufferName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.ClusteredLightGridName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.VirtualShadowMapLocalMaskName, AccessFlags.Write)]
    public sealed class VSMShadowPass : ShadowCasterPass
    {
        private static readonly int RasterWindowPagesId = Shader.PropertyToID("_VSMRasterWindowPages");
        private static readonly int ZWriteId = Shader.PropertyToID("_ZWrite");
        private static readonly int ZTestId = Shader.PropertyToID("_ZTest");
        private static readonly int VSMPrototypePageTableId = Shader.PropertyToID("_VSMPrototypePageTable");

        private static readonly int VSMPrototypeWritablePageTableId = Shader.PropertyToID("_VSMPrototypeWritablePageTable");

        private static readonly int VSMPrototypePageMetadataId = Shader.PropertyToID("_VSMPrototypePageMetadata");
        private static readonly int VSMPageRequestFlagsId = Shader.PropertyToID("_VSMPageRequestFlags");

        private static readonly int VSMPrototypePhysicalPageOwnersId = Shader.PropertyToID("_VSMPrototypePhysicalPageOwners");

        private static readonly int VSMPageWorkListId = Shader.PropertyToID("_VSMPageWorkList");
        private static readonly int VSMPageWorkListRWId = Shader.PropertyToID("_VSMPageWorkListRW");
        private static readonly int VSMPageWorkDispatchArgsRWId = Shader.PropertyToID("_VSMPageWorkDispatchArgsRW");

        private static readonly int VSMPrototypeAllocatorCountersId = Shader.PropertyToID("_VSMPrototypeAllocatorCounters");

        private static readonly int VSMPhysicalPagePoolRWId = Shader.PropertyToID("_VSMPhysicalPagePoolRW");

        private static readonly int VSMPhysicalPagePoolId = Shader.PropertyToID("_VSMPhysicalPagePool");

        private static readonly int VSMPrototypePageSizeId = Shader.PropertyToID("_VSMPrototypePageSize");

        private static readonly int VSMPrototypeVirtualResolutionId = Shader.PropertyToID("_VSMPrototypeVirtualResolution");

        private static readonly int VSMPrototypePagesPerAxisId = Shader.PropertyToID("_VSMPrototypePagesPerAxis");

        private static readonly int VSMPrototypePhysicalPagesPerRowId = Shader.PropertyToID("_VSMPrototypePhysicalPagesPerRow");

        private static readonly int VSMPrototypePageTableEntryCountId = Shader.PropertyToID("_VSMPrototypePageTableEntryCount");

        private static readonly int VSMPrototypePhysicalPageCapacityId = Shader.PropertyToID("_VSMPrototypePhysicalPageCapacity");

        private static readonly int VSMPrototypeFeedbackFrameIndexId = Shader.PropertyToID("_VSMPrototypeFeedbackFrameIndex");

        private static readonly int VSMPrototypeCasterLayerId = Shader.PropertyToID("_VSMPrototypeCasterLayer");

        private static readonly int VSMPrototypeSourceMeshletRequestsId = Shader.PropertyToID("_VSMPrototypeSourceMeshletRequests");

        private static readonly int VSMPrototypeSourceMeshletIndirectArgsId = Shader.PropertyToID("_VSMPrototypeSourceMeshletIndirectArgs");

        private static readonly int VSMPrototypeMeshletPageRequestsId = Shader.PropertyToID("_VSMPrototypeMeshletPageRequests");

        private static readonly int VSMPrototypeMeshletPageIndirectArgsId = Shader.PropertyToID("_VSMPrototypeMeshletPageIndirectArgs");

        private static readonly int VSMPrototypeMeshletRasterPagesId = Shader.PropertyToID("_VSMPrototypeMeshletRasterPages");

        private static readonly int VSMPrototypeSourceRequestsPerCascadeCapacityId = Shader.PropertyToID("_VSMPrototypeSourceRequestsPerCascadeCapacity");

        private static readonly int VSMPrototypeStaticInvalidationBoundsId = Shader.PropertyToID("_VSMPrototypeStaticInvalidationBounds");

        private static readonly int VSMPrototypeStaticInvalidationBoundsCountId = Shader.PropertyToID("_VSMPrototypeStaticInvalidationBoundsCount");

        private static readonly int VSMUnityRasterEnabledId = Shader.PropertyToID("_VSMUnityRasterEnabled");

        private static readonly int VSMUnityPagesPerAxisId = Shader.PropertyToID("_VSMUnityPagesPerAxis");

        private static readonly int VSMRasterViewProjectionId = Shader.PropertyToID("_VSMRasterViewProjection");

        private static readonly int VSMRasterOriginId = Shader.PropertyToID("_VSMRasterOrigin");

        private static readonly int VSMProjectionIndexId = Shader.PropertyToID("_VSMProjectionIndex");

        private static readonly int VSMRemapPageMetadataId = Shader.PropertyToID("_VSMRemapPageMetadata");

        private const string VirtualShadowMapCasterKeywordName = "VIVID_VSM_CASTER";

        private const string VirtualShadowMapPageCasterKeywordName = "VIVID_VSM_PAGE_CASTER";

        private const string VSMPrototypeAllocatePagesKernelName = "VSMAllocateNewPageMappingsUE";

        private const string VSMPrototypeMarkAllAllocatedPagesDirtyKernelName = "VSMPrototypeMarkAllAllocatedPagesDirty";

        private const string VSMPrototypeInvalidateStaticPagesKernelName = "VSMPrototypeInvalidateStaticPages";

        private const string VSMPrototypeClearPhysicalPagesKernelName = "VSMClearPhysicalPagesIndirect";

        private const string VSMPrototypeFinalizeDirtyPagesKernelName = "VSMPrototypeFinalizeDirtyPages";

        private const string VSMPrototypePrepareMeshletPageRequestsKernelName = "VSMPrepareMeshletPageRequestsCompacted";

        private const string VSMPrototypeCullMeshletsToPagesKernelName = "VSMCullMeshletsToPagesGeometryBounds";

        private static readonly GlobalKeyword s_VirtualShadowMapCasterKeyword =
            GlobalKeyword.Create(VirtualShadowMapCasterKeywordName);

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "GBuffer1", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GBuffer1;

        private readonly RenderGraphTexture m_DefaultReceiverDepth, m_DefaultReceiverNormal;

        private static readonly int DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int GBuffer1Id = Shader.PropertyToID("_GBuffer1");
        private static readonly int SubstrateClosureBufferId = Shader.PropertyToID("_SubstrateClosureBuffer");
        private static readonly int SubstrateClosureBufferEnabledId = Shader.PropertyToID("_SubstrateClosureBufferEnabled");
        private TextureHandle m_SubstrateClosureBufferHandle;
        private bool m_HasSubstrateClosureBuffer;


        private static readonly int CSMInvViewProjMatrixId = Shader.PropertyToID("_CSMInvViewProjMatrix");

        private static readonly int CSMOutputWidthId = Shader.PropertyToID("_CSMOutputWidth");

        private static readonly int CSMOutputHeightId = Shader.PropertyToID("_CSMOutputHeight");

        private static readonly int CSMFrameIndexId = Shader.PropertyToID("_CSMFrameIndex");

        private static readonly int VSMReceiverParametersId = Shader.PropertyToID("_VSMReceiverParameters");

        private static readonly int VSMPrototypeRequestEnabledId = Shader.PropertyToID("_VSMPrototypeRequestEnabled");
        private static readonly int VSMPageUpdateBudgetId = Shader.PropertyToID("_VSMPageUpdateBudget");
        private int m_PageUpdateBudget;
        private int m_RasterVertexBudget;
        private bool m_ResetProductionFeedback;
        private bool ProductionFeedbackEnabled => m_RasterVertexBudget > 0 && m_PageUpdateBudget > 0;
        private static readonly int VSMProductionFeedbackRWId = Shader.PropertyToID("_VSMProductionFeedbackRW");
        private static readonly int VSMRasterVertexBudgetId = Shader.PropertyToID("_VSMRasterVertexBudget");
        private static readonly int VSMProductionResetId = Shader.PropertyToID("_VSMProductionReset");
        private static readonly int VSMProductionDrawMaskId = Shader.PropertyToID("_VSMProductionDrawMask");
        private int m_VSMUpdateProductionBudgetKernel = -1;
        private int m_VSMCaptureProductionWorkKernel = -1;
        private int m_VSMCompleteProductionFeedbackKernel = -1;
        private int m_VSMBuildPageWorkListsFeedbackKernel = -1;

        private int m_VSMMarkReceiverPagesKernel = -1;
        private int m_VSMMarkCoarsePagesKernel = -1;
        private int m_VSMPruneLightGridKernel = -1;
        private int m_VSMMarkCoarsePagesUnifiedKernel = -1;
        private int m_VSMMarkLocalReceiverPagesKernel = -1;
        private int m_VSMClearLocalPageRequestsKernel = -1;
        private int m_VSMUpdatePhysicalPagesUnifiedKernel = -1;
        private int m_VSMAllocateNewPageMappingsUnifiedKernel = -1;
        private int m_VSMUpdateLocalPagePressureKernel = -1;
        private int m_VSMClearUnifiedPageBoundsKernel = -1;
        private int m_VSMBuildUnifiedPageCullHierarchyKernel = -1;
        private int m_VSMCompactUnifiedViewsKernel = -1;
        private int m_VSMCullLocalInstancesKernel = -1;
        private int m_VSMBuildLocalMeshletPagesKernel = -1;
        private int m_VSMInvalidateLocalPagesKernel = -1;
        private VirtualShadowMapUnityRigidIndirectRenderer.Kernels m_UnityRigidKernels;
        private int m_VSMClearPageHierarchyKernel = -1;
        private int m_VSMBuildPageHierarchyKernel = -1;
        private int m_VSMBuildAvailableLevelHintsKernel = -1;
        private int m_VSMPropagateMappedClipmapsKernel = -1;
        private int m_VSMPropagateMappedMipsKernel = -1;

        private int m_VSMClearReceiverRequestsKernel = -1;

        private int m_VSMResetReceiverFeedbackKernel = -1;

        private Matrix4x4 m_ReceiverViewProjection;

        private Vector4 m_ReceiverQuality, m_ReceiverParameters, m_ReceiverSMRTParameters, m_MarkingLight;
        private bool m_CullBackfacingPixels;
        private bool m_PagePressureEnabled;
        private bool m_PreservePagePressureOnReset;
        private static readonly int VSMPreservePagePressureOnResetId = Shader.PropertyToID("_VSMPreservePagePressureOnReset");

        private int m_ReceiverWidth, m_ReceiverHeight;

        private readonly VividGPUCullingContext[] m_ClipmapCullingContexts =
            new VividGPUCullingContext[VirtualShadowMapClipmapLayout.MaxLevels];

        private readonly ShadowDrawingSettings[] m_ClipmapDrawSettings =
            new ShadowDrawingSettings[VirtualShadowMapClipmapLayout.MaxLevels];

        private VividGPULODSelectionContext m_ClipmapLODContext;

        private int m_VSMRemapPagesKernel = -1;

        private int m_VSMUpdatePhysicalAddressesKernel = -1;

        private int m_VSMUpdatePhysicalAddressesUnifiedKernel = -1;

        private int m_VSMRemapPagesUnifiedKernel = -1;

        private bool m_VirtualShadowMapPrototypeActive;

        private bool m_LocalOnlyVSMActive;

        private bool m_HasLocalUnityShadowCasters;

        private bool m_HasActiveFurShadowCasters;

        private bool m_AnyFurShadowCasterMoved;

        private uint m_LastFurShadowTopologyVersion;

        private Camera m_ActiveCamera;

        private bool m_NeedsStaticUnityRaster;

        private bool m_UseSplitDirectionalUnityRaster;

        private int m_StaticUnityInvalidationBoundsCount;

        private int m_CameraCullingMask = ~0;

        private readonly VirtualShadowMapUnityLocalCasterRenderer m_DirectionalUnityCasterRenderer = new();

        private bool m_VirtualShadowMapStaticPoolNeedsCacheRefresh;

        private bool m_VirtualShadowMapStaticPoolNeedsFullRefresh;


        private bool m_DynamicPoolNeedsFullRefresh;

        private bool m_HasUntrackedDynamicCasters;

        private int m_DynamicInvalidationBoundsCount;

        private uint m_DynamicShadowRevision;
        private bool m_UseGPUCacheInvalidation;

        private VirtualShadowMapPrototypeCacheKey m_VirtualShadowMapPrototypeCacheKey;

        private ulong m_PageDebugCameraEntityId;

        private ComputeShader m_VirtualShadowMapPageManagementCompute;

        private int m_VSMUpdatePhysicalPagesKernel = -1;
        private int m_VSMResetPhysicalPageListsKernel = -1;
        private int m_VSMPackAvailablePagesKernel = -1;
        private int m_VSMAppendEmptyPhysicalPagesKernel = -1;
        private int m_VSMAppendPhysicalPageListsKernel = -1;
        private int m_VSMResetPageWorkListsKernel = -1;

        private int m_VirtualShadowMapAllocatePagesKernel = -1;

        private int m_VirtualShadowMapMarkAllAllocatedPagesDirtyKernel = -1;

        private int m_VirtualShadowMapInvalidateStaticPagesKernel = -1;

        private int m_VSMMarkDynamicPagesDirtyKernel = -1;

        private int m_VSMInvalidateDynamicPagesKernel = -1;

        private int m_VirtualShadowMapClearPhysicalPagesKernel = -1;
        private int m_VSMSelectClearPagesKernel = -1;
        private int m_VSMClearPhysicalPagesFastKernel = -1;
        private static readonly int VSMPageWorkDispatchArgsId = Shader.PropertyToID("_VSMPageWorkDispatchArgs");

        private int m_VirtualShadowMapFinalizeDirtyPagesKernel = -1;

        private int m_VSMResetMergePagesKernel = -1;
        private int m_VSMSelectMergePagesKernel = -1;
        private int m_VSMMergeStaticPagesKernel = -1;
        private static readonly int MergeListRWId = Shader.PropertyToID("_VSMMergePageWorkListRW");
        private static readonly int MergeListId = Shader.PropertyToID("_VSMMergePageWorkList");
        private static readonly int MergeArgsRWId = Shader.PropertyToID("_VSMMergePageDispatchArgsRW");
        private int m_VSMReducePageOccupancyKernel = -1;
        private int m_VSMBuildPageWorkListsKernel = -1;

        private int m_VirtualShadowMapPrepareMeshletPageRequestsKernel = -1;

        private int m_VirtualShadowMapCullMeshletsToPagesKernel = -1;

        [RenderGraphResource(Name = "VSMPageTable", Access = AccessFlags.ReadWrite)]
        private RenderGraphBuffer m_PageTable = RenderGraphBuffer.CreateStructured("VSMPageTable", sizeof(uint));

        public VSMShadowPass() : base(nameof(VSMShadowPass))
        {
            m_DepthTexture = m_DefaultReceiverDepth = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
            m_GBuffer1 = m_DefaultReceiverNormal = RenderGraphTexture.CreateInput("GBuffer1", GraphicsFormat.R8G8B8A8_UNorm);
        }

        private bool m_RasterStateInitialized;
        private bool m_RasterWindowsEnabled;

        private void ConfigureRasterState()
        {
            bool windows = VirtualShadowMapPrototypeRuntime.PageWindowsEnabled;
            if (m_RasterStateInitialized && m_RasterWindowsEnabled == windows) return;
            for (int i = 0; i < m_Materials.Length; i++)
            {
                Material material = m_Materials[i];
                if (material == null) continue;
                material.SetInteger(RasterWindowPagesId, VirtualShadowMapPrototypeRuntime.RasterWindowScale);
                // UE window raster writes visibility through the UAV, not the DSV.
                material.SetFloat(ZWriteId, windows ? 0f : 1f);
                material.SetFloat(ZTestId, (float)(windows ? CompareFunction.Always : CompareFunction.LessEqual));
            }
            m_RasterWindowsEnabled = windows;
            m_RasterStateInitialized = true;
        }

        public override void Create()
        {
            m_RasterStateInitialized = false;
            base.Create();
            m_VirtualShadowMapPageManagementCompute =
                PipelineResourceManager.Get<VividRPCoreResources>()?.ScreenSpaceShadowCompute;
            m_VSMUpdateProductionBudgetKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMUpdateProductionBudget");
            m_VSMCaptureProductionWorkKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMCaptureProductionWork");
            m_VSMCompleteProductionFeedbackKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMCompleteProductionFeedback");
            m_VSMBuildPageWorkListsFeedbackKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMBuildPageWorkListsFeedback");
            m_VSMMarkReceiverPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMMarkReceiverPagesUE");
            m_VSMMarkCoarsePagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMMarkCoarsePages");
            m_VSMPruneLightGridKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMPruneLightGridCS");
            m_VSMMarkCoarsePagesUnifiedKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMMarkCoarsePagesUnified");
            m_VSMMarkLocalReceiverPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMMarkLocalReceiverPages");
            m_VSMClearLocalPageRequestsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMClearLocalPageRequests");
            m_VSMUpdatePhysicalPagesUnifiedKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMUpdatePhysicalPagesUnified");
            m_VSMAllocateNewPageMappingsUnifiedKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMAllocateNewPageMappingsUnified");
            m_VSMUpdateLocalPagePressureKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMUpdateLocalPagePressure");
            m_VSMClearUnifiedPageBoundsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMClearUnifiedPageBounds");
            m_VSMBuildUnifiedPageCullHierarchyKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMBuildUnifiedPageCullHierarchy");
            m_VSMCompactUnifiedViewsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMCompactUnifiedViews");
            m_VSMCullLocalInstancesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMCullLocalInstancesCS");
            m_VSMBuildLocalMeshletPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMBuildLocalMeshletPagesCS");
            m_VSMInvalidateLocalPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMInvalidateLocalPagesCS");
            m_UnityRigidKernels = VirtualShadowMapUnityRigidIndirectRenderer.FindKernels(m_VirtualShadowMapPageManagementCompute);
            m_VSMClearPageHierarchyKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMClearPageCullHierarchy");
            m_VSMBuildPageHierarchyKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMBuildPageCullHierarchy");
            m_VSMPropagateMappedClipmapsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMPropagateMappedClipmaps");
            m_VSMPropagateMappedMipsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMPropagateMappedMips");
            m_VSMBuildAvailableLevelHintsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMBuildAvailableLevelHints");
            m_VSMClearReceiverRequestsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMClearReceiverRequestsUE");
            m_VSMResetReceiverFeedbackKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMResetReceiverFeedbackUE");
            m_VSMUpdatePhysicalPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMUpdatePhysicalPagesUE");
            m_VSMResetPhysicalPageListsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMResetPhysicalPageListsUE");
            m_VSMPackAvailablePagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMPackAvailablePagesUE");
            m_VSMAppendEmptyPhysicalPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMAppendEmptyPhysicalPagesUE");
            m_VSMAppendPhysicalPageListsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMAppendPhysicalPageListsUE");
            m_VSMResetPageWorkListsKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMResetPageWorkListsUE");
            m_VSMMarkDynamicPagesDirtyKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMPrototypeMarkDynamicPagesDirty");
            m_VSMInvalidateDynamicPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMPrototypeInvalidateDynamicPages");
            m_VirtualShadowMapAllocatePagesKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeAllocatePagesKernelName);
            m_VirtualShadowMapMarkAllAllocatedPagesDirtyKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeMarkAllAllocatedPagesDirtyKernelName);
            m_VirtualShadowMapInvalidateStaticPagesKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeInvalidateStaticPagesKernelName);
            m_VirtualShadowMapClearPhysicalPagesKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeClearPhysicalPagesKernelName);
            m_VSMSelectClearPagesKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                "VSMSelectClearPages");
            m_VSMClearPhysicalPagesFastKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                "VSMClearPhysicalPagesFastIndirect");
            m_VSMResetMergePagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMResetMergePages");
            m_VSMSelectMergePagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMSelectMergePages");
            m_VSMMergeStaticPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMMergeStaticPhysicalPagesIndirect");
            m_VSMReducePageOccupancyKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute, "VSMReducePageOccupancyIndirect");
            m_VSMBuildPageWorkListsKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute, "VSMBuildPageWorkListsUE");
            m_VirtualShadowMapFinalizeDirtyPagesKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeFinalizeDirtyPagesKernelName);
            m_VirtualShadowMapPrepareMeshletPageRequestsKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypePrepareMeshletPageRequestsKernelName);
            m_VirtualShadowMapCullMeshletsToPagesKernel = FindKernelOrInvalid(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeCullMeshletsToPagesKernelName);
            m_VSMRemapPagesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMRemapPages");
            m_VSMUpdatePhysicalAddressesKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMUpdatePhysicalPageAddresses");
            m_VSMUpdatePhysicalAddressesUnifiedKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMUpdatePhysicalPageAddressesUnified");
            m_VSMRemapPagesUnifiedKernel = FindKernelOrInvalid(m_VirtualShadowMapPageManagementCompute, "VSMRemapPagesUnified");
            for (int i = 0; i < m_Materials.Length; i++)
            {
                if (m_Materials[i] == null) continue;
                CoreUtils.SetKeyword(m_Materials[i], VirtualShadowMapCasterKeywordName, true);
                CoreUtils.SetKeyword(m_Materials[i], VirtualShadowMapPageCasterKeywordName, true);
            }
        }

        public override void Prepare(ContextContainer frameData)
        {
            VirtualShadowMapPrototypeRuntime.BeginFrame();
            ConfigureRasterState();
            m_PageTable.ClearImportedBuffer();
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;
            m_VirtualShadowMapPrototypeActive = false;
            m_LocalOnlyVSMActive = false;
            m_HasLocalUnityShadowCasters = false;
            m_HasActiveFurShadowCasters = false;
            m_AnyFurShadowCasterMoved = false;
            m_ActiveCamera = null;
            m_NeedsStaticUnityRaster = true;
            m_UseSplitDirectionalUnityRaster = false;
            m_StaticUnityInvalidationBoundsCount = 0;
            m_CameraCullingMask = ~0;
            m_VirtualShadowMapStaticPoolNeedsCacheRefresh = false;
            m_VirtualShadowMapStaticPoolNeedsFullRefresh = false;
            m_DynamicPoolNeedsFullRefresh = false;
            m_HasUntrackedDynamicCasters = false;
            m_DynamicInvalidationBoundsCount = 0;
            m_DynamicShadowRevision = 0u;
            m_VirtualShadowMapPrototypeCacheKey = default;
            m_IsActive = false;
            var shadowSettings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
            m_PageUpdateBudget = 0; // UE produces all requested dirty pages; throttle request resolution instead.
            m_RasterVertexBudget = 0; // Vertex quotas are not UE Nanite load/time feedback.
            var unityScene = VirtualShadowMapPrototypeRuntime.UnityCasterScene;
            unityScene.BeginFrameUpdate();
            base.Prepare(frameData);
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            m_ActiveCamera = cameraData.camera;
            m_CameraCullingMask = m_ActiveCamera != null ? m_ActiveCamera.cullingMask : ~0;
            int currentFrameCount = cameraData.frameIndex >= 0 ? cameraData.frameIndex : Time.frameCount;
            uint furTopologyVersion = VividFurShellRenderer.ShadowCasterTopologyVersion;
            bool furTopologyChanged = m_LastFurShadowTopologyVersion != furTopologyVersion;
            m_LastFurShadowTopologyVersion = furTopologyVersion;
            m_HasActiveFurShadowCasters = VividFurShellRenderUtility.HasActiveShadowCasters(
                m_CameraCullingMask, currentFrameCount, out bool furMoved);
            m_AnyFurShadowCasterMoved = furMoved || furTopologyChanged;
            m_HasLocalUnityShadowCasters = unityScene.StaticEntryCount > 0
                || unityScene.DynamicEntryCount > 0
                || unityScene.TrackedTerrainCount > 0
                || m_HasActiveFurShadowCasters;
            if (!m_IsActive)
            {
                PrepareLocalOnlyVirtualShadowMap(cameraData, frameData, shadowSettings);
                return;
            }
            var shadowData = m_ShadowData;
            m_PageDebugCameraEntityId = cameraData.camera != null
                ? EntityId.ToULong(cameraData.camera.GetEntityId()) : 0ul;
            VirtualShadowMapClipmapLayout clipmaps = m_ShadowData.clipmaps;
            for (int i = 0; i < clipmaps.Count; i++)
            {
                // No receiver-centered sphere: retained pages need every caster in
                // their unchanged light-space prism, not the current camera view.
                VividGPUDrivenCullingContextUtility.Build(clipmaps.Views[i], clipmaps.Projections[i],
                    clipmaps.Centers[i], clipmaps.Rotation * Vector3.right, clipmaps.Rotation * Vector3.up,
                    new Vector2(clipmaps.Resolution, clipmaps.Resolution), false,
                    VividInstancePassMask.Shadows, Vector4.zero, false,
                    out m_ClipmapCullingContexts[i], out m_ClipmapLODContext);
            }
            // w=0 selects orthographic, per-view shadow-texel LOD in MeshletListBuild.
            m_ClipmapLODContext.CameraPosition.w = 0;
            PrepareVirtualShadowMapPrototype(cameraData, frameData);
            if (m_VirtualShadowMapPrototypeActive)
            {
                var settings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
                float angularDiameter = VividAdditionalLightData.DefaultCelestialBodyAngularDiameter;
                var lightData = frameData.GetOrCreate<VividLightData>();
                if (DirectionalRayTracedShadowPass.TryResolveMainDirectionalLight(lightData, out _, out var light)
                    && light != null)
                    angularDiameter = Mathf.Max(light.angularDiameter, 0);
                m_ReceiverViewProjection = cameraData.GetGPUViewProjectionMatrix(renderIntoTexture: true);
                m_ReceiverWidth = cameraData.actualWidth;
                m_ReceiverHeight = cameraData.actualHeight;
                m_ReceiverQuality = VirtualShadowMapReceiverQuality.BuildParameters(settings, cameraData, clipmaps.Resolution);
                m_ReceiverSMRTParameters = VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, angularDiameter);
                m_MarkingLight = VirtualShadowMapReceiverQuality.BuildMarkingLightParameters(clipmaps.Rotation, angularDiameter);
                m_CullBackfacingPixels = settings.virtualShadowMapCullBackfacingPixels.value;
                m_PagePressureEnabled = settings.virtualShadowMapPagePressure.value;
                m_ReceiverParameters = new Vector4(0,
                    shadowData.depthBias, shadowData.slopeScaleDepthBias,
                    0);
                m_HasSubstrateClosureBuffer = VividSubstrateMaterialFrameData.ImportClosureBufferOrDummyForPass(
                    this,
                    frameData,
                    m_ReceiverWidth,
                    m_ReceiverHeight,
                    out m_SubstrateClosureBufferHandle);
            }
            else
            {
                PrepareLocalOnlyVirtualShadowMap(cameraData, frameData, shadowSettings);
            }
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_ShadowData != null) m_ShadowData.virtualShadowMapLevelHintsRendered = false;
            if (!m_VirtualShadowMapPrototypeActive)
            {
                if (m_LocalOnlyVSMActive)
                {
                    var localCmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    using (new ProfilingScope(localCmd, profilingSampler))
                        RecordLocalOnlyVirtualShadowMap(localCmd);
                }
                return;
            }
            if (!m_IsActive) return;
            var nativeCmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                nativeCmd.SetGlobalInt(VSMUnityRasterEnabledId, 0);
                if (m_UseGPUCacheInvalidation)
                {
                    SetVirtualShadowMapPageManagementParameters(nativeCmd);
                    VirtualShadowMapCacheInvalidation.Record(nativeCmd, m_VirtualShadowMapStaticPoolNeedsFullRefresh);
                }
                RecordVirtualShadowMapLayout(nativeCmd);
                if (!TryPrepareMeshletShadowDraws(nativeCmd, out var meshletContext))
                {
                    VirtualShadowMapPerformanceThrottle.CompleteFrame(false);
                    VirtualShadowMapCacheInvalidation.AbortFrame();
                    VirtualShadowMapPrototypeRuntime.MarkFallback(VirtualShadowMapPrototypeFallbackReason.RecordPreparationFailed);
                    return;
                }
                if (m_HasMeshletShadowCasters && !meshletContext.VirtualTextureReady)
                {
                    VirtualShadowMapPerformanceThrottle.CompleteFrame(false);
                    VirtualShadowMapCacheInvalidation.AbortFrame();
                    VirtualShadowMapPrototypeRuntime.MarkFallback(VirtualShadowMapPrototypeFallbackReason.VirtualTextureUnavailable);
                    return;
                }
                nativeCmd.SetGlobalVector(ShadowBiasId, m_ShadowData.shadowCasterState);
                nativeCmd.SetGlobalDepthBias(0.0f, 0.0f);
                var fallbackReason = VirtualShadowMapPrototypeFallbackReason.ReceiverFeedbackUnavailable;
                m_ShadowData.virtualShadowMapRendered = RecordReceiverPageRequests(nativeCmd)
                    && DrawVirtualShadowMapPrototypePages(nativeCmd, in meshletContext, out fallbackReason);
                VirtualShadowMapPerformanceThrottle.CompleteFrame(m_ShadowData.virtualShadowMapRendered);
                VirtualShadowMapPerformanceThrottle.CompleteLocalFrame(
                    m_ShadowData.virtualShadowMapRendered && VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.Active);
                if (m_ShadowData.virtualShadowMapRendered && m_UseGPUCacheInvalidation)
                    VirtualShadowMapCacheInvalidation.CompleteFrame();
                if (!m_ShadowData.virtualShadowMapRendered)
                {
                    VirtualShadowMapCacheInvalidation.AbortFrame();
                    VirtualShadowMapPrototypeRuntime.MarkFallback(fallbackReason);
                }
            }
        }

        private bool RecordReceiverPageRequests(CommandBuffer cmd)
        {
            if (!m_DepthTexture.innerHandle.IsValid() || !m_GBuffer1.innerHandle.IsValid()
                || m_ReceiverWidth <= 0 || m_ReceiverHeight <= 0
                || !VirtualShadowMapPrototypeRuntime.Projections.LayoutRecorded)
                return false;

            var shader = m_VirtualShadowMapPageManagementCompute;
            SetVirtualShadowMapPageManagementParameters(cmd);
            cmd.SetComputeIntParam(shader, VirtualShadowMapPrototypeRuntime.ReceiverMaskEnabledId, 1);
            // Clear roles every frame, but preserve LRU age unless the producer
            // changed or time was rewound. Failed raster frames cannot leak demand.
            int clearKernel = VirtualShadowMapPrototypeRuntime.RequiresReceiverFeedbackReset(
                m_PageDebugCameraEntityId, m_FrameIndex)
                ? m_VSMResetReceiverFeedbackKernel : m_VSMClearReceiverRequestsKernel;
            m_ResetProductionFeedback = clearKernel == m_VSMResetReceiverFeedbackKernel;
            using (new ProfilingScope(cmd, VSMProfiling.ResetFeedback))
            {
                cmd.SetComputeIntParam(shader, VSMPreservePagePressureOnResetId,
                    m_PreservePagePressureOnReset ? 1 : 0);
                cmd.SetComputeVectorParam(shader, VirtualShadowMapReceiverQuality.ParametersId, m_ReceiverQuality);
                cmd.SetComputeBufferParam(shader, clearKernel, VirtualShadowMapReceiverQuality.PressureRWId,
                    VirtualShadowMapPrototypeRuntime.PagePressure);
                cmd.SetComputeBufferParam(shader, clearKernel, VSMPageRequestFlagsId,
                    VirtualShadowMapPrototypeRuntime.PageRequestFlags);
                cmd.SetComputeBufferParam(shader, clearKernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId,
                    VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
                if (clearKernel == m_VSMResetReceiverFeedbackKernel)
                    cmd.SetComputeBufferParam(shader, clearKernel, VSMPrototypePageMetadataId,
                        VirtualShadowMapPrototypeRuntime.PageMetadata);
                cmd.DispatchCompute(shader, clearKernel,
                    CoreUtils.DivRoundUp(VirtualShadowMapPrototypeRuntime.PageTableEntryCount, 64), 1, 1);
            }
            VirtualShadowMapPerformanceThrottle.BeginFrame(cmd, m_FrameIndex,
                VirtualShadowMapPrototypeRuntime.Projections.Generation,
                VirtualShadowMapPrototypeRuntime.Projections.Count, m_ReceiverQuality);
            using (new ProfilingScope(cmd, VSMProfiling.MarkCoarsePages))
            {
                cmd.SetComputeIntParam(shader, VSMPrototypeRequestEnabledId, 1);
                if (m_VSMMarkCoarsePagesUnifiedKernel >= 0)
                {
                    int coarseKernel = m_VSMMarkCoarsePagesUnifiedKernel;
                    int projectionCount = VirtualShadowMapPrototypeRuntime.Projections.Count;
                    cmd.SetComputeIntParam(shader, VirtualShadowMapProjectionSet.CountId, projectionCount);
                    cmd.SetComputeIntParam(shader, VirtualShadowMapLocalLightGrid.MarkCoarsePagesLocalId, 0);
                    cmd.SetComputeBufferParam(shader, coarseKernel, VirtualShadowMapProjectionSet.BufferId,
                        VirtualShadowMapPrototypeRuntime.Projections.Buffer);
                    cmd.SetComputeBufferParam(shader, coarseKernel, VSMPageRequestFlagsId,
                        VirtualShadowMapPrototypeRuntime.PageRequestFlags);
                    cmd.SetComputeBufferParam(shader, coarseKernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId,
                        VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
                    cmd.DispatchCompute(shader, coarseKernel, CoreUtils.DivRoundUp(Mathf.Max(projectionCount, 1), 64), 1, 1);
                }
                else
                {
                    cmd.SetComputeBufferParam(shader, m_VSMMarkCoarsePagesKernel, VirtualShadowMapProjectionSet.BufferId,
                        VirtualShadowMapPrototypeRuntime.Projections.Buffer);
                    cmd.SetComputeBufferParam(shader, m_VSMMarkCoarsePagesKernel, VSMPageRequestFlagsId,
                        VirtualShadowMapPrototypeRuntime.PageRequestFlags);
                    cmd.SetComputeBufferParam(shader, m_VSMMarkCoarsePagesKernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId,
                        VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
                    cmd.DispatchCompute(shader, m_VSMMarkCoarsePagesKernel, 1, 1, 1);
                }
            }
            using (new ProfilingScope(cmd, VSMProfiling.MarkReceivers))
            {
                int kernel = m_VSMMarkReceiverPagesKernel;
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapReceiverQuality.PressureId,
                    VirtualShadowMapPrototypeRuntime.PagePressure);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapProjectionSet.BufferId,
                    VirtualShadowMapPrototypeRuntime.Projections.Buffer);
                cmd.SetComputeBufferParam(shader, kernel, VSMPageRequestFlagsId,
                    VirtualShadowMapPrototypeRuntime.PageRequestFlags);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId,
                    VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
                cmd.SetComputeTextureParam(shader, kernel, DepthTextureId, m_DepthTexture.innerHandle);
                cmd.SetComputeTextureParam(shader, kernel, GBuffer1Id, m_GBuffer1.innerHandle);
                bool hasSubstrate = m_HasSubstrateClosureBuffer && m_SubstrateClosureBufferHandle.IsValid();
                cmd.SetComputeIntParam(shader, SubstrateClosureBufferEnabledId, hasSubstrate ? 1 : 0);
                cmd.SetComputeTextureParam(
                    shader,
                    kernel,
                    SubstrateClosureBufferId,
                    m_SubstrateClosureBufferHandle.IsValid()
                        ? (RenderTargetIdentifier)m_SubstrateClosureBufferHandle
                        : (RenderTargetIdentifier)VividSubstrateMaterialFrameData.GetOrCreateDummyClosureBuffer());
                cmd.SetComputeVectorParam(shader, VirtualShadowMapReceiverQuality.MarkingLightId, m_MarkingLight);
                cmd.SetComputeIntParam(shader, VirtualShadowMapReceiverQuality.CullBackfacingPixelsId,
                    m_CullBackfacingPixels ? 1 : 0);
                cmd.SetComputeMatrixParam(shader, CSMInvViewProjMatrixId, m_ReceiverViewProjection.inverse);
                cmd.SetComputeMatrixParam(shader, VirtualShadowMapReceiverQuality.ViewProjectionId, m_ReceiverViewProjection);
                cmd.SetComputeVectorParam(shader, VirtualShadowMapReceiverQuality.ParametersId, m_ReceiverQuality);
                cmd.SetComputeVectorParam(shader, VirtualShadowMapReceiverQuality.SMRTParametersId, m_ReceiverSMRTParameters);
                cmd.SetComputeVectorParam(shader, VSMReceiverParametersId, m_ReceiverParameters);
                cmd.SetComputeIntParam(shader, CSMOutputWidthId, m_ReceiverWidth);
                cmd.SetComputeIntParam(shader, CSMOutputHeightId, m_ReceiverHeight);
                cmd.SetComputeIntParam(shader, CSMFrameIndexId, m_FrameIndex);
                cmd.SetComputeIntParam(shader, VSMPrototypeRequestEnabledId, 1);
                // UE PageMarkingPixelStrideX/Y = 2, independent of the projection filter.
                const int stride = 2;
                cmd.DispatchCompute(shader, kernel, CoreUtils.DivRoundUp(m_ReceiverWidth, 8 * stride),
                    CoreUtils.DivRoundUp(m_ReceiverHeight, 8 * stride), 1);
            }
            if (VirtualShadowMapPrototypeRuntime.LocalLightGrid.Active)
            {
                VirtualShadowMapPrototypeRuntime.LocalLightGrid.RecordPruneAndMark(
                    cmd, shader,
                    m_VSMClearLocalPageRequestsKernel,
                    m_VSMMarkCoarsePagesUnifiedKernel,
                    m_VSMPruneLightGridKernel,
                    m_VSMMarkLocalReceiverPagesKernel,
                    m_ReceiverWidth, m_ReceiverHeight,
                    m_ReceiverViewProjection.inverse,
                    m_CullBackfacingPixels,
                    m_DepthTexture.innerHandle, m_GBuffer1.innerHandle,
                    VirtualShadowMapPrototypeRuntime.Projections.Count,
                    VirtualShadowMapPrototypeRuntime.PageTableEntryCount,
                    VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.PagePressure,
                    m_PagePressureEnabled,
                    m_FrameIndex,
                    m_SubstrateClosureBufferHandle,
                    m_HasSubstrateClosureBuffer);
            }
            VirtualShadowMapPrototypeRuntime.MarkReceiverFeedbackProduced(m_PageDebugCameraEntityId, m_FrameIndex);
            return true;
        }

        private void RecordVirtualShadowMapLayout(CommandBuffer cmd)
        {
            var projections = VirtualShadowMapPrototypeRuntime.Projections;
            if (projections.Count == 0 || !CanManageVirtualShadowMapPages()
                || m_VSMRemapPagesKernel < 0 || m_VSMUpdatePhysicalAddressesKernel < 0)
                return;
            using var layoutScope = new ProfilingScope(cmd, VSMProfiling.Layout);
            projections.Upload(cmd);
            if (projections.RequiresRemap)
            {
                // Like UE UpdatePhysicalPageAddresses, update one owner per physical slot.
                // Each owner snapshots and clears only its old source. Scatter in
                // the next dispatch cannot overwrite another slot's unread state.
                var shader = m_VirtualShadowMapPageManagementCompute;
                int physicalGroups = CoreUtils.DivRoundUp(VirtualShadowMapPrototypeRuntime.PhysicalPageCapacity, 64);
                SetVirtualShadowMapPageManagementParameters(cmd);
                bool useUnifiedRemap = projections.LocalCount > 0
                    && m_VSMUpdatePhysicalAddressesUnifiedKernel >= 0
                    && m_VSMRemapPagesUnifiedKernel >= 0
                    && projections.NextMapBuffer != null
                    && VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptors != null;
                if (useUnifiedRemap)
                {
                    int updateKernel = m_VSMUpdatePhysicalAddressesUnifiedKernel;
                    int remapKernel = m_VSMRemapPagesUnifiedKernel;
                    cmd.SetComputeIntParam(shader, VirtualShadowMapProjectionSet.CountId, projections.Count);
                    cmd.SetComputeIntParam(shader, VirtualShadowMapProjectionSet.NextMapCountId, projections.NextMapCount);
                    cmd.SetComputeBufferParam(shader, updateKernel, VirtualShadowMapProjectionSet.BufferId, projections.Buffer);
                    cmd.SetComputeBufferParam(shader, updateKernel, VirtualShadowMapProjectionSet.NextMapId, projections.NextMapBuffer);
                    cmd.SetComputeBufferParam(shader, updateKernel, VSMPrototypePageMetadataId, VirtualShadowMapPrototypeRuntime.PageMetadata);
                    cmd.SetComputeBufferParam(shader, updateKernel, VSMPrototypePhysicalPageOwnersId, VirtualShadowMapPrototypeRuntime.PhysicalPageOwners);
                    cmd.SetComputeBufferParam(shader, updateKernel, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptorsId, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptors);
                    cmd.SetComputeBufferParam(shader, updateKernel, VSMRemapPageMetadataId, VirtualShadowMapPrototypeRuntime.RemapPageMetadata);
                    cmd.SetComputeBufferParam(shader, updateKernel, VSMPrototypeWritablePageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                    cmd.DispatchCompute(shader, updateKernel, physicalGroups, 1, 1);

                    cmd.SetComputeBufferParam(shader, remapKernel, VSMRemapPageMetadataId, VirtualShadowMapPrototypeRuntime.RemapPageMetadata);
                    cmd.SetComputeBufferParam(shader, remapKernel, VSMPrototypeWritablePageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                    cmd.SetComputeBufferParam(shader, remapKernel, VSMPrototypePageMetadataId, VirtualShadowMapPrototypeRuntime.PageMetadata);
                    cmd.SetComputeBufferParam(shader, remapKernel, VSMPrototypePhysicalPageOwnersId, VirtualShadowMapPrototypeRuntime.PhysicalPageOwners);
                    cmd.SetComputeBufferParam(shader, remapKernel, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptorsId, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptors);
                    cmd.DispatchCompute(shader, remapKernel, physicalGroups, 1, 1);
                }
                else
                {
                    cmd.SetComputeBufferParam(shader, m_VSMUpdatePhysicalAddressesKernel,
                        VirtualShadowMapProjectionSet.RemapId, projections.RemapBuffer);
                    cmd.SetComputeBufferParam(shader, m_VSMUpdatePhysicalAddressesKernel,
                        VSMPrototypePageMetadataId, VirtualShadowMapPrototypeRuntime.PageMetadata);
                    cmd.SetComputeBufferParam(shader, m_VSMUpdatePhysicalAddressesKernel,
                        VSMPrototypePhysicalPageOwnersId, VirtualShadowMapPrototypeRuntime.PhysicalPageOwners);
                    cmd.SetComputeBufferParam(shader, m_VSMUpdatePhysicalAddressesKernel,
                        VSMRemapPageMetadataId, VirtualShadowMapPrototypeRuntime.RemapPageMetadata);
                    cmd.SetComputeBufferParam(shader, m_VSMUpdatePhysicalAddressesKernel,
                        VSMPrototypeWritablePageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                    cmd.DispatchCompute(shader, m_VSMUpdatePhysicalAddressesKernel, physicalGroups, 1, 1);

                    cmd.SetComputeBufferParam(shader, m_VSMRemapPagesKernel,
                        VirtualShadowMapProjectionSet.RemapId, projections.RemapBuffer);
                    cmd.SetComputeBufferParam(shader, m_VSMRemapPagesKernel,
                        VSMRemapPageMetadataId, VirtualShadowMapPrototypeRuntime.RemapPageMetadata);
                    cmd.SetComputeBufferParam(shader, m_VSMRemapPagesKernel,
                        VSMPrototypeWritablePageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                    cmd.SetComputeBufferParam(shader, m_VSMRemapPagesKernel,
                        VSMPrototypePageMetadataId, VirtualShadowMapPrototypeRuntime.PageMetadata);
                    cmd.SetComputeBufferParam(shader, m_VSMRemapPagesKernel,
                        VSMPrototypePhysicalPageOwnersId, VirtualShadowMapPrototypeRuntime.PhysicalPageOwners);
                    cmd.DispatchCompute(shader, m_VSMRemapPagesKernel, physicalGroups, 1, 1);
                }
            }
            projections.CommitRecordedLayout();
        }

        private void PrepareVirtualShadowMapPrototype(VividCameraData cameraData, ContextContainer frameData)
        {
            m_UseGPUCacheInvalidation = false;
            var settings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
            bool vsmEnabled = settings != null && settings.UseVirtualShadowMaps;
            if (!vsmEnabled
                || (!m_HasUnityShadowCasters && !m_HasMeshletShadowCasters))
            {
                return;
            }

            if (m_HasUnityShadowCasters
                && !VirtualShadowMapUnityCasterCompatibility.IsReady())
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.UnityCasterIncompatible);
                return;
            }

            if (cameraData?.camera == null)
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.InvalidCamera);
                return;
            }

            if (!VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform())
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.UnsupportedPlatform);
                return;
            }

            if (!TryValidateMeshletVirtualShadowMapReadiness(
                    out VirtualShadowMapPrototypeFallbackReason fallbackReason))
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(fallbackReason);
                return;
            }

            VirtualShadowMapClipmapLayout clipmaps = m_ShadowData.clipmaps;
            int virtualResolution = clipmaps.Resolution;
            if (clipmaps.Count <= 0 || !VirtualShadowMapPrototypeRuntime.EnsureResources(
                    virtualResolution, clipmaps.Count, settings.virtualShadowMapPhysicalPageBudget.value))
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.ResourceUnavailable);
                return;
            }

            VirtualShadowMapPrototypeRuntime.Projections.PrepareClipmaps(clipmaps);
            if (settings.virtualShadowMapLocalLights.value && frameData != null)
            {
                var lightData = frameData.GetOrCreate<VividLightData>();
                var clustered = frameData.Contains<VividClusteredLightingData>()
                    ? frameData.Get<VividClusteredLightingData>() : null;
                var localGrid = VirtualShadowMapPrototypeRuntime.LocalLightGrid;
                var registry = VirtualShadowMapPrototypeRuntime.Registry;
                int localCount = localGrid.CollectLocalLights(
                    lightData, cameraData,
                    settings.virtualShadowMapLocalResolution.value,
                    settings.virtualShadowMapResolutionLodBiasLocal.value,
                    settings.virtualShadowMapDistantLightPixelThreshold.value,
                    useReceiverMask: true,
                    maxFullLocalFaces: settings.virtualShadowMapLocalFullFaceBudget.value,
                    adaptiveDistantThreshold: true);
                if (localCount > 0)
                {
                    registry.PrepareFrame(
                        m_PageDebugCameraEntityId,
                        clipmaps,
                        localGrid.CollectedDescriptors,
                        localCount,
                        settings.virtualShadowMapDistantLightRefreshBudget.value);
                    if (localGrid.PrepareForPass(this, registry, clustered, cameraData,
                        settings.virtualShadowMapResolutionLodBiasLocal.value))
                    {
                        VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.PrepareForPass(
                            this,
                            registry,
                            settings.virtualShadowMapPhysicalPageBudget.value,
                            settings.virtualShadowMapLocalFinePageQuotaRatio.value,
                            settings.virtualShadowMapPagePressure.value,
                            settings.virtualShadowMapCacheDeformableMeshesInvalidate.value);
                    }
                }
            }
            if (!VirtualShadowMapPerformanceThrottle.Prepare(settings, m_VirtualShadowMapPageManagementCompute))
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(VirtualShadowMapPrototypeFallbackReason.PageManagementUnavailable);
                return;
            }
            if (VirtualShadowMapPerformanceThrottle.Enabled)
            {
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.Current, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.Previous, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.Feedback, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.ClusterCounts, AccessFlags.ReadWrite);
                if (VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.Active
                    && VirtualShadowMapPerformanceThrottle.PrepareLocal(VirtualShadowMapPrototypeRuntime.Registry.ProjectionCount))
                {
                    PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.LocalCurrent, AccessFlags.ReadWrite);
                    PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.LocalPrevious, AccessFlags.ReadWrite);
                    PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.LocalClusterCounts, AccessFlags.ReadWrite);
                }
            }
            VirtualShadowMapHZB.EnsureResources(m_VirtualShadowMapPageManagementCompute);
            PassRecorder.ImportTextureForPass(this, VirtualShadowMapHZB.Texture, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapHZB.PreviousTable, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapHZB.PreviousProjections, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapHZB.DeferredArgs, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapHZB.BuildArgs, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapHZB.ActivePages, AccessFlags.ReadWrite);
            for (int i = 0; i < clipmaps.Count && m_HasUnityShadowCasters; i++)
            {
                var drawSettings = new ShadowDrawingSettings(m_CullingResults, m_MainLightVisibleIndex);
#pragma warning disable CS0618
                drawSettings.splitData = clipmaps.Splits[i];
#pragma warning restore CS0618
                drawSettings.splitIndex = -1;
                drawSettings.objectsFilter = ShadowObjectsFilter.AllObjects;
                drawSettings.useRenderingLayerMaskTest = false;
                m_ClipmapDrawSettings[i] = drawSettings;
            }
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.Projections.RemapBuffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.Projections.NextMapBuffer, AccessFlags.ReadWrite);
            m_PageTable.SetImportedBuffer(VirtualShadowMapPrototypeRuntime.PageTable);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageMetadata, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageRequestFlags, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageReceiverMasks, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalPageDescriptors, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PossibleMappedLevels, AccessFlags.Write);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageCullHierarchy, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.UncachedPageRectBounds, AccessFlags.ReadWrite);
            var geometryBounds = VividGPUDrivenSystem.instance?.BufferSet?.VSMGeometryBounds;
            if (geometryBounds?.LodNodes != null && geometryBounds.Meshlets != null)
            {
                PassRecorder.ImportBufferForPass(this, geometryBounds.LodNodes, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, geometryBounds.Meshlets, AccessFlags.Read);
            }
            var lodHierarchy = VividGPUDrivenSystem.instance?.BufferSet?.VSMLODHierarchy;
            if (lodHierarchy?.Nodes != null && lodHierarchy.Roots != null)
            {
                PassRecorder.ImportBufferForPass(this, lodHierarchy.Nodes, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, lodHierarchy.Roots, AccessFlags.Read);
            }
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.ActiveViews, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.InstanceDispatchArgs, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageCullDispatchArgs, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalPageOwners, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.MergePageWorkList, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.MergePageDispatchArgs, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.AllocationRequests, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalPageLists, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.AllocationSummary, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageWorkList, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs, AccessFlags.ReadWrite);
            VirtualShadowMapPrototypeRuntime.ResolvePagePressureForCamera(
                m_PageDebugCameraEntityId, out m_PreservePagePressureOnReset);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PagePressure, AccessFlags.ReadWrite);
            if (ProductionFeedbackEnabled)
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.ProductionFeedback, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.RemapPageMetadata, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this,
                VirtualShadowMapPrototypeRuntime.Projections.Buffer, AccessFlags.ReadWrite);

            if (!CanManageVirtualShadowMapPages() || m_VSMRemapPagesKernel < 0
                || m_VSMUpdatePhysicalAddressesKernel < 0
                || (ProductionFeedbackEnabled && (m_VSMUpdateProductionBudgetKernel < 0
                    || m_VSMCaptureProductionWorkKernel < 0 || m_VSMCompleteProductionFeedbackKernel < 0
                    || m_VSMBuildPageWorkListsFeedbackKernel < 0)))
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.PageManagementUnavailable);
                return;
            }

            if (ReferenceEquals(m_DepthTexture, m_DefaultReceiverDepth)
                || ReferenceEquals(m_GBuffer1, m_DefaultReceiverNormal)
                || m_VSMMarkReceiverPagesKernel < 0 || m_VSMClearReceiverRequestsKernel < 0
                || m_VSMResetReceiverFeedbackKernel < 0)
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.ReceiverFeedbackUnavailable);
                return;
            }

            VirtualShadowMapPrototypeRuntime.MarkPrepared();
            VividGPUDrivenSystem gpuDrivenSystem = m_HasMeshletShadowCasters
                ? VividGPUDrivenSystem.instance
                : null;
            gpuDrivenSystem?.UpdateVirtualTextureShadowInvalidations(m_VirtualTextureFrameData);
            m_VirtualShadowMapPrototypeCacheKey = new VirtualShadowMapPrototypeCacheKey(
                EntityId.ToULong(cameraData.camera.GetEntityId()),
                m_HasMeshletShadowCasters ? gpuDrivenSystem.PrimitiveScene.SceneToken : 0u,
                m_HasMeshletShadowCasters ? gpuDrivenSystem.PrimitiveScene.StaticShadowRevision : 0u,
                m_HasMeshletShadowCasters ? gpuDrivenSystem.TextureBindingRevision : 0u,
                clipmaps.Count,
                virtualResolution,
                m_HasMeshletShadowCasters ? gpuDrivenSystem.ForcedMeshLODNodeDepth : 0,
                m_HasMeshletShadowCasters ? gpuDrivenSystem.MeshLODErrorThreshold : 0.0f,
                0.0f, // VSM slope bias is receiver-only; it cannot invalidate cached caster depth.
                m_ShadowData.shadowCasterState,
                cameraData.camera.cullingMask,
                VirtualShadowMapPrototypeRuntime.Projections.Generation);
            if (!m_VirtualShadowMapPrototypeCacheKey.IsValid)
            {
                VirtualShadowMapPrototypeRuntime.MarkFallback(
                    VirtualShadowMapPrototypeFallbackReason.InvalidCacheKey);
                return;
            }

            m_VirtualShadowMapStaticPoolNeedsCacheRefresh =
                VirtualShadowMapPrototypeRuntime.RequiresStaticCacheRefresh(
                    m_VirtualShadowMapPrototypeCacheKey);
            m_VirtualShadowMapStaticPoolNeedsFullRefresh =
                VirtualShadowMapPrototypeRuntime.RequiresFullStaticCacheRefresh(
                    m_VirtualShadowMapPrototypeCacheKey);
            var unityScene = VirtualShadowMapPrototypeRuntime.UnityCasterScene;
            VividPrimitiveScene invalidationScene = gpuDrivenSystem?.PrimitiveScene
                ?? VividGPUDrivenSystem.instance?.PrimitiveScene;
            if (invalidationScene != null)
            {
                // Unified control plane: feed loose Unity MeshRenderers/Terrains into PrimitiveScene
                // so VSMCacheInvalidation runs one shared GPU HZB-culled invalidation pass
                // (even in pure Unity-caster scenes with zero VividMeshletRenderers).
                if (m_HasUnityShadowCasters && !unityScene.HasTrulyUnboundedCasters)
                    unityScene.SyncInvalidationSourcesToPrimitiveScene(invalidationScene);
                else
                    invalidationScene.ClearExternalShadowInvalidationSources();

                VirtualShadowMapCacheInvalidation.Prepare(invalidationScene,
                    m_VirtualShadowMapPageManagementCompute, (uint)cameraData.camera.cullingMask,
                    settings.virtualShadowMapCacheInvalidateUseHZB.value,
                    settings.virtualShadowMapCacheDeformableMeshesInvalidate.value);
                m_UseGPUCacheInvalidation = true;
                if (VirtualShadowMapCacheInvalidation.NeedsFullRefresh)
                {
                    m_VirtualShadowMapStaticPoolNeedsFullRefresh = true;
                    m_VirtualShadowMapStaticPoolNeedsCacheRefresh = true;
                }
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapCacheInvalidation.Sources, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapCacheInvalidation.States, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapCacheInvalidation.Queue, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapCacheInvalidation.Args, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapCacheInvalidation.DispatchArgs, AccessFlags.ReadWrite);
            }
            VividPrimitiveScene dynamicScene = gpuDrivenSystem?.PrimitiveScene;
            m_DynamicShadowRevision = dynamicScene?.DynamicShadowRevision ?? 0u;
            m_UseSplitDirectionalUnityRaster = m_HasUnityShadowCasters && !unityScene.HasTrulyUnboundedCasters
                && (unityScene.StaticEntryCount > 0 || unityScene.DynamicEntryCount > 0
                    || unityScene.TrackedTerrainCount > 0 || m_HasActiveFurShadowCasters);
            m_HasUntrackedDynamicCasters = m_HasUnityShadowCasters
                && (unityScene.HasTrulyUnboundedCasters
                    || !VividShadowData.IsBoundsUsable(m_ShadowData.unityShadowCasterBounds));
            m_DynamicPoolNeedsFullRefresh = VirtualShadowMapPrototypeRuntime.RequiresFullDynamicCacheRefresh(
                m_VirtualShadowMapPrototypeCacheKey, m_HasUntrackedDynamicCasters)
                || (m_UseGPUCacheInvalidation && VirtualShadowMapCacheInvalidation.NeedsFullRefresh)
                || m_AnyFurShadowCasterMoved;

            // When GPU cache invalidation is active on the split path, directional Unity static/dynamic
            // invalidations are already executed inside VSMCacheInvalidation (with Static HZB culling).
            bool useCpuDirectionalUnityInvalidation = !(m_UseGPUCacheInvalidation && m_UseSplitDirectionalUnityRaster);

            m_StaticUnityInvalidationBoundsCount = 0;
            if (useCpuDirectionalUnityInvalidation && !m_VirtualShadowMapStaticPoolNeedsFullRefresh
                && m_UseSplitDirectionalUnityRaster && unityScene.StaticInvalidationCount > 0)
            {
                if (!VirtualShadowMapPrototypeRuntime.UploadStaticInvalidationBounds(unityScene.StaticInvalidationBounds))
                {
                    VirtualShadowMapPrototypeRuntime.MarkFallback(VirtualShadowMapPrototypeFallbackReason.ResourceUnavailable);
                    return;
                }
                m_StaticUnityInvalidationBoundsCount = unityScene.StaticInvalidationCount;
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.StaticInvalidationBounds, AccessFlags.Read);
            }

            m_DynamicInvalidationBoundsCount = 0;
            NativeArray<VividStaticShadowInvalidationBounds> dynamicBounds = default;
            if (useCpuDirectionalUnityInvalidation && !m_DynamicPoolNeedsFullRefresh)
            {
                dynamicBounds = m_UseSplitDirectionalUnityRaster
                    ? unityScene.DynamicInvalidationBounds
                    : VirtualShadowMapPrototypeRuntime.BuildDynamicInvalidationBounds(
                        dynamicBounds, m_HasUnityShadowCasters, m_ShadowData.unityShadowCasterBounds);
                if (dynamicBounds.Length > 0
                    && !VirtualShadowMapPrototypeRuntime.UploadDynamicInvalidationBounds(dynamicBounds))
                {
                    VirtualShadowMapPrototypeRuntime.MarkFallback(VirtualShadowMapPrototypeFallbackReason.ResourceUnavailable);
                    return;
                }
                m_DynamicInvalidationBoundsCount = dynamicBounds.Length;
            }
            if (m_DynamicInvalidationBoundsCount > 0)
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.DynamicInvalidationBounds, AccessFlags.Read);

            bool forceStaticUnityDirty = m_VirtualShadowMapStaticPoolNeedsCacheRefresh
                || m_VirtualShadowMapStaticPoolNeedsFullRefresh
                || VirtualShadowMapPrototypeRuntime.Projections.RequiresRemap
                || VirtualShadowMapPrototypeRuntime.Registry.RequiresRemap
                || VirtualShadowMapPrototypeRuntime.Registry.DistantRefreshedThisFrame > 0
                || unityScene.StaticInvalidationCount > 0;
            m_NeedsStaticUnityRaster = unityScene.EvaluateStaticRasterNeeded(
                m_PageDebugCameraEntityId,
                cameraData.camera.transform.position,
                cameraData.camera.transform.rotation,
                cameraData.camera.fieldOfView,
                forceStaticUnityDirty);

            PassRecorder.ImportTextureForPass(
                this,
                VirtualShadowMapPrototypeRuntime.PhysicalPagePool,
                AccessFlags.ReadWrite);
            PassRecorder.ImportTextureForPass(
                this,
                VirtualShadowMapPrototypeRuntime.RasterDepth,
                AccessFlags.ReadWrite);
            if (m_HasUnityShadowCasters || m_HasLocalUnityShadowCasters)
            {
                PassRecorder.ImportTextureForPass(this,
                    VirtualShadowMapPrototypeRuntime.UnityRasterDepth, AccessFlags.ReadWrite);
                VirtualShadowMapPrototypeRuntime.UnityRigidIndirectRenderer.PrepareForPass(this, unityScene);
            }
            PassRecorder.ImportBufferForPass(
                this,
                VirtualShadowMapPrototypeRuntime.AllocatorCounters,
                AccessFlags.ReadWrite);
            m_VirtualShadowMapPrototypeActive = true;
            VirtualShadowMapPrototypeRuntime.MarkReady(
                m_VirtualShadowMapStaticPoolNeedsCacheRefresh);
        }

        internal static bool ShouldPrepareVirtualShadowMapPrototype(
            bool prototypeEnabled,
            bool hasUnityShadowCasters,
            bool hasMeshletShadowCasters,
            bool unityCastersCompatible)
        {
            return prototypeEnabled
                && (hasUnityShadowCasters || hasMeshletShadowCasters)
                && (!hasUnityShadowCasters || unityCastersCompatible);
        }

        private bool TryValidateMeshletVirtualShadowMapReadiness(
            out VirtualShadowMapPrototypeFallbackReason fallbackReason)
        {
            fallbackReason = VirtualShadowMapPrototypeFallbackReason.None;
            if (!m_HasMeshletShadowCasters)
                return true;

            if (!SystemInfo.supportsRenderTargetArrayIndexFromVertexShader)
            {
                fallbackReason =
                    VirtualShadowMapPrototypeFallbackReason.UnsupportedPlatform;
                return false;
            }

            if (!m_MeshletRenderingActive
                || !VividGPUDrivenSystem.HasInstance)
            {
                fallbackReason =
                    VirtualShadowMapPrototypeFallbackReason.GPUDrivenUnavailable;
                return false;
            }

            VividGPUDrivenSystem system = VividGPUDrivenSystem.instance;
            if (!system.IsAvailable
                || system.SceneData == null
                || system.SceneData.InstanceCount == 0)
            {
                fallbackReason =
                    VirtualShadowMapPrototypeFallbackReason.GPUDrivenUnavailable;
                return false;
            }

            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            if (!HasMeshletShadowShaderResources(resources))
            {
                fallbackReason = VirtualShadowMapPrototypeFallbackReason
                    .MeshletShaderResourceUnavailable;
                return false;
            }

            if (m_VirtualShadowMapPrepareMeshletPageRequestsKernel < 0
                || m_VirtualShadowMapCullMeshletsToPagesKernel < 0)
            {
                fallbackReason = VirtualShadowMapPrototypeFallbackReason
                    .PageManagementUnavailable;
                return false;
            }

            if (m_PrimitiveShadowDrawSet == null
                || m_StaticPrimitiveShadowDrawSet == null
                || m_DynamicPrimitiveShadowDrawSet == null)
            {
                fallbackReason = VirtualShadowMapPrototypeFallbackReason
                    .MeshletDrawSetUnavailable;
                return false;
            }

            for (int materialIndex = 0;
                 materialIndex < m_Materials.Length;
                 materialIndex++)
            {
                if (m_Materials[materialIndex] == null)
                {
                    fallbackReason = VirtualShadowMapPrototypeFallbackReason
                        .MeshletShaderResourceUnavailable;
                    return false;
                }
            }

            if (system.UsesVirtualTexture
                && !GPUDrivenVirtualTextureBindingUtility.TryGetBinding(
                    m_VirtualTextureFrameData,
                    out _))
            {
                fallbackReason = VirtualShadowMapPrototypeFallbackReason
                    .VirtualTextureUnavailable;
                return false;
            }

            return true;
        }

        private bool TryPrepareMeshletPageDraws(
            CommandBuffer nativeCmd,
            VividGPUDrivenSystem system,
            GraphicsBuffer sourceRequestsBuffer,
            GraphicsBuffer sourceArgsBuffer,
            int casterLayer,
            out GraphicsBuffer pageRequestsBuffer,
            out GraphicsBuffer pageArgsBuffer, bool postHZB = false)
        {
            using var pageScope = new ProfilingScope(nativeCmd, VSMProfiling.PageCull);
            pageRequestsBuffer = null;
            pageArgsBuffer = null;
            if (system == null
                || sourceRequestsBuffer == null
                || sourceArgsBuffer == null
                || VirtualShadowMapPrototypeRuntime.Projections.Count <= 0
                || m_ShadowData?.viewProjMatrices == null
                || m_VirtualShadowMapPageManagementCompute == null
                || m_VirtualShadowMapPrepareMeshletPageRequestsKernel < 0
                || m_VirtualShadowMapCullMeshletsToPagesKernel < 0)
            {
                return false;
            }

            VividGPUDrivenBufferSet sceneBuffers = system.BufferSet;
            if (sceneBuffers?.InstanceDataBuffer == null
                || sceneBuffers.MeshletsBuffer == null
                || !VirtualShadowMapPrototypeRuntime
                    .EnsureMeshletPageRequestCapacity(
                        sourceRequestsBuffer.count))
            {
                return false;
            }

            pageRequestsBuffer =
                VirtualShadowMapPrototypeRuntime.MeshletPageRequests;
            pageArgsBuffer =
                VirtualShadowMapPrototypeRuntime.MeshletPageIndirectArgs;
            if (pageRequestsBuffer == null || pageArgsBuffer == null)
                return false;

            VirtualShadowMapHZB.EnsureDeferredCapacity(sourceRequestsBuffer.count);
            int cullKernel = VirtualShadowMapPerformanceThrottle.Enabled
                ? (postHZB ? VirtualShadowMapPerformanceThrottle.PostCullKernel : VirtualShadowMapPerformanceThrottle.CullKernel)
                : (postHZB ? VirtualShadowMapHZB.PostKernel : m_VirtualShadowMapCullMeshletsToPagesKernel);
            int sourceRequestsPerCascadeCapacity =
                sourceRequestsBuffer.count / VirtualShadowMapPrototypeRuntime.Projections.Count;
            if (sourceRequestsPerCascadeCapacity <= 0)
                return false;

            ComputeShader compute = m_VirtualShadowMapPageManagementCompute;
            VirtualShadowMapPerformanceThrottle.BeginCull(nativeCmd, cullKernel);
            VirtualShadowMapHZB.BindCull(nativeCmd, compute, cullKernel, postHZB, casterLayer);
            nativeCmd.SetComputeIntParam(compute, RasterWindowPagesId,
                VirtualShadowMapPrototypeRuntime.RasterWindowScale);
            var vsmCulling = VirtualShadowMapCullingParameters.ForCurrentFrame(casterLayer);
            vsmCulling.BindViews(nativeCmd, compute, m_VirtualShadowMapPrepareMeshletPageRequestsKernel);
            vsmCulling.BindViews(nativeCmd, compute, cullKernel);
            nativeCmd.SetComputeBufferParam(compute, m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VirtualShadowMapPrototypeRuntime.PageCullDispatchArgsRWId, VirtualShadowMapPrototypeRuntime.PageCullDispatchArgs);
            nativeCmd.SetComputeIntParam(
                compute,
                VSMPrototypeSourceRequestsPerCascadeCapacityId,
                sourceRequestsPerCascadeCapacity);
            nativeCmd.SetComputeIntParam(
                compute,
                VSMPrototypeCasterLayerId,
                casterLayer);
            nativeCmd.SetComputeBufferParam(compute,
                cullKernel,
                VirtualShadowMapProjectionSet.BufferId,
                VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            SetVirtualShadowMapPageManagementParameters(nativeCmd);

            nativeCmd.SetComputeBufferParam(
                compute,
                m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VSMPrototypePhysicalPageOwnersId,
                VirtualShadowMapPrototypeRuntime.PhysicalPageOwners);
            nativeCmd.SetComputeBufferParam(
                compute,
                m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VSMPrototypePageTableId,
                VirtualShadowMapPrototypeRuntime.PageTable);
            nativeCmd.SetComputeBufferParam(
                compute,
                m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VSMPrototypePageMetadataId,
                VirtualShadowMapPrototypeRuntime.PageMetadata);
            nativeCmd.SetComputeBufferParam(
                compute,
                m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VSMPrototypeMeshletRasterPagesId,
                VirtualShadowMapPrototypeRuntime.MeshletRasterPages);
            nativeCmd.SetComputeBufferParam(
                compute,
                m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VSMPrototypeSourceMeshletIndirectArgsId,
                sourceArgsBuffer);
            nativeCmd.SetComputeBufferParam(
                compute,
                m_VirtualShadowMapPrepareMeshletPageRequestsKernel,
                VSMPrototypeMeshletPageIndirectArgsId,
                pageArgsBuffer);
            using (new ProfilingScope(nativeCmd, VSMProfiling.PagePrepare))
            {
                // Post culling uses the same source segments and dirty-page lists.
                // Reset only instance counts; preserve front/back record offsets.
                if (postHZB)
                {
                    nativeCmd.SetComputeBufferParam(compute, VirtualShadowMapHZB.ResetPostKernel,
                        VSMPrototypeMeshletPageIndirectArgsId, pageArgsBuffer);
                    nativeCmd.DispatchCompute(compute, VirtualShadowMapHZB.ResetPostKernel, 1, 1, 1);
                }
                else
                    nativeCmd.DispatchCompute(compute, m_VirtualShadowMapPrepareMeshletPageRequestsKernel, 1, 1, 1);
            }

            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypeSourceMeshletRequestsId,
                sourceRequestsBuffer);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypeSourceMeshletIndirectArgsId,
                sourceArgsBuffer);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypeMeshletPageRequestsId,
                pageRequestsBuffer);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypeMeshletPageIndirectArgsId,
                pageArgsBuffer);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypeMeshletRasterPagesId,
                VirtualShadowMapPrototypeRuntime.MeshletRasterPages);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypePageTableId,
                VirtualShadowMapPrototypeRuntime.PageTable);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VSMPrototypePageMetadataId,
                VirtualShadowMapPrototypeRuntime.PageMetadata);
            nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, cullKernel,
                VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
            nativeCmd.SetComputeIntParam(compute, VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsEnabledId, 1);
            nativeCmd.SetComputeBufferParam(compute, cullKernel,
                VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsId, VirtualShadowMapPrototypeRuntime.UncachedPageRectBounds);
            nativeCmd.SetComputeIntParam(compute, VirtualShadowMapPrototypeRuntime.PageCullHierarchyEnabledId, 1);
            nativeCmd.SetComputeBufferParam(compute, cullKernel,
                VirtualShadowMapPrototypeRuntime.PageCullHierarchyId, VirtualShadowMapPrototypeRuntime.PageCullHierarchy);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer);
            bool directPrimitiveMode = system.UsePrimitiveSceneDirect;
            int instanceDataCount = directPrimitiveMode
                ? system.PrimitiveScene.DrawSectionTable.Count
                : sceneBuffers.InstanceCount;
            nativeCmd.SetComputeIntParam(
                compute,
                VividGPUDrivenShaderIDs._InstanceDataCount,
                instanceDataCount);
            system.PrimitiveSceneBufferSet.BindToCompute(
                nativeCmd,
                compute,
                cullKernel,
                system.PrimitiveScene,
                directPrimitiveMode);
            nativeCmd.SetComputeBufferParam(
                compute,
                cullKernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer);
            nativeCmd.SetComputeIntParam(
                compute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount);
            sceneBuffers.VSMGeometryBounds.BindMeshlets(nativeCmd, compute, cullKernel);
            using (new ProfilingScope(nativeCmd, VSMProfiling.PageExpand))
            {
                nativeCmd.DispatchCompute(
                    compute,
                    cullKernel,
                    postHZB ? VirtualShadowMapHZB.DeferredArgs : VirtualShadowMapPrototypeRuntime.PageCullDispatchArgs,
                    postHZB ? 0u : (uint)casterLayer * 3u * sizeof(uint));
            }
            return true;
        }

        private static readonly int VSMProductionAccumulateId = Shader.PropertyToID("_VSMProductionAccumulate");

        private void RecordProductionWork(CommandBuffer cmd, GraphicsBuffer args, uint submittedMask, int layer,
            bool accumulate = false)
        {
            if (!ProductionFeedbackEnabled) return;
            using var scope = new ProfilingScope(cmd, VSMProfiling.ProductionFeedback);
            var shader = m_VirtualShadowMapPageManagementCompute;
            cmd.SetComputeIntParam(shader, VSMProductionDrawMaskId, (int)submittedMask);
            cmd.SetComputeIntParam(shader, VSMProductionAccumulateId, accumulate ? 1 : 0);
            cmd.SetComputeIntParam(shader, VSMPrototypeCasterLayerId, layer);
            cmd.SetComputeBufferParam(shader, m_VSMCaptureProductionWorkKernel,
                VSMPrototypeMeshletPageIndirectArgsId, args);
            cmd.SetComputeBufferParam(shader, m_VSMCaptureProductionWorkKernel,
                VSMProductionFeedbackRWId, VirtualShadowMapPrototypeRuntime.ProductionFeedback);
            cmd.DispatchCompute(shader, m_VSMCaptureProductionWorkKernel, 1, 1, 1);
        }

        private uint DrawMeshletVirtualShadowMapPages(
            CommandBuffer nativeCmd,
            VividGPUDrivenSystem system,
            GraphicsBuffer requestsBuffer,
            GraphicsBuffer argsBuffer,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            uint submittedMask = 0u;
            for (int rendererListIndex = 0;
                 rendererListIndex < m_Materials.Length;
                 rendererListIndex++)
            {
                VividRendererListID batchKey =
                    (VividRendererListID)rendererListIndex;
                if (!system.IsShadowRendererBatchActive(batchKey))
                    continue;

                Material material =
                    m_Materials[rendererListIndex];
                if (material == null)
                    continue;
                if (!virtualTextureReady
                    && (batchKey & VividRendererListID.AlphaTest) != 0)
                {
                    continue;
                }

                m_DrawProperties.Clear();
                m_DrawProperties.SetBuffer(
                    VSMPrototypeMeshletPageRequestsId,
                    requestsBuffer);
                m_DrawProperties.SetBuffer(
                    s_UnityIndirectDrawArgsId,
                    argsBuffer);
                m_DrawProperties.SetBuffer(
                    VSMPrototypeMeshletRasterPagesId,
                    VirtualShadowMapPrototypeRuntime.MeshletRasterPages);
                if (system.UsesVirtualTexture && virtualTextureReady)
                {
                    GPUDrivenVirtualTextureBindingUtility.BindSpaceProperties(
                        m_DrawProperties,
                        virtualTextureBinding,
                        m_VirtualTextureSpaceParams,
                        m_VirtualTextureMipOffsets,
                        m_VirtualTextureLayerFallbacks,
                        m_FrameIndex,
                        m_VirtualTextureFrameData.AdaptiveMipBias);
                }

                for (int requestMode = 0; requestMode < 2; requestMode++)
                {
                    m_DrawProperties.SetInteger(
                        s_UnityBaseCommandIdId,
                        requestMode * RendererListCount + rendererListIndex);
                    submittedMask |= 1u << (requestMode * RendererListCount + rendererListIndex);
                    nativeCmd.DrawProceduralIndirect(
                        Matrix4x4.identity,
                        material,
                        0,
                        MeshTopology.Triangles,
                        argsBuffer,
                        VividGPUDrivenCullingBuffers.GetIndirectDrawArgsByteOffset(
                            requestMode,
                            rendererListIndex),
                        m_DrawProperties);
                }
            }

            if (system?.SceneData?.HasProgrammableVisibilityRasterPrograms() == true)
            {
                submittedMask |= DrawProgrammableSlabVirtualShadowMapPages(
                    nativeCmd,
                    system,
                    requestsBuffer,
                    argsBuffer,
                    virtualTextureReady,
                    in virtualTextureBinding);
            }

            return submittedMask;
        }

        private uint DrawProgrammableSlabVirtualShadowMapPages(
            CommandBuffer nativeCmd,
            VividGPUDrivenSystem system,
            GraphicsBuffer requestsBuffer,
            GraphicsBuffer argsBuffer,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            uint submittedMask = 0u;
            bool windows = VirtualShadowMapPrototypeRuntime.PageWindowsEnabled;
            int rasterWindowPages = VirtualShadowMapPrototypeRuntime.RasterWindowScale;
            float zWrite = windows ? 0.0f : 1.0f;
            CompareFunction zTest = windows ? CompareFunction.Always : CompareFunction.LessEqual;

            var dynamicPrograms = system.SceneData.DynamicSlabPrograms;
            for (int i = 0; i < dynamicPrograms.Count; i++)
            {
                VividDynamicSlabProgramBinding binding = dynamicPrograms[i];
                if (!binding.RequiresProgrammableVisibilityRaster
                    || binding.RasterShader == null
                    || binding.Descriptor == null)
                {
                    continue;
                }

                if (!virtualTextureReady && binding.Descriptor.HasCustomCoverage)
                    continue;

                int shadowShellCount = Mathf.Clamp(
                    binding.Descriptor.ShadowShellLayerCount,
                    1,
                    VividSlabProgramDescriptor.MaxSupportedShellLayerCount);
                float uniformShellStep = shadowShellCount > 1
                    ? 1.0f / (shadowShellCount - 1)
                    : 1.0f;

                for (int rendererListIndex = 0; rendererListIndex < m_Materials.Length; rendererListIndex++)
                {
                    VividRendererListID batchKey = (VividRendererListID)rendererListIndex;
                    if (!system.IsShadowRendererBatchActive(batchKey))
                        continue;

                    Material material = GetOrCreateProgrammableSlabShadowMaterial(
                        binding.Descriptor,
                        binding.RasterShader,
                        GetCullMode(batchKey),
                        enableVsmCaster: true,
                        enableVsmPageCaster: true,
                        vsmRasterWindowPages: rasterWindowPages,
                        zWrite: zWrite,
                        zTest: zTest,
                        vsmRasterWindowPagesId: RasterWindowPagesId,
                        zWriteId: ZWriteId,
                        zTestId: ZTestId,
                        vsmCasterKeyword: VirtualShadowMapCasterKeywordName,
                        vsmPageCasterKeyword: VirtualShadowMapPageCasterKeywordName,
                        out int passIndex);
                    if (material == null || passIndex < 0)
                        continue;

                    system.ConfigureTextureBackendKeyword(material);

                    m_DrawProperties.Clear();
                    m_DrawProperties.SetBuffer(VSMPrototypeMeshletPageRequestsId, requestsBuffer);
                    m_DrawProperties.SetBuffer(s_UnityIndirectDrawArgsId, argsBuffer);
                    m_DrawProperties.SetBuffer(
                        VSMPrototypeMeshletRasterPagesId,
                        VirtualShadowMapPrototypeRuntime.MeshletRasterPages);
                    m_DrawProperties.SetInteger(s_TargetSlabProgramId, (int)(uint)binding.ProgramID);
                    if (system.UsesVirtualTexture && virtualTextureReady)
                    {
                        GPUDrivenVirtualTextureBindingUtility.BindSpaceProperties(
                            m_DrawProperties,
                            virtualTextureBinding,
                            m_VirtualTextureSpaceParams,
                            m_VirtualTextureMipOffsets,
                            m_VirtualTextureLayerFallbacks,
                            m_FrameIndex,
                            m_VirtualTextureFrameData.AdaptiveMipBias);
                    }

                    for (int shellIndex = shadowShellCount - 1; shellIndex >= 0; --shellIndex)
                    {
                        float uniformShellHeight = shadowShellCount > 1
                            ? (float)shellIndex / (shadowShellCount - 1)
                            : 0.0f;
                        m_DrawProperties.SetVector(
                            s_SlabShellParamsId,
                            new Vector4(uniformShellHeight, uniformShellStep, shellIndex, shadowShellCount));

                        for (int requestMode = 0; requestMode < 2; requestMode++)
                        {
                            m_DrawProperties.SetInteger(
                                s_UnityBaseCommandIdId,
                                requestMode * RendererListCount + rendererListIndex);
                            submittedMask |= 1u << (requestMode * RendererListCount + rendererListIndex);
                            nativeCmd.DrawProceduralIndirect(
                                Matrix4x4.identity,
                                material,
                                passIndex,
                                MeshTopology.Triangles,
                                argsBuffer,
                                VividGPUDrivenCullingBuffers.GetIndirectDrawArgsByteOffset(
                                    requestMode,
                                    rendererListIndex),
                                m_DrawProperties);
                        }
                    }
                }
            }

            return submittedMask;
        }

        private bool DrawVirtualShadowMapPrototypePages(
            CommandBuffer nativeCmd,
            in MeshletShadowRecordContext meshletContext,
            out VirtualShadowMapPrototypeFallbackReason fallbackReason)
        {
            fallbackReason =
                VirtualShadowMapPrototypeFallbackReason.PhysicalResourceUnavailable;
            RTHandle physicalPagePool =
                VirtualShadowMapPrototypeRuntime.PhysicalPagePool;
            RTHandle rasterDepth = VirtualShadowMapPrototypeRuntime.RasterDepth;
            GraphicsBuffer pageTable = VirtualShadowMapPrototypeRuntime.PageTable;
            GraphicsBuffer pageMetadata =
                VirtualShadowMapPrototypeRuntime.PageMetadata;
            GraphicsBuffer physicalPageOwners =
                VirtualShadowMapPrototypeRuntime.PhysicalPageOwners;
            GraphicsBuffer allocatorCounters =
                VirtualShadowMapPrototypeRuntime.AllocatorCounters;
            int pageTableEntryCount = VirtualShadowMapPrototypeRuntime.PageTableEntryCount;
            int physicalPageCapacity =
                VirtualShadowMapPrototypeRuntime.PhysicalPageCapacity;
            if (physicalPagePool == null
                || rasterDepth == null
                || pageTable == null
                || pageMetadata == null
                || physicalPageOwners == null
                || allocatorCounters == null
                || pageTableEntryCount <= 0
                || physicalPageCapacity <= 0
                || !CanManageVirtualShadowMapPages())
            {
                return false;
            }

            var directionalUnityScene = VirtualShadowMapPrototypeRuntime.UnityCasterScene;
            bool hasDirectionalDynamicMeshlets = m_HasMeshletShadowCasters
                && (meshletContext.DynamicDrawSet == null || meshletContext.DynamicDrawSet.DrawCount > 0);
            bool hasDirectionalDynamicUnity = m_HasUnityShadowCasters
                && (!m_UseSplitDirectionalUnityRaster
                    || directionalUnityScene == null
                    || directionalUnityScene.DynamicEntryCount > 0
                    || m_HasActiveFurShadowCasters);
            bool hasDirectionalDynamicCasters = hasDirectionalDynamicMeshlets || hasDirectionalDynamicUnity;
            int directionalDynamicSkipMode = VirtualShadowMapPrototypeRuntime
                .GetDirectionalDynamicCasterSkipMode(hasDirectionalDynamicCasters);

            using (new ProfilingScope(nativeCmd, VSMProfiling.Allocate))
            {
                var shader = m_VirtualShadowMapPageManagementCompute;
                nativeCmd.SetComputeIntParam(shader, VirtualShadowMapPrototypeRuntime.DynamicCasterSkipModeId,
                    directionalDynamicSkipMode);
                using var allocationCommitScope = new ProfilingScope(nativeCmd, VSMProfiling.AllocationCommit);
                for (int stage = 0; stage < 6; stage++)
                {
                    int kernel = stage switch
                    {
                        0 => m_VSMResetPhysicalPageListsKernel,
                        1 => m_VSMUpdatePhysicalPagesKernel,
                        2 => m_VSMPackAvailablePagesKernel,
                        3 => m_VSMAppendEmptyPhysicalPagesKernel,
                        4 => m_VirtualShadowMapAllocatePagesKernel,
                        _ => m_VSMAppendPhysicalPageListsKernel,
                    };
                    using var stageScope = new ProfilingScope(nativeCmd, stage switch
                    {
                        0 => VSMProfiling.ResetPhysicalPageLists,
                        1 => VSMProfiling.UpdatePhysicalPages,
                        2 => VSMProfiling.PackAvailablePages,
                        3 => VSMProfiling.AppendEmptyPages,
                        4 => VSMProfiling.AllocateNewMappings,
                        _ => VSMProfiling.AppendPhysicalPageLists,
                    });
                    BindVirtualShadowMapPageManagementBuffers(nativeCmd, kernel,
                        pageTable, pageMetadata, physicalPageOwners, allocatorCounters);
                    nativeCmd.SetComputeBufferParam(shader, kernel,
                        VirtualShadowMapPrototypeRuntime.PhysicalPageListsId, VirtualShadowMapPrototypeRuntime.PhysicalPageLists);
                    nativeCmd.SetComputeBufferParam(shader, kernel,
                        VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasksId, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks);
                    nativeCmd.SetComputeBufferParam(shader, kernel, VSMPageRequestFlagsId, VirtualShadowMapPrototypeRuntime.PageRequestFlags);
                    nativeCmd.SetComputeBufferParam(shader, kernel,
                        VirtualShadowMapReceiverQuality.PressureRWId, VirtualShadowMapPrototypeRuntime.PagePressure);
                    int groups = stage == 0 || stage == 2 ? 1
                        : CoreUtils.DivRoundUp(stage == 4 ? pageTableEntryCount : physicalPageCapacity, 64);
                    nativeCmd.DispatchCompute(shader, kernel, groups, 1, 1);
                }
            }

            nativeCmd.SetGlobalBuffer(VirtualShadowMapProjectionSet.BufferId,
                VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            nativeCmd.SetGlobalBuffer(VSMPrototypePageTableId, pageTable);
            nativeCmd.SetGlobalBuffer(VSMPrototypePageMetadataId, pageMetadata);
            nativeCmd.SetGlobalInt(VirtualShadowMapPrototypeRuntime.ReceiverMaskEnabledId, 1);
            nativeCmd.SetGlobalBuffer(VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
            nativeCmd.SetGlobalInt(
                VSMPrototypePageSizeId,
                VirtualShadowMapPrototypeRuntime.PageSize);
            nativeCmd.SetGlobalInt(
                VSMPrototypeVirtualResolutionId,
                VirtualShadowMapPrototypeRuntime.VirtualResolution);
            nativeCmd.SetGlobalInt(
                VSMPrototypePagesPerAxisId,
                VirtualShadowMapPrototypeRuntime.PagesPerAxis);
            nativeCmd.SetGlobalInt(
                VSMPrototypePhysicalPagesPerRowId,
                VirtualShadowMapPrototypeRuntime.PhysicalPagesPerRow);

            bool staticCacheHit = !m_VirtualShadowMapStaticPoolNeedsCacheRefresh
                && !VirtualShadowMapPrototypeRuntime.RequiresStaticCacheRefresh(
                    m_VirtualShadowMapPrototypeCacheKey);
            if (m_VirtualShadowMapStaticPoolNeedsFullRefresh)
            {
                using var invalidationScope = new ProfilingScope(nativeCmd, VSMProfiling.Invalidate);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                    m_VirtualShadowMapMarkAllAllocatedPagesDirtyKernel, VSMPrototypePageMetadataId, pageMetadata);
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute,
                    m_VirtualShadowMapMarkAllAllocatedPagesDirtyKernel, CoreUtils.DivRoundUp(pageTableEntryCount, 64), 1, 1);
            }
            else if (m_StaticUnityInvalidationBoundsCount > 0)
            {
                using var invalidationScope = new ProfilingScope(nativeCmd, VSMProfiling.Invalidate);
                var shader = m_VirtualShadowMapPageManagementCompute;
                int kernel = m_VirtualShadowMapInvalidateStaticPagesKernel;
                nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypePageMetadataId, pageMetadata);
                nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypeStaticInvalidationBoundsId,
                    VirtualShadowMapPrototypeRuntime.StaticInvalidationBounds);
                nativeCmd.SetComputeIntParam(shader, VSMPrototypeStaticInvalidationBoundsCountId, m_StaticUnityInvalidationBoundsCount);
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.DispatchCompute(shader, kernel,
                    m_StaticUnityInvalidationBoundsCount,
                    VirtualShadowMapPrototypeRuntime.Projections.Count, 1);
            }

            using (new ProfilingScope(nativeCmd, VSMProfiling.DynamicInvalidate))
            {
                bool full = m_DynamicPoolNeedsFullRefresh
                    || VirtualShadowMapPrototypeRuntime.RequiresFullDynamicCacheRefresh(
                        m_VirtualShadowMapPrototypeCacheKey, m_HasUntrackedDynamicCasters);
                if (full || m_DynamicInvalidationBoundsCount > 0)
                {
                    var shader = m_VirtualShadowMapPageManagementCompute;
                    int kernel = full ? m_VSMMarkDynamicPagesDirtyKernel : m_VSMInvalidateDynamicPagesKernel;
                    nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypePageMetadataId, pageMetadata);
                    if (!full)
                    {
                        nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypeStaticInvalidationBoundsId,
                            VirtualShadowMapPrototypeRuntime.DynamicInvalidationBounds);
                        nativeCmd.SetComputeIntParam(shader, VSMPrototypeStaticInvalidationBoundsCountId, m_DynamicInvalidationBoundsCount);
                    }
                    SetVirtualShadowMapPageManagementParameters(nativeCmd);
                    nativeCmd.DispatchCompute(shader, kernel,
                        full ? CoreUtils.DivRoundUp(pageTableEntryCount, 64) : m_DynamicInvalidationBoundsCount,
                        full ? 1 : VirtualShadowMapPrototypeRuntime.Projections.Count, 1);
                }
            }

            if (ProductionFeedbackEnabled)
            {
                using var feedbackScope = new ProfilingScope(nativeCmd, VSMProfiling.ProductionFeedback);
                var shader = m_VirtualShadowMapPageManagementCompute;
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.SetComputeIntParam(shader, VSMPageUpdateBudgetId, m_PageUpdateBudget);
                nativeCmd.SetComputeIntParam(shader, VSMRasterVertexBudgetId, m_RasterVertexBudget);
                nativeCmd.SetComputeIntParam(shader, VSMProductionResetId, m_ResetProductionFeedback ? 1 : 0);
                nativeCmd.SetComputeBufferParam(shader, m_VSMUpdateProductionBudgetKernel,
                    VSMProductionFeedbackRWId, VirtualShadowMapPrototypeRuntime.ProductionFeedback);
                nativeCmd.DispatchCompute(shader, m_VSMUpdateProductionBudgetKernel, 1, 1, 1);
            }

            using (new ProfilingScope(nativeCmd, VSMProfiling.BuildPageWorkLists))
            {
                var shader = m_VirtualShadowMapPageManagementCompute;
                int kernel = ProductionFeedbackEnabled ? m_VSMBuildPageWorkListsFeedbackKernel : m_VSMBuildPageWorkListsKernel;
                if (!ProductionFeedbackEnabled)
                {
                    SetVirtualShadowMapPageManagementParameters(nativeCmd);
                    nativeCmd.SetComputeBufferParam(shader, m_VSMResetPageWorkListsKernel,
                        VSMPageWorkDispatchArgsRWId, VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs);
                    nativeCmd.DispatchCompute(shader, m_VSMResetPageWorkListsKernel, 1, 1, 1);
                }
                nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypeWritablePageTableId, pageTable);
                if (ProductionFeedbackEnabled)
                    nativeCmd.SetComputeBufferParam(shader, kernel, VSMProductionFeedbackRWId,
                        VirtualShadowMapPrototypeRuntime.ProductionFeedback);
                nativeCmd.SetComputeIntParam(shader, VSMPageUpdateBudgetId, m_PageUpdateBudget);
                nativeCmd.SetComputeBufferParam(shader, kernel,
                    VSMPrototypePageMetadataId, pageMetadata);

                nativeCmd.SetComputeBufferParam(shader, kernel,
                    VSMPageRequestFlagsId, VirtualShadowMapPrototypeRuntime.PageRequestFlags);
                nativeCmd.SetComputeBufferParam(shader, kernel,
                    VSMPrototypePhysicalPageOwnersId, physicalPageOwners);
                nativeCmd.SetComputeBufferParam(shader, kernel,
                    VSMPageWorkListRWId, VirtualShadowMapPrototypeRuntime.PageWorkList);
                nativeCmd.SetComputeBufferParam(shader, kernel,
                    VSMPageWorkDispatchArgsRWId, VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs);
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.DispatchCompute(shader, kernel,
                    ProductionFeedbackEnabled ? 1 : CoreUtils.DivRoundUp(physicalPageCapacity, 64), 1, 1);
            }

            VirtualShadowMapPrototypeRuntime.ResetCompactedViews(nativeCmd);
            RecordPageCullHierarchy(nativeCmd);

            using (new ProfilingScope(nativeCmd, VSMProfiling.Clear))
            {
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                if (m_VSMSelectClearPagesKernel >= 0 && m_VSMClearPhysicalPagesFastKernel >= 0)
                {
                    var shader = m_VirtualShadowMapPageManagementCompute;
                    nativeCmd.SetComputeBufferParam(shader, m_VSMSelectClearPagesKernel,
                        VSMPageWorkDispatchArgsId, VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs);
                    nativeCmd.SetComputeBufferParam(shader, m_VSMSelectClearPagesKernel,
                        VSMPageWorkListId, VirtualShadowMapPrototypeRuntime.PageWorkList);
                    nativeCmd.SetComputeBufferParam(shader, m_VSMSelectClearPagesKernel,
                        VSMPrototypePhysicalPageOwnersId, physicalPageOwners);
                    nativeCmd.SetComputeBufferParam(shader, m_VSMSelectClearPagesKernel,
                        VSMPrototypePageMetadataId, pageMetadata);
                    nativeCmd.SetComputeBufferParam(shader, m_VSMSelectClearPagesKernel,
                        MergeListRWId, VirtualShadowMapPrototypeRuntime.MergePageWorkList);
                    nativeCmd.SetComputeBufferParam(shader, m_VSMSelectClearPagesKernel,
                        MergeArgsRWId, VirtualShadowMapPrototypeRuntime.MergePageDispatchArgs);
                    nativeCmd.DispatchCompute(shader, m_VSMSelectClearPagesKernel, 1, 1, 1);

                    nativeCmd.SetComputeBufferParam(shader, m_VSMClearPhysicalPagesFastKernel,
                        MergeListId, VirtualShadowMapPrototypeRuntime.MergePageWorkList);
                    nativeCmd.SetComputeTextureParam(shader, m_VSMClearPhysicalPagesFastKernel,
                        VSMPhysicalPagePoolRWId, physicalPagePool);
                    nativeCmd.DispatchCompute(shader, m_VSMClearPhysicalPagesFastKernel,
                        VirtualShadowMapPrototypeRuntime.MergePageDispatchArgs, 0);
                }
                else
                {
                    nativeCmd.SetComputeBufferParam(
                        m_VirtualShadowMapPageManagementCompute,
                        m_VirtualShadowMapClearPhysicalPagesKernel,
                        VSMPrototypePageMetadataId,
                        pageMetadata);
                    nativeCmd.SetComputeBufferParam(
                        m_VirtualShadowMapPageManagementCompute,
                        m_VirtualShadowMapClearPhysicalPagesKernel,
                        VSMPrototypePhysicalPageOwnersId,
                        physicalPageOwners);
                    nativeCmd.SetComputeTextureParam(
                        m_VirtualShadowMapPageManagementCompute,
                        m_VirtualShadowMapClearPhysicalPagesKernel,
                        VSMPhysicalPagePoolRWId,
                        physicalPagePool);
                    nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                        m_VirtualShadowMapClearPhysicalPagesKernel, VSMPageWorkListId,
                        VirtualShadowMapPrototypeRuntime.PageWorkList);
                    nativeCmd.DispatchCompute(
                        m_VirtualShadowMapPageManagementCompute,
                        m_VirtualShadowMapClearPhysicalPagesKernel,
                        VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs,
                        VirtualShadowMapPrototypeRuntime.ClearWorkArgsOffset);
                }
            }

            bool canDrawStaticMeshletCasters = false;
            GraphicsBuffer staticRequestsBuffer = null;
            GraphicsBuffer staticArgsBuffer = null;
            GraphicsBuffer staticPageRequestsBuffer = null;
            GraphicsBuffer staticPageArgsBuffer = null;
            if (m_HasMeshletShadowCasters)
            {
                using var cullScope = new ProfilingScope(nativeCmd, VSMProfiling.StaticCull);
                if (!TryPrepareMeshletShadowPoolDraws(
                    nativeCmd,
                    meshletContext.System,
                    meshletContext.StaticDrawSet,
                    out staticRequestsBuffer,
                    out staticArgsBuffer,
                    out bool hasStaticDraws, m_ClipmapCullingContexts, VirtualShadowMapPrototypeRuntime.Projections.Count, in m_ClipmapLODContext,
                    VirtualShadowMapCullingParameters.ForCurrentFrame(0)))
                {
                    fallbackReason = VirtualShadowMapPrototypeFallbackReason
                        .RecordPreparationFailed;
                    return false;
                }

                canDrawStaticMeshletCasters = hasStaticDraws
                    && HasRenderableMeshletShadowBatch(
                        meshletContext.System,
                        meshletContext.VirtualTextureReady);
                if (canDrawStaticMeshletCasters
                    && !TryPrepareMeshletPageDraws(
                        nativeCmd,
                        meshletContext.System,
                        staticRequestsBuffer,
                        staticArgsBuffer,
                        casterLayer: 0,
                        out staticPageRequestsBuffer,
                        out staticPageArgsBuffer))
                {
                    fallbackReason = VirtualShadowMapPrototypeFallbackReason
                        .RecordPreparationFailed;
                    return false;
                }
            }

            if (canDrawStaticMeshletCasters)
            {
#if UNITY_EDITOR
                VSMProfiling.PageDrawDiagnostic?.Invoke(nativeCmd, 0,
                    staticPageRequestsBuffer, staticPageArgsBuffer);
#endif
                using var rasterScope = new ProfilingScope(nativeCmd, VSMProfiling.StaticRaster);
                nativeCmd.SetGlobalInt(VSMPrototypeCasterLayerId, 0);
                using (new ProfilingScope(nativeCmd, VSMProfiling.StaticRasterClear))
                {
                    CoreUtils.SetRenderTarget(
                        nativeCmd,
                        rasterDepth,
                        VirtualShadowMapPrototypeRuntime.PageWindowsEnabled ? ClearFlag.None : ClearFlag.Depth,
                        Color.black,
                        depthSlice: -1);
                }
                uint submittedMask = 0u;
                using (new ProfilingScope(nativeCmd, VSMProfiling.StaticRasterDraw))
                {
                    nativeCmd.SetRandomWriteTarget(0, physicalPagePool);
                    submittedMask = DrawMeshletVirtualShadowMapPages(
                        nativeCmd,
                        meshletContext.System,
                        staticPageRequestsBuffer,
                        staticPageArgsBuffer,
                        meshletContext.VirtualTextureReady,
                        meshletContext.VirtualTextureBinding);
                    nativeCmd.ClearRandomWriteTargets();
                }
                VirtualShadowMapPerformanceThrottle.Capture(nativeCmd, submittedMask);
                RecordProductionWork(nativeCmd, staticPageArgsBuffer, submittedMask, 0);
            }

            if (canDrawStaticMeshletCasters && VirtualShadowMapHZB.Enabled)
            {
                // UE main/post contract: the main pass may only defer an occluded
                // candidate. Retest it against depth produced in this frame.
                VirtualShadowMapHZB.Build(nativeCmd, 1);
                using (new ProfilingScope(nativeCmd, VirtualShadowMapHZB.PostCullSampler))
                {
                    if (!TryPrepareMeshletPageDraws(nativeCmd, meshletContext.System,
                            staticRequestsBuffer, staticArgsBuffer, 0,
                            out staticPageRequestsBuffer, out staticPageArgsBuffer, postHZB: true))
                    {
                        fallbackReason = VirtualShadowMapPrototypeFallbackReason.RecordPreparationFailed;
                        return false;
                    }
                }
                using (new ProfilingScope(nativeCmd, VirtualShadowMapHZB.PostRasterSampler))
                {
                    CoreUtils.SetRenderTarget(nativeCmd, rasterDepth, ClearFlag.None, Color.black, depthSlice: -1);
                    nativeCmd.SetGlobalInt(VSMPrototypeCasterLayerId, 0);
                    nativeCmd.SetRandomWriteTarget(0, physicalPagePool);
                    uint submitted = DrawMeshletVirtualShadowMapPages(nativeCmd, meshletContext.System,
                        staticPageRequestsBuffer, staticPageArgsBuffer,
                        meshletContext.VirtualTextureReady, meshletContext.VirtualTextureBinding);
                    nativeCmd.ClearRandomWriteTargets();
                    VirtualShadowMapPerformanceThrottle.Capture(nativeCmd, submitted);
                    RecordProductionWork(nativeCmd, staticPageArgsBuffer, submitted, 0, accumulate: true);
                }
            }

            bool canDrawDynamicMeshletCasters = false;
            GraphicsBuffer dynamicRequestsBuffer = null;
            GraphicsBuffer dynamicArgsBuffer = null;
            GraphicsBuffer dynamicPageRequestsBuffer = null;
            GraphicsBuffer dynamicPageArgsBuffer = null;
            if (m_HasMeshletShadowCasters && hasDirectionalDynamicMeshlets)
            {
                using var cullScope = new ProfilingScope(nativeCmd, VSMProfiling.DynamicCull);
                if (!TryPrepareMeshletShadowPoolDraws(
                    nativeCmd,
                    meshletContext.System,
                    meshletContext.DynamicDrawSet,
                    out dynamicRequestsBuffer,
                    out dynamicArgsBuffer,
                    out bool hasDynamicDraws, m_ClipmapCullingContexts, VirtualShadowMapPrototypeRuntime.Projections.Count, in m_ClipmapLODContext,
                    VirtualShadowMapCullingParameters.ForCurrentFrame(1)))
                {
                    fallbackReason = VirtualShadowMapPrototypeFallbackReason
                        .RecordPreparationFailed;
                    return false;
                }

                canDrawDynamicMeshletCasters = hasDynamicDraws
                    && HasRenderableMeshletShadowBatch(
                        meshletContext.System,
                        meshletContext.VirtualTextureReady);
                if (canDrawDynamicMeshletCasters
                    && !TryPrepareMeshletPageDraws(
                        nativeCmd,
                        meshletContext.System,
                        dynamicRequestsBuffer,
                        dynamicArgsBuffer,
                        casterLayer: 1,
                        out dynamicPageRequestsBuffer,
                        out dynamicPageArgsBuffer))
                {
                    fallbackReason = VirtualShadowMapPrototypeFallbackReason
                        .RecordPreparationFailed;
                    return false;
                }
            }

            if (canDrawDynamicMeshletCasters)
            {
#if UNITY_EDITOR
                VSMProfiling.PageDrawDiagnostic?.Invoke(nativeCmd, 1,
                    dynamicPageRequestsBuffer, dynamicPageArgsBuffer);
#endif
                using var rasterScope = new ProfilingScope(nativeCmd, VSMProfiling.DynamicRaster);
                nativeCmd.SetGlobalInt(VSMPrototypeCasterLayerId, 1);
                using (new ProfilingScope(nativeCmd, VSMProfiling.DynamicRasterClear))
                {
                    CoreUtils.SetRenderTarget(
                        nativeCmd,
                        rasterDepth,
                        VirtualShadowMapPrototypeRuntime.PageWindowsEnabled ? ClearFlag.None : ClearFlag.Depth,
                        Color.black,
                        depthSlice: -1);
                }
                uint submittedMask = 0u;
                using (new ProfilingScope(nativeCmd, VSMProfiling.DynamicRasterDraw))
                {
                    nativeCmd.SetRandomWriteTarget(0, physicalPagePool);
                    if (canDrawDynamicMeshletCasters)
                    {
                        submittedMask = DrawMeshletVirtualShadowMapPages(
                            nativeCmd,
                            meshletContext.System,
                            dynamicPageRequestsBuffer,
                            dynamicPageArgsBuffer,
                            meshletContext.VirtualTextureReady,
                            meshletContext.VirtualTextureBinding);
                    }
                    nativeCmd.ClearRandomWriteTargets();
                }
                VirtualShadowMapPerformanceThrottle.Capture(nativeCmd, submittedMask);
                RecordProductionWork(nativeCmd, dynamicPageArgsBuffer, submittedMask, 1);
            }
            if (canDrawDynamicMeshletCasters && VirtualShadowMapHZB.Enabled)
            {
                // UE main/post contract: the main pass may only defer an occluded
                // candidate. Retest it against depth produced in this frame.
                VirtualShadowMapHZB.Build(nativeCmd, 0);
                using (new ProfilingScope(nativeCmd, VirtualShadowMapHZB.PostCullSampler))
                {
                    if (!TryPrepareMeshletPageDraws(nativeCmd, meshletContext.System,
                            dynamicRequestsBuffer, dynamicArgsBuffer, 1,
                            out dynamicPageRequestsBuffer, out dynamicPageArgsBuffer, postHZB: true))
                    {
                        fallbackReason = VirtualShadowMapPrototypeFallbackReason.RecordPreparationFailed;
                        return false;
                    }
                }
                using (new ProfilingScope(nativeCmd, VirtualShadowMapHZB.PostRasterSampler))
                {
                    CoreUtils.SetRenderTarget(nativeCmd, rasterDepth, ClearFlag.None, Color.black, depthSlice: -1);
                    nativeCmd.SetGlobalInt(VSMPrototypeCasterLayerId, 1);
                    nativeCmd.SetRandomWriteTarget(0, physicalPagePool);
                    uint submitted = DrawMeshletVirtualShadowMapPages(nativeCmd, meshletContext.System,
                        dynamicPageRequestsBuffer, dynamicPageArgsBuffer,
                        meshletContext.VirtualTextureReady, meshletContext.VirtualTextureBinding);
                    nativeCmd.ClearRandomWriteTargets();
                    VirtualShadowMapPerformanceThrottle.Capture(nativeCmd, submitted);
                    RecordProductionWork(nativeCmd, dynamicPageArgsBuffer, submitted, 1, accumulate: true);
                }
            }

            if (m_HasUnityShadowCasters)
            {
                if (m_UseSplitDirectionalUnityRaster)
                {
                    var unityScene = VirtualShadowMapPrototypeRuntime.UnityCasterScene;
                    var rigidIndirect = VirtualShadowMapPrototypeRuntime.UnityRigidIndirectRenderer;
                    rigidIndirect.ResetFrameStats(isLocal: false);

                    bool useRigidIndirect = rigidIndirect.IsReady && m_UnityRigidKernels.IsValid && rasterDepth != null;
                    if (useRigidIndirect)
                    {
                        var dirProjections = VirtualShadowMapPrototypeRuntime.Projections;
                        int dirProjCount = dirProjections.Count;
                        int dirPagesPerAxis = VirtualShadowMapPrototypeRuntime.PagesPerAxis;
                        int dirEntryCount = VirtualShadowMapPrototypeRuntime.PageTableEntryCount;
                        // Unified single-pass GPU indirect culling + windowed draw across Static (Slice 1) and
                        // Dynamic (Slice 0): halves compute dispatches (8 -> 4) and eliminates mid-pass Graphics->Compute
                        // flushes, while emitting 0 Static culling threads whenever Static pages are 100% cache-hit.
                        if (unityScene.StaticIndirectLayer.InstanceCount > 0 || unityScene.DynamicIndirectLayer.InstanceCount > 0)
                        {
                            rigidIndirect.RecordCombinedLayers(
                                nativeCmd, m_VirtualShadowMapPageManagementCompute, in m_UnityRigidKernels,
                                unityScene.StaticIndirectLayer, unityScene.DynamicIndirectLayer,
                                includeStatic: true, includeDynamic: true, isLocal: false,
                                dirProjections.Buffer, dirProjCount, compactStartVsmId: 0,
                                dirEntryCount, dirPagesPerAxis,
                                VirtualShadowMapPrototypeRuntime.PageCullHierarchy.count, dirProjCount,
                                VirtualShadowMapPrototypeRuntime.PageTable,
                                VirtualShadowMapPrototypeRuntime.PageMetadata,
                                VirtualShadowMapPrototypeRuntime.PageReceiverMasks,
                                VirtualShadowMapPrototypeRuntime.UncachedPageRectBounds,
                                VirtualShadowMapPrototypeRuntime.PageCullHierarchy,
                                physicalPagePool, rasterDepth,
                                receiverMaskEnabled: true,
                                pageCullHierarchyEnabled: true,
                                m_CameraCullingMask, m_ShadowData.shadowCasterState,
                                out _, out _);
                        }
                    }

                    Camera furLodCamera = m_ActiveCamera != null ? m_ActiveCamera : m_LODCamera;
                    bool hasFurLodCamera = furLodCamera != null;
                    Vector3 furLodCameraPosWS = hasFurLodCamera ? furLodCamera.transform.position : Vector3.zero;
                    m_DirectionalUnityCasterRenderer.RecordDirectionalUnityRaster(
                        nativeCmd,
                        VirtualShadowMapPrototypeRuntime.Projections,
                        unityScene,
                        physicalPagePool,
                        VirtualShadowMapPrototypeRuntime.UnityRasterDepth,
                        m_ShadowData.shadowCasterState,
                        m_CameraCullingMask,
                        m_NeedsStaticUnityRaster,
                        fallbackOnly: useRigidIndirect,
                        uncachedPageRectBounds: VirtualShadowMapPrototypeRuntime.UncachedPageRectBounds,
                        includeFurCasters: m_HasActiveFurShadowCasters,
                        lodCameraPosWS: furLodCameraPosWS,
                        hasLodCamera: hasFurLodCamera,
                        frameCount: m_FrameIndex);
                }
                else
                {
                    using var unityScope = new ProfilingScope(nativeCmd, VSMProfiling.UnityRaster);
                    nativeCmd.SetGlobalInt(VSMPrototypeCasterLayerId, 1);
                    int resolution = VirtualShadowMapPrototypeRuntime.VirtualResolution;
                    int tileSize = VirtualShadowMapPrototypeRuntime.UnityRasterDepth.rt.width;
                    int tilesPerAxis = CoreUtils.DivRoundUp(resolution, tileSize);
                    nativeCmd.SetGlobalInt(VSMUnityPagesPerAxisId, 0);
                    nativeCmd.SetGlobalInt(VSMUnityRasterEnabledId, 1);
                    for (int projectionIndex = 0;
                         projectionIndex < VirtualShadowMapPrototypeRuntime.Projections.Count;
                         projectionIndex++)
                    {
                        // Unity shadow renderer lists are single-use per frame.
                        // Each coarse raster tile needs its own list (not one per page).
                        var settings = m_ClipmapDrawSettings[projectionIndex];
                        nativeCmd.SetGlobalInt(VSMProjectionIndexId, projectionIndex);
                        nativeCmd.EnableKeyword(s_VirtualShadowMapCasterKeyword);
                        for (int y = 0; y < tilesPerAxis; y++)
                        for (int x = 0; x < tilesPerAxis; x++)
                        {
                            var rendererList = m_RenderContext.CreateShadowRendererList(ref settings);
                            int originX = x * tileSize;
                            int originY = y * tileSize;
                            CoreUtils.SetRenderTarget(nativeCmd,
                                VirtualShadowMapPrototypeRuntime.UnityRasterDepth, ClearFlag.Depth);
                            nativeCmd.SetGlobalMatrix(VSMRasterViewProjectionId,
                                VirtualShadowMapPrototypeRuntime.Projections.GetRasterMatrix(
                                    projectionIndex, resolution, tileSize, originX, originY,
                                    SystemInfo.graphicsUVStartsAtTop));
                            nativeCmd.SetGlobalVector(VSMRasterOriginId,
                                new Vector4(originX, originY, 0, 0));
                            nativeCmd.SetRandomWriteTarget(0, physicalPagePool);
                            nativeCmd.DrawRendererList(rendererList);
                            VividFurShellRenderUtility.DrawFallbackShadowCasters(
                                nativeCmd,
                                m_CameraCullingMask,
                                m_ActiveCamera != null ? m_ActiveCamera : m_LODCamera,
                                m_FrameIndex);
                            nativeCmd.ClearRandomWriteTargets();
                        }
                        nativeCmd.DisableKeyword(s_VirtualShadowMapCasterKeyword);
                    }
                    nativeCmd.SetGlobalInt(VSMUnityRasterEnabledId, 0);
                }
            }

            // Static-invalid pages initialized both slices and redrew dynamic casters.
            // Publish their final max only after both raster paths have completed.
            using (new ProfilingScope(nativeCmd, VSMProfiling.SelectMergePages))
            {
                var shader = m_VirtualShadowMapPageManagementCompute;
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.SetComputeBufferParam(shader, m_VSMResetMergePagesKernel, MergeArgsRWId,
                    VirtualShadowMapPrototypeRuntime.MergePageDispatchArgs);
                nativeCmd.DispatchCompute(shader, m_VSMResetMergePagesKernel, 1, 1, 1);
                nativeCmd.SetComputeBufferParam(shader, m_VSMSelectMergePagesKernel, VSMPrototypePageMetadataId, pageMetadata);
                nativeCmd.SetComputeBufferParam(shader, m_VSMSelectMergePagesKernel, VSMPrototypePhysicalPageOwnersId, physicalPageOwners);
                nativeCmd.SetComputeBufferParam(shader, m_VSMSelectMergePagesKernel, MergeListRWId,
                    VirtualShadowMapPrototypeRuntime.MergePageWorkList);
                nativeCmd.SetComputeBufferParam(shader, m_VSMSelectMergePagesKernel, MergeArgsRWId,
                    VirtualShadowMapPrototypeRuntime.MergePageDispatchArgs);
                nativeCmd.DispatchCompute(shader, m_VSMSelectMergePagesKernel, CoreUtils.DivRoundUp(physicalPageCapacity, 64), 1, 1);
            }
            using (new ProfilingScope(nativeCmd, VSMProfiling.MergeStaticPages))
            {
                var shader = m_VirtualShadowMapPageManagementCompute;
                int kernel = m_VSMMergeStaticPagesKernel;
                nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypePageMetadataId, pageMetadata);
                nativeCmd.SetComputeBufferParam(shader, kernel, VSMPrototypePhysicalPageOwnersId, physicalPageOwners);
                nativeCmd.SetComputeBufferParam(shader, kernel, MergeListId, VirtualShadowMapPrototypeRuntime.MergePageWorkList);
                nativeCmd.SetComputeTextureParam(shader, kernel, VSMPhysicalPagePoolRWId, physicalPagePool);
                nativeCmd.DispatchCompute(shader, kernel, VirtualShadowMapPrototypeRuntime.MergePageDispatchArgs, 0);
            }

            using (new ProfilingScope(nativeCmd, VSMProfiling.Occupancy))
            {
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                    m_VSMReducePageOccupancyKernel, VSMPageWorkListId,
                    VirtualShadowMapPrototypeRuntime.PageWorkList);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                    m_VSMReducePageOccupancyKernel, VSMPrototypePageMetadataId, pageMetadata);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                    m_VSMReducePageOccupancyKernel, VSMPrototypePhysicalPageOwnersId, physicalPageOwners);
                nativeCmd.SetComputeTextureParam(m_VirtualShadowMapPageManagementCompute,
                    m_VSMReducePageOccupancyKernel, VSMPhysicalPagePoolId, physicalPagePool);

                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute,
                    m_VSMReducePageOccupancyKernel, VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs,
                    VirtualShadowMapPrototypeRuntime.OccupancyWorkArgsOffset);
            }

            using (new ProfilingScope(nativeCmd, VSMProfiling.Finalize))
            {
                nativeCmd.SetComputeIntParam(
                    m_VirtualShadowMapPageManagementCompute,
                    VirtualShadowMapPrototypeRuntime.DynamicCasterSkipModeId,
                    directionalDynamicSkipMode);
                nativeCmd.SetComputeBufferParam(
                    m_VirtualShadowMapPageManagementCompute,
                    m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VSMPrototypePageMetadataId,
                    pageMetadata);
                SetVirtualShadowMapPageManagementParameters(nativeCmd);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VSMPrototypeWritablePageTableId, pageTable);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasksId, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VSMPrototypePhysicalPageOwnersId, physicalPageOwners);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VSMPageWorkListId, VirtualShadowMapPrototypeRuntime.PageWorkList);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgsId, VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs);
                nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute, m_VirtualShadowMapFinalizeDirtyPagesKernel,
                    VirtualShadowMapPrototypeRuntime.PageWorkDispatchArgs, VirtualShadowMapPrototypeRuntime.FinalizeWorkArgsOffset);
                nativeCmd.SetComputeIntParam(
                    m_VirtualShadowMapPageManagementCompute,
                    VirtualShadowMapPrototypeRuntime.DynamicCasterSkipModeId,
                    0);
            }

            VirtualShadowMapHZB.Commit(nativeCmd, needFinalSlice: canDrawDynamicMeshletCasters);

            // UE PropagateMappedMips: rebuild aliases after final validity is known.
            // Finalize publishes only completed work. This dispatch overwrites
            // every non-native entry (including stale aliases), reading native entries only.
            using (new ProfilingScope(nativeCmd, VSMProfiling.PropagateMappedClipmaps))
            {
                bool useUnifiedPropagate = VirtualShadowMapPrototypeRuntime.Projections.LocalCount > 0
                    && m_VSMPropagateMappedMipsKernel >= 0;
                if (useUnifiedPropagate)
                {
                    int kernel = m_VSMPropagateMappedMipsKernel;
                    int maxMip0Pages = VirtualShadowMapPrototypeRuntime.PagesPerAxis
                        * VirtualShadowMapPrototypeRuntime.PagesPerAxis;
                    nativeCmd.SetComputeIntParam(m_VirtualShadowMapPageManagementCompute,
                        VirtualShadowMapPrototypeRuntime.PropagateStartVSMId, 0);
                    nativeCmd.SetComputeIntParam(m_VirtualShadowMapPageManagementCompute,
                        VirtualShadowMapProjectionSet.CountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                    nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                        VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
                    nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                        VSMPrototypeWritablePageTableId, pageTable);
                    nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                        VirtualShadowMapProjectionSet.PageOffsetsId, VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer);
                    nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute, kernel,
                        CoreUtils.DivRoundUp(maxMip0Pages, 64),
                        Mathf.Max(VirtualShadowMapPrototypeRuntime.Projections.Count, 1), 1);
                }
                else
                {
                    int kernel = m_VSMPropagateMappedClipmapsKernel;
                    nativeCmd.SetComputeIntParam(m_VirtualShadowMapPageManagementCompute,
                        VirtualShadowMapProjectionSet.CountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                    nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                        VSMPrototypeWritablePageTableId, pageTable);
                    nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                        VirtualShadowMapProjectionSet.PageOffsetsId, VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer);
                    nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute, kernel, CoreUtils.DivRoundUp(pageTableEntryCount, 64), 1, 1);
                }
            }

            if (VirtualShadowMapPrototypeRuntime.LocalLightGrid.Active
                && VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.Active
                && (m_HasMeshletShadowCasters || m_HasLocalUnityShadowCasters))
            {
                VirtualShadowMapLocalCasterPipeline.Kernels localKernels = BuildLocalCasterKernels();
                VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.RecordLocalRasterPipeline(
                    nativeCmd,
                    m_VirtualShadowMapPageManagementCompute,
                    in localKernels,
                    VirtualShadowMapPrototypeRuntime.LocalLightGrid,
                    m_HasMeshletShadowCasters ? meshletContext.System : null,
                    m_HasMeshletShadowCasters ? meshletContext.StaticDrawSet : null,
                    m_HasMeshletShadowCasters ? meshletContext.DynamicDrawSet : null,
                    m_Materials,
                    rasterDepth,
                    m_HasMeshletShadowCasters && meshletContext.VirtualTextureReady,
                    in meshletContext.VirtualTextureBinding,
                    m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0.0f,
                    m_FrameIndex,
                    VirtualShadowMapPrototypeRuntime.Projections.Count,
                    pageTableEntryCount,
                    VirtualShadowMapPrototypeRuntime.PhysicalPagesPerRow,
                    physicalPageCapacity,
                    m_HasLocalUnityShadowCasters,
                    VirtualShadowMapPrototypeRuntime.UnityRasterDepth,
                    m_CameraCullingMask,
                    VirtualShadowMapPrototypeRuntime.UnityCasterScene,
                    m_NeedsStaticUnityRaster);
            }

            if (VirtualShadowMapPrototypeRuntime.AvailableLevelHintsEnabled && m_VSMBuildAvailableLevelHintsKernel >= 0)
            {
                using var hintScope = new ProfilingScope(nativeCmd, VSMProfiling.BuildAvailableLevelHints);
                int kernel = m_VSMBuildAvailableLevelHintsKernel;
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                    VirtualShadowMapPrototypeRuntime.PossibleMappedLevelsRWId, VirtualShadowMapPrototypeRuntime.PossibleMappedLevels);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel, VSMPrototypePageTableId, pageTable);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel, VSMPrototypePageMetadataId, pageMetadata);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, kernel,
                    VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
                nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute, kernel, CoreUtils.DivRoundUp(pageTableEntryCount, 64), 1, 1);
                m_ShadowData.virtualShadowMapLevelHintsRendered = true;
            }

            if (ProductionFeedbackEnabled)
            {
                using var feedbackScope = new ProfilingScope(nativeCmd, VSMProfiling.ProductionFeedback);
                nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute, m_VSMCompleteProductionFeedbackKernel,
                    VSMProductionFeedbackRWId, VirtualShadowMapPrototypeRuntime.ProductionFeedback);
                nativeCmd.DispatchCompute(m_VirtualShadowMapPageManagementCompute, m_VSMCompleteProductionFeedbackKernel, 1, 1, 1);
            }

            if (staticCacheHit)
            {
                VirtualShadowMapPrototypeRuntime.TryUseCachedStaticPages(
                    m_VirtualShadowMapPrototypeCacheKey);
            }
            else
            {
                VirtualShadowMapPrototypeRuntime.CommitStaticCache(
                    m_VirtualShadowMapPrototypeCacheKey);
            }
            if (meshletContext.System != null)
            {
                meshletContext.System.PrimitiveScene
                    .AcknowledgeStaticShadowInvalidations(
                        m_VirtualShadowMapPrototypeCacheKey.StaticShadowRevision);
                meshletContext.System.PrimitiveScene.AcknowledgeDynamicShadowInvalidations(m_DynamicShadowRevision);
            }
            VirtualShadowMapPrototypeRuntime.CommitDynamicCache(m_VirtualShadowMapPrototypeCacheKey,
                m_DynamicShadowRevision, m_HasUntrackedDynamicCasters);
            VirtualShadowMapPrototypeRuntime.CommitDirectionalDynamicCasterPresence(hasDirectionalDynamicCasters);
            VirtualShadowMapPrototypeRuntime.CommitDynamicUnityBounds(
                m_HasUnityShadowCasters && !m_HasUntrackedDynamicCasters, m_ShadowData.unityShadowCasterBounds);
            VirtualShadowMapPrototypeRuntime.MarkDynamicPoolRefreshed();
            VirtualShadowMapPrototypeRuntime.MarkActive();
            VirtualShadowMapPrototypeRuntime.MarkPageDebugSnapshot(m_PageDebugCameraEntityId, m_FrameIndex);
            fallbackReason = VirtualShadowMapPrototypeFallbackReason.None;
            return true;
        }

        private void BindVirtualShadowMapPageManagementBuffers(
            CommandBuffer nativeCmd,
            int kernel,
            GraphicsBuffer pageTable,
            GraphicsBuffer pageMetadata,
            GraphicsBuffer physicalPageOwners,
            GraphicsBuffer allocatorCounters)
        {
            nativeCmd.SetComputeBufferParam(
                m_VirtualShadowMapPageManagementCompute,
                kernel,
                VSMPrototypeWritablePageTableId,
                pageTable);
            nativeCmd.SetComputeBufferParam(
                m_VirtualShadowMapPageManagementCompute,
                kernel,
                VSMPrototypePageMetadataId,
                pageMetadata);
            nativeCmd.SetComputeBufferParam(
                m_VirtualShadowMapPageManagementCompute,
                kernel,
                VSMPrototypePhysicalPageOwnersId,
                physicalPageOwners);
            nativeCmd.SetComputeBufferParam(
                m_VirtualShadowMapPageManagementCompute,
                kernel,
                VSMPrototypeAllocatorCountersId,
                allocatorCounters);
            SetVirtualShadowMapPageManagementParameters(nativeCmd);
        }

        private void SetVirtualShadowMapPageManagementParameters(
            CommandBuffer nativeCmd)
        {
            nativeCmd.SetComputeIntParam(m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeVirtualResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
            nativeCmd.SetComputeIntParam(m_VirtualShadowMapPageManagementCompute,
                VSMPrototypePagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
            nativeCmd.SetComputeIntParam(m_VirtualShadowMapPageManagementCompute,
                VirtualShadowMapProjectionSet.CountId,
                VirtualShadowMapPrototypeRuntime.Projections.Count);
            nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                m_VirtualShadowMapInvalidateStaticPagesKernel,
                VirtualShadowMapProjectionSet.BufferId,
                VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            nativeCmd.SetComputeBufferParam(m_VirtualShadowMapPageManagementCompute,
                m_VSMInvalidateDynamicPagesKernel, VirtualShadowMapProjectionSet.BufferId,
                VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            nativeCmd.SetComputeIntParam(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypePageSizeId,
                VirtualShadowMapPrototypeRuntime.PageSize);
            nativeCmd.SetComputeIntParam(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypePhysicalPagesPerRowId,
                VirtualShadowMapPrototypeRuntime.PhysicalPagesPerRow);
            nativeCmd.SetComputeIntParam(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypePageTableEntryCountId,
                VirtualShadowMapPrototypeRuntime.PageTableEntryCount);
            nativeCmd.SetComputeIntParam(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypePhysicalPageCapacityId,
                VirtualShadowMapPrototypeRuntime.PhysicalPageCapacity);
            nativeCmd.SetComputeIntParam(
                m_VirtualShadowMapPageManagementCompute,
                VSMPrototypeFeedbackFrameIndexId,
                m_FrameIndex);
        }

        private void RecordPageCullHierarchy(CommandBuffer cmd)
        {
            var shader = m_VirtualShadowMapPageManagementCompute;
            var hierarchy = VirtualShadowMapPrototypeRuntime.PageCullHierarchy;
            var bounds = VirtualShadowMapPrototypeRuntime.UncachedPageRectBounds;
            using (new ProfilingScope(cmd, VSMProfiling.ClearPageHierarchy))
            {
                cmd.SetComputeBufferParam(shader, m_VSMClearPageHierarchyKernel,
                    VirtualShadowMapPrototypeRuntime.PageCullHierarchyRWId, hierarchy);
                cmd.SetComputeBufferParam(shader, m_VSMClearPageHierarchyKernel,
                    VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsRWId, bounds);
                cmd.DispatchCompute(shader, m_VSMClearPageHierarchyKernel,
                    CoreUtils.DivRoundUp(Mathf.Max(hierarchy.count, bounds.count), 64), 1, 1);
            }
            using (new ProfilingScope(cmd, VSMProfiling.BuildPageHierarchy))
            {
                int kernel = m_VSMBuildPageHierarchyKernel;
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapPrototypeRuntime.PageCullHierarchyRWId, hierarchy);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsRWId, bounds);
                cmd.SetComputeBufferParam(shader, kernel, VSMPrototypePageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetComputeBufferParam(shader, kernel, VSMPrototypePageMetadataId, VirtualShadowMapPrototypeRuntime.PageMetadata);
                cmd.SetComputeBufferParam(shader, kernel, VSMPrototypePhysicalPageOwnersId, VirtualShadowMapPrototypeRuntime.PhysicalPageOwners);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, VirtualShadowMapPrototypeRuntime.PageReceiverMasks);
                cmd.DispatchCompute(shader, kernel, CoreUtils.DivRoundUp(VirtualShadowMapPrototypeRuntime.PhysicalPageCapacity, 64), 1, 1);
            }
        }

        private VirtualShadowMapLocalCasterPipeline.Kernels BuildLocalCasterKernels()
        {
            return new VirtualShadowMapLocalCasterPipeline.Kernels
            {
                UpdatePhysicalAddressesUnified = m_VSMUpdatePhysicalAddressesUnifiedKernel,
                RemapPagesUnified = m_VSMRemapPagesUnifiedKernel,
                ResetPhysicalPageLists = m_VSMResetPhysicalPageListsKernel,
                UpdatePhysicalPagesUnified = m_VSMUpdatePhysicalPagesUnifiedKernel,
                PackAvailablePages = m_VSMPackAvailablePagesKernel,
                AppendEmptyPhysicalPages = m_VSMAppendEmptyPhysicalPagesKernel,
                AllocateNewPageMappingsUnified = m_VSMAllocateNewPageMappingsUnifiedKernel,
                UpdateLocalPagePressure = m_VSMUpdateLocalPagePressureKernel,
                AppendPhysicalPageLists = m_VSMAppendPhysicalPageListsKernel,
                ResetPageWorkLists = m_VSMResetPageWorkListsKernel,
                BuildPageWorkLists = m_VSMBuildPageWorkListsKernel,
                ClearUnifiedPageBounds = m_VSMClearUnifiedPageBoundsKernel,
                BuildUnifiedPageCullHierarchy = m_VSMBuildUnifiedPageCullHierarchyKernel,
                CompactUnifiedViews = m_VSMCompactUnifiedViewsKernel,
                CullLocalInstances = m_VSMCullLocalInstancesKernel,
                BuildLocalMeshletPages = m_VSMBuildLocalMeshletPagesKernel,
                InvalidateLocalPages = m_VSMInvalidateLocalPagesKernel,
                ClearPhysicalPages = m_VirtualShadowMapClearPhysicalPagesKernel,
                ResetMergePages = m_VSMResetMergePagesKernel,
                SelectMergePages = m_VSMSelectMergePagesKernel,
                MergeStaticPages = m_VSMMergeStaticPagesKernel,
                ReducePageOccupancy = m_VSMReducePageOccupancyKernel,
                FinalizeDirtyPages = m_VirtualShadowMapFinalizeDirtyPagesKernel,
                PropagateMappedMips = m_VSMPropagateMappedMipsKernel,
                UnityRigid = m_UnityRigidKernels,
            };
        }

        private void PrepareLocalOnlyVirtualShadowMap(
            VividCameraData cameraData,
            ContextContainer frameData,
            VirtualShadowMapVolume settings)
        {
            bool localLightsEnabled = settings == null || (settings.active && settings.virtualShadowMapLocalLights.value);
            if (!localLightsEnabled
                || frameData == null || cameraData?.camera == null
                || !VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform()
                || m_VirtualShadowMapPageManagementCompute == null
                || m_VSMPruneLightGridKernel < 0
                || m_VSMMarkLocalReceiverPagesKernel < 0
                || m_VSMClearLocalPageRequestsKernel < 0
                || !BuildLocalCasterKernels().IsValid
                || ReferenceEquals(m_DepthTexture, m_DefaultReceiverDepth)
                || ReferenceEquals(m_GBuffer1, m_DefaultReceiverNormal))
            {
                return;
            }

            int localResolution = settings != null ? settings.virtualShadowMapLocalResolution.value : 4096;
            float localLodBias = settings != null ? settings.virtualShadowMapResolutionLodBiasLocal.value : 0f;
            float distantThreshold = settings != null ? settings.virtualShadowMapDistantLightPixelThreshold.value : 128f;
            int distantRefreshBudget = settings != null ? settings.virtualShadowMapDistantLightRefreshBudget.value : 8;
            int physicalPageBudget = settings != null
                ? settings.virtualShadowMapPhysicalPageBudget.value
                : VirtualShadowMapPrototypeRuntime.DefaultPhysicalPageCount;
            float localFineQuota = settings != null ? settings.virtualShadowMapLocalFinePageQuotaRatio.value : 0.85f;
            bool pagePressure = settings == null || settings.virtualShadowMapPagePressure.value;
            bool cullBackfacing = settings == null || settings.virtualShadowMapCullBackfacingPixels.value;

            var renderingData = frameData.GetOrCreate<VividRenderingData>();
            var shadowData = frameData.GetOrCreate<VividShadowData>();
            m_FrameIndex = cameraData.frameIndex >= 0 ? cameraData.frameIndex : Time.frameCount;
            m_CullingResults = renderingData.cullingResults;
            m_RenderContext = renderingData.context;
            m_ShadowData = shadowData;
            m_PageDebugCameraEntityId = EntityId.ToULong(cameraData.camera.GetEntityId());

            if (!m_HasMeshletShadowCasters
                && VividGPUDrivenSystem.HasInstance
                && VividGPUDrivenSystem.instance.IsAvailable
                && VividGPUDrivenSystem.instance.SceneData != null
                && VividGPUDrivenSystem.instance.SceneData.InstanceCount > 0)
            {
                m_HasMeshletShadowCasters = true;
                PrepareMeshletRendering(frameData, cameraData);
            }

            if (!m_HasMeshletShadowCasters && !m_HasLocalUnityShadowCasters)
                return;

            var lightData = frameData.GetOrCreate<VividLightData>();
            var clustered = frameData.Contains<VividClusteredLightingData>()
                ? frameData.Get<VividClusteredLightingData>() : null;
            var localGrid = VirtualShadowMapPrototypeRuntime.LocalLightGrid;
            var registry = VirtualShadowMapPrototypeRuntime.Registry;
            int localFullFaceBudget = settings != null
                ? settings.virtualShadowMapLocalFullFaceBudget.value
                : VirtualShadowMapLocalLightGrid.MaxFullLocalVSMs;
            int localCount = localGrid.CollectLocalLights(
                lightData, cameraData,
                localResolution,
                localLodBias,
                distantThreshold,
                useReceiverMask: true,
                maxFullLocalFaces: localFullFaceBudget,
                adaptiveDistantThreshold: true);
            if (localCount <= 0)
                return;

            registry.PrepareFrame(
                m_PageDebugCameraEntityId,
                directionalLayout: null,
                localGrid.CollectedDescriptors,
                localCount,
                distantRefreshBudget);

            if (!localGrid.PrepareForPass(this, registry, clustered, cameraData, localLodBias))
            {
                return;
            }

            bool invalidateDeformable = settings == null || settings.virtualShadowMapCacheDeformableMeshesInvalidate.value;
            if (!VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.PrepareForPass(
                this,
                registry,
                physicalPageBudget,
                localFineQuota,
                pagePressure,
                invalidateDeformable))
            {
                localGrid.Disable();
                return;
            }

            if (!VirtualShadowMapPrototypeRuntime.EnsureLocalRasterTargets(localResolution))
            {
                localGrid.Disable();
                VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.Disable();
                return;
            }

            if (settings != null
                && VirtualShadowMapPerformanceThrottle.Prepare(settings, m_VirtualShadowMapPageManagementCompute)
                && VirtualShadowMapPerformanceThrottle.Enabled
                && VirtualShadowMapPerformanceThrottle.PrepareLocal(registry.ProjectionCount))
            {
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.LocalCurrent, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.LocalPrevious, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPerformanceThrottle.LocalClusterCounts, AccessFlags.ReadWrite);
            }

            if ((m_HasMeshletShadowCasters || m_HasLocalUnityShadowCasters) && VirtualShadowMapPrototypeRuntime.RasterDepth != null)
                PassRecorder.ImportTextureForPass(this, VirtualShadowMapPrototypeRuntime.RasterDepth, AccessFlags.ReadWrite);
            if (m_HasLocalUnityShadowCasters && VirtualShadowMapPrototypeRuntime.UnityRasterDepth != null)
            {
                PassRecorder.ImportTextureForPass(this, VirtualShadowMapPrototypeRuntime.UnityRasterDepth, AccessFlags.ReadWrite);
                VirtualShadowMapPrototypeRuntime.UnityRigidIndirectRenderer.PrepareForPass(this, VirtualShadowMapPrototypeRuntime.UnityCasterScene);
            }

            m_ReceiverViewProjection = cameraData.GetGPUViewProjectionMatrix(renderIntoTexture: true);
            m_ReceiverWidth = cameraData.actualWidth;
            m_ReceiverHeight = cameraData.actualHeight;
            m_CullBackfacingPixels = cullBackfacing;
            m_PagePressureEnabled = pagePressure;
            var unityScene = VirtualShadowMapPrototypeRuntime.UnityCasterScene;
            bool forceLocalStaticDirty = registry.RequiresRemap
                || registry.DistantRefreshedThisFrame > 0
                || unityScene.StaticInvalidationCount > 0;
            m_NeedsStaticUnityRaster = unityScene.EvaluateStaticRasterNeeded(
                m_PageDebugCameraEntityId,
                cameraData.camera.transform.position,
                cameraData.camera.transform.rotation,
                cameraData.camera.fieldOfView,
                forceLocalStaticDirty);
            m_HasSubstrateClosureBuffer = VividSubstrateMaterialFrameData.ImportClosureBufferOrDummyForPass(
                this,
                frameData,
                m_ReceiverWidth,
                m_ReceiverHeight,
                out m_SubstrateClosureBufferHandle);
            m_LocalOnlyVSMActive = true;
        }

        private void RecordLocalOnlyVirtualShadowMap(CommandBuffer nativeCmd)
        {
            if (!m_LocalOnlyVSMActive
                || !VirtualShadowMapPrototypeRuntime.LocalLightGrid.Active
                || !VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.Active
                || !m_DepthTexture.innerHandle.IsValid()
                || !m_GBuffer1.innerHandle.IsValid()
                || m_ReceiverWidth <= 0
                || m_ReceiverHeight <= 0)
            {
                return;
            }

            nativeCmd.SetGlobalInt(VSMUnityRasterEnabledId, 0);
            nativeCmd.SetGlobalDepthBias(0.0f, 0.0f);

            MeshletShadowRecordContext meshletContext = default;
            bool meshletsReady = m_HasMeshletShadowCasters
                && m_MeshletRenderingActive
                && TryPrepareMeshletShadowDraws(nativeCmd, out meshletContext)
                && meshletContext.System != null;

            if (!meshletsReady && !m_HasLocalUnityShadowCasters)
            {
                VirtualShadowMapPerformanceThrottle.CompleteLocalFrame(false);
                return;
            }

            VirtualShadowMapPrototypeRuntime.LocalLightGrid.RecordPruneAndMark(
                nativeCmd,
                m_VirtualShadowMapPageManagementCompute,
                m_VSMClearLocalPageRequestsKernel,
                m_VSMMarkCoarsePagesUnifiedKernel,
                m_VSMPruneLightGridKernel,
                m_VSMMarkLocalReceiverPagesKernel,
                m_ReceiverWidth,
                m_ReceiverHeight,
                m_ReceiverViewProjection.inverse,
                m_CullBackfacingPixels,
                m_DepthTexture.innerHandle,
                m_GBuffer1.innerHandle,
                directionalProjectionCount: 0,
                directionalPageTableEntryCount: 0,
                VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.PagePressure,
                m_PagePressureEnabled,
                m_FrameIndex,
                m_SubstrateClosureBufferHandle,
                m_HasSubstrateClosureBuffer);

            VirtualShadowMapLocalCasterPipeline.Kernels localKernels = BuildLocalCasterKernels();
            VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.RecordLocalRasterPipeline(
                nativeCmd,
                m_VirtualShadowMapPageManagementCompute,
                in localKernels,
                VirtualShadowMapPrototypeRuntime.LocalLightGrid,
                meshletsReady ? meshletContext.System : null,
                meshletsReady ? meshletContext.StaticDrawSet : null,
                meshletsReady ? meshletContext.DynamicDrawSet : null,
                m_Materials,
                VirtualShadowMapPrototypeRuntime.RasterDepth,
                meshletsReady && meshletContext.VirtualTextureReady,
                in meshletContext.VirtualTextureBinding,
                m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0.0f,
                m_FrameIndex,
                directionalProjectionCount: 0,
                directionalPageTableEntryCount: 0,
                directionalPhysicalPagesPerRow: 0,
                directionalPhysicalPageCapacity: 0,
                m_HasLocalUnityShadowCasters,
                VirtualShadowMapPrototypeRuntime.UnityRasterDepth,
                m_CameraCullingMask,
                VirtualShadowMapPrototypeRuntime.UnityCasterScene,
                m_NeedsStaticUnityRaster);

            VirtualShadowMapPerformanceThrottle.CompleteLocalFrame(true);
        }

        private bool CanManageVirtualShadowMapPages()
        {
            return m_VirtualShadowMapPageManagementCompute != null
                && m_VSMMarkCoarsePagesKernel >= 0
                && m_VSMClearPageHierarchyKernel >= 0
                && m_VSMBuildPageHierarchyKernel >= 0
                && m_VSMMarkDynamicPagesDirtyKernel >= 0
                && m_VSMInvalidateDynamicPagesKernel >= 0
                && m_VirtualShadowMapAllocatePagesKernel >= 0
                && m_VirtualShadowMapMarkAllAllocatedPagesDirtyKernel >= 0
                && m_VirtualShadowMapInvalidateStaticPagesKernel >= 0
                && m_VirtualShadowMapClearPhysicalPagesKernel >= 0
                && m_VirtualShadowMapFinalizeDirtyPagesKernel >= 0
                && m_VSMPropagateMappedClipmapsKernel >= 0
                && m_VSMUpdatePhysicalPagesKernel >= 0
                && m_VSMResetPhysicalPageListsKernel >= 0
                && m_VSMPackAvailablePagesKernel >= 0
                && m_VSMAppendEmptyPhysicalPagesKernel >= 0
                && m_VSMAppendPhysicalPageListsKernel >= 0
                && m_VSMResetPageWorkListsKernel >= 0
                && m_VSMResetMergePagesKernel >= 0
                && m_VSMSelectMergePagesKernel >= 0
                && m_VSMMergeStaticPagesKernel >= 0
                && m_VSMReducePageOccupancyKernel >= 0
                && m_VSMBuildPageWorkListsKernel >= 0
                && (!m_HasMeshletShadowCasters
                    || (m_VirtualShadowMapPrepareMeshletPageRequestsKernel >= 0
                        && m_VirtualShadowMapCullMeshletsToPagesKernel >= 0));
        }

        private static int FindKernelOrInvalid(
            ComputeShader shader,
            string kernelName)
        {
            return shader != null && shader.HasKernel(kernelName)
                ? shader.FindKernel(kernelName)
                : -1;
        }

        public override void Dispose()
        {
            base.Dispose();
            m_PageTable.ClearImportedBuffer();
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;
            m_ActiveCamera = null;
            m_VirtualShadowMapPrototypeActive = false;
            VirtualShadowMapPrototypeRuntime.ReleaseResources();
        }
    }
}
