using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Inverted-hull toon outline pass (LightMode = "VividToonOutline").
    /// Runs after <see cref="ToonCharacterForwardPass"/> so extruded outline depth never
    /// interferes with screen-space depth-offset Rim Light. When the optional MotionVectors
    /// attachment is wired, emits synchronized per-pixel outline motion vectors in a single
    /// MRT draw (preserving Stencil Bit 6/7 while updating Bit 5 ObjectMotionVector) to keep
    /// outlines ghost-free under TAA, TSR, FSR3, and DLSS.
    /// </summary>
    public sealed class ToonOutlinePass : UnsafePass, IAllowGlobalStateModificationPass
    {
        private static GlobalKeyword s_WriteMotionVectorsKeyword;
        private static bool s_KeywordInitialized;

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

        private readonly RenderGraphTexture m_LocalMotionVectorSentinel;
        private readonly RenderTargetIdentifier[] m_MrtTargets = new RenderTargetIdentifier[2];

        private int m_Width = 1;
        private int m_Height = 1;
        private Vector4 m_GlobalParams0;
        private Vector4 m_GlobalParams1;
        private Vector4 m_OutlineDistanceParams0;
        private Vector4 m_OutlineDistanceParams1;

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
        }

        public override void Create()
        {
            EnsureKeywordInitialized();
        }

        public override bool IsActive(ContextContainer frameData)
        {
            if (!EnableOutline)
                return false;

            VividToonRenderingVolume.ResolveGlobalParameters(
                out _, out _, out bool outlineEnabled, out _, out _, out _);
            return outlineEnabled;
        }

        public override void Prepare(ContextContainer frameData)
        {
            EnsureKeywordInitialized();

            var cameraData = frameData.Get<VividCameraData>();
            m_Width = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualWidth ?? 0, cameraData?.pixelWidth ?? 0, Screen.width);
            m_Height = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualHeight ?? 0, cameraData?.pixelHeight ?? 0, Screen.height);

            VividToonRenderingVolume.ResolveGlobalParameters(
                out _, out _, out _, out _, out m_GlobalParams0, out m_GlobalParams1);
            VividToonRenderingVolume.ResolveOutlineDistanceParameters(
                out m_OutlineDistanceParams0, out m_OutlineDistanceParams1);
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

            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                nativeCmd.SetGlobalVector(
                    VividToonConstants.ToonScreenSizeId,
                    new Vector4(m_Width, m_Height, 1.0f / Mathf.Max(1, m_Width), 1.0f / Mathf.Max(1, m_Height)));
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams0Id, m_GlobalParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonGlobalParams1Id, m_GlobalParams1);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOutlineDistanceParams0Id, m_OutlineDistanceParams0);
                nativeCmd.SetGlobalVector(VividToonConstants.ToonOutlineDistanceParams1Id, m_OutlineDistanceParams1);

                bool writeMotionVectors = !ReferenceEquals(m_MotionVectorTexture, m_LocalMotionVectorSentinel)
                    && m_MotionVectorTexture != null
                    && m_MotionVectorTexture.innerHandle.IsValid();

                nativeCmd.SetKeyword(in s_WriteMotionVectorsKeyword, writeMotionVectors);

                if (writeMotionVectors)
                {
                    m_MrtTargets[0] = m_ColorTexture.innerHandle;
                    m_MrtTargets[1] = m_MotionVectorTexture.innerHandle;
                    nativeCmd.SetRenderTarget(m_MrtTargets, m_DepthTexture.innerHandle);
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
                    nativeCmd.DrawRendererList(m_RenderList);

                if (writeMotionVectors)
                    nativeCmd.SetKeyword(in s_WriteMotionVectorsKeyword, false);
            }
        }

        public override void Dispose()
        {
        }

        private static void EnsureKeywordInitialized()
        {
            if (s_KeywordInitialized)
                return;

            s_WriteMotionVectorsKeyword = GlobalKeyword.Create("VIVID_TOON_OUTLINE_MOTION_VECTORS");
            s_KeywordInitialized = true;
        }
    }
}
