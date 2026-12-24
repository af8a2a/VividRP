using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum VisibilityBufferDebugVisualizationMode
    {
        Instance = 0,
        Cluster = 1,
        ClusterLOD = 2,
        Triangle = 3,
        Wireframe = 4,
        BarycentricCoordinates = 5,
    }

    public enum VisibilityBufferAttributeComparisonMode
    {
        Disabled = 0,
        Attributes0Error = 1,
    }

    public enum GPUDrivenDebugViewMode
    {
        None = 0,
        [InspectorName("Overview (4-Panel Strip)")]
        Overview = 1,
        [InspectorName("Meshlets (Clusters)")]
        Cluster = 2,
        [InspectorName("Cluster LOD Level")]
        ClusterLOD = 3,
        [InspectorName("Instances")]
        Instance = 4,
        [InspectorName("Triangles")]
        Triangle = 5,
        [InspectorName("Wireframe")]
        Wireframe = 6,
        [InspectorName("Barycentric Coordinates")]
        BarycentricCoordinates = 7,
        [InspectorName("Rasterizer Path (HW / Slab / SW / Tess)")]
        RasterizerPath = 8,
        [InspectorName("Nanite Tessellation")]
        NaniteTessellation = 9,
        [InspectorName("Triangle Density (Micro-Triangles)")]
        TriangleDensity = 10,
        [InspectorName("Material ID")]
        MaterialId = 11,
        [InspectorName("Slab Program")]
        SlabProgram = 12,
        [InspectorName("Cull Mode & Alpha Test")]
        CullModeAndAlphaTest = 13,
        [InspectorName("Occluder Depth Pyramid (HZB)")]
        OccluderDepthPyramid = 14,
        [InspectorName("Visibility Depth")]
        VisibilityDepth = 15,
    }

    // Diagnostic pass owned by VisibilityBufferPass so GPUDriven debug views work out of the box
    // without editing RenderGraph (.vrdg) assets. FinalBlit composites DebugViewOutput via DebugViewPresenter.
    internal sealed class GPUDrivenDebugViewPass
    {
        internal const string VisibilityBufferDebugShaderName = "Hidden/VividRP/VisibilityBufferDebug";
        internal static readonly ProfilingSampler Sampler = new(nameof(GPUDrivenDebugViewPass));

        private const int GPUDrivenDebugShaderPassIndex = 1;

        private static readonly int s_VisibilityBufferId = Shader.PropertyToID("_VisibilityBuffer");
        private static readonly int s_VisibilityBufferScaleBiasId = Shader.PropertyToID("_VisibilityBufferScaleBias");
        private static readonly int s_DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int s_DepthTextureScaleBiasId = Shader.PropertyToID("_DepthTextureScaleBias");
        private static readonly int s_OccluderDepthPyramidId = Shader.PropertyToID("_OccluderDepthPyramid");
        private static readonly int s_OccluderDepthPyramidParamsId = Shader.PropertyToID("_OccluderDepthPyramidParams");
        private static readonly int s_VisualizationModeId = Shader.PropertyToID("_VisualizationMode");
        private static readonly int s_DebugExposureId = Shader.PropertyToID("_DebugExposure");
        private static readonly int s_WireframeThicknessId = Shader.PropertyToID("_WireframeThickness");
        private static readonly int s_ViewportSizeId = Shader.PropertyToID("_GPUDrivenDebugViewportSize");
        private static readonly int s_SwParamsId = Shader.PropertyToID("_GPUDrivenDebugSwParams");
        private static readonly int s_ViewProjMatrixId = Shader.PropertyToID("_GPUDrivenDebugViewProjMatrix");
        private static readonly int s_RasterBinCountId = Shader.PropertyToID("_GPUDrivenDebugRasterBinCount");
        private static readonly int s_TessProgramMaskId = Shader.PropertyToID("_GPUDrivenDebugTessProgramMask");
        private static readonly int s_TessDebugMicroTri64BufferId = VividGPUDrivenShaderIDs._TessDebugMicroTri64Buffer;
        private static readonly int s_TessMicroTriEnabledId = VividGPUDrivenShaderIDs._GPUDrivenDebugTessMicroTriEnabled;

        private readonly RenderGraphTexture m_OutputDesc = CreateTarget("GPUDriven Debug View", GraphicsFormat.R8G8B8A8_UNorm);
        private readonly MaterialPropertyBlock m_PropertyBlock = new();
        private Material m_Material;
        private GraphicsBuffer m_DummyTessDebugMicroTri64Buffer;

        private static bool s_LastFrameReported;
        private static bool s_LastOcclusionActive;
        private static bool s_LastSwRasterActive;
        private static bool s_LastNaniteTessActive;
        private static bool s_LastMeshShaderActive;
        private static int s_LastHzbMipCount;

        internal int Width => m_OutputDesc.desc.Width;
        internal int Height => m_OutputDesc.desc.Height;
        internal GPUDrivenDebugViewMode Mode { get; private set; }
        internal bool NeedsTessMicroTriangleDebug =>
            Mode == GPUDrivenDebugViewMode.NaniteTessellation
            || Mode == GPUDrivenDebugViewMode.Triangle;

        internal static void ReportFrameCapabilities(
            bool occlusionActive,
            int hzbMipCount,
            bool swRasterActive,
            bool naniteTessActive,
            bool meshShaderActive)
        {
            s_LastFrameReported = true;
            s_LastOcclusionActive = occlusionActive;
            s_LastHzbMipCount = Mathf.Max(0, hzbMipCount);
            s_LastSwRasterActive = swRasterActive;
            s_LastNaniteTessActive = naniteTessActive;
            s_LastMeshShaderActive = meshShaderActive;
        }

        internal static int MaxHzbMipLevel => Mathf.Max(0, s_LastHzbMipCount - 1);

        internal static string GetRuntimeFeaturesSummary()
        {
            if (!s_LastFrameReported)
                return "Waiting for VisibilityBufferPass";

            string hzb = s_LastOcclusionActive ? $"On ({s_LastHzbMipCount} mips)" : "Off";
            string sw = s_LastSwRasterActive ? "On" : "Off";
            string tess = s_LastNaniteTessActive ? "On" : "Off";
            string hw = s_LastMeshShaderActive ? "MeshShader" : "DrawProcedural";
            return $"HW: {hw} | HZB: {hzb} | SW: {sw} | Tess: {tess}";
        }

        internal static bool IsOverview(GPUDrivenDebugViewMode mode) =>
            mode == GPUDrivenDebugViewMode.Overview;

        internal static Rect GetOverviewViewport(Rect viewport) =>
            new(viewport.x, viewport.y, viewport.width, viewport.height / 3f);

        internal static string ModeDescription(GPUDrivenDebugViewMode mode) => mode switch
        {
            GPUDrivenDebugViewMode.Overview =>
                "Left to right: Meshlets (Clusters), Cluster LOD, Rasterizer Path (HW/Slab/SW/Tess), Occluder HZB.",
            GPUDrivenDebugViewMode.Cluster =>
                "Unique hash color per visible meshlet (cluster).",
            GPUDrivenDebugViewMode.ClusterLOD =>
                "Finest to coarsest relative LOD: Green=LOD0 (finest), Cyan=LOD1, Blue=LOD2, Purple=LOD3, Orange=LOD4, Red=LOD5+.",
            GPUDrivenDebugViewMode.Instance =>
                "Unique hash color per GPUDriven draw instance (PrimitiveScene DrawSection).",
            GPUDrivenDebugViewMode.Triangle =>
                "Unique hash color per rasterized triangle (shows subdivided micro-triangles for Nanite Tessellation).",
            GPUDrivenDebugViewMode.Wireframe =>
                "Meshlet colors overlaid with screen-space triangle wireframe.",
            GPUDrivenDebugViewMode.BarycentricCoordinates =>
                "Reconstructed triangle barycentric weights (R=u, G=v, B=w).",
            GPUDrivenDebugViewMode.RasterizerPath =>
                "Blue=HW Fixed Opaque, Yellow=HW AlphaTest, Teal=MeshShader, Purple=HW Programmable Slab, Green=Compute SW Raster, Magenta=Nanite Tessellation.",
            GPUDrivenDebugViewMode.NaniteTessellation =>
                "Magenta/Orange per micro-triangle=Nanite Tessellated micro-triangles, Blue-Purple=Non-tessellated Programmable Slab, Gray=Fixed-Function. Stripes=Tessellation disabled.",
            GPUDrivenDebugViewMode.TriangleDensity =>
                "Projected triangle screen area: Red/White<1px², Orange=1-4px², Yellow=4-16px², Green=16-64px², Blue>64px².",
            GPUDrivenDebugViewMode.MaterialId =>
                "Unique hash color per resolved GPUDriven material index.",
            GPUDrivenDebugViewMode.SlabProgram =>
                "Gray=Legacy, SkyBlue=StandardSingleSlab, Cyan=DualMix, Teal=DualLayer, Vibrant Colors=Dynamic Slab ProgramID, Bright Red=Invalid.",
            GPUDrivenDebugViewMode.CullModeAndAlphaTest =>
                "Blue=Back Opaque, Cyan=Front Opaque (flipped), Green=Double-Sided Opaque, Yellow=Back AlphaTest, Orange=Front AlphaTest, Magenta=Double-Sided AlphaTest.",
            GPUDrivenDebugViewMode.OccluderDepthPyramid =>
                "Current frame HZB occluder depth pyramid at selected mip level. Stripes indicate occlusion culling is inactive.",
            GPUDrivenDebugViewMode.VisibilityDepth =>
                "Perceptually remapped visibility depth buffer (brighter = closer, black = sky/unwritten).",
            _ => "Select a GPUDriven debug view to inspect VisibilityBuffer, LOD, rasterization, and HZB directly without editing RenderGraph.",
        };

        internal void Create()
        {
            if (m_Material != null)
                return;

            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            var shader = resources?.VisibilityBufferDebugShader;
            shader ??= Shader.Find(VisibilityBufferDebugShaderName);
            if (shader == null)
            {
                Debug.LogWarning(
                    $"[VividRP] Could not find shader '{VisibilityBufferDebugShaderName}' for {nameof(GPUDrivenDebugViewPass)}.");
                return;
            }

            m_Material = CoreUtils.CreateEngineMaterial(shader);
        }

        internal void Prepare(
            IRenderPass owner,
            ContextContainer frameData,
            VividCameraData cameraData,
            int width,
            int height,
            GPUDrivenDebugViewMode mode)
        {
            Mode = GPUDrivenDebugViewMode.None;
            if (mode == GPUDrivenDebugViewMode.None
                || !PassRecorder.HasActiveRenderGraph
                || DebugPassCameraUtility.ShouldSkipExecution(cameraData)
                || m_Material == null)
            {
                return;
            }

            bool overview = IsOverview(mode);
            int outputWidth = overview ? CoreUtils.DivRoundUp(width, 4) * 4 : Mathf.Max(1, width);
            int outputHeight = overview ? CoreUtils.DivRoundUp(height, 3) : Mathf.Max(1, height);
            m_OutputDesc.Resize(outputWidth, outputHeight);
            TextureDesc outputTextureDesc = m_OutputDesc.desc;
            var handle = FrameResourceTable.GetOrCreate(frameData).CreateAndPublishTextureForPass(
                owner,
                FrameResourceSlots.DebugViewOutput,
                in outputTextureDesc,
                AccessFlags.Write);
            if (!handle.IsValid())
                return;

            Mode = mode;
            var data = frameData.GetOrCreate<VividDebugViewFrameData>();
            data.Category = DebugViewCategory.GPUDriven;
            data.Output = handle;
            data.IsOverview = overview;
            data.Produced = false;
        }

        internal void Record(
            CommandBuffer cmd,
            UnsafePassContext context,
            RenderGraphTexture visibilityBuffer,
            RenderGraphTexture depthTexture,
            RTHandle occluderDepthPyramid,
            int occluderWidth,
            int occluderHeight,
            int occluderTextureWidth,
            int occluderTextureHeight,
            int occluderMipCount,
            int visibilityWidth,
            int visibilityHeight,
            bool softwareRasterEnabled,
            float swRasterMaxClusterPixels,
            bool meshShaderActive,
            bool naniteTessellationEnabled,
            in Matrix4x4 visibilityViewProjectionMatrix,
            VividGPUDrivenSystem system,
            GraphicsBuffer tessDebugMicroTri64Buffer = null)
        {
            if (Mode == GPUDrivenDebugViewMode.None
                || m_Material == null
                || !context.TryGet<VividDebugViewFrameData>(out var debug)
                || debug.Category != DebugViewCategory.GPUDriven
                || !debug.Output.IsValid()
                || visibilityBuffer?.innerHandle.IsValid() != true)
            {
                return;
            }

            Texture visTex = visibilityBuffer.innerHandle.ResolveTexture();
            if (visTex == null)
                return;

            Texture depthTex = depthTexture?.innerHandle.IsValid() == true
                ? depthTexture.innerHandle.ResolveTexture()
                : null;
            depthTex ??= Texture2D.blackTexture;

            bool hasHzb = occluderDepthPyramid != null && occluderMipCount > 0;
            Texture hzbTex = hasHzb ? (Texture)occluderDepthPyramid : Texture2D.blackTexture;

            var settings = VividRenderingDebugDisplaySettings.Data;
            float exposure = settings != null ? settings.gpuDrivenDebugExposure : 0f;
            float wireframeThickness = settings != null
                ? settings.visibilityBufferWireframeThickness
                : VividRenderingDebugSettingsData.DefaultVisibilityBufferWireframeThickness;
            int requestedHzbMip = settings != null ? settings.gpuDrivenDebugHzbMip : 0;
            int clampedHzbMip = hasHzb ? Mathf.Clamp(requestedHzbMip, 0, occluderMipCount - 1) : 0;

            Vector4 hzbParams = hasHzb
                ? new Vector4(
                    1f,
                    clampedHzbMip,
                    occluderTextureWidth > 0 ? (float)occluderWidth / occluderTextureWidth : 1f,
                    occluderTextureHeight > 0 ? (float)occluderHeight / occluderTextureHeight : 1f)
                : Vector4.zero;

            int visW = Mathf.Max(1, visibilityWidth);
            int visH = Mathf.Max(1, visibilityHeight);
            Vector4 viewportSize = new(visW, visH, 1f / visW, 1f / visH);
            Vector4 swParams = new(
                softwareRasterEnabled ? 1f : 0f,
                softwareRasterEnabled ? swRasterMaxClusterPixels : 0f,
                meshShaderActive ? 1f : 0f,
                naniteTessellationEnabled ? 1f : 0f);

            Vector4 tessProgramMask = BuildTessellationProgramMask(system, naniteTessellationEnabled);
            int rasterBinCount = system?.SceneData != null
                ? Mathf.Max(system.SceneData.MainViewRasterBinCount, (int)VividRendererListID.Count)
                : (int)VividRendererListID.Count;

            using (new ProfilingScope(cmd, Sampler))
            {
                system?.BindGlobals(cmd);

                RTHandle outputHandle = debug.Output;
                cmd.SetRenderTarget(outputHandle);
                cmd.SetViewport(new Rect(0f, 0f, Width, Height));

                m_PropertyBlock.Clear();
                m_PropertyBlock.SetTexture(s_VisibilityBufferId, visTex);
                m_PropertyBlock.SetVector(s_VisibilityBufferScaleBiasId, visibilityBuffer.innerHandle.GetScaleBias());
                m_PropertyBlock.SetTexture(s_DepthTextureId, depthTex);
                m_PropertyBlock.SetVector(
                    s_DepthTextureScaleBiasId,
                    depthTexture?.innerHandle.IsValid() == true
                        ? depthTexture.innerHandle.GetScaleBias()
                        : new Vector4(1f, 1f, 0f, 0f));
                m_PropertyBlock.SetTexture(s_OccluderDepthPyramidId, hzbTex);
                m_PropertyBlock.SetVector(s_OccluderDepthPyramidParamsId, hzbParams);
                m_PropertyBlock.SetInt(s_VisualizationModeId, (int)Mode);
                m_PropertyBlock.SetFloat(s_DebugExposureId, exposure);
                m_PropertyBlock.SetFloat(s_WireframeThicknessId, wireframeThickness);
                m_PropertyBlock.SetVector(s_ViewportSizeId, viewportSize);
                m_PropertyBlock.SetVector(s_SwParamsId, swParams);
                m_PropertyBlock.SetMatrix(s_ViewProjMatrixId, visibilityViewProjectionMatrix);
                m_PropertyBlock.SetInt(s_RasterBinCountId, rasterBinCount);
                m_PropertyBlock.SetVector(s_TessProgramMaskId, tessProgramMask);
                bool hasMicroTriDebug = tessDebugMicroTri64Buffer != null && tessDebugMicroTri64Buffer.IsValid();
                GraphicsBuffer microTriBufferToBind = hasMicroTriDebug
                    ? tessDebugMicroTri64Buffer
                    : GetOrCreateDummyTessDebugBuffer();
                m_PropertyBlock.SetBuffer(s_TessDebugMicroTri64BufferId, microTriBufferToBind);
                m_PropertyBlock.SetInt(s_TessMicroTriEnabledId, hasMicroTriDebug ? 1 : 0);

                CoreUtils.DrawFullScreen(cmd, m_Material, m_PropertyBlock, GPUDrivenDebugShaderPassIndex);
                debug.Produced = true;
            }
        }

        private GraphicsBuffer GetOrCreateDummyTessDebugBuffer()
        {
            if (m_DummyTessDebugMicroTri64Buffer != null && m_DummyTessDebugMicroTri64Buffer.IsValid())
                return m_DummyTessDebugMicroTri64Buffer;

            m_DummyTessDebugMicroTri64Buffer?.Dispose();
            m_DummyTessDebugMicroTri64Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(ulong))
            {
                name = "GPUDrivenDebug_DummyTessMicroTri64",
            };
            return m_DummyTessDebugMicroTri64Buffer;
        }

        internal void Dispose()
        {
            if (m_Material != null)
            {
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }

            m_DummyTessDebugMicroTri64Buffer?.Dispose();
            m_DummyTessDebugMicroTri64Buffer = null;

            Mode = GPUDrivenDebugViewMode.None;
        }

        private static Vector4 BuildTessellationProgramMask(
            VividGPUDrivenSystem system,
            bool naniteTessellationEnabled)
        {
            if (!naniteTessellationEnabled || system?.SceneData == null)
                return Vector4.zero;

            IReadOnlyList<VividDynamicSlabProgramBinding> dynamicPrograms = system.SceneData.DynamicSlabPrograms;
            if (dynamicPrograms == null || dynamicPrograms.Count == 0)
                return Vector4.zero;

            uint w0 = 0u;
            uint w1 = 0u;
            uint w2 = 0u;
            uint w3 = 0u;
            for (int i = 0; i < dynamicPrograms.Count; i++)
            {
                VividDynamicSlabProgramBinding binding = dynamicPrograms[i];
                if (!binding.RequiresProgrammableVisibilityRaster
                    || binding.Descriptor == null
                    || !binding.Descriptor.SupportsNaniteTessellation
                    || binding.Descriptor.TessellationRasterComputeShader == null)
                {
                    continue;
                }

                int programId = (int)binding.ProgramID;
                if (programId < 0 || programId >= 96)
                    continue;

                // Pack 24 exact integer bits per float32 lane (0..16777215) to avoid NaN/subnormal bit patterns.
                int lane = programId / 24;
                uint bit = 1u << (programId % 24);
                switch (lane)
                {
                    case 0: w0 |= bit; break;
                    case 1: w1 |= bit; break;
                    case 2: w2 |= bit; break;
                    case 3: w3 |= bit; break;
                }
            }

            return new Vector4(w0, w1, w2, w3);
        }

        private static RenderGraphTexture CreateTarget(string name, GraphicsFormat format)
        {
            var result = RenderGraphTexture.CreateColorTarget(name, format);
            result.desc.ClearBuffer = false;
            result.desc.FilterMode = FilterMode.Point;
            result.desc.WrapMode = TextureWrapMode.Clamp;
            result.desc.UseMipMap = false;
            result.desc.AutoGenerateMips = false;
            result.desc.MipCount = 1;
            return result;
        }
    }
}
