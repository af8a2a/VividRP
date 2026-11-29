using System;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    internal interface ISkyRenderer : IDisposable
    {
        SkyType Type { get; }

        bool HasPendingBake { get; }

        bool IsActive();

        int GetSkyHash(in SkyRendererContext context);

        void Build(VividRPCoreResources resources);

        void UpdateFrameResources(in SkyRendererContext context, VividSkyData skyData, CommandBuffer cmd);

        void Update(in SkyRendererContext context, VividSkyData skyData, CommandBuffer cmd, int skyHash, bool forceRebuild);

        void PrepareSkyRendering(
            in SkyRendererContext context,
            VividSkyData skyData,
            RenderGraphTexture colorTarget,
            RenderGraphTexture depthTexture,
            RenderGraphTexture skyViewLut,
            RenderGraphTexture directionalShadowTexture,
            RenderGraphTexture csmShadowAtlas,
            bool hasConnectedCSMShadowAtlas);

        void RenderSky(UnsafePassContext context);
    }
}
