using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    // No-op RenderGraph compatibility shell preserving port contracts for existing .vrdg assets.
    // Volumetric fog lighting is executed by UE 5.7.4 VividFogSystem (VolumetricDensityPass / SkyInjectionPass).
    public sealed class VolumetricLightingPass : ComputePass, IAsyncComputeSupportedPass
    {
        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CameraDepth;

        [RenderGraphResource(Name = "DirectionalShadowTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DirectionalShadowTexture;

        [RenderGraphResource(Name = "CSMShadowAtlas", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CSMShadowAtlas;

        [RenderGraphResource(Name = "VBufferMaxZ", Access = AccessFlags.Read)]
        private RenderGraphTexture m_VBufferMaxZ;

        [RenderGraphResource(Name = "VBufferDensity", Access = AccessFlags.Read)]
        private RenderGraphTexture m_VBufferDensity;

        [RenderGraphResource(Name = "VBufferAnisotropy", Access = AccessFlags.Read)]
        private RenderGraphTexture m_VBufferAnisotropy;

        [RenderGraphResource(Name = "VBufferLighting", Access = AccessFlags.Write)]
        private RenderGraphTexture m_VBufferLighting;

        [RenderGraphResource(Name = "VBufferLightingFiltered", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_VBufferLightingFiltered;

        [RenderGraphResource(Name = "DirectionalLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_DirectionalLightBuffer;

        [RenderGraphResource(Name = "PunctualLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_PunctualLightBuffer;

        [RenderGraphResource(Name = "AreaLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_AreaLightBuffer;

        [RenderGraphResource(Name = "BigTileLightList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_BigTileLightListBuffer;

        [RenderGraphResource(Name = "BigTileVolumetricLightList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_BigTileVolumetricLightListBuffer;

        [RenderGraphResource(Name = "LayeredOffset", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredOffsetBuffer;

        [RenderGraphResource(Name = "LayeredLightList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredLightListBuffer;

        [RenderGraphResource(Name = "LogBaseBuffer", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LogBaseBuffer;

        public VolumetricLightingPass()
        {
            profilingSampler = new ProfilingSampler(nameof(VolumetricLightingPass));
            m_CameraDepth = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_CameraDepth.desc.FilterMode = FilterMode.Point;

            m_DirectionalShadowTexture = RenderGraphTexture.CreateColorTarget("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_DirectionalShadowTexture.desc.ClearBuffer = false;
            m_DirectionalShadowTexture.desc.FilterMode = FilterMode.Point;

            m_CSMShadowAtlas = RenderGraphTexture.CreateInput("CSMShadowAtlas", GraphicsFormat.None, DepthBits.Depth16);
            m_CSMShadowAtlas.desc.IsShadowMap = true;
            m_CSMShadowAtlas.desc.Dimension = TextureDimension.Tex2DArray;
            m_CSMShadowAtlas.desc.Slices = VividShadowData.MaxCascadeCount;

            m_VBufferMaxZ = VolumetricMaxZPass.CreateVBufferMaxZTexture("VBufferMaxZ");
            m_VBufferDensity = VolumetricDensityPass.CreateVBufferTexture("VBufferDensity");
            m_VBufferAnisotropy = VolumetricDensityPass.CreateVBufferScalarTexture("VBufferAnisotropy");
            m_VBufferLighting = VolumetricDensityPass.CreateVBufferTexture("VBufferLighting");
            m_VBufferLighting.desc.ClearColor = new Color(0.0f, 0.0f, 0.0f, 1.0f);
            m_VBufferLightingFiltered = VolumetricDensityPass.CreateVBufferTexture("VBufferLightingFiltered");

            m_DirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", 1, VividLightData.DirectionalLightData.Stride);
            m_PunctualLightBuffer = RenderGraphBuffer.CreateStructured("PunctualLights", 1, VividLightData.PunctualLightData.Stride);
            m_AreaLightBuffer = RenderGraphBuffer.CreateStructured("AreaLights", 1, VividLightData.AreaLightData.Stride);
            m_BigTileLightListBuffer = RenderGraphBuffer.CreateStructured("BigTileLightList", 1, sizeof(uint));
            m_BigTileVolumetricLightListBuffer = RenderGraphBuffer.CreateStructured("BigTileVolumetricLightList", 1, sizeof(uint));
            m_LayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", 1, sizeof(uint));
            m_LayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", 1, sizeof(uint));
            m_LogBaseBuffer = RenderGraphBuffer.CreateStructured("LogBaseBuffer", 1, sizeof(float));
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
    }
}
