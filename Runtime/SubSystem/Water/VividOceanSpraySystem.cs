using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Runtime
{
    /// <summary>
    /// Phase 5: Pure GPU Zero-GC Ocean Spray &amp; Breaking Surf Particle Subsystem.
    ///   - Fixed 16,384-particle GPU ring pool with atomic cursor allocation (0 B CPU alloc, 0 readback).
    ///   - Three physical emission sources in <c>OceanSpraySim.compute</c>:
    ///       (0) FFT Jacobian breaking wave crests (spindrift)
    ///       (1) Active <see cref="VividOceanBuoyancyBody"/> bow wave-slam &amp; hull cuts
    ///       (2) GlobalSDF coastal reef/sea-stack crashes + explicit <see cref="VividOceanSprayEmitter"/> nodes
    ///   - Aerodynamic drag coupled to <see cref="VividWindSceneRegistry"/> global wind + 3D gusts.
    ///   - Compacted alive index list rendered in 1 <c>DrawProceduralIndirect</c> call with premultiplied
    ///     volumetric mist shading, HG solar forward scatter, soft depth fade &amp; aerial perspective.
    /// </summary>
    public static class VividOceanSpraySystem
    {
        public const int MaxParticles = 16384;
        public const int MaxEmitters = 16;

        private const int ParticleStrideBytes = 64; // 4 x float4 (OceanSprayParticle)
        private const int EmitThreadGroups = 16;    // 16 * 64 = 1024 probe threads
        private const float MaxFrameDeltaSeconds = 0.05f;

        [StructLayout(LayoutKind.Sequential)]
        private struct VividOceanSprayEmitterGpuData
        {
            public Vector4 PosAndRadius;
            public Vector4 VelAndIntensity;
            public Vector4 ForwardAndKind;

            public const int Stride = 48; // 3 x float4
        }

        private static readonly ProfilingSampler s_SimSampler = new("Ocean.SpraySimulate");
        private static readonly ProfilingSampler s_RenderSampler = new("Ocean.SprayRender");

        // Compute shader property IDs
        private static readonly int ParticlesId = Shader.PropertyToID("_SprayParticles");
        private static readonly int AliveIndicesId = Shader.PropertyToID("_SprayAliveIndices");
        private static readonly int IndirectArgsId = Shader.PropertyToID("_SprayIndirectArgs");
        private static readonly int CursorBufferId = Shader.PropertyToID("_SprayCursorBuffer");
        private static readonly int EmittersId = Shader.PropertyToID("_SprayEmitters");
        private static readonly int OceanDispId = Shader.PropertyToID("_SprayOceanDisplacement");
        private static readonly int OceanDerivId = Shader.PropertyToID("_SprayOceanDerivatives");
        private static readonly int ShoreFieldMapId = Shader.PropertyToID("_SprayShoreFieldMap");
        private static readonly int ShoreFieldParamsId = Shader.PropertyToID("_SprayShoreFieldParams");

        private static readonly int CountsId = Shader.PropertyToID("_SprayCounts");
        private static readonly int SimParamsId = Shader.PropertyToID("_SpraySimParams");
        private static readonly int WindAndDragId = Shader.PropertyToID("_SprayWindAndDrag");
        private static readonly int OceanPatchSizesId = Shader.PropertyToID("_SprayOceanPatchSizes");
        private static readonly int OceanParamsId = Shader.PropertyToID("_SprayOceanParams");
        private static readonly int CameraAndRangeId = Shader.PropertyToID("_SprayCameraAndRange");
        private static readonly int RatesId = Shader.PropertyToID("_SprayRates");
        private static readonly int SizeAndLifeId = Shader.PropertyToID("_SpraySizeAndLife");

        // GlobalSDF property IDs (matching GlobalSdf.hlsl)
        private static readonly int GlobalSdfMipId = Shader.PropertyToID("_GlobalSdfMip");
        private static readonly int GlobalSdfUseMipTraceId = Shader.PropertyToID("_GlobalSdfUseMipTrace");
        private static readonly int GlobalSdfNearId = Shader.PropertyToID("_GlobalSdfNear");
        private static readonly int GlobalSdfMiddleId = Shader.PropertyToID("_GlobalSdfMiddle");
        private static readonly int GlobalSdfFarId = Shader.PropertyToID("_GlobalSdfFar");
        private static readonly int GlobalSdfPagesId = Shader.PropertyToID("_GlobalSdfPages");
        private static readonly int GlobalSdfLevelsId = Shader.PropertyToID("_GlobalSdfLevels");
        private static readonly int GlobalSdfScrollId = Shader.PropertyToID("_GlobalSdfScroll");

        // Render shader property IDs
        private static readonly int SceneDepthId = Shader.PropertyToID("_SpraySceneDepth");
        private static readonly int RenderViewportId = Shader.PropertyToID("_SprayRenderViewport");
        private static readonly int SunDirAndElevId = Shader.PropertyToID("_SpraySunDirAndElev");
        private static readonly int SunRadianceId = Shader.PropertyToID("_SpraySunRadiance");
        private static readonly int AmbientAndTintId = Shader.PropertyToID("_SprayAmbientAndTint");

        private static readonly VividOceanSprayEmitterGpuData[] s_EmitterScratch = new VividOceanSprayEmitterGpuData[MaxEmitters];
        private static readonly int[] s_CountsIntScratch = new int[4];
        private static readonly Vector4[] s_FallbackSdfLevels =
        {
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f)
        };
        private static readonly Vector4[] s_FallbackSdfScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private static readonly uint[] s_FallbackSdfPages = new uint[1];

        private struct PendingSprayJob
        {
            public Camera Camera;
            public bool NeedInit;
            public bool ShouldStep;
            public bool HasFft;
            public int EmitterCount;
            public int FrameSeed;
            public Vector4 SimParams;
            public Vector4 WindAndDrag;
            public Vector4 OceanPatchSizes;
            public Vector4 OceanParams;
            public Vector4 CameraAndRange;
            public Vector4 Rates;
            public Vector4 SizeAndLife;
            public Vector4 SunDirAndElev;
            public Vector4 SunRadiance;
            public Vector4 AmbientAndTint;
        }

        private sealed class SpraySimPassData
        {
            public ComputeShader Compute;
            public int InitKernel;
            public int ResetArgsKernel;
            public int EmitKernel;
            public int SimCompactKernel;
            public PendingSprayJob Job;
            public bool HasGlobalSdf;
            public int UseMipTrace;
            public Vector4[] SdfLevels;
            public Vector4[] SdfScroll;
            public BufferHandle Particles;
            public BufferHandle AliveIndices;
            public BufferHandle IndirectArgs;
            public BufferHandle Cursor;
            public BufferHandle Emitters;
            public TextureHandle OceanDisp;
            public TextureHandle OceanDeriv;
            public TextureHandle SdfNear;
            public TextureHandle SdfMid;
            public TextureHandle SdfFar;
            public TextureHandle SdfMip;
            public BufferHandle SdfPages;
            public TextureHandle ShoreFieldMap;
            public Vector4 ShoreFieldParams;
        }

        private sealed class SprayRenderPassData
        {
            public Material Material;
            public PendingSprayJob Job;
            public int Width;
            public int Height;
            public TextureHandle ColorTarget;
            public TextureHandle SceneDepth;
            public BufferHandle Particles;
            public BufferHandle AliveIndices;
            public BufferHandle IndirectArgs;
        }

        private static readonly BaseRenderFunc<SpraySimPassData, ComputeGraphContext> s_ExecuteSimPass = ExecuteSimPass;
        private static readonly BaseRenderFunc<SprayRenderPassData, UnsafeGraphContext> s_ExecuteRenderPass = ExecuteRenderPass;

        private static ComputeShader s_Compute;
        private static int s_InitKernel = -1;
        private static int s_ResetArgsKernel = -1;
        private static int s_EmitKernel = -1;
        private static int s_SimCompactKernel = -1;

        private static Material s_Material;
        private static MaterialPropertyBlock s_Mpb;

        private static GraphicsBuffer s_ParticleBuffer;
        private static GraphicsBuffer s_AliveIndexBuffer;
        private static GraphicsBuffer s_IndirectArgsBuffer;
        private static GraphicsBuffer s_CursorBuffer;
        private static GraphicsBuffer s_EmitterBuffer;
        private static GraphicsBuffer s_FallbackSdfPagesBuffer;
        private static Texture3D s_FallbackSdf3D;
        private static RTHandle s_FallbackSdf3DRTH;
        private static Texture2D s_FallbackShore2D;
        private static RTHandle s_FallbackShore2DRTH;

        private static bool s_BuffersInitialized;
        private static bool s_HasActiveSpray;
        private static bool s_HasPendingSimJob;
        private static bool s_LastUsedGlobalSdf;
        private static int s_LastSimulatedFrame = -1;
        private static int s_SimTickCounter;
        private static double s_LastEditorClock = -1.0;
        private static float s_SimTime;
        private static PendingSprayJob s_PendingJob;

        public static bool IsReady =>
            s_Compute != null && s_InitKernel >= 0 && s_ResetArgsKernel >= 0
            && s_EmitKernel >= 0 && s_SimCompactKernel >= 0 && s_Material != null;

        public static bool IsActive => s_HasActiveSpray && IsReady;
        public static bool LastUsedGlobalSdf => s_LastUsedGlobalSdf;
        public static int LastEmitterCount => s_PendingJob.EmitterCount;
        internal static bool HasPendingSimulateJob => s_HasPendingSimJob;
        internal static bool HasActiveRenderJob => s_HasActiveSpray && IsReady;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (IsReady)
                return;

            s_Compute = VividOceanResources.ResolveOceanSpraySimCompute();
            if (s_Compute != null)
            {
                s_InitKernel = s_Compute.HasKernel("InitOceanSprayCS") ? s_Compute.FindKernel("InitOceanSprayCS") : -1;
                s_ResetArgsKernel = s_Compute.HasKernel("ResetSprayIndirectArgsCS") ? s_Compute.FindKernel("ResetSprayIndirectArgsCS") : -1;
                s_EmitKernel = s_Compute.HasKernel("EmitOceanSprayCS") ? s_Compute.FindKernel("EmitOceanSprayCS") : -1;
                s_SimCompactKernel = s_Compute.HasKernel("SimulateAndCompactOceanSprayCS") ? s_Compute.FindKernel("SimulateAndCompactOceanSprayCS") : -1;
            }

            if (s_Material == null)
            {
                Shader shader = VividOceanResources.ResolveOceanSprayParticleShader();
                if (shader != null && shader.isSupported)
                    s_Material = CoreUtils.CreateEngineMaterial(shader);
            }

            s_Mpb ??= new MaterialPropertyBlock();
        }

        public static void Deinitialize()
        {
            ReleaseBuffer(ref s_ParticleBuffer);
            ReleaseBuffer(ref s_AliveIndexBuffer);
            ReleaseBuffer(ref s_IndirectArgsBuffer);
            ReleaseBuffer(ref s_CursorBuffer);
            ReleaseBuffer(ref s_EmitterBuffer);
            ReleaseBuffer(ref s_FallbackSdfPagesBuffer);

            if (s_FallbackSdf3DRTH != null)
            {
                s_FallbackSdf3DRTH.Release();
                s_FallbackSdf3DRTH = null;
            }
            if (s_FallbackSdf3D != null)
            {
                CoreUtils.Destroy(s_FallbackSdf3D);
                s_FallbackSdf3D = null;
            }
            if (s_FallbackShore2DRTH != null)
            {
                s_FallbackShore2DRTH.Release();
                s_FallbackShore2DRTH = null;
            }
            if (s_FallbackShore2D != null)
            {
                CoreUtils.Destroy(s_FallbackShore2D);
                s_FallbackShore2D = null;
            }
            if (s_Material != null)
            {
                CoreUtils.Destroy(s_Material);
                s_Material = null;
            }

            s_Mpb = null;
            s_Compute = null;
            s_InitKernel = -1;
            s_ResetArgsKernel = -1;
            s_EmitKernel = -1;
            s_SimCompactKernel = -1;
            s_BuffersInitialized = false;
            s_HasActiveSpray = false;
            s_HasPendingSimJob = false;
            s_LastUsedGlobalSdf = false;
            s_LastSimulatedFrame = -1;
            s_SimTickCounter = 0;
            s_LastEditorClock = -1.0;
            s_SimTime = 0.0f;
            s_PendingJob = default;
        }

        public static void RequestResetParticles()
        {
            s_BuffersInitialized = false;
        }

        /// <summary>
        /// Zero-GC pre-graph preparation: ensures GPU spray buffers, collects active bow &amp; reef emitters,
        /// advances simulation clock, resolves global wind &amp; sun radiance, and stages the RenderGraph job.
        /// </summary>
        public static void PrepareForRenderGraph(
            ContextContainer frameData,
            float? overrideDeltaTime = null)
        {
            s_HasPendingSimJob = false;
            s_HasActiveSpray = false;

            Camera camera = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera != null && camera.cameraType == CameraType.Preview)
                return;

            VividOceanSpectrumSettings settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null || !settings.enableOceanSpray || settings.sprayGlobalIntensity <= 1e-4f)
                return;

            if (!IsReady)
                Initialize();
            if (!IsReady)
                return;

            EnsureBuffers();

            // Advance monotonic clock once per frame (supports both Play Mode & Edit Mode lookdev)
            float dt;
            bool shouldStep;
            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 0.0f, MaxFrameDeltaSeconds);
                shouldStep = dt > 1e-6f;
            }
            else
            {
                dt = AdvanceClockOncePerFrame(out shouldStep);
            }

            if (shouldStep)
            {
                s_SimTime += dt;
                s_SimTickCounter++;
            }

            bool needInit = !s_BuffersInitialized;
            if (needInit)
                s_BuffersInitialized = true;

            // Collect bow & coastal reef spray emitters into preallocated scratch (0 B GC)
            int emitterCount = CollectEmitters(settings.seaLevelY);
            if (emitterCount > 0)
                s_EmitterBuffer.SetData(s_EmitterScratch, 0, 0, emitterCount);

            // Resolve coupled global wind direction & speed (0 B GC)
            ResolveWindState(settings, camera, out Vector2 windDir, out float windSpeed);

            // Resolve main sun direction & radiance (0 B GC)
            Vector3 sunDirWS = new Vector3(0.32f, 0.85f, 0.42f).normalized;
            Vector3 sunColor = new Vector3(3.2f, 3.0f, 2.7f);
            if (frameData != null && frameData.Contains<VividLightData>())
            {
                var lightData = frameData.Get<VividLightData>();
                if (lightData != null && lightData.hasMainDirectionalLight)
                {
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
                sunDirWS = (-RenderSettings.sun.transform.forward).normalized;
                Color c = RenderSettings.sun.color.linear * Mathf.Clamp(RenderSettings.sun.intensity, 0.0f, 6.0f);
                sunColor = new Vector3(c.r, c.g, c.b);
            }

            float sunElev = Mathf.Clamp01(sunDirWS.y * 2.5f + 0.08f);
            Vector3 camPos = camera != null ? camera.transform.position : Vector3.zero;
            Vector4 patchSizes = settings.cascadePatchSizes;
            patchSizes.x = Mathf.Max(patchSizes.x, 40.0f);
            patchSizes.y = Mathf.Max(patchSizes.y, 12.0f);
            patchSizes.z = Mathf.Max(patchSizes.z, 4.0f);
            patchSizes.w = Mathf.Max(patchSizes.w, 1.2f);

            s_PendingJob = new PendingSprayJob
            {
                Camera = camera,
                NeedInit = needInit,
                ShouldStep = shouldStep,
                HasFft = VividOceanSystem.IsActive,
                EmitterCount = emitterCount,
                FrameSeed = s_SimTickCounter + 1,
                SimParams = new Vector4(dt, s_SimTime, settings.seaLevelY, Mathf.Clamp(settings.sprayGravity, 1.0f, 18.0f)),
                WindAndDrag = new Vector4(windDir.x, windDir.y, windSpeed, Mathf.Clamp(settings.sprayWindDrag, 0.1f, 6.0f)),
                OceanPatchSizes = patchSizes,
                OceanParams = new Vector4(
                    settings.choppiness,
                    Mathf.Clamp(settings.cascadeCount, 3, 4),
                    settings.amplitudeScale,
                    Mathf.Clamp(settings.sprayCrestJacobianThreshold, -0.5f, 1.0f)),
                CameraAndRange = new Vector4(camPos.x, camPos.y, camPos.z, Mathf.Clamp(settings.sprayEmissionRange, 18.0f, 140.0f)),
                Rates = new Vector4(
                    Mathf.Max(settings.sprayCrestRate, 0.0f),
                    Mathf.Max(settings.sprayBowRate, 0.0f),
                    Mathf.Max(settings.sprayReefRate, 0.0f),
                    0.0f),
                SizeAndLife = new Vector4(
                    Mathf.Clamp(settings.sprayParticleSize, 0.2f, 3.0f),
                    Mathf.Clamp(settings.sprayLifetimeMin, 0.35f, 3.5f),
                    Mathf.Clamp(settings.sprayLifetimeMax, 0.6f, 5.0f),
                    Mathf.Clamp(settings.sprayGlobalIntensity, 0.0f, 3.0f)),
                SunDirAndElev = new Vector4(sunDirWS.x, sunDirWS.y, sunDirWS.z, sunElev),
                SunRadiance = new Vector4(sunColor.x, sunColor.y, sunColor.z, Mathf.Clamp(settings.sprayOpacity, 0.05f, 1.5f)),
                AmbientAndTint = new Vector4(0.38f, 0.56f, 0.72f, 1.0f / Mathf.Clamp(settings.spraySoftDepthRange, 0.08f, 2.5f))
            };

            s_HasActiveSpray = true;
            s_HasPendingSimJob = needInit || shouldStep;
        }

        internal static void RecordSimulatePass(
            RenderGraph renderGraph,
            TextureHandle oceanDispHandle,
            TextureHandle oceanDerivHandle,
            ContextContainer frameData,
            bool enableAsyncCompute)
        {
            if (!s_HasPendingSimJob || !IsReady || renderGraph == null)
                return;

            s_HasPendingSimJob = false;
            EnsureBuffers();

            BufferHandle particlesHandle = renderGraph.ImportBuffer(s_ParticleBuffer);
            BufferHandle aliveHandle = renderGraph.ImportBuffer(s_AliveIndexBuffer);
            BufferHandle indirectArgsHandle = renderGraph.ImportBuffer(s_IndirectArgsBuffer);
            BufferHandle cursorHandle = renderGraph.ImportBuffer(s_CursorBuffer);
            BufferHandle emittersHandle = renderGraph.ImportBuffer(s_EmitterBuffer);

            TextureHandle fallbackSdfHandle = renderGraph.ImportTexture(s_FallbackSdf3DRTH);
            BufferHandle fallbackPagesHandle = renderGraph.ImportBuffer(s_FallbackSdfPagesBuffer);

            bool hasShoreField = VividOceanShoreFieldSystem.IsActive && VividOceanShoreFieldSystem.ShoreFieldRTHandle != null;
            TextureHandle shoreFieldHandle = hasShoreField
                ? renderGraph.ImportTexture(VividOceanShoreFieldSystem.ShoreFieldRTHandle)
                : renderGraph.ImportTexture(s_FallbackShore2DRTH);
            Vector2 shoreOrigin = VividOceanShoreFieldSystem.CachedOriginMinXZ;
            Vector4 shoreFieldParams = hasShoreField
                ? new Vector4(shoreOrigin.x, shoreOrigin.y, 1.0f / VividOceanShoreFieldSystem.WorldSizeMeters, 1.0f)
                : Vector4.zero;

            TextureHandle sdfNear = fallbackSdfHandle;
            TextureHandle sdfMid = fallbackSdfHandle;
            TextureHandle sdfFar = fallbackSdfHandle;
            TextureHandle sdfMip = fallbackSdfHandle;
            BufferHandle sdfPages = fallbackPagesHandle;
            Vector4[] sdfLevels = s_FallbackSdfLevels;
            Vector4[] sdfScroll = s_FallbackSdfScroll;
            bool hasGlobalSdf = false;
            int useMipTrace = 0;

            VividGlobalSdfFrameData frameSdf = frameData != null && frameData.Contains<VividGlobalSdfFrameData>()
                ? frameData.Get<VividGlobalSdfFrameData>()
                : null;
            if (IsFrameSdfHandlesValid(frameSdf))
            {
                sdfNear = frameSdf.Outputs[0].innerHandle;
                sdfMid = frameSdf.Outputs[1].innerHandle;
                sdfFar = frameSdf.Outputs[2].innerHandle;
                bool hasMip = frameSdf.Mip != null && frameSdf.Mip.innerHandle.IsValid();
                sdfMip = hasMip ? frameSdf.Mip.innerHandle : fallbackSdfHandle;
                sdfPages = frameSdf.Pages.innerHandle;
                sdfLevels = frameSdf.Levels;
                sdfScroll = frameSdf.Scroll;
                useMipTrace = hasMip ? 1 : 0;
                hasGlobalSdf = true;
            }
            s_LastUsedGlobalSdf = hasGlobalSdf;

            PendingSprayJob job = s_PendingJob;
            job.HasFft = job.HasFft && oceanDispHandle.IsValid() && oceanDerivHandle.IsValid();

            using var builder = renderGraph.AddComputePass<SpraySimPassData>(
                "Ocean.SpraySimulate",
                out var passData,
                s_SimSampler);

            passData.Compute = s_Compute;
            passData.InitKernel = s_InitKernel;
            passData.ResetArgsKernel = s_ResetArgsKernel;
            passData.EmitKernel = s_EmitKernel;
            passData.SimCompactKernel = s_SimCompactKernel;
            passData.Job = job;
            passData.HasGlobalSdf = hasGlobalSdf;
            passData.UseMipTrace = useMipTrace;
            passData.SdfLevels = sdfLevels;
            passData.SdfScroll = sdfScroll;
            passData.Particles = particlesHandle;
            passData.AliveIndices = aliveHandle;
            passData.IndirectArgs = indirectArgsHandle;
            passData.Cursor = cursorHandle;
            passData.Emitters = emittersHandle;
            passData.OceanDisp = oceanDispHandle;
            passData.OceanDeriv = oceanDerivHandle;
            passData.SdfNear = sdfNear;
            passData.SdfMid = sdfMid;
            passData.SdfFar = sdfFar;
            passData.SdfMip = sdfMip;
            passData.SdfPages = sdfPages;
            passData.ShoreFieldMap = shoreFieldHandle;
            passData.ShoreFieldParams = shoreFieldParams;

            builder.UseBuffer(particlesHandle, AccessFlags.ReadWrite);
            builder.UseBuffer(aliveHandle, AccessFlags.ReadWrite);
            builder.UseBuffer(indirectArgsHandle, AccessFlags.ReadWrite);
            builder.UseBuffer(cursorHandle, AccessFlags.ReadWrite);
            builder.UseBuffer(emittersHandle, AccessFlags.Read);
            if (job.HasFft)
            {
                builder.UseTexture(oceanDispHandle, AccessFlags.Read);
                builder.UseTexture(oceanDerivHandle, AccessFlags.Read);
            }
            builder.UseTexture(sdfNear, AccessFlags.Read);
            if (hasGlobalSdf)
            {
                builder.UseTexture(sdfMid, AccessFlags.Read);
                builder.UseTexture(sdfFar, AccessFlags.Read);
                builder.UseTexture(sdfMip, AccessFlags.Read);
            }
            builder.UseBuffer(sdfPages, AccessFlags.Read);
            builder.UseTexture(shoreFieldHandle, AccessFlags.Read);

            builder.AllowPassCulling(false);
            if (enableAsyncCompute && SystemInfo.supportsAsyncCompute)
                builder.EnableAsyncCompute(true);

            builder.SetRenderFunc(s_ExecuteSimPass);
        }

        internal static void RecordRenderPass(
            RenderGraph renderGraph,
            TextureHandle colorHandle,
            TextureHandle sceneDepthHandle,
            int width,
            int height)
        {
            if (!s_HasActiveSpray || !IsReady || renderGraph == null
                || !colorHandle.IsValid() || !sceneDepthHandle.IsValid()
                || width <= 0 || height <= 0
                || s_ParticleBuffer == null || s_AliveIndexBuffer == null || s_IndirectArgsBuffer == null)
            {
                return;
            }

            BufferHandle particlesHandle = renderGraph.ImportBuffer(s_ParticleBuffer);
            BufferHandle aliveHandle = renderGraph.ImportBuffer(s_AliveIndexBuffer);
            BufferHandle indirectArgsHandle = renderGraph.ImportBuffer(s_IndirectArgsBuffer);

            using var builder = renderGraph.AddUnsafePass<SprayRenderPassData>(
                "Ocean.SprayRender",
                out var passData,
                s_RenderSampler);

            passData.Material = s_Material;
            passData.Job = s_PendingJob;
            passData.Width = width;
            passData.Height = height;
            passData.ColorTarget = colorHandle;
            passData.SceneDepth = sceneDepthHandle;
            passData.Particles = particlesHandle;
            passData.AliveIndices = aliveHandle;
            passData.IndirectArgs = indirectArgsHandle;

            builder.UseTexture(colorHandle, AccessFlags.ReadWrite);
            builder.UseTexture(sceneDepthHandle, AccessFlags.Read);
            builder.UseBuffer(particlesHandle, AccessFlags.Read);
            builder.UseBuffer(aliveHandle, AccessFlags.Read);
            builder.UseBuffer(indirectArgsHandle, AccessFlags.Read);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(s_ExecuteRenderPass);
        }

        private static void ExecuteSimPass(SpraySimPassData data, ComputeGraphContext ctx)
        {
            var cmd = ctx.cmd;
            ComputeShader cs = data.Compute;
            PendingSprayJob job = data.Job;

            s_CountsIntScratch[0] = MaxParticles;
            s_CountsIntScratch[1] = job.EmitterCount;
            s_CountsIntScratch[2] = job.FrameSeed;
            s_CountsIntScratch[3] = job.HasFft ? 1 : 0;
            cmd.SetComputeIntParams(cs, CountsId, s_CountsIntScratch);

            int simGroups = (MaxParticles + 63) / 64;
            if (job.NeedInit)
            {
                cmd.SetComputeBufferParam(cs, data.InitKernel, ParticlesId, data.Particles);
                cmd.SetComputeBufferParam(cs, data.InitKernel, IndirectArgsId, data.IndirectArgs);
                cmd.SetComputeBufferParam(cs, data.InitKernel, CursorBufferId, data.Cursor);
                cmd.DispatchCompute(cs, data.InitKernel, simGroups, 1, 1);
            }

            if (!job.ShouldStep)
                return;

            Vector4 rates = job.Rates;
            rates.w = data.HasGlobalSdf ? 1.0f : 0.0f;

            cmd.SetComputeVectorParam(cs, SimParamsId, job.SimParams);
            cmd.SetComputeVectorParam(cs, WindAndDragId, job.WindAndDrag);
            cmd.SetComputeVectorParam(cs, OceanPatchSizesId, job.OceanPatchSizes);
            cmd.SetComputeVectorParam(cs, OceanParamsId, job.OceanParams);
            cmd.SetComputeVectorParam(cs, CameraAndRangeId, job.CameraAndRange);
            cmd.SetComputeVectorParam(cs, RatesId, rates);
            cmd.SetComputeVectorParam(cs, SizeAndLifeId, job.SizeAndLife);

            // 1. Reset compacted alive instance counter
            cmd.SetComputeBufferParam(cs, data.ResetArgsKernel, IndirectArgsId, data.IndirectArgs);
            cmd.DispatchCompute(cs, data.ResetArgsKernel, 1, 1, 1);

            // 2. Emit new spray particles (FFT crests, vessel bows, GlobalSDF & coastal reefs)
            cmd.SetComputeBufferParam(cs, data.EmitKernel, ParticlesId, data.Particles);
            cmd.SetComputeBufferParam(cs, data.EmitKernel, CursorBufferId, data.Cursor);
            cmd.SetComputeBufferParam(cs, data.EmitKernel, EmittersId, data.Emitters);
            if (job.HasFft)
            {
                cmd.SetComputeTextureParam(cs, data.EmitKernel, OceanDispId, data.OceanDisp);
                cmd.SetComputeTextureParam(cs, data.EmitKernel, OceanDerivId, data.OceanDeriv);
            }
            cmd.SetComputeTextureParam(cs, data.EmitKernel, GlobalSdfNearId, data.SdfNear);
            cmd.SetComputeTextureParam(cs, data.EmitKernel, GlobalSdfMiddleId, data.SdfMid);
            cmd.SetComputeTextureParam(cs, data.EmitKernel, GlobalSdfFarId, data.SdfFar);
            cmd.SetComputeTextureParam(cs, data.EmitKernel, GlobalSdfMipId, data.SdfMip);
            cmd.SetComputeBufferParam(cs, data.EmitKernel, GlobalSdfPagesId, data.SdfPages);
            cmd.SetComputeTextureParam(cs, data.EmitKernel, ShoreFieldMapId, data.ShoreFieldMap);
            cmd.SetComputeVectorParam(cs, ShoreFieldParamsId, data.ShoreFieldParams);
            cmd.SetComputeVectorArrayParam(cs, GlobalSdfLevelsId, data.SdfLevels);
            cmd.SetComputeVectorArrayParam(cs, GlobalSdfScrollId, data.SdfScroll);
            cmd.SetComputeIntParam(cs, GlobalSdfUseMipTraceId, data.UseMipTrace);
            cmd.DispatchCompute(cs, data.EmitKernel, EmitThreadGroups, 1, 1);

            // 3. Integrate wind drag + gravity + 3D GlobalSDF rock bounce, cull submerged/expired, and compact alive indices
            cmd.SetComputeBufferParam(cs, data.SimCompactKernel, ParticlesId, data.Particles);
            cmd.SetComputeBufferParam(cs, data.SimCompactKernel, AliveIndicesId, data.AliveIndices);
            cmd.SetComputeBufferParam(cs, data.SimCompactKernel, IndirectArgsId, data.IndirectArgs);
            cmd.SetComputeTextureParam(cs, data.SimCompactKernel, GlobalSdfNearId, data.SdfNear);
            cmd.SetComputeTextureParam(cs, data.SimCompactKernel, GlobalSdfMiddleId, data.SdfMid);
            cmd.SetComputeTextureParam(cs, data.SimCompactKernel, GlobalSdfFarId, data.SdfFar);
            cmd.SetComputeTextureParam(cs, data.SimCompactKernel, GlobalSdfMipId, data.SdfMip);
            cmd.SetComputeBufferParam(cs, data.SimCompactKernel, GlobalSdfPagesId, data.SdfPages);
            cmd.DispatchCompute(cs, data.SimCompactKernel, simGroups, 1, 1);
        }

        private static void ExecuteRenderPass(SprayRenderPassData data, UnsafeGraphContext ctx)
        {
            if (data.Material == null || s_IndirectArgsBuffer == null || !s_IndirectArgsBuffer.IsValid())
                return;

            var nativeCmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
            s_Mpb.Clear();
            s_Mpb.SetBuffer(ParticlesId, s_ParticleBuffer);
            s_Mpb.SetBuffer(AliveIndicesId, s_AliveIndexBuffer);
            s_Mpb.SetVector(RenderViewportId, new Vector4(data.Width, data.Height, 1.0f / data.Width, 1.0f / data.Height));
            s_Mpb.SetVector(SunDirAndElevId, data.Job.SunDirAndElev);
            s_Mpb.SetVector(SunRadianceId, data.Job.SunRadiance);
            s_Mpb.SetVector(AmbientAndTintId, data.Job.AmbientAndTint);

            nativeCmd.SetGlobalTexture(SceneDepthId, (RenderTargetIdentifier)data.SceneDepth);

            CoreUtils.SetRenderTarget(nativeCmd, data.ColorTarget, data.SceneDepth, ClearFlag.None);
            nativeCmd.DrawProceduralIndirect(
                Matrix4x4.identity,
                data.Material,
                0,
                MeshTopology.Triangles,
                s_IndirectArgsBuffer,
                0,
                s_Mpb);
        }

        private static int CollectEmitters(float seaLevelY)
        {
            int count = 0;

            // 1. Automatic vessel bow wave-slam emitters from active VividOceanBuoyancyBody components
            var bodies = VividOceanBuoyancyBody.ActiveBodies;
            for (int i = 0; i < bodies.Count && count < MaxEmitters; i++)
            {
                VividOceanBuoyancyBody body = bodies[i];
                if (body == null || !body.isActiveAndEnabled)
                    continue;

                body.GetBowSprayEmitterState(
                    out Vector3 bowPos,
                    out Vector3 fwd,
                    out Vector3 vel,
                    out float slam,
                    out float radius);

                s_EmitterScratch[count++] = new VividOceanSprayEmitterGpuData
                {
                    PosAndRadius = new Vector4(bowPos.x, bowPos.y, bowPos.z, radius),
                    VelAndIntensity = new Vector4(vel.x, vel.y, vel.z, slam),
                    ForwardAndKind = new Vector4(fwd.x, fwd.y, fwd.z, (float)VividOceanSprayEmitterKind.BowSplash)
                };
            }

            // 2. Explicit coastal reef / sea-stack crash emitters
            var emitters = VividOceanSprayEmitter.ActiveEmitters;
            for (int i = 0; i < emitters.Count && count < MaxEmitters; i++)
            {
                VividOceanSprayEmitter em = emitters[i];
                if (em == null || !em.isActiveAndEnabled || em.intensity <= 1e-4f)
                    continue;

                Vector3 pos = em.transform.position;
                Vector3 fwd = em.transform.forward;
                s_EmitterScratch[count++] = new VividOceanSprayEmitterGpuData
                {
                    PosAndRadius = new Vector4(pos.x, seaLevelY + em.surfaceYOffset, pos.z, Mathf.Max(em.radius, 0.25f)),
                    VelAndIntensity = new Vector4(0.0f, 0.0f, 0.0f, em.intensity),
                    ForwardAndKind = new Vector4(fwd.x, fwd.y, fwd.z, (float)em.kind)
                };
            }

            return count;
        }

        private static void ResolveWindState(
            VividOceanSpectrumSettings settings,
            Camera camera,
            out Vector2 windDir,
            out float windSpeed)
        {
            float rad = settings.windDirectionDegrees * Mathf.Deg2Rad;
            windDir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
            windSpeed = settings.windSpeed;

            if (!settings.coupleWithGlobalWind || settings.globalWindCoupling <= 1e-4f)
                return;

            VividGlobalWind globalWind = VividWindSceneRegistry.ResolveGlobalWind(camera);
            if (globalWind == null)
                return;

            Vector3 gDir = globalWind.WindDirectionWS;
            Vector2 gDirXZ = new Vector2(gDir.x, gDir.z);
            if (gDirXZ.sqrMagnitude > 1e-4f)
            {
                gDirXZ.Normalize();
                Vector2 blended = Vector2.Lerp(windDir, gDirXZ, Mathf.Clamp01(settings.globalWindCoupling));
                if (blended.sqrMagnitude > 1e-4f)
                    windDir = blended.normalized;
            }

            if (globalWind.windSpeed > 0.5f)
            {
                float mapped = Mathf.Clamp(globalWind.windSpeed * 1.35f, 2.5f, 26.0f);
                windSpeed = Mathf.Lerp(windSpeed, mapped, Mathf.Clamp01(settings.globalWindCoupling) * 0.65f);
            }
        }

        private static float AdvanceClockOncePerFrame(out bool shouldStep)
        {
            int frame = Time.frameCount;
            if (Application.isPlaying)
            {
                if (frame == s_LastSimulatedFrame)
                {
                    shouldStep = false;
                    return 0.0f;
                }
                s_LastSimulatedFrame = frame;
                float dt = Mathf.Clamp(Time.deltaTime, 0.0f, MaxFrameDeltaSeconds);
                shouldStep = dt > 1e-6f;
                return dt;
            }

            double now = GetEditorClockSeconds();
            if (s_LastEditorClock < 0.0)
            {
                s_LastEditorClock = now;
                shouldStep = true;
                return 0.016f;
            }

            double elapsed = now - s_LastEditorClock;
            if (elapsed < 0.002)
            {
                shouldStep = false;
                return 0.0f;
            }

            s_LastEditorClock = now;
            shouldStep = true;
            return Mathf.Clamp((float)elapsed, 0.004f, MaxFrameDeltaSeconds);
        }

        private static double GetEditorClockSeconds()
        {
#if UNITY_EDITOR
            return UnityEditor.EditorApplication.timeSinceStartup;
#else
            return Time.realtimeSinceStartupAsDouble;
#endif
        }

        private static bool IsFrameSdfHandlesValid(VividGlobalSdfFrameData globalSdf)
        {
            return globalSdf != null
                && globalSdf.State != null
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount
                && globalSdf.Outputs[0] != null && globalSdf.Outputs[0].innerHandle.IsValid()
                && globalSdf.Outputs[1] != null && globalSdf.Outputs[1].innerHandle.IsValid()
                && globalSdf.Outputs[2] != null && globalSdf.Outputs[2].innerHandle.IsValid()
                && globalSdf.Pages != null && globalSdf.Pages.innerHandle.IsValid();
        }

        private static void EnsureBuffers()
        {
            if (s_ParticleBuffer == null || !s_ParticleBuffer.IsValid())
            {
                s_ParticleBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxParticles, ParticleStrideBytes);
                s_BuffersInitialized = false;
            }
            if (s_AliveIndexBuffer == null || !s_AliveIndexBuffer.IsValid())
            {
                s_AliveIndexBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxParticles, sizeof(uint));
            }
            if (s_IndirectArgsBuffer == null || !s_IndirectArgsBuffer.IsValid())
            {
                s_IndirectArgsBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured,
                    4,
                    sizeof(uint));
                s_BuffersInitialized = false;
            }
            if (s_CursorBuffer == null || !s_CursorBuffer.IsValid())
            {
                s_CursorBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
                s_BuffersInitialized = false;
            }
            if (s_EmitterBuffer == null || !s_EmitterBuffer.IsValid())
            {
                s_EmitterBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxEmitters, VividOceanSprayEmitterGpuData.Stride);
                s_EmitterBuffer.SetData(s_EmitterScratch);
            }
            if (s_FallbackSdfPagesBuffer == null || !s_FallbackSdfPagesBuffer.IsValid())
            {
                s_FallbackSdfPagesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
                s_FallbackSdfPagesBuffer.SetData(s_FallbackSdfPages);
            }
            if (s_FallbackSdf3D == null)
            {
                s_FallbackSdf3D = new Texture3D(1, 1, 1, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                {
                    name = "VividOceanSpray_FallbackSdf3D",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackSdf3D.SetPixels(new[] { new Color(1000.0f, 0.0f, 0.0f, 0.0f) });
                s_FallbackSdf3D.Apply(false, true);
            }
            if (s_FallbackSdf3DRTH == null)
                s_FallbackSdf3DRTH = RTHandles.Alloc(s_FallbackSdf3D);

            if (s_FallbackShore2D == null)
            {
                s_FallbackShore2D = new Texture2D(1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None)
                {
                    name = "VividOceanSpray_FallbackShore2D",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackShore2D.SetPixel(0, 0, new Color(100.0f, 40.0f, 0.0f, 1.0f));
                s_FallbackShore2D.Apply(false, true);
            }
            if (s_FallbackShore2DRTH == null)
                s_FallbackShore2DRTH = RTHandles.Alloc(s_FallbackShore2D);
        }

        private static void ReleaseBuffer(ref GraphicsBuffer buf)
        {
            if (buf != null)
            {
                buf.Release();
                buf = null;
            }
        }
    }
}
