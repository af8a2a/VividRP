using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.ToonCharacter;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Inverted-hull toon outline pass (LightMode = "VividToonOutline") followed by the
    /// post-outline soft-alpha fringe pass (LightMode = "VividToonAlphaFringe").
    /// Running outlines first ensures extruded outline depth never interferes with
    /// screen-space depth-offset Rim Light in <see cref="ToonCharacterForwardPass"/>,
    /// while drawing soft-alpha fur/hair/lace fringes strictly AFTER outlines ensures
    /// foreground translucent tips blend cleanly over rear character outlines (matching
    /// GFL2's post-outline transparent pass) yet remain depth-occluded by closer foreground
    /// outlines. When the optional MotionVectors attachment is wired, outlines emit
    /// per-pixel motion vectors and, for Balanced TSR, a mask of moving thin hair before
    /// switching back to single-target Color + Depth for the fringe draw.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.ToonOutlineCoverageName, AccessFlags.Write, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.DebugViewOutputName, AccessFlags.Write, Optional = true)]
    public sealed class ToonOutlinePass : UnsafePass, IAllowGlobalStateModificationPass, IRenderGraphRecordingPass
    {
        private static GlobalKeyword s_WriteMotionVectorsKeyword;
        private static GlobalKeyword s_WriteOutlineCoverageKeyword;
        private static bool s_KeywordInitialized;
        private static readonly ProfilingSampler s_AlphaFringeBackSampler = new("VividCharAlphaFringeBack");
        private static readonly ProfilingSampler s_AlphaFringeSampler = new("VividCharAlphaFringe");

        public static bool EnableOutline { get; set; } = true;

        [RenderGraphResource(
            Name = "RenderList",
            Access = AccessFlags.Read,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphRenderList m_RenderList;

        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTexture;

        [RenderGraphResource(Name = "MotionVectors", Access = AccessFlags.ReadWrite, AttachmentIndex = 1)]
        private RenderGraphTexture m_MotionVectorTexture;

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.ReadWrite, IsDepthAttachment = true)]
        private RenderGraphTexture m_DepthTexture;

        private readonly ToonOutlineDebugViewPass m_OutlineDebug = new();
        private readonly RenderGraphTexture m_LocalMotionVectorSentinel;
        private readonly RenderTargetIdentifier[] m_MrtTargets = new RenderTargetIdentifier[2];
        private readonly RenderTargetIdentifier[] m_CoverageTargets = new RenderTargetIdentifier[3];
        private readonly VividForwardLightingBinder m_LightingBinder = new();
        private readonly RenderGraphBuffer m_LocalDirectionalLightBuffer;
        private readonly RenderGraphBuffer m_LocalReflectionProbeBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredOffsetBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredLightListBuffer;
        private readonly PassResourceEntry m_AlphaFringeBackEntry = CreateAlphaFringeList(VividToonConstants.AlphaFringeBackShaderTagName);
        private readonly PassResourceEntry m_AlphaFringeEntry = CreateAlphaFringeList(VividToonConstants.AlphaFringeShaderTagName);
        private readonly PassResource m_WithAlphaFringeResources = new();

        private int m_Width = 1;
        private int m_Height = 1;

        private readonly RenderGraphTexture m_CoverageTexture =
            RenderGraphTexture.CreateColorTarget("ToonOutlineCoverage", GraphicsFormat.R8_UNorm);
        private bool m_SupportsOutlineCoverage;
        private TextureHandle m_OutlineCoverage;
        private bool m_OutlineEnabled;
        private bool m_AlphaFringeEnabled;
        private Vector4 m_GlobalParams0;
        private Vector4 m_GlobalParams1;
        private Vector4 m_OutlineDistanceParams0;
        private Vector4 m_OutlineDistanceParams1;
        private VividShadowData m_ShadowData;
        private bool m_VsmWorldShadowPrepared;
        private TextureHandle m_VsmWorldPoolHandle;
        private VirtualShadowMapLocalMaskBinding m_VsmLocalMaskFallback;

        public ToonOutlinePass()
        {
            profilingSampler = new ProfilingSampler(nameof(ToonOutlinePass));

            m_RenderList = new RenderGraphRenderList
            {
                desc = RenderGraphRenderListDesc.CreateOpaque(VividToonConstants.OutlineShaderTagName)
            };
            // Required so SkinnedMeshRenderer feeds previous-frame positions on TEXCOORD4 and UNITY_PREV_MATRIX_M.
            m_RenderList.desc.RendererConfiguration = PerObjectData.MotionVectors;

            m_ColorTexture = RenderGraphTexture.CreateColorTarget("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_LocalMotionVectorSentinel = RenderGraphTexture.CreateColorTarget("MotionVectors", MotionVectorPass.MotionVectorFormat);
            m_LocalMotionVectorSentinel.desc.ClearBuffer = false;
            m_MotionVectorTexture = m_LocalMotionVectorSentinel;
            m_DepthTexture = RenderGraphTexture.CreateDepthTarget("Depth", DepthBits.Depth32);

            m_LocalDirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", VividLightData.DirectionalLightData.Stride);
            m_LocalReflectionProbeBuffer = RenderGraphBuffer.CreateStructured("ReflectionProbes", VividLightData.ReflectionProbeData.Stride);
            m_LocalLayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", sizeof(uint) * 2);
            m_LocalLayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", sizeof(uint));
        }

        public override void Create()
        {
            EnsureKeywordInitialized();
            m_LightingBinder.EnsureDummyBuffers();
            m_SupportsOutlineCoverage = SystemInfo.supportedRenderTargetCount >= 3
                && SystemInfo.IsFormatSupported(GraphicsFormat.R8_UNorm, GraphicsFormatUsage.Render)
                && SystemInfo.IsFormatSupported(GraphicsFormat.R8G8_UNorm, GraphicsFormatUsage.LoadStore);
            m_CoverageTexture.desc.ClearBuffer = true;
            m_CoverageTexture.desc.ClearColor = Color.clear;
            m_CoverageTexture.desc.FilterMode = FilterMode.Point;
            m_CoverageTexture.desc.WrapMode = TextureWrapMode.Clamp;
        }

        public override bool IsActive(ContextContainer frameData)
        {
            VividToonRenderingVolume.ResolveGlobalParameters(
                out bool toonEnabled, out _, out bool outlineEnabled, out _, out _, out _);
            bool runOutline = EnableOutline && outlineEnabled;
            bool runAlphaFringe = ToonCharacterForwardPass.EnableToonForward && toonEnabled;
            return runOutline || runAlphaFringe;
        }

        public override void Prepare(ContextContainer frameData)
        {
            EnsureKeywordInitialized();

            var cameraData = frameData.Get<VividCameraData>();
            var camera = cameraData?.camera;
            m_Width = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualWidth ?? 0, cameraData?.pixelWidth ?? 0, Screen.width);
            m_Height = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualHeight ?? 0, cameraData?.pixelHeight ?? 0, Screen.height);

            VividToonRenderingVolume.ResolveGlobalParameters(
                out bool toonEnabled, out _, out bool outlineEnabled, out _, out m_GlobalParams0, out m_GlobalParams1);
            VividToonRenderingVolume.ResolveOutlineDistanceParameters(
                out m_OutlineDistanceParams0, out m_OutlineDistanceParams1);

            m_OutlineEnabled = EnableOutline && outlineEnabled;
            m_AlphaFringeEnabled = ToonCharacterForwardPass.EnableToonForward && toonEnabled;

            // A per-camera transient. Only publish it when the outline owns its velocity;
            // leave the comparison camera on the unmodified hull reconstruction.
            m_OutlineCoverage = default;
            if (m_OutlineEnabled && m_SupportsOutlineCoverage && PassRecorder.HasActiveRenderGraph
                && m_MotionVectorTexture != null && !ReferenceEquals(m_MotionVectorTexture, m_LocalMotionVectorSentinel)
                && camera != null && cameraData.additionalData != null
                && cameraData.additionalData.tsrQuality == VividTsrQualityMode.Balanced
                && cameraData.toonOutlineComparison?.Reference != camera
                && frameData.Contains<VividAntialiasingData>()
                && frameData.Get<VividAntialiasingData>().effectiveMode == VividAntialiasingMode.TemporalSuperResolution)
            {
                m_CoverageTexture.Resize(m_Width, m_Height);
                TextureDesc desc = m_CoverageTexture.desc;
                m_OutlineCoverage = FrameResourceTable.GetOrCreate(frameData).CreateAndPublishTextureForPass(
                    this, FrameResourceSlots.ToonOutlineCoverage, in desc, AccessFlags.Write);
            }

            if (m_OutlineEnabled)
                m_OutlineDebug.Prepare(this, frameData, cameraData, m_Width, m_Height);

            if (m_OutlineEnabled || m_AlphaFringeEnabled)
            {
                m_LightingBinder.Prepare(
                    this,
                    frameData,
                    camera,
                    m_Width,
                    m_Height,
                    null,
                    m_LocalDirectionalLightBuffer,
                    m_LocalDirectionalLightBuffer,
                    m_LocalReflectionProbeBuffer,
                    m_LocalReflectionProbeBuffer,
                    m_LocalLayeredOffsetBuffer,
                    m_LocalLayeredOffsetBuffer,
                    m_LocalLayeredLightListBuffer,
                    m_LocalLayeredLightListBuffer);
            }

            if (m_AlphaFringeEnabled)
            {
                m_ShadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
                m_VsmWorldShadowPrepared = VirtualShadowMapWorldSampleBinding.PrepareForPass(
                    this,
                    m_ShadowData,
                    out m_VsmWorldPoolHandle);
                VirtualShadowMapPrototypeRuntime.LocalShadowResolver.PrepareDisabledGlobalFallback(
                    this,
                    out m_VsmLocalMaskFallback);
            }
            else
            {
                m_ShadowData = null;
                m_VsmWorldShadowPrepared = false;
                m_VsmWorldPoolHandle = default;
                m_VsmLocalMaskFallback = default;
            }
        }

        public void RecordGraph(RenderGraphRecordingContext context)
        {
            if (context.PassResources == null)
            {
                context.RecordDefaultUnsafePass(this);
                return;
            }

            PassResource resources = context.PassResources;
            if (m_OutlineEnabled && m_OutlineDebug.IsPrepared && m_RenderList?.desc != null)
                resources = m_OutlineDebug.WithLists(resources, m_RenderList);
            if (m_AlphaFringeEnabled)
                resources = WithAlphaFringeList(resources);

            if (ReferenceEquals(resources, context.PassResources))
            {
                context.RecordDefaultUnsafePass(this);
                return;
            }

            context.RecordUnsafePass(this, resources, context.PassDefinition, context.PassName);
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_ColorTexture == null
                || !m_ColorTexture.innerHandle.IsValid()
                || m_DepthTexture == null
                || !m_DepthTexture.innerHandle.IsValid())
            {
                return;
            }

            EnsureKeywordInitialized();
            var nativeCmd = context.GetNativeCommandBuffer();
            var defaultRes = context.renderGraphContext.defaultResources;

            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                nativeCmd.SetGlobalVector(
                    VividToonConstants.ToonScreenSizeId,
                    new Vector4(m_Width, m_Height, 1.0f / Mathf.Max(1, m_Width), 1.0f / Mathf.Max(1, m_Height)));
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams0Id, m_GlobalParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams1Id, m_GlobalParams1);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOutlineDistanceParams0Id, m_OutlineDistanceParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOutlineDistanceParams1Id, m_OutlineDistanceParams1);

                if (m_OutlineEnabled || m_AlphaFringeEnabled)
                {
                    m_LightingBinder.BindGlobal(
                        nativeCmd,
                        null,
                        m_LocalDirectionalLightBuffer,
                        m_LocalReflectionProbeBuffer,
                        m_LocalLayeredOffsetBuffer,
                        m_LocalLayeredLightListBuffer);
                }

                if (m_OutlineEnabled)
                {
                    bool writeMotionVectors = !ReferenceEquals(m_MotionVectorTexture, m_LocalMotionVectorSentinel)
                        && m_MotionVectorTexture != null
                        && m_MotionVectorTexture.innerHandle.IsValid();

                    bool writeCoverage = writeMotionVectors && m_OutlineCoverage.IsValid();
                    nativeCmd.SetKeyword(in s_WriteMotionVectorsKeyword, writeMotionVectors);
                    nativeCmd.SetKeyword(in s_WriteOutlineCoverageKeyword, writeCoverage);

                    if (writeMotionVectors)
                    {
                        var targets = writeCoverage ? m_CoverageTargets : m_MrtTargets;
                        targets[0] = m_ColorTexture.innerHandle;
                        targets[1] = m_MotionVectorTexture.innerHandle;
                        if (writeCoverage)
                            targets[2] = m_OutlineCoverage;
                        nativeCmd.SetRenderTarget(targets, m_DepthTexture.innerHandle);
                    }
                    else
                    {
                        CoreUtils.SetRenderTarget(
                            nativeCmd,
                            m_ColorTexture.innerHandle,
                            m_DepthTexture.innerHandle,
                            ClearFlag.None);
                    }

                    if (m_RenderList != null && m_RenderList.IsValid)
                        ToonOutlineTsrComparison.DrawToonList(context, nativeCmd, m_RenderList);

                    if (writeCoverage)
                        nativeCmd.SetKeyword(in s_WriteOutlineCoverageKeyword, false);
                    if (writeMotionVectors)
                        nativeCmd.SetKeyword(in s_WriteMotionVectorsKeyword, false);

                    if (m_OutlineDebug.IsPrepared)
                        m_OutlineDebug.Record(nativeCmd, context, m_DepthTexture.innerHandle);
                }

                bool hasAlphaFringeBack = m_AlphaFringeEnabled
                    && m_AlphaFringeBackEntry.RenderList != null
                    && m_AlphaFringeBackEntry.RenderList.IsValid;
                bool hasAlphaFringeFront = m_AlphaFringeEnabled
                    && m_AlphaFringeEntry.RenderList != null
                    && m_AlphaFringeEntry.RenderList.IsValid;

                if (hasAlphaFringeBack || hasAlphaFringeFront)
                {
                    // Re-bind single Color + Depth (never MRT MotionVectors; also recovers from OutlineDebug RT).
                    CoreUtils.SetRenderTarget(
                        nativeCmd,
                        m_ColorTexture.innerHandle,
                        m_DepthTexture.innerHandle,
                        ClearFlag.None);

                    // Bind safe defaults for screen-space passes intentionally bypassed by 3D Soft-Alpha Fringe / Translucent Overlays.
                    nativeCmd.SetGlobalTexture(VividToonConstants.DirectionalShadowTextureId, defaultRes.whiteTexture);
                    nativeCmd.SetGlobalTexture(VividToonConstants.ToonRealtimeDiffuseGIId, defaultRes.blackTexture);
                    nativeCmd.SetGlobalTexture(VividToonConstants.ToonRealtimeDiffuseGICoverageId, defaultRes.blackTexture);
                    nativeCmd.SetGlobalInt(VividToonConstants.ToonHasRealtimeDiffuseGIId, 0);
                    nativeCmd.SetGlobalTexture(VividToonConstants.OpaqueDepthTextureId, defaultRes.blackTexture);
                    nativeCmd.SetGlobalInt(VividToonConstants.ToonHasOpaqueDepthId, 0);
                    nativeCmd.SetGlobalTexture(VividToonConstants.ToonBangDepthTextureId, defaultRes.blackTexture);
                    nativeCmd.SetGlobalInt(VividToonConstants.ToonHasBangDepthId, 0);

                    VirtualShadowMapWorldSampleBinding.BindGlobal(
                        nativeCmd,
                        m_ShadowData,
                        m_VsmWorldShadowPrepared,
                        m_VsmWorldPoolHandle);
                    VirtualShadowMapLocalShadowResolver.BindGlobal(nativeCmd, in m_VsmLocalMaskFallback);

                    if (hasAlphaFringeBack)
                    {
                        using (new ProfilingScope(nativeCmd, s_AlphaFringeBackSampler))
                            nativeCmd.DrawRendererList(m_AlphaFringeBackEntry.RenderList);
                    }

                    if (hasAlphaFringeFront)
                    {
                        using (new ProfilingScope(nativeCmd, s_AlphaFringeSampler))
                            nativeCmd.DrawRendererList(m_AlphaFringeEntry.RenderList);
                    }
                }
            }
        }

        private static PassResourceEntry CreateAlphaFringeList(string shaderTagName)
        {
            var desc = RenderGraphRenderListDesc.CreateOpaque(shaderTagName);
            desc.SortingCriteria = SortingCriteria.CommonTransparent;
            desc.RendererConfiguration = PerObjectData.LightProbe;
            return new PassResourceEntry
            {
                Name = shaderTagName,
                ResourceType = PassResourceType.RenderList,
                Access = AccessFlags.Read,
                Descriptor = new RenderGraphRenderList { desc = desc },
            };
        }

        private PassResource WithAlphaFringeList(PassResource source)
        {
            int count = source.RenderLists.Length;
            if (m_WithAlphaFringeResources.RenderLists.Length != count + 2)
                m_WithAlphaFringeResources.RenderLists = new PassResourceEntry[count + 2];

            System.Array.Copy(source.RenderLists, m_WithAlphaFringeResources.RenderLists, count);
            m_WithAlphaFringeResources.RenderLists[count] = m_AlphaFringeBackEntry;
            m_WithAlphaFringeResources.RenderLists[count + 1] = m_AlphaFringeEntry;
            m_WithAlphaFringeResources.Textures = source.Textures;
            m_WithAlphaFringeResources.Buffers = source.Buffers;
            m_WithAlphaFringeResources.AccelerationStructures = source.AccelerationStructures;
            m_WithAlphaFringeResources.BypassRules = source.BypassRules;
            return m_WithAlphaFringeResources;
        }

        public override void Dispose()
        {
            m_LightingBinder.Dispose();
            m_ShadowData = null;
            m_VsmWorldShadowPrepared = false;
            m_VsmWorldPoolHandle = default;
            m_VsmLocalMaskFallback = default;
            m_OutlineCoverage = default;
            m_OutlineEnabled = false;
            m_AlphaFringeEnabled = false;
        }

        private static void EnsureKeywordInitialized()
        {
            if (s_KeywordInitialized)
                return;

            s_WriteMotionVectorsKeyword = GlobalKeyword.Create("VIVID_TOON_OUTLINE_MOTION_VECTORS");
            s_WriteOutlineCoverageKeyword = GlobalKeyword.Create("VIVID_TOON_OUTLINE_TSR_COVERAGE");
            s_KeywordInitialized = true;
        }
    }
}
