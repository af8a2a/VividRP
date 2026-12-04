using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Zero-allocation global shader binder for Clustered Decal GPU buffers, Texture2DArray pools,
    /// and cluster coordinate uniforms consumed by Forward/Transparent passes (ForwardRefractionPass,
    /// DrawObjectPass/VividForward, etc.).
    /// </summary>
    internal static class VividClusteredDecalGlobalBinder
    {
        internal static readonly int DecalInstancesId = Shader.PropertyToID("_DecalInstances");
        internal static readonly int DecalLifetimesId = Shader.PropertyToID("_DecalLifetimes");
        internal static readonly int DecalMaterialsId = Shader.PropertyToID("_DecalMaterials");
        internal static readonly int DecalClusterOffsetId = Shader.PropertyToID("_DecalClusterOffset");
        internal static readonly int DecalClusterIndexListId = Shader.PropertyToID("_DecalClusterIndexList");
        internal static readonly int DecalLogBaseBufferId = Shader.PropertyToID("_DecalLogBaseBuffer");
        internal static readonly int DecalColorTextureArrayId = Shader.PropertyToID("_DecalColorTextureArray");
        internal static readonly int DecalLinearTextureArrayId = Shader.PropertyToID("_DecalLinearTextureArray");

        internal static readonly int DecalResolveWorldToViewId = Shader.PropertyToID("_DecalResolveWorldToView");
        internal static readonly int DecalResolveCameraPosWSId = Shader.PropertyToID("_DecalResolveCameraPosWS");
        internal static readonly int DecalResolveDepthParamsId = Shader.PropertyToID("_DecalResolveDepthParams");
        internal static readonly int DecalResolveGridDimsId = Shader.PropertyToID("_DecalResolveGridDims");

        private static readonly Vector4 s_DisabledGridDims = new(1.0f, 1.0f, 1.0f, 0.0f);

        internal static void BindDisabledGlobals(CommandBuffer cmd)
        {
            if (cmd == null)
                return;

            cmd.SetGlobalVector(DecalResolveGridDimsId, s_DisabledGridDims);
        }

        internal static void BindActiveGlobals(
            CommandBuffer cmd,
            VividClusteredDecalData decalData,
            in Matrix4x4 worldToView,
            in Vector4 cameraPosWS,
            in Vector4 depthParams,
            in Vector4 gridDimsVec4)
        {
            if (cmd == null || decalData == null || !decalData.HasValidBuffers || decalData.decalLifetimes == null || decalData.logBaseBuffer == null)
            {
                BindDisabledGlobals(cmd);
                return;
            }

            cmd.SetGlobalMatrix(DecalResolveWorldToViewId, worldToView);
            cmd.SetGlobalVector(DecalResolveCameraPosWSId, cameraPosWS);
            cmd.SetGlobalVector(DecalResolveDepthParamsId, depthParams);
            cmd.SetGlobalVector(DecalResolveGridDimsId, gridDimsVec4);

            cmd.SetGlobalBuffer(DecalInstancesId, decalData.decalInstances);
            cmd.SetGlobalBuffer(DecalLifetimesId, decalData.decalLifetimes);
            cmd.SetGlobalBuffer(DecalMaterialsId, decalData.decalMaterials);
            cmd.SetGlobalBuffer(DecalClusterOffsetId, decalData.decalClusterOffset);
            cmd.SetGlobalBuffer(DecalClusterIndexListId, decalData.decalClusterIndexList);
            cmd.SetGlobalBuffer(DecalLogBaseBufferId, decalData.logBaseBuffer);

            if (decalData.decalColorTextureArray != null)
                cmd.SetGlobalTexture(DecalColorTextureArrayId, decalData.decalColorTextureArray);
            if (decalData.decalLinearTextureArray != null)
                cmd.SetGlobalTexture(DecalLinearTextureArrayId, decalData.decalLinearTextureArray);
        }

        internal static void BindActiveGlobals(
            CommandBuffer cmd,
            VividClusteredDecalData decalData,
            Camera camera)
        {
            if (cmd == null || camera == null || decalData == null || !decalData.HasValidBuffers || decalData.decalLifetimes == null || decalData.logBaseBuffer == null)
            {
                BindDisabledGlobals(cmd);
                return;
            }

            bool hasTextures = decalData.useBindlessTextures
                || (decalData.decalColorTextureArray != null && decalData.decalLinearTextureArray != null);
            int flags = 1
                | (decalData.isLogBaseBufferEnabled ? 2 : 0)
                | (hasTextures ? 4 : 0)
                | (decalData.clusterIsOrthographic != 0 ? 8 : 0);

            Vector3 camPos = camera.transform.position;
            Matrix4x4 worldToView = camera.worldToCameraMatrix;
            Vector4 camPosVec = new(camPos.x, camPos.y, camPos.z, 1.0f);
            Vector4 depthParams = new(decalData.clusterNearClip, decalData.clusterFarClip, decalData.clusterBase, decalData.currentTime);
            Vector4 gridDims = new(
                Mathf.Max(1, decalData.clusterTileCountX),
                Mathf.Max(1, decalData.clusterTileCountY),
                Mathf.Max(1, decalData.clusterSliceCount),
                flags);

            BindActiveGlobals(cmd, decalData, in worldToView, in camPosVec, in depthParams, in gridDims);
        }
    }
}
