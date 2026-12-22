using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum ReflectionProbeAtlasDebugMode
    {
        None = 0,
        Atlas = 1,
        Slot = 2,
    }

    /// <summary>
    /// On-demand reflection probe atlas diagnostic producer owned by <see cref="FinalBlitPass"/>.
    /// Reads global <see cref="VividReflectionProbeAtlasSystem"/> textures and writes to
    /// <see cref="FrameResourceSlots.DebugViewOutput"/> so it works in any RenderGraph without wiring.
    /// </summary>
    internal sealed class ReflectionProbeAtlasDebugViewPass
    {
        internal const string ReflectionProbeAtlasDebugShaderName = "Hidden/VividRP/ReflectionProbeAtlasDebug";
        private static readonly ProfilingSampler s_Sampler = new(nameof(ReflectionProbeAtlasDebugViewPass));

        private static readonly int s_ReflectionAtlasId = Shader.PropertyToID("_ReflectionAtlas");
        private static readonly int s_AtlasAvailableId = Shader.PropertyToID("_ReflectionAtlasDebugAvailable");
        private static readonly int s_DebugModeId = Shader.PropertyToID("_ReflectionAtlasDebugMode");
        private static readonly int s_DebugSliceId = Shader.PropertyToID("_ReflectionAtlasDebugSlice");
        private static readonly int s_DebugMipId = Shader.PropertyToID("_ReflectionAtlasDebugMip");
        private static readonly int s_DebugMipCountId = Shader.PropertyToID("_ReflectionAtlasDebugMipCount");
        private static readonly int s_DebugSliceCountId = Shader.PropertyToID("_ReflectionAtlasDebugSliceCount");
        private static readonly int s_DebugExposureId = Shader.PropertyToID("_ReflectionAtlasDebugExposure");
        private static readonly int s_DebugScaleOffsetId = Shader.PropertyToID("_ReflectionAtlasDebugScaleOffset");
        private static readonly int s_DebugHasScaleOffsetId = Shader.PropertyToID("_ReflectionAtlasDebugHasScaleOffset");

        private readonly RenderGraphTexture m_OutputDesc = CreateTarget("Reflection Probe Atlas Debug View", GraphicsFormat.R16G16B16A16_SFloat);
        private readonly MaterialPropertyBlock m_PropertyBlock = new();

        private Material m_Material;
        private ReflectionProbeAtlasDebugMode m_Mode;
        private int m_Width;
        private int m_Height;

        internal bool IsPrepared => m_Mode != ReflectionProbeAtlasDebugMode.None && m_Material != null;

        internal static string ModeDescription(ReflectionProbeAtlasDebugMode mode) => mode switch
        {
            ReflectionProbeAtlasDebugMode.Atlas =>
                "Full octahedral reflection probe atlas sheet for the selected slice and mip level.",
            ReflectionProbeAtlasDebugMode.Slot =>
                "Single probe slot from the reflection probe atlas at the selected slice and mip level.",
            _ => "Reflection probe atlas diagnostic view.",
        };

        internal void Create()
        {
            if (m_Material != null)
                return;

            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            var shader = resources?.ReflectionProbeAtlasDebugShader
                ?? Shader.Find(ReflectionProbeAtlasDebugShaderName);
            if (shader != null)
                m_Material = CoreUtils.CreateEngineMaterial(shader);
        }

        internal void Prepare(
            IRenderPass owner,
            ContextContainer frameData,
            VividCameraData cameraData,
            int width,
            int height)
        {
            m_Mode = ReflectionProbeAtlasDebugMode.None;

            var settings = VividRenderingDebugDisplaySettings.Data;
            var mode = settings != null ? settings.EffectiveReflectionProbeAtlasDebugMode : ReflectionProbeAtlasDebugMode.None;
            if (mode == ReflectionProbeAtlasDebugMode.None
                || m_Material == null
                || !PassRecorder.HasActiveRenderGraph
                || DebugPassCameraUtility.ShouldSkipExecution(cameraData))
            {
                return;
            }

            m_Width = Mathf.Max(1, width);
            m_Height = Mathf.Max(1, height);
            m_OutputDesc.Resize(m_Width, m_Height);
            TextureDesc outputTextureDesc = m_OutputDesc.desc;
            var handle = FrameResourceTable.GetOrCreate(frameData).CreateAndPublishTextureForPass(
                owner,
                FrameResourceSlots.DebugViewOutput,
                in outputTextureDesc,
                AccessFlags.ReadWrite);
            if (!handle.IsValid())
                return;

            m_Mode = mode;
            var debugFrame = frameData.GetOrCreate<VividDebugViewFrameData>();
            debugFrame.Category = DebugViewCategory.ReflectionProbes;
            debugFrame.Output = handle;
            debugFrame.IsOverview = false;
            debugFrame.Produced = false;
        }

        internal void Record(CommandBuffer cmd, UnsafePassContext context)
        {
            if (!IsPrepared
                || !context.TryGet<VividDebugViewFrameData>(out var debug)
                || debug.Category != DebugViewCategory.ReflectionProbes
                || !debug.Output.IsValid())
            {
                return;
            }

            var settings = VividRenderingDebugDisplaySettings.Data;
            bool atlasAvailable = VividReflectionProbeAtlasSystem.TryGetAtlasDebugData(
                out Texture atlasTexture,
                out _,
                out int mipCount,
                out int sliceCount,
                out Vector4 scaleOffset);
            bool hasScaleOffset = atlasAvailable && scaleOffset.x > 0f && scaleOffset.y > 0f;

            int resolvedSlice = ResolveIndex(
                settings != null ? settings.reflectionProbeAtlasArraySlice : 0,
                sliceCount);
            int resolvedMip = ResolveIndex(
                settings != null ? settings.reflectionProbeAtlasMipLevel : 0,
                mipCount);
            float exposure = settings != null ? settings.debugViewExposure : 0f;

            using (new ProfilingScope(cmd, s_Sampler))
            {
                m_PropertyBlock.Clear();
                m_PropertyBlock.SetInt(s_AtlasAvailableId, atlasAvailable ? 1 : 0);
                m_PropertyBlock.SetInt(s_DebugModeId, (int)m_Mode);
                m_PropertyBlock.SetInt(s_DebugSliceId, resolvedSlice);
                m_PropertyBlock.SetInt(s_DebugMipId, resolvedMip);
                m_PropertyBlock.SetInt(s_DebugMipCountId, Mathf.Max(0, mipCount));
                m_PropertyBlock.SetInt(s_DebugSliceCountId, Mathf.Max(0, sliceCount));
                m_PropertyBlock.SetFloat(s_DebugExposureId, exposure);
                m_PropertyBlock.SetVector(s_DebugScaleOffsetId, scaleOffset);
                m_PropertyBlock.SetInt(s_DebugHasScaleOffsetId, hasScaleOffset ? 1 : 0);

                if (atlasAvailable && atlasTexture != null)
                    m_PropertyBlock.SetTexture(s_ReflectionAtlasId, atlasTexture);

                cmd.SetRenderTarget((RTHandle)debug.Output);
                cmd.SetViewport(new Rect(0f, 0f, m_Width, m_Height));
                CoreUtils.DrawFullScreen(cmd, m_Material, m_PropertyBlock, 0);
                debug.Produced = true;
            }
        }

        internal static ReflectionProbeAtlasDebugMode NormalizeDebugMode(ReflectionProbeAtlasDebugMode mode)
        {
            return mode switch
            {
                ReflectionProbeAtlasDebugMode.None => ReflectionProbeAtlasDebugMode.None,
                ReflectionProbeAtlasDebugMode.Atlas => ReflectionProbeAtlasDebugMode.Atlas,
                ReflectionProbeAtlasDebugMode.Slot => ReflectionProbeAtlasDebugMode.Slot,
                _ => ReflectionProbeAtlasDebugMode.None,
            };
        }

        internal static int ResolveIndex(int requestedIndex, int count)
        {
            return Mathf.Clamp(requestedIndex, 0, Mathf.Max(0, count - 1));
        }

        internal void Dispose()
        {
            if (m_Material != null)
            {
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }

            m_Mode = ReflectionProbeAtlasDebugMode.None;
        }

        private static RenderGraphTexture CreateTarget(string name, GraphicsFormat format)
        {
            var result = RenderGraphTexture.CreateColorTarget(name, format);
            result.desc.ClearBuffer = false;
            result.desc.FilterMode = FilterMode.Bilinear;
            result.desc.WrapMode = TextureWrapMode.Clamp;
            result.desc.UseMipMap = false;
            result.desc.AutoGenerateMips = false;
            result.desc.MipCount = 1;
            return result;
        }
    }
}
