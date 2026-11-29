using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    // Retired legacy CSM pass retained strictly as a zero-cost compatibility shim so
    // existing serialized RenderGraph (.vrdg) assets deserialize without missing-node errors.
    // VividRP uses VSMShadowPass as its sole directional and local shadow producer.
    public sealed class CSMShadowPass : ShadowCasterPass
    {
        [RenderGraphResource(Name = "CSMShadowAtlas", Access = AccessFlags.Write)]
        private RenderGraphTexture m_ShadowAtlas;

        internal RenderGraphTexture ShadowAtlasTexture => m_ShadowAtlas;

        // Preserved solely to keep legacy graph edges from VSMShadowPass -> CSMShadowPass valid.
        [RenderGraphResource(Name = "VSMPageTable", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_VSMPageTable = RenderGraphBuffer.CreateStructured("VSMPageTable", sizeof(uint));

        public CSMShadowPass() : base(nameof(CSMShadowPass))
        {
            m_ShadowAtlas = new RenderGraphTexture
            {
                desc = RenderGraphTextureDesc.CreateDepthTarget(1, 1, DepthBits.Depth16)
            };
            m_ShadowAtlas.desc.Name = "CSMShadowAtlas";
            m_ShadowAtlas.desc.ClearBuffer = false;
            m_ShadowAtlas.desc.ClearColor = Color.black;
            m_ShadowAtlas.desc.IsShadowMap = true;
            m_ShadowAtlas.desc.FilterMode = FilterMode.Bilinear;
            m_ShadowAtlas.desc.WrapMode = TextureWrapMode.Clamp;
            m_ShadowAtlas.desc.Dimension = TextureDimension.Tex2DArray;
            m_ShadowAtlas.desc.Slices = VividShadowData.MaxCascadeCount;
        }

        public override void Create()
        {
            // Retired: do not allocate conventional shadow caster materials.
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_IsActive = false;
            m_MeshletRenderingActive = false;
            m_ShadowAtlas.desc.Width = 1;
            m_ShadowAtlas.desc.Height = 1;
        }

        public override void Record(UnsafePassContext context)
        {
            // Retired no-op: VSMShadowPass produces all directional and local shadows.
        }
    }
}
