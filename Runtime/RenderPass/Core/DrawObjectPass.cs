using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    public class DrawObjectPass : RasterPass, IDynamicPassResourceLayout, IAllowGlobalStateModificationPass, IRenderGraphPreparePass
    {
        public const int MaxColorAttachmentCount = 8;
        private static readonly int OpaqueDepthTextureId = Shader.PropertyToID("_OpaqueDepthTexture");

        private readonly RenderGraphTexture m_DefaultColorTarget;
        private readonly RenderGraphTexture m_DefaultDepthTarget;
        private readonly RenderGraphRenderList m_DefaultRenderList;
        private bool m_IsPassResourceLayoutDirty;
        private VividShadowData m_ShadowData;
        private bool m_VsmWorldSamplePrepared;
        private TextureHandle m_VsmWorldPoolHandle;
        private bool m_HasOpaqueDepth;
        private TextureHandle m_OpaqueDepthHandle;

        [RenderGraphResource(
            Name = "RenderList",
            Access = AccessFlags.Read,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphRenderList m_RenderList;

        [SerializeField]
        private RenderGraphRenderListDesc m_RenderListDesc = RenderGraphRenderListDesc.CreateOpaque();

        [RenderGraphResource(Name = "Color", Access = AccessFlags.Write, AttachmentIndex = 0, AllowWriteOnlyInput = true)]
        private RenderGraphTexture m_ColorTarget;

        [RenderGraphResource(Name = "Color", Access = AccessFlags.Write, AttachmentIndex = 1)]
        private readonly List<RenderGraphTexture> m_AdditionalColorTargets = new();

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.ReadWrite, IsDepthAttachment = true)]
        private RenderGraphTexture m_DepthTarget;

        public bool IsPassResourceLayoutDirty => m_IsPassResourceLayoutDirty;

        public DrawObjectPass()
        {
            m_RenderList = new RenderGraphRenderList
            {
                desc = m_RenderListDesc.Clone()
            };

            m_ColorTarget = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateColorTarget(1, 1, GraphicsFormat.R8G8B8A8_SRGB)
            };

            m_DepthTarget = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateDepthTarget(1, 1, DepthBits.Depth32)
            };

            m_DefaultColorTarget = m_ColorTarget;
            m_DefaultDepthTarget = m_DepthTarget;
            m_DefaultRenderList = m_RenderList;
        }

        public void ClearPassResourceLayoutDirty()
        {
            m_IsPassResourceLayoutDirty = false;
        }


        public void SetColorTarget(RenderGraphTexture colorTarget)
        {
            m_ColorTarget = colorTarget ?? throw new ArgumentNullException(nameof(colorTarget));
            MarkPassResourceLayoutDirty();
        }

        public void ResetColorTarget()
        {
            m_ColorTarget = m_DefaultColorTarget;
            MarkPassResourceLayoutDirty();
        }

        public void SetDepthTarget(RenderGraphTexture depthTarget)
        {
            m_DepthTarget = depthTarget ?? throw new ArgumentNullException(nameof(depthTarget));
            MarkPassResourceLayoutDirty();
        }

        public void ResetDepthTarget()
        {
            m_DepthTarget = m_DefaultDepthTarget;
            MarkPassResourceLayoutDirty();
        }

        public void SetColorTargets(params RenderGraphTexture[] colorTargets)
        {
            if (colorTargets == null || colorTargets.Length == 0)
            {
                m_ColorTarget = m_DefaultColorTarget;
                m_AdditionalColorTargets.Clear();
                MarkPassResourceLayoutDirty();
                return;
            }

            if (colorTargets.Length > MaxColorAttachmentCount)
                throw new InvalidOperationException($"Raster passes support up to {MaxColorAttachmentCount} color attachments.");

            if (colorTargets[0] == null)
                throw new ArgumentNullException(nameof(colorTargets), "Primary color target cannot be null.");

            m_ColorTarget = colorTargets[0];
            m_AdditionalColorTargets.Clear();

            for (var i = 1; i < colorTargets.Length; i++)
            {
                if (colorTargets[i] == null)
                    throw new ArgumentNullException(nameof(colorTargets), $"Color target at index {i} cannot be null.");

                m_AdditionalColorTargets.Add(colorTargets[i]);
            }

            MarkPassResourceLayoutDirty();
        }

        public void AddColorTarget(RenderGraphTexture colorTarget)
        {
            if (colorTarget == null)
                throw new ArgumentNullException(nameof(colorTarget));

            if (1 + m_AdditionalColorTargets.Count >= MaxColorAttachmentCount)
                throw new InvalidOperationException($"Raster passes support up to {MaxColorAttachmentCount} color attachments.");

            m_AdditionalColorTargets.Add(colorTarget);
            MarkPassResourceLayoutDirty();
        }

        public bool RemoveColorTarget(RenderGraphTexture colorTarget)
        {
            if (colorTarget == null)
                return false;

            var removed = m_AdditionalColorTargets.Remove(colorTarget);
            if (removed)
                MarkPassResourceLayoutDirty();

            return removed;
        }

        public void ClearAdditionalColorTargets()
        {
            if (m_AdditionalColorTargets.Count == 0)
                return;

            m_AdditionalColorTargets.Clear();
            MarkPassResourceLayoutDirty();
        }

        public override void Create()
        {
            if (ReferenceEquals(m_RenderList, m_DefaultRenderList))
            {
                m_RenderList.desc = m_RenderListDesc != null
                    ? m_RenderListDesc.Clone()
                    : RenderGraphRenderListDesc.CreateOpaque();
            }
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData.Get<VividCameraData>();
            var width = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
            var height = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;

            if (width <= 0)
                width = Mathf.Max(1, Screen.width);

            if (height <= 0)
                height = Mathf.Max(1, Screen.height);

            if (ReferenceEquals(m_ColorTarget, m_DefaultColorTarget) && m_ColorTarget?.desc != null)
            {
                m_ColorTarget.desc.Width = width;
                m_ColorTarget.desc.Height = height;
            }

            if (ReferenceEquals(m_DepthTarget, m_DefaultDepthTarget) && m_DepthTarget?.desc != null)
            {
                m_DepthTarget.desc.Width = width;
                m_DepthTarget.desc.Height = height;
            }

            m_ShadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
            m_VsmWorldSamplePrepared = VirtualShadowMapWorldSampleBinding.PrepareForPass(
                this,
                m_ShadowData,
                out m_VsmWorldPoolHandle);
            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;
        }

        public void PrepareRenderGraph(ContextContainer frameData)
        {
            m_HasOpaqueDepth = false;
            m_OpaqueDepthHandle = default;

            if (m_RenderList?.desc != null
                && m_RenderList.desc.RenderQueueRange != RenderGraphRenderQueueRange.Opaque
                && FrameResourceTable.TryGet(frameData, out var frameResources))
            {
                m_HasOpaqueDepth = frameResources.UseTextureSlotForPass(
                    this,
                    FrameResourceSlots.OpaqueDepthTexture,
                    AccessFlags.Read,
                    out m_OpaqueDepthHandle);
            }
        }

        public override void Record(RasterPassContext context)
        {
            if (m_RenderList == null || !m_RenderList.IsValid)
                return;

            VirtualShadowMapWorldSampleBinding.BindGlobal(
                context.cmd,
                m_ShadowData,
                m_VsmWorldSamplePrepared,
                m_VsmWorldPoolHandle);
            context.cmd.SetGlobalTexture(
                OpaqueDepthTextureId,
                m_HasOpaqueDepth && m_OpaqueDepthHandle.IsValid()
                    ? m_OpaqueDepthHandle
                    : context.renderGraphContext.defaultResources.blackTexture);
            CoreUtils.DrawRendererList(context.cmd, m_RenderList);
        }

        public override void Dispose()
        {
        }

        private void MarkPassResourceLayoutDirty()
        {
            m_IsPassResourceLayoutDirty = true;
        }
    }
}
