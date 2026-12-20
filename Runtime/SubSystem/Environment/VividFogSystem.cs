using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime
{
    /// <summary>
    /// Owns and dispatches UE 5.7.4 Exponential Height Fog, 3D Froxel Volumetric Fog
    /// (MaterialSetupCS -> LightScatteringCS + GlobalSDF Sky Occlusion -> FinalIntegrationCS),
    /// and 128x128 screen-tiled Local Fog Volumes (LocalFogVolumeTiledCullingCS).
    /// Zero managed heap allocations after resource warmup.
    /// </summary>
    internal sealed class VividFogSystem : IDisposable
    {
        public const int LfvTilePixelSize = 128;
        public const int LfvMaxInstances = 32;
        public const float DefaultLfvMaxDensityIntoVolumetricFog = 10.0f;
        public const float DefaultGlobalSdfMaxOcclusionDistMeters = 20.0f;
        public const int DefaultHistoryMissSupersampleCount = 4;

        private const string HeightFogCompositeShaderName = "Hidden/VividRP/HeightFogComposite";
        private const int CompositeInPlacePassIndex = 0;
        private const int CompositeCopyInputPassIndex = 1;
        private const int MaxPunctualLightsUpload = 64;
        private const int MaxDirectionalLightsUpload = 4;
        private const int MaxVolFogFluidSmokeVolumes = 4;

        private static readonly ProfilingSampler s_LfvCullSampler = new("LocalFogVolume.TiledCulling");
        private static readonly ProfilingSampler s_VolFogMaterialSampler = new("VolumetricFog.MaterialSetup");
        private static readonly ProfilingSampler s_VolFogLightingSampler = new("VolumetricFog.LightScattering");
        private static readonly ProfilingSampler s_VolFogIntegrateSampler = new("VolumetricFog.FinalIntegration");

        private static readonly int VividFogCBId = Shader.PropertyToID("VividFogCB");
        private static readonly int LfvCullingSpheresId = Shader.PropertyToID("_LocalFogVolumeCullingSpheres");
        private static readonly int LfvHzbTextureId = Shader.PropertyToID("_LocalFogVolumeHzbTexture");
        private static readonly int LfvTileDataUavId = Shader.PropertyToID("_LocalFogVolumeTileDataUAV");
        private static readonly int LfvTileDataId = Shader.PropertyToID("_LocalFogVolumeTileData");
        private static readonly int LfvInstancesId = Shader.PropertyToID("_LocalFogVolumeInstances");

        private static readonly int VolFogFluidSmokeVolumesId = Shader.PropertyToID("_VolFogFluidSmokeVolumes");
        private static readonly int VolFogFluidSmokeCountId = Shader.PropertyToID("_VolFogFluidSmokeCount");
        private static readonly int[] VolFogFluidSmokeDensityIds =
        {
            Shader.PropertyToID("_VolFogFluidSmokeDensity0"),
            Shader.PropertyToID("_VolFogFluidSmokeDensity1"),
            Shader.PropertyToID("_VolFogFluidSmokeDensity2"),
            Shader.PropertyToID("_VolFogFluidSmokeDensity3")
        };

        private static readonly int RwVBufferAId = Shader.PropertyToID("_RWVBufferA");
        private static readonly int RwVBufferBId = Shader.PropertyToID("_RWVBufferB");
        private static readonly int VBufferAId = Shader.PropertyToID("_VBufferA");
        private static readonly int VBufferBId = Shader.PropertyToID("_VBufferB");
        private static readonly int LightScatteringHistoryId = Shader.PropertyToID("_LightScatteringHistory");
        private static readonly int RwLightScatteringId = Shader.PropertyToID("_RWLightScattering");
        private static readonly int LightScatteringId = Shader.PropertyToID("_LightScattering");
        private static readonly int RwIntegratedLightScatteringId = Shader.PropertyToID("_RWIntegratedLightScattering");
        private static readonly int IntegratedLightScatteringTexId = Shader.PropertyToID("_IntegratedLightScatteringTexture");

        private static readonly int CameraDepthTextureId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int InputColorId = Shader.PropertyToID("_InputColor");
        private static readonly int FogInscatteringCubemapId = Shader.PropertyToID("_FogInscatteringColorCubemap");
        private static readonly int DistantSkyLightLutBufferId = Shader.PropertyToID("_VividDistantSkyLightLutBuffer");
        private static readonly int VolFogPrevPreExposureBufferId = Shader.PropertyToID("_VolFogPrevPreExposureBuffer");
        private static readonly int RwVolFogPrevPreExposureBufferId = Shader.PropertyToID("_RWVolFogPrevPreExposureBuffer");

        private static readonly int DirectionalLightsId = Shader.PropertyToID("_DirectionalLights");
        private static readonly int DirectionalLightCountId = Shader.PropertyToID("_DirectionalLightCount");
        private static readonly int MainDirectionalLightIndexId = Shader.PropertyToID("_MainDirectionalLightIndex");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int VisibleLocalLightSlotsId = Shader.PropertyToID("_VisibleLocalLightSlots");
        private static readonly int VisibleLocalLightCountId = Shader.PropertyToID("_VisibleLocalLightCount");

        private static readonly int GlobalSdfMipId = Shader.PropertyToID("_GlobalSdfMip");
        private static readonly int GlobalSdfUseMipTraceId = Shader.PropertyToID("_GlobalSdfUseMipTrace");
        private static readonly int GlobalSdfNearId = Shader.PropertyToID("_GlobalSdfNear");
        private static readonly int GlobalSdfMiddleId = Shader.PropertyToID("_GlobalSdfMiddle");
        private static readonly int GlobalSdfFarId = Shader.PropertyToID("_GlobalSdfFar");
        private static readonly int GlobalSdfPagesId = Shader.PropertyToID("_GlobalSdfPages");
        private static readonly int GlobalSdfLevelsId = Shader.PropertyToID("_GlobalSdfLevels");
        private static readonly int GlobalSdfScrollId = Shader.PropertyToID("_GlobalSdfScroll");

        // Unified Forward / Translucent global bindings (VividEnvironmentFogSampling.hlsl)
        private static readonly int VividEnvFogFlagsId = Shader.PropertyToID("_VividEnvironmentFogFlags");
        private static readonly int VividCameraApVolumeId = Shader.PropertyToID("_VividCameraAerialPerspectiveVolume");
        private static readonly int VividIntegratedVolFogId = Shader.PropertyToID("_VividIntegratedVolumetricFog");
        private static readonly int VividFogInscatteringCubeId = Shader.PropertyToID("_VividFogInscatteringColorCubemap");
        private static readonly int VividLfvInstancesId = Shader.PropertyToID("_VividLocalFogVolumeInstances");
        private static readonly int VividLfvTileDataId = Shader.PropertyToID("_VividLocalFogVolumeTileData");
        private static readonly int VividEnvDistantSkyLightId = Shader.PropertyToID("_VividEnvDistantSkyLightBuffer");

        private sealed class FogCameraHistoryState : CameraRelativeState
        {
            public RenderTexture LightScatteringA;
            public RenderTexture LightScatteringB;
            public GraphicsBuffer PrevPreExposureSnapshot;
            public Vector3Int GridSize;
            public int PingPongIndex;
            public bool HasValidHistory;
            public Matrix4x4 PrevUnjitteredWorldToClip;
            public int LastFrameIndex = -1;

            public RenderTexture CurrentWriteTarget => (PingPongIndex & 1) == 0 ? LightScatteringA : LightScatteringB;
            public RenderTexture PreviousReadTarget => (PingPongIndex & 1) == 0 ? LightScatteringB : LightScatteringA;

            public void EnsureTextures(Vector3Int gridSize)
            {
                if (PrevPreExposureSnapshot == null || !PrevPreExposureSnapshot.IsValid())
                {
                    PrevPreExposureSnapshot?.Release();
                    PrevPreExposureSnapshot = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float) * 4)
                    {
                        name = "VividVolFogPrevPreExposure"
                    };
                    PrevPreExposureSnapshot.SetData(new[] { Vector4.one });
                }

                if (LightScatteringA != null && LightScatteringB != null
                    && LightScatteringA.IsCreated() && LightScatteringB.IsCreated()
                    && GridSize == gridSize)
                {
                    return;
                }

                ReleaseTextures();
                LightScatteringA = Create3DVolume(gridSize, "VividVolFogLightScatA");
                LightScatteringB = Create3DVolume(gridSize, "VividVolFogLightScatB");
                GridSize = gridSize;
                HasValidHistory = false;
                PingPongIndex = 0;
            }

            public void ReleaseTextures()
            {
                DestroyRenderTexture(ref LightScatteringA);
                DestroyRenderTexture(ref LightScatteringB);
                GridSize = Vector3Int.zero;
                HasValidHistory = false;
            }

            public override void Dispose()
            {
                ReleaseTextures();
                ReleaseBuffer(ref PrevPreExposureSnapshot);
                LastFrameIndex = -1;
            }
        }

        private struct LfvSortEntry
        {
            public int Index;
            public int Priority;
            public float DistanceSq;
        }

        private ComputeShader m_LfvCullCompute;
        private int m_LfvCullKernel = -1;
        private ComputeShader m_VolFogCompute;
        private int m_MaterialSetupKernel = -1;
        private int m_LightScatteringKernel = -1;
        private int m_FinalIntegrationKernel = -1;

        private Material m_CompositeMaterial;
        private readonly MaterialPropertyBlock m_CompositeMpb = new();
        private readonly CameraRelativeSystem<FogCameraHistoryState> m_CameraHistories = new();

        // Zero-alloc scratch collections for LFV sorting and GPU upload (value-type ECS read path).
        private readonly SceneLocalFogVolumeData[] m_LfvEcsScratch = new SceneLocalFogVolumeData[LfvMaxInstances];
        private readonly LfvSortEntry[] m_LfvSortScratch = new LfvSortEntry[LfvMaxInstances];
        private readonly VividLocalFogVolumeGpuInstance[] m_LfvGpuScratch = new VividLocalFogVolumeGpuInstance[LfvMaxInstances];
        private readonly Vector4[] m_LfvSphereScratch = new Vector4[LfvMaxInstances];
        private readonly List<VividFluidSmokeVolume> m_SmokeScratchComponents = new(16);
        private readonly VividVolFogFluidSmokeGpuData[] m_SmokeGpuScratch = new VividVolFogFluidSmokeGpuData[MaxVolFogFluidSmokeVolumes];
        private readonly Texture[] m_SmokeDensitySlotScratch = new Texture[MaxVolFogFluidSmokeVolumes];
        private readonly VividLightData.DirectionalLightData[] m_DirLightScratch = new VividLightData.DirectionalLightData[MaxDirectionalLightsUpload];
        private readonly Vector4[] m_FallbackSdfLevels = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private readonly Vector4[] m_FallbackSdfScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];

        // Shared GPU working resources.
        private RenderTexture m_VBufferA;
        private RenderTexture m_VBufferB;
        private RenderTexture m_IntegratedLightScattering;
        private Vector3Int m_WorkingGridSize;

        private RenderTexture m_LfvTileDataTex;
        private Vector2Int m_LfvTileRes;

        private GraphicsBuffer m_LfvInstancesBuffer;
        private GraphicsBuffer m_LfvCullingSpheresBuffer;
        private GraphicsBuffer m_VolFogFluidSmokeBuffer;
        private GraphicsBuffer m_DirectionalLightsBuffer;
        private GraphicsBuffer m_FallbackLocalLightShadingBuffer;
        private GraphicsBuffer m_FallbackUintBuffer;

        // Safe fallback resources when optional inputs are absent.
        private Cubemap m_FallbackCubemap;
        private Texture3D m_Fallback3DBlackAlphaOne;
        private Texture3D m_Fallback3DZero;
        private Texture3D m_Fallback3DZeroRG;
        private Texture2D m_FallbackDepthTex;
        private GraphicsBuffer m_FallbackDistantSkyLightBuffer;
        private GraphicsBuffer m_FallbackGlobalSdfPagesBuffer;
        private GraphicsBuffer m_FallbackPrevPreExposureBuffer;

        private int m_UploadedDirLightCount;
        private int m_UploadedMainDirLightIndex = -1;
        private int m_ActiveVisibleLocalLightCount;
        private int m_ActiveLocalLightTotalCapacity;
        private GraphicsBuffer m_ActiveLocalLightShadingBuffer;
        private GraphicsBuffer m_ActiveVisibleLocalLightSlotsBuffer;
        private GraphicsBuffer m_ActivePreExposureBuffer;
        private GraphicsBuffer m_ActivePrevPreExposureBuffer;
        private GraphicsBuffer m_ActiveDistantSkyLightBuffer;
        private VividShadowData m_ActiveShadowData;

        internal bool IsReady =>
            m_LfvCullCompute != null
            && m_LfvCullKernel >= 0
            && m_VolFogCompute != null
            && m_MaterialSetupKernel >= 0
            && m_LightScatteringKernel >= 0
            && m_FinalIntegrationKernel >= 0
            && m_CompositeMaterial != null;

        internal void Build(VividRPCoreResources resources)
        {
            m_LfvCullCompute = resources?.LocalFogVolumeCullCompute;
            m_LfvCullKernel = FindKernel(m_LfvCullCompute, "LocalFogVolumeTiledCullingCS");

            m_VolFogCompute = resources?.VolumetricFogUECompute;
            m_MaterialSetupKernel = FindKernel(m_VolFogCompute, "MaterialSetupCS");
            m_LightScatteringKernel = FindKernel(m_VolFogCompute, "LightScatteringCS");
            m_FinalIntegrationKernel = FindKernel(m_VolFogCompute, "FinalIntegrationCS");

            var compositeShader = resources?.HeightFogCompositeShader ?? Shader.Find(HeightFogCompositeShaderName);
            if (compositeShader != null)
            {
                if (m_CompositeMaterial != null)
                    CoreUtils.Destroy(m_CompositeMaterial);
                m_CompositeMaterial = CoreUtils.CreateEngineMaterial(compositeShader);
            }

            EnsureStaticBuffersAndFallbacks();
        }

        /// <summary>
        /// Verbatim port of UE 5.7.4 <c>RenderUtils.h CalculateGridZParams</c> adapted to Unity meters
        /// (<c>NearOffset = 0.095 m</c> matching UE <c>0.095 * 100 cm</c>).
        /// </summary>
        public static Vector3 CalculateGridZParamsMeters(
            float volumetricFogStartDistMeters,
            float nearPlaneMeters,
            float farPlaneMeters,
            int gridSizeZ,
            float depthDistributionScale)
        {
            const double nearOffsetMeters = 0.095;
            var near = Math.Max(Math.Max(nearPlaneMeters, 0.01), volumetricFogStartDistMeters) + nearOffsetMeters;
            var far = Math.Max(farPlaneMeters, near + 0.1);
            var s = Math.Max(depthDistributionScale, 1.0);
            var o = (far - near * Math.Pow(2.0, gridSizeZ / s)) / (far - near);
            var b = (1.0 - o) / near;
            return new Vector3((float)b, (float)o, (float)s);
        }

        /// <summary>
        /// Resolves active <see cref="VividExponentialHeightFog"/> and <see cref="VividLocalFogVolume"/> instances,
        /// uploads GPU buffers, and populates <see cref="VividFogFrameData"/>. Zero managed heap allocations.
        /// </summary>
        internal bool PrepareFrame(ContextContainer frameData)
        {
            if (frameData == null)
                return false;

            m_CameraHistories.PurgeDestroyedCameras();
            var fogData = frameData.GetOrCreate<VividFogFrameData>();
            fogData.Reset();
            m_ActivePreExposureBuffer = null;
            m_ActivePrevPreExposureBuffer = null;

            if (!IsReady)
                return false;

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var camera = cameraData.camera;
            var heightFog = VividEnvironmentSceneRegistry.ResolveExponentialHeightFog(camera);

            int lfvCollectedCount = VividEnvironmentEcsModule.CollectLocalFogVolumeData(
                camera,
                m_LfvEcsScratch,
                LfvMaxInstances);

            if (heightFog == null && lfvCollectedCount == 0)
                return false;

            EnsureStaticBuffersAndFallbacks();

            var viewportWidth = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualWidth, cameraData.pixelWidth, Screen.width);
            var viewportHeight = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualHeight, cameraData.pixelHeight, Screen.height);
            var cameraPosWS = camera != null ? camera.transform.position : Vector3.zero;
            var cameraFwdWS = camera != null ? camera.transform.forward : Vector3.forward;
            var nearPlane = camera != null ? Mathf.Max(camera.nearClipPlane, 0.01f) : 0.1f;

            // Sort LocalFogVolumes back-to-front by (fogSortPriority asc, distanceSq desc).
            var lfvCount = GatherAndUploadLocalFogVolumes(lfvCollectedCount, cameraPosWS);

            // Upload directional lights & bind resident GPU local light pool (0B local light upload).
            var lightData = frameData.Contains<VividLightData>() ? frameData.Get<VividLightData>() : null;
            UploadLightBuffers(lightData, camera, cameraData.frameIndex);

            var exposureData = frameData.Contains<VividExposureData>() ? frameData.Get<VividExposureData>() : null;
            m_ActivePreExposureBuffer = VividAutoExposureSystem.ResolvePreExposureBuffer(exposureData);
            m_ActivePrevPreExposureBuffer = exposureData?.previousExposureBuffer ?? m_ActivePreExposureBuffer;

            var atmosData = frameData.Contains<VividSkyAtmosphereFrameData>() ? frameData.Get<VividSkyAtmosphereFrameData>() : null;
            var hasSkyAtmos = atmosData != null && atmosData.isActive;
            m_ActiveDistantSkyLightBuffer = hasSkyAtmos && atmosData.distantSkyLightLutBuffer != null && atmosData.distantSkyLightLutBuffer.IsValid()
                ? atmosData.distantSkyLightLutBuffer
                : m_FallbackDistantSkyLightBuffer;

            var skyLight = VividEnvironmentSceneRegistry.ResolveSkyLight(camera);

            // Auto-enable 3D Froxel VolumetricFog for near-field LocalFogVolumes when no ExponentialHeightFog
            // explicitly disables it, matching UE5's near-field voxelized LFV lighting, VSM shadows, and temporal smoothing.
            var enableVolFog = (heightFog != null && heightFog.enableVolumetricFog)
                || (heightFog == null && lfvCount > 0);
            var gridPixelSize = heightFog != null ? Mathf.Clamp(heightFog.gridPixelSize, 4, 32) : 8;
            var gridSizeZ = heightFog != null ? Mathf.Clamp(heightFog.gridSizeZ, 16, 256) : 64;
            var gridSizeX = Mathf.Max(1, CoreUtils.DivRoundUp(viewportWidth, gridPixelSize));
            var gridSizeY = Mathf.Max(1, CoreUtils.DivRoundUp(viewportHeight, gridPixelSize));
            var gridSize = new Vector3Int(gridSizeX, gridSizeY, gridSizeZ);

            var tileResX = Mathf.Max(1, CoreUtils.DivRoundUp(viewportWidth, LfvTilePixelSize));
            var tileResY = Mathf.Max(1, CoreUtils.DivRoundUp(viewportHeight, LfvTilePixelSize));
            var tileRes = new Vector2Int(tileResX, tileResY);

            EnsureLfvTileDataTexture(tileRes);
            if (enableVolFog)
                EnsureVolumetricTextures(gridSize);

            // Build unjittered camera-relative matrices matching the active render target's GPU projection
            // (must use the same renderIntoTexture Y-flip convention as UNITY_MATRIX_I_VP and _CameraDepthTexture).
            var viewMat = camera != null ? camera.worldToCameraMatrix : Matrix4x4.identity;
            var relViewMat = viewMat;
            relViewMat.SetColumn(3, new Vector4(0.0f, 0.0f, 0.0f, 1.0f));
            var projNoJitter = cameraData.additionalData != null
                ? cameraData.GetGPUProjectionMatrixNoJitter()
                : cameraData.GetGPUProjectionMatrixNoJitter(
                    cameraData.hasCameraFrameProperties
                        ? cameraData.renderIntoTexture
                        : (camera != null && (camera.targetTexture != null || camera.cameraType == CameraType.SceneView)));
            var relWorldToClip = projNoJitter * relViewMat;
            var clipToRelWorld = relWorldToClip.inverse;
            var worldToClip = projNoJitter * viewMat;

            var historyState = camera != null ? m_CameraHistories.GetOrCreateBase(camera) : null;
            if (enableVolFog && historyState != null)
                historyState.EnsureTextures(gridSize);

            var temporalData = frameData.Contains<VividTemporalData>() ? frameData.Get<VividTemporalData>() : null;
            var canUseHistory = enableVolFog
                && (heightFog == null || heightFog.temporalReprojection)
                && historyState != null
                && historyState.HasValidHistory
                && historyState.GridSize == gridSize
                && (temporalData == null || (!temporalData.isFirstFrame && !temporalData.resetPostProcessingHistory));

            var prevRelWorldToClip = canUseHistory
                ? historyState.PrevUnjitteredWorldToClip * Matrix4x4.Translate(cameraPosWS)
                : relWorldToClip;

            // Note: VSMShadowPass.Record and GlobalSdfPass.Record set virtualShadowMapRendered / Recorded during Record(),
            // so final _VolFogShadowAndMisc.x and _VolFogHistoryParams.w flags are refreshed at dispatch/composite Record time.
            var globalSdf = frameData.Contains<VividGlobalSdfFrameData>() ? frameData.Get<VividGlobalSdfFrameData>() : null;
            var hasGlobalSdf = enableVolFog
                && (heightFog == null || heightFog.useGlobalSdfSkyOcclusion)
                && globalSdf != null
                && globalSdf.Recorded
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount;

            var shadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
            m_ActiveShadowData = shadowData;
            var hasVsmShadow = shadowData != null && (shadowData.virtualShadowMapRendered || shadowData.isCSMActive);

            var cb = BuildConstantBuffer(
                heightFog,
                skyLight,
                atmosData,
                lightData,
                viewportWidth,
                viewportHeight,
                cameraPosWS,
                cameraFwdWS,
                nearPlane,
                gridPixelSize,
                gridSize,
                tileRes,
                lfvCount,
                relWorldToClip,
                clipToRelWorld,
                prevRelWorldToClip,
                canUseHistory,
                hasGlobalSdf,
                hasVsmShadow,
                cameraData.frameIndex);

            fogData.isActive = true;
            fogData.hasHeightFog = heightFog != null;
            fogData.hasVolumetricFog = enableVolFog;
            fogData.hasLocalFogVolumes = lfvCount > 0;
            fogData.heightFog = heightFog;
            fogData.localFogVolumeCount = lfvCount;
            fogData.volumetricGridSize = gridSize;
            fogData.lfvTileResolution = tileRes;
            fogData.constantBuffer = cb;
            fogData.integratedLightScatteringTex = enableVolFog ? m_IntegratedLightScattering : null;
            fogData.lfvTileDataTex = m_LfvTileDataTex;
            fogData.lfvInstancesBuffer = m_LfvInstancesBuffer;
            fogData.inscatteringColorCubemap = heightFog != null ? heightFog.inscatteringColorCubemap : null;
            fogData.updatedFrameCount = Time.frameCount;

            // Store worldToClip for next frame's temporal reprojection (will advance ping-pong after LightScatteringCS runs).
            if (historyState != null)
            {
                historyState.PrevUnjitteredWorldToClip = worldToClip;
                historyState.LastFrameIndex = cameraData.frameIndex;
            }

            return true;
        }

        /// <summary>
        /// Dispatches 128x128 LocalFogVolume tiled culling (+ optional HZB test).
        /// </summary>
        internal void DispatchLocalFogVolumeCulling(CommandBuffer cmd, VividFogFrameData fogData, Texture hzbTexture = null)
        {
            if (cmd == null || fogData == null || !fogData.isActive || !IsReady || fogData.lfvCulledThisFrame)
                return;

            var cb = fogData.constantBuffer;
            var hasHzb = hzbTexture != null && hzbTexture.width > 0 && hzbTexture.height > 0;
            cb._LfvBehaviorParams.w = hasHzb ? 1.0f : 0.0f;
            cb._LfvDirLightColor.w = hasHzb ? Mathf.Max(1, hzbTexture.mipmapCount) : 0.0f;
            fogData.constantBuffer = cb;

            var pushCb = cb;
            pushCb._VolFogShadowAndMisc.x = m_ActiveShadowData != null && m_ActiveShadowData.virtualShadowMapRendered ? 1.0f : 0.0f;
            if (!fogData.volumetricComputedThisFrame)
                pushCb._VolFogGridZParams.w = 0.0f;
            ConstantBuffer.PushGlobal(cmd, pushCb, VividFogCBId);

            using (new ProfilingScope(cmd, s_LfvCullSampler))
            {
                cmd.SetComputeBufferParam(m_LfvCullCompute, m_LfvCullKernel, LfvCullingSpheresId, m_LfvCullingSpheresBuffer);
                cmd.SetComputeTextureParam(m_LfvCullCompute, m_LfvCullKernel, LfvHzbTextureId, hasHzb ? hzbTexture : m_FallbackDepthTex);
                cmd.SetComputeTextureParam(m_LfvCullCompute, m_LfvCullKernel, LfvTileDataUavId, m_LfvTileDataTex);

                cmd.DispatchCompute(
                    m_LfvCullCompute,
                    m_LfvCullKernel,
                    CoreUtils.DivRoundUp(fogData.lfvTileResolution.x, 8),
                    CoreUtils.DivRoundUp(fogData.lfvTileResolution.y, 8),
                    1);
            }

            fogData.lfvCulledThisFrame = true;
            BindGlobalsForTranslucent(cmd, null, fogData);
        }

        /// <summary>
        /// Dispatches UE 5.7.4 VolumetricFog 3-stage compute pipeline:
        /// MaterialSetupCS -> LightScatteringCS (+ VSM shadow + GlobalSDF Sky Occlusion) -> FinalIntegrationCS.
        /// </summary>
        internal void DispatchVolumetricFog(
            CommandBuffer cmd,
            ContextContainer frameData,
            VividFogFrameData fogData,
            Texture cameraDepthTexture = null)
        {
            if (cmd == null || fogData == null || !fogData.isActive || !fogData.hasVolumetricFog || !IsReady || fogData.volumetricComputedThisFrame)
                return;

            if (!fogData.lfvCulledThisFrame)
                DispatchLocalFogVolumeCulling(cmd, fogData, null);

            var cameraData = frameData?.GetOrCreate<VividCameraData>();
            var camera = cameraData?.camera;
            var historyState = camera != null ? m_CameraHistories.GetOrCreateBase(camera) : null;
            var grid = fogData.volumetricGridSize;
            if (historyState != null)
                historyState.EnsureTextures(grid);

            var writeScat = historyState != null ? historyState.CurrentWriteTarget : m_VBufferA;
            var prevScat = historyState != null && historyState.PreviousReadTarget != null ? historyState.PreviousReadTarget : m_VBufferA;

            // Refresh Record-time availability flags (VSMShadowPass and GlobalSdfPass set their Recorded flags during Record).
            var shadowData = frameData != null && frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : m_ActiveShadowData;
            var globalSdf = frameData != null && frameData.Contains<VividGlobalSdfFrameData>() ? frameData.Get<VividGlobalSdfFrameData>() : null;
            var cb = fogData.constantBuffer;
            cb._VolFogShadowAndMisc.x = shadowData != null && shadowData.virtualShadowMapRendered ? 1.0f : 0.0f;
            var hasGlobalSdfNow = (fogData.heightFog == null || fogData.heightFog.useGlobalSdfSkyOcclusion)
                && globalSdf != null
                && globalSdf.Recorded
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount;
            cb._VolFogHistoryParams.w = hasGlobalSdfNow ? 1.0f : 0.0f;
            fogData.constantBuffer = cb;

            ConstantBuffer.PushGlobal(cmd, cb, VividFogCBId);

            var groupsX4 = CoreUtils.DivRoundUp(grid.x, 4);
            var groupsY4 = CoreUtils.DivRoundUp(grid.y, 4);
            var groupsZ4 = CoreUtils.DivRoundUp(grid.z, 4);

            // Stage 1: MaterialSetupCS (dual-layer HeightFog + culled LFV + optional FluidSmoke voxelization)
            int injectedSmokeCount = PrepareFluidSmokeInjection(camera);
            using (new ProfilingScope(cmd, s_VolFogMaterialSampler))
            {
                cmd.SetComputeBufferParam(m_VolFogCompute, m_MaterialSetupKernel, LfvInstancesId, m_LfvInstancesBuffer);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_MaterialSetupKernel, LfvTileDataId, m_LfvTileDataTex);
                cmd.SetComputeBufferParam(m_VolFogCompute, m_MaterialSetupKernel, VolFogFluidSmokeVolumesId, m_VolFogFluidSmokeBuffer);
                cmd.SetComputeIntParam(m_VolFogCompute, VolFogFluidSmokeCountId, injectedSmokeCount);
                for (int s = 0; s < MaxVolFogFluidSmokeVolumes; s++)
                    cmd.SetComputeTextureParam(m_VolFogCompute, m_MaterialSetupKernel, VolFogFluidSmokeDensityIds[s], m_SmokeDensitySlotScratch[s]);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_MaterialSetupKernel, RwVBufferAId, m_VBufferA);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_MaterialSetupKernel, RwVBufferBId, m_VBufferB);
                cmd.DispatchCompute(m_VolFogCompute, m_MaterialSetupKernel, groupsX4, groupsY4, groupsZ4);
            }

            var preExp = ResolveActivePreExposureBuffer(frameData);
            var prevPreExp = historyState != null && historyState.PrevPreExposureSnapshot != null && historyState.PrevPreExposureSnapshot.IsValid()
                ? historyState.PrevPreExposureSnapshot
                : m_FallbackPrevPreExposureBuffer;
            var distantSkyBuf = m_ActiveDistantSkyLightBuffer != null && m_ActiveDistantSkyLightBuffer.IsValid()
                ? m_ActiveDistantSkyLightBuffer
                : m_FallbackDistantSkyLightBuffer;

            // Stage 2: LightScatteringCS (Directional + VSM + SkyLight SH + GlobalSDF Sky Occlusion + Punctual + Temporal)
            using (new ProfilingScope(cmd, s_VolFogLightingSampler))
            {
                cmd.SetComputeBufferParam(m_VolFogCompute, m_LightScatteringKernel, VividAutoExposureSystem.PreExposureBufferId, preExp);
                cmd.SetComputeBufferParam(m_VolFogCompute, m_LightScatteringKernel, VolFogPrevPreExposureBufferId, prevPreExp);
                cmd.SetComputeBufferParam(m_VolFogCompute, m_LightScatteringKernel, DistantSkyLightLutBufferId, distantSkyBuf);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_LightScatteringKernel, VBufferAId, m_VBufferA);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_LightScatteringKernel, VBufferBId, m_VBufferB);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_LightScatteringKernel, LightScatteringHistoryId, prevScat);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_LightScatteringKernel, CameraDepthTextureId, cameraDepthTexture ?? m_FallbackDepthTex);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_LightScatteringKernel, FogInscatteringCubemapId, fogData.inscatteringColorCubemap != null ? (Texture)fogData.inscatteringColorCubemap : m_FallbackCubemap);
                cmd.SetComputeBufferParam(m_VolFogCompute, m_LightScatteringKernel, DirectionalLightsId, m_DirectionalLightsBuffer);
                cmd.SetComputeIntParam(m_VolFogCompute, DirectionalLightCountId, m_UploadedDirLightCount);
                cmd.SetComputeIntParam(m_VolFogCompute, MainDirectionalLightIndexId, m_UploadedMainDirLightIndex);
                var shadingPool = m_ActiveLocalLightShadingBuffer != null && m_ActiveLocalLightShadingBuffer.IsValid()
                    ? m_ActiveLocalLightShadingBuffer
                    : m_FallbackLocalLightShadingBuffer;
                var visibleSlots = m_ActiveVisibleLocalLightSlotsBuffer != null && m_ActiveVisibleLocalLightSlotsBuffer.IsValid()
                    ? m_ActiveVisibleLocalLightSlotsBuffer
                    : m_FallbackUintBuffer;
                bool hasLocalLights = m_ActiveLocalLightShadingBuffer != null
                    && m_ActiveLocalLightShadingBuffer.IsValid()
                    && m_ActiveVisibleLocalLightSlotsBuffer != null
                    && m_ActiveVisibleLocalLightSlotsBuffer.IsValid()
                    && m_ActiveVisibleLocalLightCount > 0;
                cmd.SetComputeBufferParam(m_VolFogCompute, m_LightScatteringKernel, LocalLightShadingDataId, shadingPool);
                cmd.SetComputeBufferParam(m_VolFogCompute, m_LightScatteringKernel, VisibleLocalLightSlotsId, visibleSlots);
                cmd.SetComputeIntParam(m_VolFogCompute, LocalLightTotalCapacityId, hasLocalLights ? m_ActiveLocalLightTotalCapacity : 0);
                cmd.SetComputeIntParam(m_VolFogCompute, VisibleLocalLightCountId, hasLocalLights ? m_ActiveVisibleLocalLightCount : 0);

                // Bind VSM world-space directional shadows if active.
                BindVsmWorldSample(cmd, m_VolFogCompute, m_LightScatteringKernel, shadowData);

                // Bind GlobalSDF clipmap for upward 45-degree cone sky occlusion.
                BindGlobalSdf(cmd, m_VolFogCompute, m_LightScatteringKernel, globalSdf);

                cmd.SetComputeTextureParam(m_VolFogCompute, m_LightScatteringKernel, RwLightScatteringId, writeScat);
                cmd.DispatchCompute(m_VolFogCompute, m_LightScatteringKernel, groupsX4, groupsY4, groupsZ4);
            }

            // Stage 3: FinalIntegrationCS (front-to-back energy-conserving raymarch + snapshot PreExposure for next frame's history)
            using (new ProfilingScope(cmd, s_VolFogIntegrateSampler))
            {
                cmd.SetComputeBufferParam(m_VolFogCompute, m_FinalIntegrationKernel, VividAutoExposureSystem.PreExposureBufferId, preExp);
                cmd.SetComputeBufferParam(m_VolFogCompute, m_FinalIntegrationKernel, RwVolFogPrevPreExposureBufferId, prevPreExp);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_FinalIntegrationKernel, LightScatteringId, writeScat);
                cmd.SetComputeTextureParam(m_VolFogCompute, m_FinalIntegrationKernel, RwIntegratedLightScatteringId, m_IntegratedLightScattering);
                cmd.DispatchCompute(
                    m_VolFogCompute,
                    m_FinalIntegrationKernel,
                    CoreUtils.DivRoundUp(grid.x, 8),
                    CoreUtils.DivRoundUp(grid.y, 8),
                    1);
            }

            if (historyState != null)
            {
                historyState.HasValidHistory = true;
                historyState.PingPongIndex ^= 1;
            }

            fogData.volumetricComputedThisFrame = true;
            var atmosData = frameData != null && frameData.Contains<VividSkyAtmosphereFrameData>()
                ? frameData.Get<VividSkyAtmosphereFrameData>()
                : null;
            BindGlobalsForTranslucent(cmd, atmosData, fogData);
        }

        /// <summary>
        /// Publishes unified global shader bindings consumed by <c>VividEnvironmentFogSampling.hlsl</c>
        /// in all downstream Forward and Translucent passes (Glass, SheerFabric, Transparent Unlit, Particles).
        /// </summary>
        internal void BindGlobalsForTranslucent(
            CommandBuffer cmd,
            VividSkyAtmosphereFrameData atmosData,
            VividFogFrameData fogData)
        {
            if (cmd == null)
                return;

            EnsureStaticBuffersAndFallbacks();
            if (m_LfvTileDataTex == null || !m_LfvTileDataTex.IsCreated())
                EnsureLfvTileDataTexture(new Vector2Int(1, 1));

            var hasAtmosAp = atmosData != null && atmosData.isActive && atmosData.lutsReady
                && atmosData.cameraAerialPerspectiveVolume != null && atmosData.cameraAerialPerspectiveVolume.rt != null;
            var hasHeightFog = fogData != null && fogData.isActive && fogData.hasHeightFog;
            var hasVolFog = fogData != null && fogData.isActive && fogData.hasVolumetricFog
                && fogData.volumetricComputedThisFrame && m_IntegratedLightScattering != null && m_IntegratedLightScattering.IsCreated();
            var hasLfv = fogData != null && fogData.isActive && fogData.hasLocalFogVolumes && fogData.lfvCulledThisFrame;

            cmd.SetGlobalVector(
                VividEnvFogFlagsId,
                new Vector4(
                    hasAtmosAp ? 1.0f : 0.0f,
                    hasHeightFog ? 1.0f : 0.0f,
                    hasVolFog ? 1.0f : 0.0f,
                    hasLfv ? 1.0f : 0.0f));

            cmd.SetGlobalTexture(
                VividCameraApVolumeId,
                hasAtmosAp ? (Texture)atmosData.cameraAerialPerspectiveVolume.rt : m_Fallback3DBlackAlphaOne);
            cmd.SetGlobalTexture(
                VividIntegratedVolFogId,
                hasVolFog ? (Texture)m_IntegratedLightScattering : m_Fallback3DBlackAlphaOne);
            cmd.SetGlobalTexture(
                VividFogInscatteringCubeId,
                fogData != null && fogData.inscatteringColorCubemap != null ? (Texture)fogData.inscatteringColorCubemap : m_FallbackCubemap);
            cmd.SetGlobalBuffer(VividLfvInstancesId, m_LfvInstancesBuffer);
            cmd.SetGlobalTexture(VividLfvTileDataId, m_LfvTileDataTex);

            var distantBuf = atmosData != null && atmosData.isActive && atmosData.distantSkyLightLutBuffer != null && atmosData.distantSkyLightLutBuffer.IsValid()
                ? atmosData.distantSkyLightLutBuffer
                : (m_ActiveDistantSkyLightBuffer != null && m_ActiveDistantSkyLightBuffer.IsValid()
                    ? m_ActiveDistantSkyLightBuffer
                    : m_FallbackDistantSkyLightBuffer);
            cmd.SetGlobalBuffer(VividEnvDistantSkyLightId, distantBuf);
        }

        /// <summary>
        /// Uploads the finalized <see cref="VividFogConstantBuffer"/> via <paramref name="cmd"/> outside any
        /// native RenderPass so downstream <c>RasterPass</c> composites can draw without calling <c>SetBufferData</c>.
        /// </summary>
        internal void PushConstantBuffer(CommandBuffer cmd, ContextContainer frameData, VividFogFrameData fogData)
        {
            if (cmd == null || fogData == null || !fogData.isActive)
                return;

            var shadowData = frameData != null && frameData.Contains<VividShadowData>()
                ? frameData.Get<VividShadowData>()
                : m_ActiveShadowData;
            var cb = fogData.constantBuffer;
            cb._VolFogShadowAndMisc.x = shadowData != null && shadowData.virtualShadowMapRendered ? 1.0f : 0.0f;
            if (!fogData.volumetricComputedThisFrame)
                cb._VolFogGridZParams.w = 0.0f;
            if (!fogData.lfvCulledThisFrame)
                cb._LfvTileParams.w = 0.0f;
            ConstantBuffer.PushGlobal(cmd, cb, VividFogCBId);
        }

        /// <summary>
        /// In-place <c>Blend One SrcAlpha</c> fullscreen composition directly onto SceneColor (zero copy RT).
        /// Expects <c>VividFogCB</c> to have been uploaded outside the native RenderPass via
        /// <see cref="PushConstantBuffer"/>, <see cref="DispatchLocalFogVolumeCulling"/>, or <see cref="DispatchVolumetricFog"/>.
        /// </summary>
        internal void RecordComposite(
            RasterCommandBuffer cmd,
            VividFogFrameData fogData,
            Texture depthTexture,
            MaterialPropertyBlock tempMpb)
        {
            if (cmd == null || fogData == null || !fogData.isActive || m_CompositeMaterial == null)
                return;

            var mpb = tempMpb ?? m_CompositeMpb;
            PopulateCompositeMpb(mpb, fogData, depthTexture, inputColor: null);
            CoreUtils.DrawFullScreen(cmd, m_CompositeMaterial, mpb, CompositeInPlacePassIndex);
            fogData.hasRenderedCompositeThisFrame = true;
        }

        /// <summary>
        /// Copy-composite variant reading <paramref name="inputColor"/> into OutputColor
        /// (used seamlessly by existing <c>AtmosphericScatteringPass</c> graph slots).
        /// Expects <c>VividFogCB</c> to have been uploaded outside the native RenderPass.
        /// </summary>
        internal void RecordCompositeCopy(
            RasterCommandBuffer cmd,
            VividFogFrameData fogData,
            Texture inputColor,
            Texture depthTexture,
            MaterialPropertyBlock tempMpb)
        {
            if (cmd == null || fogData == null || !fogData.isActive || m_CompositeMaterial == null || inputColor == null)
                return;

            var mpb = tempMpb ?? m_CompositeMpb;
            PopulateCompositeMpb(mpb, fogData, depthTexture, inputColor);
            CoreUtils.DrawFullScreen(cmd, m_CompositeMaterial, mpb, CompositeCopyInputPassIndex);
            fogData.hasRenderedCompositeThisFrame = true;
        }

        public void Dispose()
        {
            m_CameraHistories.Dispose();

            DestroyRenderTexture(ref m_VBufferA);
            DestroyRenderTexture(ref m_VBufferB);
            DestroyRenderTexture(ref m_IntegratedLightScattering);
            DestroyRenderTexture(ref m_LfvTileDataTex);

            ReleaseBuffer(ref m_LfvInstancesBuffer);
            ReleaseBuffer(ref m_LfvCullingSpheresBuffer);
            ReleaseBuffer(ref m_VolFogFluidSmokeBuffer);
            ReleaseBuffer(ref m_DirectionalLightsBuffer);
            ReleaseBuffer(ref m_FallbackLocalLightShadingBuffer);
            ReleaseBuffer(ref m_FallbackUintBuffer);
            m_ActiveLocalLightShadingBuffer = null;
            m_ActiveVisibleLocalLightSlotsBuffer = null;
            ReleaseBuffer(ref m_FallbackDistantSkyLightBuffer);
            ReleaseBuffer(ref m_FallbackGlobalSdfPagesBuffer);
            ReleaseBuffer(ref m_FallbackPrevPreExposureBuffer);

            DestroyObject(ref m_FallbackCubemap);
            DestroyObject(ref m_Fallback3DBlackAlphaOne);
            DestroyObject(ref m_Fallback3DZero);
            DestroyObject(ref m_Fallback3DZeroRG);
            DestroyObject(ref m_FallbackDepthTex);
            DestroyObject(ref m_CompositeMaterial);

            m_LfvCullCompute = null;
            m_VolFogCompute = null;
            m_WorkingGridSize = Vector3Int.zero;
            m_LfvTileRes = Vector2Int.zero;
            m_ActivePreExposureBuffer = null;
            m_ActivePrevPreExposureBuffer = null;
            m_ActiveDistantSkyLightBuffer = null;
            m_ActiveShadowData = null;
        }

        private GraphicsBuffer ResolveActivePreExposureBuffer(ContextContainer frameData = null)
        {
            if (frameData != null && frameData.Contains<VividExposureData>())
                return VividAutoExposureSystem.ResolvePreExposureBuffer(frameData.Get<VividExposureData>());

            return m_ActivePreExposureBuffer != null && m_ActivePreExposureBuffer.IsValid()
                ? m_ActivePreExposureBuffer
                : VividAutoExposureSystem.GetOrCreateDefaultExposureBuffer();
        }

        private void PopulateCompositeMpb(
            MaterialPropertyBlock mpb,
            VividFogFrameData fogData,
            Texture depthTexture,
            Texture inputColor)
        {
            mpb.Clear();
            var preExp = ResolveActivePreExposureBuffer();
            if (preExp != null)
                mpb.SetBuffer(VividAutoExposureSystem.PreExposureBufferId, preExp);

            if (inputColor != null)
                mpb.SetTexture(InputColorId, inputColor);

            SetDepthTexture(mpb, depthTexture ?? m_FallbackDepthTex);
            var useIntegratedVolFog = fogData.hasVolumetricFog
                && fogData.volumetricComputedThisFrame
                && m_IntegratedLightScattering != null
                && m_IntegratedLightScattering.IsCreated();
            mpb.SetTexture(
                IntegratedLightScatteringTexId,
                useIntegratedVolFog ? (Texture)m_IntegratedLightScattering : m_Fallback3DBlackAlphaOne);
            mpb.SetTexture(FogInscatteringCubemapId, fogData.inscatteringColorCubemap != null ? (Texture)fogData.inscatteringColorCubemap : m_FallbackCubemap);
            mpb.SetBuffer(LfvInstancesId, m_LfvInstancesBuffer);
            mpb.SetTexture(LfvTileDataId, m_LfvTileDataTex);
            var distantSkyBuf = m_ActiveDistantSkyLightBuffer != null && m_ActiveDistantSkyLightBuffer.IsValid()
                ? m_ActiveDistantSkyLightBuffer
                : m_FallbackDistantSkyLightBuffer;
            mpb.SetBuffer(DistantSkyLightLutBufferId, distantSkyBuf);
            VirtualShadowMapWorldSampleBinding.Bind(mpb, m_ActiveShadowData);
        }

        private int GatherAndUploadLocalFogVolumes(int collectedCount, Vector3 cameraPosWS)
        {
            var count = Mathf.Min(collectedCount, LfvMaxInstances);
            if (count == 0)
                return 0;

            Unity.Mathematics.float3 camPos = new Unity.Mathematics.float3(cameraPosWS.x, cameraPosWS.y, cameraPosWS.z);
            for (int i = 0; i < count; i++)
            {
                ref readonly SceneLocalFogVolumeData vol = ref m_LfvEcsScratch[i];
                Unity.Mathematics.float3 d = vol.WorldPosition - camPos;
                m_LfvSortScratch[i] = new LfvSortEntry
                {
                    Index = i,
                    Priority = vol.SortPriority,
                    DistanceSq = Unity.Mathematics.math.lengthsq(d)
                };
            }

            // Insertion sort (N <= 32, zero-alloc, deterministic): lower priority first, farther first (back-to-front).
            for (int i = 1; i < count; i++)
            {
                var key = m_LfvSortScratch[i];
                int j = i - 1;
                while (j >= 0 && CompareSortEntry(m_LfvSortScratch[j], key) > 0)
                {
                    m_LfvSortScratch[j + 1] = m_LfvSortScratch[j];
                    j--;
                }
                m_LfvSortScratch[j + 1] = key;
            }

            for (int i = 0; i < count; i++)
            {
                ref readonly SceneLocalFogVolumeData vol = ref m_LfvEcsScratch[m_LfvSortScratch[i].Index];
                m_LfvGpuScratch[i] = vol.BuildGpuInstance(in camPos);
                m_LfvSphereScratch[i] = vol.BuildCullingSphere(in camPos);
            }

            m_LfvInstancesBuffer.SetData(m_LfvGpuScratch, 0, 0, count);
            m_LfvCullingSpheresBuffer.SetData(m_LfvSphereScratch, 0, 0, count);
            return count;
        }

        private static int CompareSortEntry(in LfvSortEntry a, in LfvSortEntry b)
        {
            if (a.Priority != b.Priority)
                return a.Priority < b.Priority ? -1 : 1;
            // Farther volume draws behind closer volume (back-to-front).
            if (a.DistanceSq > b.DistanceSq)
                return -1;
            if (a.DistanceSq < b.DistanceSq)
                return 1;
            return 0;
        }

        private void UploadLightBuffers(VividLightData lightData, Camera camera, int frameIndex)
        {
            m_UploadedDirLightCount = 0;
            m_UploadedMainDirLightIndex = -1;
            m_ActiveVisibleLocalLightCount = 0;
            m_ActiveLocalLightTotalCapacity = 0;
            m_ActiveLocalLightShadingBuffer = null;
            m_ActiveVisibleLocalLightSlotsBuffer = null;

            VividRP.Runtime.Lighting.VividLightCameraCullState cullState = null;
            if (camera != null)
                VividRP.Runtime.Lighting.VividLightSystem.CompleteCullForCamera(camera, frameIndex, out cullState);
            var bufferSet = VividRP.Runtime.Lighting.VividLightSystem.BufferSet;
            var shadingBuf = bufferSet?.LocalLightShadingBuffer;
            bool hasResidentPool = shadingBuf != null && shadingBuf.IsValid();

            if (lightData != null && lightData.directionalLights != null && lightData.directionalLightCount > 0)
            {
                var dCount = Mathf.Min(lightData.directionalLightCount, MaxDirectionalLightsUpload);
                Array.Copy(lightData.directionalLights, 0, m_DirLightScratch, 0, dCount);
                m_DirectionalLightsBuffer.SetData(m_DirLightScratch, 0, 0, dCount);
                m_UploadedDirLightCount = dCount;
                m_UploadedMainDirLightIndex = lightData.hasMainDirectionalLight && lightData.mainDirectionalLightIndex < dCount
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
                    m_DirLightScratch[i] = new VividLightData.DirectionalLightData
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
                        padding = Vector3.zero,
                    };
                }
                m_DirectionalLightsBuffer.SetData(m_DirLightScratch, 0, 0, dCount);
                m_UploadedDirLightCount = dCount;
                m_UploadedMainDirLightIndex = cullState.MainDirectionalLightIndex >= 0 && cullState.MainDirectionalLightIndex < dCount
                    ? cullState.MainDirectionalLightIndex
                    : 0;
            }

            if (cullState != null && hasResidentPool)
            {
                m_ActiveLocalLightShadingBuffer = shadingBuf;
                m_ActiveVisibleLocalLightSlotsBuffer = cullState.VisibleLocalLightSlotsBuffer;
                m_ActiveLocalLightTotalCapacity = VividRP.Runtime.Lighting.VividLightSystem.Scene != null
                    ? VividRP.Runtime.Lighting.VividLightSystem.Scene.TotalCapacity
                    : shadingBuf.count;
                m_ActiveVisibleLocalLightCount = Mathf.Min(cullState.Summary.VisibleLocalLightCount, MaxPunctualLightsUpload);
            }
        }

        private VividFogConstantBuffer BuildConstantBuffer(
            VividExponentialHeightFog fog,
            VividSkyLight skyLight,
            VividSkyAtmosphereFrameData atmosData,
            VividLightData lightData,
            int viewportWidth,
            int viewportHeight,
            Vector3 cameraPosWS,
            Vector3 cameraFwdWS,
            float nearPlane,
            int gridPixelSize,
            Vector3Int gridSize,
            Vector2Int tileRes,
            int lfvCount,
            Matrix4x4 relWorldToClip,
            Matrix4x4 clipToRelWorld,
            Matrix4x4 prevRelWorldToClip,
            bool historyValid,
            bool useGlobalSdf,
            bool useVsmShadow,
            int frameIndex)
        {
            var hasHeightFog = fog != null;
            var density0 = hasHeightFog ? fog.PrimaryDensityPerMeter : 0.0f;
            var falloff0 = hasHeightFog ? fog.PrimaryHeightFalloffPerMeter : 0.02f;
            var height0 = hasHeightFog ? fog.PrimaryHeightMeters : 0.0f;

            var density1 = hasHeightFog ? fog.SecondaryDensityPerMeter : 0.0f;
            var falloff1 = hasHeightFog ? fog.SecondaryHeightFalloffPerMeter : 0.02f;
            var height1 = hasHeightFog ? fog.SecondaryHeightMeters : 0.0f;

            var maxObserverHeight = float.MaxValue;
            var clampedCamY = Mathf.Min(cameraPosWS.y, maxObserverHeight);
            var originTerm0 = PreComputeFogOriginFactor(clampedCamY, height0, falloff0, density0);
            var originTerm1 = PreComputeFogOriginFactor(clampedCamY, height1, falloff1, density1);

            var hasSkyAtmos = atmosData != null && atmosData.isActive;
            var matchVFog = hasHeightFog && fog.matchVolumetricFog;

            // Match UE: when MatchVolumetricFog is true, base fog inscattering is 0 (driven by SkyAtmosphere + VolumetricFogEmissive).
            var fogInscatterLin = hasHeightFog && !matchVFog
                ? fog.fogInscatteringLuminance.linear
                : Color.black;
            var minFogOpacity = hasHeightFog ? 1.0f - Mathf.Clamp01(fog.fogMaxOpacity) : 1.0f;

            var skyAtmosAmbientScale = hasHeightFog ? fog.skyAtmosphereAmbientContributionColorScale.linear : Color.white;
            var skyAtmosHeightFogContribution = hasSkyAtmos && atmosData.component != null
                ? Mathf.Clamp01(atmosData.component.heightFogContribution)
                : 0.0f;

            // Resolve main directional light for HeightFog directional inscattering & LFV lighting.
            var mainDirWS = Vector3.up;
            var mainDirColor = Vector3.zero;
            var hasMainDir = false;
            if (hasSkyAtmos && atmosData.light0Enabled)
            {
                mainDirWS = atmosData.light0DirectionWS;
                mainDirColor = atmosData.light0GroundPostTransmittance;
                hasMainDir = true;
            }
            else if (lightData != null && lightData.hasDirectionalLights && lightData.directionalLights != null)
            {
                var idx = lightData.hasMainDirectionalLight ? lightData.mainDirectionalLightIndex : 0;
                if (idx >= 0 && idx < lightData.directionalLightCount)
                {
                    mainDirWS = lightData.directionalLights[idx].directionWS;
                    mainDirColor = lightData.directionalLights[idx].color;
                    hasMainDir = true;
                }
            }

            var dirInscatterColor = hasHeightFog && !matchVFog ? fog.directionalInscatteringLuminance.linear : Color.black;
            var dirInscatterStart = hasHeightFog
                ? (hasMainDir && (hasSkyAtmos || dirInscatterColor.maxColorComponent > 0.0f) ? Mathf.Max(0.0f, fog.directionalInscatteringStartDistanceMeters) : -1.0f)
                : -1.0f;

            // Optional inscattering cubemap parameters (UE SceneCore.cpp).
            var useCubemap = hasHeightFog && fog.inscatteringColorCubemap != null;
            var nonDirDist = hasHeightFog ? Mathf.Max(0.0f, fog.nonDirectionalInscatteringColorDistanceMeters) : 10.0f;
            var fullDirDist = hasHeightFog ? Mathf.Max(nonDirDist + 0.001f, fog.fullyDirectionalInscatteringColorDistanceMeters) : 1000.0f;
            var mipDistScale = 1.0f / (fullDirDist - nonDirDist);
            var mipDistBias = -nonDirDist * mipDistScale;
            var cubemapMaxMip = useCubemap ? Mathf.Max(0, fog.inscatteringColorCubemap.mipmapCount - 1) : 0;
            var cubemapRotRad = hasHeightFog ? fog.inscatteringColorCubemapAngleDeg * Mathf.Deg2Rad : 0.0f;
            if (useCubemap)
            {
                var tintLin = fog.inscatteringTextureTint.linear;
                fogInscatterLin = new Color(tintLin.r, tintLin.g, tintLin.b, 1.0f);
            }

            // VolumetricFog parameters.
            var applyVolFog = (hasHeightFog && fog.enableVolumetricFog) || (!hasHeightFog && lfvCount > 0);
            var volFogMaxDist = hasHeightFog ? Mathf.Max(1.0f, fog.volumetricFogViewDistanceMeters) : 60.0f;
            var volFogStartDist = hasHeightFog ? Mathf.Max(0.0f, fog.volumetricFogStartDistanceMeters) : 0.0f;
            var volFogNearFade = hasHeightFog ? Mathf.Max(0.0f, fog.volumetricFogNearFadeInDistanceMeters) : 0.0f;
            var volFogNearFadeInv = volFogNearFade > 1e-4f ? 1.0f / volFogNearFade : 0.0f;
            var depthDistScale = hasHeightFog ? Mathf.Clamp(fog.depthDistributionScale, 1.0f, 128.0f) : 32.0f;
            var gridZParams = CalculateGridZParamsMeters(volFogStartDist, nearPlane, volFogMaxDist, gridSize.z, depthDistScale);

            var albedoLin = hasHeightFog ? fog.volumetricFogAlbedo.linear : Color.white;
            var phaseG = hasHeightFog ? Mathf.Clamp(fog.volumetricFogScatteringDistribution, -0.99f, 0.99f) : 0.2f;
            var emissiveLin = hasHeightFog ? fog.volumetricFogEmissive.linear : Color.black;
            var extScale = hasHeightFog ? Mathf.Max(0.0f, fog.volumetricFogExtinctionScale) : 1.0f;

            var svPosToVolumeUvX = 1.0f / Mathf.Max(1.0f, gridSize.x * gridPixelSize);
            var svPosToVolumeUvY = 1.0f / Mathf.Max(1.0f, gridSize.y * gridPixelSize);
            var uvMaxX = Mathf.Max(0.0f, (gridSize.x - 0.5f) / gridSize.x);
            var uvMaxY = Mathf.Max(0.0f, (gridSize.y - 0.5f) / gridSize.y);

            var skyTint = skyLight != null ? skyLight.lightColor.linear * Mathf.Max(0.0f, skyLight.intensity) : Color.white;
            var skyVolIntensity = skyLight != null ? Mathf.Max(0.0f, skyLight.volumetricScatteringIntensity) : 1.0f;

            var w = Mathf.Max(1, viewportWidth);
            var h = Mathf.Max(1, viewportHeight);

            return new VividFogConstantBuffer
            {
                _FogExponentialParams = new Vector4(originTerm0, falloff0, maxObserverHeight, hasHeightFog ? Mathf.Max(0.0f, fog.startDistanceMeters) : 0.0f),
                _FogExponentialParams2 = new Vector4(originTerm1, falloff1, density1, height1),
                _FogExponentialParams3 = new Vector4(density0, height0, useCubemap ? 1.0f : 0.0f, hasHeightFog ? Mathf.Max(0.0f, fog.fogCutoffDistanceMeters) : 0.0f),
                _FogColorParameter = new Vector4(fogInscatterLin.r, fogInscatterLin.g, fogInscatterLin.b, minFogOpacity),
                _FogSkyAtmosAmbientScale = new Vector4(skyAtmosAmbientScale.r, skyAtmosAmbientScale.g, skyAtmosAmbientScale.b, skyAtmosHeightFogContribution),
                _FogDirectionalInscatteringDir = new Vector4(mainDirWS.x, mainDirWS.y, mainDirWS.z, dirInscatterStart),
                _FogDirectionalInscatteringColor = new Vector4(dirInscatterColor.r, dirInscatterColor.g, dirInscatterColor.b, hasHeightFog ? Mathf.Clamp(fog.directionalInscatteringExponent, 2.0f, 64.0f) : 4.0f),
                _FogInscatteringTexParams = new Vector4(mipDistScale, mipDistBias, cubemapMaxMip, hasHeightFog ? Mathf.Max(0.0f, fog.endDistanceMeters) : 0.0f),
                _FogCubemapRotAndFlags = new Vector4(Mathf.Sin(cubemapRotRad), Mathf.Cos(cubemapRotRad), matchVFog ? 1.0f : 0.0f, hasSkyAtmos ? 1.0f : 0.0f),
                _FogAtmosLight0OnGround = new Vector4(
                    hasSkyAtmos ? atmosData.light0GroundPostTransmittance.x : 0.0f,
                    hasSkyAtmos ? atmosData.light0GroundPostTransmittance.y : 0.0f,
                    hasSkyAtmos ? atmosData.light0GroundPostTransmittance.z : 0.0f,
                    hasSkyAtmos && atmosData.light0Enabled ? 1.0f : 0.0f),
                _FogAtmosLight1OnGround = new Vector4(
                    hasSkyAtmos ? atmosData.light1GroundPostTransmittance.x : 0.0f,
                    hasSkyAtmos ? atmosData.light1GroundPostTransmittance.y : 0.0f,
                    hasSkyAtmos ? atmosData.light1GroundPostTransmittance.z : 0.0f,
                    hasSkyAtmos && atmosData.light1Enabled ? 1.0f : 0.0f),
                _FogAtmosLight1Dir = new Vector4(
                    hasSkyAtmos ? atmosData.light1DirectionWS.x : 0.0f,
                    hasSkyAtmos ? atmosData.light1DirectionWS.y : 1.0f,
                    hasSkyAtmos ? atmosData.light1DirectionWS.z : 0.0f,
                    hasHeightFog && fog.overrideLightColorsWithFogInscatteringColors ? 1.0f : 0.0f),

                _VolFogGridSize = new Vector4(gridSize.x, gridSize.y, gridSize.z, gridPixelSize),
                _VolFogInvGridSize = new Vector4(1.0f / gridSize.x, 1.0f / gridSize.y, 1.0f / gridSize.z, volFogMaxDist),
                _VolFogGridZParams = new Vector4(gridZParams.x, gridZParams.y, gridZParams.z, applyVolFog ? 1.0f : 0.0f),
                _VolFogStartAndFade = new Vector4(
                    volFogStartDist,
                    volFogNearFadeInv,
                    hasHeightFog ? Mathf.Clamp(fog.upsampleJitterMultiplier, 0.0f, 2.0f) : 0.5f,
                    hasHeightFog ? Mathf.Clamp(fog.historyWeight, 0.0f, 0.98f) : 0.9f),
                _VolFogAlbedoAndPhaseG = new Vector4(albedoLin.r, albedoLin.g, albedoLin.b, phaseG),
                _VolFogEmissiveAndExtScale = new Vector4(emissiveLin.r, emissiveLin.g, emissiveLin.b, extScale),
                _VolFogScreenToVolumeUV = new Vector4(svPosToVolumeUvX, svPosToVolumeUvY, uvMaxX, uvMaxY),
                _VolFogSkyLightParams = new Vector4(skyTint.r, skyTint.g, skyTint.b, skyVolIntensity),
                _VolFogHistoryParams = new Vector4(historyValid ? 1.0f : 0.0f, 1.0f, frameIndex & 7, useGlobalSdf ? 1.0f : 0.0f),
                _VolFogShadowAndMisc = new Vector4(
                    useVsmShadow ? 1.0f : 0.0f,
                    hasHeightFog ? Mathf.Max(0.0f, fog.volumetricFogStaticLightingScatteringIntensity) : 1.0f,
                    DefaultGlobalSdfMaxOcclusionDistMeters,
                    DefaultHistoryMissSupersampleCount),
                _VolFogViewportSize = new Vector4(w, h, 1.0f / w, 1.0f / h),

                _LfvTileParams = new Vector4(tileRes.x, tileRes.y, LfvTilePixelSize, lfvCount),
                _LfvBehaviorParams = new Vector4(DefaultLfvMaxDensityIntoVolumetricFog, applyVolFog ? 1.0f : 0.0f, 0.0f, 0.0f),
                _LfvDirLightColor = new Vector4(mainDirColor.x, mainDirColor.y, mainDirColor.z, 0.0f),
                _LfvDirLightDir = new Vector4(mainDirWS.x, mainDirWS.y, mainDirWS.z, nearPlane),

                _FogCameraPositionWS = new Vector4(cameraPosWS.x, cameraPosWS.y, cameraPosWS.z, 0.0f),
                _FogCameraForwardWS = new Vector4(cameraFwdWS.x, cameraFwdWS.y, cameraFwdWS.z, 0.0f),

                _FogUnjitteredClipToRelWorld = clipToRelWorld,
                _FogUnjitteredRelWorldToClip = relWorldToClip,
                _FogUnjitteredPrevRelWorldToClip = prevRelWorldToClip,

                _VolFogJitterOffset0 = ComputeHaltonJitter(frameIndex - 0),
                _VolFogJitterOffset1 = ComputeHaltonJitter(frameIndex - 1),
                _VolFogJitterOffset2 = ComputeHaltonJitter(frameIndex - 2),
                _VolFogJitterOffset3 = ComputeHaltonJitter(frameIndex - 3),
                _VolFogJitterOffset4 = ComputeHaltonJitter(frameIndex - 4),
                _VolFogJitterOffset5 = ComputeHaltonJitter(frameIndex - 5),
                _VolFogJitterOffset6 = ComputeHaltonJitter(frameIndex - 6),
                _VolFogJitterOffset7 = ComputeHaltonJitter(frameIndex - 7)
            };
        }

        private static float PreComputeFogOriginFactor(float originHeight, float fogHeight, float fogFalloff, float fogDensity)
        {
            if (fogDensity <= 0.0f)
                return 0.0f;

            var power = Mathf.Clamp(-fogFalloff * (originHeight - fogHeight), -125.0f, 126.0f);
            return fogDensity * Mathf.Pow(2.0f, power);
        }

        private static Vector4 ComputeHaltonJitter(int frame)
        {
            var idx = (frame & 63) + 1;
            return new Vector4(
                Halton(idx, 2),
                Halton(idx, 3),
                Halton(idx, 5),
                0.0f);
        }

        private static float Halton(int index, int radix)
        {
            float result = 0.0f;
            float fraction = 1.0f / radix;
            int i = index;
            while (i > 0)
            {
                result += (i % radix) * fraction;
                i /= radix;
                fraction /= radix;
            }
            return result;
        }

        private void BindVsmWorldSample(CommandBuffer cmd, ComputeShader shader, int kernel, VividShadowData shadowData)
        {
            VirtualShadowMapWorldSampleBinding.Bind(cmd, shader, kernel, shadowData);
        }

        private void BindGlobalSdf(CommandBuffer cmd, ComputeShader shader, int kernel, VividGlobalSdfFrameData globalSdf)
        {
            if (globalSdf != null
                && globalSdf.Recorded
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount
                && globalSdf.Pages != null
                && globalSdf.Pages.innerHandle.IsValid())
            {
                var nearTex = globalSdf.Outputs[0]?.innerHandle.ResolveTexture() ?? m_Fallback3DZero;
                var midTex = globalSdf.Outputs[1]?.innerHandle.ResolveTexture() ?? m_Fallback3DZero;
                var farTex = globalSdf.Outputs[2]?.innerHandle.ResolveTexture() ?? m_Fallback3DZero;
                var mipTex = globalSdf.Mip?.innerHandle.ResolveTexture() ?? m_Fallback3DZero;
                GraphicsBuffer pagesBuf = globalSdf.Pages.innerHandle;
                if (pagesBuf == null || !pagesBuf.IsValid())
                    pagesBuf = m_FallbackGlobalSdfPagesBuffer;

                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, nearTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, midTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, farTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, mipTex);
                cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, pagesBuf);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, globalSdf.Levels);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, globalSdf.Scroll);
                cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, globalSdf.Mip != null ? 1 : 0);
                return;
            }

            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, m_Fallback3DZero);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, m_Fallback3DZero);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, m_Fallback3DZero);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, m_Fallback3DZero);
            cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, m_FallbackGlobalSdfPagesBuffer);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, m_FallbackSdfLevels);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, m_FallbackSdfScroll);
            cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, 0);
        }

        private void EnsureVolumetricTextures(Vector3Int gridSize)
        {
            if (m_VBufferA != null && m_VBufferB != null && m_IntegratedLightScattering != null
                && m_VBufferA.IsCreated() && m_VBufferB.IsCreated() && m_IntegratedLightScattering.IsCreated()
                && m_WorkingGridSize == gridSize)
            {
                return;
            }

            DestroyRenderTexture(ref m_VBufferA);
            DestroyRenderTexture(ref m_VBufferB);
            DestroyRenderTexture(ref m_IntegratedLightScattering);

            m_VBufferA = Create3DVolume(gridSize, "VividVolFogVBufferA");
            m_VBufferB = Create3DVolume(gridSize, "VividVolFogVBufferB");
            m_IntegratedLightScattering = Create3DVolume(gridSize, "VividVolFogIntegrated");
            m_WorkingGridSize = gridSize;
        }

        private void EnsureLfvTileDataTexture(Vector2Int tileRes)
        {
            var sliceCount = LfvMaxInstances + 1;
            if (m_LfvTileDataTex != null && m_LfvTileDataTex.IsCreated() && m_LfvTileRes == tileRes)
                return;

            DestroyRenderTexture(ref m_LfvTileDataTex);
            m_LfvTileDataTex = new RenderTexture(tileRes.x, tileRes.y, 0)
            {
                name = "VividLFVTileData",
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = sliceCount,
                graphicsFormat = GraphicsFormat.R32_UInt,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            m_LfvTileDataTex.Create();
            m_LfvTileRes = tileRes;
        }

        private void EnsureStaticBuffersAndFallbacks()
        {
            if (m_LfvInstancesBuffer == null || !m_LfvInstancesBuffer.IsValid())
            {
                ReleaseBuffer(ref m_LfvInstancesBuffer);
                // 1:1 stride match with VividLocalFogVolumeGpuInstance (64 B) & HLSL VividLocalFogVolumePackedInstance.
                m_LfvInstancesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, LfvMaxInstances, VividLocalFogVolumeGpuInstance.Stride)
                {
                    name = "VividLFVInstances"
                };
            }

            if (m_LfvCullingSpheresBuffer == null || !m_LfvCullingSpheresBuffer.IsValid())
            {
                ReleaseBuffer(ref m_LfvCullingSpheresBuffer);
                m_LfvCullingSpheresBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, LfvMaxInstances, sizeof(float) * 4)
                {
                    name = "VividLFVCullingSpheres"
                };
            }

            if (m_DirectionalLightsBuffer == null || !m_DirectionalLightsBuffer.IsValid())
            {
                ReleaseBuffer(ref m_DirectionalLightsBuffer);
                m_DirectionalLightsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxDirectionalLightsUpload, VividLightData.DirectionalLightData.Stride)
                {
                    name = "VividVolFogDirectionalLights"
                };
            }

            if (m_FallbackLocalLightShadingBuffer == null || !m_FallbackLocalLightShadingBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackLocalLightShadingBuffer);
                m_FallbackLocalLightShadingBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    VividRP.Runtime.Lighting.VividLocalLightShadingGpuData.Stride)
                {
                    name = "VividVolFogFallbackLocalLightShading"
                };
            }

            if (m_FallbackUintBuffer == null || !m_FallbackUintBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackUintBuffer);
                m_FallbackUintBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "VividVolFogFallbackUint"
                };
            }

            if (m_FallbackDistantSkyLightBuffer == null || !m_FallbackDistantSkyLightBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackDistantSkyLightBuffer);
                m_FallbackDistantSkyLightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float) * 4)
                {
                    name = "VividFogFallbackDistantSkyLight"
                };
                m_FallbackDistantSkyLightBuffer.SetData(new[] { Vector4.zero });
            }

            if (m_FallbackGlobalSdfPagesBuffer == null || !m_FallbackGlobalSdfPagesBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackGlobalSdfPagesBuffer);
                m_FallbackGlobalSdfPagesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "VividFogFallbackGlobalSdfPages"
                };
                m_FallbackGlobalSdfPagesBuffer.SetData(new[] { 0u });
            }

            if (m_FallbackPrevPreExposureBuffer == null || !m_FallbackPrevPreExposureBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackPrevPreExposureBuffer);
                m_FallbackPrevPreExposureBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float) * 4)
                {
                    name = "VividFogFallbackPrevPreExposure"
                };
                m_FallbackPrevPreExposureBuffer.SetData(new[] { Vector4.one });
            }

            if (m_FallbackCubemap == null)
            {
                m_FallbackCubemap = new Cubemap(1, TextureFormat.RGBAHalf, false)
                {
                    name = "VividFogFallbackCubemap",
                    hideFlags = HideFlags.HideAndDontSave
                };
                var black = new[] { Color.black };
                for (int f = 0; f < 6; f++)
                    m_FallbackCubemap.SetPixels(black, (CubemapFace)f);
                m_FallbackCubemap.Apply(false, true);
            }

            if (m_Fallback3DBlackAlphaOne == null)
            {
                m_Fallback3DBlackAlphaOne = new Texture3D(1, 1, 1, TextureFormat.RGBAHalf, false)
                {
                    name = "VividFogFallback3DIdentity",
                    hideFlags = HideFlags.HideAndDontSave
                };
                m_Fallback3DBlackAlphaOne.SetPixel(0, 0, 0, new Color(0.0f, 0.0f, 0.0f, 1.0f));
                m_Fallback3DBlackAlphaOne.Apply(false, true);
            }

            if (m_Fallback3DZero == null)
            {
                m_Fallback3DZero = new Texture3D(1, 1, 1, TextureFormat.RHalf, false)
                {
                    name = "VividFogFallback3DSdf",
                    hideFlags = HideFlags.HideAndDontSave
                };
                m_Fallback3DZero.SetPixel(0, 0, 0, new Color(8.0f, 0.0f, 0.0f, 0.0f));
                m_Fallback3DZero.Apply(false, true);
            }

            if (m_Fallback3DZeroRG == null)
            {
                m_Fallback3DZeroRG = new Texture3D(1, 1, 1, TextureFormat.RGHalf, false)
                {
                    name = "VividFogFallback3DSmokeZero",
                    hideFlags = HideFlags.HideAndDontSave
                };
                m_Fallback3DZeroRG.SetPixel(0, 0, 0, Color.black);
                m_Fallback3DZeroRG.Apply(false, true);
            }

            if (m_VolFogFluidSmokeBuffer == null || !m_VolFogFluidSmokeBuffer.IsValid())
            {
                ReleaseBuffer(ref m_VolFogFluidSmokeBuffer);
                m_VolFogFluidSmokeBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    MaxVolFogFluidSmokeVolumes,
                    VividVolFogFluidSmokeGpuData.Stride)
                {
                    name = "VividVolFogFluidSmokeVolumes"
                };
            }

            if (m_FallbackDepthTex == null)
            {
                m_FallbackDepthTex = new Texture2D(1, 1, TextureFormat.RFloat, false)
                {
                    name = "VividFogFallbackDepth",
                    hideFlags = HideFlags.HideAndDontSave
                };
                m_FallbackDepthTex.SetPixel(0, 0, Color.black);
                m_FallbackDepthTex.Apply(false, true);
            }
        }

        private int PrepareFluidSmokeInjection(Camera camera)
        {
            for (int i = 0; i < MaxVolFogFluidSmokeVolumes; i++)
                m_SmokeDensitySlotScratch[i] = m_Fallback3DZeroRG;

            if (VividFluidSmokeSceneRegistry.VolumeCount == 0)
                return 0;

            m_SmokeScratchComponents.Clear();
            int total = VividFluidSmokeSceneRegistry.CollectVolumes(camera, m_SmokeScratchComponents);
            int count = 0;
            for (int i = 0; i < total && count < MaxVolFogFluidSmokeVolumes; i++)
            {
                var vol = m_SmokeScratchComponents[i];
                if (vol == null || !vol.isActiveAndEnabled || !vol.injectIntoVolumetricFog || vol.volumetricFogInjectionScale <= 1e-4f)
                    continue;
                var densTex = VividFluidSmokeSystem.GetDensityTempTexture(vol);
                if (densTex == null)
                    continue;

                var ext = vol.GetLocalBoundsExtentMeters();
                var albedoLin = vol.smokeAlbedo.linear;
                var emLin = vol.emissionColor.linear;
                m_SmokeGpuScratch[count] = new VividVolFogFluidSmokeGpuData
                {
                    worldToLocal = vol.GetMeterWorldToLocalMatrix(),
                    localBoundsExtentAndExtScale = new Vector4(
                        ext.x,
                        ext.y,
                        ext.z,
                        Mathf.Max(vol.extinctionScale, 0.0f) * Mathf.Max(vol.volumetricFogInjectionScale, 0.0f)),
                    albedoAndTempScale = new Vector4(albedoLin.r, albedoLin.g, albedoLin.b, Mathf.Max(vol.emissionTemperatureScale, 0.0f)),
                    emissionAndTempThreshold = new Vector4(emLin.r, emLin.g, emLin.b, Mathf.Max(vol.emissionTemperatureThreshold, 0.0f)),
                    reserved = Vector4.zero
                };
                m_SmokeDensitySlotScratch[count] = densTex;
                count++;
            }

            if (count > 0)
                m_VolFogFluidSmokeBuffer.SetData(m_SmokeGpuScratch, 0, 0, count);

            return count;
        }

        private static RenderTexture Create3DVolume(Vector3Int size, string name)
        {
            var rt = new RenderTexture(size.x, size.y, 0)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex3D,
                volumeDepth = size.z,
                graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        private static void SetDepthTexture(MaterialPropertyBlock mpb, Texture texture)
        {
            if (texture is RenderTexture rt && (rt.depth > 0 || rt.depthStencilFormat != GraphicsFormat.None))
            {
                mpb.SetTexture(CameraDepthTextureId, rt, RenderTextureSubElement.Depth);
                return;
            }

            mpb.SetTexture(CameraDepthTextureId, texture);
        }

        private static void DestroyRenderTexture(ref RenderTexture rt)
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

        private static void DestroyObject<T>(ref T obj) where T : UnityEngine.Object
        {
            if (obj != null)
            {
                CoreUtils.Destroy(obj);
                obj = null;
            }
        }

        private static int FindKernel(ComputeShader shader, string name)
        {
            return shader != null && shader.HasKernel(name) ? shader.FindKernel(name) : -1;
        }
    }
}
