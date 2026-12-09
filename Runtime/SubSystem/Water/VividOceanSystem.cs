using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC GPU Compute Multi-Cascade Stockham FFT Ocean Spectrum Subsystem (Phase 2).
    /// Dispatches JONSWAP/TMA initial spectrum (only on parameter change) and per-frame
    /// time evolution + in-LDS horizontal/vertical Stockham radix-2 IFFT across 3-4 cascades,
    /// publishing <c>_VividOceanDisplacementArray</c>, <c>_VividOceanDerivativesArray</c>,
    /// <c>_VividOceanCascadePatchSizes</c>, <c>_VividOceanCascadeParams</c>, and global keyword
    /// <c>VIVID_OCEAN_FFT_CASCADES</c> consumed directly by <c>VividOceanSampling.hlsl</c>.
    /// </summary>
    public static class VividOceanSystem
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BuoyancyHalf4
        {
            public ushort x;
            public ushort y;
            public ushort z;
            public ushort w;
        }

        private const float MaxFrameDeltaSeconds = 0.05f;
        private const string FftCascadesKeywordName = "VIVID_OCEAN_FFT_CASCADES";
        private const int BuoyancyResolution = 32;
        private const int BuoyancyCascadeCount = 2;
        private const int BuoyancyElementCount = BuoyancyResolution * BuoyancyResolution * BuoyancyCascadeCount;
        private const int BuoyancyRingDepth = 3;

        private static readonly ProfilingSampler s_OceanFftSampler = new("Ocean.StockhamFFT");

        // Compute shader parameter IDs
        private static readonly int H0SpectrumId = Shader.PropertyToID("_OceanH0Spectrum");
        private static readonly int SpectrumAId = Shader.PropertyToID("_OceanSpectrumA");
        private static readonly int SpectrumBId = Shader.PropertyToID("_OceanSpectrumB");
        private static readonly int TempAId = Shader.PropertyToID("_OceanTempA");
        private static readonly int TempBId = Shader.PropertyToID("_OceanTempB");
        private static readonly int DisplacementOutId = Shader.PropertyToID("_OceanDisplacementArray");
        private static readonly int DerivativesOutId = Shader.PropertyToID("_OceanDerivativesArray");
        private static readonly int BuoyancyBufferId = Shader.PropertyToID("_OceanBuoyancyBuffer");

        private static readonly int GridId = Shader.PropertyToID("_OceanFftGrid");
        private static readonly int PatchSizesId = Shader.PropertyToID("_OceanPatchSizes");
        private static readonly int CutoffLowId = Shader.PropertyToID("_OceanCascadeCutoffLow");
        private static readonly int CutoffHighId = Shader.PropertyToID("_OceanCascadeCutoffHigh");
        private static readonly int WindParamsId = Shader.PropertyToID("_OceanWindParams");
        private static readonly int SpectrumParamsId = Shader.PropertyToID("_OceanSpectrumParams");
        private static readonly int TimeParamsId = Shader.PropertyToID("_OceanTimeParams");
        private static readonly int FoamParamsId = Shader.PropertyToID("_OceanFoamParams");

        // Global shader contract IDs (matching VividOceanSampling.hlsl)
        private static readonly int GlobalDisplacementArrayId = Shader.PropertyToID("_VividOceanDisplacementArray");
        private static readonly int GlobalDerivativesArrayId = Shader.PropertyToID("_VividOceanDerivativesArray");
        private static readonly int GlobalCascadePatchSizesId = Shader.PropertyToID("_VividOceanCascadePatchSizes");
        private static readonly int GlobalCascadeParamsId = Shader.PropertyToID("_VividOceanCascadeParams");

        private static ComputeShader s_Compute;
        private static int s_InitKernel = -1;
        private static int s_EvolveKernel = -1;
        private static int s_FftHorizKernel = -1;
        private static int s_FftVertKernel = -1;
        private static int s_BuoyancyKernel = -1;

        private static RenderTexture s_H0Spectrum;
        private static RenderTexture s_SpectrumA;
        private static RenderTexture s_SpectrumB;
        private static RenderTexture s_TempA;
        private static RenderTexture s_TempB;
        private static RenderTexture s_DisplacementArray;
        private static RenderTexture s_DerivativesArray;

        // Zero-GC AsyncGPUReadback 3-slot NativeArray ring buffer for Cascade 0 & 1 buoyancy (32x32x2 packed half = 16 KB)
        private static GraphicsBuffer s_BuoyancyGpuBuffer;
        private static readonly NativeArray<BuoyancyHalf4>[] s_BuoyancyRing = new NativeArray<BuoyancyHalf4>[BuoyancyRingDepth];
        private static readonly bool[] s_BuoyancySlotInFlight = new bool[BuoyancyRingDepth];
        private static readonly float[] s_SlotPatchSize0 = new float[BuoyancyRingDepth];
        private static readonly float[] s_SlotPatchSize1 = new float[BuoyancyRingDepth];
        private static readonly Action<AsyncGPUReadbackRequest>[] s_BuoyancyCallbacks =
        {
            OnBuoyancyReadbackSlot0,
            OnBuoyancyReadbackSlot1,
            OnBuoyancyReadbackSlot2
        };
        private static bool s_BuoyancyRingAllocated;
        private static int s_ReadableBuoyancySlot = -1;
        private static int s_NextBuoyancyWriteSlot;
        private static float s_ReadablePatchSize0 = 250.0f;
        private static float s_ReadablePatchSize1 = 67.0f;
        private static bool s_HasCpuBuoyancyData;
        private static int s_CompletedBuoyancyReadbacks;
        private static int s_LastBuoyancyReadbackFrame = -1;
        private static int s_BuoyancyDispatchCounter;

        private static GlobalKeyword s_FftKeyword;
        private static bool s_KeywordInitialized;

        private static int s_AllocatedResolution;
        private static int s_AllocatedCascadeCount;
        private static int s_LastSpectrumHash;
        private static bool s_HasValidH0;
        private static bool s_HasValidFoamHistory;
        private static int s_LastSimulatedFrame = -1;
        private static double s_LastEditorClock = -1.0;
        private static float s_SimTime;
        private static bool s_IsActiveThisFrame;

        private static readonly int[] s_GridIntScratch = new int[4];

        public static bool IsReady =>
            s_Compute != null && s_InitKernel >= 0 && s_EvolveKernel >= 0 && s_FftHorizKernel >= 0 && s_FftVertKernel >= 0;

        public static bool IsActive => s_IsActiveThisFrame && IsReady && s_DisplacementArray != null && s_DerivativesArray != null;
        public static bool HasCpuBuoyancyData => s_HasCpuBuoyancyData && s_BuoyancyRingAllocated && s_ReadableBuoyancySlot >= 0;
        public static int CompletedBuoyancyReadbacks => s_CompletedBuoyancyReadbacks;
        public static RenderTexture DisplacementArray => s_DisplacementArray;
        public static RenderTexture DerivativesArray => s_DerivativesArray;
        public static int ActiveResolution => s_AllocatedResolution;
        public static int ActiveCascadeCount => s_AllocatedCascadeCount;
        public static float SimTime => s_SimTime;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (IsReady)
                return;

            s_Compute = VividOceanResources.ResolveOceanFftSpectrumCompute();
            if (s_Compute != null)
            {
                s_InitKernel = s_Compute.HasKernel("BuildInitialSpectrumCS") ? s_Compute.FindKernel("BuildInitialSpectrumCS") : -1;
                s_EvolveKernel = s_Compute.HasKernel("TimeEvolveSpectrumCS") ? s_Compute.FindKernel("TimeEvolveSpectrumCS") : -1;
                s_FftHorizKernel = s_Compute.HasKernel("StockhamFftHorizontalCS") ? s_Compute.FindKernel("StockhamFftHorizontalCS") : -1;
                s_FftVertKernel = s_Compute.HasKernel("StockhamFftVerticalCS") ? s_Compute.FindKernel("StockhamFftVerticalCS") : -1;
                s_BuoyancyKernel = s_Compute.HasKernel("DownsampleBuoyancyCS") ? s_Compute.FindKernel("DownsampleBuoyancyCS") : -1;
            }

            EnsureKeyword();
        }

        public static void Deinitialize()
        {
            ReleaseBuoyancyReadbackResources();
            DestroyRT(ref s_H0Spectrum);
            DestroyRT(ref s_SpectrumA);
            DestroyRT(ref s_SpectrumB);
            DestroyRT(ref s_TempA);
            DestroyRT(ref s_TempB);
            DestroyRT(ref s_DisplacementArray);
            DestroyRT(ref s_DerivativesArray);

            if (s_KeywordInitialized)
                Shader.DisableKeyword(s_FftKeyword);

            s_Compute = null;
            s_InitKernel = -1;
            s_EvolveKernel = -1;
            s_FftHorizKernel = -1;
            s_FftVertKernel = -1;
            s_BuoyancyKernel = -1;
            s_AllocatedResolution = 0;
            s_AllocatedCascadeCount = 0;
            s_HasValidH0 = false;
            s_HasValidFoamHistory = false;
            s_LastSimulatedFrame = -1;
            s_LastEditorClock = -1.0;
            s_SimTime = 0.0f;
            s_IsActiveThisFrame = false;
        }

        public static void DispatchSimulation(
            CommandBuffer cmd,
            ContextContainer frameData,
            float? overrideDeltaTime = null)
        {
            if (cmd == null)
                return;

            EnsureKeyword();

            Camera camera = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera != null && camera.cameraType == CameraType.Preview)
                return;

            VividOceanSpectrumSettings settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null)
            {
                PublishInactive(cmd);
                return;
            }

            if (!IsReady)
                Initialize();

            if (!IsReady)
            {
                PublishInactive(cmd);
                return;
            }

            int resolution = settings.resolution == VividOceanFftResolution.Res128 ? 128 : 256;
            int log2N = resolution == 128 ? 7 : 8;
            int cascadeCount = Mathf.Clamp(settings.cascadeCount, 3, 4);

            EnsureTextures(resolution, cascadeCount);

            // Resolve coupled global wind direction & speed (0 B GC)
            ResolveWindState(settings, camera, out Vector2 windDir, out float windSpeed);

            Vector4 patchSizes = settings.cascadePatchSizes;
            patchSizes.x = Mathf.Max(patchSizes.x, 40.0f);
            patchSizes.y = Mathf.Max(patchSizes.y, 12.0f);
            patchSizes.z = Mathf.Max(patchSizes.z, 4.0f);
            patchSizes.w = Mathf.Max(patchSizes.w, 1.2f);

            // Advance monotonic simulation clock once per rendered frame (works in Play Mode & Edit Mode)
            float dt;
            bool shouldDispatch;
            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 0.0f, MaxFrameDeltaSeconds);
                s_SimTime += dt * Mathf.Max(settings.timeScale, 0.0f);
                shouldDispatch = true;
            }
            else
            {
                dt = AdvanceClockOncePerFrame(settings.timeScale, out shouldDispatch);
            }

            int specHash = ComputeSpectrumHash(
                resolution, cascadeCount, settings.spectrumSeed,
                patchSizes, windDir, windSpeed,
                settings.fetchKilometers, settings.waterDepthMeters,
                settings.swell, settings.spreadBlend, settings.amplitudeScale);

            bool needRebuildH0 = !s_HasValidH0 || specHash != s_LastSpectrumHash;

            if (shouldDispatch || needRebuildH0)
            {
                using (new ProfilingScope(cmd, s_OceanFftSampler))
                {
                    s_GridIntScratch[0] = resolution;
                    s_GridIntScratch[1] = log2N;
                    s_GridIntScratch[2] = cascadeCount;
                    s_GridIntScratch[3] = settings.spectrumSeed;
                    cmd.SetComputeIntParams(s_Compute, GridId, s_GridIntScratch);
                    cmd.SetComputeVectorParam(s_Compute, PatchSizesId, patchSizes);

                    // Compute disjoint spectral wavenumber cutoffs so each physical wavelength lives in exactly 1 cascade
                    ComputeCascadeCutoffs(patchSizes, cascadeCount, resolution, out Vector4 kLow, out Vector4 kHigh);
                    cmd.SetComputeVectorParam(s_Compute, CutoffLowId, kLow);
                    cmd.SetComputeVectorParam(s_Compute, CutoffHighId, kHigh);

                    cmd.SetComputeVectorParam(s_Compute, WindParamsId, new Vector4(
                        windDir.x, windDir.y, windSpeed, settings.fetchKilometers * 1000.0f));
                    cmd.SetComputeVectorParam(s_Compute, SpectrumParamsId, new Vector4(
                        settings.waterDepthMeters, settings.swell, settings.spreadBlend, settings.amplitudeScale));

                    int groups8 = (resolution + 7) / 8;

                    if (needRebuildH0)
                    {
                        cmd.SetComputeTextureParam(s_Compute, s_InitKernel, H0SpectrumId, s_H0Spectrum);
                        cmd.DispatchCompute(s_Compute, s_InitKernel, groups8, groups8, cascadeCount);
                        s_LastSpectrumHash = specHash;
                        s_HasValidH0 = true;
                    }

                    // 1. Time evolve spectrum + pack 8 real spatial fields into 4 complex signals
                    cmd.SetComputeVectorParam(s_Compute, TimeParamsId, new Vector4(
                        s_SimTime, dt, settings.choppiness, settings.foamBias));
                    cmd.SetComputeVectorParam(s_Compute, FoamParamsId, new Vector4(
                        settings.foamDecayRate, 1.0f, s_HasValidFoamHistory ? 0.0f : 1.0f, 0.0f));

                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, H0SpectrumId, s_H0Spectrum);
                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, SpectrumAId, s_SpectrumA);
                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, SpectrumBId, s_SpectrumB);
                    cmd.DispatchCompute(s_Compute, s_EvolveKernel, groups8, groups8, cascadeCount);

                    // 2. Full in-LDS Stockham radix-2 Horizontal IFFT (1 dispatch for all cascades)
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, SpectrumAId, s_SpectrumA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, SpectrumBId, s_SpectrumB);
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, TempAId, s_TempA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, TempBId, s_TempB);
                    cmd.DispatchCompute(s_Compute, s_FftHorizKernel, 1, resolution, cascadeCount);

                    // 3. Full in-LDS Stockham radix-2 Vertical IFFT + sign shift + Jacobian + temporal foam
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, TempAId, s_TempA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, TempBId, s_TempB);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, DisplacementOutId, s_DisplacementArray);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, DerivativesOutId, s_DerivativesArray);
                    cmd.DispatchCompute(s_Compute, s_FftVertKernel, resolution, 1, cascadeCount);

                    // 4. P2: Downsample Cascade 0 & 1 (32x32x2 packed half = 16 KB) & enqueue throttled AsyncGPUReadback only when buoyancy bodies are active
                    if (settings.enableBuoyancyReadback && s_BuoyancyKernel >= 0 && VividOceanBuoyancyBody.HasActiveBodies)
                    {
                        EnqueueBuoyancyReadback(cmd, patchSizes, Mathf.Clamp(settings.buoyancyReadbackInterval, 1, 4), forceImmediate: overrideDeltaTime.HasValue || !s_HasCpuBuoyancyData);
                    }

                    s_HasValidFoamHistory = true;
                }
            }

            // Publish global FFT cascade contract to Ocean.shader / VividOceanSampling.hlsl
            cmd.SetGlobalTexture(GlobalDisplacementArrayId, s_DisplacementArray);
            cmd.SetGlobalTexture(GlobalDerivativesArrayId, s_DerivativesArray);
            cmd.SetGlobalVector(GlobalCascadePatchSizesId, patchSizes);
            cmd.SetGlobalVector(GlobalCascadeParamsId, new Vector4(
                settings.choppiness,
                cascadeCount,
                windSpeed,
                settings.foamScale));
            cmd.SetKeyword(s_FftKeyword, true);
            s_IsActiveThisFrame = true;
        }

        private static void PublishInactive(CommandBuffer cmd)
        {
            s_IsActiveThisFrame = false;
            if (s_KeywordInitialized)
                cmd.SetKeyword(s_FftKeyword, false);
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
            float gSpeed = globalWind.windSpeed;
            Vector2 gDirXZ = new Vector2(gDir.x, gDir.z);
            if (gDirXZ.sqrMagnitude > 1e-4f)
            {
                gDirXZ.Normalize();
                float w = Mathf.Clamp01(settings.globalWindCoupling);
                Vector2 blended = Vector2.Lerp(windDir, gDirXZ, w);
                if (blended.sqrMagnitude > 1e-4f)
                    windDir = blended.normalized;
            }

            if (gSpeed > 0.5f)
            {
                float w = Mathf.Clamp01(settings.globalWindCoupling);
                // Keep JONSWAP wind speed in realistic ocean regime while responding smoothly to VividGlobalWind
                float mappedGlobalSpeed = Mathf.Clamp(gSpeed * 1.45f, 3.0f, 28.0f);
                windSpeed = Mathf.Lerp(windSpeed, mappedGlobalSpeed, w * 0.65f);
            }
        }

        private static void ComputeCascadeCutoffs(
            Vector4 patchSizes,
            int cascadeCount,
            int resolution,
            out Vector4 kLow,
            out Vector4 kHigh)
        {
            const float twoPi = Mathf.PI * 2.0f;
            float halfRes = resolution * 0.5f;

            // Keep every cascade well below its Nyquist frequency (~0.32 * Nyquist) for alias-free sampling
            float nyquistSafety = 0.34f;
            float kFund0 = twoPi / patchSizes.x * 0.5f;
            float kMax0 = twoPi / patchSizes.x * (halfRes * nyquistSafety);
            float kMax1 = twoPi / patchSizes.y * (halfRes * nyquistSafety);
            float kMax2 = twoPi / patchSizes.z * (halfRes * nyquistSafety);
            float kMax3 = twoPi / patchSizes.w * (halfRes * 0.72f);

            // Clean band handoffs positioned strictly below the coarser cascade's alias-free limit
            float cut01 = Mathf.Min(kMax0, twoPi / (patchSizes.y * 0.42f));
            float cut12 = Mathf.Min(kMax1, twoPi / (patchSizes.z * 0.42f));
            float cut23 = Mathf.Min(kMax2, twoPi / (patchSizes.w * 0.42f));

            kLow = new Vector4(kFund0, cut01, cut12, cut23);
            kHigh = new Vector4(
                cut01,
                cut12,
                cascadeCount >= 4 ? cut23 : kMax2 * 1.8f,
                kMax3);
        }

        private static float AdvanceClockOncePerFrame(float timeScale, out bool shouldDispatch)
        {
            int frame = Time.frameCount;
            if (Application.isPlaying)
            {
                if (frame == s_LastSimulatedFrame)
                {
                    shouldDispatch = false;
                    return 0.0f;
                }
                s_LastSimulatedFrame = frame;
                float dt = Mathf.Clamp(Time.deltaTime, 0.0f, MaxFrameDeltaSeconds);
                s_SimTime += dt * Mathf.Max(timeScale, 0.0f);
                shouldDispatch = true;
                return dt;
            }

            // Edit Mode: monotonic wall-clock delta so Scene View / scripted captures animate smoothly
            double now = GetEditorClockSeconds();
            if (s_LastEditorClock < 0.0)
            {
                s_LastEditorClock = now;
                // Seed non-zero initial phase so frame 0 already exhibits full ocean wave crests & whitecaps
                if (s_SimTime <= 1e-4f)
                    s_SimTime = 12.5f;
                shouldDispatch = true;
                return 0.016f;
            }

            double delta = now - s_LastEditorClock;
            if (delta < 0.002)
            {
                shouldDispatch = !s_HasValidFoamHistory;
                return 0.0f;
            }

            s_LastEditorClock = now;
            float clamped = Mathf.Clamp((float)delta, 0.0f, MaxFrameDeltaSeconds);
            s_SimTime += clamped * Mathf.Max(timeScale, 0.0f);
            shouldDispatch = true;
            return clamped;
        }

        private static double GetEditorClockSeconds()
        {
#if UNITY_EDITOR
            return UnityEditor.EditorApplication.timeSinceStartup;
#else
            return Time.realtimeSinceStartupAsDouble;
#endif
        }

        private static int ComputeSpectrumHash(
            int resolution,
            int cascadeCount,
            int seed,
            Vector4 patchSizes,
            Vector2 windDir,
            float windSpeed,
            float fetchKm,
            float depthMeters,
            float swell,
            float spreadBlend,
            float amplitudeScale)
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + resolution;
                h = h * 31 + cascadeCount;
                h = h * 31 + seed;
                h = h * 31 + Mathf.RoundToInt(patchSizes.x * 10.0f);
                h = h * 31 + Mathf.RoundToInt(patchSizes.y * 10.0f);
                h = h * 31 + Mathf.RoundToInt(patchSizes.z * 10.0f);
                h = h * 31 + Mathf.RoundToInt(patchSizes.w * 10.0f);
                // Quantize wind direction & speed gently so minor gusts don't rebuild H0 every frame
                h = h * 31 + Mathf.RoundToInt(windDir.x * 100.0f);
                h = h * 31 + Mathf.RoundToInt(windDir.y * 100.0f);
                h = h * 31 + Mathf.RoundToInt(windSpeed * 20.0f);
                h = h * 31 + Mathf.RoundToInt(fetchKm * 2.0f);
                h = h * 31 + Mathf.RoundToInt(depthMeters * 4.0f);
                h = h * 31 + Mathf.RoundToInt(swell * 100.0f);
                h = h * 31 + Mathf.RoundToInt(spreadBlend * 100.0f);
                h = h * 31 + Mathf.RoundToInt(amplitudeScale * 100.0f);
                return h;
            }
        }

        private static void EnsureKeyword()
        {
            if (s_KeywordInitialized)
                return;
            s_FftKeyword = GlobalKeyword.Create(FftCascadesKeywordName);
            s_KeywordInitialized = true;
        }

        private static void EnsureTextures(int resolution, int cascadeCount)
        {
            if (s_AllocatedResolution == resolution
                && s_AllocatedCascadeCount == cascadeCount
                && s_H0Spectrum != null
                && s_SpectrumA != null
                && s_SpectrumB != null
                && s_TempA != null
                && s_TempB != null
                && s_DisplacementArray != null
                && s_DerivativesArray != null)
            {
                return;
            }

            DestroyRT(ref s_H0Spectrum);
            DestroyRT(ref s_SpectrumA);
            DestroyRT(ref s_SpectrumB);
            DestroyRT(ref s_TempA);
            DestroyRT(ref s_TempB);
            DestroyRT(ref s_DisplacementArray);
            DestroyRT(ref s_DerivativesArray);

            // Float32 for spectral/FFT working buffers ensures zero half-precision butterfly drift
            s_H0Spectrum = CreateArrayRT("VividOcean_H0Spectrum", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point);
            s_SpectrumA = CreateArrayRT("VividOcean_SpectrumA", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point);
            s_SpectrumB = CreateArrayRT("VividOcean_SpectrumB", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point);
            s_TempA = CreateArrayRT("VividOcean_FftTempA", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point);
            s_TempB = CreateArrayRT("VividOcean_FftTempB", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point);

            // Half16 repeat+bilinear for final sampled Displacement & Derivatives cascade arrays
            s_DisplacementArray = CreateArrayRT("VividOcean_DisplacementArray", resolution, cascadeCount, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Bilinear);
            s_DerivativesArray = CreateArrayRT("VividOcean_DerivativesArray", resolution, cascadeCount, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Bilinear);

            s_AllocatedResolution = resolution;
            s_AllocatedCascadeCount = cascadeCount;
            s_HasValidH0 = false;
            s_HasValidFoamHistory = false;
        }

        private static RenderTexture CreateArrayRT(
            string name,
            int resolution,
            int slices,
            GraphicsFormat format,
            FilterMode filterMode)
        {
            var desc = new RenderTextureDescriptor(resolution, resolution, format, 0)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = slices,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                msaaSamples = 1,
                sRGB = false
            };

            var rt = new RenderTexture(desc)
            {
                name = name,
                filterMode = filterMode,
                wrapMode = TextureWrapMode.Repeat,
                hideFlags = HideFlags.HideAndDontSave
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

        // ====================================================================
        // Phase 3: Zero-GC AsyncGPUReadback Ring Buffer & CPU Buoyancy Queries
        // ====================================================================

        private static void EnsureBuoyancyReadbackResources()
        {
            if (s_BuoyancyGpuBuffer == null)
            {
                s_BuoyancyGpuBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    BuoyancyElementCount,
                    sizeof(uint) * 2);
            }

            if (!s_BuoyancyRingAllocated)
            {
                for (int i = 0; i < BuoyancyRingDepth; i++)
                {
                    s_BuoyancyRing[i] = new NativeArray<BuoyancyHalf4>(BuoyancyElementCount, Allocator.Persistent, NativeArrayOptions.ClearMemory);
                    s_BuoyancySlotInFlight[i] = false;
                    s_SlotPatchSize0[i] = 250.0f;
                    s_SlotPatchSize1[i] = 67.0f;
                }
                s_BuoyancyRingAllocated = true;
                s_ReadableBuoyancySlot = -1;
                s_NextBuoyancyWriteSlot = 0;
                s_HasCpuBuoyancyData = false;
                s_BuoyancyDispatchCounter = 0;
            }
        }

        private static void ReleaseBuoyancyReadbackResources()
        {
            if (s_BuoyancyRingAllocated)
            {
                AsyncGPUReadback.WaitAllRequests();
                for (int i = 0; i < BuoyancyRingDepth; i++)
                {
                    if (s_BuoyancyRing[i].IsCreated)
                        s_BuoyancyRing[i].Dispose();
                    s_BuoyancySlotInFlight[i] = false;
                }
                s_BuoyancyRingAllocated = false;
            }

            if (s_BuoyancyGpuBuffer != null)
            {
                s_BuoyancyGpuBuffer.Release();
                s_BuoyancyGpuBuffer = null;
            }

            s_ReadableBuoyancySlot = -1;
            s_NextBuoyancyWriteSlot = 0;
            s_HasCpuBuoyancyData = false;
            s_CompletedBuoyancyReadbacks = 0;
            s_LastBuoyancyReadbackFrame = -1;
            s_BuoyancyDispatchCounter = 0;
        }

        private static void EnqueueBuoyancyReadback(CommandBuffer cmd, Vector4 patchSizes, int intervalFrames, bool forceImmediate)
        {
            EnsureBuoyancyReadbackResources();

            // Avoid enqueuing duplicate readbacks for the same Unity frame when multiple cameras render
            int frame = Time.frameCount;
            if (Application.isPlaying && frame == s_LastBuoyancyReadbackFrame)
                return;

            // P2 cadence throttling (default every 2nd dispatch = 30 Hz @ 60 FPS)
            s_BuoyancyDispatchCounter++;
            if (!forceImmediate && intervalFrames > 1 && (s_BuoyancyDispatchCounter % intervalFrames) != 0)
                return;

            // Pick a free ring slot that is neither currently in-flight nor the active CPU-readable snapshot
            int targetSlot = -1;
            for (int attempt = 0; attempt < BuoyancyRingDepth; attempt++)
            {
                int candidate = (s_NextBuoyancyWriteSlot + attempt) % BuoyancyRingDepth;
                if (!s_BuoyancySlotInFlight[candidate] && candidate != s_ReadableBuoyancySlot)
                {
                    targetSlot = candidate;
                    break;
                }
            }

            if (targetSlot < 0)
                return;

            int groups = BuoyancyResolution / 8;
            cmd.SetComputeTextureParam(s_Compute, s_BuoyancyKernel, DisplacementOutId, s_DisplacementArray);
            cmd.SetComputeBufferParam(s_Compute, s_BuoyancyKernel, BuoyancyBufferId, s_BuoyancyGpuBuffer);
            cmd.DispatchCompute(s_Compute, s_BuoyancyKernel, groups, groups, BuoyancyCascadeCount);

            s_BuoyancySlotInFlight[targetSlot] = true;
            s_SlotPatchSize0[targetSlot] = patchSizes.x;
            s_SlotPatchSize1[targetSlot] = patchSizes.y;
            s_NextBuoyancyWriteSlot = (targetSlot + 1) % BuoyancyRingDepth;
            s_LastBuoyancyReadbackFrame = frame;

            cmd.RequestAsyncReadbackIntoNativeArray(
                ref s_BuoyancyRing[targetSlot],
                s_BuoyancyGpuBuffer,
                s_BuoyancyCallbacks[targetSlot]);
        }

        /// <summary>
        /// Synchronously waits for any in-flight buoyancy readback requests to complete (for tests / deterministic captures).
        /// Never call on normal gameplay frames.
        /// </summary>
        public static void FlushBuoyancyReadbackNow()
        {
            if (s_BuoyancyRingAllocated)
                AsyncGPUReadback.WaitAllRequests();
        }

        private static void OnBuoyancyReadbackSlot0(AsyncGPUReadbackRequest req) => CompleteBuoyancySlot(0, req);
        private static void OnBuoyancyReadbackSlot1(AsyncGPUReadbackRequest req) => CompleteBuoyancySlot(1, req);
        private static void OnBuoyancyReadbackSlot2(AsyncGPUReadbackRequest req) => CompleteBuoyancySlot(2, req);

        private static void CompleteBuoyancySlot(int slot, AsyncGPUReadbackRequest req)
        {
            s_BuoyancySlotInFlight[slot] = false;
            if (req.hasError || !s_BuoyancyRingAllocated || !s_BuoyancyRing[slot].IsCreated)
                return;

            s_ReadableBuoyancySlot = slot;
            s_ReadablePatchSize0 = s_SlotPatchSize0[slot];
            s_ReadablePatchSize1 = s_SlotPatchSize1[slot];
            s_HasCpuBuoyancyData = true;
            s_CompletedBuoyancyReadbacks++;
        }

        /// <summary>
        /// Zero-GC CPU query of the displaced GPU FFT ocean surface (Cascade 0 + Cascade 1) at world XZ.
        /// Uses 2-iteration fixed-point horizontal-chop inversion so buoyancy tracks steep Trochoidal crests accurately.
        /// </summary>
        public static bool TrySampleOceanSurface(
            Vector3 worldPos,
            float seaLevelY,
            float waveHeightScale,
            float waveChoppinessScale,
            out Vector3 surfacePointWS,
            out Vector3 surfaceNormalWS)
        {
            if (!HasCpuBuoyancyData)
            {
                surfacePointWS = new Vector3(worldPos.x, seaLevelY, worldPos.z);
                surfaceNormalWS = Vector3.up;
                return false;
            }

            NativeArray<BuoyancyHalf4> buf = s_BuoyancyRing[s_ReadableBuoyancySlot];
            float hScale = Mathf.Max(waveHeightScale, 0.0f);
            float chopScale = Mathf.Max(waveChoppinessScale, 0.0f);

            // 2-iteration fixed-point inversion: find undisplaced (x0, z0) whose displaced XZ hits (worldPos.x, worldPos.z)
            float x0 = worldPos.x;
            float z0 = worldPos.z;
            Vector3 disp = SampleCombinedDisplacement(buf, x0, z0, hScale, chopScale);
            x0 = worldPos.x - disp.x;
            z0 = worldPos.z - disp.z;
            disp = SampleCombinedDisplacement(buf, x0, z0, hScale, chopScale);
            x0 = worldPos.x - disp.x;
            z0 = worldPos.z - disp.z;
            disp = SampleCombinedDisplacement(buf, x0, z0, hScale, chopScale);

            surfacePointWS = new Vector3(worldPos.x + disp.x * 0.15f, seaLevelY + disp.y, worldPos.z + disp.z * 0.15f);

            // Smooth central-difference surface normal around inverted rest coordinate
            const float eps = 0.55f;
            float hL = SampleCombinedDisplacement(buf, x0 - eps, z0, hScale, chopScale).y;
            float hR = SampleCombinedDisplacement(buf, x0 + eps, z0, hScale, chopScale).y;
            float hD = SampleCombinedDisplacement(buf, x0, z0 - eps, hScale, chopScale).y;
            float hU = SampleCombinedDisplacement(buf, x0, z0 + eps, hScale, chopScale).y;

            float inv2Eps = 0.5f / eps;
            float dHdx = (hR - hL) * inv2Eps;
            float dHdz = (hU - hD) * inv2Eps;
            surfaceNormalWS = new Vector3(-dHdx, 1.0f, -dHdz).normalized;
            return true;
        }

        public static float SampleOceanHeight(
            float worldX,
            float worldZ,
            float seaLevelY = 0.0f,
            float waveHeightScale = 1.0f,
            float waveChoppinessScale = 1.0f)
        {
            TrySampleOceanSurface(
                new Vector3(worldX, seaLevelY, worldZ),
                seaLevelY,
                waveHeightScale,
                waveChoppinessScale,
                out Vector3 pt,
                out _);
            return pt.y;
        }

        private static Vector3 SampleCombinedDisplacement(
            NativeArray<BuoyancyHalf4> buf,
            float worldX,
            float worldZ,
            float hScale,
            float chopScale)
        {
            Vector4 c0 = SampleCascadeBilinear(buf, 0, worldX, worldZ, s_ReadablePatchSize0);
            Vector4 c1 = SampleCascadeBilinear(buf, 1, worldX, worldZ, s_ReadablePatchSize1);
            float dx = (c0.x + c1.x) * (hScale * chopScale);
            float dy = (c0.y + c1.y) * hScale;
            float dz = (c0.z + c1.z) * (hScale * chopScale);
            return new Vector3(dx, dy, dz);
        }

        private static Vector4 UnpackHalf4(BuoyancyHalf4 h)
        {
            return new Vector4(
                Mathf.HalfToFloat(h.x),
                Mathf.HalfToFloat(h.y),
                Mathf.HalfToFloat(h.z),
                Mathf.HalfToFloat(h.w));
        }

        private static Vector4 SampleCascadeBilinear(
            NativeArray<BuoyancyHalf4> buf,
            int cascade,
            float worldX,
            float worldZ,
            float patchSize)
        {
            const int res = BuoyancyResolution;
            const int mask = res - 1;
            float invPatch = 1.0f / Mathf.Max(patchSize, 0.5f);

            // Match HLSL sampler_LinearRepeat half-texel convention: u * res - 0.5
            float fx = worldX * invPatch * res - 0.5f;
            float fy = worldZ * invPatch * res - 0.5f;

            int ix0 = Mathf.FloorToInt(fx);
            int iy0 = Mathf.FloorToInt(fy);
            float tx = fx - ix0;
            float ty = fy - iy0;

            int x0 = ix0 & mask;
            int y0 = iy0 & mask;
            int x1 = (x0 + 1) & mask;
            int y1 = (y0 + 1) & mask;

            int sliceOffset = cascade * (res * res);
            Vector4 v00 = UnpackHalf4(buf[sliceOffset + y0 * res + x0]);
            Vector4 v10 = UnpackHalf4(buf[sliceOffset + y0 * res + x1]);
            Vector4 v01 = UnpackHalf4(buf[sliceOffset + y1 * res + x0]);
            Vector4 v11 = UnpackHalf4(buf[sliceOffset + y1 * res + x1]);

            Vector4 a = v00 + (v10 - v00) * tx;
            Vector4 b = v01 + (v11 - v01) * tx;
            return a + (b - a) * ty;
        }
    }
}
