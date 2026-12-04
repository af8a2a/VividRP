using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Unified post-resolve sparse-tile Clustered Decal Resolve pass (Phase 2).
    /// Runs after GBufferPass + VisibilityBufferGBufferResolvePass and before MaterialClassificationPass.
    /// Uses DispatchIndirect over only the 8x8 tiles containing active opaque decals, performs
    /// artifact-free tangent-plane derivative UV sampling via Bindless SRVs, and synchronizes both
    /// SubstrateClosureBuffer (including Wetness SingleSimple -> SingleComplex promotion) and
    /// TopLayer Surface Summary (GBuffer0..3) in-place.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.ClusteredDecalGridName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.SubstrateClosureBufferName, AccessFlags.ReadWrite, Optional = true)]
    public sealed class ClusteredDecalResolvePass : UnsafePass, IAllowGlobalStateModificationPass
    {
        private static readonly int DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int DecalInstancesId = Shader.PropertyToID("_DecalInstances");
        private static readonly int DecalLifetimesId = Shader.PropertyToID("_DecalLifetimes");
        private static readonly int DecalMaterialsId = Shader.PropertyToID("_DecalMaterials");
        private static readonly int DecalClusterOffsetId = Shader.PropertyToID("_DecalClusterOffset");
        private static readonly int DecalClusterIndexListId = Shader.PropertyToID("_DecalClusterIndexList");
        private static readonly int DecalLogBaseBufferId = Shader.PropertyToID("_DecalLogBaseBuffer");
        private static readonly int DecalActiveTileListId = Shader.PropertyToID("_DecalActiveTileList");
        private static readonly int DecalColorTextureArrayId = Shader.PropertyToID("_DecalColorTextureArray");
        private static readonly int DecalLinearTextureArrayId = Shader.PropertyToID("_DecalLinearTextureArray");

        private static readonly int OutGBuffer0Id = Shader.PropertyToID("_OutGBuffer0");
        private static readonly int OutGBuffer1Id = Shader.PropertyToID("_OutGBuffer1");
        private static readonly int OutGBuffer2Id = Shader.PropertyToID("_OutGBuffer2");
        private static readonly int OutGBuffer3Id = Shader.PropertyToID("_OutGBuffer3");
        private static readonly int OutSubstrateClosureBufferId = Shader.PropertyToID("_OutSubstrateClosureBuffer");

        private static readonly int DecalResolveWorldToViewId = Shader.PropertyToID("_DecalResolveWorldToView");
        private static readonly int DecalResolveInvViewProjId = Shader.PropertyToID("_DecalResolveInvViewProj");
        private static readonly int DecalResolveCameraPosWSId = Shader.PropertyToID("_DecalResolveCameraPosWS");
        private static readonly int DecalResolveScreenSizeId = Shader.PropertyToID("_DecalResolveScreenSize");
        private static readonly int DecalResolveDepthParamsId = Shader.PropertyToID("_DecalResolveDepthParams");
        private static readonly int DecalResolveGridDimsId = Shader.PropertyToID("_DecalResolveGridDims");
        private static readonly int SubstrateClosureBufferEnabledId = Shader.PropertyToID("_SubstrateClosureBufferEnabled");
        private static readonly int DecalSubstrateMaxSlicesId = Shader.PropertyToID("_DecalSubstrateMaxSlices");

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "GBuffer0", Access = AccessFlags.ReadWrite)]
        private RenderGraphTexture m_GBuffer0;

        [RenderGraphResource(Name = "GBuffer1", Access = AccessFlags.ReadWrite)]
        private RenderGraphTexture m_GBuffer1;

        [RenderGraphResource(Name = "GBuffer2", Access = AccessFlags.ReadWrite)]
        private RenderGraphTexture m_GBuffer2;

        [RenderGraphResource(Name = "GBuffer3", Access = AccessFlags.ReadWrite)]
        private RenderGraphTexture m_GBuffer3;

        private ComputeShader m_ComputeShader;
        private int m_ResolveKernel = -1;
        private LocalKeyword m_BindlessKeyword;
        private bool m_HasBindlessKeyword;
        private bool m_BindlessAvailable;

        private BufferHandle m_DecalInstancesHandle;
        private BufferHandle m_DecalLifetimesHandle;
        private BufferHandle m_DecalMaterialsHandle;
        private BufferHandle m_DecalClusterOffsetHandle;
        private BufferHandle m_DecalClusterIndexListHandle;
        private BufferHandle m_DecalLogBaseHandle;
        private BufferHandle m_DecalActiveTileListHandle;
        private BufferHandle m_DecalActiveTileIndirectArgsHandle;

        private TextureHandle m_SubstrateClosureBufferHandle;
        private bool m_HasSubstrateClosureBuffer;
        private int m_SubstrateSliceCount = VividSubstrateContract.DefaultSliceCount;
        private VividClusteredDecalData m_ActiveDecalData;
        private RenderTexture m_ColorTextureArray;
        private RenderTexture m_LinearTextureArray;

        private Vector4 m_GridDimsVec4;
        private int m_Width = 1;
        private int m_Height = 1;
        private Matrix4x4 m_WorldToViewMatrix = Matrix4x4.identity;
        private Matrix4x4 m_InvViewProjMatrix = Matrix4x4.identity;
        private Vector4 m_CameraPosWS;
        private Vector4 m_DepthParams;
        private bool m_ShouldExecute;

        public ClusteredDecalResolvePass()
        {
            profilingSampler = new ProfilingSampler(nameof(ClusteredDecalResolvePass));
            m_DepthTexture = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
            m_GBuffer0 = CreateGBufferTarget("GBuffer0", GraphicsFormat.R8G8B8A8_UNorm);
            m_GBuffer1 = CreateGBufferTarget("GBuffer1", GraphicsFormat.A2B10G10R10_UNormPack32);
            m_GBuffer2 = CreateGBufferTarget("GBuffer2", GraphicsFormat.R8G8B8A8_UNorm);
            m_GBuffer3 = CreateGBufferTarget("GBuffer3", GraphicsFormat.B10G11R11_UFloatPack32);
        }

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_ComputeShader = resources?.ClusteredDecalResolveCompute;
            m_ResolveKernel = m_ComputeShader != null && m_ComputeShader.HasKernel("ResolveClusteredDecals")
                ? m_ComputeShader.FindKernel("ResolveClusteredDecals")
                : -1;
            m_HasBindlessKeyword = false;
            if (m_ComputeShader != null)
            {
                m_BindlessKeyword = m_ComputeShader.keywordSpace.FindKeyword("VIVID_DECAL_BINDLESS");
                m_HasBindlessKeyword = m_BindlessKeyword.isValid;
            }
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_ShouldExecute = false;
            m_ActiveDecalData = null;
            m_ColorTextureArray = null;
            m_LinearTextureArray = null;

            if (m_ComputeShader == null || m_ResolveKernel < 0)
                return;

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            Camera camera = cameraData.camera;
            if (camera == null)
                return;

            m_Width = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
            m_Height = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;
            if (m_Width <= 0) m_Width = Mathf.Max(1, Screen.width);
            if (m_Height <= 0) m_Height = Mathf.Max(1, Screen.height);

            // Always ensure UAV random write is enabled on GBuffer0..3 even in Raster-only graphs.
            ConfigureGBufferForComputeRMW(m_GBuffer0, m_Width, m_Height);
            ConfigureGBufferForComputeRMW(m_GBuffer1, m_Width, m_Height);
            ConfigureGBufferForComputeRMW(m_GBuffer2, m_Width, m_Height);
            ConfigureGBufferForComputeRMW(m_GBuffer3, m_Width, m_Height);
            m_DepthTexture.Resize(m_Width, m_Height);

            VividClusteredDecalData decalData = frameData.Contains<VividClusteredDecalData>()
                ? frameData.Get<VividClusteredDecalData>()
                : null;
            if (decalData == null || !decalData.HasValidBuffers || decalData.decalLifetimes == null || decalData.logBaseBuffer == null)
                return;

            if (!AreTargetsValid())
                return;

            m_DecalInstancesHandle = PassRecorder.ImportBufferForPass(this, decalData.decalInstances, AccessFlags.Read);
            m_DecalLifetimesHandle = PassRecorder.ImportBufferForPass(this, decalData.decalLifetimes, AccessFlags.Read);
            m_DecalMaterialsHandle = PassRecorder.ImportBufferForPass(this, decalData.decalMaterials, AccessFlags.Read);
            m_DecalClusterOffsetHandle = PassRecorder.ImportBufferForPass(this, decalData.decalClusterOffset, AccessFlags.Read);
            m_DecalClusterIndexListHandle = PassRecorder.ImportBufferForPass(this, decalData.decalClusterIndexList, AccessFlags.Read);
            m_DecalLogBaseHandle = PassRecorder.ImportBufferForPass(this, decalData.logBaseBuffer, AccessFlags.Read);
            m_DecalActiveTileListHandle = PassRecorder.ImportBufferForPass(this, decalData.decalActiveTileList, AccessFlags.Read);
            m_DecalActiveTileIndirectArgsHandle = PassRecorder.ImportBufferForPass(this, decalData.decalActiveTileIndirectArgs, AccessFlags.Read);

            m_HasSubstrateClosureBuffer = VividSubstrateMaterialFrameData.ImportClosureBufferOrDummyForReadWritePass(
                this,
                frameData,
                m_Width,
                m_Height,
                out m_SubstrateClosureBufferHandle,
                out m_SubstrateSliceCount);

            m_WorldToViewMatrix = cameraData.GetViewMatrix();
            Matrix4x4 gpuProj = cameraData.GetGPUProjectionMatrix(renderIntoTexture: true);
            m_InvViewProjMatrix = (gpuProj * m_WorldToViewMatrix).inverse;

            Vector3 camPos = camera.transform.position;
            m_CameraPosWS = new Vector4(camPos.x, camPos.y, camPos.z, 1.0f);
            m_DepthParams = new Vector4(
                decalData.clusterNearClip,
                decalData.clusterFarClip,
                decalData.clusterBase,
                decalData.currentTime);

            m_ActiveDecalData = decalData;
            m_BindlessAvailable = decalData.useBindlessTextures;
            m_ColorTextureArray = decalData.decalColorTextureArray;
            m_LinearTextureArray = decalData.decalLinearTextureArray;

            bool texturesEnabled = m_BindlessAvailable
                || (m_ColorTextureArray != null && m_LinearTextureArray != null);

            int flags = 1 // enabled
                | (decalData.isLogBaseBufferEnabled ? 2 : 0)
                | (texturesEnabled ? 4 : 0)
                | (decalData.clusterIsOrthographic != 0 ? 8 : 0);

            m_GridDimsVec4 = new Vector4(
                Mathf.Max(1, decalData.clusterTileCountX),
                Mathf.Max(1, decalData.clusterTileCountY),
                Mathf.Max(1, decalData.clusterSliceCount),
                flags);

            m_ShouldExecute = true;
        }

        public override void Record(UnsafePassContext context)
        {
            CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            if (!m_ShouldExecute || m_ComputeShader == null || m_ResolveKernel < 0 || !AreTargetHandlesValid())
            {
                VividClusteredDecalGlobalBinder.BindDisabledGlobals(cmd);
                return;
            }

            using (new ProfilingScope(cmd, profilingSampler))
            {
                // Publish Clustered Decal globals once for all downstream Forward / Transparent passes.
                VividClusteredDecalGlobalBinder.BindActiveGlobals(
                    cmd,
                    m_ActiveDecalData,
                    in m_WorldToViewMatrix,
                    in m_CameraPosWS,
                    in m_DepthParams,
                    in m_GridDimsVec4);

                if (m_HasBindlessKeyword)
                {
                    cmd.SetKeyword(m_ComputeShader, in m_BindlessKeyword, m_BindlessAvailable);
                }

                cmd.SetComputeMatrixParam(m_ComputeShader, DecalResolveWorldToViewId, m_WorldToViewMatrix);
                cmd.SetComputeMatrixParam(m_ComputeShader, DecalResolveInvViewProjId, m_InvViewProjMatrix);
                cmd.SetComputeVectorParam(m_ComputeShader, DecalResolveCameraPosWSId, m_CameraPosWS);
                cmd.SetComputeVectorParam(
                    m_ComputeShader,
                    DecalResolveScreenSizeId,
                    new Vector4(m_Width, m_Height, 1.0f / Mathf.Max(m_Width, 1), 1.0f / Mathf.Max(m_Height, 1)));
                cmd.SetComputeVectorParam(m_ComputeShader, DecalResolveDepthParamsId, m_DepthParams);
                cmd.SetComputeVectorParam(m_ComputeShader, DecalResolveGridDimsId, m_GridDimsVec4);
                cmd.SetComputeIntParam(
                    m_ComputeShader,
                    SubstrateClosureBufferEnabledId,
                    m_HasSubstrateClosureBuffer && m_SubstrateClosureBufferHandle.IsValid() ? 1 : 0);
                cmd.SetComputeIntParam(m_ComputeShader, DecalSubstrateMaxSlicesId, m_SubstrateSliceCount);

                cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, DepthTextureId, m_DepthTexture.innerHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalInstancesId, m_DecalInstancesHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalLifetimesId, m_DecalLifetimesHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalMaterialsId, m_DecalMaterialsHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalClusterOffsetId, m_DecalClusterOffsetHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalClusterIndexListId, m_DecalClusterIndexListHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalLogBaseBufferId, m_DecalLogBaseHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ResolveKernel, DecalActiveTileListId, m_DecalActiveTileListHandle);

                if (!m_BindlessAvailable)
                {
                    if (m_ColorTextureArray != null)
                        cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, DecalColorTextureArrayId, m_ColorTextureArray);
                    if (m_LinearTextureArray != null)
                        cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, DecalLinearTextureArrayId, m_LinearTextureArray);
                }

                cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, OutGBuffer0Id, m_GBuffer0.innerHandle);
                cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, OutGBuffer1Id, m_GBuffer1.innerHandle);
                cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, OutGBuffer2Id, m_GBuffer2.innerHandle);
                cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, OutGBuffer3Id, m_GBuffer3.innerHandle);
                cmd.SetComputeTextureParam(m_ComputeShader, m_ResolveKernel, OutSubstrateClosureBufferId, m_SubstrateClosureBufferHandle);

                cmd.DispatchCompute(
                    m_ComputeShader,
                    m_ResolveKernel,
                    m_DecalActiveTileIndirectArgsHandle,
                    0u);
            }
        }

        public override void Dispose()
        {
            m_ComputeShader = null;
            m_ResolveKernel = -1;
            m_HasBindlessKeyword = false;
            m_BindlessAvailable = false;
            m_ActiveDecalData = null;
            m_ColorTextureArray = null;
            m_LinearTextureArray = null;
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;
            m_ShouldExecute = false;
        }

        private bool AreTargetsValid()
        {
            return m_DepthTexture != null
                && m_GBuffer0 != null
                && m_GBuffer1 != null
                && m_GBuffer2 != null
                && m_GBuffer3 != null;
        }

        private bool AreTargetHandlesValid()
        {
            return m_DepthTexture != null && m_DepthTexture.innerHandle.IsValid()
                && m_GBuffer0 != null && m_GBuffer0.innerHandle.IsValid()
                && m_GBuffer1 != null && m_GBuffer1.innerHandle.IsValid()
                && m_GBuffer2 != null && m_GBuffer2.innerHandle.IsValid()
                && m_GBuffer3 != null && m_GBuffer3.innerHandle.IsValid();
        }

        private static RenderGraphTexture CreateGBufferTarget(string name, GraphicsFormat format)
        {
            var tex = RenderGraphTexture.CreateColorTarget(name, format);
            tex.desc.EnableRandomWrite = true;
            return tex;
        }

        private static void ConfigureGBufferForComputeRMW(RenderGraphTexture texture, int width, int height)
        {
            if (texture?.desc == null)
                return;

            texture.desc.EnableRandomWrite = true;
            texture.Resize(width, height);
        }
    }
}
