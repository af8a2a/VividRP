using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    internal sealed class SkyManager : VividSubsystem<SkyManager>
    {
        private static readonly int SkyTextureId = Shader.PropertyToID("_SkyTexture");
        private static readonly int SkyTextureTintId = Shader.PropertyToID("_SkyTextureTint");
        private static readonly int SkyTextureParamsId = Shader.PropertyToID("_SkyTextureParams");
        private static readonly Dictionary<SkyType, ISkyRenderer> s_Renderers = new(new SkyTypeComparer());
        private static readonly VividSkyData s_CachedSkyData = new();
        private static readonly SkyAmbientProbeConvolution s_AmbientProbeConvolution = new();
        private static readonly SkySpecularCache s_SpecularCache = new();
        private static readonly VividSkyAtmosphereSystem s_SkyAtmosphereSystem = new();
        private static readonly VividFogSystem s_FogSystem = new();
        private const bool ForceAmbientProbeConvolutionEveryFrame = true;

        private static bool s_UpdateRequested;
        private static float s_LastUpdateTime;
        private static ISkyRenderer s_ActiveRenderer;
        private static ISkyRenderer s_PendingSkyRenderer;
        private static Camera s_PendingSkyCamera;
        private static int s_SkyUpdateVersion;
        private static int s_PendingSkyUpdateVersion = -1;
        private static bool s_UsingUeSkyEnvironment;
        private static int s_LastManualCaptureVersion = -1;
        private static int s_LastManualCaptureHash;
        private static VividSkyAtmosphereFrameData s_PendingUeAtmosData;
        private static RenderGraphTexture s_PendingUeAtmosDepth;
        private static Rect s_PendingUeAtmosViewport;

        internal static bool IsUsingUeSkyEnvironment => s_UsingUeSkyEnvironment;
        internal static bool PendingSkyInjectionUsesColorOnlyTarget => s_PendingUeAtmosData != null;

        protected override void OnInitialize()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            RegisterRenderer(new HDRISkyRenderer(), resources);
            s_AmbientProbeConvolution.Build(resources);
            s_SpecularCache.Build(resources);
            s_SkyAtmosphereSystem.Build(resources);
            s_FogSystem.Build(resources);
            s_CachedSkyData.Reset();
            s_LastUpdateTime = float.NegativeInfinity;
            s_UpdateRequested = false;
            s_ActiveRenderer = null;
            s_PendingSkyRenderer = null;
            s_PendingSkyCamera = null;
            s_SkyUpdateVersion = 0;
            s_PendingSkyUpdateVersion = -1;
            s_UsingUeSkyEnvironment = false;
            s_LastManualCaptureVersion = -1;
            s_LastManualCaptureHash = 0;
            s_PendingUeAtmosData = null;
            s_PendingUeAtmosDepth = null;
            s_PendingUeAtmosViewport = default;
        }

        protected override void OnDeinitialize()
        {
            foreach (var renderer in s_Renderers.Values)
                renderer.Dispose();

            s_AmbientProbeConvolution.Cleanup();
            s_SpecularCache.Dispose();
            s_SkyAtmosphereSystem.Dispose();
            s_FogSystem.Dispose();
            s_Renderers.Clear();
            s_CachedSkyData.Reset();
            s_LastUpdateTime = float.NegativeInfinity;
            s_UpdateRequested = false;
            s_ActiveRenderer = null;
            s_PendingSkyRenderer = null;
            s_PendingSkyCamera = null;
            s_SkyUpdateVersion = 0;
            s_PendingSkyUpdateVersion = -1;
            s_UsingUeSkyEnvironment = false;
            s_LastManualCaptureVersion = -1;
            s_LastManualCaptureHash = 0;
            s_PendingUeAtmosData = null;
            s_PendingUeAtmosDepth = null;
            s_PendingUeAtmosViewport = default;
        }

        internal static bool UpdateSkyAtmosphereLuts(ContextContainer frameData, CommandBuffer cmd, bool forceStaticLutRebuild = false)
        {
            if (!IsInitialized)
                Initialize();

            return s_SkyAtmosphereSystem.UpdateFrame(frameData, cmd, forceStaticLutRebuild);
        }

        internal static void RecordSkyAtmosphereComposite(
            RasterCommandBuffer cmd,
            VividSkyAtmosphereFrameData atmosData,
            Texture depthTexture,
            MaterialPropertyBlock tempMpb,
            bool skyOnly = false)
        {
            if (!IsInitialized)
                Initialize();

            s_SkyAtmosphereSystem.RecordComposite(cmd, atmosData, depthTexture, tempMpb, skyOnly);
        }

        internal static void RecordSkyAtmosphereComposite(
            CommandBuffer cmd,
            VividSkyAtmosphereFrameData atmosData,
            Texture depthTexture,
            bool skyOnly = false)
        {
            if (!IsInitialized)
                Initialize();

            s_SkyAtmosphereSystem.RecordComposite(cmd, atmosData, depthTexture, skyOnly);
        }

        internal static bool PrepareFogFrame(ContextContainer frameData)
        {
            if (!IsInitialized)
                Initialize();

            return s_FogSystem.PrepareFrame(frameData);
        }

        internal static void DispatchLocalFogVolumeCulling(
            CommandBuffer cmd,
            VividFogFrameData fogData,
            Texture hzbTexture = null)
        {
            if (!IsInitialized)
                Initialize();

            s_FogSystem.DispatchLocalFogVolumeCulling(cmd, fogData, hzbTexture);
        }

        internal static void DispatchVolumetricFog(
            CommandBuffer cmd,
            ContextContainer frameData,
            VividFogFrameData fogData,
            Texture cameraDepthTexture = null)
        {
            if (!IsInitialized)
                Initialize();

            s_FogSystem.DispatchVolumetricFog(cmd, frameData, fogData, cameraDepthTexture);
        }

        internal static void RecordHeightFogComposite(
            RasterCommandBuffer cmd,
            VividFogFrameData fogData,
            Texture depthTexture,
            MaterialPropertyBlock tempMpb)
        {
            if (!IsInitialized)
                Initialize();

            s_FogSystem.RecordComposite(cmd, fogData, depthTexture, tempMpb);
        }

        internal static void RecordHeightFogCompositeCopy(
            RasterCommandBuffer cmd,
            VividFogFrameData fogData,
            Texture inputColor,
            Texture depthTexture,
            MaterialPropertyBlock tempMpb)
        {
            if (!IsInitialized)
                Initialize();

            s_FogSystem.RecordCompositeCopy(cmd, fogData, inputColor, depthTexture, tempMpb);
        }

        internal static void RequestUpdate()
        {
            s_UpdateRequested = true;
        }

        protected override void OnUpdate(ContextContainer frameData, CommandBuffer cmd)
        {
            using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyMarker.Auto())
            {
                UpdateCore(frameData, cmd);
            }
        }

        private static void UpdateCore(ContextContainer frameData, CommandBuffer cmd)
        {
            if (frameData == null)
                return;

            if (!IsInitialized)
                Initialize();

            VividCameraData cameraData;
            VividSkyData skyData;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyFrameDataMarker.Auto())
            {
                cameraData = frameData.GetOrCreate<VividCameraData>();
                skyData = frameData.GetOrCreate<VividSkyData>();
                skyData.Reset();

                s_SkyUpdateVersion++;
                s_PendingSkyRenderer = null;
                s_PendingSkyCamera = null;
                s_PendingSkyUpdateVersion = -1;
                s_PendingUeAtmosData = null;
                s_PendingUeAtmosDepth = null;
                s_PendingUeAtmosViewport = default;
            }

            if (!ShouldUpdateGlobalSkyEnvironment(cameraData))
            {
                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyCopyToFrameMarker.Auto())
                {
                    CopyCachedSkyDataToFrame(skyData, cmd);
                }
                return;
            }

            var activeCamera = cameraData.camera;
            var ueAtmosphere = VividEnvironmentSceneRegistry.ResolveSkyAtmosphere(activeCamera);
            var ueSkyLight = VividEnvironmentSceneRegistry.ResolveSkyLight(activeCamera);
            if (ueAtmosphere != null || ueSkyLight != null)
            {
                UpdateUeEnvironmentCore(frameData, cmd, activeCamera, ueAtmosphere, ueSkyLight, skyData);
                return;
            }

            // Breaking UE5 cutover: scenes without VividSkyAtmosphere / VividSkyLight do not fall back
            // to deprecated legacy HDRP Volumes. Use Tools/VividRP/Environment/Migrate Legacy Sky & Fog to UE5 Components.
            s_UsingUeSkyEnvironment = false;
            s_ActiveRenderer = null;
            if (frameData.Contains<VividSkyAtmosphereFrameData>())
                frameData.Get<VividSkyAtmosphereFrameData>().Reset();

            s_CachedSkyData.Reset();
            using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentMarker.Auto())
            {
                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentSpecularMarker.Auto())
                {
                    UpdateSpecularCubemap(cmd, s_CachedSkyData, false);
                }

                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentDiffuseMarker.Auto())
                {
                    UpdateDiffuseAmbientProbe(cmd, s_CachedSkyData, false);
                }

                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentGlobalsMarker.Auto())
                {
                    BindGlobalSkyTexture(cmd, s_CachedSkyData);
                    s_FogSystem.BindGlobalsForTranslucent(cmd, null, null);
                }
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyCopyToFrameMarker.Auto())
            {
                skyData.CopyFrom(s_CachedSkyData);
            }
        }

        internal static bool PrepareSkyInjection(
            ContextContainer frameData,
            RenderGraphTexture colorTarget,
            RenderGraphTexture depthTexture,
            RenderGraphTexture skyViewLut,
            RenderGraphTexture directionalShadowTexture,
            RenderGraphTexture csmShadowAtlas,
            bool hasConnectedCSMShadowAtlas)
        {
            if (frameData == null)
                return false;

            if (!IsInitialized)
                Initialize();

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            if (!ShouldUpdateGlobalSkyEnvironment(cameraData))
                return false;

            var camera = cameraData?.camera;
            if (ReferenceEquals(s_PendingSkyCamera, camera)
                && s_PendingSkyUpdateVersion == s_SkyUpdateVersion)
            {
                return false;
            }

            // UE5 SkyAtmosphere path: composite FastSky + sun disk + FastAerialPerspective directly.
            var ueAtmosData = frameData.Contains<VividSkyAtmosphereFrameData>()
                ? frameData.Get<VividSkyAtmosphereFrameData>()
                : null;
            if (ueAtmosData != null && ueAtmosData.isActive && ueAtmosData.lutsReady)
            {
                if (ueAtmosData.hasRenderedCompositeThisFrame)
                    return false;

                s_PendingUeAtmosData = ueAtmosData;
                s_PendingUeAtmosDepth = depthTexture;
                s_PendingUeAtmosViewport = ResolveInjectionViewport(cameraData, colorTarget);
                s_PendingSkyRenderer = null;
                s_PendingSkyCamera = camera;
                s_PendingSkyUpdateVersion = s_SkyUpdateVersion;
                return true;
            }

            if (s_ActiveRenderer == null)
                return false;

            var skyData = frameData.GetOrCreate<VividSkyData>();
            if (skyData.activeSkyType == SkyType.None)
                return false;

            var context = BuildRendererContext(frameData, cameraData, skyData.activeSkyType);
            s_ActiveRenderer.PrepareSkyRendering(
                context,
                skyData,
                colorTarget,
                depthTexture,
                skyViewLut,
                directionalShadowTexture,
                csmShadowAtlas,
                hasConnectedCSMShadowAtlas);

            s_PendingUeAtmosData = null;
            s_PendingUeAtmosDepth = null;
            s_PendingSkyRenderer = s_ActiveRenderer;
            s_PendingSkyCamera = camera;
            s_PendingSkyUpdateVersion = s_SkyUpdateVersion;
            return true;
        }

        internal static void RenderSkyInjection(UnsafePassContext context)
        {
            if (s_PendingUeAtmosData != null)
            {
                var cmd = context.GetNativeCommandBuffer();
                cmd.SetViewport(s_PendingUeAtmosViewport);
                var depthTexture = s_PendingUeAtmosDepth != null && s_PendingUeAtmosDepth.innerHandle.IsValid()
                    ? s_PendingUeAtmosDepth.innerHandle.ResolveTexture()
                    : Texture2D.whiteTexture;
                s_SkyAtmosphereSystem.RecordComposite(cmd, s_PendingUeAtmosData, depthTexture, skyOnly: false);
                s_PendingUeAtmosData = null;
                s_PendingUeAtmosDepth = null;
                return;
            }

            if (s_PendingSkyRenderer == null)
                return;

            s_PendingSkyRenderer.RenderSky(context);
            s_PendingSkyRenderer = null;
        }

        internal static RTHandle GetSpecularCubemapHandle()
        {
            if (!IsInitialized)
                Initialize();

            return s_SpecularCache.Cubemap;
        }

        internal static RTHandle GetSkySourceCubemapHandle()
        {
            if (!IsInitialized)
                Initialize();

            return s_SpecularCache.SourceCubemap;
        }

        internal static int GetSpecularCubemapMaxMip(VividSkyData skyData = null)
        {
            if (!IsInitialized)
                Initialize();

            var source = skyData?.specularCubemap;
            if (skyData != null && !s_SpecularCache.HasSource(source))
                return source != null ? Mathf.Max(0, source.mipmapCount - 1) : 0;

            return s_SpecularCache.MaxMipLevel;
        }

        internal static int GetSpecularCubemapResolution(VividSkyData skyData = null)
        {
            if (!IsInitialized)
                Initialize();

            var source = skyData?.specularCubemap;
            if (skyData != null && !s_SpecularCache.HasSource(source))
                return source != null ? Mathf.Max(1, source.width) : 1;

            return s_SpecularCache.Resolution;
        }

        internal static void ImportSpecularCubemap(RenderGraphTexture texture, VividSkyData skyData = null)
        {
            if (texture == null || !PassRecorder.IsPassTextureImportActive)
                return;

            RTHandle handle;
            if (skyData != null && HasValidSkyTexture(skyData.specularCubemap))
            {
                UpdateSpecularCubemap(skyData);
                handle = GetSpecularCubemapHandle();
            }
            else
            {
                handle = s_SpecularCache.FallbackCubemap;
            }

            if (handle != null)
                PassRecorder.ImportTexture(texture, handle);
        }

        internal static void ImportSkySourceCubemap(
            RenderGraphTexture texture,
            VividSkyData skyData = null)
        {
            if (texture == null || !PassRecorder.IsPassTextureImportActive)
                return;

            RTHandle handle;
            if (skyData != null && HasValidSkyTexture(skyData.specularCubemap))
            {
                UpdateSpecularCubemap(skyData);
                handle = GetSkySourceCubemapHandle();
            }
            else
            {
                handle = s_SpecularCache.FallbackCubemap;
            }

            if (handle != null)
                PassRecorder.ImportTexture(texture, handle);
        }

        private static bool NeedsUpdate(ISkyRenderer renderer, SkyType skyType, SkySettingsVolume skySettings, int skyHash, out bool forceRebuild)
        {
            forceRebuild = false;

            if (s_CachedSkyData.activeSkyType != skyType
                || !HasValidSkyTexture(s_CachedSkyData.specularCubemap)
                || !HasValidSkyTexture(s_CachedSkyData.ambientProbeCubemap))
            {
                return true;
            }

            if (renderer != null && renderer.HasPendingBake)
                return true;

            if (s_UpdateRequested)
            {
                forceRebuild = true;
                return true;
            }

            var updateMode = skySettings?.updateMode.value ?? SkyUpdateMode.OnChanged;
            var updatePeriod = skySettings?.updatePeriod.value ?? 0.0f;
            var elapsedTime = Time.realtimeSinceStartup - s_LastUpdateTime;

            switch (updateMode)
            {
                case SkyUpdateMode.OnDemand:
                    return false;
                case SkyUpdateMode.Realtime:
                    if (skyHash != s_CachedSkyData.skyHash)
                        return true;
                    if (updatePeriod <= 0.0f || elapsedTime >= updatePeriod)
                    {
                        forceRebuild = true;
                        return true;
                    }
                    return false;
                default:
                    return skyHash != s_CachedSkyData.skyHash;
            }
        }

        private static void RegisterRenderer(ISkyRenderer renderer, VividRPCoreResources resources)
        {
            renderer.Build(resources);
            s_Renderers[renderer.Type] = renderer;
        }

        private static SkyRendererContext BuildRendererContext(
            ContextContainer frameData,
            VividCameraData cameraData,
            SkyType skyType)
        {
            if (skyType != SkyType.PhysicallyBased)
                return new SkyRendererContext(cameraData, null);

            var exposureData = frameData.Contains<VividExposureData>()
                ? frameData.Get<VividExposureData>()
                : null;

            return new SkyRendererContext(
                cameraData,
                frameData.GetOrCreate<VividLightData>(),
                exposureData);
        }

        private sealed class SkyTypeComparer : IEqualityComparer<SkyType>
        {
            public bool Equals(SkyType x, SkyType y)
            {
                return x == y;
            }

            public int GetHashCode(SkyType obj)
            {
                return (int)obj;
            }
        }

        private static bool ShouldUpdateGlobalSkyEnvironment(VividCameraData cameraData)
        {
            var camera = cameraData?.camera;
            if (camera == null)
                return true;

            return camera.cameraType != CameraType.Preview
                   && camera.cameraType != CameraType.Reflection
                   && !camera.isProcessingRenderRequest;
        }

        private static void CopyCachedSkyDataToFrame(VividSkyData skyData, CommandBuffer cmd)
        {
            skyData?.CopyFrom(s_CachedSkyData);
            s_AmbientProbeConvolution.BindGlobalBuffer(cmd, s_CachedSkyData.ambientProbeCubemap == null);
            BindGlobalSkyTexture(cmd, s_CachedSkyData);
        }

        private static void UpdateUeEnvironmentCore(
            ContextContainer frameData,
            CommandBuffer cmd,
            Camera activeCamera,
            VividSkyAtmosphere ueAtmosphere,
            VividSkyLight ueSkyLight,
            VividSkyData skyData)
        {
            s_UsingUeSkyEnvironment = true;
            s_ActiveRenderer = null;

            var forceRebuild = s_UpdateRequested;
            VividSkyAtmosphereFrameData atmosData = null;
            if (ueAtmosphere != null)
            {
                if (s_SkyAtmosphereSystem.UpdateFrame(frameData, cmd, forceRebuild))
                    atmosData = frameData.Get<VividSkyAtmosphereFrameData>();
            }
            else if (frameData.Contains<VividSkyAtmosphereFrameData>())
            {
                frameData.Get<VividSkyAtmosphereFrameData>().Reset();
            }

            var useSpecifiedCubemap = ueSkyLight != null && ueSkyLight.sourceType == VividSkyLightSourceType.SpecifiedCubemap;
            if (useSpecifiedCubemap)
            {
                if (s_Renderers.TryGetValue(SkyType.HDRI, out var baseRenderer) && baseRenderer is HDRISkyRenderer hdriRenderer)
                {
                    hdriRenderer.UpdateFromSpecifiedCubemap(
                        cmd,
                        ueSkyLight.cubemap,
                        ueSkyLight.lightColor.linear,
                        ueSkyLight.intensity,
                        ueSkyLight.sourceCubemapAngleDeg,
                        s_CachedSkyData,
                        forceRebuild);

                    if (ueAtmosphere == null && ueSkyLight.renderCubemapAsSkyBackground)
                        s_ActiveRenderer = hdriRenderer;
                }
                else
                {
                    s_CachedSkyData.Reset();
                }
            }
            else if (atmosData != null && atmosData.isActive && atmosData.lutsReady)
            {
                var requestedRes = ueSkyLight != null ? ueSkyLight.GetClampedCubemapResolution() : 128;
                var liveHash = VividSkyAtmosphereSystem.ComputeAtmosphereBakeHash(atmosData, ueSkyLight);
                int bakeHash;
                if (ueSkyLight != null && !ueSkyLight.realTimeCapture)
                {
                    var needsManualCapture = forceRebuild
                        || !HasValidSkyTexture(s_SkyAtmosphereSystem.BakedSkyLightCubemap)
                        || s_LastManualCaptureVersion != ueSkyLight.RecaptureVersion
                        || s_SkyAtmosphereSystem.BakedSkyLightCubemap.width != requestedRes;
                    if (needsManualCapture)
                    {
                        s_LastManualCaptureVersion = ueSkyLight.RecaptureVersion;
                        s_LastManualCaptureHash = liveHash;
                    }

                    bakeHash = s_LastManualCaptureHash;
                }
                else
                {
                    bakeHash = liveHash;
                }

                if (s_SkyAtmosphereSystem.BakeSkyLightCubemap(cmd, atmosData, requestedRes, bakeHash, forceRebuild, out var didRebake))
                {
                    var tint = ueSkyLight != null ? ueSkyLight.lightColor.linear : Color.white;
                    var exposure = ueSkyLight != null ? Mathf.Max(0.0f, ueSkyLight.intensity) : 1.0f;
                    var bakedCubemap = s_SkyAtmosphereSystem.BakedSkyLightCubemap;
                    var previousContentHash = s_CachedSkyData.skyContentHash;

                    s_CachedSkyData.activeSkyType = SkyType.PhysicallyBased;
                    s_CachedSkyData.specularCubemap = bakedCubemap;
                    s_CachedSkyData.ambientProbeCubemap = bakedCubemap;
                    s_CachedSkyData.tint = new Color(Mathf.Max(0.0f, tint.r), Mathf.Max(0.0f, tint.g), Mathf.Max(0.0f, tint.b), 1.0f);
                    s_CachedSkyData.exposure = exposure;
                    s_CachedSkyData.rotation = 0.0f;
                    s_CachedSkyData.ambientProbeTint = s_CachedSkyData.tint;
                    s_CachedSkyData.ambientProbeExposure = exposure;
                    s_CachedSkyData.ambientProbeRotation = 0.0f;
                    s_CachedSkyData.skyHash = bakeHash;
                    s_CachedSkyData.skyContentHash = bakeHash;
                    s_CachedSkyData.ambientProbeHash = bakeHash;
                    s_CachedSkyData.specularCubemapDirty = didRebake || forceRebuild || previousContentHash != bakeHash;
                }
                else
                {
                    s_CachedSkyData.Reset();
                }
            }
            else
            {
                s_CachedSkyData.Reset();
            }

            s_LastUpdateTime = Time.realtimeSinceStartup;
            s_UpdateRequested = false;

            using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentMarker.Auto())
            {
                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentSpecularMarker.Auto())
                {
                    UpdateSpecularCubemap(cmd, s_CachedSkyData, forceRebuild, ueSkyLight);
                }

                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentDiffuseMarker.Auto())
                {
                    UpdateDiffuseAmbientProbe(cmd, s_CachedSkyData, forceRebuild, activeCamera, ueSkyLight);
                }

                using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyEnvironmentGlobalsMarker.Auto())
                {
                    BindGlobalSkyTexture(cmd, s_CachedSkyData);
                    s_FogSystem.BindGlobalsForTranslucent(cmd, atmosData, null);
                }
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemSkyCopyToFrameMarker.Auto())
            {
                skyData.CopyFrom(s_CachedSkyData);
            }
        }

        private static Rect ResolveInjectionViewport(VividCameraData cameraData, RenderGraphTexture colorTarget)
        {
            var width = colorTarget?.desc?.Width ?? 0;
            var height = colorTarget?.desc?.Height ?? 0;

            if (width <= 0)
                width = cameraData?.actualWidth > 0 ? cameraData.actualWidth : cameraData?.pixelWidth ?? 0;
            if (height <= 0)
                height = cameraData?.actualHeight > 0 ? cameraData.actualHeight : cameraData?.pixelHeight ?? 0;
            if (width <= 0)
                width = Mathf.Max(1, Screen.width);
            if (height <= 0)
                height = Mathf.Max(1, Screen.height);

            return new Rect(0.0f, 0.0f, width, height);
        }

        private static void UpdateSpecularCubemap(CommandBuffer cmd, VividSkyData skyData, bool forceRebuild = false, VividSkyLight skyLight = null)
        {
            var source = skyData?.specularCubemap;
            s_SpecularCache.Update(
                cmd,
                source,
                ResolveSkyContentHash(skyData),
                ResolveSkyReflectionResolution(source, skyLight),
                forceRebuild || (skyData?.specularCubemapDirty == true));
            if (skyData != null)
                skyData.specularCubemapDirty = false;
        }

        private static void UpdateSpecularCubemap(VividSkyData skyData)
        {
            var source = skyData?.specularCubemap;
            s_SpecularCache.Update(
                source,
                ResolveSkyContentHash(skyData),
                ResolveSkyReflectionResolution(source, null));
        }

        private static void UpdateDiffuseAmbientProbe(CommandBuffer cmd, VividSkyData skyData, bool forceRebuild, Camera camera = null, VividSkyLight skyLight = null)
        {
            var useDefaultAmbientProbe = skyData == null || skyData.ambientProbeCubemap == null;
            var fogParameters = BuildVolumetricAmbientProbeFogParameters(camera, skyLight);
            var inputScale = useDefaultAmbientProbe
                ? Vector4.one
                : BuildAmbientProbeInputScale(skyData.ambientProbeTint, skyData.ambientProbeExposure);
            var ambientProbeHash = BuildVolumetricAmbientProbeHash(
                skyData?.ambientProbeHash ?? 0,
                fogParameters,
                inputScale);
            if (!useDefaultAmbientProbe)
            {
                s_AmbientProbeConvolution.RequestUpdate(
                    cmd,
                    skyData.ambientProbeCubemap,
                    ambientProbeHash,
                    fogParameters,
                    forceRebuild || ForceAmbientProbeConvolutionEveryFrame,
                    inputScale);
            }

            s_AmbientProbeConvolution.BindGlobalBuffer(cmd, useDefaultAmbientProbe);
        }

        internal static bool HasValidSkyTexture(Texture texture)
        {
            if (texture == null
                || texture.dimension != TextureDimension.Cube
                || texture.width <= 0
                || texture.height <= 0)
            {
                return false;
            }

            return texture is not RenderTexture renderTexture || renderTexture.IsCreated();
        }

        internal static int GetSkyTextureContentHash(Texture texture)
        {
            if (!HasValidSkyTexture(texture))
                return 0;

            unchecked
            {
                var hash = 17;
                hash = (hash * 397) ^ texture.imageContentsHash.GetHashCode();
                hash = (hash * 397) ^ texture.width;
                hash = (hash * 397) ^ texture.height;
                hash = (hash * 397) ^ texture.mipmapCount;
                hash = (hash * 397) ^ texture.graphicsFormat.GetHashCode();
                hash = (hash * 397) ^ texture.dimension.GetHashCode();
                return hash;
            }
        }

        private static int ResolveSkyContentHash(VividSkyData skyData)
        {
            if (skyData == null)
                return 0;

            return skyData.skyContentHash != 0
                ? skyData.skyContentHash
                : GetSkyTextureContentHash(skyData.specularCubemap);
        }

        private static int ResolveSkyReflectionResolution(Texture source, VividSkyLight skyLight = null)
        {
            var requestedResolution = skyLight != null
                ? skyLight.GetClampedCubemapResolution()
                : SkySettingsVolume.GetSkyReflectionResolution(VividVolumeManagerUtility.GetSkySettingsVolume());
            return source != null
                ? Mathf.Clamp(requestedResolution, 1, Mathf.Max(1, source.width))
                : requestedResolution;
        }

        private static Vector4 BuildVolumetricAmbientProbeFogParameters(Camera camera = null, VividSkyLight skyLight = null)
        {
            var heightFog = VividEnvironmentSceneRegistry.ResolveExponentialHeightFog(camera);
            var scatterIntensity = skyLight != null ? Mathf.Max(skyLight.volumetricScatteringIntensity, 0.0f) : 1.0f;

            if (heightFog != null && heightFog.enableVolumetricFog)
            {
                return new Vector4(
                    scatterIntensity,
                    Mathf.Clamp(heightFog.volumetricFogScatteringDistribution, -0.95f, 0.95f),
                    0.0f,
                    0.0f);
            }

            if (heightFog == null && VividEnvironmentSceneRegistry.LocalFogVolumeCount > 0)
            {
                return new Vector4(scatterIntensity, 0.2f, 0.0f, 0.0f);
            }

            return Vector4.zero;
        }

        private static Vector4 BuildAmbientProbeInputScale(Color tint, float exposure)
        {
            var safeExposure = Mathf.Max(exposure, 0.0f);
            return new Vector4(
                Mathf.Max(tint.r, 0.0f) * safeExposure,
                Mathf.Max(tint.g, 0.0f) * safeExposure,
                Mathf.Max(tint.b, 0.0f) * safeExposure,
                1.0f);
        }

        private static int BuildVolumetricAmbientProbeHash(
            int ambientProbeHash,
            Vector4 fogParameters,
            Vector4 inputScale)
        {
            unchecked
            {
                var hash = ambientProbeHash;
                hash = (hash * 397) ^ fogParameters.x.GetHashCode();
                hash = (hash * 397) ^ fogParameters.y.GetHashCode();
                hash = (hash * 397) ^ fogParameters.z.GetHashCode();
                hash = (hash * 397) ^ fogParameters.w.GetHashCode();
                hash = (hash * 397) ^ inputScale.x.GetHashCode();
                hash = (hash * 397) ^ inputScale.y.GetHashCode();
                hash = (hash * 397) ^ inputScale.z.GetHashCode();
                return hash;
            }
        }

        private static void BindGlobalSkyTexture(CommandBuffer cmd, VividSkyData skyData)
        {
            if (cmd == null)
                return;

            var skyTextureHandle = GetSpecularCubemapHandle();
            if (skyTextureHandle != null)
                cmd.SetGlobalTexture(SkyTextureId, skyTextureHandle);

            var hasActiveSky = skyData != null && skyData.activeSkyType != SkyType.None;
            var skyTextureTint = hasActiveSky ? skyData.tint : Color.white;
            var skyTextureParams = BuildSkyTextureParams(
                hasActiveSky ? GetSpecularCubemapMaxMip(skyData) : 0,
                hasActiveSky ? skyData.exposure : 1.0f,
                hasActiveSky ? skyData.rotation : 0.0f,
                hasActiveSky);

            cmd.SetGlobalVector(SkyTextureTintId, skyTextureTint);
            cmd.SetGlobalVector(SkyTextureParamsId, skyTextureParams);
        }

        private static Vector4 BuildSkyTextureParams(int maxMip, float intensityMultiplier, float rotation, bool enabled)
        {
            return new Vector4(
                Mathf.Max(intensityMultiplier, 0.0f),
                rotation,
                Mathf.Max(0, maxMip),
                enabled ? 1.0f : 0.0f);
        }
    }
}
