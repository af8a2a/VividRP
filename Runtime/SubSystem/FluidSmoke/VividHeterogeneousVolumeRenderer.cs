using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime.Lighting;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime
{
    /// <summary>
    /// UE 5.7.4 <c>HeterogeneousVolumes</c> (<c>LiveShadingPipeline</c>) renderer for real-time
    /// <see cref="VividFluidSmokeVolume"/> instances.
    /// Executes ExistenceMask -> 3D LightingCache (Directional + VSM + Local Punctual + Self-Shadow + SkyLight SH)
    /// -> SingleScattering Raymarch (BlueNoise jitter + Reversed-Z depth clipping + UE Fog fusion)
    /// -> Upsample / Bilateral or Gaussian Filter -> Composite (UAV Compute or hardware Blend One SrcAlpha).
    /// Zero managed heap allocations after resource warmup.
    /// </summary>
    public static class VividHeterogeneousVolumeRenderer
    {
        private const int MaxDirectionalLightsUpload = 4;
        private const int MaxSortedVolumes = 64;
        private const float DefaultLightingCacheVoxelBias = 0.5f;

        private static readonly ProfilingSampler s_ClearSampler = new("HeterogeneousVolume.Clear");
        private static readonly ProfilingSampler s_ExistenceSampler = new("HeterogeneousVolume.ExistenceMask");
        private static readonly ProfilingSampler s_LightingCacheSampler = new("HeterogeneousVolume.LightingCache");
        private static readonly ProfilingSampler s_SingleScatteringSampler = new("HeterogeneousVolume.SingleScattering");
        private static readonly ProfilingSampler s_UpsampleSampler = new("HeterogeneousVolume.Upsample");
        private static readonly ProfilingSampler s_FilterSampler = new("HeterogeneousVolume.Filter");
        private static readonly ProfilingSampler s_CompositeSampler = new("HeterogeneousVolume.Composite");

        // Constant buffer & parameter IDs
        private static readonly int HvCBId = Shader.PropertyToID("VividHeterogeneousVolumeCB");
        private static readonly int SvtCBId = Shader.PropertyToID("VividSparseVolumeCB");
        private static readonly int HvClipToRelWorldId = Shader.PropertyToID("_HVClipToRelWorld");
        private static readonly int HvZBufferParamsId = Shader.PropertyToID("_HVZBufferParams");
        private static readonly int FluidDensityTempId = Shader.PropertyToID("_FluidDensityTemp");
        private static readonly int SvtPageTableAId = Shader.PropertyToID("_SVTPageTableA");
        private static readonly int SvtPageTableBId = Shader.PropertyToID("_SVTPageTableB");
        private static readonly int SvtPhysicalTileDataId = Shader.PropertyToID("_SVTPhysicalTileData");
        private static readonly int HvExistenceMaskId = Shader.PropertyToID("_HVExistenceMask");
        private static readonly int HvLightingCacheId = Shader.PropertyToID("_HVLightingCache");
        private static readonly int HvAmbientProbeBufferId = Shader.PropertyToID("_VividEnvAmbientProbeBuffer");
        private static readonly int HvCameraDepthTextureId = Shader.PropertyToID("_HVCameraDepthTexture");

        private static readonly int RwExistenceMaskId = Shader.PropertyToID("_RWExistenceMask");
        private static readonly int RwLightingCacheTextureId = Shader.PropertyToID("_RWLightingCacheTexture");
        private static readonly int RwLightingTextureId = Shader.PropertyToID("_RWLightingTexture");
        private static readonly int RwBeerShadowMapTextureId = Shader.PropertyToID("_RWBeerShadowMapTexture");

        // Camera-space BeerShadowMap global bindings (for Particles / Transparent Unlit / SheerFabric / Glass)
        private static readonly int VividHvBeerShadowMapParamsId = Shader.PropertyToID("_VividHvBeerShadowMapParams");
        private static readonly int VividHvBeerShadowMapId = Shader.PropertyToID("_VividHvBeerShadowMap");
        private static readonly int VividHvScreenRadianceId = Shader.PropertyToID("_VividHvScreenRadiance");

        private static readonly int HvInputRadianceId = Shader.PropertyToID("_HVInputRadiance");
        private static readonly int RwUpsampledTextureId = Shader.PropertyToID("_RWUpsampledTexture");
        private static readonly int RwFilteredTextureId = Shader.PropertyToID("_RWFilteredTexture");
        private static readonly int RwColorTextureId = Shader.PropertyToID("_RWColorTexture");
        private static readonly int HvCompositeRadianceTexId = Shader.PropertyToID("_HVCompositeRadianceTex");

        // Light buffer IDs (matching VividLightFetch.hlsl)
        private static readonly int DirectionalLightsId = Shader.PropertyToID("_DirectionalLights");
        private static readonly int DirectionalLightCountId = Shader.PropertyToID("_DirectionalLightCount");
        private static readonly int MainDirectionalLightIndexId = Shader.PropertyToID("_MainDirectionalLightIndex");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int VisibleLocalLightSlotsId = Shader.PropertyToID("_VisibleLocalLightSlots");
        private static readonly int VisibleLocalLightCountId = Shader.PropertyToID("_VisibleLocalLightCount");

        private sealed class VolumeRenderState : IDisposable
        {
            public Vector3Int CacheResolution;
            public RenderTexture ExistenceMask;
            public RenderTexture LightingCache;
            public int LastTouchedFrame = -1;

            public void EnsureTextures(Vector3Int cacheRes)
            {
                if (CacheResolution == cacheRes
                    && ExistenceMask != null && ExistenceMask.IsCreated()
                    && LightingCache != null && LightingCache.IsCreated())
                {
                    return;
                }

                Dispose();
                ExistenceMask = Create3D(cacheRes, GraphicsFormat.R8_UNorm, "VividHVExistenceMask");
                LightingCache = Create3D(cacheRes, GraphicsFormat.R16G16B16A16_SFloat, "VividHVLightingCache");
                CacheResolution = cacheRes;
            }

            public void Dispose()
            {
                DestroyRT(ref ExistenceMask);
                DestroyRT(ref LightingCache);
                CacheResolution = Vector3Int.zero;
            }
        }

        private struct VolumeSortEntry
        {
            public VividFluidSmokeVolume Volume;
            public VividSparseVolumeComponent SparseVolume;
            public bool IsSparse;
            public VividSparseVolumeStreamingManager.SvtRenderBinding SvtBinding;
            public int Priority;
            public float NearDistanceSq;
            public float CenterDistanceSq;
        }

        private static readonly Dictionary<EntityId, VolumeRenderState> s_RenderStates = new(16);
        private static readonly List<EntityId> s_StaleIds = new(16);
        private static readonly VolumeSortEntry[] s_SortScratch = new VolumeSortEntry[MaxSortedVolumes];
        private static readonly VividLightData.DirectionalLightData[] s_DirLightScratch = new VividLightData.DirectionalLightData[MaxDirectionalLightsUpload];
        private static readonly Vector4[] s_FallbackShData =
        {
            new Vector4(0.0f, 0.0f, 0.0f, 0.15f),
            new Vector4(0.0f, 0.0f, 0.0f, 0.17f),
            new Vector4(0.0f, 0.0f, 0.0f, 0.22f),
            Vector4.zero,
            Vector4.zero,
            Vector4.zero,
            Vector4.zero
        };

        private static ComputeShader s_LiveShadingCompute;
        private static int s_ClearRadianceKernel = -1;
        private static int s_BuildExistenceKernel = -1;
        private static int s_LightingCacheKernel = -1;
        private static int s_SingleScatteringKernel = -1;

        private static ComputeShader s_CompositeCompute;
        private static int s_UpsampleKernel = -1;
        private static int s_FilterKernel = -1;
        private static int s_CompositeKernel = -1;

        private static Material s_CompositeMaterial;
        private static MaterialPropertyBlock s_CompositeMpb;

        private static RenderTexture s_ScaledRadianceRT;
        private static RenderTexture s_BeerShadowMapRT;
        private static RenderTexture s_UpsampledRadianceRT;
        private static RenderTexture s_FilteredRadianceRT;
        private static Vector2Int s_ScaledRadianceSize;
        private static Vector2Int s_FullRadianceSize;

        private static GraphicsBuffer s_DirectionalLightsBuffer;
        private static GraphicsBuffer s_FallbackLocalLightShadingBuffer;
        private static GraphicsBuffer s_FallbackUintBuffer;
        private static GraphicsBuffer s_FallbackAmbientProbeBuffer;
        private static Texture2D s_FallbackFarDepthTex;
        private static Texture2D s_FallbackBeerShadowMapTex;
        private static Texture2D s_FallbackScreenRadianceTex;
        private static RenderTexture s_FallbackSvtPageTable;
        private static Texture3D s_FallbackSvtTileData;

        private static bool s_Initialized;
        private static int s_LastPruneFrame = -1;

        public static bool IsReady =>
            s_LiveShadingCompute != null
            && s_ClearRadianceKernel >= 0
            && s_BuildExistenceKernel >= 0
            && s_LightingCacheKernel >= 0
            && s_SingleScatteringKernel >= 0
            && s_CompositeCompute != null
            && s_UpsampleKernel >= 0
            && s_FilterKernel >= 0
            && s_CompositeKernel >= 0
            && s_CompositeMaterial != null;

        /// <summary>
        /// Exposes the current camera-space BeerShadowMap (<c>float4(T0, T1, Tau0, Tau1)</c>) for diagnostics and verification.
        /// </summary>
        public static RenderTexture CurrentBeerShadowMap => s_BeerShadowMapRT;

        /// <summary>
        /// Publishes safe disabled BeerShadowMap globals when no smoke volumes rendered this frame,
        /// preventing stale occlusion or unbound SRVs in downstream particle/transparent shaders.
        /// </summary>
        public static void BindInactiveBeerShadowMapGlobals(CommandBuffer cmd)
        {
            if (cmd == null)
                return;

            EnsureSharedBuffers();
            cmd.SetGlobalVector(VividHvBeerShadowMapParamsId, Vector4.zero);
            cmd.SetGlobalTexture(VividHvBeerShadowMapId, s_FallbackBeerShadowMapTex);
            cmd.SetGlobalTexture(VividHvScreenRadianceId, s_FallbackScreenRadianceTex);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (s_Initialized && IsReady)
                return;

            s_LiveShadingCompute = VividFluidSmokeResources.ResolveHeterogeneousVolumeLiveShadingCompute();
            s_ClearRadianceKernel = FindKernel(s_LiveShadingCompute, "ClearLightingRadianceCS");
            s_BuildExistenceKernel = FindKernel(s_LiveShadingCompute, "BuildExistenceMaskCS");
            s_LightingCacheKernel = FindKernel(s_LiveShadingCompute, "RenderLightingCacheWithLiveShadingCS");
            s_SingleScatteringKernel = FindKernel(s_LiveShadingCompute, "RenderSingleScatteringWithLiveShadingCS");

            s_CompositeCompute = VividFluidSmokeResources.ResolveHeterogeneousVolumeCompositeCompute();
            s_UpsampleKernel = FindKernel(s_CompositeCompute, "HeterogeneousVolumesUpsampleCS");
            s_FilterKernel = FindKernel(s_CompositeCompute, "HeterogeneousVolumesFilterCS");
            s_CompositeKernel = FindKernel(s_CompositeCompute, "HeterogeneousVolumesCompositeCS");

            var compositeShader = VividFluidSmokeResources.ResolveHeterogeneousVolumeCompositeShader();
            if (compositeShader != null)
            {
                if (s_CompositeMaterial != null)
                    CoreUtils.Destroy(s_CompositeMaterial);
                s_CompositeMaterial = CoreUtils.CreateEngineMaterial(compositeShader);
            }

            if (s_CompositeMpb == null)
                s_CompositeMpb = new MaterialPropertyBlock();

            EnsureSharedBuffers();
            s_Initialized = true;
        }

        public static void Deinitialize()
        {
            foreach (var kvp in s_RenderStates)
                kvp.Value?.Dispose();
            s_RenderStates.Clear();
            s_StaleIds.Clear();

            DestroyRT(ref s_ScaledRadianceRT);
            DestroyRT(ref s_BeerShadowMapRT);
            DestroyRT(ref s_UpsampledRadianceRT);
            DestroyRT(ref s_FilteredRadianceRT);
            s_ScaledRadianceSize = Vector2Int.zero;
            s_FullRadianceSize = Vector2Int.zero;

            ReleaseBuffer(ref s_DirectionalLightsBuffer);
            ReleaseBuffer(ref s_FallbackLocalLightShadingBuffer);
            ReleaseBuffer(ref s_FallbackUintBuffer);
            ReleaseBuffer(ref s_FallbackAmbientProbeBuffer);

            if (s_FallbackFarDepthTex != null)
            {
                CoreUtils.Destroy(s_FallbackFarDepthTex);
                s_FallbackFarDepthTex = null;
            }

            if (s_FallbackBeerShadowMapTex != null)
            {
                CoreUtils.Destroy(s_FallbackBeerShadowMapTex);
                s_FallbackBeerShadowMapTex = null;
            }

            if (s_FallbackScreenRadianceTex != null)
            {
                CoreUtils.Destroy(s_FallbackScreenRadianceTex);
                s_FallbackScreenRadianceTex = null;
            }

            DestroyRT(ref s_FallbackSvtPageTable);

            if (s_FallbackSvtTileData != null)
            {
                CoreUtils.Destroy(s_FallbackSvtTileData);
                s_FallbackSvtTileData = null;
            }

            if (s_CompositeMaterial != null)
            {
                CoreUtils.Destroy(s_CompositeMaterial);
                s_CompositeMaterial = null;
            }

            s_LiveShadingCompute = null;
            s_CompositeCompute = null;
            s_ClearRadianceKernel = -1;
            s_BuildExistenceKernel = -1;
            s_LightingCacheKernel = -1;
            s_SingleScatteringKernel = -1;
            s_UpsampleKernel = -1;
            s_FilterKernel = -1;
            s_CompositeKernel = -1;
            s_Initialized = false;
            s_LastPruneFrame = -1;
        }

        // 0 = auto (use Application.isPlaying), 1 = force playing (non-blocking), -1 = force edit mode (sync load)
        internal static int s_OverridePlayModeForTesting;

        internal static bool ResolveRecordComputeAllowSyncLoad()
        {
            if (s_OverridePlayModeForTesting > 0)
                return false;
            if (s_OverridePlayModeForTesting < 0)
                return true;
            return !Application.isPlaying;
        }

        /// <summary>
        /// Executes only the compute stages of UE 5.7.4 HeterogeneousVolumes (Clear -> ExistenceMask
        /// -> LightingCache -> SingleScattering -> Upsample -> Filter) and stores the resulting
        /// premultiplied radiance/transmittance texture on <see cref="VividFluidSmokeFrameData.compositeRadianceTex"/>
        /// for downstream raster composition. Zero managed heap allocations after warmup.
        /// </summary>
        public static void RecordCompute(
            CommandBuffer cmd,
            ContextContainer frameData,
            VividFluidSmokeFrameData smokeData,
            int fullWidth,
            int fullHeight,
            Texture depthTexture)
        {
            if (cmd == null || smokeData == null || !smokeData.isActive
                || (smokeData.activeVolumes.Count == 0 && smokeData.activeSparseVolumes.Count == 0)
                || smokeData.renderedThisFrame || fullWidth <= 0 || fullHeight <= 0)
            {
                return;
            }

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                    return;
            }

            EnsureSharedBuffers();

            var cameraData = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()
                : null;
            var camera = cameraData?.camera;
            if (camera == null)
                return;

            int frameIndex = cameraData != null ? cameraData.frameIndex : Time.frameCount;
            var viewMat = camera.worldToCameraMatrix;
            var projMat = cameraData != null ? cameraData.GetProjectionMatrixNoJitter() : camera.projectionMatrix;
            var cameraPosWS = camera.transform.position;
            var nearClip = Mathf.Max(camera.nearClipPlane, 0.01f);
            var farClip = Mathf.Max(camera.farClipPlane, nearClip + 0.1f);

            var lightData = frameData != null && frameData.Contains<VividLightData>() ? frameData.Get<VividLightData>() : null;
            var shadowData = frameData != null && frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
            var fogData = frameData != null && frameData.Contains<VividFogFrameData>() ? frameData.Get<VividFogFrameData>() : null;

            GatherLighting(
                lightData,
                camera,
                frameIndex,
                out var uploadedDirCount,
                out var mainDirIndex,
                out var primaryDirWS,
                out var primaryDirColor,
                out var hasPrimaryDir,
                out var localLightPool,
                out var visibleLocalSlots,
                out var localLightCap,
                out var visibleLocalCount);

            var exposureData = frameData != null && frameData.Contains<VividExposureData>()
                ? frameData.Get<VividExposureData>()
                : null;
            var preExposureBuf = VividAutoExposureSystem.ResolvePreExposureBuffer(exposureData);

            bool hasVsm = shadowData != null && shadowData.virtualShadowMapRendered;
            bool applyFog = fogData != null && fogData.isActive;
            bool allowSyncLoad = ResolveRecordComputeAllowSyncLoad();

            ExecutePipeline(
                cmd,
                smokeData.activeVolumes,
                smokeData.activeSparseVolumes,
                colorTarget: null,
                depthTexture ?? s_FallbackFarDepthTex,
                fullWidth,
                fullHeight,
                cameraPosWS,
                viewMat,
                projMat,
                nearClip,
                farClip,
                frameIndex,
                uploadedDirCount,
                mainDirIndex,
                primaryDirWS,
                primaryDirColor,
                hasPrimaryDir,
                localLightPool,
                visibleLocalSlots,
                localLightCap,
                visibleLocalCount,
                shadowData,
                hasVsm,
                preExposureBuf,
                applyFog,
                bindFallbackAmbientProbe: false,
                smokeData,
                allowSyncLoad: allowSyncLoad);

            smokeData.renderedThisFrame = true;
            PruneStaleRenderStatesIfNeeded(Time.frameCount);
        }

        /// <summary>
        /// Composites the precomputed HV radiance/transmittance texture onto the active RenderGraph color attachment
        /// using hardware <c>Blend One SrcAlpha</c>. Zero managed heap allocations.
        /// </summary>
        public static void RecordRasterComposite(
            RasterCommandBuffer cmd,
            VividFluidSmokeFrameData smokeData,
            MaterialPropertyBlock mpb)
        {
            if (cmd == null || smokeData == null || !smokeData.isActive || smokeData.compositedThisFrame
                || smokeData.compositeRadianceTex == null || s_CompositeMaterial == null)
            {
                return;
            }

            var block = mpb ?? s_CompositeMpb;
            block.Clear();
            block.SetTexture(HvCompositeRadianceTexId, smokeData.compositeRadianceTex);
            CoreUtils.DrawFullScreen(cmd, s_CompositeMaterial, block, 0);
            smokeData.compositedThisFrame = true;
        }

        /// <summary>
        /// Renders and composites all active fluid smoke volumes for the current camera using UE 5.7.4
        /// HeterogeneousVolumes LiveShadingPipeline. Zero managed heap allocations after warmup.
        /// </summary>
        public static void RecordRender(
            CommandBuffer cmd,
            ContextContainer frameData,
            VividFluidSmokeFrameData smokeData,
            RenderTexture colorTarget,
            Texture depthTexture)
        {
            if (cmd == null || smokeData == null || !smokeData.isActive
                || (smokeData.activeVolumes.Count == 0 && smokeData.activeSparseVolumes.Count == 0)
                || colorTarget == null)
                return;

            if (!smokeData.renderedThisFrame)
                RecordCompute(cmd, frameData, smokeData, Mathf.Max(1, colorTarget.width), Mathf.Max(1, colorTarget.height), depthTexture);

            if (smokeData.compositedThisFrame || smokeData.compositeRadianceTex == null || !IsReady)
                return;

            var activeRadiance = smokeData.compositeRadianceTex;
            int fullWidth = Mathf.Max(1, colorTarget.width);
            int fullHeight = Mathf.Max(1, colorTarget.height);
            int fullGroupsX = CoreUtils.DivRoundUp(fullWidth, 8);
            int fullGroupsY = CoreUtils.DivRoundUp(fullHeight, 8);

            using (new ProfilingScope(cmd, s_CompositeSampler))
            {
                if (colorTarget.enableRandomWrite && activeRadiance.width == fullWidth && activeRadiance.height == fullHeight)
                {
                    var postCb = new VividHeterogeneousVolumeCB
                    {
                        _HVViewportAndDownsample = new Vector4(fullWidth, fullHeight, activeRadiance.width, activeRadiance.height)
                    };
                    ConstantBuffer.Push(cmd, postCb, s_CompositeCompute, HvCBId);
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_CompositeKernel, HvInputRadianceId, activeRadiance);
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_CompositeKernel, RwColorTextureId, colorTarget);
                    cmd.DispatchCompute(s_CompositeCompute, s_CompositeKernel, fullGroupsX, fullGroupsY, 1);
                }
                else
                {
                    s_CompositeMpb.Clear();
                    s_CompositeMpb.SetTexture(HvCompositeRadianceTexId, activeRadiance);
                    cmd.SetRenderTarget(colorTarget);
                    CoreUtils.DrawFullScreen(cmd, s_CompositeMaterial, s_CompositeMpb, 0);
                }
            }

            smokeData.compositedThisFrame = true;
        }

        /// <summary>
        /// Standalone render entrypoint for deterministic GPU verification without requiring a full RenderGraph frame.
        /// </summary>
        public static bool RenderVolumesStandalone(
            CommandBuffer cmd,
            List<VividFluidSmokeVolume> volumes,
            RenderTexture colorTarget,
            Texture depthTexture,
            Vector3 cameraPosWS,
            Matrix4x4 worldToCameraMatrix,
            Matrix4x4 projectionMatrix,
            float nearClip,
            float farClip,
            Vector3 dirLightToLightWS,
            Color dirLightColorLinear,
            int frameIndex = 0)
        {
            if (cmd == null || volumes == null || volumes.Count == 0 || colorTarget == null)
                return false;

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                    return false;
            }

            EnsureSharedBuffers();

            var preExp = VividAutoExposureSystem.GetOrCreateDefaultExposureBuffer();
            var dirVec = dirLightToLightWS.sqrMagnitude > 1e-6f ? dirLightToLightWS.normalized : Vector3.up;
            var dirCol = new Vector3(dirLightColorLinear.r, dirLightColorLinear.g, dirLightColorLinear.b);

            ExecutePipeline(
                cmd,
                volumes,
                sparseVolumes: null,
                colorTarget,
                depthTexture ?? s_FallbackFarDepthTex,
                Mathf.Max(1, colorTarget.width),
                Mathf.Max(1, colorTarget.height),
                cameraPosWS,
                worldToCameraMatrix,
                projectionMatrix,
                Mathf.Max(nearClip, 0.01f),
                Mathf.Max(farClip, nearClip + 0.1f),
                frameIndex,
                uploadedDirCount: 0,
                mainDirIndex: -1,
                primaryDirWS: dirVec,
                primaryDirColor: dirCol,
                hasPrimaryDir: dirCol.sqrMagnitude > 1e-6f,
                localLightPool: s_FallbackLocalLightShadingBuffer,
                visibleLocalSlots: s_FallbackUintBuffer,
                localLightCap: 0,
                visibleLocalCount: 0,
                shadowData: null,
                hasVsm: false,
                preExposureBuf: preExp,
                applyFog: false,
                bindFallbackAmbientProbe: true,
                smokeData: null,
                allowSyncLoad: true);

            return true;
        }

        /// <summary>
        /// Standalone render entrypoint for deterministic GPU verification of offline Sparse Volume Textures (SVT / OpenVDB).
        /// </summary>
        public static bool RenderSparseVolumesStandalone(
            CommandBuffer cmd,
            List<VividSparseVolumeComponent> sparseVolumes,
            RenderTexture colorTarget,
            Texture depthTexture,
            Vector3 cameraPosWS,
            Matrix4x4 worldToCameraMatrix,
            Matrix4x4 projectionMatrix,
            float nearClip,
            float farClip,
            Vector3 dirLightToLightWS,
            Color dirLightColorLinear,
            int frameIndex = 0,
            bool allowSyncLoad = true,
            bool allowSyncUpgrade = false)
        {
            if (cmd == null || sparseVolumes == null || sparseVolumes.Count == 0 || colorTarget == null)
                return false;

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                    return false;
            }

            VividSparseVolumeStreamingManager.Initialize();
            EnsureSharedBuffers();

            var preExp = VividAutoExposureSystem.GetOrCreateDefaultExposureBuffer();
            var dirVec = dirLightToLightWS.sqrMagnitude > 1e-6f ? dirLightToLightWS.normalized : Vector3.up;
            var dirCol = new Vector3(dirLightColorLinear.r, dirLightColorLinear.g, dirLightColorLinear.b);

            ExecutePipeline(
                cmd,
                volumes: null,
                sparseVolumes: sparseVolumes,
                colorTarget,
                depthTexture ?? s_FallbackFarDepthTex,
                Mathf.Max(1, colorTarget.width),
                Mathf.Max(1, colorTarget.height),
                cameraPosWS,
                worldToCameraMatrix,
                projectionMatrix,
                Mathf.Max(nearClip, 0.01f),
                Mathf.Max(farClip, nearClip + 0.1f),
                frameIndex,
                uploadedDirCount: 0,
                mainDirIndex: -1,
                primaryDirWS: dirVec,
                primaryDirColor: dirCol,
                hasPrimaryDir: dirCol.sqrMagnitude > 1e-6f,
                localLightPool: s_FallbackLocalLightShadingBuffer,
                visibleLocalSlots: s_FallbackUintBuffer,
                localLightCap: 0,
                visibleLocalCount: 0,
                shadowData: null,
                hasVsm: false,
                preExposureBuf: preExp,
                applyFog: false,
                bindFallbackAmbientProbe: true,
                smokeData: null,
                allowSyncLoad: allowSyncLoad,
                allowSyncUpgrade: allowSyncUpgrade,
                svtFrameClock: frameIndex);

            return true;
        }

        private static void ExecutePipeline(
            CommandBuffer cmd,
            List<VividFluidSmokeVolume> volumes,
            List<VividSparseVolumeComponent> sparseVolumes,
            RenderTexture colorTarget,
            Texture depthTexture,
            int fullWidth,
            int fullHeight,
            Vector3 cameraPosWS,
            Matrix4x4 worldToCameraMatrix,
            Matrix4x4 projectionMatrix,
            float nearClip,
            float farClip,
            int frameIndex,
            int uploadedDirCount,
            int mainDirIndex,
            Vector3 primaryDirWS,
            Vector3 primaryDirColor,
            bool hasPrimaryDir,
            GraphicsBuffer localLightPool,
            GraphicsBuffer visibleLocalSlots,
            int localLightCap,
            int visibleLocalCount,
            VividShadowData shadowData,
            bool hasVsm,
            GraphicsBuffer preExposureBuf,
            bool applyFog,
            bool bindFallbackAmbientProbe,
            VividFluidSmokeFrameData smokeData,
            bool allowSyncLoad = true,
            bool allowSyncUpgrade = false,
            int svtFrameClock = -1)
        {
            // Collect and sort contributing simulated volumes FRONT-TO-BACK (zero-alloc insertion sort).
            // UE 5.7.4 RenderSingleScatteringWithLiveShading accumulates front-to-back using prevTransmittance:
            // closer volumes MUST render first so they properly occlude and attenuate farther volumes behind them.
            int count = 0;
            int downsampleFactor = 1;
            var upsampleMode = VividHvUpsampleMode.Bilinear;
            var filterMode = VividHvFilterMode.Off;

            if (volumes != null)
            {
                for (int i = 0; i < volumes.Count && count < MaxSortedVolumes; i++)
                {
                    var v = volumes[i];
                    if (v == null || !v.isActiveAndEnabled || !v.IsContributing())
                        continue;
                    if (VividFluidSmokeSystem.GetDensityTempTexture(v) == null)
                        continue;

                    var d = v.transform.position - cameraPosWS;
                    var nearDistSq = ComputeCameraToObbDistanceSq(v.GetMeterWorldToLocalMatrix(), v.GetLocalBoundsExtentMeters(), cameraPosWS);
                    s_SortScratch[count++] = new VolumeSortEntry
                    {
                        Volume = v,
                        SparseVolume = null,
                        IsSparse = false,
                        SvtBinding = default,
                        Priority = v.sortPriority,
                        NearDistanceSq = nearDistSq,
                        CenterDistanceSq = d.sqrMagnitude
                    };

                    downsampleFactor = Mathf.Max(downsampleFactor, (int)v.downsampleFactor);
                    if (v.upsampleMode != VividHvUpsampleMode.Off)
                        upsampleMode = v.upsampleMode;
                    if (v.filterMode != VividHvFilterMode.Off)
                        filterMode = v.filterMode;
                }
            }

            if (sparseVolumes != null)
            {
                // Pre-merge sparse downsampleFactor so CalcLOD uses the final pass downsample factor
                // before issuing demand-driven [Coarsest .. TargetMip] streaming requests.
                for (int i = 0; i < sparseVolumes.Count; i++)
                {
                    var sv = sparseVolumes[i];
                    if (sv == null || !sv.isActiveAndEnabled || !sv.IsContributing())
                        continue;
                    downsampleFactor = Mathf.Max(downsampleFactor, (int)sv.downsampleFactor);
                }

                for (int i = 0; i < sparseVolumes.Count && count < MaxSortedVolumes; i++)
                {
                    var sv = sparseVolumes[i];
                    if (sv == null || !sv.isActiveAndEnabled || !sv.IsContributing())
                        continue;

                    int highestMip = VividSparseVolumeStreamingManager.GetHighestMipLevel(sv.asset);
                    int requestedMinMip = 0;
                    if (sv.enableDemandMipStreaming && highestMip > 0)
                    {
                        float desiredLod = ComputeProjectedLodMipLevel(
                            sv.transform.position,
                            sv.GetLocalBoundsExtentMeters(),
                            sv.GetVolumeResolution(),
                            highestMip,
                            cameraPosWS,
                            projectionMatrix,
                            fullWidth,
                            fullHeight,
                            downsampleFactor,
                            nearClip,
                            sv.enableAutoLod,
                            sv.mipBias);
                        requestedMinMip = Mathf.Clamp(Mathf.FloorToInt(desiredLod), 0, highestMip);
                    }

                    if (!VividSparseVolumeStreamingManager.TryPrepareRenderBinding(cmd, sv, requestedMinMip, out var svtBinding, allowSyncLoad: allowSyncLoad, allowSyncUpgrade: allowSyncUpgrade, frameClock: svtFrameClock) || !svtBinding.Valid)
                        continue;

                    sv.LastRequestedMinMip = svtBinding.RequestedMinMipLevel;
                    sv.LastResidentMinMip = svtBinding.ResidentMinMipLevel;
                    sv.LastResidentBrickCount = svtBinding.ActiveBricksA;

                    var d = sv.transform.position - cameraPosWS;
                    var nearDistSq = ComputeCameraToObbDistanceSq(sv.GetMeterWorldToLocalMatrix(), sv.GetLocalBoundsExtentMeters(), cameraPosWS);
                    s_SortScratch[count++] = new VolumeSortEntry
                    {
                        Volume = null,
                        SparseVolume = sv,
                        IsSparse = true,
                        SvtBinding = svtBinding,
                        Priority = sv.sortPriority,
                        NearDistanceSq = nearDistSq,
                        CenterDistanceSq = d.sqrMagnitude
                    };

                    if (sv.upsampleMode != VividHvUpsampleMode.Off)
                        upsampleMode = sv.upsampleMode;
                    if (sv.filterMode != VividHvFilterMode.Off)
                        filterMode = sv.filterMode;
                }
            }

            if (count == 0)
            {
                BindInactiveBeerShadowMapGlobals(cmd);
                return;
            }

            for (int i = 1; i < count; i++)
            {
                var key = s_SortScratch[i];
                int j = i - 1;
                while (j >= 0 && CompareSortEntry(s_SortScratch[j], key) > 0)
                {
                    s_SortScratch[j + 1] = s_SortScratch[j];
                    j--;
                }
                s_SortScratch[j + 1] = key;
            }

            int scaledWidth = (fullWidth + downsampleFactor - 1) / downsampleFactor;
            int scaledHeight = (fullHeight + downsampleFactor - 1) / downsampleFactor;
            EnsureScreenTargets(fullWidth, fullHeight, scaledWidth, scaledHeight);

            // Compute camera-relative ClipToRelWorld with renderIntoTexture=true to match Unity D3D12 RenderTexture
            // & CameraDepth Y-orientation (paired with #if UNITY_UV_STARTS_AT_TOP ndcXY.y = -ndcXY.y in shader, matching VividFogSystem).
            var relViewMat = worldToCameraMatrix;
            relViewMat.SetColumn(3, new Vector4(0.0f, 0.0f, 0.0f, 1.0f));
            var gpuProj = GL.GetGPUProjectionMatrix(projectionMatrix, true);
            var clipToRelWorld = (gpuProj * relViewMat).inverse;

            var zParams = ComputeZBufferParams(nearClip, farClip);
            var currentFrame = Time.frameCount;

            // 1. Clear scaled radiance RT (rgb = 0, a = 1 transmittance) & BeerShadowMap (T0 = maxTrace, T1 = 0, Tau = 1)
            float maxTraceDist = 300.0f;
            for (int i = 0; i < count; i++)
            {
                float volMaxTrace = s_SortScratch[i].IsSparse
                    ? s_SortScratch[i].SparseVolume.maxTraceDistanceMeters
                    : s_SortScratch[i].Volume.maxTraceDistanceMeters;
                maxTraceDist = Mathf.Max(maxTraceDist, volMaxTrace);
            }

            var clearCb = new VividHeterogeneousVolumeCB
            {
                _HVLightingCacheResAndMaxTrace = new Vector4(0.0f, 0.0f, 0.0f, maxTraceDist),
                _HVViewportAndDownsample = new Vector4(fullWidth, fullHeight, scaledWidth, scaledHeight)
            };
            ConstantBuffer.Push(cmd, clearCb, s_LiveShadingCompute, HvCBId);
            using (new ProfilingScope(cmd, s_ClearSampler))
            {
                cmd.SetComputeTextureParam(s_LiveShadingCompute, s_ClearRadianceKernel, RwLightingTextureId, s_ScaledRadianceRT);
                cmd.SetComputeTextureParam(s_LiveShadingCompute, s_ClearRadianceKernel, RwBeerShadowMapTextureId, s_BeerShadowMapRT);
                cmd.DispatchCompute(
                    s_LiveShadingCompute,
                    s_ClearRadianceKernel,
                    CoreUtils.DivRoundUp(scaledWidth, 8),
                    CoreUtils.DivRoundUp(scaledHeight, 8),
                    1);
            }

            // 2. Per-volume ExistenceMask -> LightingCache -> SingleScattering (unified for FluidSmoke & SVT)
            for (int i = 0; i < count; i++)
            {
                var entry = s_SortScratch[i];
                EntityId volId;
                Vector3Int cacheRes;
                bool useExistenceMask;
                Texture densityTex;
                Texture svtPageA;
                Texture svtPageB;
                Texture svtTilePool;
                VividHeterogeneousVolumeCB cb;
                VividSparseVolumeCB svtCb;

                if (entry.IsSparse)
                {
                    var sv = entry.SparseVolume;
                    volId = sv.GetEntityId();
                    cacheRes = sv.GetClampedLightingCacheResolution();
                    useExistenceMask = sv.useExistenceMask;
                    densityTex = s_FallbackSvtTileData;
                    svtPageA = entry.SvtBinding.PageTableA;
                    svtPageB = entry.SvtBinding.PageTableB;
                    svtTilePool = entry.SvtBinding.PhysicalTileData;
                    svtCb = entry.SvtBinding.ConstantBuffer;
                    cb = BuildSparseVolumeCB(
                        sv, entry.SvtBinding.ResidentMinMipLevel, entry.SvtBinding.HighestMipLevel, cacheRes, fullWidth, fullHeight, scaledWidth, scaledHeight,
                        downsampleFactor, upsampleMode, filterMode, cameraPosWS, projectionMatrix, nearClip, frameIndex,
                        primaryDirWS, primaryDirColor, hasPrimaryDir, hasVsm, applyFog);
                }
                else
                {
                    var volume = entry.Volume;
                    var fluidTex = VividFluidSmokeSystem.GetDensityTempTexture(volume);
                    if (fluidTex == null)
                        continue;

                    volId = volume.GetEntityId();
                    cacheRes = volume.GetClampedLightingCacheResolution();
                    useExistenceMask = volume.useExistenceMask;
                    densityTex = fluidTex;
                    svtPageA = s_FallbackSvtPageTable;
                    svtPageB = s_FallbackSvtPageTable;
                    svtTilePool = s_FallbackSvtTileData;
                    svtCb = default;
                    cb = BuildVolumeCB(
                        volume, cacheRes, fullWidth, fullHeight, scaledWidth, scaledHeight,
                        downsampleFactor, upsampleMode, filterMode, cameraPosWS, nearClip, frameIndex,
                        primaryDirWS, primaryDirColor, hasPrimaryDir, hasVsm, applyFog);
                }

                if (!s_RenderStates.TryGetValue(volId, out var rState))
                {
                    rState = new VolumeRenderState();
                    s_RenderStates[volId] = rState;
                }

                rState.LastTouchedFrame = currentFrame;
                rState.EnsureTextures(cacheRes);

                ConstantBuffer.Push(cmd, cb, s_LiveShadingCompute, HvCBId);
                ConstantBuffer.Push(cmd, svtCb, s_LiveShadingCompute, SvtCBId);

                int cacheGroupsX = CoreUtils.DivRoundUp(cacheRes.x, 4);
                int cacheGroupsY = CoreUtils.DivRoundUp(cacheRes.y, 4);
                int cacheGroupsZ = CoreUtils.DivRoundUp(cacheRes.z, 4);

                // 2a. ExistenceMask
                if (useExistenceMask)
                {
                    using (new ProfilingScope(cmd, s_ExistenceSampler))
                    {
                        BindVolumeMediumTextures(cmd, s_LiveShadingCompute, s_BuildExistenceKernel, densityTex, svtPageA, svtPageB, svtTilePool);
                        cmd.SetComputeTextureParam(s_LiveShadingCompute, s_BuildExistenceKernel, RwExistenceMaskId, rState.ExistenceMask);
                        cmd.DispatchCompute(s_LiveShadingCompute, s_BuildExistenceKernel, cacheGroupsX, cacheGroupsY, cacheGroupsZ);
                    }
                }

                // 2b. 3D LightingCache (Directional + VSM + Local Punctual + SelfShadow + SkyLight SH)
                using (new ProfilingScope(cmd, s_LightingCacheSampler))
                {
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_LightingCacheKernel, VividAutoExposureSystem.PreExposureBufferId, preExposureBuf);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_LightingCacheKernel, DirectionalLightsId, s_DirectionalLightsBuffer);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, DirectionalLightCountId, uploadedDirCount);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, MainDirectionalLightIndexId, mainDirIndex);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_LightingCacheKernel, LocalLightShadingDataId, localLightPool);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_LightingCacheKernel, VisibleLocalLightSlotsId, visibleLocalSlots);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, LocalLightTotalCapacityId, localLightCap);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, VisibleLocalLightCountId, visibleLocalCount);
                    if (bindFallbackAmbientProbe)
                        cmd.SetComputeBufferParam(s_LiveShadingCompute, s_LightingCacheKernel, HvAmbientProbeBufferId, s_FallbackAmbientProbeBuffer);
                    VirtualShadowMapWorldSampleBinding.Bind(cmd, s_LiveShadingCompute, s_LightingCacheKernel, shadowData);

                    BindVolumeMediumTextures(cmd, s_LiveShadingCompute, s_LightingCacheKernel, densityTex, svtPageA, svtPageB, svtTilePool);
                    cmd.SetComputeTextureParam(s_LiveShadingCompute, s_LightingCacheKernel, HvExistenceMaskId, rState.ExistenceMask);
                    cmd.SetComputeTextureParam(s_LiveShadingCompute, s_LightingCacheKernel, RwLightingCacheTextureId, rState.LightingCache);
                    cmd.DispatchCompute(s_LiveShadingCompute, s_LightingCacheKernel, cacheGroupsX, cacheGroupsY, cacheGroupsZ);
                }

                // 2c. Screen-space SingleScattering Raymarch
                using (new ProfilingScope(cmd, s_SingleScatteringSampler))
                {
                    cmd.SetComputeMatrixParam(s_LiveShadingCompute, HvClipToRelWorldId, clipToRelWorld);
                    cmd.SetComputeVectorParam(s_LiveShadingCompute, HvZBufferParamsId, zParams);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_SingleScatteringKernel, VividAutoExposureSystem.PreExposureBufferId, preExposureBuf);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_SingleScatteringKernel, DirectionalLightsId, s_DirectionalLightsBuffer);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, DirectionalLightCountId, uploadedDirCount);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, MainDirectionalLightIndexId, mainDirIndex);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_SingleScatteringKernel, LocalLightShadingDataId, localLightPool);
                    cmd.SetComputeBufferParam(s_LiveShadingCompute, s_SingleScatteringKernel, VisibleLocalLightSlotsId, visibleLocalSlots);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, LocalLightTotalCapacityId, localLightCap);
                    cmd.SetComputeIntParam(s_LiveShadingCompute, VisibleLocalLightCountId, visibleLocalCount);
                    if (bindFallbackAmbientProbe)
                        cmd.SetComputeBufferParam(s_LiveShadingCompute, s_SingleScatteringKernel, HvAmbientProbeBufferId, s_FallbackAmbientProbeBuffer);
                    VirtualShadowMapWorldSampleBinding.Bind(cmd, s_LiveShadingCompute, s_SingleScatteringKernel, shadowData);

                    BindVolumeMediumTextures(cmd, s_LiveShadingCompute, s_SingleScatteringKernel, densityTex, svtPageA, svtPageB, svtTilePool);
                    cmd.SetComputeTextureParam(s_LiveShadingCompute, s_SingleScatteringKernel, HvLightingCacheId, rState.LightingCache);
                    SetDepthTextureParam(cmd, s_LiveShadingCompute, s_SingleScatteringKernel, HvCameraDepthTextureId, depthTexture);
                    cmd.SetComputeTextureParam(s_LiveShadingCompute, s_SingleScatteringKernel, RwLightingTextureId, s_ScaledRadianceRT);
                    cmd.SetComputeTextureParam(s_LiveShadingCompute, s_SingleScatteringKernel, RwBeerShadowMapTextureId, s_BeerShadowMapRT);
                    cmd.DispatchCompute(
                        s_LiveShadingCompute,
                        s_SingleScatteringKernel,
                        CoreUtils.DivRoundUp(scaledWidth, 8),
                        CoreUtils.DivRoundUp(scaledHeight, 8),
                        1);
                }
            }

            // 3. Upsample -> Filter -> Composite (UE HeterogeneousVolumesComposite.usf)
            var postCb = new VividHeterogeneousVolumeCB
            {
                _HVViewportAndDownsample = new Vector4(fullWidth, fullHeight, scaledWidth, scaledHeight),
                _HVInvViewportAndFrame = new Vector4(1.0f / fullWidth, 1.0f / fullHeight, downsampleFactor, frameIndex & 7),
                _HVUpsampleAndFilterMode = ((uint)upsampleMode & 0xFFu) | (((uint)filterMode & 0xFFu) << 8),
                _HVFogAndFilterParams = new Vector4(0.0f, 0.0f, 0.0f, 3.0f)
            };
            ConstantBuffer.Push(cmd, postCb, s_CompositeCompute, HvCBId);

            int fullGroupsX = CoreUtils.DivRoundUp(fullWidth, 8);
            int fullGroupsY = CoreUtils.DivRoundUp(fullHeight, 8);

            RenderTexture activeRadiance = s_ScaledRadianceRT;

            if (downsampleFactor > 1 && upsampleMode != VividHvUpsampleMode.Off)
            {
                using (new ProfilingScope(cmd, s_UpsampleSampler))
                {
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_UpsampleKernel, HvInputRadianceId, activeRadiance);
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_UpsampleKernel, RwUpsampledTextureId, s_UpsampledRadianceRT);
                    cmd.DispatchCompute(s_CompositeCompute, s_UpsampleKernel, fullGroupsX, fullGroupsY, 1);
                }
                activeRadiance = s_UpsampledRadianceRT;
            }

            if (filterMode != VividHvFilterMode.Off && activeRadiance.width == fullWidth && activeRadiance.height == fullHeight)
            {
                using (new ProfilingScope(cmd, s_FilterSampler))
                {
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_FilterKernel, HvInputRadianceId, activeRadiance);
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_FilterKernel, RwFilteredTextureId, s_FilteredRadianceRT);
                    cmd.DispatchCompute(s_CompositeCompute, s_FilterKernel, fullGroupsX, fullGroupsY, 1);
                }
                activeRadiance = s_FilteredRadianceRT;
            }

            if (smokeData != null)
                smokeData.compositeRadianceTex = activeRadiance;

            // Publish camera-space BeerShadowMap & screen radiance globals for downstream Particles / Translucents
            cmd.SetGlobalVector(
                VividHvBeerShadowMapParamsId,
                new Vector4(1.0f, 1.0f / Mathf.Max(fullWidth, 1), 1.0f / Mathf.Max(fullHeight, 1), maxTraceDist));
            cmd.SetGlobalTexture(VividHvBeerShadowMapId, s_BeerShadowMapRT);
            cmd.SetGlobalTexture(VividHvScreenRadianceId, activeRadiance != null ? (Texture)activeRadiance : s_FallbackScreenRadianceTex);

            if (colorTarget == null)
                return;

            using (new ProfilingScope(cmd, s_CompositeSampler))
            {
                if (colorTarget.enableRandomWrite && activeRadiance.width == fullWidth && activeRadiance.height == fullHeight)
                {
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_CompositeKernel, HvInputRadianceId, activeRadiance);
                    cmd.SetComputeTextureParam(s_CompositeCompute, s_CompositeKernel, RwColorTextureId, colorTarget);
                    cmd.DispatchCompute(s_CompositeCompute, s_CompositeKernel, fullGroupsX, fullGroupsY, 1);
                }
                else
                {
                    s_CompositeMpb.Clear();
                    s_CompositeMpb.SetTexture(HvCompositeRadianceTexId, activeRadiance);
                    cmd.SetRenderTarget(colorTarget);
                    CoreUtils.DrawFullScreen(cmd, s_CompositeMaterial, s_CompositeMpb, 0);
                }
            }

            if (smokeData != null)
                smokeData.compositedThisFrame = true;
        }

        private static VividHeterogeneousVolumeCB BuildVolumeCB(
            VividFluidSmokeVolume volume,
            Vector3Int cacheRes,
            int fullWidth,
            int fullHeight,
            int scaledWidth,
            int scaledHeight,
            int downsampleFactor,
            VividHvUpsampleMode upsampleMode,
            VividHvFilterMode filterMode,
            Vector3 cameraPosWS,
            float nearClip,
            int frameIndex,
            Vector3 primaryDirWS,
            Vector3 primaryDirColor,
            bool hasPrimaryDir,
            bool hasVsm,
            bool applyFog)
        {
            var localToWorld = volume.GetMeterLocalToWorldMatrix();
            var worldToLocal = volume.GetMeterWorldToLocalMatrix();
            var extent = volume.GetLocalBoundsExtentMeters();
            var densityRes = volume.GetClampedGridResolution();

            uint flags = VividHeterogeneousVolumeCB.FlagApplyEmissionAndTransmittance
                       | VividHeterogeneousVolumeCB.FlagApplyDirectLighting
                       | VividHeterogeneousVolumeCB.FlagApplyShadowTransmittance
                       | VividHeterogeneousVolumeCB.FlagCreateBeerShadowMap
                       | VividHeterogeneousVolumeCB.FlagUseLightingCache;
            if (volume.jitter)
                flags |= VividHeterogeneousVolumeCB.FlagJitter;
            if (volume.useExistenceMask)
                flags |= VividHeterogeneousVolumeCB.FlagUseExistenceMask;

            var albedoLin = volume.smokeAlbedo.linear;
            var emissionLin = volume.emissionColor.linear;

            return new VividHeterogeneousVolumeCB
            {
                _HVLocalToWorld = localToWorld,
                _HVWorldToLocal = worldToLocal,
                _HVLocalBoundsOriginAndScale = new Vector4(0.0f, 0.0f, 0.0f, 1.0f),
                _HVLocalBoundsExtentAndStepFactor = new Vector4(extent.x, extent.y, extent.z, Mathf.Clamp(volume.stepFactor, 0.25f, 4.0f)),
                _HVVolumeResolutionAndShadowStep = new Vector4(densityRes.x, densityRes.y, densityRes.z, Mathf.Clamp(volume.shadowStepFactor, 0.5f, 8.0f)),
                _HVLightingCacheResAndMaxTrace = new Vector4(cacheRes.x, cacheRes.y, cacheRes.z, Mathf.Max(volume.maxTraceDistanceMeters, 1.0f)),
                _HVRayParams = new Vector4(0.0f, 0.0f, Mathf.Max(volume.maxShadowTraceDistanceMeters, 1.0f), DefaultLightingCacheVoxelBias),
                _HVAlbedoAndExtinction = new Vector4(albedoLin.r, albedoLin.g, albedoLin.b, Mathf.Max(volume.extinctionScale, 0.0f)),
                _HVEmissionAndTempScale = new Vector4(emissionLin.r, emissionLin.g, emissionLin.b, Mathf.Max(volume.emissionTemperatureScale, 0.0f)),
                _HVScatteringParams = new Vector4(
                    Mathf.Clamp(volume.scatteringPhaseG, -0.9f, 0.9f),
                    Mathf.Max(volume.emissionTemperatureThreshold, 0.0f),
                    Mathf.Max(volume.indirectInscatteringFactor, 0.0f),
                    1.0f),
                _HVDirLightColorAndIntensity = new Vector4(primaryDirColor.x, primaryDirColor.y, primaryDirColor.z, hasPrimaryDir ? 1.0f : 0.0f),
                _HVDirLightDirAndPad = new Vector4(primaryDirWS.x, primaryDirWS.y, primaryDirWS.z, 0.0f),
                _HVViewportAndDownsample = new Vector4(fullWidth, fullHeight, scaledWidth, scaledHeight),
                _HVInvViewportAndFrame = new Vector4(1.0f / fullWidth, 1.0f / fullHeight, downsampleFactor, frameIndex & 7),
                _HVCameraPositionWSAndNear = new Vector4(cameraPosWS.x, cameraPosWS.y, cameraPosWS.z, nearClip),
                _HVMaxStepCount = (uint)Mathf.Clamp(volume.maxStepCount, 16, 512),
                _HVFlags = flags,
                _HVUpsampleAndFilterMode = ((uint)upsampleMode & 0xFFu) | (((uint)filterMode & 0xFFu) << 8),
                _HVVsmHandle = hasVsm ? 1u : 0u,
                _HVFogAndFilterParams = new Vector4(applyFog ? 2.0f : 0.0f, applyFog ? 1.0f : 0.0f, applyFog ? 1.0f : 0.0f, 3.0f),
                _HVReserved = Vector4.zero
            };
        }

        private static void GatherLighting(
            VividLightData lightData,
            Camera camera,
            int frameIndex,
            out int uploadedDirCount,
            out int mainDirIndex,
            out Vector3 primaryDirWS,
            out Vector3 primaryDirColor,
            out bool hasPrimaryDir,
            out GraphicsBuffer localLightPool,
            out GraphicsBuffer visibleLocalSlots,
            out int localLightCap,
            out int visibleLocalCount)
        {
            uploadedDirCount = 0;
            mainDirIndex = -1;
            primaryDirWS = Vector3.up;
            primaryDirColor = Vector3.zero;
            hasPrimaryDir = false;
            localLightPool = s_FallbackLocalLightShadingBuffer;
            visibleLocalSlots = s_FallbackUintBuffer;
            localLightCap = 0;
            visibleLocalCount = 0;

            VividLightCameraCullState cullState = null;
            if (camera != null)
                VividLightSystem.CompleteCullForCamera(camera, frameIndex, out cullState);

            if (lightData != null && lightData.directionalLights != null && lightData.directionalLightCount > 0)
            {
                var dCount = Mathf.Min(lightData.directionalLightCount, MaxDirectionalLightsUpload);
                Array.Copy(lightData.directionalLights, 0, s_DirLightScratch, 0, dCount);
                s_DirectionalLightsBuffer.SetData(s_DirLightScratch, 0, 0, dCount);
                uploadedDirCount = dCount;
                mainDirIndex = lightData.hasMainDirectionalLight && lightData.mainDirectionalLightIndex < dCount
                    ? lightData.mainDirectionalLightIndex
                    : 0;
            }
            else if (cullState != null && cullState.VisibleDirectionalLightCount > 0)
            {
                var dCount = Mathf.Min(cullState.VisibleDirectionalLightCount, MaxDirectionalLightsUpload);
                var src = cullState.VisibleDirectionalLights;
                for (int i = 0; i < dCount; i++)
                {
                    var gpu = src[i].gpuData;
                    s_DirLightScratch[i] = new VividLightData.DirectionalLightData
                    {
                        directionWS = new Vector3(gpu.directionWS.x, gpu.directionWS.y, gpu.directionWS.z),
                        shadowStrength = gpu.shadowStrength,
                        color = new Vector3(gpu.color.x, gpu.color.y, gpu.color.z),
                        renderingLayerMask = gpu.renderingLayerMask,
                        volumetricDimmer = gpu.volumetricDimmer,
                        volumetricShadowDimmer = gpu.volumetricShadowDimmer,
                        volumetricFadeDistance = gpu.volumetricFadeDistance,
                        affectVolumetric = gpu.affectVolumetric,
                        angularDiameter = gpu.angularDiameter,
                        padding = Vector3.zero
                    };
                }
                s_DirectionalLightsBuffer.SetData(s_DirLightScratch, 0, 0, dCount);
                uploadedDirCount = dCount;
                mainDirIndex = cullState.MainDirectionalLightIndex >= 0 && cullState.MainDirectionalLightIndex < dCount
                    ? cullState.MainDirectionalLightIndex
                    : 0;
            }

            if (uploadedDirCount > 0 && mainDirIndex >= 0 && mainDirIndex < uploadedDirCount)
            {
                primaryDirWS = s_DirLightScratch[mainDirIndex].directionWS;
                primaryDirColor = s_DirLightScratch[mainDirIndex].color;
                hasPrimaryDir = true;
            }

            var bufferSet = VividLightSystem.BufferSet;
            var shadingBuf = bufferSet?.LocalLightShadingBuffer;
            if (cullState != null
                && shadingBuf != null && shadingBuf.IsValid()
                && cullState.VisibleLocalLightSlotsBuffer != null && cullState.VisibleLocalLightSlotsBuffer.IsValid()
                && cullState.Summary.VisibleLocalLightCount > 0)
            {
                localLightPool = shadingBuf;
                visibleLocalSlots = cullState.VisibleLocalLightSlotsBuffer;
                localLightCap = VividLightSystem.Scene != null ? VividLightSystem.Scene.TotalCapacity : shadingBuf.count;
                visibleLocalCount = Mathf.Min(cullState.Summary.VisibleLocalLightCount, 64);
            }
        }

        private static void BindVolumeMediumTextures(
            CommandBuffer cmd,
            ComputeShader shader,
            int kernel,
            Texture fluidDensity,
            Texture svtPageA,
            Texture svtPageB,
            Texture svtTilePool)
        {
            cmd.SetComputeTextureParam(shader, kernel, FluidDensityTempId, fluidDensity);
            cmd.SetComputeTextureParam(shader, kernel, SvtPageTableAId, svtPageA);
            cmd.SetComputeTextureParam(shader, kernel, SvtPageTableBId, svtPageB);
            cmd.SetComputeTextureParam(shader, kernel, SvtPhysicalTileDataId, svtTilePool);
        }

        /// <summary>
        /// Verbatim port of UE 5.7.4 <c>HeterogeneousVolumes::CalcLOD</c>
        /// (<c>HeterogeneousVolumes.cpp:790-839</c>): computes continuous 3D SVT MipLevel from the
        /// ratio of volume voxel resolution to screen-projected pixel coverage at the camera-nearest bound.
        /// </summary>
        public static float ComputeProjectedLodMipLevel(
            Vector3 worldCenter,
            Vector3 localExtent,
            Vector3Int volumeRes,
            int highestMipLevel,
            Vector3 cameraPosWS,
            Matrix4x4 projectionMatrix,
            int fullWidth,
            int fullHeight,
            int downsampleFactor,
            float nearClip,
            bool enableAutoLod,
            float mipBias)
        {
            if (highestMipLevel <= 0)
                return 0.0f;

            if (!enableAutoLod)
                return Mathf.Clamp(mipBias, 0.0f, highestMipLevel);

            float maxExtent = Mathf.Max(localExtent.x, Mathf.Max(localExtent.y, localExtent.z));
            float voxelResMin = Mathf.Max(Mathf.Min(volumeRes.x, Mathf.Min(volumeRes.y, volumeRes.z)), 1);
            float halfViewWidth = Mathf.Max((fullWidth * 0.5f) / Mathf.Max(downsampleFactor, 1), 1.0f);

            float m00 = Mathf.Abs(projectionMatrix.m00);
            float projectedPixelWidth;
            bool isOrtho = Mathf.Abs(projectionMatrix.m33 - 1.0f) < 1e-3f;
            if (isOrtho)
            {
                float halfWorldWidth = m00 > 1e-4f ? (1.0f / m00) : 1.0f;
                projectedPixelWidth = halfWorldWidth / halfViewWidth;
            }
            else
            {
                float tanHalfHorizFov = m00 > 1e-4f ? (1.0f / m00) : 1.0f;
                float pixelWidth = tanHalfHorizFov / halfViewWidth;
                float sphereRadius = localExtent.magnitude;
                float distance = Mathf.Max(Vector3.Distance(worldCenter, cameraPosWS) - sphereRadius, Mathf.Max(nearClip, 0.01f));
                projectedPixelWidth = distance * pixelWidth;
            }

            float pixelWidthCoverage = (2.0f * maxExtent) / Mathf.Max(projectedPixelWidth, 1e-6f);
            float viewLod = Mathf.Max(Mathf.Log(voxelResMin / Mathf.Max(pixelWidthCoverage, 1e-4f), 2.0f), 0.0f);
            return Mathf.Clamp(viewLod + mipBias, 0.0f, highestMipLevel);
        }

        private static VividHeterogeneousVolumeCB BuildSparseVolumeCB(
            VividSparseVolumeComponent volume,
            int residentMinMipLevel,
            int highestMipLevel,
            Vector3Int cacheRes,
            int fullWidth,
            int fullHeight,
            int scaledWidth,
            int scaledHeight,
            int downsampleFactor,
            VividHvUpsampleMode upsampleMode,
            VividHvFilterMode filterMode,
            Vector3 cameraPosWS,
            Matrix4x4 projectionMatrix,
            float nearClip,
            int frameIndex,
            Vector3 primaryDirWS,
            Vector3 primaryDirColor,
            bool hasPrimaryDir,
            bool hasVsm,
            bool applyFog)
        {
            var localToWorld = volume.GetMeterLocalToWorldMatrix();
            var worldToLocal = volume.GetMeterWorldToLocalMatrix();
            var extent = volume.GetLocalBoundsExtentMeters();
            var volumeRes = volume.GetVolumeResolution();

            float desiredMip = ComputeProjectedLodMipLevel(
                volume.transform.position,
                extent,
                volumeRes,
                highestMipLevel,
                cameraPosWS,
                projectionMatrix,
                fullWidth,
                fullHeight,
                downsampleFactor,
                nearClip,
                volume.enableAutoLod,
                volume.mipBias);
            // Clamp to resident mip floor so sampling never touches unloaded finer mips during async upgrade or VRAM cap
            float resolvedMip = Mathf.Clamp(desiredMip, Mathf.Clamp(residentMinMipLevel, 0, Mathf.Max(highestMipLevel, 0)), Mathf.Max(highestMipLevel, 0));
            volume.LastResolvedMipLevel = resolvedMip;
            float lodStepScale = volume.scaleStepSizeWithLod ? Mathf.Pow(2.0f, resolvedMip) : 1.0f;

            uint flags = VividHeterogeneousVolumeCB.FlagApplyEmissionAndTransmittance
                       | VividHeterogeneousVolumeCB.FlagApplyDirectLighting
                       | VividHeterogeneousVolumeCB.FlagApplyShadowTransmittance
                       | VividHeterogeneousVolumeCB.FlagCreateBeerShadowMap
                       | VividHeterogeneousVolumeCB.FlagUseLightingCache
                       | VividHeterogeneousVolumeCB.FlagUseSparseVolume;
            if (volume.jitter)
                flags |= VividHeterogeneousVolumeCB.FlagJitter;
            if (volume.useExistenceMask)
                flags |= VividHeterogeneousVolumeCB.FlagUseExistenceMask;

            var albedoLin = volume.smokeAlbedo.linear;
            var emissionLin = volume.emissionColor.linear;

            return new VividHeterogeneousVolumeCB
            {
                _HVLocalToWorld = localToWorld,
                _HVWorldToLocal = worldToLocal,
                _HVLocalBoundsOriginAndScale = new Vector4(0.0f, 0.0f, 0.0f, 1.0f),
                _HVLocalBoundsExtentAndStepFactor = new Vector4(extent.x, extent.y, extent.z, Mathf.Clamp(volume.stepFactor, 0.25f, 4.0f)),
                _HVVolumeResolutionAndShadowStep = new Vector4(volumeRes.x, volumeRes.y, volumeRes.z, Mathf.Clamp(volume.shadowStepFactor, 0.5f, 8.0f)),
                _HVLightingCacheResAndMaxTrace = new Vector4(cacheRes.x, cacheRes.y, cacheRes.z, Mathf.Max(volume.maxTraceDistanceMeters, 1.0f)),
                _HVRayParams = new Vector4(0.0f, 0.0f, Mathf.Max(volume.maxShadowTraceDistanceMeters, 1.0f), DefaultLightingCacheVoxelBias),
                _HVAlbedoAndExtinction = new Vector4(albedoLin.r, albedoLin.g, albedoLin.b, Mathf.Max(volume.extinctionScale, 0.0f)),
                _HVEmissionAndTempScale = new Vector4(emissionLin.r, emissionLin.g, emissionLin.b, Mathf.Max(volume.emissionTemperatureScale, 0.0f)),
                _HVScatteringParams = new Vector4(
                    Mathf.Clamp(volume.scatteringPhaseG, -0.9f, 0.9f),
                    Mathf.Max(volume.emissionTemperatureThreshold, 0.0f),
                    Mathf.Max(volume.indirectInscatteringFactor, 0.0f),
                    1.0f),
                _HVDirLightColorAndIntensity = new Vector4(primaryDirColor.x, primaryDirColor.y, primaryDirColor.z, hasPrimaryDir ? 1.0f : 0.0f),
                _HVDirLightDirAndPad = new Vector4(primaryDirWS.x, primaryDirWS.y, primaryDirWS.z, 0.0f),
                _HVViewportAndDownsample = new Vector4(fullWidth, fullHeight, scaledWidth, scaledHeight),
                _HVInvViewportAndFrame = new Vector4(1.0f / fullWidth, 1.0f / fullHeight, downsampleFactor, frameIndex & 7),
                _HVCameraPositionWSAndNear = new Vector4(cameraPosWS.x, cameraPosWS.y, cameraPosWS.z, nearClip),
                _HVMaxStepCount = (uint)Mathf.Clamp(volume.maxStepCount, 16, 512),
                _HVFlags = flags,
                _HVUpsampleAndFilterMode = ((uint)upsampleMode & 0xFFu) | (((uint)filterMode & 0xFFu) << 8),
                _HVVsmHandle = hasVsm ? 1u : 0u,
                _HVFogAndFilterParams = new Vector4(applyFog ? 2.0f : 0.0f, applyFog ? 1.0f : 0.0f, applyFog ? 1.0f : 0.0f, 3.0f),
                _HVReserved = new Vector4(resolvedMip, lodStepScale, 0.0f, 0.0f)
            };
        }

        private static float ComputeCameraToObbDistanceSq(Matrix4x4 worldToLocal, Vector3 ext, Vector3 cameraPosWS)
        {
            var localCam = worldToLocal.MultiplyPoint3x4(cameraPosWS);
            float dx = Mathf.Max(Mathf.Abs(localCam.x) - ext.x, 0.0f);
            float dy = Mathf.Max(Mathf.Abs(localCam.y) - ext.y, 0.0f);
            float dz = Mathf.Max(Mathf.Abs(localCam.z) - ext.z, 0.0f);
            return dx * dx + dy * dy + dz * dz;
        }

        private static int CompareSortEntry(in VolumeSortEntry a, in VolumeSortEntry b)
        {
            // Higher sortPriority renders first (in front of lower priority in front-to-back accumulation).
            if (a.Priority != b.Priority)
                return a.Priority > b.Priority ? -1 : 1;

            // Front-to-back: closer volume renders first so it attenuates farther volumes via prevTransmittance.
            if (Mathf.Abs(a.NearDistanceSq - b.NearDistanceSq) > 1e-4f)
                return a.NearDistanceSq < b.NearDistanceSq ? -1 : 1;

            if (a.CenterDistanceSq < b.CenterDistanceSq)
                return -1;
            if (a.CenterDistanceSq > b.CenterDistanceSq)
                return 1;
            return 0;
        }

        private static Vector4 ComputeZBufferParams(float near, float far)
        {
            float zc0, zc1;
            if (SystemInfo.usesReversedZBuffer)
            {
                zc0 = -1.0f + far / near;
                zc1 = 1.0f;
            }
            else
            {
                zc0 = 1.0f - far / near;
                zc1 = far / near;
            }
            return new Vector4(zc0, zc1, zc0 / far, zc1 / far);
        }

        private static void EnsureScreenTargets(int fullW, int fullH, int scaledW, int scaledH)
        {
            var scaledSize = new Vector2Int(scaledW, scaledH);
            if (s_ScaledRadianceRT == null || !s_ScaledRadianceRT.IsCreated()
                || s_BeerShadowMapRT == null || !s_BeerShadowMapRT.IsCreated()
                || s_ScaledRadianceSize != scaledSize)
            {
                DestroyRT(ref s_ScaledRadianceRT);
                DestroyRT(ref s_BeerShadowMapRT);
                s_ScaledRadianceRT = Create2D(scaledW, scaledH, GraphicsFormat.R16G16B16A16_SFloat, "VividHVScaledRadiance");
                s_BeerShadowMapRT = Create2D(scaledW, scaledH, GraphicsFormat.R16G16B16A16_SFloat, "VividHVBeerShadowMap");
                s_ScaledRadianceSize = scaledSize;
            }

            var fullSize = new Vector2Int(fullW, fullH);
            if (s_UpsampledRadianceRT == null || !s_UpsampledRadianceRT.IsCreated()
                || s_FilteredRadianceRT == null || !s_FilteredRadianceRT.IsCreated()
                || s_FullRadianceSize != fullSize)
            {
                DestroyRT(ref s_UpsampledRadianceRT);
                DestroyRT(ref s_FilteredRadianceRT);
                s_UpsampledRadianceRT = Create2D(fullW, fullH, GraphicsFormat.R16G16B16A16_SFloat, "VividHVUpsampledRadiance");
                s_FilteredRadianceRT = Create2D(fullW, fullH, GraphicsFormat.R16G16B16A16_SFloat, "VividHVFilteredRadiance");
                s_FullRadianceSize = fullSize;
            }
        }

        private static void EnsureSharedBuffers()
        {
            if (s_DirectionalLightsBuffer == null || !s_DirectionalLightsBuffer.IsValid())
            {
                ReleaseBuffer(ref s_DirectionalLightsBuffer);
                s_DirectionalLightsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxDirectionalLightsUpload, VividLightData.DirectionalLightData.Stride)
                {
                    name = "VividHVDirectionalLights"
                };
            }

            if (s_FallbackLocalLightShadingBuffer == null || !s_FallbackLocalLightShadingBuffer.IsValid())
            {
                ReleaseBuffer(ref s_FallbackLocalLightShadingBuffer);
                s_FallbackLocalLightShadingBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VividLocalLightShadingGpuData.Stride)
                {
                    name = "VividHVFallbackLocalLights"
                };
            }

            if (s_FallbackUintBuffer == null || !s_FallbackUintBuffer.IsValid())
            {
                ReleaseBuffer(ref s_FallbackUintBuffer);
                s_FallbackUintBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "VividHVFallbackUint"
                };
            }

            if (s_FallbackAmbientProbeBuffer == null || !s_FallbackAmbientProbeBuffer.IsValid())
            {
                ReleaseBuffer(ref s_FallbackAmbientProbeBuffer);
                s_FallbackAmbientProbeBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 7, sizeof(float) * 4)
                {
                    name = "VividHVFallbackAmbientSH"
                };
                s_FallbackAmbientProbeBuffer.SetData(s_FallbackShData);
            }

            if (s_FallbackFarDepthTex == null)
            {
                s_FallbackFarDepthTex = new Texture2D(1, 1, TextureFormat.RFloat, false, true)
                {
                    name = "VividHVFallbackFarDepth",
                    hideFlags = HideFlags.HideAndDontSave
                };
                float farVal = SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f;
                s_FallbackFarDepthTex.SetPixel(0, 0, new Color(farVal, 0.0f, 0.0f, 0.0f));
                s_FallbackFarDepthTex.Apply(false, true);
            }

            if (s_FallbackBeerShadowMapTex == null)
            {
                s_FallbackBeerShadowMapTex = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true)
                {
                    name = "VividHVFallbackBeerShadowMap",
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackBeerShadowMapTex.SetPixel(0, 0, new Color(300.0f, 0.0f, 1.0f, 1.0f));
                s_FallbackBeerShadowMapTex.Apply(false, true);
            }

            if (s_FallbackScreenRadianceTex == null)
            {
                s_FallbackScreenRadianceTex = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true)
                {
                    name = "VividHVFallbackScreenRadiance",
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackScreenRadianceTex.SetPixel(0, 0, new Color(0.0f, 0.0f, 0.0f, 1.0f));
                s_FallbackScreenRadianceTex.Apply(false, true);
            }

            if (s_FallbackSvtPageTable == null || !s_FallbackSvtPageTable.IsCreated())
            {
                DestroyRT(ref s_FallbackSvtPageTable);
                s_FallbackSvtPageTable = Create3D(Vector3Int.one, GraphicsFormat.R32_UInt, "VividHVFallbackSvtPageTable");
                s_FallbackSvtPageTable.filterMode = FilterMode.Point;
            }

            if (s_FallbackSvtTileData == null)
            {
                s_FallbackSvtTileData = new Texture3D(1, 1, 1, TextureFormat.RGHalf, false)
                {
                    name = "VividHVFallbackSvtTileData",
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp
                };
                s_FallbackSvtTileData.SetPixel(0, 0, 0, Color.black);
                s_FallbackSvtTileData.Apply(false, true);
            }
        }

        private static void PruneStaleRenderStatesIfNeeded(int currentFrame)
        {
            if (currentFrame - s_LastPruneFrame < 120 || s_RenderStates.Count == 0)
                return;

            s_LastPruneFrame = currentFrame;
            s_StaleIds.Clear();

            foreach (var kvp in s_RenderStates)
            {
                if (currentFrame - kvp.Value.LastTouchedFrame > 180)
                    s_StaleIds.Add(kvp.Key);
            }

            for (int i = 0; i < s_StaleIds.Count; i++)
            {
                var key = s_StaleIds[i];
                if (s_RenderStates.TryGetValue(key, out var stale))
                {
                    stale.Dispose();
                    s_RenderStates.Remove(key);
                }
            }
        }

        private static void SetDepthTextureParam(CommandBuffer cmd, ComputeShader shader, int kernel, int propId, Texture texture)
        {
            if (texture is RenderTexture rt && (rt.depth > 0 || rt.depthStencilFormat != GraphicsFormat.None))
            {
                cmd.SetComputeTextureParam(shader, kernel, propId, rt, 0, RenderTextureSubElement.Depth);
                return;
            }

            cmd.SetComputeTextureParam(shader, kernel, propId, texture);
        }

        private static RenderTexture Create2D(int w, int h, GraphicsFormat format, string name)
        {
            var rt = new RenderTexture(w, h, 0)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex2D,
                graphicsFormat = format,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        private static RenderTexture Create3D(Vector3Int size, GraphicsFormat format, string name)
        {
            var rt = new RenderTexture(size.x, size.y, 0)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex3D,
                volumeDepth = size.z,
                graphicsFormat = format,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        private static void DestroyRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                CoreUtils.Destroy(rt);
                rt = null;
            }
        }

        private static void ReleaseBuffer(ref GraphicsBuffer buf)
        {
            if (buf != null)
            {
                buf.Release();
                buf = null;
            }
        }

        private static int FindKernel(ComputeShader shader, string name)
        {
            return shader != null && shader.HasKernel(name) ? shader.FindKernel(name) : -1;
        }
    }
}
