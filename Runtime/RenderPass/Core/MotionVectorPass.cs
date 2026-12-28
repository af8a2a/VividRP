using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Serialization;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Runtime.RenderPass.Core
{
    [FrameResourceSlot(FrameResourceSlots.ObjectMotionDepthName, AccessFlags.Write)]
    public class MotionVectorPass : RasterPass, IRenderGraphPreparePass
    {
        internal const GraphicsFormat MotionVectorFormat = GraphicsFormat.R16G16_SFloat;
        internal const GraphicsFormat ObjectMotionDepthFormat = GraphicsFormat.R16_SFloat;
        internal const string CameraMotionVectorsShaderName = "Hidden/VividRP/CameraMotionVectors";
        internal const string ObjectMotionVectorFallbackShaderName = "Hidden/VividRP/ObjectMotionVectorFallback";
        internal const string MotionVectorsShaderTagName = "MotionVectors";
        internal const string ObjectMotionVectorFallbackShaderTagName = "ObjectMotionVectorFallback";
        internal const int ObjectMotionVectorStencilBit = 1 << 5;
        private const int CameraMotionVectorsPassIndex = 0;
        private const int CameraAndMeshletMotionVectorsPassIndex = 1;

        private static readonly string[] s_FallbackShaderTagNames =
        {
            "VividGBuffer",
            RenderGraphRenderListDesc.ForwardShaderTagName,
            RenderGraphRenderListDesc.DefaultUnlitShaderTagName,
        };

        private static readonly string[] s_MotionVectorShaderTagNames =
        {
            MotionVectorsShaderTagName,
        };

        private static readonly int CameraDepthTextureId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int StencilRefId = Shader.PropertyToID("_StencilRef");
        private static readonly int StencilMaskId = Shader.PropertyToID("_StencilMask");

        [RenderGraphResource(Name = "RenderList", Access = AccessFlags.Read)]
        private RenderGraphRenderList m_RenderList;

        [RenderGraphResource(Name = "FallbackRenderList", Access = AccessFlags.Read)]
        private RenderGraphRenderList m_FallbackRenderList;

        [FormerlySerializedAs("m_MotionVectorDepthTexture")]
        [RenderGraphResource(Name = "CameraDepthStencil", Access = AccessFlags.ReadWrite, IsDepthAttachment = true)]
        private RenderGraphTexture m_CameraDepthStencilTexture;


        [RenderGraphResource(Name = "MotionVectors", Access = AccessFlags.Write, AttachmentIndex = 0)]
        private RenderGraphTexture m_MotionVectorTexture;

        [RenderGraphResource(
            Name = "ObjectMotionDepth",
            Access = AccessFlags.Write,
            AttachmentIndex = 1,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_ObjectMotionDepthTexture;

        internal RenderGraphTexture ObjectMotionDepthTexture => m_ObjectMotionDepthTexture;

        private static readonly int MotionVisibilityId = Shader.PropertyToID("_MotionVisibility");
        private Material m_CameraMotionMaterial;
        private readonly MaterialPropertyBlock m_CameraInputs = new();
        private TextureHandle m_Visibility;
        private bool m_UseMeshletMotion;
        private Material m_ObjectMotionVectorFallbackMaterial;
        private Camera m_Camera;
        private int m_FrameIndex;
        private readonly string[] m_MotionVectorShaderTagNames;
        private readonly string[] m_FallbackShaderTagNames;

        public MotionVectorPass()
        {
            m_MotionVectorShaderTagNames = (string[])s_MotionVectorShaderTagNames.Clone();
            m_FallbackShaderTagNames = (string[])s_FallbackShaderTagNames.Clone();

            m_RenderList = new RenderGraphRenderList
            {
                desc = new RenderGraphRenderListDesc
                {
                    ShaderTagNames = m_MotionVectorShaderTagNames,
                    RenderQueueRange = RenderGraphRenderQueueRange.Opaque,
                    SortingCriteria = SortingCriteria.CommonOpaque,
                    RendererConfiguration = PerObjectData.MotionVectors,
                }
            };

            m_FallbackRenderList = new RenderGraphRenderList
            {
                desc = new RenderGraphRenderListDesc
                {
                    ShaderTagNames = m_FallbackShaderTagNames,
                    ExcludeObjectMotionVectors = true,
                    RenderQueueRange = RenderGraphRenderQueueRange.Opaque,
                    SortingCriteria = SortingCriteria.CommonOpaque,
                    RendererConfiguration = PerObjectData.MotionVectors,
                }
            };

            m_CameraDepthStencilTexture = RenderGraphTexture.CreateInput("CameraDepthStencil", GraphicsFormat.None, DepthBits.Depth32);
            m_MotionVectorTexture = RenderGraphTexture.CreateColorTarget("MotionVectors", MotionVectorPass.MotionVectorFormat);
            m_MotionVectorTexture.desc.ClearBuffer = true;
            m_MotionVectorTexture.desc.ClearColor = Color.clear;
            m_ObjectMotionDepthTexture = RenderGraphTexture.CreateColorTarget("ObjectMotionDepth", MotionVectorPass.ObjectMotionDepthFormat);
            m_ObjectMotionDepthTexture.desc.ClearBuffer = true;
            m_ObjectMotionDepthTexture.desc.ClearColor = Color.clear;
        }

        public override void Create()
        {
            EnsureMaterialsCreated();
        }

        public override void Prepare(ContextContainer frameData)
        {
            EnsureMaterialsCreated();

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            m_Camera = cameraData.camera;
            m_FrameIndex = cameraData.frameIndex >= 0 ? cameraData.frameIndex : Time.frameCount;
            VividCameraData.EnsureCameraDepthTextureMode(m_Camera);

            ConfigureRenderLists();
            ConfigureTargets(cameraData);
        }

        public void PrepareRenderGraph(ContextContainer frameData)
        {
            m_Visibility = default;
            m_UseMeshletMotion = false;
            if (!frameData.Contains<VividSdfReceiverFrameData>())
                return;
            var receiver = frameData.Get<VividSdfReceiverFrameData>();
            if (!ReferenceEquals(receiver.Depth, m_CameraDepthStencilTexture) || receiver.Visibility == null)
                return;

            var primitiveScene = VividGPUDrivenSystem.HasInstance
                ? VividGPUDrivenSystem.instance.PrimitiveScene
                : null;
            if (primitiveScene != null && !primitiveScene.HasMeshletMotionThisFrame)
                return;

            m_Visibility = receiver.Visibility.innerHandle;
            if (m_Visibility.IsValid())
            {
                PassRecorder.RegisterImportedTextureForPass(this, m_Visibility, AccessFlags.Read);
                m_UseMeshletMotion = true;
            }
        }

        public override void Record(RasterPassContext context)
        {
            if (m_Camera == null || m_Camera.cameraType == CameraType.Preview)
                return;

            if (!m_CameraDepthStencilTexture.innerHandle.IsValid()
                || !m_MotionVectorTexture.innerHandle.IsValid()
                || !m_ObjectMotionDepthTexture.innerHandle.IsValid())
            {
                return;
            }

            if (m_RenderList != null && m_RenderList.IsValid)
                context.cmd.DrawRendererList(m_RenderList);

            VividFurShellRenderUtility.DrawMotionVectors(context.cmd, m_Camera, m_FrameIndex);

            if (m_ObjectMotionVectorFallbackMaterial != null
                && m_FallbackRenderList != null
                && m_FallbackRenderList.IsValid)
            {
                context.cmd.DrawRendererList(m_FallbackRenderList);
            }

            if (m_CameraMotionMaterial != null)
            {
                var cameraDepthTexture = ResolveCameraDepthTextureForSampling();
                if (cameraDepthTexture == null || !cameraDepthTexture.innerHandle.IsValid())
                    return;

                m_CameraInputs.Clear();
                m_CameraInputs.SetTexture(CameraDepthTextureId, cameraDepthTexture.innerHandle);
                bool useMeshletPass = m_UseMeshletMotion && m_Visibility.IsValid();
                if (useMeshletPass)
                    m_CameraInputs.SetTexture(MotionVisibilityId, m_Visibility);
                context.cmd.DrawProcedural(
                    Matrix4x4.identity,
                    m_CameraMotionMaterial,
                    useMeshletPass ? CameraAndMeshletMotionVectorsPassIndex : CameraMotionVectorsPassIndex,
                    MeshTopology.Triangles,
                    3,
                    1,
                    m_CameraInputs);
            }
        }

        public override void Dispose()
        {
            if (m_CameraMotionMaterial != null)
            {
                CoreUtils.Destroy(m_CameraMotionMaterial);
                m_CameraMotionMaterial = null;
            }

            if (m_ObjectMotionVectorFallbackMaterial != null)
            {
                CoreUtils.Destroy(m_ObjectMotionVectorFallbackMaterial);
                m_ObjectMotionVectorFallbackMaterial = null;
            }

            m_Camera = null;
            m_FrameIndex = 0;
        }

        private void EnsureMaterialsCreated()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();

            if (m_CameraMotionMaterial == null)
            {
                var cameraShader = resources?.CameraMotionVectorsShader;
                cameraShader ??= Shader.Find(CameraMotionVectorsShaderName);
                if (cameraShader != null)
                {
                    m_CameraMotionMaterial = CoreUtils.CreateEngineMaterial(cameraShader);
                    m_CameraMotionMaterial.SetInt(StencilRefId, ObjectMotionVectorStencilBit);
                    m_CameraMotionMaterial.SetInt(StencilMaskId, ObjectMotionVectorStencilBit);
                }
            }

            if (m_ObjectMotionVectorFallbackMaterial == null)
            {
                var objectShader = resources?.ObjectMotionVectorFallbackShader;
                objectShader ??= Shader.Find(ObjectMotionVectorFallbackShaderName);
                if (objectShader != null)
                    m_ObjectMotionVectorFallbackMaterial = CoreUtils.CreateEngineMaterial(objectShader);
            }
        }

        private void ConfigureRenderLists()
        {
            m_RenderList ??= new RenderGraphRenderList();
            m_RenderList.desc ??= new RenderGraphRenderListDesc();

            s_MotionVectorShaderTagNames.CopyTo(m_MotionVectorShaderTagNames, 0);
            m_RenderList.desc.ShaderTagNames = m_MotionVectorShaderTagNames;
            m_RenderList.desc.RendererConfiguration |= PerObjectData.MotionVectors;
            m_RenderList.desc.ExcludeObjectMotionVectors = false;

            m_FallbackRenderList ??= new RenderGraphRenderList();
            m_FallbackRenderList.desc ??= new RenderGraphRenderListDesc();

            s_FallbackShaderTagNames.CopyTo(m_FallbackShaderTagNames, 0);
            m_FallbackRenderList.desc.ShaderTagNames = m_FallbackShaderTagNames;
            m_FallbackRenderList.desc.RendererConfiguration |= PerObjectData.MotionVectors;
            m_FallbackRenderList.desc.ExcludeObjectMotionVectors = true;
            m_FallbackRenderList.desc.OverrideMaterial = m_ObjectMotionVectorFallbackMaterial;
            m_FallbackRenderList.desc.OverrideMaterialPassIndex = 0;
            m_FallbackRenderList.desc.OverrideShader = null;
            m_FallbackRenderList.desc.OverrideShaderPassIndex = 0;
        }

        private void ConfigureTargets(VividCameraData cameraData)
        {
            var sourceDescriptor = m_CameraDepthStencilTexture.desc;
            var hasExplicitSourceSize = sourceDescriptor.HasExplicitSize();

            var width = hasExplicitSourceSize
                ? Mathf.Max(1, sourceDescriptor.Width)
                : CameraDimensionUtility.ResolveCameraDimension(cameraData.actualWidth, cameraData.pixelWidth, Screen.width);
            var height = hasExplicitSourceSize
                ? Mathf.Max(1, sourceDescriptor.Height)
                : CameraDimensionUtility.ResolveCameraDimension(cameraData.actualHeight, cameraData.pixelHeight, Screen.height);

            ConfigureMotionVectorTexture(width, height, sourceDescriptor);
            ConfigureObjectMotionDepthTexture(width, height, sourceDescriptor);
        }

        private void ConfigureMotionVectorTexture(int width, int height, RenderGraphTextureDesc sourceDescriptor)
        {
            ConfigureMotionOutputTexture(
                m_MotionVectorTexture,
                "MotionVectors",
                MotionVectorPass.MotionVectorFormat,
                width,
                height,
                sourceDescriptor);
        }

        private void ConfigureObjectMotionDepthTexture(int width, int height, RenderGraphTextureDesc sourceDescriptor)
        {
            ConfigureMotionOutputTexture(
                m_ObjectMotionDepthTexture,
                "ObjectMotionDepth",
                MotionVectorPass.ObjectMotionDepthFormat,
                width,
                height,
                sourceDescriptor);
        }

        private static void ConfigureMotionOutputTexture(
            RenderGraphTexture target,
            string name,
            GraphicsFormat format,
            int width,
            int height,
            RenderGraphTextureDesc sourceDescriptor)
        {
            if (target?.desc == null)
                return;

            target.Resize(width, height);
            target.desc.ColorFormat = format;
            target.desc.DepthBufferBits = DepthBits.None;
            target.desc.MsaaSamples = MSAASamples.None;
            target.desc.FilterMode = FilterMode.Point;
            target.desc.WrapMode = TextureWrapMode.Clamp;
            target.desc.ClearBuffer = true;
            target.desc.ClearColor = Color.clear;
            target.desc.UseMipMap = false;
            target.desc.AutoGenerateMips = false;
            target.desc.MipCount = 1;
            target.desc.EnableRandomWrite = false;
            target.desc.BindTextureMS = false;
            target.desc.Name = name;

            if (sourceDescriptor == null)
                return;

            target.desc.Dimension = sourceDescriptor.Dimension;
            target.desc.Slices = Mathf.Max(1, sourceDescriptor.Slices);
            target.desc.UseDynamicScale = sourceDescriptor.UseDynamicScale;
            target.desc.UseDynamicScaleExplicit = sourceDescriptor.UseDynamicScaleExplicit;
            target.desc.ScaleFactor = sourceDescriptor.ScaleFactor;
        }

        private RenderGraphTexture ResolveCameraDepthTextureForSampling()
        {
            return m_CameraDepthStencilTexture;
        }

        private static bool IsDefaultCameraDepthTexture(RenderGraphTexture cameraDepthTexture, RenderGraphTexture depthStencilTexture)
        {
            var cameraDepthDesc = cameraDepthTexture?.desc;
            var depthStencilDesc = depthStencilTexture?.desc;
            if (cameraDepthDesc == null || depthStencilDesc == null)
                return false;

            return cameraDepthDesc.Width <= 1
                   && cameraDepthDesc.Height <= 1
                   && (depthStencilDesc.Width > 1 || depthStencilDesc.Height > 1);
        }

    }
}
