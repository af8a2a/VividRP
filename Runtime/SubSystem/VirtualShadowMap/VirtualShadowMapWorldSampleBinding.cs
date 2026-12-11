using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Zero-GC RenderGraph import & compute binding helper for world-space directional VSM
    // sampling in VolumetricFog / HeightFogComposite and StrandHairShadingPass.
    internal static class VirtualShadowMapWorldSampleBinding
    {
        private static readonly int WorldPhysicalPagePoolId = Shader.PropertyToID("_VSMWorldPhysicalPagePool");
        private static readonly int WorldPageTableId = Shader.PropertyToID("_VSMWorldPageTable");
        private static readonly int WorldSampleEnabledId = Shader.PropertyToID("_VSMWorldSampleEnabled");
        private static readonly int WorldProjectionCountId = Shader.PropertyToID("_VSMWorldProjectionCount");
        private static readonly int WorldPageSizeId = Shader.PropertyToID("_VSMWorldPageSize");
        private static readonly int WorldPagesPerAxisId = Shader.PropertyToID("_VSMWorldPagesPerAxis");
        private static readonly int WorldVirtualResolutionId = Shader.PropertyToID("_VSMWorldVirtualResolution");

        internal static bool PrepareForPass(IRenderPass pass, VividShadowData shadowData, out TextureHandle poolHandle)
        {
            poolHandle = default;
            if (pass == null
                || !VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform()
                || !VirtualShadowMapPrototypeRuntime.EnsurePhysicalPageForBinding())
            {
                return false;
            }

            poolHandle = PassRecorder.ImportTextureForPass(pass, VirtualShadowMapPrototypeRuntime.PhysicalPagePool, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(pass, VirtualShadowMapPrototypeRuntime.PageTable, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(pass, VirtualShadowMapPrototypeRuntime.Projections.Buffer, AccessFlags.Read);
            return shadowData != null && shadowData.isCSMActive && VirtualShadowMapPrototypeRuntime.IsFramePrepared;
        }

        internal static bool PrepareForPass(IRenderPass pass, VividShadowData shadowData)
        {
            return PrepareForPass(pass, shadowData, out _);
        }

        internal static void Bind(
            ComputeCommandBuffer cmd,
            ComputeShader shader,
            int kernel,
            VividShadowData shadowData,
            bool prepared,
            TextureHandle poolHandle)
        {
            bool hasBuffers = VirtualShadowMapPrototypeRuntime.PageTable != null
                && VirtualShadowMapPrototypeRuntime.PageTable.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer != null
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer.IsValid();

            bool active = prepared
                && hasBuffers
                && poolHandle.IsValid()
                && shadowData != null
                && shadowData.virtualShadowMapRendered
                && VirtualShadowMapPrototypeRuntime.Projections.Count > 0;

            cmd.SetComputeIntParam(shader, WorldSampleEnabledId, active ? 1 : 0);
            if (active)
            {
                cmd.SetComputeIntParam(shader, WorldProjectionCountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                cmd.SetComputeIntParam(shader, WorldPageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
                cmd.SetComputeIntParam(shader, WorldPagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
                cmd.SetComputeIntParam(shader, WorldVirtualResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
                cmd.SetComputeTextureParam(shader, kernel, WorldPhysicalPagePoolId, poolHandle);
                cmd.SetComputeBufferParam(shader, kernel, WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
            else if (hasBuffers && poolHandle.IsValid())
            {
                cmd.SetComputeIntParam(shader, WorldProjectionCountId, 0);
                cmd.SetComputeTextureParam(shader, kernel, WorldPhysicalPagePoolId, poolHandle);
                cmd.SetComputeBufferParam(shader, kernel, WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
        }

        internal static void BindGlobal(
            RasterCommandBuffer cmd,
            VividShadowData shadowData,
            bool prepared,
            TextureHandle poolHandle)
        {
            if (cmd == null)
                return;

            bool hasBuffers = VirtualShadowMapPrototypeRuntime.PageTable != null
                && VirtualShadowMapPrototypeRuntime.PageTable.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer != null
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer.IsValid();

            bool active = prepared
                && hasBuffers
                && poolHandle.IsValid()
                && shadowData != null
                && shadowData.virtualShadowMapRendered
                && VirtualShadowMapPrototypeRuntime.Projections.Count > 0;

            cmd.SetGlobalInt(WorldSampleEnabledId, active ? 1 : 0);
            if (active)
            {
                cmd.SetGlobalInt(WorldProjectionCountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                cmd.SetGlobalInt(WorldPageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
                cmd.SetGlobalInt(WorldPagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
                cmd.SetGlobalInt(WorldVirtualResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
                cmd.SetGlobalTexture(WorldPhysicalPagePoolId, poolHandle);
                cmd.SetGlobalBuffer(WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetGlobalBuffer(VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
            else if (hasBuffers && poolHandle.IsValid())
            {
                cmd.SetGlobalInt(WorldProjectionCountId, 0);
                cmd.SetGlobalTexture(WorldPhysicalPagePoolId, poolHandle);
                cmd.SetGlobalBuffer(WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetGlobalBuffer(VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
        }

        internal static void BindGlobal(
            CommandBuffer cmd,
            VividShadowData shadowData,
            bool prepared,
            TextureHandle poolHandle)
        {
            if (cmd == null)
                return;

            bool hasBuffers = VirtualShadowMapPrototypeRuntime.PageTable != null
                && VirtualShadowMapPrototypeRuntime.PageTable.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer != null
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer.IsValid();

            bool active = prepared
                && hasBuffers
                && poolHandle.IsValid()
                && shadowData != null
                && shadowData.virtualShadowMapRendered
                && VirtualShadowMapPrototypeRuntime.Projections.Count > 0;

            cmd.SetGlobalInt(WorldSampleEnabledId, active ? 1 : 0);
            if (active)
            {
                cmd.SetGlobalInt(WorldProjectionCountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                cmd.SetGlobalInt(WorldPageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
                cmd.SetGlobalInt(WorldPagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
                cmd.SetGlobalInt(WorldVirtualResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
                cmd.SetGlobalTexture(WorldPhysicalPagePoolId, (RenderTargetIdentifier)poolHandle);
                cmd.SetGlobalBuffer(WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetGlobalBuffer(VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
            else if (hasBuffers && poolHandle.IsValid())
            {
                cmd.SetGlobalInt(WorldProjectionCountId, 0);
                cmd.SetGlobalTexture(WorldPhysicalPagePoolId, (RenderTargetIdentifier)poolHandle);
                cmd.SetGlobalBuffer(WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetGlobalBuffer(VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
        }

        internal static void Bind(CommandBuffer cmd, ComputeShader shader, int kernel, VividShadowData shadowData)
        {
            bool active = shadowData != null
                && shadowData.virtualShadowMapRendered
                && VirtualShadowMapPrototypeRuntime.PhysicalPagePool != null
                && VirtualShadowMapPrototypeRuntime.PageTable != null
                && VirtualShadowMapPrototypeRuntime.PageTable.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer != null
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Count > 0;

            cmd.SetComputeIntParam(shader, WorldSampleEnabledId, active ? 1 : 0);
            if (active)
            {
                cmd.SetComputeIntParam(shader, WorldProjectionCountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                cmd.SetComputeIntParam(shader, WorldPageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
                cmd.SetComputeIntParam(shader, WorldPagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
                cmd.SetComputeIntParam(shader, WorldVirtualResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
                cmd.SetComputeTextureParam(shader, kernel, WorldPhysicalPagePoolId, VirtualShadowMapPrototypeRuntime.PhysicalPagePool);
                cmd.SetComputeBufferParam(shader, kernel, WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
            else if (VirtualShadowMapPrototypeRuntime.EnsurePhysicalPageForBinding())
            {
                cmd.SetComputeIntParam(shader, WorldProjectionCountId, 0);
                cmd.SetComputeTextureParam(shader, kernel, WorldPhysicalPagePoolId, VirtualShadowMapPrototypeRuntime.PhysicalPagePool);
                cmd.SetComputeBufferParam(shader, kernel, WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                cmd.SetComputeBufferParam(shader, kernel, VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
        }

        internal static void Bind(MaterialPropertyBlock mpb, VividShadowData shadowData)
        {
            if (mpb == null)
                return;

            bool active = shadowData != null
                && shadowData.virtualShadowMapRendered
                && VirtualShadowMapPrototypeRuntime.PhysicalPagePool != null
                && VirtualShadowMapPrototypeRuntime.PageTable != null
                && VirtualShadowMapPrototypeRuntime.PageTable.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer != null
                && VirtualShadowMapPrototypeRuntime.Projections.Buffer.IsValid()
                && VirtualShadowMapPrototypeRuntime.Projections.Count > 0;

            mpb.SetInteger(WorldSampleEnabledId, active ? 1 : 0);
            if (active)
            {
                mpb.SetInteger(WorldProjectionCountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
                mpb.SetInteger(WorldPageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
                mpb.SetInteger(WorldPagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
                mpb.SetInteger(WorldVirtualResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
                mpb.SetTexture(WorldPhysicalPagePoolId, VirtualShadowMapPrototypeRuntime.PhysicalPagePool);
                mpb.SetBuffer(WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                mpb.SetBuffer(VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
            else if (VirtualShadowMapPrototypeRuntime.EnsurePhysicalPageForBinding())
            {
                mpb.SetInteger(WorldProjectionCountId, 0);
                mpb.SetTexture(WorldPhysicalPagePoolId, VirtualShadowMapPrototypeRuntime.PhysicalPagePool);
                mpb.SetBuffer(WorldPageTableId, VirtualShadowMapPrototypeRuntime.PageTable);
                mpb.SetBuffer(VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            }
        }
    }
}
