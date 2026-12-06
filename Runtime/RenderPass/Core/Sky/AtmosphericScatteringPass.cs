using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public sealed class AtmosphericScatteringPass : RasterPass
    {
        internal const string OpaqueAtmosphericScatteringPassName = "Opaque Atmospheric Scattering";

        [RenderGraphResource(Name = "Color", Access = AccessFlags.Read)]
        private RenderGraphTexture m_ColorInput;

        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "SkyTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture m_SkyTexture;

        [RenderGraphResource(Name = "VBufferLighting", Access = AccessFlags.Read)]
        private RenderGraphTexture m_VBufferLighting;

        [RenderGraphResource(
            Name = "OutputColor",
            Access = AccessFlags.Write,
            AttachmentIndex = 0,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_OutputTexture;

        private VividFogFrameData m_UeFogData;
        private VividFluidSmokeFrameData m_FluidSmokeData;

        public AtmosphericScatteringPass()
        {
            profilingSampler = new ProfilingSampler(OpaqueAtmosphericScatteringPassName);

            m_ColorInput = RenderGraphTexture.CreateInput("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_DepthTexture = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_DepthTexture.desc.FilterMode = FilterMode.Point;
            m_SkyTexture = CreateSkyTexture("SkyTexture");
            m_VBufferLighting = VolumetricDensityPass.CreateVBufferTexture("VBufferLighting");
            m_VBufferLighting.desc.ClearColor = new Color(0.0f, 0.0f, 0.0f, 1.0f);
            m_OutputTexture = RenderGraphTexture.CreateOutput("OutputColor", GraphicsFormat.R16G16B16A16_SFloat);
            m_OutputTexture.desc.ClearBuffer = false;
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            var skyData = frameData?.GetOrCreate<VividSkyData>();
            m_UeFogData = frameData != null && frameData.Contains<VividFogFrameData>()
                ? frameData.Get<VividFogFrameData>()
                : null;
            if ((m_UeFogData == null || !m_UeFogData.isActive) && frameData != null && SkyManager.PrepareFogFrame(frameData))
                m_UeFogData = frameData.Get<VividFogFrameData>();
            if (m_UeFogData != null && m_UeFogData.isActive && m_UeFogData.hasLocalFogVolumes && frameData != null)
            {
                var shadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
                VividRP.Runtime.VirtualShadowMap.VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData);
            }

            m_FluidSmokeData = frameData != null && VividFluidSmokeSceneRegistry.VolumeCount > 0
                ? frameData.GetOrCreate<VividFluidSmokeFrameData>()
                : null;

            SkyManager.ImportSpecularCubemap(m_SkyTexture, skyData);

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var colorInputDescriptor = m_ColorInput?.desc;
            var width = ResolveOutputWidth(
                cameraData.actualWidth,
                cameraData.pixelWidth,
                Screen.width,
                colorInputDescriptor);
            var height = ResolveOutputHeight(
                cameraData.actualHeight,
                cameraData.pixelHeight,
                Screen.height,
                colorInputDescriptor);
            ConfigureOutputTexture(width, height, colorInputDescriptor);
        }

        public override void Record(RasterPassContext context)
        {
            if (m_ColorInput?.innerHandle.IsValid() != true
                || m_OutputTexture?.innerHandle.IsValid() != true)
            {
                return;
            }

            var inputColor = m_ColorInput.innerHandle.ResolveTexture();
            if (inputColor == null)
                return;

            var depthTexture = m_DepthTexture?.innerHandle.IsValid() == true
                ? m_DepthTexture.innerHandle.ResolveTexture() ?? Texture2D.whiteTexture
                : Texture2D.whiteTexture;

            // UE 5.7.4 ExponentialHeightFog + LocalFogVolume + VolumetricFog composite.
            if (m_UeFogData != null && m_UeFogData.isActive && !m_UeFogData.hasRenderedCompositeThisFrame)
            {
                var ueMpb = context.renderGraphPool.GetTempMaterialPropertyBlock();
                SkyManager.RecordHeightFogCompositeCopy(context.cmd, m_UeFogData, inputColor, depthTexture, ueMpb);
            }
            else
            {
                // Passthrough copy preserves .vrdg graph output when no UE5 fog composite is pending.
                Blitter.BlitTexture(context.cmd, m_ColorInput.innerHandle, new Vector4(1.0f, 1.0f, 0.0f, 0.0f), 0.0f, false);
            }

            // UE 5.7.4 HeterogeneousVolumes smoke raster composite (hardware Blend One SrcAlpha).
            if (m_FluidSmokeData != null && m_FluidSmokeData.isActive && !m_FluidSmokeData.compositedThisFrame)
            {
                var hvMpb = context.renderGraphPool.GetTempMaterialPropertyBlock();
                VividHeterogeneousVolumeRenderer.RecordRasterComposite(context.cmd, m_FluidSmokeData, hvMpb);
            }
        }

        public override void Dispose()
        {
            m_UeFogData = null;
            m_FluidSmokeData = null;
        }

        private void ConfigureOutputTexture(int width, int height, RenderGraphTextureDesc sourceDescriptor)
        {
            if (m_OutputTexture?.desc == null)
                return;

            m_OutputTexture.desc.Width = width;
            m_OutputTexture.desc.Height = height;
            m_OutputTexture.desc.ColorFormat = sourceDescriptor != null && sourceDescriptor.ColorFormat != GraphicsFormat.None
                ? sourceDescriptor.ColorFormat
                : GraphicsFormat.R16G16B16A16_SFloat;
            m_OutputTexture.desc.DepthBufferBits = DepthBits.None;
            m_OutputTexture.desc.MsaaSamples = MSAASamples.None;
            m_OutputTexture.desc.FilterMode = sourceDescriptor?.FilterMode ?? FilterMode.Bilinear;
            m_OutputTexture.desc.WrapMode = sourceDescriptor?.WrapMode ?? TextureWrapMode.Clamp;
            m_OutputTexture.desc.ClearBuffer = false;
            m_OutputTexture.desc.UseMipMap = false;
            m_OutputTexture.desc.AutoGenerateMips = false;
            m_OutputTexture.desc.MipCount = 1;
            m_OutputTexture.desc.EnableRandomWrite = false;
            m_OutputTexture.desc.BindTextureMS = false;
            m_OutputTexture.desc.Dimension = sourceDescriptor?.Dimension ?? TextureDimension.Tex2D;
            m_OutputTexture.desc.Slices = Mathf.Max(1, sourceDescriptor?.Slices ?? 1);
            m_OutputTexture.desc.UseDynamicScale = sourceDescriptor?.UseDynamicScale ?? false;
            m_OutputTexture.desc.UseDynamicScaleExplicit = sourceDescriptor?.UseDynamicScaleExplicit ?? false;
            m_OutputTexture.desc.ScaleFactor = sourceDescriptor?.ScaleFactor ?? Vector2.one;
        }

        private static int ResolveOutputWidth(
            int actualCameraDimension,
            int cameraDimension,
            int screenDimension,
            RenderGraphTextureDesc descriptor)
        {
            if (descriptor.HasExplicitSize())
                return Mathf.Max(1, descriptor.Width);

            return CameraDimensionUtility.ResolveCameraDimension(
                actualCameraDimension,
                cameraDimension,
                screenDimension);
        }

        private static int ResolveOutputHeight(
            int actualCameraDimension,
            int cameraDimension,
            int screenDimension,
            RenderGraphTextureDesc descriptor)
        {
            if (descriptor.HasExplicitSize())
                return Mathf.Max(1, descriptor.Height);

            return CameraDimensionUtility.ResolveCameraDimension(
                actualCameraDimension,
                cameraDimension,
                screenDimension);
        }

        private static RenderGraphTexture CreateSkyTexture(string name)
        {
            return new RenderGraphTexture
            {
                desc = new RenderGraphTextureDesc
                {
                    Width = 1,
                    Height = 1,
                    Dimension = TextureDimension.Cube,
                    ColorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                    DepthBufferBits = DepthBits.None,
                    FilterMode = FilterMode.Trilinear,
                    WrapMode = TextureWrapMode.Clamp,
                    UseMipMap = true,
                    AutoGenerateMips = false,
                    Name = name
                }
            };
        }
    }
}
