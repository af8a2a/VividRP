using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.VirtualTexture;
using VividRP.Runtime.MeshShader;
using VividRP.Runtime.PrimitiveScene;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum VisibilityBufferRasterizationPath
    {
        DrawProceduralIndirect = 0,
        ExperimentalMeshShader = 1,
    }

    [FrameResourceSlot(FrameResourceSlots.DebugViewOutputName, AccessFlags.Write, Optional = true)]
    public class VisibilityBufferPass : UnsafePass
    {
        internal const string VisibilityBufferShaderName = "Hidden/VividRP/GPUDriven/VisibilityBufferPass";

        private const int IndirectDrawArgsByteStride = sizeof(uint) * 4;
        private const string MeshShaderProgramResourcePath =
            "VividMeshShader/VisibilityBufferMeshShader";
        private const int SpdTileSize = 64;
        private const int SpdMipTextureCount = VividGPUDrivenOcclusionHistorySystem.MaxMipCount;
        private const int SpdAtomicCounterCount = 6;

        private static readonly int s_CullId = Shader.PropertyToID("_Cull");
        private static readonly int s_TargetSlabProgramId = Shader.PropertyToID("_TargetSlabProgramID");
        private static readonly int s_SlabShellParamsId = Shader.PropertyToID("_VividSlabShellParams");
        private static readonly int s_UnityIndirectDrawArgsId = Shader.PropertyToID("unity_IndirectDrawArgs");
        private static readonly int s_UnityBaseCommandIdId = Shader.PropertyToID("unity_BaseCommandID");
        private static readonly int s_VisibleMeshletRenderRequestsId = Shader.PropertyToID("_VisibleMeshletRenderRequests");
        private static readonly int s_SpdMipsId = Shader.PropertyToID("mips");
        private static readonly int s_SpdNumWorkGroupsId = Shader.PropertyToID("numWorkGroups");
        private static readonly int s_SpdWorkGroupOffsetId = Shader.PropertyToID("workGroupOffset");
        private static readonly int s_SpdGlobalAtomicId = Shader.PropertyToID("spdGlobalAtomic");
        private static readonly int[] s_SpdMipTextureIds =
        {
            Shader.PropertyToID("rw_spd_mip0"),
            Shader.PropertyToID("rw_spd_mip1"),
            Shader.PropertyToID("rw_spd_mip2"),
            Shader.PropertyToID("rw_spd_mip3"),
            Shader.PropertyToID("rw_spd_mip4"),
            Shader.PropertyToID("rw_spd_mip5"),
            Shader.PropertyToID("rw_spd_mip6"),
            Shader.PropertyToID("rw_spd_mip7"),
            Shader.PropertyToID("rw_spd_mip8"),
            Shader.PropertyToID("rw_spd_mip9"),
            Shader.PropertyToID("rw_spd_mip10"),
            Shader.PropertyToID("rw_spd_mip11"),
            Shader.PropertyToID("rw_spd_mip12"),
        };
        private static readonly SpdGlobalAtomicBufferData[] s_ZeroSpdAtomicCounterData = { default };
        private static readonly string s_AlphaTestKeyword = "_ALPHATEST_ON";
        private static readonly ProfilingSampler s_HardwareRasterProfilingSampler = new("VisibilityBuffer.HardwareRaster");
        private static readonly ProfilingSampler s_ProgrammableSlabRasterProfilingSampler = new("VisibilityBuffer.ProgrammableSlabRaster");
        private static readonly ProfilingSampler s_SwRasterProfilingSampler = new("VisibilityBuffer.SoftwareRaster");
        private static readonly ProfilingSampler s_SwRasterPrepareDepthSampler = new("SoftwareRaster.PrepareDepth");
        private static readonly ProfilingSampler s_SwRasterOpaque64Sampler = new("SoftwareRaster.RasterOpaqueAtomic64");
        private static readonly ProfilingSampler s_SwRasterMasked64Sampler = new("SoftwareRaster.RasterMaskedAtomic64");
        private static readonly ProfilingSampler s_SwRasterDepthSampler = new("SoftwareRaster.RasterDepth");
        private static readonly ProfilingSampler s_SwRasterMaskedDepthSampler = new("SoftwareRaster.RasterMaskedDepth");
        private static readonly ProfilingSampler s_SwRasterVisSampler = new("SoftwareRaster.RasterVisibility");
        private static readonly ProfilingSampler s_SwRasterMaskedVisSampler = new("SoftwareRaster.RasterMaskedVisibility");
        private static readonly ProfilingSampler s_SwRasterMergeSampler = new("SoftwareRaster.MergeToVisibilityBuffer");
        private static readonly ProfilingSampler s_SwRasterMerge64Sampler = new("SoftwareRaster.Merge64ToVisibilityBuffer");
        private static readonly ProfilingSampler s_NaniteTessellationProfilingSampler = new("VisibilityBuffer.NaniteTessellation");
        private static readonly ProfilingSampler s_NaniteTessResetQueuesSampler = new("NaniteTessellation.ResetQueues");
        private static readonly ProfilingSampler s_NaniteTessSeedPatchesSampler = new("NaniteTessellation.SeedClusterPatches");
        private static readonly ProfilingSampler s_NaniteTessInitSplitArgsSampler = new("NaniteTessellation.InitPatchSplitArgs");
        private static readonly ProfilingSampler s_NaniteTessPatchSplitSampler = new("NaniteTessellation.PatchSplit");
        private static readonly ProfilingSampler s_NaniteTessInitVisArgsSampler = new("NaniteTessellation.InitVisiblePatchesArgs");
        private static readonly ProfilingSampler s_NaniteTessPrepareSwDepthSampler = new("NaniteTessellation.PrepareSwDepth");
        private static readonly ProfilingSampler s_NaniteTessRasterSampler = new("NaniteTessellation.RasterAtomic64");
        private static readonly ProfilingSampler s_NaniteTessMergeSampler = new("NaniteTessellation.MergeToVisibilityBuffer");
        private static readonly ProfilingSampler s_BuildOccluderPyramidSampler = new("VisibilityBuffer.BuildOccluderDepthPyramid");
        private static readonly ProfilingSampler s_CopyOccluderDepthSampler = new("OccluderDepthPyramid.CopyDepthMip0");
        private static readonly ProfilingSampler s_SpdDownsampleOccluderSampler = new("OccluderDepthPyramid.SpdDownsample");
        private static readonly ProfilingSampler s_OcclusionRecoverySampler = new("VisibilityBuffer.OcclusionRecovery");

        [StructLayout(LayoutKind.Sequential)]
        private struct SpdGlobalAtomicBufferData
        {
            public uint Counter0;
            public uint Counter1;
            public uint Counter2;
            public uint Counter3;
            public uint Counter4;
            public uint Counter5;
        }

        private GraphicsBuffer m_VisibleMeshletRenderRequests;
        private GraphicsBuffer m_VisibleMeshletIndirectArgs;

        [RenderGraphResource(
            Name = "VisibilityBuffer",
            Access = AccessFlags.ReadWrite,
            AttachmentIndex = 0,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_VisibilityBuffer;

        [RenderGraphResource(
            Name = "VisibilityBufferAttributes0",
            Access = AccessFlags.ReadWrite,
            AttachmentIndex = 1,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_Attributes0;

        [RenderGraphResource(
            Name = "VisibilityBufferAttributes1",
            Access = AccessFlags.ReadWrite,
            AttachmentIndex = 2,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_Attributes1;

        [RenderGraphResource(
            Name = "VisibilityBufferBarycentrics",
            Access = AccessFlags.ReadWrite,
            AttachmentIndex = 3,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_Barycentrics;

        [RenderGraphResource(
            Name = "Depth",
            Access = AccessFlags.ReadWrite,
            IsDepthAttachment = true)]
        private RenderGraphTexture m_Depth;

        private readonly RenderGraphTexture m_DefaultVisibilityBuffer;
        private readonly RenderGraphTexture m_DefaultAttributes0;
        private readonly RenderGraphTexture m_DefaultAttributes1;
        private readonly RenderGraphTexture m_DefaultBarycentrics;
        private readonly RenderGraphTexture m_DefaultDepth;
        private sealed class ProgrammableSlabMaterialCache
        {
            public readonly Material[] CullMaterials = new Material[3];
            public int VisibilityRasterPassIndex = -1;
            public bool PassLookupAttempted;
            public ComputeShader TessRasterComputeShader;
            public int TessRasterKernel = -1;
            public bool SupportsTessRaster;
            public LocalKeyword TessRasterVtKeyword;
            public LocalKeywordSpace TessRasterVtKeywordSpace;
            public LocalKeyword TessRasterDebugMicroTriKeyword;
            public LocalKeywordSpace TessRasterDebugMicroTriKeywordSpace;
        }

        private readonly Material[] m_Materials = new Material[(int)VividRendererListID.Count];
        private readonly Dictionary<VividSlabProgramDescriptor, ProgrammableSlabMaterialCache> m_ProgrammableSlabMaterials = new();
        private readonly VividMeshShaderObject[] m_MeshShaderObjects = new VividMeshShaderObject[3];
        private readonly VividMeshShaderDispatch[] m_MeshShaderDispatchBatch =
            new VividMeshShaderDispatch[(int)VividRendererListID.Count];
        private readonly MaterialPropertyBlock m_DrawProperties = new MaterialPropertyBlock();
        private readonly GPUDrivenDebugViewPass m_GPUDrivenDebugView = new();
        private readonly float[] m_VirtualTextureSpaceParams = new float[VirtualTextureSpaceShaderParams.IntCount];
        private readonly float[] m_VirtualTextureMipOffsets = new float[VirtualTextureFeedbackProcessor.MaxMipCount];
        private readonly Vector4[] m_VirtualTextureLayerFallbacks = new Vector4[VTStackDesc.MaxLayerCount];
        private readonly Plane[] m_TessFrustumPlanesTemp = new Plane[6];
        private readonly Vector4[] m_TessFrustumPlaneVectors = new Vector4[6];
        private VividVirtualTextureFrameData m_VirtualTextureFrameData;
        private VividPrimitiveDrawSet m_PrimitiveDrawSet;
        private ComputeShader m_MeshletCullingCompute;
        private ComputeShader m_OccluderDepthPyramidCompute;
        private ComputeShader m_SoftwareRasterizerCompute;
        private ComputeShader m_SoftwareRasterizer64Compute;
        private ComputeShader m_NanitePatchSplitCompute;
        private ComputeShader m_TerrainNaniteTessRasterCompute;
        private int m_TerrainNaniteTessRasterKernel = -1;
        private bool m_SupportsTerrainNaniteTessRaster;
        private LocalKeyword m_TerrainTessRasterVtKeyword;
        private LocalKeywordSpace m_TerrainTessRasterVtKeywordSpace;
        private LocalKeyword m_TerrainTessRasterDebugMicroTriKeyword;
        private LocalKeywordSpace m_TerrainTessRasterDebugMicroTriKeywordSpace;
        private CameraHistoryTexture m_OccluderDepthPyramidHistory;
        private RTHandle m_CurrentOccluderDepthPyramid;
        private Camera m_Camera;
        private Matrix4x4 m_CurrentViewProjectionMatrix = Matrix4x4.identity;
        private Matrix4x4 m_VisibilityViewProjectionMatrix = Matrix4x4.identity;
        private GraphicsBuffer m_OccludedMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_OccludedMeshletRenderRequestCounterBuffer;
        private GraphicsBuffer m_OccludedMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_RecoveredMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_RecoveredRendererListMeshletCountsBuffer;
        private GraphicsBuffer m_RecoveredMeshletIndirectDrawArgsBuffer;
        private GraphicsBuffer m_OccludedInstanceTasksBuffer;
        private GraphicsBuffer m_OccludedInstanceArgsBuffer;
        private GraphicsBuffer m_OccludedHierarchyNodeTasksBuffer;
        private GraphicsBuffer m_OccludedHierarchyNodeArgsBuffer;
        private GraphicsBuffer m_SwVisibleMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwVisibleMeshletCounterBuffer;
        private GraphicsBuffer m_SwVisibleMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwMaskedVisibleMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwMaskedVisibleMeshletCounterBuffer;
        private GraphicsBuffer m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwRecoveredMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwRecoveredMeshletCounterBuffer;
        private GraphicsBuffer m_SwRecoveredMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwMaskedRecoveredMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwMaskedRecoveredMeshletCounterBuffer;
        private GraphicsBuffer m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwDepthBuffer;
        private GraphicsBuffer m_SwVisPackedBuffer;
        private GraphicsBuffer m_SwVisDepth64Buffer;
        private GraphicsBuffer m_TessSwVisDepth64Buffer;
        private GraphicsBuffer m_TessDebugMicroTri64Buffer;
        private bool m_TessDebugMicroTriActive;
        private GraphicsBuffer m_SpdGlobalAtomicBuffer;
        private int m_CopyOccluderDepthKernel = -1;
        private int m_DownsampleOccluderDepthKernel = -1;
        private int m_PrepareSwRasterKernel = -1;
        private int m_PrepareSwRaster64Kernel = -1;
        private int m_ClearTessDebug64Kernel = -1;
        private int m_SwRasterDepthKernel = -1;
        private int m_SwRasterVisKernel = -1;
        private int m_SwRasterMaskedDepthKernel = -1;
        private int m_SwRasterMaskedVisKernel = -1;
        private int m_SwRasterOpaque64Kernel = -1;
        private int m_SwRasterMasked64Kernel = -1;
        private bool m_SupportsSwRaster64;
        private bool m_SupportsSwRasterMasked64;
        private LocalKeyword m_SwRasterVtKeyword;
        private LocalKeywordSpace m_SwRasterVtKeywordSpace;
        private LocalKeyword m_SwRaster64VtKeyword;
        private LocalKeywordSpace m_SwRaster64VtKeywordSpace;
        private int m_ResetTessellationQueuesKernel = -1;
        private int m_PrepareTessSeedArgsKernel = -1;
        private int m_SeedClusterPatchesKernel = -1;
        private int m_InitPatchSplitArgsKernel = -1;
        private int m_PatchSplitKernel = -1;
        private int m_InitVisiblePatchesArgsKernel = -1;
        private int m_VisibilityWidth;
        private int m_VisibilityHeight;
        private int m_OccluderWidth;
        private int m_OccluderHeight;
        private int m_OccluderTextureWidth;
        private int m_OccluderTextureHeight;
        private int m_OccluderMipCount;
        private int m_SwRasterWidth;
        private int m_SwRasterHeight;
        private float m_SwRasterMaxClusterPixels;
        private float m_ProjectionFlipSign = 1.0f;
        private Matrix4x4 m_TessViewMatrix = Matrix4x4.identity;
        private int m_TessViewportWidth;
        private int m_TessViewportHeight;
        private float m_TessLODScale;
        private float m_TessNearPlane = 0.1f;
        private bool m_TessIsOrtho;
        private bool m_NaniteTessellationEnabled;
        private float m_TessellationPixelsPerEdge = VividGPUDrivenDefaults.TessellationPixelsPerEdge;
        private int m_MaxPatchSplitLevels = VividGPUDrivenDefaults.MaxPatchSplitLevels;
        private bool m_OcclusionCullingEnabled;
        private bool m_OcclusionHistoryValid;
        private bool m_OcclusionObservationMode;
        private bool m_SoftwareRasterEnabled;
        private bool m_UseSwRaster64;
        internal bool Force32BitSoftwareRasterForTesting;
        private bool m_MeshShaderInitializationAttempted;
        private bool m_MeshShaderFailureLogged;
        private int m_FrameIndex;

        [SerializeField, Tooltip("Experimental D3D12 mesh-shader path. Supports two-pass HZB occlusion culling; alpha-tested buckets continue to use DrawProceduralIndirect.")]
        private VisibilityBufferRasterizationPath m_RasterizationPath =
            VisibilityBufferRasterizationPath.DrawProceduralIndirect;

        public VisibilityBufferRasterizationPath RasterizationPath
        {
            get => m_RasterizationPath;
            set
            {
                if (m_RasterizationPath == value)
                    return;

                m_RasterizationPath = value;
                DisposeMeshShaderObjects();
            }
        }

        public VisibilityBufferPass()
        {
            profilingSampler = new ProfilingSampler(nameof(VisibilityBufferPass));

            m_VisibilityBuffer = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateColorTarget(1, 1, GraphicsFormat.R32G32_UInt)
            };
            m_VisibilityBuffer.desc.Name = "VisibilityBuffer";
            m_VisibilityBuffer.desc.FilterMode = FilterMode.Point;
            m_VisibilityBuffer.desc.WrapMode = TextureWrapMode.Clamp;
            m_VisibilityBuffer.desc.ClearBuffer = true;
            m_VisibilityBuffer.desc.ClearColor = Color.clear;
            m_VisibilityBuffer.desc.UseMipMap = false;
            m_VisibilityBuffer.desc.AutoGenerateMips = false;
            m_VisibilityBuffer.desc.MipCount = 1;

            m_Attributes0 = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateColorTarget(
                    1,
                    1,
                    GraphicsFormat.R32G32B32A32_SFloat)
            };
            m_Attributes0.desc.Name = "VisibilityBufferAttributes0";
            m_Attributes0.desc.FilterMode = FilterMode.Point;
            m_Attributes0.desc.WrapMode = TextureWrapMode.Clamp;
            m_Attributes0.desc.ClearBuffer = false;
            m_Attributes0.desc.ClearColor = Color.clear;
            m_Attributes0.desc.UseMipMap = false;
            m_Attributes0.desc.AutoGenerateMips = false;
            m_Attributes0.desc.MipCount = 1;

            m_Attributes1 = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateColorTarget(
                    1,
                    1,
                    GraphicsFormat.R16G16B16A16_SFloat)
            };
            m_Attributes1.desc.Name = "VisibilityBufferAttributes1";
            m_Attributes1.desc.FilterMode = FilterMode.Point;
            m_Attributes1.desc.WrapMode = TextureWrapMode.Clamp;
            m_Attributes1.desc.ClearBuffer = false;
            m_Attributes1.desc.ClearColor = Color.clear;
            m_Attributes1.desc.UseMipMap = false;
            m_Attributes1.desc.AutoGenerateMips = false;
            m_Attributes1.desc.MipCount = 1;

            m_Barycentrics = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateColorTarget(
                    1,
                    1,
                    GraphicsFormat.R16G16_SFloat)
            };
            m_Barycentrics.desc.Name = "VisibilityBufferBarycentrics";
            m_Barycentrics.desc.FilterMode = FilterMode.Point;
            m_Barycentrics.desc.WrapMode = TextureWrapMode.Clamp;
            m_Barycentrics.desc.ClearBuffer = false;
            m_Barycentrics.desc.ClearColor = Color.clear;
            m_Barycentrics.desc.UseMipMap = false;
            m_Barycentrics.desc.AutoGenerateMips = false;
            m_Barycentrics.desc.MipCount = 1;

            m_Depth = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateDepthTarget(1, 1, DepthBits.Depth32)
            };
            m_Depth.desc.Name = "Depth";
            m_Depth.desc.ClearBuffer = false;
            m_DefaultVisibilityBuffer = m_VisibilityBuffer;
            m_DefaultAttributes0 = m_Attributes0;
            m_DefaultAttributes1 = m_Attributes1;
            m_DefaultBarycentrics = m_Barycentrics;
            m_DefaultDepth = m_Depth;
        }

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_MeshletCullingCompute = resources?.GPUMeshletCullingCompute;
            m_OccluderDepthPyramidCompute = resources?.OccluderDepthPyramidCompute;
            m_SoftwareRasterizerCompute = resources?.GPUSoftwareRasterizerCompute;
            m_SoftwareRasterizer64Compute = resources?.GPUSoftwareRasterizer64Compute;
            m_NanitePatchSplitCompute = resources?.NanitePatchSplitCompute;
            m_TerrainNaniteTessRasterCompute = resources?.TerrainNaniteTessRasterCompute;
            m_TerrainNaniteTessRasterKernel = FindOptionalKernel(
                m_TerrainNaniteTessRasterCompute,
                VividSlabProgramDescriptor.DefaultTessRasterKernelName);
            m_SupportsTerrainNaniteTessRaster = m_TerrainNaniteTessRasterKernel >= 0
                && m_TerrainNaniteTessRasterCompute != null
                && m_TerrainNaniteTessRasterCompute.IsSupported(m_TerrainNaniteTessRasterKernel);
            m_TerrainTessRasterVtKeyword = default;
            m_TerrainTessRasterVtKeywordSpace = default;
            m_TerrainTessRasterDebugMicroTriKeyword = default;
            m_TerrainTessRasterDebugMicroTriKeywordSpace = default;

            m_CopyOccluderDepthKernel = FindOptionalKernel(m_OccluderDepthPyramidCompute, "CSCopyOccluderDepth");
            m_DownsampleOccluderDepthKernel = FindOptionalKernel(m_OccluderDepthPyramidCompute, "CSDownsampleOccluderDepth");
            if (m_OccluderDepthPyramidCompute != null
                && (m_CopyOccluderDepthKernel < 0 || m_DownsampleOccluderDepthKernel < 0))
            {
                Debug.LogWarning(
                    $"[VividRP] {nameof(VisibilityBufferPass)} could not find OccluderDepthPyramid kernels. Occlusion culling will be disabled.");
            }

            m_PrepareSwRasterKernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSPrepareSwRaster");
            m_PrepareSwRaster64Kernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSPrepareSwRaster64");
            m_ClearTessDebug64Kernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSClearTessDebug64");
            m_SwRasterDepthKernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSSoftwareRasterDepth");
            m_SwRasterVisKernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSSoftwareRasterVis");
            m_SwRasterMaskedDepthKernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSSoftwareRasterMaskedDepth");
            m_SwRasterMaskedVisKernel = FindOptionalKernel(m_SoftwareRasterizerCompute, "CSSoftwareRasterMaskedVis");
            m_SwRasterOpaque64Kernel = FindOptionalKernel(m_SoftwareRasterizer64Compute, "CSSoftwareRasterOpaque64");
            m_SwRasterMasked64Kernel = FindOptionalKernel(m_SoftwareRasterizer64Compute, "CSSoftwareRasterMasked64");
            m_SupportsSwRaster64 = m_PrepareSwRaster64Kernel >= 0
                && m_SoftwareRasterizer64Compute != null
                && m_SwRasterOpaque64Kernel >= 0
                && m_SoftwareRasterizer64Compute.IsSupported(m_SwRasterOpaque64Kernel);
            m_SupportsSwRasterMasked64 = m_SupportsSwRaster64
                && m_SwRasterMasked64Kernel >= 0
                && m_SoftwareRasterizer64Compute.IsSupported(m_SwRasterMasked64Kernel);
            m_SwRasterVtKeyword = default;
            m_SwRasterVtKeywordSpace = default;
            m_SwRaster64VtKeyword = default;
            m_SwRaster64VtKeywordSpace = default;

            m_ResetTessellationQueuesKernel = FindOptionalKernel(m_NanitePatchSplitCompute, "CSResetTessellationQueues");
            m_PrepareTessSeedArgsKernel = FindOptionalKernel(m_NanitePatchSplitCompute, "CSPrepareTessSeedArgs");
            m_SeedClusterPatchesKernel = FindOptionalKernel(m_NanitePatchSplitCompute, "CSSeedClusterPatches");
            m_InitPatchSplitArgsKernel = FindOptionalKernel(m_NanitePatchSplitCompute, "CSInitPatchSplitArgs");
            m_PatchSplitKernel = FindOptionalKernel(m_NanitePatchSplitCompute, "CSPatchSplit");
            m_InitVisiblePatchesArgsKernel = FindOptionalKernel(m_NanitePatchSplitCompute, "CSInitVisiblePatchesArgs");

            Shader shader = Shader.Find(VisibilityBufferShaderName);
            if (shader == null)
            {
                Debug.LogWarning($"[VividRP] Could not find shader '{VisibilityBufferShaderName}' for {nameof(VisibilityBufferPass)}.");
                return;
            }

            for (int rendererListIndex = 0; rendererListIndex < m_Materials.Length; rendererListIndex++)
            {
                Material material = CoreUtils.CreateEngineMaterial(shader);
                material.name = $"{nameof(VisibilityBufferPass)}_{(VividRendererListID)rendererListIndex}";
                ConfigureMaterial(material, (VividRendererListID)rendererListIndex);
                m_Materials[rendererListIndex] = material;
            }

            m_GPUDrivenDebugView.Create();
        }

        public override void Prepare(ContextContainer frameData)
        {
            ResetOcclusionFrameState();
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            m_Camera = cameraData.camera;
            m_CurrentViewProjectionMatrix = cameraData.mainViewConstants.viewProjMatrix;
            m_VisibilityViewProjectionMatrix = m_CurrentViewProjectionMatrix;
            m_ProjectionFlipSign = cameraData.mainViewConstants.projectionFlipSign;
            m_VirtualTextureFrameData = frameData.GetOrCreate<VividVirtualTextureFrameData>();
            m_FrameIndex = cameraData.frameIndex >= 0 ? cameraData.frameIndex : Time.frameCount;
            int width = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
            int height = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;

            if (width <= 0)
                width = Mathf.Max(1, Screen.width);

            if (height <= 0)
                height = Mathf.Max(1, Screen.height);

            ResizePassOwnedTexture(m_VisibilityBuffer, m_DefaultVisibilityBuffer, width, height);
            // Preserve the legacy RenderGraph ports for serialized .vrdg compatibility while
            // importing persistent 1x1 dummy targets so unused auxiliary ports avoid pool
            // allocations and per-frame GraphicsHelper.Clear calls.
            ResizePassOwnedTexture(m_Attributes0, m_DefaultAttributes0, 1, 1);
            ResizePassOwnedTexture(m_Attributes1, m_DefaultAttributes1, 1, 1);
            ResizePassOwnedTexture(m_Barycentrics, m_DefaultBarycentrics, 1, 1);
            if (ReferenceEquals(m_Attributes0, m_DefaultAttributes0))
                PassRecorder.ImportTexture(m_Attributes0, RenderGraphDummyTextures.GetBlack2DUav(0));
            if (ReferenceEquals(m_Attributes1, m_DefaultAttributes1))
                PassRecorder.ImportTexture(m_Attributes1, RenderGraphDummyTextures.GetBlack2DUav(1));
            if (ReferenceEquals(m_Barycentrics, m_DefaultBarycentrics))
                PassRecorder.ImportTexture(m_Barycentrics, RenderGraphDummyTextures.GetBlack2DUav(2));
            ResizePassOwnedTexture(m_Depth, m_DefaultDepth, width, height);

            var receiver = frameData.GetOrCreate<VividSdfReceiverFrameData>();
            receiver.Visibility = m_VisibilityBuffer;
            receiver.Depth = m_Depth;
            receiver.GBuffer0 = receiver.GBuffer1 = null;

            var gpuDrivenFrameData = frameData.GetOrCreate<VividGPUDrivenFrameData>();
            m_PrimitiveDrawSet = gpuDrivenFrameData.primitiveDrawSet;
            GraphicsBuffer visibleMeshletRenderRequestsBuffer = gpuDrivenFrameData.visibleMeshletRenderRequestsBuffer;
            GraphicsBuffer visibleMeshletIndirectDrawArgsBuffer = gpuDrivenFrameData.visibleMeshletIndirectDrawArgsBuffer;

            if ((visibleMeshletRenderRequestsBuffer == null || visibleMeshletIndirectDrawArgsBuffer == null) &&
                VividGPUDrivenSystem.TryGetCurrentVisibleMeshletBuffers(
                    out GraphicsBuffer fallbackVisibleMeshletRenderRequestsBuffer,
                    out GraphicsBuffer fallbackVisibleMeshletIndirectDrawArgsBuffer))
            {
                visibleMeshletRenderRequestsBuffer ??= fallbackVisibleMeshletRenderRequestsBuffer;
                visibleMeshletIndirectDrawArgsBuffer ??= fallbackVisibleMeshletIndirectDrawArgsBuffer;
            }

            VividGPUDrivenSystem system = VividGPUDrivenSystem.HasInstance
                ? VividGPUDrivenSystem.instance
                : null;
            bool hasGPUDrivenWork = HasGPUDrivenWork(
                system,
                visibleMeshletRenderRequestsBuffer,
                visibleMeshletIndirectDrawArgsBuffer);

            if (hasGPUDrivenWork)
            {
                if (system != null && system.UsesVirtualTexture)
                {
                    VirtualTextureSystem.RegisterPageTableReadDependencies(this, m_VirtualTextureFrameData);
                }

                m_VisibleMeshletRenderRequests = visibleMeshletRenderRequestsBuffer;
                m_VisibleMeshletIndirectArgs = visibleMeshletIndirectDrawArgsBuffer;

                if (m_RasterizationPath == VisibilityBufferRasterizationPath.ExperimentalMeshShader
                    && system != null)
                {
                    ImportMeshShaderSceneBuffers(system);
                }

                PrepareOcclusionResources(gpuDrivenFrameData, width, height);
                PrepareSoftwareRasterResources(gpuDrivenFrameData, width, height);
                PrepareNaniteTessellationResources(cameraData, gpuDrivenFrameData, width, height);
            }
            else
            {
                m_VisibleMeshletRenderRequests = null;
                m_VisibleMeshletIndirectArgs = null;
            }

            m_VisibilityWidth = width;
            m_VisibilityHeight = height;
            GPUDrivenDebugViewPass.ReportFrameCapabilities(
                m_OcclusionCullingEnabled,
                m_OccluderMipCount,
                m_SoftwareRasterEnabled,
                m_NaniteTessellationEnabled,
                m_RasterizationPath == VisibilityBufferRasterizationPath.ExperimentalMeshShader
                    && HasMeshShaderCompatibleTargets()
                    && AreMeshShaderObjectsValid());
            m_GPUDrivenDebugView.Prepare(
                this,
                frameData,
                cameraData,
                width,
                height,
                VividRenderingDebugDisplaySettings.Data.EffectiveGPUDrivenDebugMode);
            SyncTessDebugMicroTriBuffer(width, height);
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_VisibilityBuffer?.IsValid() != true
                || m_Depth?.IsValid() != true)
                return;

            GraphicsBuffer visibleMeshletRenderRequestsBuffer = m_VisibleMeshletRenderRequests;
            GraphicsBuffer visibleMeshletIndirectArgsBuffer = m_VisibleMeshletIndirectArgs;
            bool hasGPUDrivenDraws = visibleMeshletRenderRequestsBuffer != null
                                     && visibleMeshletIndirectArgsBuffer != null;
            bool hasDebugView = m_GPUDrivenDebugView.Mode != GPUDrivenDebugViewMode.None;
            if (!hasGPUDrivenDraws && !hasDebugView)
                return;

            var nativeCmd = context.GetNativeCommandBuffer();
            if (hasGPUDrivenDraws)
                BindVisibilityTargets(nativeCmd, false);

            VividGPUDrivenSystem system = VividGPUDrivenSystem.HasInstance
                ? VividGPUDrivenSystem.instance
                : null;
            bool virtualTextureReady = true;
            VirtualTextureSpaceBinding virtualTextureBinding = default;
            if (hasGPUDrivenDraws && system != null)
            {
                for (int materialIndex = 0; materialIndex < m_Materials.Length; materialIndex++)
                    system.ConfigureTextureBackendKeyword(m_Materials[materialIndex]);

                if (system.UsesVirtualTexture)
                {
                    virtualTextureReady = GPUDrivenVirtualTextureBindingUtility.TryGetBinding(
                        m_VirtualTextureFrameData,
                        out virtualTextureBinding);
                }
            }

            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                if (hasGPUDrivenDraws)
                {
                    ExecuteVisibilityAndOcclusion(
                        nativeCmd,
                        visibleMeshletRenderRequestsBuffer,
                        visibleMeshletIndirectArgsBuffer,
                        system,
                        virtualTextureReady,
                        in virtualTextureBinding);
                }

                if (hasDebugView)
                {
                    bool meshShaderActive =
                        m_RasterizationPath == VisibilityBufferRasterizationPath.ExperimentalMeshShader
                        && HasMeshShaderCompatibleTargets()
                        && AreMeshShaderObjectsValid();
                    m_GPUDrivenDebugView.Record(
                        nativeCmd,
                        context,
                        m_VisibilityBuffer,
                        m_Depth,
                        m_CurrentOccluderDepthPyramid,
                        m_OccluderWidth,
                        m_OccluderHeight,
                        m_OccluderTextureWidth,
                        m_OccluderTextureHeight,
                        m_OccluderMipCount,
                        m_VisibilityWidth,
                        m_VisibilityHeight,
                        m_SoftwareRasterEnabled,
                        m_SwRasterMaxClusterPixels,
                        meshShaderActive,
                        m_NaniteTessellationEnabled,
                        in m_VisibilityViewProjectionMatrix,
                        system,
                        m_TessDebugMicroTriActive ? m_TessDebugMicroTri64Buffer : null);
                }
            }
        }

        private static bool HasGPUDrivenSceneInstances(VividGPUDrivenSystem system)
        {
            if (system == null)
                return false;

            if (system.UsePrimitiveSceneDirect
                && system.PrimitiveScene != null
                && system.PrimitiveScene.DrawSectionTable.Count > 0)
            {
                return true;
            }

            return system.SceneData != null && system.SceneData.InstanceCount > 0;
        }

        private static bool HasGPUDrivenWork(
            VividGPUDrivenSystem system,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer visibleMeshletIndirectDrawArgsBuffer)
        {
            if (visibleMeshletRenderRequestsBuffer == null
                || visibleMeshletIndirectDrawArgsBuffer == null)
            {
                return false;
            }

            // Early-out on scenes with zero registered GPUDriven instances (skipping SW raster
            // buffer allocation/clear/merge, occluder depth pyramid generation, and occlusion retest),
            // while preserving externally injected buffers used by unit tests.
            if (system != null
                && ReferenceEquals(visibleMeshletRenderRequestsBuffer, system.VisibleMeshletRenderRequestsBuffer)
                && ReferenceEquals(visibleMeshletIndirectDrawArgsBuffer, system.VisibleMeshletIndirectDrawArgsBuffer))
            {
                return HasGPUDrivenSceneInstances(system);
            }

            return true;
        }

        private void ExecuteVisibilityAndOcclusion(
            CommandBuffer nativeCmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer visibleMeshletIndirectArgsBuffer,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            if (m_TessDebugMicroTriActive
                && m_TessDebugMicroTri64Buffer != null
                && m_SoftwareRasterizerCompute != null
                && m_ClearTessDebug64Kernel >= 0)
            {
                var clearViewportSize = new Vector4(
                    m_TessViewportWidth,
                    m_TessViewportHeight,
                    1.0f / Mathf.Max(1, m_TessViewportWidth),
                    1.0f / Mathf.Max(1, m_TessViewportHeight));
                nativeCmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    m_ClearTessDebug64Kernel,
                    VividGPUDrivenShaderIDs._TessDebugMicroTri64Buffer,
                    m_TessDebugMicroTri64Buffer);
                nativeCmd.SetComputeVectorParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._SwRasterViewportSize,
                    clearViewportSize);
                nativeCmd.DispatchCompute(
                    m_SoftwareRasterizerCompute,
                    m_ClearTessDebug64Kernel,
                    CoreUtils.DivRoundUp(m_TessViewportWidth, 8),
                    CoreUtils.DivRoundUp(m_TessViewportHeight, 8),
                    1);
            }

            DrawRendererListsAndSoftwareRaster(
                nativeCmd,
                visibleMeshletRenderRequestsBuffer,
                visibleMeshletIndirectArgsBuffer,
                m_SwVisibleMeshletRenderRequestsBuffer,
                m_SwVisibleMeshletCounterBuffer,
                m_SwVisibleMeshletIndirectDispatchArgsBuffer,
                m_SwMaskedVisibleMeshletRenderRequestsBuffer,
                m_SwMaskedVisibleMeshletCounterBuffer,
                m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer,
                system,
                virtualTextureReady,
                virtualTextureBinding);

            if (m_OcclusionObservationMode)
            {
                ExecuteOcclusionRecovery(
                    nativeCmd,
                    system,
                    virtualTextureReady,
                    virtualTextureBinding);
                return;
            }

            if (!CanGenerateCurrentOccluderDepthPyramid(system))
                return;

            GenerateCurrentOccluderDepthPyramid(nativeCmd);
            VividGPUDrivenOcclusionHistorySystem.CommitCurrent(
                m_Camera,
                m_OccluderDepthPyramidHistory,
                m_CurrentViewProjectionMatrix,
                m_OccluderWidth,
                m_OccluderHeight,
                m_OccluderTextureWidth,
                m_OccluderTextureHeight,
                m_OccluderMipCount);

            if (!m_OcclusionHistoryValid)
                return;

            ExecuteOcclusionRecovery(
                nativeCmd,
                system,
                virtualTextureReady,
                virtualTextureBinding);
        }

        public override void Dispose()
        {
            m_VirtualTextureFrameData = null;
            m_PrimitiveDrawSet = null;
            m_VisibleMeshletRenderRequests = null;
            m_VisibleMeshletIndirectArgs = null;
            m_MeshletCullingCompute = null;
            m_OccluderDepthPyramidCompute = null;
            m_SoftwareRasterizerCompute = null;
            m_SoftwareRasterizer64Compute = null;
            m_NanitePatchSplitCompute = null;
            m_TerrainNaniteTessRasterCompute = null;
            m_TerrainNaniteTessRasterKernel = -1;
            m_SupportsTerrainNaniteTessRaster = false;
            m_TerrainTessRasterVtKeyword = default;
            m_TerrainTessRasterVtKeywordSpace = default;
            m_TerrainTessRasterDebugMicroTriKeyword = default;
            m_TerrainTessRasterDebugMicroTriKeywordSpace = default;
            m_CopyOccluderDepthKernel = -1;
            m_DownsampleOccluderDepthKernel = -1;
            m_PrepareSwRasterKernel = -1;
            m_PrepareSwRaster64Kernel = -1;
            m_ClearTessDebug64Kernel = -1;
            m_SwRasterDepthKernel = -1;
            m_SwRasterVisKernel = -1;
            m_SwRasterMaskedDepthKernel = -1;
            m_SwRasterMaskedVisKernel = -1;
            m_SwRasterOpaque64Kernel = -1;
            m_SwRasterMasked64Kernel = -1;
            m_SupportsSwRaster64 = false;
            m_SupportsSwRasterMasked64 = false;
            m_SwRasterVtKeyword = default;
            m_SwRasterVtKeywordSpace = default;
            m_SwRaster64VtKeyword = default;
            m_SwRaster64VtKeywordSpace = default;
            m_ResetTessellationQueuesKernel = -1;
            m_PrepareTessSeedArgsKernel = -1;
            m_SeedClusterPatchesKernel = -1;
            m_InitPatchSplitArgsKernel = -1;
            m_PatchSplitKernel = -1;
            m_InitVisiblePatchesArgsKernel = -1;
            ReleaseSpdGlobalAtomicBuffer();
            ReleaseSwRasterPixelBuffers();
            ReleaseTessSwRasterPixelBuffers();
            ReleaseTessDebugMicroTriBuffer();
            DisposeMeshShaderObjects();
            ResetOcclusionFrameState();
            m_FrameIndex = 0;
            for (int materialIndex = 0; materialIndex < m_Materials.Length; materialIndex++)
            {
                if (m_Materials[materialIndex] == null)
                    continue;

                CoreUtils.Destroy(m_Materials[materialIndex]);
                m_Materials[materialIndex] = null;
            }
            DisposeProgrammableSlabMaterials();
            m_GPUDrivenDebugView.Dispose();
        }

        private void PrepareOcclusionResources(
            VividGPUDrivenFrameData gpuDrivenFrameData,
            int fallbackWidth,
            int fallbackHeight)
        {
            if (gpuDrivenFrameData == null
                || !gpuDrivenFrameData.occlusionCullingEnabled
                || m_Camera == null
                || m_MeshletCullingCompute == null
                || m_OccluderDepthPyramidCompute == null
                || m_CopyOccluderDepthKernel < 0
                || m_DownsampleOccluderDepthKernel < 0)
            {
                return;
            }

            bool observationMode = gpuDrivenFrameData.occlusionObservationMode;
            if (!observationMode
                && (m_Depth?.desc == null
                    || m_Depth.desc.MsaaSamples != MSAASamples.None
                    || m_Depth.desc.Dimension != TextureDimension.Tex2D
                    || m_Depth.desc.Slices > 1))
            {
                return;
            }

            m_OccludedMeshletRenderRequestsBuffer = gpuDrivenFrameData.occludedMeshletRenderRequestsBuffer;
            m_OccludedMeshletRenderRequestCounterBuffer = gpuDrivenFrameData.occludedMeshletRenderRequestCounterBuffer;
            m_OccludedMeshletIndirectDispatchArgsBuffer = gpuDrivenFrameData.occludedMeshletIndirectDispatchArgsBuffer;
            m_RecoveredMeshletRenderRequestsBuffer = gpuDrivenFrameData.recoveredMeshletRenderRequestsBuffer;
            m_RecoveredRendererListMeshletCountsBuffer = gpuDrivenFrameData.recoveredRendererListMeshletCountsBuffer;
            m_RecoveredMeshletIndirectDrawArgsBuffer = gpuDrivenFrameData.recoveredMeshletIndirectDrawArgsBuffer;
            m_OccludedInstanceTasksBuffer = gpuDrivenFrameData.occludedInstanceTasksBuffer;
            m_OccludedInstanceArgsBuffer = gpuDrivenFrameData.occludedInstanceArgsBuffer;
            m_OccludedHierarchyNodeTasksBuffer = gpuDrivenFrameData.occludedHierarchyNodeTasksBuffer;
            m_OccludedHierarchyNodeArgsBuffer = gpuDrivenFrameData.occludedHierarchyNodeArgsBuffer;
            if (m_OccludedMeshletRenderRequestsBuffer == null
                || m_OccludedMeshletRenderRequestCounterBuffer == null
                || m_OccludedMeshletIndirectDispatchArgsBuffer == null
                || m_RecoveredMeshletRenderRequestsBuffer == null
                || m_RecoveredRendererListMeshletCountsBuffer == null
                || m_RecoveredMeshletIndirectDrawArgsBuffer == null)
            {
                ResetOcclusionFrameState();
                return;
            }

            if (observationMode)
            {
                var retestParameters = gpuDrivenFrameData.observationRetestParameters;
                if (!retestParameters.IsEnabled)
                {
                    ResetOcclusionFrameState();
                    return;
                }

                m_CurrentOccluderDepthPyramid = retestParameters.DepthPyramid;
                m_CurrentViewProjectionMatrix = retestParameters.ViewProjectionMatrix;
                m_OccluderWidth = retestParameters.Width;
                m_OccluderHeight = retestParameters.Height;
                m_OccluderTextureWidth = retestParameters.TextureWidth;
                m_OccluderTextureHeight = retestParameters.TextureHeight;
                m_OccluderMipCount = retestParameters.MipCount;
                PassRecorder.ImportTextureForPass(this, m_CurrentOccluderDepthPyramid, AccessFlags.Read);
                ImportOcclusionBuffers();
                m_OcclusionCullingEnabled = true;
                m_OcclusionHistoryValid = true;
                m_OcclusionObservationMode = true;
                return;
            }

            m_OccluderWidth = Mathf.Max(1, m_Depth.desc.Width > 0 ? m_Depth.desc.Width : fallbackWidth);
            m_OccluderHeight = Mathf.Max(1, m_Depth.desc.Height > 0 ? m_Depth.desc.Height : fallbackHeight);
            m_OccluderTextureWidth = VividGPUDrivenOcclusionHistorySystem.CalculateTextureDimension(m_OccluderWidth);
            m_OccluderTextureHeight = VividGPUDrivenOcclusionHistorySystem.CalculateTextureDimension(m_OccluderHeight);
            m_OccluderMipCount = VividGPUDrivenOcclusionHistorySystem.CalculateMipCount(
                m_OccluderTextureWidth,
                m_OccluderTextureHeight);
            m_OccluderDepthPyramidHistory = VividGPUDrivenOcclusionHistorySystem.PrepareCurrent(
                m_Camera,
                m_OccluderWidth,
                m_OccluderHeight);
            m_CurrentOccluderDepthPyramid = m_OccluderDepthPyramidHistory?.GetCurrent();
            if (m_CurrentOccluderDepthPyramid == null)
            {
                ResetOcclusionFrameState();
                return;
            }

            PassRecorder.ImportTextureForPass(this, m_CurrentOccluderDepthPyramid, AccessFlags.ReadWrite);
            EnsureSpdGlobalAtomicBuffer();
            PassRecorder.ImportBufferForPass(this, m_SpdGlobalAtomicBuffer, AccessFlags.ReadWrite);
            ImportOcclusionBuffers();
            m_OcclusionCullingEnabled = true;
            m_OcclusionHistoryValid = gpuDrivenFrameData.occlusionHistoryValid;
        }

        private void ImportOcclusionBuffers()
        {
            PassRecorder.ImportBufferForPass(this, m_OccludedMeshletRenderRequestsBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, m_OccludedMeshletRenderRequestCounterBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, m_OccludedMeshletIndirectDispatchArgsBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, m_RecoveredMeshletRenderRequestsBuffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, m_RecoveredRendererListMeshletCountsBuffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, m_RecoveredMeshletIndirectDrawArgsBuffer, AccessFlags.ReadWrite);
            if (m_OccludedInstanceTasksBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_OccludedInstanceTasksBuffer, AccessFlags.Read);
            if (m_OccludedInstanceArgsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_OccludedInstanceArgsBuffer, AccessFlags.Read);
            if (m_OccludedHierarchyNodeTasksBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_OccludedHierarchyNodeTasksBuffer, AccessFlags.Read);
            if (m_OccludedHierarchyNodeArgsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_OccludedHierarchyNodeArgsBuffer, AccessFlags.Read);
        }

        private void PrepareSoftwareRasterResources(
            VividGPUDrivenFrameData gpuDrivenFrameData,
            int fallbackWidth,
            int fallbackHeight)
        {
            if (gpuDrivenFrameData == null
                || !gpuDrivenFrameData.softwareRasterizationEnabled
                || m_SoftwareRasterizerCompute == null
                || m_Materials[0] == null
                || m_Depth?.desc == null
                || m_Depth.desc.MsaaSamples != MSAASamples.None
                || m_Depth.desc.Dimension != TextureDimension.Tex2D
                || m_Depth.desc.Slices > 1)
            {
                return;
            }

            bool canUse64 = m_SupportsSwRaster64
                && !Force32BitSoftwareRasterForTesting
                && m_Materials[0].passCount >= 3;
            bool canUse32 = m_PrepareSwRasterKernel >= 0
                && m_SwRasterDepthKernel >= 0
                && m_SwRasterVisKernel >= 0;
            if (!canUse64 && !canUse32)
            {
                return;
            }

            GraphicsBuffer swVisibleRequests = gpuDrivenFrameData.swVisibleMeshletRenderRequestsBuffer;
            GraphicsBuffer swVisibleCounter = gpuDrivenFrameData.swVisibleMeshletCounterBuffer;
            GraphicsBuffer swVisibleIndirectArgs = gpuDrivenFrameData.swVisibleMeshletIndirectDispatchArgsBuffer;
            if (swVisibleRequests == null
                || swVisibleCounter == null
                || swVisibleIndirectArgs == null)
            {
                return;
            }

            m_SwRasterWidth = Mathf.Max(1, m_Depth.desc.Width > 0 ? m_Depth.desc.Width : fallbackWidth);
            m_SwRasterHeight = Mathf.Max(1, m_Depth.desc.Height > 0 ? m_Depth.desc.Height : fallbackHeight);
            m_SwRasterMaxClusterPixels = gpuDrivenFrameData.softwareRasterMaxClusterPixels;
            m_SwVisibleMeshletRenderRequestsBuffer = swVisibleRequests;
            m_SwVisibleMeshletCounterBuffer = swVisibleCounter;
            m_SwVisibleMeshletIndirectDispatchArgsBuffer = swVisibleIndirectArgs;
            m_SwMaskedVisibleMeshletRenderRequestsBuffer = gpuDrivenFrameData.swMaskedVisibleMeshletRenderRequestsBuffer;
            m_SwMaskedVisibleMeshletCounterBuffer = gpuDrivenFrameData.swMaskedVisibleMeshletCounterBuffer;
            m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer = gpuDrivenFrameData.swMaskedVisibleMeshletIndirectDispatchArgsBuffer;
            m_SwRecoveredMeshletRenderRequestsBuffer = gpuDrivenFrameData.swRecoveredMeshletRenderRequestsBuffer;
            m_SwRecoveredMeshletCounterBuffer = gpuDrivenFrameData.swRecoveredMeshletCounterBuffer;
            m_SwRecoveredMeshletIndirectDispatchArgsBuffer = gpuDrivenFrameData.swRecoveredMeshletIndirectDispatchArgsBuffer;
            m_SwMaskedRecoveredMeshletRenderRequestsBuffer = gpuDrivenFrameData.swMaskedRecoveredMeshletRenderRequestsBuffer;
            m_SwMaskedRecoveredMeshletCounterBuffer = gpuDrivenFrameData.swMaskedRecoveredMeshletCounterBuffer;
            m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer = gpuDrivenFrameData.swMaskedRecoveredMeshletIndirectDispatchArgsBuffer;

            m_UseSwRaster64 = canUse64;
            if (m_UseSwRaster64)
            {
                EnsureSwRaster64PixelBuffer(m_SwRasterWidth, m_SwRasterHeight);
                PassRecorder.ImportBufferForPass(this, m_SwVisDepth64Buffer, AccessFlags.ReadWrite);
            }
            else
            {
                EnsureSwRasterPixelBuffers(m_SwRasterWidth, m_SwRasterHeight);
                PassRecorder.ImportBufferForPass(this, m_SwDepthBuffer, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(this, m_SwVisPackedBuffer, AccessFlags.ReadWrite);
            }
            PassRecorder.ImportBufferForPass(this, m_SwVisibleMeshletRenderRequestsBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, m_SwVisibleMeshletCounterBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, m_SwVisibleMeshletIndirectDispatchArgsBuffer, AccessFlags.Read);
            if (m_SwMaskedVisibleMeshletRenderRequestsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwMaskedVisibleMeshletRenderRequestsBuffer, AccessFlags.Read);
            if (m_SwMaskedVisibleMeshletCounterBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwMaskedVisibleMeshletCounterBuffer, AccessFlags.Read);
            if (m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer, AccessFlags.Read);
            if (m_SwRecoveredMeshletRenderRequestsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwRecoveredMeshletRenderRequestsBuffer, AccessFlags.ReadWrite);
            if (m_SwRecoveredMeshletCounterBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwRecoveredMeshletCounterBuffer, AccessFlags.ReadWrite);
            if (m_SwRecoveredMeshletIndirectDispatchArgsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwRecoveredMeshletIndirectDispatchArgsBuffer, AccessFlags.ReadWrite);
            if (m_SwMaskedRecoveredMeshletRenderRequestsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwMaskedRecoveredMeshletRenderRequestsBuffer, AccessFlags.ReadWrite);
            if (m_SwMaskedRecoveredMeshletCounterBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwMaskedRecoveredMeshletCounterBuffer, AccessFlags.ReadWrite);
            if (m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer != null)
                PassRecorder.ImportBufferForPass(this, m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer, AccessFlags.ReadWrite);

            m_SoftwareRasterEnabled = true;
        }

        private void EnsureSwRaster64PixelBuffer(int width, int height)
        {
            int pixelCount = Mathf.Max(1, width * height);
            if (m_SwDepthBuffer != null || m_SwVisPackedBuffer != null)
            {
                m_SwDepthBuffer?.Dispose();
                m_SwDepthBuffer = null;
                m_SwVisPackedBuffer?.Dispose();
                m_SwVisPackedBuffer = null;
            }

            if (m_SwVisDepth64Buffer != null && m_SwVisDepth64Buffer.count >= pixelCount)
            {
                return;
            }

            m_SwVisDepth64Buffer?.Dispose();
            m_SwVisDepth64Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixelCount, sizeof(ulong))
            {
                name = "VisibilityBuffer_SwVisDepth64Buffer",
            };
        }

        private void EnsureSwRasterPixelBuffers(int width, int height)
        {
            int pixelCount = Mathf.Max(1, width * height);
            if (m_SwVisDepth64Buffer != null)
            {
                m_SwVisDepth64Buffer.Dispose();
                m_SwVisDepth64Buffer = null;
            }

            if (m_SwDepthBuffer != null
                && m_SwVisPackedBuffer != null
                && m_SwDepthBuffer.count >= pixelCount
                && m_SwVisPackedBuffer.count >= pixelCount)
            {
                return;
            }

            ReleaseSwRasterPixelBuffers();
            m_SwDepthBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixelCount, sizeof(uint))
            {
                name = "VisibilityBuffer_SwDepthBuffer",
            };
            m_SwVisPackedBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixelCount, sizeof(uint))
            {
                name = "VisibilityBuffer_SwVisPackedBuffer",
            };
        }

        private void ReleaseSwRasterPixelBuffers()
        {
            m_SwDepthBuffer?.Dispose();
            m_SwDepthBuffer = null;
            m_SwVisPackedBuffer?.Dispose();
            m_SwVisPackedBuffer = null;
            m_SwVisDepth64Buffer?.Dispose();
            m_SwVisDepth64Buffer = null;
        }

        private void EnsureTessSwRasterPixelBuffers(int width, int height)
        {
            int pixelCount = Mathf.Max(1, width * height);
            if (m_TessSwVisDepth64Buffer != null && m_TessSwVisDepth64Buffer.count >= pixelCount)
                return;

            ReleaseTessSwRasterPixelBuffers();
            m_TessSwVisDepth64Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixelCount, sizeof(ulong))
            {
                name = "VisibilityBuffer_TessSwVisDepth64Buffer",
            };
        }

        private void ReleaseTessSwRasterPixelBuffers()
        {
            m_TessSwVisDepth64Buffer?.Dispose();
            m_TessSwVisDepth64Buffer = null;
        }

        private void SyncTessDebugMicroTriBuffer(int fallbackWidth, int fallbackHeight)
        {
            bool wantsDebug = m_NaniteTessellationEnabled
                && m_GPUDrivenDebugView.NeedsTessMicroTriangleDebug
                && m_SoftwareRasterizerCompute != null
                && m_ClearTessDebug64Kernel >= 0;
            if (!wantsDebug)
            {
                m_TessDebugMicroTriActive = false;
                ReleaseTessDebugMicroTriBuffer();
                return;
            }

            int width = Mathf.Max(1, m_TessViewportWidth > 0 ? m_TessViewportWidth : fallbackWidth);
            int height = Mathf.Max(1, m_TessViewportHeight > 0 ? m_TessViewportHeight : fallbackHeight);
            int pixelCount = Mathf.Max(1, width * height);
            if (m_TessDebugMicroTri64Buffer == null || m_TessDebugMicroTri64Buffer.count < pixelCount)
            {
                ReleaseTessDebugMicroTriBuffer();
                m_TessDebugMicroTri64Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pixelCount, sizeof(ulong))
                {
                    name = "VisibilityBuffer_TessDebugMicroTri64Buffer",
                };
            }

            PassRecorder.ImportBufferForPass(this, m_TessDebugMicroTri64Buffer, AccessFlags.ReadWrite);
            m_TessDebugMicroTriActive = true;
        }

        private void ReleaseTessDebugMicroTriBuffer()
        {
            m_TessDebugMicroTri64Buffer?.Dispose();
            m_TessDebugMicroTri64Buffer = null;
        }

        private static void ConfigureTessDebugMicroTriKeyword(
            CommandBuffer cmd,
            ComputeShader tessRasterCs,
            ref LocalKeyword cachedKeyword,
            ref LocalKeywordSpace cachedSpace,
            bool enable)
        {
            if (tessRasterCs == null)
                return;

            LocalKeywordSpace space = tessRasterCs.keywordSpace;
            if (cachedSpace != space)
            {
                cachedSpace = space;
                cachedKeyword = space.FindKeyword("VIVID_TESS_DEBUG_MICRO_TRI");
            }

            if (cachedKeyword.isValid)
                cmd.SetKeyword(tessRasterCs, cachedKeyword, enable);
        }

        private void MergeNaniteTessellationToVisibilityBuffer(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            VividTessellationBuffers tessBuffers,
            Vector4 viewportSize)
        {
            using (new ProfilingScope(cmd, s_NaniteTessMergeSampler))
            {
                m_DrawProperties.Clear();
                m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisDepth64Buffer, m_TessSwVisDepth64Buffer);
                m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisibleMeshletRenderRequests, visibleMeshletRenderRequestsBuffer);
                m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisibleMeshletCounter, tessBuffers.VisiblePatchesArgsBuffer);
                m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletRenderRequests, visibleMeshletRenderRequestsBuffer);
                m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter, tessBuffers.VisiblePatchesArgsBuffer);
                m_DrawProperties.SetVector(VividGPUDrivenShaderIDs._SwRasterViewportSize, viewportSize);
                cmd.DrawProcedural(
                    Matrix4x4.identity,
                    m_Materials[0],
                    2,
                    MeshTopology.Triangles,
                    3,
                    1,
                    m_DrawProperties);
            }
        }

        private void DrawRendererListsAndSoftwareRaster(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            GraphicsBuffer swRequests,
            GraphicsBuffer swCounter,
            GraphicsBuffer swIndirectArgs,
            GraphicsBuffer swMaskedRequests,
            GraphicsBuffer swMaskedCounter,
            GraphicsBuffer swMaskedIndirectArgs,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            // Phase 1: All hardware rasterization (fixed-function + non-tessellated programmable Slabs)
            // while Depth remains bound as DSV.
            DrawRendererLists(
                cmd,
                visibleMeshletRenderRequestsBuffer,
                indirectArgsBuffer,
                system,
                virtualTextureReady,
                virtualTextureBinding);

            // Phase 2: All compute SW rasterization (micro-polygon SW raster + Nanite Tessellation)
            // reading HW Depth as read-only SRV without intermediate SV_Depth DSV->SRV ping-pong.
            bool swDispatched = DispatchSoftwareRasterCompute(
                cmd,
                swRequests,
                swCounter,
                swIndirectArgs,
                swMaskedRequests,
                swMaskedCounter,
                swMaskedIndirectArgs,
                system,
                virtualTextureReady,
                in virtualTextureBinding,
                out Vector4 swViewportSize,
                out bool swUsed64Bit);

            bool tessDispatched = DispatchNaniteTessellationCompute(
                cmd,
                visibleMeshletRenderRequestsBuffer,
                indirectArgsBuffer,
                system,
                virtualTextureReady,
                in virtualTextureBinding,
                out Vector4 tessViewportSize);

            if (!swDispatched && !tessDispatched)
                return;

            // Phase 3: Re-bind VisibilityBuffer + Depth once and merge SW/Tessellation buffers via HW ZTest.
            BindVisibilityTargets(cmd, clearTargets: false);

            if (tessDispatched)
            {
                VividTessellationBuffers tessBuffers = system.GetOrCreateTessellationBuffers();
                MergeNaniteTessellationToVisibilityBuffer(
                    cmd,
                    visibleMeshletRenderRequestsBuffer,
                    tessBuffers,
                    tessViewportSize);
            }

            if (swDispatched)
            {
                if (swUsed64Bit)
                {
                    using (new ProfilingScope(cmd, s_SwRasterMerge64Sampler))
                    {
                        m_DrawProperties.Clear();
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisDepth64Buffer, m_SwVisDepth64Buffer);
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisibleMeshletRenderRequests, swRequests);
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisibleMeshletCounter, swCounter);
                        m_DrawProperties.SetBuffer(
                            VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletRenderRequests,
                            swMaskedRequests ?? swRequests);
                        m_DrawProperties.SetBuffer(
                            VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter,
                            swMaskedCounter ?? swCounter);
                        m_DrawProperties.SetVector(VividGPUDrivenShaderIDs._SwRasterViewportSize, swViewportSize);
                        cmd.DrawProcedural(
                            Matrix4x4.identity,
                            m_Materials[0],
                            2,
                            MeshTopology.Triangles,
                            3,
                            1,
                            m_DrawProperties);
                    }
                }
                else
                {
                    using (new ProfilingScope(cmd, s_SwRasterMergeSampler))
                    {
                        m_DrawProperties.Clear();
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwDepthBuffer, m_SwDepthBuffer);
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisPackedBuffer, m_SwVisPackedBuffer);
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisibleMeshletRenderRequests, swRequests);
                        m_DrawProperties.SetBuffer(VividGPUDrivenShaderIDs._SwVisibleMeshletCounter, swCounter);
                        m_DrawProperties.SetBuffer(
                            VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletRenderRequests,
                            swMaskedRequests ?? swRequests);
                        m_DrawProperties.SetBuffer(
                            VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter,
                            swMaskedCounter ?? swCounter);
                        m_DrawProperties.SetVector(VividGPUDrivenShaderIDs._SwRasterViewportSize, swViewportSize);
                        cmd.DrawProcedural(
                            Matrix4x4.identity,
                            m_Materials[0],
                            1,
                            MeshTopology.Triangles,
                            3,
                            1,
                            m_DrawProperties);
                    }
                }
            }
        }

        private bool DispatchSoftwareRasterCompute(
            CommandBuffer cmd,
            GraphicsBuffer swRequests,
            GraphicsBuffer swCounter,
            GraphicsBuffer swIndirectArgs,
            GraphicsBuffer swMaskedRequests,
            GraphicsBuffer swMaskedCounter,
            GraphicsBuffer swMaskedIndirectArgs,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding,
            out Vector4 viewportSize,
            out bool used64Bit)
        {
            viewportSize = Vector4.zero;
            used64Bit = false;
            if (!m_SoftwareRasterEnabled
                || system == null
                || m_SoftwareRasterizerCompute == null
                || swRequests == null
                || swCounter == null
                || swIndirectArgs == null
                || m_Materials[0] == null
                || m_Depth?.innerHandle.IsValid() != true)
            {
                return false;
            }

            VividGPUDrivenBufferSet sceneBuffers = system.BufferSet;
            if (sceneBuffers == null
                || sceneBuffers.InstanceDataBuffer == null
                || sceneBuffers.MeshletsBuffer == null
                || sceneBuffers.SharedVertexPositionBuffer == null
                || sceneBuffers.SharedMeshletPositionQuantBuffer == null
                || sceneBuffers.SharedIndexBuffer == null)
            {
                return false;
            }

            if (m_UseSwRaster64)
            {
                if (m_SoftwareRasterizer64Compute == null
                    || m_PrepareSwRaster64Kernel < 0
                    || m_SwRasterOpaque64Kernel < 0
                    || m_SwVisDepth64Buffer == null)
                {
                    return false;
                }

                bool dispatchMasked64 = m_SupportsSwRasterMasked64
                    && swMaskedRequests != null
                    && swMaskedCounter != null
                    && swMaskedIndirectArgs != null
                    && sceneBuffers.SharedVertexBuffer != null
                    && sceneBuffers.MaterialDataBuffer != null
                    && sceneBuffers.SurfaceBindingDataBuffer != null
                    && (!system.UsesVirtualTexture || (virtualTextureReady && virtualTextureBinding.IsValid));

                using (new ProfilingScope(cmd, s_SwRasterProfilingSampler))
                {
                    viewportSize = new Vector4(
                        m_SwRasterWidth,
                        m_SwRasterHeight,
                        1.0f / Mathf.Max(1, m_SwRasterWidth),
                        1.0f / Mathf.Max(1, m_SwRasterHeight));

                    using (new ProfilingScope(cmd, s_SwRasterPrepareDepthSampler))
                    {
                        cmd.SetComputeTextureParam(
                            m_SoftwareRasterizerCompute,
                            m_PrepareSwRaster64Kernel,
                            VividGPUDrivenShaderIDs._InputDepth,
                            m_Depth.innerHandle);
                        cmd.SetComputeBufferParam(
                            m_SoftwareRasterizerCompute,
                            m_PrepareSwRaster64Kernel,
                            VividGPUDrivenShaderIDs._SwVisibleMeshletCounter,
                            swCounter);
                        cmd.SetComputeBufferParam(
                            m_SoftwareRasterizerCompute,
                            m_PrepareSwRaster64Kernel,
                            VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter,
                            swMaskedCounter ?? swCounter);
                        cmd.SetComputeBufferParam(
                            m_SoftwareRasterizerCompute,
                            m_PrepareSwRaster64Kernel,
                            VividGPUDrivenShaderIDs._SwVisDepth64Buffer,
                            m_SwVisDepth64Buffer);
                        cmd.SetComputeVectorParam(
                            m_SoftwareRasterizerCompute,
                            VividGPUDrivenShaderIDs._SwRasterViewportSize,
                            viewportSize);
                        cmd.DispatchCompute(
                            m_SoftwareRasterizerCompute,
                            m_PrepareSwRaster64Kernel,
                            CoreUtils.DivRoundUp(m_SwRasterWidth, 8),
                            CoreUtils.DivRoundUp(m_SwRasterHeight, 8),
                            1);
                    }

                    using (new ProfilingScope(cmd, s_SwRasterOpaque64Sampler))
                    {
                        BindSoftwareRaster64OpaqueKernel(
                            cmd,
                            m_SwRasterOpaque64Kernel,
                            sceneBuffers,
                            system,
                            swRequests,
                            swCounter,
                            viewportSize);
                        cmd.DispatchCompute(m_SoftwareRasterizer64Compute, m_SwRasterOpaque64Kernel, swIndirectArgs, 0);
                    }

                    if (dispatchMasked64)
                    {
                        system.ConfigureTextureBackendKeyword(
                            m_SoftwareRasterizer64Compute,
                            ref m_SwRaster64VtKeyword,
                            ref m_SwRaster64VtKeywordSpace);
                        bool vtBound = !system.UsesVirtualTexture
                            || GPUDrivenVirtualTextureBindingUtility.BindReadOnlySpaceToCompute(
                                cmd,
                                m_SoftwareRasterizer64Compute,
                                m_SwRasterMasked64Kernel,
                                in virtualTextureBinding,
                                m_VirtualTextureSpaceParams,
                                m_VirtualTextureMipOffsets,
                                m_VirtualTextureLayerFallbacks,
                                m_FrameIndex,
                                m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0.0f);
                        if (vtBound)
                        {
                            using (new ProfilingScope(cmd, s_SwRasterMasked64Sampler))
                            {
                                BindSoftwareRaster64MaskedKernel(
                                    cmd,
                                    m_SwRasterMasked64Kernel,
                                    sceneBuffers,
                                    system,
                                    swMaskedRequests,
                                    swMaskedCounter,
                                    viewportSize);
                                cmd.DispatchCompute(
                                    m_SoftwareRasterizer64Compute,
                                    m_SwRasterMasked64Kernel,
                                    swMaskedIndirectArgs,
                                    0);
                            }
                        }
                    }
                }

                used64Bit = true;
                return true;
            }

            if (m_PrepareSwRasterKernel < 0
                || m_SwRasterDepthKernel < 0
                || m_SwRasterVisKernel < 0
                || m_SwDepthBuffer == null
                || m_SwVisPackedBuffer == null)
            {
                return false;
            }

            bool dispatchMasked = m_SwRasterMaskedDepthKernel >= 0
                && m_SwRasterMaskedVisKernel >= 0
                && swMaskedRequests != null
                && swMaskedCounter != null
                && swMaskedIndirectArgs != null
                && sceneBuffers.SharedVertexBuffer != null
                && sceneBuffers.MaterialDataBuffer != null
                && sceneBuffers.SurfaceBindingDataBuffer != null
                && (!system.UsesVirtualTexture || (virtualTextureReady && virtualTextureBinding.IsValid));

            using (new ProfilingScope(cmd, s_SwRasterProfilingSampler))
            {
                viewportSize = new Vector4(
                    m_SwRasterWidth,
                    m_SwRasterHeight,
                    1.0f / Mathf.Max(1, m_SwRasterWidth),
                    1.0f / Mathf.Max(1, m_SwRasterHeight));

                using (new ProfilingScope(cmd, s_SwRasterPrepareDepthSampler))
                {
                    cmd.SetComputeTextureParam(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRasterKernel,
                        VividGPUDrivenShaderIDs._InputDepth,
                        m_Depth.innerHandle);
                    cmd.SetComputeBufferParam(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRasterKernel,
                        VividGPUDrivenShaderIDs._SwVisibleMeshletCounter,
                        swCounter);
                    cmd.SetComputeBufferParam(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRasterKernel,
                        VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter,
                        swMaskedCounter ?? swCounter);
                    cmd.SetComputeBufferParam(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRasterKernel,
                        VividGPUDrivenShaderIDs._SwDepthBuffer,
                        m_SwDepthBuffer);
                    cmd.SetComputeBufferParam(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRasterKernel,
                        VividGPUDrivenShaderIDs._SwVisPackedBuffer,
                        m_SwVisPackedBuffer);
                    cmd.SetComputeVectorParam(
                        m_SoftwareRasterizerCompute,
                        VividGPUDrivenShaderIDs._SwRasterViewportSize,
                        viewportSize);
                    cmd.DispatchCompute(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRasterKernel,
                        CoreUtils.DivRoundUp(m_SwRasterWidth, 8),
                        CoreUtils.DivRoundUp(m_SwRasterHeight, 8),
                        1);
                }

                using (new ProfilingScope(cmd, s_SwRasterDepthSampler))
                {
                    BindSoftwareRasterKernel(cmd, m_SwRasterDepthKernel, sceneBuffers, system, swRequests, swCounter, viewportSize, bindDepthAsSrv: false);
                    cmd.DispatchCompute(m_SoftwareRasterizerCompute, m_SwRasterDepthKernel, swIndirectArgs, 0);
                }

                if (dispatchMasked)
                {
                    system.ConfigureTextureBackendKeyword(
                        m_SoftwareRasterizerCompute,
                        ref m_SwRasterVtKeyword,
                        ref m_SwRasterVtKeywordSpace);
                    bool vtBound = !system.UsesVirtualTexture
                        || GPUDrivenVirtualTextureBindingUtility.BindReadOnlySpaceToCompute(
                            cmd,
                            m_SoftwareRasterizerCompute,
                            m_SwRasterMaskedDepthKernel,
                            in virtualTextureBinding,
                            m_VirtualTextureSpaceParams,
                            m_VirtualTextureMipOffsets,
                            m_VirtualTextureLayerFallbacks,
                            m_FrameIndex,
                            m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0.0f);
                    if (vtBound)
                    {
                        using (new ProfilingScope(cmd, s_SwRasterMaskedDepthSampler))
                        {
                            BindSoftwareRasterMaskedKernel(
                                cmd,
                                m_SwRasterMaskedDepthKernel,
                                sceneBuffers,
                                system,
                                swMaskedRequests,
                                swMaskedCounter,
                                viewportSize,
                                bindDepthAsSrv: false);
                            cmd.DispatchCompute(m_SoftwareRasterizerCompute, m_SwRasterMaskedDepthKernel, swMaskedIndirectArgs, 0);
                        }
                    }
                    else
                    {
                        dispatchMasked = false;
                    }
                }

                using (new ProfilingScope(cmd, s_SwRasterVisSampler))
                {
                    BindSoftwareRasterKernel(cmd, m_SwRasterVisKernel, sceneBuffers, system, swRequests, swCounter, viewportSize, bindDepthAsSrv: true);
                    cmd.DispatchCompute(m_SoftwareRasterizerCompute, m_SwRasterVisKernel, swIndirectArgs, 0);
                }

                if (dispatchMasked)
                {
                    bool vtBound = !system.UsesVirtualTexture
                        || GPUDrivenVirtualTextureBindingUtility.BindReadOnlySpaceToCompute(
                            cmd,
                            m_SoftwareRasterizerCompute,
                            m_SwRasterMaskedVisKernel,
                            in virtualTextureBinding,
                            m_VirtualTextureSpaceParams,
                            m_VirtualTextureMipOffsets,
                            m_VirtualTextureLayerFallbacks,
                            m_FrameIndex,
                            m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0.0f);
                    if (vtBound)
                    {
                        using (new ProfilingScope(cmd, s_SwRasterMaskedVisSampler))
                        {
                            BindSoftwareRasterMaskedKernel(
                                cmd,
                                m_SwRasterMaskedVisKernel,
                                sceneBuffers,
                                system,
                                swMaskedRequests,
                                swMaskedCounter,
                                viewportSize,
                                bindDepthAsSrv: true);
                            cmd.DispatchCompute(m_SoftwareRasterizerCompute, m_SwRasterMaskedVisKernel, swMaskedIndirectArgs, 0);
                        }
                    }
                }
            }

            return true;
        }

        private bool DispatchNaniteTessellationCompute(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding,
            out Vector4 viewportSize)
        {
            viewportSize = Vector4.zero;
            bool hasProgrammablePrograms = system?.SceneData?.HasProgrammableVisibilityRasterPrograms() == true;
            bool hasTerrainTess = system?.SceneData?.HasTerrainNaniteTessellation == true;
            if (!m_NaniteTessellationEnabled
                || (!hasProgrammablePrograms && !hasTerrainTess)
                || visibleMeshletRenderRequestsBuffer == null
                || indirectArgsBuffer == null)
            {
                return false;
            }

            if (system.UsesVirtualTexture && (!virtualTextureReady || !virtualTextureBinding.IsValid))
                return false;

            IReadOnlyList<VividDynamicSlabProgramBinding> dynamicPrograms =
                system.SceneData.DynamicSlabPrograms;
            int indirectCommandCount = indirectArgsBuffer.count / 4;
            bool anyDispatched = false;
            for (int i = 0; i < dynamicPrograms.Count; i++)
            {
                VividDynamicSlabProgramBinding binding = dynamicPrograms[i];
                if (!binding.RequiresProgrammableVisibilityRaster
                    || binding.RasterShader == null
                    || binding.Descriptor == null
                    || !binding.Descriptor.SupportsNaniteTessellation)
                {
                    continue;
                }

                if (!virtualTextureReady && binding.Descriptor.HasCustomCoverage)
                    continue;

                bool useDedicatedRasterBins =
                    binding.ProgrammableRasterBinBase >= (int)VividRendererListID.Count
                    && binding.ProgrammableRasterBinBase + VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram
                        <= indirectCommandCount;
                if (!useDedicatedRasterBins)
                    continue;

                // If a previous tessellated program already wrote the 64-bit Tess SW pixel buffer,
                // merge it before reusing the buffer for a second tessellated Slab program.
                if (anyDispatched)
                {
                    VividTessellationBuffers tessBuffers = system.GetOrCreateTessellationBuffers();
                    BindVisibilityTargets(cmd, clearTargets: false);
                    MergeNaniteTessellationToVisibilityBuffer(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        tessBuffers,
                        viewportSize);
                    anyDispatched = false;
                }

                if (TryExecuteNaniteTessellationComputeForProgram(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        indirectArgsBuffer,
                        system,
                        in binding,
                        virtualTextureReady,
                        in virtualTextureBinding,
                        out viewportSize))
                {
                    anyDispatched = true;
                }
            }

            if (hasTerrainTess
                && TryResolveTerrainTessRasterKernel(system, out ComputeShader terrainTessCs, out int terrainTessKernel))
            {
                int terrainBinBase = system.SceneData.TerrainTessellationRasterBinBase;
                if (terrainBinBase >= (int)VividRendererListID.Count
                    && terrainBinBase + VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram
                        <= indirectCommandCount)
                {
                    if (anyDispatched)
                    {
                        VividTessellationBuffers tessBuffers = system.GetOrCreateTessellationBuffers();
                        BindVisibilityTargets(cmd, clearTargets: false);
                        MergeNaniteTessellationToVisibilityBuffer(
                            cmd,
                            visibleMeshletRenderRequestsBuffer,
                            tessBuffers,
                            viewportSize);
                        anyDispatched = false;
                    }

                    ConfigureTessDebugMicroTriKeyword(
                        cmd,
                        terrainTessCs,
                        ref m_TerrainTessRasterDebugMicroTriKeyword,
                        ref m_TerrainTessRasterDebugMicroTriKeywordSpace,
                        m_TessDebugMicroTriActive);
                    if (TryExecuteNaniteTessellationComputeForBin(
                            cmd,
                            visibleMeshletRenderRequestsBuffer,
                            indirectArgsBuffer,
                            system,
                            terrainBinBase,
                            terrainTessCs,
                            terrainTessKernel,
                            virtualTextureReady,
                            in virtualTextureBinding,
                            out viewportSize,
                            system.SceneData.TerrainTessellationDensityScale))
                    {
                        anyDispatched = true;
                    }
                }
            }

            return anyDispatched;
        }

        private void BindSoftwareRasterKernel(
            CommandBuffer cmd,
            int kernel,
            VividGPUDrivenBufferSet sceneBuffers,
            VividGPUDrivenSystem system,
            GraphicsBuffer swRequests,
            GraphicsBuffer swCounter,
            Vector4 viewportSize,
            bool bindDepthAsSrv)
        {
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer);
            system.BindPrimitiveSceneToCompute(cmd, m_SoftwareRasterizerCompute, kernel);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedVertexPositionBuffer,
                sceneBuffers.SharedVertexPositionBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedMeshletPositionQuantBuffer,
                sceneBuffers.SharedMeshletPositionQuantBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedIndexBuffer,
                sceneBuffers.SharedIndexBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SwVisibleMeshletRenderRequests,
                swRequests);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SwVisibleMeshletCounter,
                swCounter);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwVisibleMeshletCapacity,
                swRequests.count);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                bindDepthAsSrv ? VividGPUDrivenShaderIDs._SwDepthBufferSRV : VividGPUDrivenShaderIDs._SwDepthBuffer,
                m_SwDepthBuffer);
            if (bindDepthAsSrv)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._SwVisPackedBuffer,
                    m_SwVisPackedBuffer);
            }
            cmd.SetComputeVectorParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwRasterViewportSize,
                viewportSize);
            cmd.SetComputeMatrixParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwRasterViewProjectionMatrix,
                m_VisibilityViewProjectionMatrix);
            cmd.SetComputeFloatParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwProjectionFlipSign,
                m_ProjectionFlipSign);
        }

        private void BindSoftwareRasterMaskedKernel(
            CommandBuffer cmd,
            int kernel,
            VividGPUDrivenBufferSet sceneBuffers,
            VividGPUDrivenSystem system,
            GraphicsBuffer swMaskedRequests,
            GraphicsBuffer swMaskedCounter,
            Vector4 viewportSize,
            bool bindDepthAsSrv)
        {
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer);
            system.BindPrimitiveSceneToCompute(cmd, m_SoftwareRasterizerCompute, kernel);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedVertexPositionBuffer,
                sceneBuffers.SharedVertexPositionBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedMeshletPositionQuantBuffer,
                sceneBuffers.SharedMeshletPositionQuantBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedVertexBuffer,
                sceneBuffers.SharedVertexBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SharedIndexBuffer,
                sceneBuffers.SharedIndexBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._MaterialData,
                sceneBuffers.MaterialDataBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._MaterialDataCount,
                sceneBuffers.MaterialCount);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SurfaceBindingData,
                sceneBuffers.SurfaceBindingDataBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SurfaceBindingDataCount,
                sceneBuffers.SurfaceBindingCount);
            if (sceneBuffers.MaterialRuntimeHeaderBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialRuntimeHeaders,
                    sceneBuffers.MaterialRuntimeHeaderBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialRuntimeHeaderCount,
                    sceneBuffers.MaterialRuntimeHeaderCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialRuntimeHeaderCount,
                    0);
            }
            if (sceneBuffers.MaterialProgramBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialPrograms,
                    sceneBuffers.MaterialProgramBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialProgramCount,
                    sceneBuffers.MaterialProgramCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialProgramCount,
                    0);
            }
            if (sceneBuffers.MaterialRasterBinBaseBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBase,
                    sceneBuffers.MaterialRasterBinBaseBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    sceneBuffers.MaterialRasterBinBaseCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    0);
            }
            if (sceneBuffers.MaterialParameterDataBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialParameterData,
                    sceneBuffers.MaterialParameterDataBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialParameterDataCount,
                    sceneBuffers.MaterialParameterLaneCount);
            }
            if (sceneBuffers.MaterialResourceDataBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialResourceData,
                    sceneBuffers.MaterialResourceDataBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizerCompute,
                    VividGPUDrivenShaderIDs._MaterialResourceDataCount,
                    sceneBuffers.MaterialResourceCount);
            }
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletRenderRequests,
                swMaskedRequests);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter,
                swMaskedCounter);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwVisibleMeshletCapacity,
                swMaskedRequests.count);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizerCompute,
                kernel,
                bindDepthAsSrv ? VividGPUDrivenShaderIDs._SwDepthBufferSRV : VividGPUDrivenShaderIDs._SwDepthBuffer,
                m_SwDepthBuffer);
            if (bindDepthAsSrv)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizerCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._SwVisPackedBuffer,
                    m_SwVisPackedBuffer);
            }
            cmd.SetComputeVectorParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwRasterViewportSize,
                viewportSize);
            cmd.SetComputeMatrixParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwRasterViewProjectionMatrix,
                m_VisibilityViewProjectionMatrix);
            cmd.SetComputeFloatParam(
                m_SoftwareRasterizerCompute,
                VividGPUDrivenShaderIDs._SwProjectionFlipSign,
                m_ProjectionFlipSign);
        }

        private void BindSoftwareRaster64OpaqueKernel(
            CommandBuffer cmd,
            int kernel,
            VividGPUDrivenBufferSet sceneBuffers,
            VividGPUDrivenSystem system,
            GraphicsBuffer swRequests,
            GraphicsBuffer swCounter,
            Vector4 viewportSize)
        {
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer);
            system.BindPrimitiveSceneToCompute(cmd, m_SoftwareRasterizer64Compute, kernel);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedVertexPositionBuffer,
                sceneBuffers.SharedVertexPositionBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedMeshletPositionQuantBuffer,
                sceneBuffers.SharedMeshletPositionQuantBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedIndexBuffer,
                sceneBuffers.SharedIndexBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SwVisibleMeshletRenderRequests,
                swRequests);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SwVisibleMeshletCounter,
                swCounter);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwVisibleMeshletCapacity,
                swRequests.count);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SwVisDepth64Buffer,
                m_SwVisDepth64Buffer);
            cmd.SetComputeVectorParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwRasterViewportSize,
                viewportSize);
            cmd.SetComputeMatrixParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwRasterViewProjectionMatrix,
                m_VisibilityViewProjectionMatrix);
            cmd.SetComputeFloatParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwProjectionFlipSign,
                m_ProjectionFlipSign);
        }

        private void BindSoftwareRaster64MaskedKernel(
            CommandBuffer cmd,
            int kernel,
            VividGPUDrivenBufferSet sceneBuffers,
            VividGPUDrivenSystem system,
            GraphicsBuffer swMaskedRequests,
            GraphicsBuffer swMaskedCounter,
            Vector4 viewportSize)
        {
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer);
            system.BindPrimitiveSceneToCompute(cmd, m_SoftwareRasterizer64Compute, kernel);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedVertexPositionBuffer,
                sceneBuffers.SharedVertexPositionBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedMeshletPositionQuantBuffer,
                sceneBuffers.SharedMeshletPositionQuantBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedVertexBuffer,
                sceneBuffers.SharedVertexBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SharedIndexBuffer,
                sceneBuffers.SharedIndexBuffer);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._MaterialData,
                sceneBuffers.MaterialDataBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._MaterialDataCount,
                sceneBuffers.MaterialCount);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SurfaceBindingData,
                sceneBuffers.SurfaceBindingDataBuffer);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SurfaceBindingDataCount,
                sceneBuffers.SurfaceBindingCount);
            if (sceneBuffers.MaterialRuntimeHeaderBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizer64Compute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialRuntimeHeaders,
                    sceneBuffers.MaterialRuntimeHeaderBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialRuntimeHeaderCount,
                    sceneBuffers.MaterialRuntimeHeaderCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialRuntimeHeaderCount,
                    0);
            }
            if (sceneBuffers.MaterialProgramBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizer64Compute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialPrograms,
                    sceneBuffers.MaterialProgramBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialProgramCount,
                    sceneBuffers.MaterialProgramCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialProgramCount,
                    0);
            }
            if (sceneBuffers.MaterialRasterBinBaseBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizer64Compute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBase,
                    sceneBuffers.MaterialRasterBinBaseBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    sceneBuffers.MaterialRasterBinBaseCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    0);
            }
            if (sceneBuffers.MaterialParameterDataBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizer64Compute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialParameterData,
                    sceneBuffers.MaterialParameterDataBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialParameterDataCount,
                    sceneBuffers.MaterialParameterLaneCount);
            }
            if (sceneBuffers.MaterialResourceDataBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_SoftwareRasterizer64Compute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialResourceData,
                    sceneBuffers.MaterialResourceDataBuffer);
                cmd.SetComputeIntParam(
                    m_SoftwareRasterizer64Compute,
                    VividGPUDrivenShaderIDs._MaterialResourceDataCount,
                    sceneBuffers.MaterialResourceCount);
            }
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletRenderRequests,
                swMaskedRequests);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter,
                swMaskedCounter);
            cmd.SetComputeIntParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwVisibleMeshletCapacity,
                swMaskedRequests.count);
            cmd.SetComputeBufferParam(
                m_SoftwareRasterizer64Compute,
                kernel,
                VividGPUDrivenShaderIDs._SwVisDepth64Buffer,
                m_SwVisDepth64Buffer);
            cmd.SetComputeVectorParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwRasterViewportSize,
                viewportSize);
            cmd.SetComputeMatrixParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwRasterViewProjectionMatrix,
                m_VisibilityViewProjectionMatrix);
            cmd.SetComputeFloatParam(
                m_SoftwareRasterizer64Compute,
                VividGPUDrivenShaderIDs._SwProjectionFlipSign,
                m_ProjectionFlipSign);
        }

        private static int FindOptionalKernel(ComputeShader shader, string kernelName)
        {
            return shader != null && shader.HasKernel(kernelName)
                ? shader.FindKernel(kernelName)
                : -1;
        }

        private void PrepareNaniteTessellationResources(
            VividCameraData cameraData,
            VividGPUDrivenFrameData gpuDrivenFrameData,
            int fallbackWidth,
            int fallbackHeight)
        {
            if (cameraData == null
                || gpuDrivenFrameData == null
                || !gpuDrivenFrameData.naniteTessellationEnabled
                || m_NanitePatchSplitCompute == null
                || m_SoftwareRasterizerCompute == null
                || m_PrepareSwRaster64Kernel < 0
                || m_ResetTessellationQueuesKernel < 0
                || m_PrepareTessSeedArgsKernel < 0
                || m_SeedClusterPatchesKernel < 0
                || m_InitPatchSplitArgsKernel < 0
                || m_PatchSplitKernel < 0
                || m_InitVisiblePatchesArgsKernel < 0
                || m_Materials[0] == null
                || m_Materials[0].passCount < 3
                || m_Depth?.desc == null
                || m_Depth.desc.MsaaSamples != MSAASamples.None
                || m_Depth.desc.Dimension != TextureDimension.Tex2D
                || m_Depth.desc.Slices > 1
                || !VividGPUDrivenSystem.HasInstance)
            {
                return;
            }

            VividGPUDrivenSystem system = VividGPUDrivenSystem.instance;
            IReadOnlyList<VividDynamicSlabProgramBinding> dynamicPrograms = system?.SceneData?.DynamicSlabPrograms;
            bool hasTessellatedProgram = false;
            if (dynamicPrograms != null)
            {
                for (int i = 0; i < dynamicPrograms.Count; i++)
                {
                    VividSlabProgramDescriptor desc = dynamicPrograms[i].Descriptor;
                    if (desc?.SupportsNaniteTessellation == true
                        && TryResolveTessRasterKernel(desc, system, out _, out _))
                    {
                        hasTessellatedProgram = true;
                        break;
                    }
                }
            }

            bool hasTerrainTess = system?.SceneData?.HasTerrainNaniteTessellation == true
                && TryResolveTerrainTessRasterKernel(system, out _, out _);

            if (!hasTessellatedProgram && !hasTerrainTess)
                return;

            m_TessViewportWidth = Mathf.Max(1, m_Depth.desc.Width > 0 ? m_Depth.desc.Width : fallbackWidth);
            m_TessViewportHeight = Mathf.Max(1, m_Depth.desc.Height > 0 ? m_Depth.desc.Height : fallbackHeight);
            m_TessViewMatrix = cameraData.mainViewConstants.viewMatrix;
            m_TessLODScale = 0.5f * Mathf.Abs(cameraData.mainViewConstants.projMatrix.m11) * m_TessViewportHeight;
            m_TessNearPlane = m_Camera != null ? Mathf.Max(m_Camera.nearClipPlane, 1e-4f) : 0.1f;
            m_TessIsOrtho = m_Camera != null && m_Camera.orthographic;
            m_TessellationPixelsPerEdge = Mathf.Clamp(
                gpuDrivenFrameData.tessellationPixelsPerEdge,
                1.0f,
                32.0f);
            m_MaxPatchSplitLevels = Mathf.Clamp(
                gpuDrivenFrameData.maxPatchSplitLevels,
                1,
                VividTessellationTable.MaxPatchSplitLevels);

            if (m_Camera != null)
            {
                GeometryUtility.CalculateFrustumPlanes(m_Camera, m_TessFrustumPlanesTemp);
                for (int i = 0; i < 6; i++)
                {
                    Plane plane = m_TessFrustumPlanesTemp[i];
                    m_TessFrustumPlaneVectors[i] = new Vector4(
                        plane.normal.x,
                        plane.normal.y,
                        plane.normal.z,
                        plane.distance);
                }
            }
            else
            {
                for (int i = 0; i < 6; i++)
                    m_TessFrustumPlaneVectors[i] = Vector4.zero;
            }

            EnsureTessSwRasterPixelBuffers(m_TessViewportWidth, m_TessViewportHeight);
            PassRecorder.ImportBufferForPass(this, m_TessSwVisDepth64Buffer, AccessFlags.ReadWrite);

            VividTessellationBuffers tessBuffers = system.GetOrCreateTessellationBuffers();
            tessBuffers.EnsureAllocated();
            PassRecorder.ImportBufferForPass(this, tessBuffers.TableOffsetsBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, tessBuffers.TableVertsAndIndexesBuffer, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, tessBuffers.SplitWorkQueueData0Buffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, tessBuffers.SplitWorkQueueData1Buffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, tessBuffers.SplitWorkQueueStateBuffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, tessBuffers.PatchSplitArgs0Buffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, tessBuffers.PatchSplitArgs1Buffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, tessBuffers.VisiblePatchesBuffer, AccessFlags.ReadWrite);
            PassRecorder.ImportBufferForPass(this, tessBuffers.VisiblePatchesArgsBuffer, AccessFlags.ReadWrite);

            m_NaniteTessellationEnabled = true;
        }

        private bool TryExecuteNaniteTessellationComputeForProgram(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            in VividDynamicSlabProgramBinding binding,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding,
            out Vector4 viewportSize)
        {
            viewportSize = Vector4.zero;
            if (!TryResolveTessRasterKernel(
                    binding.Descriptor,
                    system,
                    out ComputeShader tessRasterCs,
                    out int tessRasterKernel))
            {
                return false;
            }

            if (m_ProgrammableSlabMaterials.TryGetValue(binding.Descriptor, out ProgrammableSlabMaterialCache slabCache))
            {
                ConfigureTessDebugMicroTriKeyword(
                    cmd,
                    tessRasterCs,
                    ref slabCache.TessRasterDebugMicroTriKeyword,
                    ref slabCache.TessRasterDebugMicroTriKeywordSpace,
                    m_TessDebugMicroTriActive);
            }

            return TryExecuteNaniteTessellationComputeForBin(
                cmd,
                visibleMeshletRenderRequestsBuffer,
                indirectArgsBuffer,
                system,
                binding.ProgrammableRasterBinBase,
                tessRasterCs,
                tessRasterKernel,
                virtualTextureReady,
                in virtualTextureBinding,
                out viewportSize);
        }

        private bool TryExecuteNaniteTessellationComputeForBin(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            int rasterBinBase,
            ComputeShader tessRasterCs,
            int tessRasterKernel,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding,
            out Vector4 viewportSize,
            float densityScale = 1.0f)
        {
            viewportSize = Vector4.zero;
            if (!m_NaniteTessellationEnabled
                || system == null
                || tessRasterCs == null
                || tessRasterKernel < 0
                || m_NanitePatchSplitCompute == null
                || m_SoftwareRasterizerCompute == null
                || m_PrepareSwRaster64Kernel < 0
                || m_TessSwVisDepth64Buffer == null
                || m_Materials[0] == null
                || m_Materials[0].passCount < 3
                || m_Depth?.innerHandle.IsValid() != true)
            {
                return false;
            }

            if (system.UsesVirtualTexture && (!virtualTextureReady || !virtualTextureBinding.IsValid))
                return false;

            VividGPUDrivenBufferSet sceneBuffers = system.BufferSet;
            if (sceneBuffers == null
                || sceneBuffers.InstanceDataBuffer == null
                || sceneBuffers.MeshletsBuffer == null
                || sceneBuffers.SharedVertexBuffer == null
                || sceneBuffers.SharedVertexPositionBuffer == null
                || sceneBuffers.SharedMeshletPositionQuantBuffer == null
                || sceneBuffers.SharedIndexBuffer == null)
            {
                return false;
            }

            VividTessellationBuffers tessBuffers = system.GetOrCreateTessellationBuffers();
            if (tessBuffers == null || !tessBuffers.IsAllocated)
                return false;

            using (new ProfilingScope(cmd, s_NaniteTessellationProfilingSampler))
            {
                float effectivePixelsPerEdge = Mathf.Clamp(
                    m_TessellationPixelsPerEdge / Mathf.Clamp(densityScale, 0.5f, 4.0f),
                    1.0f,
                    32.0f);
                float invDiceRate = 1.0f / Mathf.Max(0.5f, effectivePixelsPerEdge);
                var tessParams = new Vector4(
                    m_TessLODScale,
                    m_TessNearPlane,
                    invDiceRate,
                    m_TessIsOrtho ? 1.0f : 0.0f);
                viewportSize = new Vector4(
                    m_TessViewportWidth,
                    m_TessViewportHeight,
                    1.0f / Mathf.Max(1, m_TessViewportWidth),
                    1.0f / Mathf.Max(1, m_TessViewportHeight));

                // 1. Reset split work queue, visible patch args, and ping-pong split dispatch args.
                using (new ProfilingScope(cmd, s_NaniteTessResetQueuesSampler))
                {
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_ResetTessellationQueuesKernel, VividGPUDrivenShaderIDs._PatchSplitArgs0, tessBuffers.PatchSplitArgs0Buffer);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_ResetTessellationQueuesKernel, VividGPUDrivenShaderIDs._PatchSplitArgs1, tessBuffers.PatchSplitArgs1Buffer);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_ResetTessellationQueuesKernel, VividGPUDrivenShaderIDs._SplitWorkQueueState, tessBuffers.SplitWorkQueueStateBuffer);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_ResetTessellationQueuesKernel, VividGPUDrivenShaderIDs._RWVisiblePatchesArgs, tessBuffers.VisiblePatchesArgsBuffer);
                    cmd.DispatchCompute(m_NanitePatchSplitCompute, m_ResetTessellationQueuesKernel, 1, 1, 1);
                }

                // 2. Seed triangles from each active cull slot bin belonging to this tessellation raster bin.
                using (new ProfilingScope(cmd, s_NaniteTessSeedPatchesSampler))
                {
                    cmd.SetComputeMatrixParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessViewMatrix, m_TessViewMatrix);
                    cmd.SetComputeVectorArrayParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessFrustumPlanes, m_TessFrustumPlaneVectors);
                    cmd.SetComputeVectorParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessParams, tessParams);
                    cmd.SetComputeIntParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessMaxCandidatePatches, tessBuffers.MaxCandidatePatches);
                    cmd.SetComputeIntParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessMaxVisiblePatches, tessBuffers.MaxVisiblePatches);
                    cmd.SetComputeIntParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessMaxSplitLevels, m_MaxPatchSplitLevels);

                    BindNaniteSplitSceneBuffers(
                        cmd,
                        m_SeedClusterPatchesKernel,
                        sceneBuffers,
                        system,
                        visibleMeshletRenderRequestsBuffer,
                        tessBuffers,
                        bindSeedWorkQueueUavs: true);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_SeedClusterPatchesKernel, VividGPUDrivenShaderIDs._CurrentPatchSplitArgs, tessBuffers.PatchSplitArgs1Buffer);

                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PrepareTessSeedArgsKernel, VividGPUDrivenShaderIDs._TessSourceIndirectDrawArgs, indirectArgsBuffer);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PrepareTessSeedArgsKernel, VividGPUDrivenShaderIDs._PatchSplitArgs1, tessBuffers.PatchSplitArgs1Buffer);

                    for (int cullSlot = 0; cullSlot < VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram; cullSlot++)
                    {
                        if (!IsMainViewCullSlotActive(system, cullSlot))
                            continue;

                        int binIndex = rasterBinBase + cullSlot;
                        cmd.SetComputeIntParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessSourceRasterBinBase, binIndex);
                        cmd.DispatchCompute(m_NanitePatchSplitCompute, m_PrepareTessSeedArgsKernel, 1, 1, 1);
                        cmd.DispatchCompute(m_NanitePatchSplitCompute, m_SeedClusterPatchesKernel, tessBuffers.PatchSplitArgs1Buffer, 0);
                    }
                }

                // 3. Build Level 0 PatchSplit indirect dispatch args from seeded SplitWorkQueue count
                //    (bound as SRV to force a hard UAV->SRV barrier after CSSeedClusterPatches)
                //    and clear PatchSplitArgs1 (which held temporary CSPrepareTessSeedArgs).
                using (new ProfilingScope(cmd, s_NaniteTessInitSplitArgsSampler))
                {
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_InitPatchSplitArgsKernel, VividGPUDrivenShaderIDs._SplitWorkQueueStateSRV, tessBuffers.SplitWorkQueueStateBuffer);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_InitPatchSplitArgsKernel, VividGPUDrivenShaderIDs._PatchSplitArgs0, tessBuffers.PatchSplitArgs0Buffer);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_InitPatchSplitArgsKernel, VividGPUDrivenShaderIDs._PatchSplitArgs1, tessBuffers.PatchSplitArgs1Buffer);
                    cmd.DispatchCompute(m_NanitePatchSplitCompute, m_InitPatchSplitArgsKernel, 2, 1, 1);
                }

                // 4. Recursive UE 5.7.4 PatchSplit ping-pong across levels 0 .. maxLevels - 1.
                //    Ping-pong both PatchSplitArgs and SplitWorkQueueData (SRV read -> UAV write)
                //    so D3D12 inserts explicit UAV<->SRV barriers between every split level.
                using (new ProfilingScope(cmd, s_NaniteTessPatchSplitSampler))
                {
                    BindNaniteSplitSceneBuffers(
                        cmd,
                        m_PatchSplitKernel,
                        sceneBuffers,
                        system,
                        visibleMeshletRenderRequestsBuffer,
                        tessBuffers,
                        bindSeedWorkQueueUavs: false);
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PatchSplitKernel, VividGPUDrivenShaderIDs._SharedVertexBuffer, sceneBuffers.SharedVertexBuffer);

                    const uint levelArgsByteStride = VividTessellationTable.PatchSplitArgCount * sizeof(uint);
                    for (int level = 0; level < m_MaxPatchSplitLevels; level++)
                    {
                        bool evenLevel = (level & 1) == 0;
                        GraphicsBuffer currentArgs = evenLevel
                            ? tessBuffers.PatchSplitArgs0Buffer
                            : tessBuffers.PatchSplitArgs1Buffer;
                        GraphicsBuffer nextArgs = evenLevel
                            ? tessBuffers.PatchSplitArgs1Buffer
                            : tessBuffers.PatchSplitArgs0Buffer;
                        GraphicsBuffer currentQueue = evenLevel
                            ? tessBuffers.SplitWorkQueueData0Buffer
                            : tessBuffers.SplitWorkQueueData1Buffer;
                        GraphicsBuffer nextQueue = evenLevel
                            ? tessBuffers.SplitWorkQueueData1Buffer
                            : tessBuffers.SplitWorkQueueData0Buffer;

                        cmd.SetComputeIntParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._TessSplitLevel, level);
                        cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PatchSplitKernel, VividGPUDrivenShaderIDs._CurrentPatchSplitArgs, currentArgs);
                        cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PatchSplitKernel, VividGPUDrivenShaderIDs._NextPatchSplitArgs, nextArgs);
                        cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PatchSplitKernel, VividGPUDrivenShaderIDs._CurrentSplitWorkQueueData, currentQueue);
                        cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_PatchSplitKernel, VividGPUDrivenShaderIDs._NextSplitWorkQueueData, nextQueue);
                        cmd.DispatchCompute(m_NanitePatchSplitCompute, m_PatchSplitKernel, currentArgs, (uint)level * levelArgsByteStride);
                    }
                }

                // 5. Finalize visible patch DispatchIndirect args (visiblePatchCount, 1, 1).
                using (new ProfilingScope(cmd, s_NaniteTessInitVisArgsSampler))
                {
                    cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, m_InitVisiblePatchesArgsKernel, VividGPUDrivenShaderIDs._RWVisiblePatchesArgs, tessBuffers.VisiblePatchesArgsBuffer);
                    cmd.DispatchCompute(m_NanitePatchSplitCompute, m_InitVisiblePatchesArgsKernel, 1, 1, 1);
                }

                // 6. Seed 64-bit SW Vis/Depth buffer from current HW depth (early-outs on GPU if visiblePatchCount == 0).
                using (new ProfilingScope(cmd, s_NaniteTessPrepareSwDepthSampler))
                {
                    cmd.SetComputeTextureParam(m_SoftwareRasterizerCompute, m_PrepareSwRaster64Kernel, VividGPUDrivenShaderIDs._InputDepth, m_Depth.innerHandle);
                    cmd.SetComputeBufferParam(m_SoftwareRasterizerCompute, m_PrepareSwRaster64Kernel, VividGPUDrivenShaderIDs._SwVisibleMeshletCounter, tessBuffers.VisiblePatchesArgsBuffer);
                    cmd.SetComputeBufferParam(m_SoftwareRasterizerCompute, m_PrepareSwRaster64Kernel, VividGPUDrivenShaderIDs._SwMaskedVisibleMeshletCounter, tessBuffers.VisiblePatchesArgsBuffer);
                    cmd.SetComputeBufferParam(m_SoftwareRasterizerCompute, m_PrepareSwRaster64Kernel, VividGPUDrivenShaderIDs._SwVisDepth64Buffer, m_TessSwVisDepth64Buffer);
                    cmd.SetComputeVectorParam(m_SoftwareRasterizerCompute, VividGPUDrivenShaderIDs._SwRasterViewportSize, viewportSize);
                    cmd.DispatchCompute(
                        m_SoftwareRasterizerCompute,
                        m_PrepareSwRaster64Kernel,
                        CoreUtils.DivRoundUp(m_TessViewportWidth, 8),
                        CoreUtils.DivRoundUp(m_TessViewportHeight, 8),
                        1);
                }

                // 7. Bind read-only VirtualTexture resources directly to the TessRaster compute kernel
                //    (height sampling without feedback UAVs) and dispatch single-pass 64-bit atomic SW raster.
                using (new ProfilingScope(cmd, s_NaniteTessRasterSampler))
                {
                    if (system.UsesVirtualTexture
                        && !GPUDrivenVirtualTextureBindingUtility.BindReadOnlySpaceToCompute(
                            cmd,
                            tessRasterCs,
                            tessRasterKernel,
                            in virtualTextureBinding,
                            m_VirtualTextureSpaceParams,
                            m_VirtualTextureMipOffsets,
                            m_VirtualTextureLayerFallbacks,
                            m_FrameIndex,
                            m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0.0f))
                    {
                        return false;
                    }

                    BindTessRasterKernel(cmd, tessRasterCs, tessRasterKernel, sceneBuffers, visibleMeshletRenderRequestsBuffer, tessBuffers, viewportSize);
                    cmd.DispatchCompute(tessRasterCs, tessRasterKernel, tessBuffers.VisiblePatchesArgsBuffer, 0);
                }
            }

            return true;
        }

        private void BindNaniteSplitSceneBuffers(
            CommandBuffer cmd,
            int kernel,
            VividGPUDrivenBufferSet sceneBuffers,
            VividGPUDrivenSystem system,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            VividTessellationBuffers tessBuffers,
            bool bindSeedWorkQueueUavs)
        {
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._InstanceData, sceneBuffers.InstanceDataBuffer);
            system.BindPrimitiveSceneToCompute(cmd, m_NanitePatchSplitCompute, kernel);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._Meshlets, sceneBuffers.MeshletsBuffer);
            cmd.SetComputeIntParam(m_NanitePatchSplitCompute, VividGPUDrivenShaderIDs._MeshletCount, sceneBuffers.MeshletCount);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._SharedVertexPositionBuffer, sceneBuffers.SharedVertexPositionBuffer);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._SharedMeshletPositionQuantBuffer, sceneBuffers.SharedMeshletPositionQuantBuffer);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._SharedIndexBuffer, sceneBuffers.SharedIndexBuffer);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._TessSourceMeshletRequests, visibleMeshletRenderRequestsBuffer);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._TessellationTable_Offsets, tessBuffers.TableOffsetsBuffer);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._TessellationTable_VertsAndIndexes, tessBuffers.TableVertsAndIndexesBuffer);
            if (bindSeedWorkQueueUavs)
            {
                cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._SplitWorkQueueData, tessBuffers.SplitWorkQueueData0Buffer);
                cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._SplitWorkQueueState, tessBuffers.SplitWorkQueueStateBuffer);
            }
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._RWVisiblePatches, tessBuffers.VisiblePatchesBuffer);
            cmd.SetComputeBufferParam(m_NanitePatchSplitCompute, kernel, VividGPUDrivenShaderIDs._RWVisiblePatchesArgs, tessBuffers.VisiblePatchesArgsBuffer);
        }

        private void BindTessRasterKernel(
            CommandBuffer cmd,
            ComputeShader tessRasterCs,
            int kernel,
            VividGPUDrivenBufferSet sceneBuffers,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            VividTessellationBuffers tessBuffers,
            Vector4 viewportSize)
        {
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._SharedVertexBuffer, sceneBuffers.SharedVertexBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._SharedIndexBuffer, sceneBuffers.SharedIndexBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._TessSourceMeshletRequests, visibleMeshletRenderRequestsBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._VisiblePatches, tessBuffers.VisiblePatchesBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._VisiblePatchesArgs, tessBuffers.VisiblePatchesArgsBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._TessellationTable_Offsets, tessBuffers.TableOffsetsBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._TessellationTable_VertsAndIndexes, tessBuffers.TableVertsAndIndexesBuffer);
            cmd.SetComputeBufferParam(tessRasterCs, kernel, VividGPUDrivenShaderIDs._SwVisDepth64Buffer, m_TessSwVisDepth64Buffer);
            cmd.SetComputeVectorParam(tessRasterCs, VividGPUDrivenShaderIDs._SwRasterViewportSize, viewportSize);
            cmd.SetComputeMatrixParam(tessRasterCs, VividGPUDrivenShaderIDs._SwRasterViewProjectionMatrix, m_VisibilityViewProjectionMatrix);
            cmd.SetComputeFloatParam(tessRasterCs, VividGPUDrivenShaderIDs._SwProjectionFlipSign, m_ProjectionFlipSign);
            cmd.SetComputeIntParam(tessRasterCs, VividGPUDrivenShaderIDs._TessMaxVisiblePatches, tessBuffers.MaxVisiblePatches);
            if (m_TessDebugMicroTriActive && m_TessDebugMicroTri64Buffer != null)
            {
                cmd.SetComputeBufferParam(
                    tessRasterCs,
                    kernel,
                    VividGPUDrivenShaderIDs._TessDebugMicroTri64Buffer,
                    m_TessDebugMicroTri64Buffer);
            }
        }

        private bool TryResolveTessRasterKernel(
            VividSlabProgramDescriptor descriptor,
            VividGPUDrivenSystem system,
            out ComputeShader tessRasterCs,
            out int kernel)
        {
            tessRasterCs = descriptor?.TessellationRasterComputeShader;
            kernel = -1;
            if (descriptor == null || tessRasterCs == null)
                return false;

            if (!m_ProgrammableSlabMaterials.TryGetValue(descriptor, out ProgrammableSlabMaterialCache cache))
            {
                cache = new ProgrammableSlabMaterialCache();
                m_ProgrammableSlabMaterials.Add(descriptor, cache);
            }

            if (cache.TessRasterComputeShader != tessRasterCs)
            {
                cache.TessRasterComputeShader = tessRasterCs;
                cache.TessRasterKernel = FindOptionalKernel(tessRasterCs, VividSlabProgramDescriptor.DefaultTessRasterKernelName);
                cache.SupportsTessRaster = cache.TessRasterKernel >= 0
                    && tessRasterCs.IsSupported(cache.TessRasterKernel);
                cache.TessRasterVtKeyword = default;
                cache.TessRasterVtKeywordSpace = default;
                cache.TessRasterDebugMicroTriKeyword = default;
                cache.TessRasterDebugMicroTriKeywordSpace = default;
            }

            if (!cache.SupportsTessRaster)
                return false;

            system.ConfigureTextureBackendKeyword(
                tessRasterCs,
                ref cache.TessRasterVtKeyword,
                ref cache.TessRasterVtKeywordSpace);
            kernel = cache.TessRasterKernel;
            return true;
        }

        private bool TryResolveTerrainTessRasterKernel(
            VividGPUDrivenSystem system,
            out ComputeShader tessRasterCs,
            out int kernel)
        {
            if (m_TerrainNaniteTessRasterCompute == null)
            {
                ComputeShader loaded = PipelineResourceManager.Get<VividRPCoreResources>()?.TerrainNaniteTessRasterCompute;
                if (loaded != null)
                {
                    m_TerrainNaniteTessRasterCompute = loaded;
                    m_TerrainNaniteTessRasterKernel = FindOptionalKernel(
                        m_TerrainNaniteTessRasterCompute,
                        VividSlabProgramDescriptor.DefaultTessRasterKernelName);
                    m_SupportsTerrainNaniteTessRaster = m_TerrainNaniteTessRasterKernel >= 0
                        && m_TerrainNaniteTessRasterCompute.IsSupported(m_TerrainNaniteTessRasterKernel);
                    m_TerrainTessRasterVtKeyword = default;
                    m_TerrainTessRasterVtKeywordSpace = default;
                    m_TerrainTessRasterDebugMicroTriKeyword = default;
                    m_TerrainTessRasterDebugMicroTriKeywordSpace = default;
                }
            }

            tessRasterCs = m_TerrainNaniteTessRasterCompute;
            kernel = -1;
            if (!m_SupportsTerrainNaniteTessRaster || tessRasterCs == null)
                return false;

            system?.ConfigureTextureBackendKeyword(
                tessRasterCs,
                ref m_TerrainTessRasterVtKeyword,
                ref m_TerrainTessRasterVtKeywordSpace);
            kernel = m_TerrainNaniteTessRasterKernel;
            return true;
        }

        private void ImportMeshShaderSceneBuffers(VividGPUDrivenSystem system)
        {
            VividGPUDrivenBufferSet buffers = system?.BufferSet;
            if (buffers == null)
                return;

            ImportMeshShaderSceneBuffer(buffers.InstanceDataBuffer);
            ImportMeshShaderSceneBuffer(buffers.MeshletsBuffer);
            ImportMeshShaderSceneBuffer(buffers.SharedVertexBuffer);
            ImportMeshShaderSceneBuffer(buffers.SharedIndexBuffer);
        }

        private void ImportMeshShaderSceneBuffer(GraphicsBuffer buffer)
        {
            if (buffer != null)
                PassRecorder.ImportBufferForPass(this, buffer, AccessFlags.Read);
        }

        private bool CanGenerateCurrentOccluderDepthPyramid(VividGPUDrivenSystem system)
        {
            return m_OcclusionCullingEnabled
                && !m_OcclusionObservationMode
                && system != null
                && m_OccluderDepthPyramidCompute != null
                && m_CopyOccluderDepthKernel >= 0
                && m_DownsampleOccluderDepthKernel >= 0
                && m_SpdGlobalAtomicBuffer != null
                && m_CurrentOccluderDepthPyramid != null
                && m_Depth?.innerHandle.IsValid() == true;
        }

        private bool ExecuteOcclusionRecovery(
            CommandBuffer cmd,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            if (!m_OcclusionCullingEnabled
                || !m_OcclusionHistoryValid
                || system == null
                || m_MeshletCullingCompute == null
                || m_CurrentOccluderDepthPyramid == null
                || m_RecoveredMeshletRenderRequestsBuffer == null
                || m_RecoveredMeshletIndirectDrawArgsBuffer == null)
            {
                return false;
            }

            using (new ProfilingScope(cmd, s_OcclusionRecoverySampler))
            {
                system.BindGlobals(cmd);
                bool maskedSwEnabled = m_SoftwareRasterEnabled
                    && (m_UseSwRaster64
                        ? m_SupportsSwRasterMasked64
                        : (m_SwRasterMaskedDepthKernel >= 0 && m_SwRasterMaskedVisKernel >= 0))
                    && m_SwMaskedRecoveredMeshletRenderRequestsBuffer != null
                    && m_SwMaskedRecoveredMeshletCounterBuffer != null
                    && m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer != null;
                var softwareRasterParameters = m_SoftwareRasterEnabled
                    ? new VividGPUDrivenSoftwareRasterParameters(
                        true,
                        m_SwRasterMaxClusterPixels,
                        m_VisibilityViewProjectionMatrix,
                        m_SwRasterWidth,
                        m_SwRasterHeight,
                        m_ProjectionFlipSign,
                        maskedSwEnabled)
                    : default;
                if (!system.DispatchOcclusionRetest(
                        cmd,
                        m_MeshletCullingCompute,
                        m_CurrentOccluderDepthPyramid,
                        m_CurrentViewProjectionMatrix,
                        m_OccluderWidth,
                        m_OccluderHeight,
                        m_OccluderTextureWidth,
                        m_OccluderTextureHeight,
                        m_OccluderMipCount,
                        softwareRasterParameters))
                {
                    return false;
                }

                BindVisibilityTargets(cmd, clearTargets: false);
                DrawRendererListsAndSoftwareRaster(
                    cmd,
                    m_RecoveredMeshletRenderRequestsBuffer,
                    m_RecoveredMeshletIndirectDrawArgsBuffer,
                    m_SwRecoveredMeshletRenderRequestsBuffer,
                    m_SwRecoveredMeshletCounterBuffer,
                    m_SwRecoveredMeshletIndirectDispatchArgsBuffer,
                    m_SwMaskedRecoveredMeshletRenderRequestsBuffer,
                    m_SwMaskedRecoveredMeshletCounterBuffer,
                    m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer,
                    system,
                    virtualTextureReady,
                    virtualTextureBinding);
            }
            return true;
        }

        private void GenerateCurrentOccluderDepthPyramid(CommandBuffer cmd)
        {
            using (new ProfilingScope(cmd, s_BuildOccluderPyramidSampler))
            {
                using (new ProfilingScope(cmd, s_CopyOccluderDepthSampler))
                {
                    cmd.SetComputeTextureParam(
                        m_OccluderDepthPyramidCompute,
                        m_CopyOccluderDepthKernel,
                        VividGPUDrivenShaderIDs._InputDepth,
                        m_Depth.innerHandle);
                    cmd.SetComputeTextureParam(
                        m_OccluderDepthPyramidCompute,
                        m_CopyOccluderDepthKernel,
                        VividGPUDrivenShaderIDs._OccluderDepthPyramidDestination,
                        m_CurrentOccluderDepthPyramid,
                        0);
                    cmd.SetComputeVectorParam(
                        m_OccluderDepthPyramidCompute,
                        VividGPUDrivenShaderIDs._OccluderSourceSize,
                        new Vector4(m_OccluderWidth, m_OccluderHeight, 0.0f, 0.0f));
                    cmd.SetComputeVectorParam(
                        m_OccluderDepthPyramidCompute,
                        VividGPUDrivenShaderIDs._OccluderDestinationSize,
                        new Vector4(m_OccluderTextureWidth, m_OccluderTextureHeight, 0.0f, 0.0f));
                    cmd.DispatchCompute(
                        m_OccluderDepthPyramidCompute,
                        m_CopyOccluderDepthKernel,
                        CoreUtils.DivRoundUp(m_OccluderTextureWidth, 8),
                        CoreUtils.DivRoundUp(m_OccluderTextureHeight, 8),
                        1);
                }

                if (m_OccluderMipCount <= 1)
                    return;

                using (new ProfilingScope(cmd, s_SpdDownsampleOccluderSampler))
                {
                    int dispatchGroupCountX = CoreUtils.DivRoundUp(m_OccluderTextureWidth, SpdTileSize);
                    int dispatchGroupCountY = CoreUtils.DivRoundUp(m_OccluderTextureHeight, SpdTileSize);
                    cmd.SetComputeIntParam(m_OccluderDepthPyramidCompute, s_SpdMipsId, m_OccluderMipCount - 1);
                    cmd.SetComputeIntParam(
                        m_OccluderDepthPyramidCompute,
                        s_SpdNumWorkGroupsId,
                        dispatchGroupCountX * dispatchGroupCountY);
                    cmd.SetComputeVectorParam(m_OccluderDepthPyramidCompute, s_SpdWorkGroupOffsetId, Vector4.zero);
                    cmd.SetComputeBufferParam(
                        m_OccluderDepthPyramidCompute,
                        m_DownsampleOccluderDepthKernel,
                        s_SpdGlobalAtomicId,
                        m_SpdGlobalAtomicBuffer);
                    BindSpdMipTextureViews(
                        cmd,
                        m_OccluderDepthPyramidCompute,
                        m_DownsampleOccluderDepthKernel,
                        m_CurrentOccluderDepthPyramid,
                        m_OccluderMipCount);
                    cmd.DispatchCompute(
                        m_OccluderDepthPyramidCompute,
                        m_DownsampleOccluderDepthKernel,
                        dispatchGroupCountX,
                        dispatchGroupCountY,
                        1);
                }
            }
        }

        private void EnsureSpdGlobalAtomicBuffer()
        {
            const int stride = sizeof(uint) * SpdAtomicCounterCount;
            if (m_SpdGlobalAtomicBuffer != null
                && m_SpdGlobalAtomicBuffer.count == 1
                && m_SpdGlobalAtomicBuffer.stride == stride)
            {
                return;
            }

            m_SpdGlobalAtomicBuffer?.Dispose();
            m_SpdGlobalAtomicBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, stride);
            m_SpdGlobalAtomicBuffer.SetData(s_ZeroSpdAtomicCounterData);
        }

        private void ReleaseSpdGlobalAtomicBuffer()
        {
            m_SpdGlobalAtomicBuffer?.Dispose();
            m_SpdGlobalAtomicBuffer = null;
        }

        private static void BindSpdMipTextureViews(
            CommandBuffer cmd,
            ComputeShader computeShader,
            int kernelIndex,
            RTHandle depthPyramid,
            int mipCount)
        {
            if (cmd == null || computeShader == null || depthPyramid == null)
                return;

            int boundMipCount = Mathf.Clamp(mipCount, 1, SpdMipTextureCount);
            for (int shaderMipIndex = 0; shaderMipIndex < s_SpdMipTextureIds.Length; shaderMipIndex++)
            {
                int boundMipIndex = Mathf.Clamp(shaderMipIndex, 0, boundMipCount - 1);
                cmd.SetComputeTextureParam(
                    computeShader,
                    kernelIndex,
                    s_SpdMipTextureIds[shaderMipIndex],
                    depthPyramid,
                    boundMipIndex);
            }
        }

        private void DrawRendererLists(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            if (visibleMeshletRenderRequestsBuffer == null || indirectArgsBuffer == null)
                return;

            bool meshShaderRequested = m_RasterizationPath
                                       == VisibilityBufferRasterizationPath.ExperimentalMeshShader;
            bool compatibleTargets = !meshShaderRequested || HasMeshShaderCompatibleTargets();
            if (meshShaderRequested && !compatibleTargets)
            {
                LogMeshShaderFallback(
                    "The bound targets must use R32G32_UInt visibility, D32_SFloat depth, Tex2D, and no MSAA.");
            }

            bool useMeshShader = meshShaderRequested
                                 && system != null
                                 && compatibleTargets
                                 && TryEnsureMeshShaderObjects();

            int meshShaderDispatchCount = 0;
            using (new ProfilingScope(cmd, s_HardwareRasterProfilingSampler))
            {
                for (int rendererListIndex = 0; rendererListIndex < m_Materials.Length; rendererListIndex++)
                {
                    VividRendererListID batchKey = (VividRendererListID) rendererListIndex;
                    bool alphaTest = (batchKey & VividRendererListID.AlphaTest) != 0;
                    if (m_PrimitiveDrawSet?.IsBuilt == true)
                    {
                        if (!m_PrimitiveDrawSet.TryGetBucket(batchKey, out VividPrimitiveDrawBucket bucket)
                            || bucket.DrawCount == 0u)
                        {
                            continue;
                        }
                    }
                    else if (system != null && !system.IsMainViewRendererBatchActive(batchKey))
                    {
                        continue;
                    }

                    if (!virtualTextureReady && alphaTest)
                        continue;

                    if (useMeshShader
                        && !alphaTest
                        && TryAppendMeshShaderRendererList(
                            system,
                            batchKey,
                            rendererListIndex,
                            ref meshShaderDispatchCount))
                    {
                        continue;
                    }

                    Material material = m_Materials[rendererListIndex];
                    if (material == null)
                        continue;

                    FlushMeshShaderDispatchBatch(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        indirectArgsBuffer,
                        system,
                        virtualTextureReady,
                        virtualTextureBinding,
                        ref meshShaderDispatchCount);
                    DrawRendererListLegacy(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        indirectArgsBuffer,
                        system,
                        rendererListIndex,
                        virtualTextureReady,
                        virtualTextureBinding);
                }

                FlushMeshShaderDispatchBatch(
                    cmd,
                    visibleMeshletRenderRequestsBuffer,
                    indirectArgsBuffer,
                    system,
                    virtualTextureReady,
                    virtualTextureBinding,
                    ref meshShaderDispatchCount);

                // Fallback: if terrain Nanite Tessellation is allocated a dedicated bin but global
                // Nanite Tessellation compute is disabled/unavailable, draw the terrain bin via HW raster.
                if (system?.SceneData?.HasTerrainNaniteTessellation == true
                    && (!m_NaniteTessellationEnabled
                        || !TryResolveTerrainTessRasterKernel(system, out _, out _)))
                {
                    int terrainBinBase = system.SceneData.TerrainTessellationRasterBinBase;
                    int indirectCommandCount = indirectArgsBuffer.count / 4;
                    if (terrainBinBase >= (int)VividRendererListID.Count
                        && terrainBinBase + VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram
                            <= indirectCommandCount)
                    {
                        for (int cullSlot = 0; cullSlot < VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram; cullSlot++)
                        {
                            if (!IsMainViewCullSlotActive(system, cullSlot))
                                continue;

                            int materialIndex = cullSlot switch
                            {
                                1 => (int)VividRendererListID.CullFront,
                                2 => (int)VividRendererListID.CullOff,
                                _ => (int)VividRendererListID.Default,
                            };
                            DrawRendererListLegacyForBin(
                                cmd,
                                visibleMeshletRenderRequestsBuffer,
                                indirectArgsBuffer,
                                system,
                                materialIndex,
                                terrainBinBase + cullSlot,
                                virtualTextureReady,
                                virtualTextureBinding);
                        }
                    }
                }
            }

            if (system?.SceneData?.HasProgrammableVisibilityRasterPrograms() == true)
            {
                using (new ProfilingScope(cmd, s_ProgrammableSlabRasterProfilingSampler))
                {
                    DrawProgrammableSlabVisibilityLists(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        indirectArgsBuffer,
                        system,
                        virtualTextureReady,
                        virtualTextureBinding);
                }
            }
        }

        private void DrawProgrammableSlabVisibilityLists(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            IReadOnlyList<VividDynamicSlabProgramBinding> dynamicPrograms =
                system.SceneData.DynamicSlabPrograms;
            int indirectCommandCount = indirectArgsBuffer.count / 4;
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

                bool useDedicatedRasterBins =
                    binding.ProgrammableRasterBinBase >= (int)VividRendererListID.Count
                    && binding.ProgrammableRasterBinBase + VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram
                        <= indirectCommandCount;

                if (useDedicatedRasterBins)
                {
                    if (m_NaniteTessellationEnabled
                        && binding.Descriptor.SupportsNaniteTessellation
                        && TryResolveTessRasterKernel(binding.Descriptor, system, out _, out _))
                    {
                        // Handled in Phase 2 (DispatchNaniteTessellationCompute) + Phase 3 (SwMerge).
                        continue;
                    }

                    for (int cullSlot = 0; cullSlot < VividGPUDrivenSceneData.CullSlotsPerProgrammableRasterProgram; cullSlot++)
                    {
                        if (!IsMainViewCullSlotActive(system, cullSlot))
                            continue;

                        CullMode cullMode = GetCullModeFromSlot(cullSlot);
                        int rasterBinIndex = binding.ProgrammableRasterBinBase + cullSlot;
                        DrawProgrammableSlabBin(
                            cmd,
                            visibleMeshletRenderRequestsBuffer,
                            indirectArgsBuffer,
                            system,
                            in binding,
                            cullMode,
                            rasterBinIndex,
                            virtualTextureReady,
                            in virtualTextureBinding);
                    }
                    continue;
                }

                for (int rendererListIndex = 0; rendererListIndex < m_Materials.Length; rendererListIndex++)
                {
                    VividRendererListID batchKey = (VividRendererListID)rendererListIndex;
                    if (!IsMainViewBatchActive(system, batchKey))
                        continue;

                    DrawProgrammableSlabBin(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        indirectArgsBuffer,
                        system,
                        in binding,
                        GetCullMode(batchKey),
                        rendererListIndex,
                        virtualTextureReady,
                        in virtualTextureBinding);
                }
            }
        }

        private void DrawProgrammableSlabBin(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            in VividDynamicSlabProgramBinding binding,
            CullMode cullMode,
            int rasterBinIndex,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            Material material = GetOrCreateProgrammableSlabMaterial(
                binding.Descriptor,
                binding.RasterShader,
                cullMode,
                out int passIndex);
            if (material == null || passIndex < 0)
                return;

            system.ConfigureTextureBackendKeyword(material);

            m_DrawProperties.Clear();
            m_DrawProperties.SetBuffer(s_VisibleMeshletRenderRequestsId, visibleMeshletRenderRequestsBuffer);
            m_DrawProperties.SetBuffer(s_UnityIndirectDrawArgsId, indirectArgsBuffer);
            m_DrawProperties.SetInteger(s_UnityBaseCommandIdId, rasterBinIndex);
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

            int shellLayerCount = Mathf.Clamp(
                binding.Descriptor.ShellLayerCount,
                1,
                VividSlabProgramDescriptor.MaxSupportedShellLayerCount);
            float uniformShellStep = shellLayerCount > 1
                ? 1.0f / (shellLayerCount - 1)
                : 1.0f;

            // Outer-to-inner shell order lets hardware Early-Z reject inner shells
            // occluded by outer strands, matching VividFurShellRenderer.
            for (int shellIndex = shellLayerCount - 1; shellIndex >= 0; --shellIndex)
            {
                float uniformShellHeight = shellLayerCount > 1
                    ? (float)shellIndex / (shellLayerCount - 1)
                    : 0.0f;
                m_DrawProperties.SetVector(
                    s_SlabShellParamsId,
                    new Vector4(uniformShellHeight, uniformShellStep, shellIndex, shellLayerCount));

                cmd.DrawProceduralIndirect(
                    Matrix4x4.identity,
                    material,
                    passIndex,
                    MeshTopology.Triangles,
                    indirectArgsBuffer,
                    rasterBinIndex * IndirectDrawArgsByteStride,
                    m_DrawProperties);
            }
        }

        private bool IsMainViewBatchActive(VividGPUDrivenSystem system, VividRendererListID batchKey)
        {
            if (m_PrimitiveDrawSet?.IsBuilt == true)
            {
                return m_PrimitiveDrawSet.TryGetBucket(batchKey, out VividPrimitiveDrawBucket bucket)
                    && bucket.DrawCount > 0u;
            }

            return system == null || system.IsMainViewRendererBatchActive(batchKey);
        }

        private bool IsMainViewCullSlotActive(VividGPUDrivenSystem system, int cullSlot)
        {
            return cullSlot switch
            {
                0 => IsMainViewBatchActive(system, VividRendererListID.Default)
                     || IsMainViewBatchActive(system, VividRendererListID.AlphaTest),
                1 => IsMainViewBatchActive(system, VividRendererListID.CullFront)
                     || IsMainViewBatchActive(system, VividRendererListID.CullFront | VividRendererListID.AlphaTest),
                _ => IsMainViewBatchActive(system, VividRendererListID.CullOff)
                     || IsMainViewBatchActive(system, VividRendererListID.CullOff | VividRendererListID.AlphaTest)
                     || IsMainViewBatchActive(system, VividRendererListID.CullFront | VividRendererListID.CullOff)
                     || IsMainViewBatchActive(
                         system,
                         VividRendererListID.CullFront | VividRendererListID.CullOff | VividRendererListID.AlphaTest),
            };
        }

        private static CullMode GetCullModeFromSlot(int cullSlot)
        {
            return cullSlot switch
            {
                1 => CullMode.Front,
                2 => CullMode.Off,
                _ => CullMode.Back,
            };
        }

        private Material GetOrCreateProgrammableSlabMaterial(
            VividSlabProgramDescriptor descriptor,
            Shader rasterShader,
            CullMode cullMode,
            out int passIndex)
        {
            passIndex = -1;
            if (descriptor == null || rasterShader == null)
                return null;

            if (!m_ProgrammableSlabMaterials.TryGetValue(descriptor, out ProgrammableSlabMaterialCache cache))
            {
                cache = new ProgrammableSlabMaterialCache();
                m_ProgrammableSlabMaterials.Add(descriptor, cache);
            }

            int cullSlot = cullMode switch
            {
                CullMode.Off => 0,
                CullMode.Front => 1,
                _ => 2,
            };

            Material material = cache.CullMaterials[cullSlot];
            if (material == null || material.shader != rasterShader)
            {
                if (material != null)
                    CoreUtils.Destroy(material);
                material = CoreUtils.CreateEngineMaterial(rasterShader);
                material.SetFloat(s_CullId, (float)cullMode);
                cache.CullMaterials[cullSlot] = material;
                cache.VisibilityRasterPassIndex = material.FindPass("VividVisibilityRaster");
                cache.PassLookupAttempted = true;
            }
            else if (!cache.PassLookupAttempted)
            {
                cache.VisibilityRasterPassIndex = material.FindPass("VividVisibilityRaster");
                cache.PassLookupAttempted = true;
            }

            passIndex = cache.VisibilityRasterPassIndex;
            return material;
        }

        private void DisposeProgrammableSlabMaterials()
        {
            foreach (KeyValuePair<VividSlabProgramDescriptor, ProgrammableSlabMaterialCache> kvp in m_ProgrammableSlabMaterials)
            {
                ProgrammableSlabMaterialCache cache = kvp.Value;
                if (cache?.CullMaterials == null)
                    continue;
                for (int i = 0; i < cache.CullMaterials.Length; i++)
                {
                    if (cache.CullMaterials[i] != null)
                    {
                        CoreUtils.Destroy(cache.CullMaterials[i]);
                        cache.CullMaterials[i] = null;
                    }
                }
            }
            m_ProgrammableSlabMaterials.Clear();
        }

        private static void QueueMeshShaderStateBoundary(CommandBuffer cmd)
        {
            VividMeshShaderPlugin.QueueStateBoundary(cmd);
        }

        private bool TryAppendMeshShaderRendererList(
            VividGPUDrivenSystem system,
            VividRendererListID rendererListID,
            int rendererListIndex,
            ref int dispatchCount)
        {
            VividGPUDrivenBufferSet buffers = system?.BufferSet;
            VividMeshShaderObject shaderObject = ResolveMeshShaderObject(GetCullMode(rendererListID));
            if (buffers == null
                || shaderObject?.IsValid != true
                || dispatchCount >= m_MeshShaderDispatchBatch.Length)
            {
                return false;
            }

            m_MeshShaderDispatchBatch[dispatchCount++] =
                new VividMeshShaderDispatch(shaderObject, (uint)rendererListIndex);
            return true;
        }

        private void FlushMeshShaderDispatchBatch(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding,
            ref int dispatchCount)
        {
            if (dispatchCount == 0)
                return;

            VividGPUDrivenBufferSet buffers = system?.BufferSet;
            string error = null;
            bool queued = buffers != null && VividMeshShaderPlugin.TryQueueDispatchBatch(
                cmd,
                m_MeshShaderDispatchBatch,
                dispatchCount,
                visibleMeshletRenderRequestsBuffer,
                indirectArgsBuffer,
                buffers.InstanceDataBuffer,
                buffers.MeshletsBuffer,
                buffers.SharedVertexBuffer,
                buffers.SharedIndexBuffer,
                (uint)Mathf.Max(0, visibleMeshletRenderRequestsBuffer.count),
                m_VisibilityViewProjectionMatrix,
                out error);

            if (queued)
            {
                QueueMeshShaderStateBoundary(cmd);
            }
            else
            {
                LogMeshShaderFallback(buffers == null ? "GPU-driven buffers are unavailable." : error);
                for (int dispatchIndex = 0; dispatchIndex < dispatchCount; dispatchIndex++)
                {
                    DrawRendererListLegacy(
                        cmd,
                        visibleMeshletRenderRequestsBuffer,
                        indirectArgsBuffer,
                        system,
                        (int)m_MeshShaderDispatchBatch[dispatchIndex].RendererListIndex,
                        virtualTextureReady,
                        virtualTextureBinding);
                }
            }

            dispatchCount = 0;
        }

        private void DrawRendererListLegacy(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            int rendererListIndex,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            DrawRendererListLegacyForBin(
                cmd,
                visibleMeshletRenderRequestsBuffer,
                indirectArgsBuffer,
                system,
                rendererListIndex,
                rendererListIndex,
                virtualTextureReady,
                in virtualTextureBinding);
        }

        private void DrawRendererListLegacyForBin(
            CommandBuffer cmd,
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer indirectArgsBuffer,
            VividGPUDrivenSystem system,
            int materialIndex,
            int commandBinIndex,
            bool virtualTextureReady,
            in VirtualTextureSpaceBinding virtualTextureBinding)
        {
            Material material = m_Materials[materialIndex];
            if (material == null)
                return;

            m_DrawProperties.Clear();
            m_DrawProperties.SetBuffer(s_VisibleMeshletRenderRequestsId, visibleMeshletRenderRequestsBuffer);
            m_DrawProperties.SetBuffer(s_UnityIndirectDrawArgsId, indirectArgsBuffer);
            m_DrawProperties.SetInteger(s_UnityBaseCommandIdId, commandBinIndex);
            if (system?.UsesVirtualTexture == true && virtualTextureReady)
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

            cmd.DrawProceduralIndirect(
                Matrix4x4.identity,
                material,
                0,
                MeshTopology.Triangles,
                indirectArgsBuffer,
                commandBinIndex * IndirectDrawArgsByteStride,
                m_DrawProperties);
        }

        private bool TryEnsureMeshShaderObjects()
        {
            if (m_MeshShaderInitializationAttempted)
                return AreMeshShaderObjectsValid();

            m_MeshShaderInitializationAttempted = true;
            if (!VividMeshShaderPlugin.TryGetSupport(
                    out VividMeshShaderSupportStatus supportStatus,
                    out string supportError))
            {
                if (supportStatus is VividMeshShaderSupportStatus.Unknown
                    or VividMeshShaderSupportStatus.NoDevice)
                {
                    m_MeshShaderInitializationAttempted = false;
                }
                LogMeshShaderFallback(supportError);
                return false;
            }

            VividMeshShaderProgramAsset programAsset =
                Resources.Load<VividMeshShaderProgramAsset>(MeshShaderProgramResourcePath);
            if (programAsset == null)
            {
                LogMeshShaderFallback(
                    $"Could not load precompiled mesh-shader program "
                    + $"'{MeshShaderProgramResourcePath}'.");
                return false;
            }

            VividMeshShaderCompareFunction depthCompare = SystemInfo.usesReversedZBuffer
                ? VividMeshShaderCompareFunction.GreaterEqual
                : VividMeshShaderCompareFunction.LessEqual;
            VividMeshShaderCullMode[] cullModes =
            {
                VividMeshShaderCullMode.None,
                VividMeshShaderCullMode.Front,
                VividMeshShaderCullMode.Back,
            };

            for (int shaderIndex = 0; shaderIndex < cullModes.Length; shaderIndex++)
            {
                var renderState = new VividMeshShaderRenderState(cullModes[shaderIndex], depthCompare);
                if (VividMeshShaderObject.TryCreate(
                        programAsset,
                        renderState,
                        out VividMeshShaderObject shaderObject,
                        out string creationError))
                {
                    m_MeshShaderObjects[shaderIndex] = shaderObject;
                    continue;
                }

                DisposeMeshShaderObjects();
                m_MeshShaderInitializationAttempted = true;
                LogMeshShaderFallback(creationError);
                return false;
            }

            return true;
        }

        private bool AreMeshShaderObjectsValid()
        {
            for (int shaderIndex = 0; shaderIndex < m_MeshShaderObjects.Length; shaderIndex++)
            {
                if (m_MeshShaderObjects[shaderIndex]?.IsValid != true)
                    return false;
            }

            return true;
        }

        private VividMeshShaderObject ResolveMeshShaderObject(CullMode cullMode)
        {
            int shaderIndex = cullMode switch
            {
                CullMode.Off => 0,
                CullMode.Front => 1,
                _ => 2,
            };
            return m_MeshShaderObjects[shaderIndex];
        }

        private void DisposeMeshShaderObjects()
        {
            for (int shaderIndex = 0; shaderIndex < m_MeshShaderObjects.Length; shaderIndex++)
            {
                m_MeshShaderObjects[shaderIndex]?.Dispose();
                m_MeshShaderObjects[shaderIndex] = null;
            }

            m_MeshShaderInitializationAttempted = false;
            m_MeshShaderFailureLogged = false;
        }

        private void LogMeshShaderFallback(string reason)
        {
            if (m_MeshShaderFailureLogged)
                return;

            m_MeshShaderFailureLogged = true;
            Debug.LogWarning(
                $"[VividRP] Experimental VisibilityBuffer mesh-shader path is unavailable; "
                + $"falling back to DrawProceduralIndirect. {reason}");
        }

        private bool HasMeshShaderCompatibleTargets()
        {
            return HasMeshShaderCompatibleColorTarget(
                       m_VisibilityBuffer,
                       GraphicsFormat.R32G32_UInt)
                   && m_Depth?.desc != null
                   && m_Depth.desc.DepthBufferBits == DepthBits.Depth32
                   && GraphicsFormatUtility.GetDepthStencilFormat(32, 0)
                   == GraphicsFormat.D32_SFloat
                   && HasMeshShaderCompatibleTextureLayout(m_Depth.desc);
        }

        private static bool HasMeshShaderCompatibleColorTarget(
            RenderGraphTexture texture,
            GraphicsFormat format)
        {
            return texture?.desc != null
                   && texture.desc.ColorFormat == format
                   && HasMeshShaderCompatibleTextureLayout(texture.desc);
        }

        private static bool HasMeshShaderCompatibleTextureLayout(RenderGraphTextureDesc desc)
        {
            return desc.Dimension == TextureDimension.Tex2D
                   && desc.Slices == 1
                   && desc.MsaaSamples == MSAASamples.None;
        }

        private void BindVisibilityTargets(CommandBuffer cmd, bool clearTargets)
        {
            cmd.SetRenderTarget(m_VisibilityBuffer, m_Depth);
            if (!clearTargets)
                return;

            ClearFlag clearFlag = ClearFlag.None;
            if (m_VisibilityBuffer?.desc?.ClearBuffer == true)
                clearFlag |= ClearFlag.Color;
            if (m_Depth?.desc?.ClearBuffer == true)
                clearFlag |= ClearFlag.DepthStencil;
            if (clearFlag != ClearFlag.None)
                CoreUtils.ClearRenderTarget(cmd, clearFlag, m_VisibilityBuffer?.desc?.ClearColor ?? Color.clear);
        }

        private void ResetOcclusionFrameState()
        {
            m_OccluderDepthPyramidHistory = null;
            m_CurrentOccluderDepthPyramid = null;
            m_Camera = null;
            m_CurrentViewProjectionMatrix = Matrix4x4.identity;
            m_VisibilityViewProjectionMatrix = Matrix4x4.identity;
            m_ProjectionFlipSign = 1.0f;
            m_OccludedMeshletRenderRequestsBuffer = null;
            m_OccludedMeshletRenderRequestCounterBuffer = null;
            m_OccludedMeshletIndirectDispatchArgsBuffer = null;
            m_RecoveredMeshletRenderRequestsBuffer = null;
            m_RecoveredRendererListMeshletCountsBuffer = null;
            m_RecoveredMeshletIndirectDrawArgsBuffer = null;
            m_OccludedInstanceTasksBuffer = null;
            m_OccludedInstanceArgsBuffer = null;
            m_OccludedHierarchyNodeTasksBuffer = null;
            m_OccludedHierarchyNodeArgsBuffer = null;
            m_SwVisibleMeshletRenderRequestsBuffer = null;
            m_SwVisibleMeshletCounterBuffer = null;
            m_SwVisibleMeshletIndirectDispatchArgsBuffer = null;
            m_SwMaskedVisibleMeshletRenderRequestsBuffer = null;
            m_SwMaskedVisibleMeshletCounterBuffer = null;
            m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer = null;
            m_SwRecoveredMeshletRenderRequestsBuffer = null;
            m_SwRecoveredMeshletCounterBuffer = null;
            m_SwRecoveredMeshletIndirectDispatchArgsBuffer = null;
            m_SwMaskedRecoveredMeshletRenderRequestsBuffer = null;
            m_SwMaskedRecoveredMeshletCounterBuffer = null;
            m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer = null;
            m_OccluderWidth = 0;
            m_OccluderHeight = 0;
            m_OccluderTextureWidth = 0;
            m_OccluderTextureHeight = 0;
            m_OccluderMipCount = 0;
            m_SwRasterWidth = 0;
            m_SwRasterHeight = 0;
            m_SwRasterMaxClusterPixels = 0.0f;
            m_TessViewMatrix = Matrix4x4.identity;
            m_TessViewportWidth = 0;
            m_TessViewportHeight = 0;
            m_TessLODScale = 0.0f;
            m_TessNearPlane = 0.1f;
            m_TessIsOrtho = false;
            m_NaniteTessellationEnabled = false;
            m_TessellationPixelsPerEdge = VividGPUDrivenDefaults.TessellationPixelsPerEdge;
            m_MaxPatchSplitLevels = VividGPUDrivenDefaults.MaxPatchSplitLevels;
            m_OcclusionCullingEnabled = false;
            m_OcclusionHistoryValid = false;
            m_OcclusionObservationMode = false;
            m_SoftwareRasterEnabled = false;
            m_UseSwRaster64 = false;
        }

        private static void ConfigureMaterial(Material material, VividRendererListID rendererListID)
        {
            if (material == null)
                return;

            material.SetFloat(s_CullId, (float)GetCullMode(rendererListID));
            CoreUtils.SetKeyword(material, s_AlphaTestKeyword, (rendererListID & VividRendererListID.AlphaTest) != 0);
        }

        private static CullMode GetCullMode(VividRendererListID rendererListID)
        {
            if ((rendererListID & VividRendererListID.CullFront) != 0)
                return CullMode.Front;

            if ((rendererListID & VividRendererListID.CullOff) != 0)
                return CullMode.Off;

            return CullMode.Back;
        }

        private static void ResizePassOwnedTexture(
            RenderGraphTexture texture,
            RenderGraphTexture defaultTexture,
            int width,
            int height)
        {
            if (!ReferenceEquals(texture, defaultTexture) || texture?.desc == null)
                return;

            texture.desc.Width = width;
            texture.desc.Height = height;
        }

    }
}
