using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC RenderGraph underwater optical post-processing &amp; half-submerged meniscus waterline system (Phase 4).
    /// Records two lightweight fullscreen passes immediately after <c>ForwardRefractionPass</c> ONLY when
    /// the active camera is below or within the wave-crest margin of the ocean surface (0 GPU passes &amp; 0 ms
    /// overhead for normal above-water views):
    ///   1. <c>Ocean.UnderwaterGodRays</c> (Half-Res): FFT wave-focusing volumetric crepuscular shafts.
    ///   2. <c>Ocean.UnderwaterComposite</c> (Full-Res): Exact FFT near-plane half-submerged Meniscus waterline,
    ///      Beer-Lambert depth absorption, Henyey-Greenstein solar scattering, FFT-derivative shadowed
    ///      seabed/hull caustics, and depth-aware bilateral God Ray upsample.
    /// </summary>
    public static class VividOceanUnderwaterSystem
    {
        private static readonly ProfilingSampler s_GodRaysSampler = new("Ocean.UnderwaterGodRays");
        private static readonly ProfilingSampler s_CompositeSampler = new("Ocean.UnderwaterComposite");

        private static readonly int SceneColorId = Shader.PropertyToID("_OceanUnderSceneColor");
        private static readonly int SceneDepthId = Shader.PropertyToID("_OceanUnderSceneDepth");
        private static readonly int OpaqueDepthId = Shader.PropertyToID("_OceanUnderOpaqueDepth");
        private static readonly int DirShadowId = Shader.PropertyToID("_OceanUnderDirShadow");
        private static readonly int SurfaceAlbedoId = Shader.PropertyToID("_OceanUnderSurfaceAlbedo");
        private static readonly int SurfaceNormalId = Shader.PropertyToID("_OceanUnderSurfaceNormal");
        private static readonly int GodRaysTexId = Shader.PropertyToID("_OceanUnderGodRaysTex");

        private static readonly int ViewportSizeId = Shader.PropertyToID("_OceanUnderViewportSize");
        private static readonly int HalfSizeId = Shader.PropertyToID("_OceanUnderHalfSize");
        private static readonly int SeaParamsId = Shader.PropertyToID("_OceanUnderSeaParams");
        private static readonly int SunDirAndElevId = Shader.PropertyToID("_OceanUnderSunDirAndElev");
        private static readonly int SunPathId = Shader.PropertyToID("_OceanUnderSunPath");
        private static readonly int SunRadianceId = Shader.PropertyToID("_OceanUnderSunRadiance");
        private static readonly int AbsorptionId = Shader.PropertyToID("_OceanUnderAbsorption");
        private static readonly int ScatterColorId = Shader.PropertyToID("_OceanUnderScatterColor");
        private static readonly int DeepColorId = Shader.PropertyToID("_OceanUnderDeepColor");
        private static readonly int CausticsParamsId = Shader.PropertyToID("_OceanUnderCausticsParams");
        private static readonly int GodRayParamsId = Shader.PropertyToID("_OceanUnderGodRayParams");

        internal struct UnderwaterParamsSnapshot
        {
            public Vector4 ViewportSize;
            public Vector4 HalfSize;
            public Vector4 SeaParams;
            public Vector4 SunDirAndElev;
            public Vector4 SunPath;
            public Vector4 SunRadiance;
            public Vector4 Absorption;
            public Vector4 ScatterColor;
            public Vector4 DeepColor;
            public Vector4 CausticsParams;
            public Vector4 GodRayParams;
        }

        private sealed class GodRaysPassData
        {
            public Material Material;
            public UnderwaterParamsSnapshot Params;
            public TextureHandle SceneDepth;
            public TextureHandle OpaqueDepth;
            public TextureHandle DirShadow;
            public TextureHandle GodRaysTarget;
        }

        private sealed class CompositePassData
        {
            public Material Material;
            public UnderwaterParamsSnapshot Params;
            public TextureHandle ColorTarget;
            public TextureHandle SceneColorCopy;
            public TextureHandle SceneDepth;
            public TextureHandle OpaqueDepth;
            public TextureHandle DirShadow;
            public TextureHandle SurfaceAlbedo;
            public TextureHandle SurfaceNormal;
            public TextureHandle GodRaysTex;
        }

        private static readonly BaseRenderFunc<GodRaysPassData, UnsafeGraphContext> s_ExecuteGodRaysPass = ExecuteGodRaysPass;
        private static readonly BaseRenderFunc<CompositePassData, UnsafeGraphContext> s_ExecuteCompositePass = ExecuteCompositePass;

        private static Material s_Material;
        private static MaterialPropertyBlock s_Mpb;
        private static bool s_WasActiveLastFrame;

        public static bool WasActiveLastFrame => s_WasActiveLastFrame;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Deinitialize()
        {
            if (s_Material != null)
            {
                CoreUtils.Destroy(s_Material);
                s_Material = null;
            }
            s_Mpb = null;
            s_WasActiveLastFrame = false;
        }

        private static bool EnsureMaterial()
        {
            if (s_Material != null && s_Material.shader != null)
            {
                s_Mpb ??= new MaterialPropertyBlock();
                return true;
            }

            Shader shader = VividOceanResources.ResolveOceanUnderwaterShader();
            if (shader == null || !shader.isSupported)
                return false;

            s_Material = CoreUtils.CreateEngineMaterial(shader);
            s_Mpb ??= new MaterialPropertyBlock();
            return s_Material != null;
        }

        /// <summary>
        /// Zero-GC check whether the current camera is close enough to (or below) the ocean surface
        /// to require underwater optical post-processing or half-submerged meniscus rendering.
        /// Returns <c>false</c> for normal above-water cameras (0 RenderGraph passes recorded).
        /// </summary>
        internal static bool TryPrepareUnderwaterSnapshot(
            ContextContainer frameData,
            int width,
            int height,
            out UnderwaterParamsSnapshot snapshot)
        {
            snapshot = default;
            s_WasActiveLastFrame = false;

            if (frameData == null || width <= 0 || height <= 0)
                return false;

            Camera camera = frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera == null || camera.cameraType == CameraType.Preview)
                return false;

            VividOceanSpectrumSettings settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null || !settings.enableUnderwaterOptics)
                return false;

            // Fast above-water early-out: if camera + near-plane frustum is strictly above the highest
            // possible wave crest + safety margin, skip all underwater passes completely (0 ms overhead).
            float seaLevelY = settings.seaLevelY;
            float maxWaveBound = Mathf.Max(settings.amplitudeScale * 2.2f, 0.75f);
            float nearCornerMargin = camera.nearClipPlane * 1.5f;
            float activationCeiling = seaLevelY + maxWaveBound + nearCornerMargin + Mathf.Max(settings.underwaterActivationMargin, 0.25f);
            if (camera.transform.position.y > activationCeiling)
                return false;

            // WaveWorks P2: If the camera stands inside a dry below-waterline open-deck/ship cabin,
            // skip fullscreen underwater optical post-processing completely (0 GPU passes!).
            if (VividOceanHullCutoutSystem.IsPointInsideAnyDryHull(camera.transform.position))
                return false;

            if (!EnsureMaterial())
                return false;

            // Resolve main directional sun direction & radiance with 0 B GC
            Vector3 sunDirWS = new Vector3(0.32f, 0.85f, 0.42f).normalized;
            Vector3 sunColor = new Vector3(3.2f, 3.0f, 2.7f);
            bool hasSun = false;
            if (frameData.Contains<VividLightData>())
            {
                var lightData = frameData.Get<VividLightData>();
                if (lightData != null && lightData.hasMainDirectionalLight)
                {
                    hasSun = true;
                    var dl = lightData.mainDirectionalLight;
                    if (dl.directionWS.sqrMagnitude > 1e-4f)
                        sunDirWS = dl.directionWS.normalized;
                    sunColor = new Vector3(
                        Mathf.Clamp(dl.color.x, 0.0f, 6.0f),
                        Mathf.Clamp(dl.color.y, 0.0f, 6.0f),
                        Mathf.Clamp(dl.color.z, 0.0f, 6.0f));
                }
            }
            else if (RenderSettings.sun != null)
            {
                hasSun = RenderSettings.sun.isActiveAndEnabled;
                sunDirWS = (-RenderSettings.sun.transform.forward).normalized;
                Color c = RenderSettings.sun.color.linear * Mathf.Clamp(RenderSettings.sun.intensity, 0.0f, 6.0f);
                sunColor = new Vector3(c.r, c.g, c.b);
            }

            float sunElev = Mathf.Clamp01(sunDirWS.y * 2.4f + 0.08f);
            // Snell's law at the mean water normal. For one metre of vertical depth,
            // xy points back to the entry point in XZ and z is the distance in water.
            const float waterIor = 1.333f;
            Vector2 refractedXZ = new Vector2(sunDirWS.x, sunDirWS.z) / waterIor;
            float pathPerDepth = 1.0f / Mathf.Sqrt(1.0f - refractedXZ.sqrMagnitude);
            bool hasSurfaceSun = hasSun && sunDirWS.y > 0.0f && sunColor.sqrMagnitude > 0.0f;
            int halfW = Mathf.Max(1, width / 2);
            int halfH = Mathf.Max(1, height / 2);
            int frameIdx = Time.frameCount & 63;

            Color absCol = settings.underwaterAbsorptionRGB;
            Color scatCol = settings.underwaterScatterColor.linear;
            Color deepCol = settings.underwaterDeepColor.linear;

            snapshot = new UnderwaterParamsSnapshot
            {
                ViewportSize = new Vector4(width, height, 1.0f / width, 1.0f / height),
                HalfSize = new Vector4(halfW, halfH, 1.0f / halfW, 1.0f / halfH),
                SeaParams = new Vector4(
                    seaLevelY,
                    Mathf.Max(settings.amplitudeScale, 0.0f),
                    Mathf.Max(settings.choppiness, 0.0f),
                    Mathf.Clamp(settings.underwaterMeniscusHalfWidth, 0.008f, 0.15f)),
                SunDirAndElev = new Vector4(sunDirWS.x, sunDirWS.y, sunDirWS.z, sunElev),
                SunPath = new Vector4(refractedXZ.x * pathPerDepth, refractedXZ.y * pathPerDepth,
                    pathPerDepth, hasSurfaceSun ? 1.0f : 0.0f),
                SunRadiance = new Vector4(sunColor.x, sunColor.y, sunColor.z, Mathf.Max(settings.underwaterGodRayIntensity, 0.0f)),
                Absorption = new Vector4(
                    Mathf.Max(absCol.r, 0.005f),
                    Mathf.Max(absCol.g, 0.005f),
                    Mathf.Max(absCol.b, 0.005f),
                    Mathf.Clamp(settings.underwaterAbsorptionScale, 0.05f, 4.0f)),
                ScatterColor = new Vector4(
                    scatCol.r,
                    scatCol.g,
                    scatCol.b,
                    Mathf.Clamp(settings.underwaterAnisotropy, 0.0f, 0.92f)),
                DeepColor = new Vector4(deepCol.r, deepCol.g, deepCol.b, 1.0f),
                CausticsParams = new Vector4(
                    Mathf.Max(settings.underwaterCausticsStrength, 0.0f),
                    0.55f,
                    Mathf.Max(settings.underwaterCausticsDepthFade, 0.5f),
                    Mathf.Clamp(settings.underwaterCausticsDispersion, 0.0f, 2.0f)),
                GodRayParams = new Vector4(
                    Mathf.Clamp(settings.underwaterGodRayMaxDistance, 4.0f, 64.0f),
                    Mathf.Clamp(settings.underwaterGodRaySteps, 8, 24),
                    Mathf.Clamp(settings.waterDepthMeters * 2.5f, 35.0f, 160.0f),
                    frameIdx)
            };

            s_WasActiveLastFrame = true;
            return true;
        }

        internal static void RecordRenderGraphPasses(
            RenderGraph renderGraph,
            ContextContainer frameData,
            TextureHandle colorHandle,
            TextureHandle sceneDepthHandle,
            TextureHandle opaqueDepthHandle,
            TextureHandle dirShadowHandle,
            TextureHandle surfaceAlbedoHandle,
            TextureHandle surfaceNormalHandle,
            TextureHandle oceanDispHandle,
            TextureHandle oceanDerivHandle,
            TextureHandle shallowOutHandle,
            int width,
            int height)
        {
            if (renderGraph == null
                || !colorHandle.IsValid()
                || !sceneDepthHandle.IsValid()
                || !opaqueDepthHandle.IsValid())
            {
                return;
            }

            if (!TryPrepareUnderwaterSnapshot(frameData, width, height, out var snapshot))
                return;

            // Direct sunlight still crosses water when caustic modulation is disabled.
            if (!surfaceAlbedoHandle.IsValid() || !surfaceNormalHandle.IsValid())
                snapshot.SunPath.w = 0.0f;
            bool useSurface = snapshot.SunPath.w > 0.0f;

            var colorDesc = renderGraph.GetTextureDesc(colorHandle);
            colorDesc.name = "OceanUnderwater_SceneColorCopy";
            colorDesc.clearBuffer = false;
            colorDesc.enableRandomWrite = false;
            TextureHandle sceneColorCopy = renderGraph.CreateTexture(colorDesc);

            int halfW = Mathf.Max(1, width / 2);
            int halfH = Mathf.Max(1, height / 2);
            var godRaysDesc = new TextureDesc(halfW, halfH)
            {
                name = "OceanUnderwater_GodRaysHalfRes",
                colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = false
            };
            TextureHandle godRaysHalf = renderGraph.CreateTexture(godRaysDesc);

            // Pass 1: Half-Res Volumetric Underwater God Rays
            using (var builder = renderGraph.AddUnsafePass<GodRaysPassData>(
                "Ocean.UnderwaterGodRays",
                out var passData,
                s_GodRaysSampler))
            {
                passData.Material = s_Material;
                passData.Params = snapshot;
                passData.SceneDepth = sceneDepthHandle;
                passData.OpaqueDepth = opaqueDepthHandle;
                passData.DirShadow = dirShadowHandle;
                passData.GodRaysTarget = godRaysHalf;

                builder.UseTexture(sceneDepthHandle, AccessFlags.Read);
                builder.UseTexture(opaqueDepthHandle, AccessFlags.Read);
                if (dirShadowHandle.IsValid())
                    builder.UseTexture(dirShadowHandle, AccessFlags.Read);
                if (oceanDispHandle.IsValid())
                    builder.UseTexture(oceanDispHandle, AccessFlags.Read);
                if (oceanDerivHandle.IsValid())
                    builder.UseTexture(oceanDerivHandle, AccessFlags.Read);
                if (shallowOutHandle.IsValid())
                    builder.UseTexture(shallowOutHandle, AccessFlags.Read);
                builder.UseTexture(godRaysHalf, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(s_ExecuteGodRaysPass);
            }

            // Pass 2: Full-Res Underwater Optical Composite + Half-Submerged Meniscus Waterline
            using (var builder = renderGraph.AddUnsafePass<CompositePassData>(
                "Ocean.UnderwaterComposite",
                out var passData,
                s_CompositeSampler))
            {
                passData.Material = s_Material;
                passData.Params = snapshot;
                passData.ColorTarget = colorHandle;
                passData.SceneColorCopy = sceneColorCopy;
                passData.SceneDepth = sceneDepthHandle;
                passData.OpaqueDepth = opaqueDepthHandle;
                passData.DirShadow = dirShadowHandle;
                passData.SurfaceAlbedo = useSurface ? surfaceAlbedoHandle : default;
                passData.SurfaceNormal = useSurface ? surfaceNormalHandle : default;
                passData.GodRaysTex = godRaysHalf;

                builder.UseTexture(colorHandle, AccessFlags.ReadWrite);
                builder.UseTexture(sceneColorCopy, AccessFlags.ReadWrite);
                builder.UseTexture(sceneDepthHandle, AccessFlags.Read);
                builder.UseTexture(opaqueDepthHandle, AccessFlags.Read);
                if (dirShadowHandle.IsValid())
                    builder.UseTexture(dirShadowHandle, AccessFlags.Read);
                if (useSurface)
                {
                    builder.UseTexture(surfaceAlbedoHandle, AccessFlags.Read);
                    builder.UseTexture(surfaceNormalHandle, AccessFlags.Read);
                }
                builder.UseTexture(godRaysHalf, AccessFlags.Read);
                if (oceanDispHandle.IsValid())
                    builder.UseTexture(oceanDispHandle, AccessFlags.Read);
                if (oceanDerivHandle.IsValid())
                    builder.UseTexture(oceanDerivHandle, AccessFlags.Read);
                if (shallowOutHandle.IsValid())
                    builder.UseTexture(shallowOutHandle, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(s_ExecuteCompositePass);
            }
        }

        private static void PopulateCommonParams(
            CommandBuffer nativeCmd,
            MaterialPropertyBlock mpb,
            in UnderwaterParamsSnapshot p,
            TextureHandle sceneDepth,
            TextureHandle opaqueDepth,
            TextureHandle dirShadow,
            Texture fallbackWhite)
        {
            mpb.Clear();
            mpb.SetVector(ViewportSizeId, p.ViewportSize);
            mpb.SetVector(HalfSizeId, p.HalfSize);
            mpb.SetVector(SeaParamsId, p.SeaParams);
            mpb.SetVector(SunDirAndElevId, p.SunDirAndElev);
            mpb.SetVector(SunPathId, p.SunPath);
            mpb.SetVector(SunRadianceId, p.SunRadiance);
            mpb.SetVector(AbsorptionId, p.Absorption);
            mpb.SetVector(ScatterColorId, p.ScatterColor);
            mpb.SetVector(DeepColorId, p.DeepColor);
            mpb.SetVector(CausticsParamsId, p.CausticsParams);
            mpb.SetVector(GodRayParamsId, p.GodRayParams);

            nativeCmd.SetGlobalTexture(SceneDepthId, (RenderTargetIdentifier)sceneDepth);
            nativeCmd.SetGlobalTexture(OpaqueDepthId, (RenderTargetIdentifier)opaqueDepth);
            nativeCmd.SetGlobalTexture(DirShadowId, dirShadow.IsValid() ? (RenderTargetIdentifier)dirShadow : fallbackWhite);
        }

        private static void ExecuteGodRaysPass(GodRaysPassData data, UnsafeGraphContext ctx)
        {
            if (data.Material == null)
                return;

            var nativeCmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
            PopulateCommonParams(nativeCmd, s_Mpb, in data.Params, data.SceneDepth, data.OpaqueDepth, data.DirShadow, Texture2D.whiteTexture);

            CoreUtils.SetRenderTarget(nativeCmd, data.GodRaysTarget, ClearFlag.None);
            CoreUtils.DrawFullScreen(nativeCmd, data.Material, s_Mpb, shaderPassId: 0);
        }

        private static void ExecuteCompositePass(CompositePassData data, UnsafeGraphContext ctx)
        {
            if (data.Material == null)
                return;

            var nativeCmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);

            // Snapshot SceneColor (which already contains opaque seabed/hull + double-sided Ocean.shader)
            nativeCmd.CopyTexture(data.ColorTarget, data.SceneColorCopy);

            PopulateCommonParams(nativeCmd, s_Mpb, in data.Params, data.SceneDepth, data.OpaqueDepth, data.DirShadow, Texture2D.whiteTexture);
            nativeCmd.SetGlobalTexture(SceneColorId, (RenderTargetIdentifier)data.SceneColorCopy);
            nativeCmd.SetGlobalTexture(SurfaceAlbedoId, data.SurfaceAlbedo.IsValid() ? (RenderTargetIdentifier)data.SurfaceAlbedo : Texture2D.blackTexture);
            nativeCmd.SetGlobalTexture(SurfaceNormalId, data.SurfaceNormal.IsValid() ? (RenderTargetIdentifier)data.SurfaceNormal : Texture2D.blackTexture);
            nativeCmd.SetGlobalTexture(GodRaysTexId, (RenderTargetIdentifier)data.GodRaysTex);

            CoreUtils.SetRenderTarget(nativeCmd, data.ColorTarget, ClearFlag.None);
            CoreUtils.DrawFullScreen(nativeCmd, data.Material, s_Mpb, shaderPassId: 1);
        }
    }
}
