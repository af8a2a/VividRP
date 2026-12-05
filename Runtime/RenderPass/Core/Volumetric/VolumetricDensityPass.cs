using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    public sealed class VolumetricDensityPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        public const string FogVolumeVoxelizeShaderTagName = "FogVolumeVoxelize";
        public const string VolumetricFogVFXShaderTagName = "VolumetricFogVFX";
        public const string VolumetricFogVFXOverdrawDebugShaderTagName = "VolumetricFogVFXOverdrawDebug";

        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CameraDepth;

        [RenderGraphResource(Name = "VBufferDensity", Access = AccessFlags.Write)]
        private RenderGraphTexture m_VBufferDensity;

        [RenderGraphResource(Name = "VBufferAnisotropy", Access = AccessFlags.Write)]
        private RenderGraphTexture m_VBufferAnisotropy;

        [RenderGraphResource(Name = "FogVolumeVFXRenderList", Access = AccessFlags.Read)]
        private readonly RenderGraphRenderList m_FogVolumeVFXRenderList;

        [RenderGraphResource(Name = "VolumeBounds", Access = AccessFlags.Read)]
        private readonly RenderGraphBuffer m_VolumeBounds;

        [RenderGraphResource(Name = "VolumetricVisibleGlobalIndices", Access = AccessFlags.Read)]
        private readonly RenderGraphBuffer m_VisibleGlobalIndices;

        [RenderGraphResource(Name = "VolumetricGlobalIndirectArgs", Access = AccessFlags.ReadWrite)]
        private readonly RenderGraphBuffer m_GlobalIndirectArgs;

        [RenderGraphResource(Name = "VolumetricGlobalIndirection", Access = AccessFlags.ReadWrite)]
        private readonly RenderGraphBuffer m_GlobalIndirection;

        [RenderGraphResource(Name = "VolumetricMaterialData", Access = AccessFlags.ReadWrite)]
        private readonly RenderGraphBuffer m_VolumetricMaterialData;

        private ContextContainer m_FrameData;
        private VividFogFrameData m_UeFogData;

        public VolumetricDensityPass()
        {
            profilingSampler = new ProfilingSampler(nameof(VolumetricDensityPass));
            m_CameraDepth = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_CameraDepth.desc.FilterMode = FilterMode.Point;
            m_VBufferDensity = CreateVBufferTexture("VBufferDensity");
            m_VBufferAnisotropy = CreateVBufferScalarTexture("VBufferAnisotropy");
            m_FogVolumeVFXRenderList = new RenderGraphRenderList
            {
                desc = new RenderGraphRenderListDesc
                {
                    ShaderTagNames = new[]
                    {
                        VolumetricFogVFXShaderTagName,
                        FogVolumeVoxelizeShaderTagName
                    },
                    RenderQueueRange = RenderGraphRenderQueueRange.All,
                    SortingCriteria = SortingCriteria.RendererPriority,
                    RendererConfiguration = PerObjectData.None,
                    ExcludeObjectMotionVectors = false
                }
            };
            m_VolumeBounds = RenderGraphBuffer.CreateStructured("VolumeBounds", 1, sizeof(uint));
            m_VisibleGlobalIndices = RenderGraphBuffer.CreateStructured("VolumetricVisibleGlobalIndices", 1, sizeof(uint));
            m_GlobalIndirectArgs = RenderGraphBuffer.CreateStructured("VolumetricGlobalIndirectArgs", 1, sizeof(uint));
            m_GlobalIndirection = RenderGraphBuffer.CreateStructured("VolumetricGlobalIndirection", 1, sizeof(uint));
            m_VolumetricMaterialData = RenderGraphBuffer.CreateStructured("VolumetricMaterialData", 1, sizeof(uint));
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var cameraWidth = CameraDimensionUtility.ResolveCameraDimension(
                cameraData.actualWidth,
                cameraData.pixelWidth,
                Screen.width);
            var cameraHeight = CameraDimensionUtility.ResolveCameraDimension(
                cameraData.actualHeight,
                cameraData.pixelHeight,
                Screen.height);

            m_FrameData = frameData;
            m_UeFogData = null;

            if (SkyManager.PrepareFogFrame(frameData))
            {
                m_UeFogData = frameData.Get<VividFogFrameData>();
                var shadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
                VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData);
            }

            ConfigureCameraDepthTexture(cameraWidth, cameraHeight);
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_UeFogData == null || !m_UeFogData.isActive)
                return;

            var ueCmd = context.GetNativeCommandBuffer();
            var depthTex = m_CameraDepth?.innerHandle.IsValid() == true
                ? m_CameraDepth.innerHandle.ResolveTexture()
                : null;
            SkyManager.DispatchLocalFogVolumeCulling(ueCmd, m_UeFogData, null);
            if (m_UeFogData.hasVolumetricFog)
                SkyManager.DispatchVolumetricFog(ueCmd, m_FrameData, m_UeFogData, depthTex);
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_UeFogData = null;
        }

        internal static RenderGraphTexture CreateVBufferTexture(string name)
        {
            return new RenderGraphTexture
            {
                desc = new RenderGraphTextureDesc
                {
                    Width = 1,
                    Height = 1,
                    Slices = 1,
                    Dimension = TextureDimension.Tex3D,
                    ColorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                    DepthBufferBits = DepthBits.None,
                    MsaaSamples = MSAASamples.None,
                    FilterMode = FilterMode.Bilinear,
                    WrapMode = TextureWrapMode.Clamp,
                    ClearBuffer = false,
                    ClearColor = Color.clear,
                    EnableRandomWrite = true,
                    Name = name
                }
            };
        }

        internal static RenderGraphTexture CreateVBufferScalarTexture(string name)
        {
            var texture = CreateVBufferTexture(name);
            texture.desc.ColorFormat = GraphicsFormat.R16_SFloat;
            return texture;
        }

        private void ConfigureCameraDepthTexture(int width, int height)
        {
            if (m_CameraDepth?.desc == null)
                return;

            m_CameraDepth.desc.Width = width;
            m_CameraDepth.desc.Height = height;
            m_CameraDepth.desc.DepthBufferBits = DepthBits.Depth32;
            m_CameraDepth.desc.ColorFormat = GraphicsFormat.None;
            m_CameraDepth.desc.FilterMode = FilterMode.Point;
            m_CameraDepth.desc.WrapMode = TextureWrapMode.Clamp;
            m_CameraDepth.desc.ClearBuffer = false;
        }
    }
}
