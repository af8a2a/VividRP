using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    // No-op RenderGraph compatibility shell preserving port contracts for existing .vrdg assets.
    public sealed class VolumetricMaxZPass : ComputePass, IAsyncComputeSupportedPass
    {
        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CameraDepth;

        [RenderGraphResource(Name = "VBufferMaxZ", Access = AccessFlags.Write)]
        private RenderGraphTexture m_VBufferMaxZ;

        [RenderGraphResource(Name = "VBufferMaxZ8x", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_VBufferMaxZ8x;

        [RenderGraphResource(Name = "VBufferMaxZFinalMask", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_VBufferMaxZFinalMask;

        public VolumetricMaxZPass()
        {
            profilingSampler = new ProfilingSampler(nameof(VolumetricMaxZPass));
            m_CameraDepth = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_CameraDepth.desc.FilterMode = FilterMode.Point;
            m_VBufferMaxZ = CreateVBufferMaxZTexture("VBufferMaxZ");
            m_VBufferMaxZ8x = CreateVBufferMaxZTexture("VBufferMaxZ8x");
            m_VBufferMaxZFinalMask = CreateVBufferMaxZTexture("VBufferMaxZFinalMask");
        }

        public override void Create()
        {
        }

        public override void Prepare(ContextContainer frameData)
        {
        }

        public override void Record(ComputePassContext context)
        {
        }

        public override void Dispose()
        {
        }

        internal static RenderGraphTexture CreateVBufferMaxZTexture(string name)
        {
            return new RenderGraphTexture
            {
                desc = new RenderGraphTextureDesc
                {
                    Width = 1,
                    Height = 1,
                    Slices = 1,
                    Dimension = TextureDimension.Tex2D,
                    ColorFormat = GraphicsFormat.R32_SFloat,
                    DepthBufferBits = DepthBits.None,
                    MsaaSamples = MSAASamples.None,
                    FilterMode = FilterMode.Point,
                    WrapMode = TextureWrapMode.Clamp,
                    ClearBuffer = false,
                    ClearColor = Color.clear,
                    EnableRandomWrite = true,
                    Name = name
                }
            };
        }
    }
}
