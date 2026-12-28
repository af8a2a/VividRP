using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.ToonCharacter;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Route A dedicated forward shading pass for stylized / anime characters
    /// (LightMode = "VividToonForward"). Renders with ZTest Equal + ZWrite Off against
    /// VividRP's PreDepth buffer. Bits 6 and 7 together identify visible skin (64),
    /// other character surfaces (128) and bangs (192). In stencil mode the
    /// VividCharHairShadow / VividCharFaceShadow draws reuse the bound forward targets and lighting. Screen-space mode uses ToonBangDepth.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.ClusteredLightGridName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.OpaqueDepthTextureName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.ToonBangDepthName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.ClusteredDecalGridName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenDiffuseHistoryName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenDiffuseCoverageName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.VirtualShadowMapLocalMaskName, AccessFlags.Read, Optional = true)]
    public sealed class ToonCharacterForwardPass : UnsafePass,
        IAllowGlobalStateModificationPass,
        IRenderGraphPreparePass,
        IRenderGraphRecordingPass
    {
        public static bool EnableToonForward { get; set; } = true;

        [RenderGraphResource(
            Name = "RenderList",
            Access = AccessFlags.Read,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphRenderList m_RenderList;

        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTexture;

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.ReadWrite, IsDepthAttachment = true)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "DirectionalShadowTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DirectionalShadowTexture;

        [RenderGraphResource(Name = "RealtimeDiffuseGI", Access = AccessFlags.Read)]
        private RenderGraphTexture m_RealtimeDiffuseGI;

        [RenderGraphResource(Name = "DirectionalLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_DirectionalLightBuffer;

        [RenderGraphResource(Name = "PunctualLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_PunctualLightBuffer;

        [RenderGraphResource(Name = "AreaLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_AreaLightBuffer;

        [RenderGraphResource(Name = "ReflectionProbes", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_ReflectionProbeBuffer;

        [RenderGraphResource(Name = "LayeredOffset", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredOffsetBuffer;

        [RenderGraphResource(Name = "LayeredLightList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredLightListBuffer;

        [RenderGraphResource(Name = "LogBaseBuffer", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LogBaseBuffer;

        [RenderGraphResource(Name = "SkyIBLCubemap", Access = AccessFlags.Read)]
        private RenderGraphTexture m_SkyIBLCubemap;

        private readonly RenderGraphTexture m_LocalDirectionalShadow;
        private readonly RenderGraphTexture m_LocalRealtimeDiffuseGI;
        private readonly RenderGraphBuffer m_LocalDirectionalLightBuffer;
        private readonly RenderGraphBuffer m_LocalPunctualLightBuffer;
        private readonly RenderGraphBuffer m_LocalAreaLightBuffer;
        private readonly RenderGraphBuffer m_LocalReflectionProbeBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredOffsetBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredLightListBuffer;
        private readonly RenderGraphBuffer m_LocalLogBaseBuffer;
        private readonly VividForwardLightingBinder m_LightingBinder = new();

        private int m_Width = 1;
        private int m_Height = 1;
        private bool m_HasOpaqueDepth;
        private TextureHandle m_OpaqueDepthHandle;
        private bool m_HasBangDepth;
        private TextureHandle m_BangDepthHandle;
        private TextureHandle m_LumenDiffuseHistoryHandle;
        private TextureHandle m_LumenDiffuseCoverageHandle;
        private bool m_UseStencilBangShadow;
        private bool m_DrawStencilBangShadow;
        private static readonly ProfilingSampler s_BasePassSampler = new("VividCharBasePass");

        private readonly ToonBangProjection m_BangProjection = new();
        private Vector4 m_GlobalParams0;
        private Vector4 m_GlobalParams1;
        private Vector4 m_OutlineDistanceParams0;
        private Vector4 m_OutlineDistanceParams1;
        private VividClusteredDecalData m_ClusteredDecalData;
        private VividShadowData m_ShadowData;
        private VividLumenIndirectDiffuseFrameData m_LumenDiffuseData;
        private bool m_VsmWorldShadowPrepared;
        private TextureHandle m_VsmWorldPoolHandle;
        private VirtualShadowMapLocalMaskBinding m_VsmLocalMaskBinding;
        private Camera m_ActiveCamera;
        private int m_FrameIndex;

        public ToonCharacterForwardPass()
        {
            profilingSampler = new ProfilingSampler(nameof(ToonCharacterForwardPass));

            m_RenderList = new RenderGraphRenderList
            {
                desc = RenderGraphRenderListDesc.CreateOpaque(VividToonConstants.ForwardShaderTagName)
            };
            // Surface Ink needs the same previous transform and skin stream as the motion pass.
            m_RenderList.desc.RendererConfiguration = PerObjectData.LightProbe | PerObjectData.MotionVectors;

            m_ColorTexture = RenderGraphTexture.CreateColorTarget("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_DepthTexture = RenderGraphTexture.CreateDepthTarget("Depth", DepthBits.Depth32);

            m_LocalDirectionalShadow = RenderGraphTexture.CreateInput("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_DirectionalShadowTexture = m_LocalDirectionalShadow;

            m_LocalRealtimeDiffuseGI = RenderGraphTexture.CreateInput("RealtimeDiffuseGI", GraphicsFormat.R16G16B16A16_SFloat);
            m_LocalRealtimeDiffuseGI.desc.FilterMode = FilterMode.Bilinear;
            m_LocalRealtimeDiffuseGI.desc.WrapMode = TextureWrapMode.Clamp;
            m_RealtimeDiffuseGI = m_LocalRealtimeDiffuseGI;

            m_LocalDirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", VividLightData.DirectionalLightData.Stride);
            m_LocalPunctualLightBuffer = RenderGraphBuffer.CreateStructured("PunctualLights", VividLightData.PunctualLightData.Stride);
            m_LocalAreaLightBuffer = RenderGraphBuffer.CreateStructured("AreaLights", VividLightData.AreaLightData.Stride);
            m_LocalReflectionProbeBuffer = RenderGraphBuffer.CreateStructured("ReflectionProbes", VividLightData.ReflectionProbeData.Stride);
            m_LocalLayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", sizeof(uint) * 2);
            m_LocalLayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", sizeof(uint));
            m_LocalLogBaseBuffer = RenderGraphBuffer.CreateStructured("LogBaseBuffer", sizeof(float));

            m_DirectionalLightBuffer = m_LocalDirectionalLightBuffer;
            m_PunctualLightBuffer = m_LocalPunctualLightBuffer;
            m_AreaLightBuffer = m_LocalAreaLightBuffer;
            m_ReflectionProbeBuffer = m_LocalReflectionProbeBuffer;
            m_LayeredOffsetBuffer = m_LocalLayeredOffsetBuffer;
            m_LayeredLightListBuffer = m_LocalLayeredLightListBuffer;
            m_LogBaseBuffer = m_LocalLogBaseBuffer;

            m_SkyIBLCubemap = VividForwardLightingBinder.CreateSkyCubemapTexture("SkyIBLCubemap");
        }

        public override void Create()
        {
            m_LightingBinder.EnsureDummyBuffers();
        }

        public override bool IsActive(ContextContainer frameData)
        {
            if (!EnableToonForward)
                return false;

            VividToonRenderingVolume.ResolveGlobalParameters(
                out bool toonEnabled, out _, out _, out _, out _, out _);
            return toonEnabled;
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData.Get<VividCameraData>();
            var camera = cameraData?.camera;
            m_ActiveCamera = camera;
            m_FrameIndex = cameraData != null && cameraData.frameIndex >= 0 ? cameraData.frameIndex : Time.frameCount;

            m_Width = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualWidth ?? 0, cameraData?.pixelWidth ?? 0, Screen.width);
            m_Height = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualHeight ?? 0, cameraData?.pixelHeight ?? 0, Screen.height);

            VividToonRenderingVolume.ResolveGlobalParameters(
                out _, out bool bangEnabled, out _, out _, out m_GlobalParams0, out m_GlobalParams1);
            VividToonRenderingVolume.ResolveOutlineDistanceParameters(
                out m_OutlineDistanceParams0, out m_OutlineDistanceParams1);
            m_UseStencilBangShadow = VividToonRenderingVolume.GetActive()?.useStencilBangShadow.value == true;
            m_DrawStencilBangShadow = m_UseStencilBangShadow && bangEnabled
                && ToonBangDepthPass.EnableBangDepth && m_GlobalParams1.x > 0.0f;

            if (ReferenceEquals(m_DirectionalShadowTexture, m_LocalDirectionalShadow))
                PassRecorder.ImportTexture(m_LocalDirectionalShadow, RenderGraphDummyTextures.White2D);
            if (ReferenceEquals(m_RealtimeDiffuseGI, m_LocalRealtimeDiffuseGI))
                PassRecorder.ImportTexture(m_LocalRealtimeDiffuseGI, RenderGraphDummyTextures.Black2D);

            m_LightingBinder.Prepare(
                this,
                frameData,
                camera,
                m_Width,
                m_Height,
                m_SkyIBLCubemap,
                m_DirectionalLightBuffer,
                m_LocalDirectionalLightBuffer,
                m_ReflectionProbeBuffer,
                m_LocalReflectionProbeBuffer,
                m_LayeredOffsetBuffer,
                m_LocalLayeredOffsetBuffer,
                m_LayeredLightListBuffer,
                m_LocalLayeredLightListBuffer);

            m_ClusteredDecalData = frameData.Contains<VividClusteredDecalData>()
                ? frameData.Get<VividClusteredDecalData>()
                : null;
            if (m_ClusteredDecalData != null && m_ClusteredDecalData.HasValidBuffers)
            {
                PassRecorder.ImportBufferForPass(this, m_ClusteredDecalData.decalInstances, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, m_ClusteredDecalData.decalMaterials, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, m_ClusteredDecalData.decalClusterOffset, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, m_ClusteredDecalData.decalClusterIndexList, AccessFlags.Read);
                if (m_ClusteredDecalData.decalLifetimes != null)
                    PassRecorder.ImportBufferForPass(this, m_ClusteredDecalData.decalLifetimes, AccessFlags.Read);
                if (m_ClusteredDecalData.logBaseBuffer != null)
                    PassRecorder.ImportBufferForPass(this, m_ClusteredDecalData.logBaseBuffer, AccessFlags.Read);
            }

            m_ShadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
            m_LumenDiffuseData = frameData.Contains<VividLumenIndirectDiffuseFrameData>()
                ? frameData.Get<VividLumenIndirectDiffuseFrameData>()
                : null;
            m_VsmWorldShadowPrepared = VirtualShadowMapWorldSampleBinding.PrepareForPass(
                this,
                m_ShadowData,
                out m_VsmWorldPoolHandle);
            VirtualShadowMapPrototypeRuntime.LocalShadowResolver.PrepareForGlobalPass(
                this,
                VirtualShadowMapPrototypeRuntime.LocalLightGrid,
                out m_VsmLocalMaskBinding);

            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;
            m_HasBangDepth = false;
            m_BangDepthHandle = default;
            m_LumenDiffuseHistoryHandle = default;
            m_LumenDiffuseCoverageHandle = default;
        }

        public void PrepareRenderGraph(ContextContainer frameData)
        {
            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;
            m_HasBangDepth = false;
            m_BangDepthHandle = default;
            m_LumenDiffuseHistoryHandle = default;
            m_LumenDiffuseCoverageHandle = default;

            if (!FrameResourceTable.TryGet(frameData, out var frameResources))
                return;

            m_HasOpaqueDepth = frameResources.UseTextureSlotForPass(
                this,
                FrameResourceSlots.OpaqueDepthTexture,
                AccessFlags.Read,
                out m_OpaqueDepthHandle);

            m_HasBangDepth = !m_UseStencilBangShadow && frameResources.UseTextureSlotForPass(
                this,
                FrameResourceSlots.ToonBangDepth,
                AccessFlags.Read,
                out m_BangDepthHandle);

            frameResources.UseTextureSlotForPass(
                this,
                FrameResourceSlots.LumenDiffuseHistory,
                AccessFlags.Read,
                out m_LumenDiffuseHistoryHandle);

            frameResources.UseTextureSlotForPass(
                this,
                FrameResourceSlots.LumenDiffuseCoverage,
                AccessFlags.Read,
                out m_LumenDiffuseCoverageHandle);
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

            var nativeCmd = context.GetNativeCommandBuffer();
            var defaultRes = context.renderGraphContext.defaultResources;

            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                bool hasShadow = !ReferenceEquals(m_DirectionalShadowTexture, m_LocalDirectionalShadow)
                    && m_DirectionalShadowTexture != null
                    && m_DirectionalShadowTexture.innerHandle.IsValid();
                var lumenDiffuse = m_LumenDiffuseData;
                bool hasRealtimeGI = !ReferenceEquals(m_RealtimeDiffuseGI, m_LocalRealtimeDiffuseGI)
                    && m_RealtimeDiffuseGI != null
                    && m_RealtimeDiffuseGI.innerHandle.IsValid()
                    && (!ReferenceEquals(lumenDiffuse?.DeclaredOutput, m_RealtimeDiffuseGI)
                        || ReferenceEquals(lumenDiffuse.Output, m_RealtimeDiffuseGI));
                bool hasOpaqueDepth = m_HasOpaqueDepth && m_OpaqueDepthHandle.IsValid();
                bool hasBangDepth = m_HasBangDepth && m_BangDepthHandle.IsValid();

                nativeCmd.SetGlobalVector(
                    VividToonConstants.ToonScreenSizeId,
                    new Vector4(m_Width, m_Height, 1.0f / Mathf.Max(1, m_Width), 1.0f / Mathf.Max(1, m_Height)));
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams0Id, m_GlobalParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams1Id, m_GlobalParams1);
                // Surface ink runs before the outline pass, including cameras where hulls are disabled.
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOutlineDistanceParams0Id, m_OutlineDistanceParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOutlineDistanceParams1Id, m_OutlineDistanceParams1);

                nativeCmd.SetGlobalTexture(
                    VividToonConstants.DirectionalShadowTextureId,
                    hasShadow ? (RenderTargetIdentifier)m_DirectionalShadowTexture.innerHandle : defaultRes.whiteTexture);
                bool directDiffuseHistory = hasRealtimeGI
                    && ReferenceEquals(lumenDiffuse?.Output, m_RealtimeDiffuseGI)
                    && m_LumenDiffuseHistoryHandle.IsValid()
                    && lumenDiffuse.DiffuseHistoryOutput == m_LumenDiffuseHistoryHandle
                    && m_LumenDiffuseCoverageHandle.IsValid()
                    && lumenDiffuse.DiffuseCoverageOutput == m_LumenDiffuseCoverageHandle;
                nativeCmd.SetGlobalTexture(
                    VividToonConstants.ToonRealtimeDiffuseGIId,
                    directDiffuseHistory ? (RenderTargetIdentifier)m_LumenDiffuseHistoryHandle
                        : hasRealtimeGI ? (RenderTargetIdentifier)m_RealtimeDiffuseGI.innerHandle : defaultRes.blackTexture);
                nativeCmd.SetGlobalTexture(
                    VividToonConstants.ToonRealtimeDiffuseGICoverageId,
                    directDiffuseHistory ? (RenderTargetIdentifier)m_LumenDiffuseCoverageHandle : defaultRes.blackTexture);
                nativeCmd.SetGlobalInt(
                    VividToonConstants.ToonHasRealtimeDiffuseGIId,
                    directDiffuseHistory ? (lumenDiffuse.DiffuseHistoryPreExposed ? 3 : 2) : (hasRealtimeGI ? 1 : 0));
                nativeCmd.SetGlobalTexture(
                    VividToonConstants.OpaqueDepthTextureId,
                    hasOpaqueDepth ? (RenderTargetIdentifier)m_OpaqueDepthHandle : defaultRes.blackTexture);
                nativeCmd.SetGlobalInt(VividToonConstants.ToonHasOpaqueDepthId, hasOpaqueDepth ? 1 : 0);
                nativeCmd.SetGlobalTexture(
                    VividToonConstants.ToonBangDepthTextureId,
                    hasBangDepth ? (RenderTargetIdentifier)m_BangDepthHandle : defaultRes.blackTexture);
                nativeCmd.SetGlobalInt(VividToonConstants.ToonHasBangDepthId, hasBangDepth ? 1 : 0);

                m_LightingBinder.BindGlobal(
                    nativeCmd,
                    m_SkyIBLCubemap,
                    m_LocalDirectionalLightBuffer,
                    m_LocalReflectionProbeBuffer,
                    m_LocalLayeredOffsetBuffer,
                    m_LocalLayeredLightListBuffer);

                VividClusteredDecalGlobalBinder.BindActiveGlobals(nativeCmd, m_ClusteredDecalData, m_ActiveCamera);
                VirtualShadowMapWorldSampleBinding.BindGlobal(
                    nativeCmd,
                    m_ShadowData,
                    m_VsmWorldShadowPrepared,
                    m_VsmWorldPoolHandle);
                VirtualShadowMapLocalShadowResolver.BindGlobal(nativeCmd, in m_VsmLocalMaskBinding);

                CoreUtils.SetRenderTarget(
                    nativeCmd,
                    m_ColorTexture.innerHandle,
                    m_DepthTexture.innerHandle,
                    ClearFlag.None);

                bool hasRenderList = m_RenderList != null && m_RenderList.IsValid;
                bool hasFurRenderers = VividFurShellRenderUtility.HasActiveRenderers;
                if (hasRenderList || hasFurRenderers)
                {
                    using (new ProfilingScope(nativeCmd, s_BasePassSampler))
                    {
                        if (hasRenderList)
                            ToonOutlineTsrComparison.DrawToonList(context, nativeCmd, m_RenderList);
                        if (hasFurRenderers)
                            VividFurShellRenderUtility.DrawToonForward(nativeCmd, m_ActiveCamera, m_FrameIndex);
                    }
                    if (hasRenderList && m_DrawStencilBangShadow)
                        m_BangProjection.Draw(nativeCmd);
                }
            }
        }

        public void RecordGraph(RenderGraphRecordingContext context)
        {
            if (!m_DrawStencilBangShadow || context.PassResources == null)
            {
                context.RecordDefaultUnsafePass(this);
                return;
            }

            context.RecordUnsafePass(this, m_BangProjection.WithShadowLists(context.PassResources),
                context.PassDefinition, context.PassName);
        }

        public override void Dispose()
        {
            m_LightingBinder.Dispose();
            m_ClusteredDecalData = null;
            m_ShadowData = null;
            m_LumenDiffuseData = null;
            m_VsmWorldShadowPrepared = false;
            m_VsmWorldPoolHandle = default;
            m_VsmLocalMaskBinding = default;
            m_ActiveCamera = null;
            m_FrameIndex = 0;
            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;
            m_HasBangDepth = false;
            m_BangDepthHandle = default;
        }
    }
}
