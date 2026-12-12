using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Hair-over-eye stylized transparency pass (LightMode = "VividToonEyeOverlay").
    /// Runs after <see cref="ToonCharacterForwardPass"/> and <see cref="ToonOutlinePass"/>.
    /// Shaders render with ZTest Greater + ZWrite Off + Stencil Equal 192 (visible bangs) + AlphaBlend
    /// and validate linear depth gap against pre-outline <see cref="FrameResourceSlots.OpaqueDepthTexture"/>
    /// so eyebrows / eyelashes / irises softly show through the character's own bangs while
    /// never bleeding through walls, foreground hands, or another character's bangs.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.OpaqueDepthTextureName, AccessFlags.Read, Optional = true)]
    public sealed class ToonEyeOverlayPass : UnsafePass,
        IAllowGlobalStateModificationPass,
        IRenderGraphPreparePass
    {
        public static bool EnableEyeOverlay { get; set; } = true;

        [RenderGraphResource(
            Name = "RenderList",
            Access = AccessFlags.Read,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphRenderList m_RenderList;

        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTexture;

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.ReadWrite, IsDepthAttachment = true)]
        private RenderGraphTexture m_DepthTexture;

        private int m_Width = 1;
        private int m_Height = 1;
        private bool m_HasOpaqueDepth;
        private TextureHandle m_OpaqueDepthHandle;
        private Vector4 m_GlobalParams0;
        private Vector4 m_GlobalParams1;
        private Vector4 m_OverlayLightColor = Vector4.one;

        public ToonEyeOverlayPass()
        {
            profilingSampler = new ProfilingSampler(nameof(ToonEyeOverlayPass));

            m_RenderList = new RenderGraphRenderList
            {
                desc = RenderGraphRenderListDesc.CreateOpaque(VividToonConstants.EyeOverlayShaderTagName)
            };

            m_ColorTexture = RenderGraphTexture.CreateColorTarget("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_DepthTexture = RenderGraphTexture.CreateDepthTarget("Depth", DepthBits.Depth32);
        }

        public override void Create()
        {
        }

        public override bool IsActive(ContextContainer frameData)
        {
            if (!EnableEyeOverlay)
                return false;

            VividToonRenderingVolume.ResolveGlobalParameters(
                out _, out _, out _, out bool eyeOverlayEnabled, out _, out _);
            return eyeOverlayEnabled;
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData.Get<VividCameraData>();
            m_Width = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualWidth ?? 0, cameraData?.pixelWidth ?? 0, Screen.width);
            m_Height = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualHeight ?? 0, cameraData?.pixelHeight ?? 0, Screen.height);

            VividToonRenderingVolume.ResolveGlobalParameters(
                out _, out _, out _, out _, out m_GlobalParams0, out m_GlobalParams1);

            m_OverlayLightColor = Vector4.one;
            if (frameData.Contains<VividLightData>())
            {
                var lightData = frameData.Get<VividLightData>();
                if (lightData != null && lightData.hasMainDirectionalLight)
                {
                    Vector3 c = lightData.mainDirectionalLight.color;
                    m_OverlayLightColor = new Vector4(Mathf.Max(c.x, 0.0f), Mathf.Max(c.y, 0.0f), Mathf.Max(c.z, 0.0f), 1.0f);
                }
            }

            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;
        }

        public void PrepareRenderGraph(ContextContainer frameData)
        {
            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;

            if (!FrameResourceTable.TryGet(frameData, out var frameResources))
                return;

            m_HasOpaqueDepth = frameResources.UseTextureSlotForPass(
                this,
                FrameResourceSlots.OpaqueDepthTexture,
                AccessFlags.Read,
                out m_OpaqueDepthHandle);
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
                bool hasOpaqueDepth = m_HasOpaqueDepth && m_OpaqueDepthHandle.IsValid();

                nativeCmd.SetGlobalVector(
                    VividToonConstants.ToonScreenSizeId,
                    new Vector4(m_Width, m_Height, 1.0f / Mathf.Max(1, m_Width), 1.0f / Mathf.Max(1, m_Height)));
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams0Id, m_GlobalParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams1Id, m_GlobalParams1);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOverlayLightColorId, m_OverlayLightColor);
                nativeCmd.SetGlobalTexture(
                    VividToonConstants.OpaqueDepthTextureId,
                    hasOpaqueDepth ? (RenderTargetIdentifier)m_OpaqueDepthHandle : defaultRes.blackTexture);
                nativeCmd.SetGlobalInt(VividToonConstants.ToonHasOpaqueDepthId, hasOpaqueDepth ? 1 : 0);

                CoreUtils.SetRenderTarget(
                    nativeCmd,
                    m_ColorTexture.innerHandle,
                    m_DepthTexture.innerHandle,
                    ClearFlag.None);

                if (m_RenderList != null && m_RenderList.IsValid)
                    nativeCmd.DrawRendererList(m_RenderList);
            }
        }

        public override void Dispose()
        {
            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;
        }
    }
}
