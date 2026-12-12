using System;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Runtime.RenderPass.Core
{
    // Both stencil draws share the forward pass's attachments, lighting buffers and
    // global bindings. The face redraw needs the same resource lifetime as forward.
    internal sealed class ToonBangProjection
    {
        private readonly PassResourceEntry m_Hair = CreateList(VividToonConstants.HairShadowShaderTagName);
        private readonly PassResourceEntry m_Face = CreateList(VividToonConstants.FaceShadowShaderTagName);
        private readonly PassResource m_Resources = new();
        private static readonly ProfilingSampler s_HairSampler = new(VividToonConstants.HairShadowShaderTagName);
        private static readonly ProfilingSampler s_FaceSampler = new(VividToonConstants.FaceShadowShaderTagName);

        private static PassResourceEntry CreateList(string name)
        {
            var desc = RenderGraphRenderListDesc.CreateOpaque(name);
            desc.RendererConfiguration = PerObjectData.LightProbe;
            return new PassResourceEntry
            {
                Name = name,
                ResourceType = PassResourceType.RenderList,
                Access = AccessFlags.Read,
                Descriptor = new RenderGraphRenderList { desc = desc }
            };
        }

        public PassResource WithShadowLists(PassResource forward)
        {
            int count = forward.RenderLists.Length;
            if (m_Resources.RenderLists.Length != count + 2)
            {
                m_Resources.RenderLists = new PassResourceEntry[count + 2];
                m_Resources.RenderLists[count] = m_Hair;
                m_Resources.RenderLists[count + 1] = m_Face;
            }

            Array.Copy(forward.RenderLists, m_Resources.RenderLists, count);
            m_Resources.Textures = forward.Textures;
            m_Resources.Buffers = forward.Buffers;
            m_Resources.AccelerationStructures = forward.AccelerationStructures;
            m_Resources.BypassRules = forward.BypassRules;
            return m_Resources;
        }

        public void Draw(CommandBuffer cmd)
        {
            if (!m_Hair.RenderList.IsValid || !m_Face.RenderList.IsValid)
                return;

            using (new ProfilingScope(cmd, s_HairSampler))
                cmd.DrawRendererList(m_Hair.RenderList);
            using (new ProfilingScope(cmd, s_FaceSampler))
                cmd.DrawRendererList(m_Face.RenderList);
        }
    }
}
