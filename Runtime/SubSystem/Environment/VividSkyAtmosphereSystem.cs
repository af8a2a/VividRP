using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Owns and dispatches the 5 UE 5.7.4 SkyAtmosphere LUTs:
    /// <list type="number">
    ///   <item>TransmittanceLUT (256x64, cached by atmosphere setup version)</item>
    ///   <item>MultiScatteredLuminanceLUT (32x32, cached by atmosphere setup version)</item>
    ///   <item>DistantSkyLightLUT (1x1 StructuredBuffer via 8x8=64 sphere reduction)</item>
    ///   <item>SkyViewLUT (192x104, local SkyViewLutReferential Z-up)</item>
    ///   <item>CameraAerialPerspectiveVolume (32x32x16, 96 km squared depth distribution)</item>
    /// </list>
    /// Also handles sun-light physical atmospheric transmittance coupling, fullscreen composition,
    /// and un-exposed sun-disk-free cubemap baking for <see cref="VividSkyLight"/>.
    /// </summary>
    internal sealed class VividSkyAtmosphereSystem : IDisposable
    {
        public const int TransmittanceLutWidth = 256;
        public const int TransmittanceLutHeight = 64;
        public const int MultiScatteringLutWidth = 32;
        public const int MultiScatteringLutHeight = 32;
        public const int SkyViewLutWidth = 192;
        public const int SkyViewLutHeight = 104;
        public const int AerialPerspectiveVolumeWidth = 32;
        public const int AerialPerspectiveVolumeHeight = 32;
        public const int AerialPerspectiveVolumeDepth = 16;
        public const float AerialPerspectiveVolumeDepthKm = 96.0f;

        private const float DefaultTransmittanceSampleCount = 10.0f;
        private const float DefaultMultiScatteringSampleCount = 15.0f;
        private const float DefaultFastSkySampleCountMin = 4.0f;
        private const float DefaultFastSkySampleCountMax = 32.0f;
        private const float DefaultFastSkyDistanceToMaxKm = 150.0f;
        private const float DefaultRayMarchSampleCountMin = 2.0f;
        private const float DefaultRayMarchSampleCountMax = 32.0f;
        private const float DefaultRayMarchDistanceToMaxKm = 150.0f;
        private const float DefaultAerialPerspectiveSamplesPerSlice = 2.0f;
        private const float DefaultDistantSkyLightAltitudeKm = 6.0f;
        private const float DefaultSunAngularDiameterDeg = 0.5357f;
        private const int UniformSphereSampleCount = 64;

        private const string CompositeShaderName = "Hidden/VividRP/SkyAtmosphereComposite";
        private const int CompositePassIndex = 0;
        private const int SkyOnlyPassIndex = 1;
        private const int CubemapBakePassIndex = 2;

        private static readonly ProfilingSampler s_TransmittanceSampler = new("SkyAtmosphere.TransmittanceLUT");
        private static readonly ProfilingSampler s_MultiScatteringSampler = new("SkyAtmosphere.MultiScatteredLuminanceLUT");
        private static readonly ProfilingSampler s_DistantSkyLightSampler = new("SkyAtmosphere.DistantSkyLightLUT");
        private static readonly ProfilingSampler s_SkyViewSampler = new("SkyAtmosphere.SkyViewLUT");
        private static readonly ProfilingSampler s_AerialPerspectiveSampler = new("SkyAtmosphere.CameraAerialPerspectiveVolume");
        private static readonly ProfilingSampler s_CubemapBakeSampler = new("SkyAtmosphere.BakeSkyLightCubemap");

        private static readonly int VividSkyAtmosphereCBId = Shader.PropertyToID("VividSkyAtmosphereCB");
        private static readonly int TransmittanceLutTextureId = Shader.PropertyToID("_TransmittanceLutTexture");
        private static readonly int MultiScatteredLutTextureId = Shader.PropertyToID("_MultiScatteredLuminanceLutTexture");
        private static readonly int SkyViewLutTextureId = Shader.PropertyToID("_SkyViewLutTexture");
        private static readonly int AerialVolumeTextureId = Shader.PropertyToID("_CameraAerialPerspectiveVolumeTexture");
        private static readonly int CameraDepthTextureId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int UniformSphereSamplesBufferId = Shader.PropertyToID("_UniformSphereSamplesBuffer");
        private static readonly int HighQualityMultiScatId = Shader.PropertyToID("_SkyAtmosHighQualityMultiScattering");

        private static readonly int TransmittanceLutUavId = Shader.PropertyToID("_TransmittanceLutUAV");
        private static readonly int MultiScatteredLutUavId = Shader.PropertyToID("_MultiScatteredLuminanceLutUAV");
        private static readonly int DistantSkyLightLutUavId = Shader.PropertyToID("_DistantSkyLightLutUAV");
        private static readonly int SkyViewLutUavId = Shader.PropertyToID("_SkyViewLutUAV");
        private static readonly int AerialVolumeUavId = Shader.PropertyToID("_CameraAerialPerspectiveVolumeUAV");
        private static readonly int GlobalDistantSkyLightLutBufferId = Shader.PropertyToID("_VividDistantSkyLightLutBuffer");

        private ComputeShader m_LutCompute;
        private int m_TransmittanceKernel = -1;
        private int m_MultiScatteringKernel = -1;
        private int m_DistantSkyLightKernel = -1;
        private int m_SkyViewKernel = -1;
        private int m_AerialPerspectiveKernel = -1;

        private Material m_CompositeMaterial;
        private readonly MaterialPropertyBlock m_CompositeMpb = new();
        private readonly MaterialPropertyBlock m_CubemapBakeMpb = new();

        private RenderTexture m_TransmittanceTex;
        private RTHandle m_TransmittanceHandle;
        private RenderTexture m_MultiScatTex;
        private RTHandle m_MultiScatHandle;
        private RenderTexture m_SkyViewTex;
        private RTHandle m_SkyViewHandle;
        private RenderTexture m_AerialVolumeTex;
        private RTHandle m_AerialVolumeHandle;

        private GraphicsBuffer m_DistantSkyLightBuffer;
        private GraphicsBuffer m_UniformSphereSamplesBuffer;
        private GraphicsBuffer m_ActivePreExposureBuffer;

        private RenderTexture m_BakedSkyLightCubemap;
        private int m_BakedCubemapResolution;
        private int m_BakedCubemapHash;

        private uint m_CachedStaticLutVersion;
        private bool m_HasCachedStaticLuts;

        internal RTHandle TransmittanceLutHandle => m_TransmittanceHandle;
        internal RTHandle MultiScatteredLutHandle => m_MultiScatHandle;
        internal RTHandle SkyViewLutHandle => m_SkyViewHandle;
        internal RTHandle CameraAerialPerspectiveVolumeHandle => m_AerialVolumeHandle;
        internal GraphicsBuffer DistantSkyLightLutBuffer => m_DistantSkyLightBuffer;
        internal RenderTexture BakedSkyLightCubemap => m_BakedSkyLightCubemap;

        internal bool IsReady =>
            m_LutCompute != null
            && m_TransmittanceKernel >= 0
            && m_MultiScatteringKernel >= 0
            && m_DistantSkyLightKernel >= 0
            && m_SkyViewKernel >= 0
            && m_AerialPerspectiveKernel >= 0
            && m_CompositeMaterial != null;

        internal void Build(VividRPCoreResources resources)
        {
            m_LutCompute = resources?.SkyAtmosphereLUTsCompute;
            if (m_LutCompute != null)
            {
                m_TransmittanceKernel = FindKernel(m_LutCompute, "RenderTransmittanceLutCS");
                m_MultiScatteringKernel = FindKernel(m_LutCompute, "RenderMultiScatteredLuminanceLutCS");
                m_DistantSkyLightKernel = FindKernel(m_LutCompute, "RenderDistantSkyLightLutCS");
                m_SkyViewKernel = FindKernel(m_LutCompute, "RenderSkyViewLutCS");
                m_AerialPerspectiveKernel = FindKernel(m_LutCompute, "RenderCameraAerialPerspectiveVolumeCS");
            }

            var compositeShader = resources?.SkyAtmosphereCompositeShader ?? Shader.Find(CompositeShaderName);
            if (compositeShader != null)
            {
                if (m_CompositeMaterial != null)
                    CoreUtils.Destroy(m_CompositeMaterial);
                m_CompositeMaterial = CoreUtils.CreateEngineMaterial(compositeShader);
            }

            EnsureUniformSphereSamplesBuffer();
        }

        /// <summary>
        /// Resolves active <see cref="VividSkyAtmosphere"/>, applies physical directional sun transmittance
        /// when enabled, builds <see cref="VividSkyAtmosphereConstantBuffer"/>, and dispatches the 5 LUTs.
        /// Zero managed heap allocations after resource warmup.
        /// </summary>
        internal bool UpdateFrame(ContextContainer frameData, CommandBuffer cmd, bool forceStaticLutRebuild = false)
        {
            if (frameData == null)
                return false;

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var camera = cameraData.camera;
            var atmosphere = VividEnvironmentSceneRegistry.ResolveSkyAtmosphere(camera);
            var skyLight = VividEnvironmentSceneRegistry.ResolveSkyLight(camera);

            var atmosData = frameData.GetOrCreate<VividSkyAtmosphereFrameData>();
            atmosData.Reset();
            m_ActivePreExposureBuffer = null;

            if (atmosphere == null || !IsReady || cmd == null)
                return false;

            EnsureLutResources();
            if (m_TransmittanceTex == null || m_MultiScatTex == null || m_SkyViewTex == null || m_AerialVolumeTex == null
                || m_DistantSkyLightBuffer == null || m_UniformSphereSamplesBuffer == null)
            {
                return false;
            }

            var setup = atmosphere.BuildSetup();
            var lightData = frameData.Contains<VividLightData>() ? frameData.Get<VividLightData>() : null;
            var exposureData = frameData.Contains<VividExposureData>() ? frameData.Get<VividExposureData>() : null;
            m_ActivePreExposureBuffer = VividAutoExposureSystem.ResolvePreExposureBuffer(exposureData);

            ResolveAndCoupleAtmosphereLights(atmosphere, setup, lightData, atmosData);

            var viewportWidth = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualWidth, cameraData.pixelWidth, Screen.width);
            var viewportHeight = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualHeight, cameraData.pixelHeight, Screen.height);
            var cameraPosWS = camera != null ? camera.transform.position : Vector3.zero;
            var cameraForwardWS = camera != null ? camera.transform.forward : Vector3.forward;

            setup.ComputeViewData(
                cameraPosWS,
                cameraForwardWS,
                out var skyCamOffsetMeters,
                out var planetCenterRelCamAndViewHeight,
                out var skyViewLutReferential);

            var cb = BuildConstantBuffer(
                atmosphere,
                skyLight,
                setup,
                atmosData,
                viewportWidth,
                viewportHeight,
                skyCamOffsetMeters,
                planetCenterRelCamAndViewHeight,
                skyViewLutReferential,
                cameraData.GetPixelCoordToViewDirWSMatrix());

            atmosData.isActive = true;
            atmosData.component = atmosphere;
            atmosData.skyLight = skyLight;
            atmosData.setup = setup;
            atmosData.constantBuffer = cb;
            atmosData.transmittanceLut = m_TransmittanceHandle;
            atmosData.multiScatteredLuminanceLut = m_MultiScatHandle;
            atmosData.skyViewLut = m_SkyViewHandle;
            atmosData.cameraAerialPerspectiveVolume = m_AerialVolumeHandle;
            atmosData.distantSkyLightLutBuffer = m_DistantSkyLightBuffer;
            atmosData.updatedFrameCount = Time.frameCount;

            DispatchLuts(cmd, cb, setup.transmittanceAndMultiScatteringVersion, forceStaticLutRebuild);
            atmosData.lutsReady = true;

            cmd.SetGlobalBuffer(GlobalDistantSkyLightLutBufferId, m_DistantSkyLightBuffer);
            return true;
        }

        /// <summary>
        /// Renders the un-exposed, sun-disk-free <see cref="VividSkyLight"/> capture cubemap from <c>SkyViewLUT</c>.
        /// </summary>
        internal bool BakeSkyLightCubemap(
            CommandBuffer cmd,
            VividSkyAtmosphereFrameData atmosData,
            int requestedResolution,
            int skyContentHash,
            bool forceRebuild,
            out bool didRebake)
        {
            didRebake = false;
            if (cmd == null || atmosData == null || !atmosData.isActive || !atmosData.lutsReady || m_CompositeMaterial == null)
                return false;

            if (!SkyShaderCompilationUtility.EnsureMaterialPassReady(m_CompositeMaterial, CubemapBakePassIndex))
                return false;

            var resolution = Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.Max(32, requestedResolution)), 32, 512);
            var recreated = EnsureBakedCubemap(resolution);
            if (m_BakedSkyLightCubemap == null || !m_BakedSkyLightCubemap.IsCreated())
                return false;

            if (!recreated && !forceRebuild && m_BakedCubemapHash == skyContentHash)
                return true;

            var preExposureBuffer = ResolveActivePreExposureBuffer();
            using (new ProfilingScope(cmd, s_CubemapBakeSampler))
            {
                ConstantBuffer.PushGlobal(cmd, atmosData.constantBuffer, VividSkyAtmosphereCBId);
                m_CubemapBakeMpb.Clear();
                if (preExposureBuffer != null)
                    m_CubemapBakeMpb.SetBuffer(VividAutoExposureSystem.PreExposureBufferId, preExposureBuffer);
                m_CubemapBakeMpb.SetTexture(TransmittanceLutTextureId, m_TransmittanceTex);
                m_CubemapBakeMpb.SetTexture(MultiScatteredLutTextureId, m_MultiScatTex);
                m_CubemapBakeMpb.SetTexture(SkyViewLutTextureId, m_SkyViewTex);
                m_CubemapBakeMpb.SetTexture(AerialVolumeTextureId, m_AerialVolumeTex);

                SkyCubemapBakingUtility.RenderSkyToCubemap(
                    cmd,
                    m_BakedSkyLightCubemap,
                    m_CompositeMaterial,
                    m_CubemapBakeMpb,
                    CubemapBakePassIndex);
                SkyCubemapBakingUtility.GenerateCubemapMipmaps(cmd, m_BakedSkyLightCubemap);
            }

            m_BakedCubemapHash = skyContentHash;
            didRebake = true;
            return true;
        }

        internal void RecordComposite(
            CommandBuffer cmd,
            VividSkyAtmosphereFrameData atmosData,
            Texture depthTexture,
            bool skyOnly = false)
        {
            if (cmd == null || atmosData == null || !atmosData.isActive || !atmosData.lutsReady || m_CompositeMaterial == null)
                return;

            ConstantBuffer.PushGlobal(cmd, atmosData.constantBuffer, VividSkyAtmosphereCBId);

            var preExposureBuffer = ResolveActivePreExposureBuffer();
            m_CompositeMpb.Clear();
            if (preExposureBuffer != null)
                m_CompositeMpb.SetBuffer(VividAutoExposureSystem.PreExposureBufferId, preExposureBuffer);
            SetDepthTexture(m_CompositeMpb, depthTexture ?? Texture2D.whiteTexture);
            m_CompositeMpb.SetTexture(TransmittanceLutTextureId, m_TransmittanceTex);
            m_CompositeMpb.SetTexture(MultiScatteredLutTextureId, m_MultiScatTex);
            m_CompositeMpb.SetTexture(SkyViewLutTextureId, m_SkyViewTex);
            m_CompositeMpb.SetTexture(AerialVolumeTextureId, m_AerialVolumeTex);

            CoreUtils.DrawFullScreen(
                cmd,
                m_CompositeMaterial,
                m_CompositeMpb,
                skyOnly ? SkyOnlyPassIndex : CompositePassIndex);

            if (!skyOnly)
                atmosData.hasRenderedCompositeThisFrame = true;
        }

        internal void RecordComposite(
            RasterCommandBuffer cmd,
            VividSkyAtmosphereFrameData atmosData,
            Texture depthTexture,
            MaterialPropertyBlock tempMpb,
            bool skyOnly = false)
        {
            if (cmd == null || atmosData == null || !atmosData.isActive || !atmosData.lutsReady || m_CompositeMaterial == null)
                return;

            // VividSkyAtmosphereCB is already pushed globally in UpdateFrame -> DispatchLuts outside any RenderPass.
            var preExposureBuffer = ResolveActivePreExposureBuffer();
            var mpb = tempMpb ?? m_CompositeMpb;
            mpb.Clear();
            if (preExposureBuffer != null)
                mpb.SetBuffer(VividAutoExposureSystem.PreExposureBufferId, preExposureBuffer);
            SetDepthTexture(mpb, depthTexture ?? Texture2D.whiteTexture);
            mpb.SetTexture(TransmittanceLutTextureId, m_TransmittanceTex);
            mpb.SetTexture(MultiScatteredLutTextureId, m_MultiScatTex);
            mpb.SetTexture(SkyViewLutTextureId, m_SkyViewTex);
            mpb.SetTexture(AerialVolumeTextureId, m_AerialVolumeTex);

            CoreUtils.DrawFullScreen(
                cmd,
                m_CompositeMaterial,
                mpb,
                skyOnly ? SkyOnlyPassIndex : CompositePassIndex);

            if (!skyOnly)
                atmosData.hasRenderedCompositeThisFrame = true;
        }

        internal static int ComputeAtmosphereBakeHash(VividSkyAtmosphereFrameData atmosData, VividSkyLight skyLight)
        {
            if (atmosData == null || !atmosData.isActive)
                return 0;

            unchecked
            {
                int hash = 17;
                hash = hash * 31 + (int)atmosData.setup.transmittanceAndMultiScatteringVersion;
                hash = hash * 31 + atmosData.light0DirectionWS.GetHashCode();
                hash = hash * 31 + atmosData.light0OuterSpaceIlluminance.GetHashCode();
                hash = hash * 31 + atmosData.light1DirectionWS.GetHashCode();
                hash = hash * 31 + atmosData.light1OuterSpaceIlluminance.GetHashCode();
                hash = hash * 31 + atmosData.constantBuffer._SkyAtmosSkyLuminanceFactor.GetHashCode();
                hash = hash * 31 + atmosData.constantBuffer._SkyAtmosSkyAndAPLuminanceFactor.GetHashCode();
                hash = hash * 31 + atmosData.constantBuffer._SkyAtmosLowerHemisphere.GetHashCode();
                if (skyLight != null)
                {
                    hash = hash * 31 + skyLight.GetClampedCubemapResolution();
                    hash = hash * 31 + skyLight.RecaptureVersion;
                }
                return hash;
            }
        }

        public void Dispose()
        {
            ReleaseLut(ref m_TransmittanceTex, ref m_TransmittanceHandle);
            ReleaseLut(ref m_MultiScatTex, ref m_MultiScatHandle);
            ReleaseLut(ref m_SkyViewTex, ref m_SkyViewHandle);
            ReleaseLut(ref m_AerialVolumeTex, ref m_AerialVolumeHandle);

            if (m_BakedSkyLightCubemap != null)
            {
                m_BakedSkyLightCubemap.Release();
                CoreUtils.Destroy(m_BakedSkyLightCubemap);
                m_BakedSkyLightCubemap = null;
            }

            m_DistantSkyLightBuffer?.Release();
            m_DistantSkyLightBuffer = null;

            m_UniformSphereSamplesBuffer?.Release();
            m_UniformSphereSamplesBuffer = null;
            m_ActivePreExposureBuffer = null;

            if (m_CompositeMaterial != null)
            {
                CoreUtils.Destroy(m_CompositeMaterial);
                m_CompositeMaterial = null;
            }

            m_LutCompute = null;
            m_HasCachedStaticLuts = false;
            m_CachedStaticLutVersion = 0;
            m_BakedCubemapResolution = 0;
            m_BakedCubemapHash = 0;
        }

        private void DispatchLuts(
            CommandBuffer cmd,
            in VividSkyAtmosphereConstantBuffer cb,
            uint staticVersion,
            bool forceStaticRebuild)
        {
            ConstantBuffer.PushGlobal(cmd, cb, VividSkyAtmosphereCBId);
            cmd.SetComputeFloatParam(m_LutCompute, HighQualityMultiScatId, 0.0f);

            var rebuildStatic = forceStaticRebuild || !m_HasCachedStaticLuts || m_CachedStaticLutVersion != staticVersion;
            if (rebuildStatic)
            {
                using (new ProfilingScope(cmd, s_TransmittanceSampler))
                {
                    cmd.SetComputeTextureParam(m_LutCompute, m_TransmittanceKernel, TransmittanceLutUavId, m_TransmittanceTex);
                    cmd.DispatchCompute(
                        m_LutCompute,
                        m_TransmittanceKernel,
                        CoreUtils.DivRoundUp(TransmittanceLutWidth, 8),
                        CoreUtils.DivRoundUp(TransmittanceLutHeight, 8),
                        1);
                }

                using (new ProfilingScope(cmd, s_MultiScatteringSampler))
                {
                    cmd.SetComputeTextureParam(m_LutCompute, m_MultiScatteringKernel, TransmittanceLutTextureId, m_TransmittanceTex);
                    cmd.SetComputeBufferParam(m_LutCompute, m_MultiScatteringKernel, UniformSphereSamplesBufferId, m_UniformSphereSamplesBuffer);
                    cmd.SetComputeTextureParam(m_LutCompute, m_MultiScatteringKernel, MultiScatteredLutUavId, m_MultiScatTex);
                    cmd.DispatchCompute(
                        m_LutCompute,
                        m_MultiScatteringKernel,
                        CoreUtils.DivRoundUp(MultiScatteringLutWidth, 8),
                        CoreUtils.DivRoundUp(MultiScatteringLutHeight, 8),
                        1);
                }

                m_CachedStaticLutVersion = staticVersion;
                m_HasCachedStaticLuts = true;
            }

            using (new ProfilingScope(cmd, s_DistantSkyLightSampler))
            {
                cmd.SetComputeTextureParam(m_LutCompute, m_DistantSkyLightKernel, TransmittanceLutTextureId, m_TransmittanceTex);
                cmd.SetComputeTextureParam(m_LutCompute, m_DistantSkyLightKernel, MultiScatteredLutTextureId, m_MultiScatTex);
                cmd.SetComputeBufferParam(m_LutCompute, m_DistantSkyLightKernel, UniformSphereSamplesBufferId, m_UniformSphereSamplesBuffer);
                cmd.SetComputeBufferParam(m_LutCompute, m_DistantSkyLightKernel, DistantSkyLightLutUavId, m_DistantSkyLightBuffer);
                cmd.DispatchCompute(m_LutCompute, m_DistantSkyLightKernel, 1, 1, 1);
            }

            var preExposureBuffer = ResolveActivePreExposureBuffer();

            using (new ProfilingScope(cmd, s_SkyViewSampler))
            {
                if (preExposureBuffer != null)
                    cmd.SetComputeBufferParam(m_LutCompute, m_SkyViewKernel, VividAutoExposureSystem.PreExposureBufferId, preExposureBuffer);
                cmd.SetComputeTextureParam(m_LutCompute, m_SkyViewKernel, TransmittanceLutTextureId, m_TransmittanceTex);
                cmd.SetComputeTextureParam(m_LutCompute, m_SkyViewKernel, MultiScatteredLutTextureId, m_MultiScatTex);
                cmd.SetComputeTextureParam(m_LutCompute, m_SkyViewKernel, SkyViewLutUavId, m_SkyViewTex);
                cmd.DispatchCompute(
                    m_LutCompute,
                    m_SkyViewKernel,
                    CoreUtils.DivRoundUp(SkyViewLutWidth, 8),
                    CoreUtils.DivRoundUp(SkyViewLutHeight, 8),
                    1);
            }

            using (new ProfilingScope(cmd, s_AerialPerspectiveSampler))
            {
                if (preExposureBuffer != null)
                    cmd.SetComputeBufferParam(m_LutCompute, m_AerialPerspectiveKernel, VividAutoExposureSystem.PreExposureBufferId, preExposureBuffer);
                cmd.SetComputeTextureParam(m_LutCompute, m_AerialPerspectiveKernel, TransmittanceLutTextureId, m_TransmittanceTex);
                cmd.SetComputeTextureParam(m_LutCompute, m_AerialPerspectiveKernel, MultiScatteredLutTextureId, m_MultiScatTex);
                cmd.SetComputeTextureParam(m_LutCompute, m_AerialPerspectiveKernel, AerialVolumeUavId, m_AerialVolumeTex);
                cmd.DispatchCompute(
                    m_LutCompute,
                    m_AerialPerspectiveKernel,
                    CoreUtils.DivRoundUp(AerialPerspectiveVolumeWidth, 4),
                    CoreUtils.DivRoundUp(AerialPerspectiveVolumeHeight, 4),
                    CoreUtils.DivRoundUp(AerialPerspectiveVolumeDepth, 4));
            }
        }

        private static void ResolveAndCoupleAtmosphereLights(
            VividSkyAtmosphere atmosphere,
            in VividAtmosphereSetup setup,
            VividLightData lightData,
            VividSkyAtmosphereFrameData atmosData)
        {
            var foundPrimary = false;
            var primaryIdx = -1;

            if (lightData != null && lightData.hasDirectionalLights && lightData.directionalLights != null)
            {
                primaryIdx = lightData.hasMainDirectionalLight ? lightData.mainDirectionalLightIndex : 0;
                if (primaryIdx >= 0 && primaryIdx < lightData.directionalLightCount)
                {
                    ref var dirLight = ref lightData.directionalLights[primaryIdx];
                    var dirWS = dirLight.directionWS.sqrMagnitude > 1e-8f ? dirLight.directionWS.normalized : Vector3.up;
                    var outerSpace = new Vector3(
                        Mathf.Max(0.0f, dirLight.color.x),
                        Mathf.Max(0.0f, dirLight.color.y),
                        Mathf.Max(0.0f, dirLight.color.z));
                    var transmittance = setup.GetTransmittanceAtGroundLevel(dirWS);
                    var onGround = new Vector3(
                        outerSpace.x * transmittance.r,
                        outerSpace.y * transmittance.g,
                        outerSpace.z * transmittance.b);

                    if (atmosphere.applyTransmittanceToDirectionalLight)
                        dirLight.color = onGround;

                    atmosData.light0DirectionWS = dirWS;
                    atmosData.light0OuterSpaceIlluminance = outerSpace;
                    atmosData.light0GroundPostTransmittance = onGround;
                    atmosData.light0Enabled = true;
                    foundPrimary = true;
                }

                // Optional secondary atmospheric light (e.g. moon).
                for (int i = 0; i < lightData.directionalLightCount; i++)
                {
                    if (i == primaryIdx)
                        continue;

                    ref var secLight = ref lightData.directionalLights[i];
                    var secDirWS = secLight.directionWS.sqrMagnitude > 1e-8f ? secLight.directionWS.normalized : Vector3.up;
                    var secOuter = new Vector3(
                        Mathf.Max(0.0f, secLight.color.x),
                        Mathf.Max(0.0f, secLight.color.y),
                        Mathf.Max(0.0f, secLight.color.z));
                    var secTrans = setup.GetTransmittanceAtGroundLevel(secDirWS);
                    var secGround = new Vector3(
                        secOuter.x * secTrans.r,
                        secOuter.y * secTrans.g,
                        secOuter.z * secTrans.b);

                    if (atmosphere.applyTransmittanceToDirectionalLight)
                        secLight.color = secGround;

                    atmosData.light1DirectionWS = secDirWS;
                    atmosData.light1OuterSpaceIlluminance = secOuter;
                    atmosData.light1GroundPostTransmittance = secGround;
                    atmosData.light1Enabled = true;
                    break;
                }
            }

            if (!foundPrimary && RenderSettings.sun != null && RenderSettings.sun.isActiveAndEnabled)
            {
                var sun = RenderSettings.sun;
                var dirWS = (-sun.transform.forward).normalized;
                var lin = sun.color.linear * Mathf.Max(0.0f, sun.intensity);
                var outer = new Vector3(lin.r, lin.g, lin.b);
                var trans = setup.GetTransmittanceAtGroundLevel(dirWS);
                atmosData.light0DirectionWS = dirWS;
                atmosData.light0OuterSpaceIlluminance = outer;
                atmosData.light0GroundPostTransmittance = new Vector3(outer.x * trans.r, outer.y * trans.g, outer.z * trans.b);
                atmosData.light0Enabled = true;
            }
        }

        private static VividSkyAtmosphereConstantBuffer BuildConstantBuffer(
            VividSkyAtmosphere atmosphere,
            VividSkyLight skyLight,
            in VividAtmosphereSetup setup,
            VividSkyAtmosphereFrameData atmosData,
            int viewportWidth,
            int viewportHeight,
            Vector3 skyCamOffsetMeters,
            Vector4 planetCenterRelCamAndViewHeight,
            Matrix4x4 skyViewLutReferential,
            Matrix4x4 pixelCoordToViewDirWS)
        {
            var sampleScale = Mathf.Clamp(atmosphere.traceSampleCountScale, 0.25f, 8.0f);
            var fastSkyMin = Mathf.Max(1.0f, DefaultFastSkySampleCountMin * sampleScale);
            var fastSkyMax = Mathf.Clamp(DefaultFastSkySampleCountMax * sampleScale, fastSkyMin + 1.0f, 128.0f);
            var rayMarchMin = Mathf.Max(1.0f, DefaultRayMarchSampleCountMin * sampleScale);
            var rayMarchMax = Mathf.Clamp(DefaultRayMarchSampleCountMax * sampleScale, rayMarchMin + 1.0f, 128.0f);
            var apSliceLengthKm = AerialPerspectiveVolumeDepthKm / AerialPerspectiveVolumeDepth;

            var sunHalfApexRad = 0.5f * DefaultSunAngularDiameterDeg * Mathf.Max(0.01f, atmosphere.sunDiskAngularDiameterScale) * Mathf.Deg2Rad;
            var sunCosHalfApex = Mathf.Cos(sunHalfApexRad);
            var sunSolidAngle = Mathf.Max(2.0f * Mathf.PI * (1.0f - sunCosHalfApex), 1e-6f);
            var light0DiscLum = atmosData.light0Enabled ? atmosData.light0OuterSpaceIlluminance / sunSolidAngle : Vector3.zero;
            var light1DiscLum = atmosData.light1Enabled ? atmosData.light1OuterSpaceIlluminance / sunSolidAngle : Vector3.zero;

            var skyLum = atmosphere.skyLuminanceFactor.linear;
            var skyApLum = atmosphere.skyAndAerialPerspectiveLuminanceFactor.linear;

            var lowerHemiEnabled = skyLight != null ? skyLight.lowerHemisphereIsSolidColor : true;
            var lowerHemiColor = skyLight != null ? skyLight.lowerHemisphereColor.linear : Color.black;

            var w = Mathf.Max(1, viewportWidth);
            var h = Mathf.Max(1, viewportHeight);

            return new VividSkyAtmosphereConstantBuffer
            {
                _SkyAtmosRadiusAndMultiScat = new Vector4(setup.bottomRadiusKm, setup.topRadiusKm, setup.multiScatteringFactor, setup.miePhaseG),
                _SkyAtmosGroundAlbedo = new Vector4(setup.groundAlbedo.x, setup.groundAlbedo.y, setup.groundAlbedo.z, setup.rayleighDensityExpScale),
                _SkyAtmosRayleighScattering = new Vector4(setup.rayleighScattering.x, setup.rayleighScattering.y, setup.rayleighScattering.z, setup.mieDensityExpScale),
                _SkyAtmosMieScattering = new Vector4(setup.mieScattering.x, setup.mieScattering.y, setup.mieScattering.z, setup.absorptionDensity0LayerWidth),
                _SkyAtmosMieAbsorption = new Vector4(setup.mieAbsorption.x, setup.mieAbsorption.y, setup.mieAbsorption.z, setup.absorptionDensity0LinearTerm),
                _SkyAtmosMieExtinction = new Vector4(setup.mieExtinction.x, setup.mieExtinction.y, setup.mieExtinction.z, setup.absorptionDensity0ConstantTerm),
                _SkyAtmosAbsorptionExtinction = new Vector4(setup.absorptionExtinction.x, setup.absorptionExtinction.y, setup.absorptionExtinction.z, setup.absorptionDensity1LinearTerm),
                _SkyAtmosAbsorptionExtra = new Vector4(
                    setup.absorptionDensity1ConstantTerm,
                    Mathf.Max(0.0f, atmosphere.aerialPerspectiveViewDistanceScale),
                    Mathf.Max(0.001f, atmosphere.aerialPerspectiveStartDepthKm),
                    Mathf.Clamp01(atmosphere.heightFogContribution)),
                _SkyAtmosSkyLuminanceFactor = new Vector4(skyLum.r, skyLum.g, skyLum.b, 1.0f),
                _SkyAtmosSkyAndAPLuminanceFactor = new Vector4(skyApLum.r, skyApLum.g, skyApLum.b, atmosphere.renderSunDisk ? 1.0f : 0.0f),
                _SkyAtmosTransmittanceLutSize = new Vector4(TransmittanceLutWidth, TransmittanceLutHeight, 1.0f / TransmittanceLutWidth, 1.0f / TransmittanceLutHeight),
                _SkyAtmosMultiScatLutSize = new Vector4(MultiScatteringLutWidth, MultiScatteringLutHeight, 1.0f / MultiScatteringLutWidth, 1.0f / MultiScatteringLutHeight),
                _SkyAtmosSkyViewLutSize = new Vector4(SkyViewLutWidth, SkyViewLutHeight, 1.0f / SkyViewLutWidth, 1.0f / SkyViewLutHeight),
                _SkyAtmosAerialVolumeSize = new Vector4(AerialPerspectiveVolumeWidth, AerialPerspectiveVolumeHeight, 1.0f / AerialPerspectiveVolumeWidth, 1.0f / AerialPerspectiveVolumeHeight),
                _SkyAtmosAerialVolumeDepthParams = new Vector4(AerialPerspectiveVolumeDepth, 1.0f / AerialPerspectiveVolumeDepth, apSliceLengthKm, 1.0f / apSliceLengthKm),
                _SkyAtmosSampleCounts0 = new Vector4(DefaultTransmittanceSampleCount, DefaultMultiScatteringSampleCount, fastSkyMin, fastSkyMax),
                _SkyAtmosSampleCounts1 = new Vector4(1.0f / DefaultFastSkyDistanceToMaxKm, rayMarchMin, rayMarchMax, 1.0f / DefaultRayMarchDistanceToMaxKm),
                _SkyAtmosSampleCounts2 = new Vector4(
                    Mathf.Max(1.0f, DefaultAerialPerspectiveSamplesPerSlice * sampleScale),
                    DefaultDistantSkyLightAltitudeKm,
                    UniformSphereSampleCount,
                    atmosData.light1Enabled ? 1.0f : 0.0f),
                _SkyAtmosCameraOffsetAndFlags = new Vector4(skyCamOffsetMeters.x, skyCamOffsetMeters.y, skyCamOffsetMeters.z, 0.0f),
                _SkyAtmosPlanetCenterRelCamAndViewHeight = planetCenterRelCamAndViewHeight,
                _SkyAtmosLight0DirAndCosHalfApex = new Vector4(atmosData.light0DirectionWS.x, atmosData.light0DirectionWS.y, atmosData.light0DirectionWS.z, sunCosHalfApex),
                _SkyAtmosLight0OuterSpaceIllum = new Vector4(atmosData.light0OuterSpaceIlluminance.x, atmosData.light0OuterSpaceIlluminance.y, atmosData.light0OuterSpaceIlluminance.z, atmosData.light0Enabled ? 1.0f : 0.0f),
                _SkyAtmosLight0DiscLuminance = new Vector4(light0DiscLum.x, light0DiscLum.y, light0DiscLum.z, 0.0f),
                _SkyAtmosLight1DirAndCosHalfApex = new Vector4(atmosData.light1DirectionWS.x, atmosData.light1DirectionWS.y, atmosData.light1DirectionWS.z, sunCosHalfApex),
                _SkyAtmosLight1OuterSpaceIllum = new Vector4(atmosData.light1OuterSpaceIlluminance.x, atmosData.light1OuterSpaceIlluminance.y, atmosData.light1OuterSpaceIlluminance.z, atmosData.light1Enabled ? 1.0f : 0.0f),
                _SkyAtmosLight1DiscLuminance = new Vector4(light1DiscLum.x, light1DiscLum.y, light1DiscLum.z, 0.0f),
                _SkyAtmosLowerHemisphere = new Vector4(lowerHemiColor.r, lowerHemiColor.g, lowerHemiColor.b, lowerHemiEnabled ? 1.0f : 0.0f),
                _SkyAtmosViewportSize = new Vector4(w, h, 1.0f / w, 1.0f / h),
                _SkyAtmosSkyViewLutReferential = skyViewLutReferential,
                _SkyAtmosPixelCoordToViewDirWS = pixelCoordToViewDirWS
            };
        }

        private void EnsureLutResources()
        {
            if (Ensure2DLut(ref m_TransmittanceTex, ref m_TransmittanceHandle, TransmittanceLutWidth, TransmittanceLutHeight, "VividSkyAtmosTransmittanceLUT"))
                m_HasCachedStaticLuts = false;
            if (Ensure2DLut(ref m_MultiScatTex, ref m_MultiScatHandle, MultiScatteringLutWidth, MultiScatteringLutHeight, "VividSkyAtmosMultiScatLUT"))
                m_HasCachedStaticLuts = false;
            Ensure2DLut(ref m_SkyViewTex, ref m_SkyViewHandle, SkyViewLutWidth, SkyViewLutHeight, "VividSkyAtmosSkyViewLUT");
            Ensure3DLut(ref m_AerialVolumeTex, ref m_AerialVolumeHandle, AerialPerspectiveVolumeWidth, AerialPerspectiveVolumeHeight, AerialPerspectiveVolumeDepth, "VividSkyAtmosAerialPerspectiveVolume");

            if (m_DistantSkyLightBuffer == null || !m_DistantSkyLightBuffer.IsValid())
            {
                m_DistantSkyLightBuffer?.Release();
                m_DistantSkyLightBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float) * 4)
                {
                    name = "VividSkyAtmosDistantSkyLightLUT"
                };
                m_DistantSkyLightBuffer.SetData(new[] { Vector4.zero });
            }

            EnsureUniformSphereSamplesBuffer();
        }

        private void EnsureUniformSphereSamplesBuffer()
        {
            if (m_UniformSphereSamplesBuffer != null && m_UniformSphereSamplesBuffer.IsValid())
                return;

            m_UniformSphereSamplesBuffer?.Release();
            m_UniformSphereSamplesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, UniformSphereSampleCount, sizeof(float) * 4)
            {
                name = "VividSkyAtmosUniformSphereSamples"
            };

            // 8x8 stratified uniform sphere sampling matching UE SkyAtmosphereRendering.cpp FUniformSphereSamplesBuffer.
            const int sqrtCount = 8;
            var samples = new Vector4[UniformSphereSampleCount];
            var idx = 0;
            for (int y = 0; y < sqrtCount; y++)
            {
                for (int x = 0; x < sqrtCount; x++)
                {
                    var u = (x + 0.5f) / sqrtCount;
                    var v = (y + 0.5f) / sqrtCount;
                    var cosTheta = 1.0f - 2.0f * u;
                    var sinTheta = Mathf.Sqrt(Mathf.Max(0.0f, 1.0f - cosTheta * cosTheta));
                    var phi = 2.0f * Mathf.PI * v;
                    samples[idx++] = new Vector4(
                        sinTheta * Mathf.Cos(phi),
                        sinTheta * Mathf.Sin(phi),
                        cosTheta,
                        0.0f);
                }
            }

            m_UniformSphereSamplesBuffer.SetData(samples);
        }

        private bool EnsureBakedCubemap(int resolution)
        {
            if (m_BakedSkyLightCubemap != null
                && m_BakedSkyLightCubemap.IsCreated()
                && m_BakedCubemapResolution == resolution)
            {
                return false;
            }

            if (m_BakedSkyLightCubemap != null)
            {
                m_BakedSkyLightCubemap.Release();
                CoreUtils.Destroy(m_BakedSkyLightCubemap);
                m_BakedSkyLightCubemap = null;
            }

            m_BakedSkyLightCubemap = new RenderTexture(resolution, resolution, 0)
            {
                name = "VividSkyLightCapturedCubemap",
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Cube,
                graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat,
                useMipMap = true,
                autoGenerateMips = false,
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            m_BakedSkyLightCubemap.Create();
            m_BakedCubemapResolution = resolution;
            m_BakedCubemapHash = 0;
            return true;
        }

        private static bool Ensure2DLut(ref RenderTexture tex, ref RTHandle handle, int width, int height, string name)
        {
            if (tex != null && handle != null && tex.IsCreated() && tex.width == width && tex.height == height)
                return false;

            ReleaseLut(ref tex, ref handle);
            tex = new RenderTexture(width, height, 0)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex2D,
                volumeDepth = 1,
                graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            tex.Create();
            handle = RTHandles.Alloc(tex);
            return true;
        }

        private static bool Ensure3DLut(ref RenderTexture tex, ref RTHandle handle, int width, int height, int depth, string name)
        {
            if (tex != null && handle != null && tex.IsCreated() && tex.width == width && tex.height == height && tex.volumeDepth == depth)
                return false;

            ReleaseLut(ref tex, ref handle);
            tex = new RenderTexture(width, height, 0)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex3D,
                volumeDepth = depth,
                graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            tex.Create();
            handle = RTHandles.Alloc(tex);
            return true;
        }

        private static void ReleaseLut(ref RenderTexture tex, ref RTHandle handle)
        {
            if (handle != null)
            {
                handle.Release();
                handle = null;
            }

            if (tex != null)
            {
                tex.Release();
                CoreUtils.Destroy(tex);
                tex = null;
            }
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

        private GraphicsBuffer ResolveActivePreExposureBuffer()
        {
            return m_ActivePreExposureBuffer != null && m_ActivePreExposureBuffer.IsValid()
                ? m_ActivePreExposureBuffer
                : VividAutoExposureSystem.GetOrCreateDefaultExposureBuffer();
        }

        private static int FindKernel(ComputeShader shader, string name)
        {
            return shader != null && shader.HasKernel(name) ? shader.FindKernel(name) : -1;
        }
    }
}
