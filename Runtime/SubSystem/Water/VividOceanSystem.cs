using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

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
        private struct OceanBuoyancyProbeRequest
        {
            public float WorldX;
            public float WorldZ;
            public float WaveHeightScale;
            public float WaveChopScale;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OceanBuoyancyProbeResult
        {
            public float HeightY;
            public ushort DispXHalf;
            public ushort DispZHalf;
            public ushort SlopeXHalf;
            public ushort SlopeZHalf;
            public ushort FoamHalf;
            public ushort ResidualHalf;
        }

        private const float MaxFrameDeltaSeconds = 0.05f;
        private const string FftCascadesKeywordName = "VIVID_OCEAN_FFT_CASCADES";
        public const int MaxBuoyancyProbes = 256; // 256 probes x 16 B = 4,096 B (4 KB exact readback!)
        private const int BuoyancyRingDepth = 3;

        private static readonly ProfilingSampler s_OceanFftSampler = new("Ocean.StockhamFFT");
        private static readonly ProfilingSampler s_OceanBuoyancyReadbackSampler = new("Ocean.BuoyancyReadback");

        // Compute shader parameter IDs
        private static readonly int H0SpectrumId = Shader.PropertyToID("_OceanH0Spectrum");
        private static readonly int H0SpectrumBId = Shader.PropertyToID("_OceanH0SpectrumB");
        private static readonly int SpectrumAId = Shader.PropertyToID("_OceanSpectrumA");
        private static readonly int SpectrumBId = Shader.PropertyToID("_OceanSpectrumB");
        private static readonly int TempAId = Shader.PropertyToID("_OceanTempA");
        private static readonly int TempBId = Shader.PropertyToID("_OceanTempB");
        private static readonly int DisplacementOutId = Shader.PropertyToID("_OceanDisplacementArray");
        private static readonly int DerivativesOutId = Shader.PropertyToID("_OceanDerivativesArray");
        private static readonly int SlopeMomentsOutId = Shader.PropertyToID("_OceanSlopeMomentsArray");
        private static readonly int OrbitalOutId = Shader.PropertyToID("_OceanOrbitalArray");
        private static readonly int BuoyancyProbeRequestsId = Shader.PropertyToID("_OceanBuoyancyProbeRequests");
        private static readonly int BuoyancyProbeResultsId = Shader.PropertyToID("_OceanBuoyancyProbeResults");
        private static readonly int BuoyancyProbeParamsId = Shader.PropertyToID("_OceanBuoyancyProbeParams");

        private static readonly int DispMipSrcId = Shader.PropertyToID("_OceanDispMipSrc");
        private static readonly int DispMipDstId = Shader.PropertyToID("_OceanDispMipDst");
        private static readonly int DerivMipSrcId = Shader.PropertyToID("_OceanDerivMipSrc");
        private static readonly int DerivMipDstId = Shader.PropertyToID("_OceanDerivMipDst");
        private static readonly int MomentsMipSrcId = Shader.PropertyToID("_OceanMomentsMipSrc");
        private static readonly int MomentsMipDstId = Shader.PropertyToID("_OceanMomentsMipDst");
        private static readonly int MipParamsId = Shader.PropertyToID("_OceanMipParams");

        private static readonly int GridId = Shader.PropertyToID("_OceanFftGrid");
        private static readonly int PatchSizesId = Shader.PropertyToID("_OceanPatchSizes");
        private static readonly int CutoffLowId = Shader.PropertyToID("_OceanCascadeCutoffLow");
        private static readonly int CutoffHighId = Shader.PropertyToID("_OceanCascadeCutoffHigh");
        private static readonly int WindParamsId = Shader.PropertyToID("_OceanWindParams");
        private static readonly int SpectrumParamsId = Shader.PropertyToID("_OceanSpectrumParams");
        private static readonly int TimeParamsId = Shader.PropertyToID("_OceanTimeParams");
        private static readonly int FoamParamsId = Shader.PropertyToID("_OceanFoamParams");
        private static readonly int BlendParamsId = Shader.PropertyToID("_OceanBlendParams");

        // Global shader contract IDs (matching VividOceanSampling.hlsl)
        private static readonly int GlobalDisplacementArrayId = Shader.PropertyToID("_VividOceanDisplacementArray");
        private static readonly int GlobalDerivativesArrayId = Shader.PropertyToID("_VividOceanDerivativesArray");
        private static readonly int GlobalSlopeMomentsArrayId = Shader.PropertyToID("_VividOceanSlopeMomentsArray");
        private static readonly int GlobalOrbitalArrayId = Shader.PropertyToID("_VividOceanOrbitalArray");
        private static readonly int GlobalCascadePatchSizesId = Shader.PropertyToID("_VividOceanCascadePatchSizes");
        private static readonly int GlobalCascadeParamsId = Shader.PropertyToID("_VividOceanCascadeParams");
        private static readonly int GlobalSwellShelterId = Shader.PropertyToID("_VividOceanSwellShelter");
        private static readonly int GlobalStormParamsId = Shader.PropertyToID("_VividOceanStormParams");
        private static readonly int GlobalSimTimeId = Shader.PropertyToID("_VividOceanSimTime");
        private static readonly int GlobalWhitecapMaskMapId = Shader.PropertyToID("_VividOceanWhitecapMaskMap");

        private static ComputeShader s_Compute;
        private static Texture2D s_WhitecapMaskTexture;
        private static int s_InitKernel = -1;
        private static int s_EvolveKernel = -1;
        private static int s_FftHorizKernel = -1;
        private static int s_DiffuseFoamKernel = -1;
        private static int s_FftVertKernel = -1;
        private static int s_BuoyancyKernel = -1;
        private static int s_DownsampleMipsKernel = -1;

        private static RenderTexture s_H0Spectrum;
        private static RenderTexture s_H0SpectrumB;
        private static RenderTexture s_SpectrumA;
        private static RenderTexture s_SpectrumB;
        private static RenderTexture s_TempA;
        private static RenderTexture s_TempB;
        private static RenderTexture s_DisplacementArray;
        private static RenderTexture s_DerivativesArray;
        private static RenderTexture s_SlopeMomentsArray;
        private static RenderTexture s_OrbitalArray;

        // Cached RTHandle wrappers for zero-GC RenderGraph import & Async Compute execution
        private static RTHandle s_H0SpectrumRTH;
        private static RTHandle s_H0SpectrumBRTH;
        private static RTHandle s_SpectrumARTH;
        private static RTHandle s_SpectrumBRTH;
        private static RTHandle s_TempARTH;
        private static RTHandle s_TempBRTH;
        private static RTHandle s_DisplacementRTH;
        private static RTHandle s_DerivativesRTH;
        private static RTHandle s_SlopeMomentsRTH;
        private static RTHandle s_OrbitalRTH;

        private struct PendingGraphJob
        {
            public int Resolution;
            public int Log2N;
            public int CascadeCount;
            public int SpectrumSeed;
            public int SpectrumSeedB;
            public int Groups8;
            public bool NeedRebuildH0;
            public bool NeedRebuildH0B;
            public bool DualSpectrumEnabled;
            public bool RunBuoyancyProbes;
            public int ActiveProbeCount;
            public Vector4 PatchSizes;
            public Vector4 CutoffLow;
            public Vector4 CutoffHigh;
            public Vector4 WindParams;
            public Vector4 SpectrumParams;
            public Vector4 WindParamsB;
            public Vector4 SpectrumParamsB;
            public Vector4 TimeParams;
            public Vector4 FoamParams;
            public Vector4 BlendParams;
        }

        private sealed class OceanFftPassData
        {
            public ComputeShader Compute;
            public int InitKernel;
            public int EvolveKernel;
            public int FftHorizKernel;
            public int DiffuseFoamKernel;
            public int FftVertKernel;
            public int BuoyancyKernel;
            public int DownsampleMipsKernel;
            public PendingGraphJob Job;
            public TextureHandle H0Spectrum;
            public TextureHandle H0SpectrumB;
            public TextureHandle SpectrumA;
            public TextureHandle SpectrumB;
            public TextureHandle TempA;
            public TextureHandle TempB;
            public TextureHandle DisplacementArray;
            public TextureHandle DerivativesArray;
            public TextureHandle SlopeMomentsArray;
            public TextureHandle OrbitalArray;
            public BufferHandle BuoyancyRequestBuffer;
            public BufferHandle BuoyancyResultBuffer;
        }

        private sealed class OceanBuoyancyReadbackPassData
        {
            public int BuoyancySlot;
            public int ProbeCount;
            public int FrameCount;
        }

        private static readonly BaseRenderFunc<OceanFftPassData, ComputeGraphContext> s_ExecuteOceanFftPass = ExecuteOceanFftPass;
        private static readonly BaseRenderFunc<OceanBuoyancyReadbackPassData, UnsafeGraphContext> s_ExecuteBuoyancyReadbackPass = ExecuteBuoyancyReadbackPass;
        private static PendingGraphJob s_PendingJob;
        private static bool s_HasPendingGraphJob;
        private static int s_PendingBuoyancySlot = -1;
        private static int s_PendingBuoyancyProbeCount;
        private static int s_PendingBuoyancyFrame = -1;

        // WaveWorks P1 Zero-GC On-Demand GPU Compute Buoyancy Probe Pool (256 probes x 16 B = 4 KB readback!)
        private static GraphicsBuffer s_BuoyancyRequestGpuBuffer;
        private static GraphicsBuffer s_BuoyancyResultGpuBuffer;
        private static NativeArray<OceanBuoyancyProbeRequest> s_CpuProbeRequests;
        private static readonly bool[] s_ProbeAllocated = new bool[MaxBuoyancyProbes];
        private static readonly float[] s_ProbeLastQueryX = new float[MaxBuoyancyProbes];
        private static readonly float[] s_ProbeLastQueryZ = new float[MaxBuoyancyProbes];
        private static int s_AllocatedProbeCount;
        private static int s_HighWaterProbeCount;

        private static readonly NativeArray<OceanBuoyancyProbeResult>[] s_BuoyancyRing = new NativeArray<OceanBuoyancyProbeResult>[BuoyancyRingDepth];
        private static readonly bool[] s_BuoyancySlotInFlight = new bool[BuoyancyRingDepth];
        private static readonly int[] s_SlotProbeCount = new int[BuoyancyRingDepth];
        private static readonly Action<AsyncGPUReadbackRequest>[] s_BuoyancyCallbacks =
        {
            OnBuoyancyReadbackSlot0,
            OnBuoyancyReadbackSlot1,
            OnBuoyancyReadbackSlot2
        };
        private static bool s_BuoyancyRingAllocated;
        private static int s_ReadableBuoyancySlot = -1;
        private static int s_ReadableProbeCount;
        private static int s_NextBuoyancyWriteSlot;
        private static bool s_HasCpuBuoyancyData;
        private static int s_CompletedBuoyancyReadbacks;
        private static int s_LastBuoyancyReadbackFrame = -1;
        private static int s_BuoyancyDispatchCounter;

        private static GlobalKeyword s_FftKeyword;
        private static bool s_KeywordInitialized;

        private static int s_AllocatedResolution;
        private static int s_AllocatedCascadeCount;
        private static int s_LastSpectrumHash;
        private static int s_LastSpectrumHashB;
        private static bool s_HasValidH0;
        private static bool s_HasValidH0B;
        private static int s_H0RebuildCount;
        private static bool s_HasValidFoamHistory;
        private static int s_LastSimulatedFrame = -1;
        private static double s_LastEditorClock = -1.0;
        private static float s_SimTime;
        // Simulated time of the FFT evaluation held in s_OrbitalArray, for its velocity difference.
        private static float s_OrbitalSimTime;
        private static bool s_HasOrbitalState;
        private static bool s_IsActiveThisFrame;
        private static float s_LastStepDeltaSeconds;
        private static Vector4 s_ActiveCascadePatchSizes;
        private static Vector4 s_ActiveCascadeParams;
        private static float s_ActiveEffectiveAmplitudeScale = 1.0f;
        private static Vector2 s_ActiveWindDir = new(0.86f, 0.51f);
        private static float s_ActiveWindSpeed = 8.0f;

        private static readonly int[] s_GridIntScratch = new int[4];
        private static readonly int[] s_MipParamsScratch = new int[4];
        private static readonly int[] s_ProbeParamsScratch = new int[4];

        public static bool IsReady =>
            s_Compute != null && s_InitKernel >= 0 && s_EvolveKernel >= 0 && s_FftHorizKernel >= 0 && s_DiffuseFoamKernel >= 0 && s_FftVertKernel >= 0;

        public static bool IsActive => s_IsActiveThisFrame && IsReady && s_DisplacementArray != null && s_DerivativesArray != null && s_SlopeMomentsArray != null;
        internal static bool IsFrameDebuggerFrozen
        {
            get
            {
#if UNITY_EDITOR || UNITY_INCLUDE_INSTRUMENTATION
                return UnityEngine.FrameDebugger.enabled;
#else
                return false;
#endif
            }
        }
        public static bool HasCpuBuoyancyData => s_HasCpuBuoyancyData && s_BuoyancyRingAllocated && s_ReadableBuoyancySlot >= 0;
        public static int CompletedBuoyancyReadbacks => s_CompletedBuoyancyReadbacks;
        public static int ActiveBuoyancyProbeCount => s_AllocatedProbeCount;
        public static int BuoyancyReadbackSizeBytes => MaxBuoyancyProbes * 16;
        public static RenderTexture DisplacementArray => s_DisplacementArray;
        public static RenderTexture DerivativesArray => s_DerivativesArray;
        public static RenderTexture SlopeMomentsArray => s_SlopeMomentsArray;
        internal static RTHandle DisplacementRTHandle => s_DisplacementRTH;
        internal static RTHandle DerivativesRTHandle => s_DerivativesRTH;
        internal static RTHandle SlopeMomentsRTHandle => s_SlopeMomentsRTH;
        internal static RTHandle OrbitalRTHandle => s_OrbitalRTH;
        internal static bool HasPendingRenderGraphDispatch => s_HasPendingGraphJob;
        internal static bool HasPendingBuoyancyReadback => s_PendingBuoyancySlot >= 0;
        internal static GraphicsBuffer PendingBuoyancyGpuBuffer => s_PendingBuoyancySlot >= 0 ? s_BuoyancyResultGpuBuffer : null;
        public static int ActiveResolution => s_AllocatedResolution;
        public static int ActiveCascadeCount => s_AllocatedCascadeCount;
        public static float SimTime => s_SimTime;
        public static int H0RebuildCount => s_H0RebuildCount;
        internal static float LastStepDeltaSeconds => s_LastStepDeltaSeconds;
        internal static Vector4 ActiveCascadePatchSizes => s_ActiveCascadePatchSizes;
        internal static Vector4 ActiveCascadeParams => s_ActiveCascadeParams;
        internal static float ActiveEffectiveAmplitudeScale => s_ActiveEffectiveAmplitudeScale;
        internal static Vector2 ActiveWindDir => s_ActiveWindDir;
        internal static float ActiveWindSpeed => s_ActiveWindSpeed;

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
            s_WhitecapMaskTexture = VividOceanResources.ResolveOceanWhitecapMaskTexture();
            if (s_Compute != null)
            {
                s_InitKernel = s_Compute.HasKernel("BuildInitialSpectrumCS") ? s_Compute.FindKernel("BuildInitialSpectrumCS") : -1;
                s_EvolveKernel = s_Compute.HasKernel("TimeEvolveSpectrumCS") ? s_Compute.FindKernel("TimeEvolveSpectrumCS") : -1;
                s_FftHorizKernel = s_Compute.HasKernel("StockhamFftHorizontalCS") ? s_Compute.FindKernel("StockhamFftHorizontalCS") : -1;
                s_DiffuseFoamKernel = s_Compute.HasKernel("DiffuseOceanFoamCS") ? s_Compute.FindKernel("DiffuseOceanFoamCS") : -1;
                s_FftVertKernel = s_Compute.HasKernel("StockhamFftVerticalCS") ? s_Compute.FindKernel("StockhamFftVerticalCS") : -1;
                s_BuoyancyKernel = s_Compute.HasKernel("SampleBuoyancyProbesCS") ? s_Compute.FindKernel("SampleBuoyancyProbesCS") : -1;
                s_DownsampleMipsKernel = s_Compute.HasKernel("DownsampleOceanMipsCS") ? s_Compute.FindKernel("DownsampleOceanMipsCS") : -1;
            }

            EnsureKeyword();
        }

        public static void Deinitialize()
        {
            ReleaseBuoyancyReadbackResources();
            DestroyRT(ref s_H0Spectrum, ref s_H0SpectrumRTH);
            DestroyRT(ref s_H0SpectrumB, ref s_H0SpectrumBRTH);
            DestroyRT(ref s_SpectrumA, ref s_SpectrumARTH);
            DestroyRT(ref s_SpectrumB, ref s_SpectrumBRTH);
            DestroyRT(ref s_TempA, ref s_TempARTH);
            DestroyRT(ref s_TempB, ref s_TempBRTH);
            DestroyRT(ref s_DisplacementArray, ref s_DisplacementRTH);
            DestroyRT(ref s_DerivativesArray, ref s_DerivativesRTH);
            DestroyRT(ref s_SlopeMomentsArray, ref s_SlopeMomentsRTH);
            DestroyRT(ref s_OrbitalArray, ref s_OrbitalRTH);

            if (s_KeywordInitialized)
                Shader.DisableKeyword(s_FftKeyword);

            s_Compute = null;
            s_WhitecapMaskTexture = null;
            s_InitKernel = -1;
            s_EvolveKernel = -1;
            s_FftHorizKernel = -1;
            s_DiffuseFoamKernel = -1;
            s_FftVertKernel = -1;
            s_BuoyancyKernel = -1;
            s_DownsampleMipsKernel = -1;
            s_AllocatedResolution = 0;
            s_AllocatedCascadeCount = 0;
            s_HasValidH0 = false;
            s_HasValidH0B = false;
            s_H0RebuildCount = 0;
            s_HasValidFoamHistory = false;
            s_LastSimulatedFrame = -1;
            s_LastEditorClock = -1.0;
            s_SimTime = 0.0f;
            s_OrbitalSimTime = 0.0f;
            s_HasOrbitalState = false;
            s_IsActiveThisFrame = false;
            s_LastStepDeltaSeconds = 0.0f;
            s_ActiveCascadePatchSizes = new Vector4(250.0f, 67.0f, 17.0f, 4.7f);
            s_ActiveCascadeParams = Vector4.zero;
            s_ActiveEffectiveAmplitudeScale = 1.0f;
            s_HasPendingGraphJob = false;
            s_PendingBuoyancySlot = -1;
            s_PendingBuoyancyFrame = -1;
        }

        /// <summary>
        /// Zero-dispatch pre-graph preparation: ensures persistent textures/RTHandles, advances
        /// simulation clock once per frame, publishes global shader bindings/keywords on <paramref name="preGraphCmd"/>,
        /// and stages the pending Stockham FFT job for RenderGraph Async Compute recording.
        /// </summary>
        public static void PrepareForRenderGraph(
            CommandBuffer preGraphCmd,
            ContextContainer frameData,
            float? overrideDeltaTime = null)
        {
            s_HasPendingGraphJob = false;
            s_PendingBuoyancySlot = -1;
            s_PendingBuoyancyFrame = -1;

            if (preGraphCmd == null)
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
                PublishInactive(preGraphCmd);
                return;
            }

            if (!IsReady)
                Initialize();

            if (!IsReady)
            {
                PublishInactive(preGraphCmd);
                return;
            }

            preGraphCmd.SetGlobalVector(GlobalSwellShelterId, settings.SwellShelterParams);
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

            bool freezeForFrameDebugger = !overrideDeltaTime.HasValue && IsFrameDebuggerFrozen;

            // Advance monotonic simulation clock once per rendered frame (works in Play Mode & Edit Mode)
            float dt = 0.0f;
            bool shouldDispatch = false;
            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 0.0f, MaxFrameDeltaSeconds);
                s_SimTime += dt * Mathf.Max(settings.timeScale, 0.0f);
                shouldDispatch = true;
            }
            else if (!freezeForFrameDebugger)
            {
                dt = AdvanceClockOncePerFrame(settings.timeScale, out shouldDispatch);
            }

            bool dualEnabled = settings.enableDualSpectrumBlend;
            float dualBlend = dualEnabled ? Mathf.Clamp01(settings.secondaryBlend) : 0.0f;
            int seedB = settings.crossSeaEnergyPreserving ? (settings.spectrumSeed + 7919) : settings.spectrumSeed;
            Vector2 windDirB = AzimuthDegreesToDirXZ(settings.secondaryWindDirectionDegrees);
            float windSpeedB = Mathf.Max(settings.secondaryWindSpeed, 1.0f);

            int specHash = s_LastSpectrumHash;
            bool needRebuildH0 = false;
            int specHashB = s_LastSpectrumHashB;
            bool needRebuildH0B = false;

            if (!freezeForFrameDebugger)
            {
                specHash = ComputeSpectrumHash(
                    resolution, cascadeCount, settings.spectrumSeed,
                    patchSizes, windDir, windSpeed,
                    settings.fetchKilometers, settings.waterDepthMeters,
                    settings.swell, settings.spreadBlend, settings.amplitudeScale);

                needRebuildH0 = !s_HasValidH0 || specHash != s_LastSpectrumHash;

                if (dualEnabled)
                {
                    EnsureSecondaryH0Texture(resolution, cascadeCount);
                    specHashB = ComputeSpectrumHash(
                        resolution, cascadeCount, seedB,
                        patchSizes, windDirB, windSpeedB,
                        settings.secondaryFetchKilometers, settings.waterDepthMeters,
                        settings.secondarySwell, settings.secondarySpreadBlend, settings.secondaryAmplitudeScale);
                    needRebuildH0B = !s_HasValidH0B || specHashB != s_LastSpectrumHashB;
                }
            }

            float effectiveWindSpeed = Mathf.Lerp(windSpeed, windSpeedB, dualBlend);
            float effectiveChoppiness = Mathf.Lerp(settings.choppiness, settings.secondaryChoppiness, dualBlend);
            float effectiveFoamBias = Mathf.Lerp(settings.foamBias, settings.secondaryFoamBias, dualBlend);
            float effectiveAmplitudeScale = Mathf.Lerp(settings.amplitudeScale, settings.secondaryAmplitudeScale, dualBlend);

            ComputeEffectiveStormState(settings, effectiveWindSpeed, out float baseStormIntensity, out float effectiveDecayRate);
            float stormIntensity = dualEnabled
                ? Mathf.Clamp(Mathf.Lerp(baseStormIntensity, Mathf.Clamp(settings.secondaryStormIntensity, 0.0f, 1.5f), dualBlend), 0.0f, 1.5f)
                : baseStormIntensity;
            if (dualEnabled && stormIntensity > baseStormIntensity)
            {
                float stormLerp = Mathf.Clamp01(stormIntensity);
                float stormDecay = Mathf.Max(settings.stormFoamDecayRate, 0.05f);
                effectiveDecayRate = Mathf.Lerp(Mathf.Max(settings.foamDecayRate, 0.05f), stormDecay, stormLerp);
            }

            if (shouldDispatch || needRebuildH0 || needRebuildH0B)
            {
                ComputeCascadeCutoffs(patchSizes, cascadeCount, resolution, out Vector4 kLow, out Vector4 kHigh);
                float invOrbitalStep = ConsumeOrbitalStep(needRebuildH0 || needRebuildH0B);

                bool runBuoyancy = false;
                int activeProbeCount = 0;
                if (settings.enableBuoyancyReadback && s_BuoyancyKernel >= 0 && (s_AllocatedProbeCount > 0 || VividOceanBuoyancyBody.HasActiveBodies))
                {
                    GatherBodyBuoyancyProbes(effectiveWindSpeed);
                    activeProbeCount = s_HighWaterProbeCount;
                    if (activeProbeCount > 0 && TrySelectBuoyancySlot(
                            Mathf.Clamp(settings.buoyancyReadbackInterval, 1, 4),
                            forceImmediate: overrideDeltaTime.HasValue || !s_HasCpuBuoyancyData,
                            out int targetSlot))
                    {
                        UploadActiveBuoyancyProbeRequests(activeProbeCount);
                        runBuoyancy = true;
                        s_PendingBuoyancySlot = targetSlot;
                        s_PendingBuoyancyProbeCount = activeProbeCount;
                        s_PendingBuoyancyFrame = Time.frameCount;
                    }
                }

                s_PendingJob = new PendingGraphJob
                {
                    Resolution = resolution,
                    Log2N = log2N,
                    CascadeCount = cascadeCount,
                    SpectrumSeed = settings.spectrumSeed,
                    SpectrumSeedB = seedB,
                    Groups8 = (resolution + 7) / 8,
                    NeedRebuildH0 = needRebuildH0,
                    NeedRebuildH0B = needRebuildH0B,
                    DualSpectrumEnabled = dualEnabled,
                    RunBuoyancyProbes = runBuoyancy,
                    ActiveProbeCount = activeProbeCount,
                    PatchSizes = patchSizes,
                    CutoffLow = kLow,
                    CutoffHigh = kHigh,
                    WindParams = new Vector4(windDir.x, windDir.y, windSpeed, settings.fetchKilometers * 1000.0f),
                    SpectrumParams = new Vector4(settings.waterDepthMeters, settings.swell, settings.spreadBlend, settings.amplitudeScale),
                    WindParamsB = new Vector4(windDirB.x, windDirB.y, windSpeedB, settings.secondaryFetchKilometers * 1000.0f),
                    SpectrumParamsB = new Vector4(settings.waterDepthMeters, settings.secondarySwell, settings.secondarySpreadBlend, settings.secondaryAmplitudeScale),
                    TimeParams = new Vector4(s_SimTime, dt, effectiveChoppiness, effectiveFoamBias),
                    FoamParams = new Vector4(effectiveDecayRate, 1.0f, s_HasValidFoamHistory ? 0.0f : 1.0f, stormIntensity),
                    BlendParams = new Vector4(dualBlend, settings.crossSeaEnergyPreserving ? 1.0f : 0.0f, invOrbitalStep, Mathf.Max(settings.foamDissipationSpeed, 0.0f) * 18.0f)
                };
                s_HasPendingGraphJob = true;

                if (needRebuildH0)
                {
                    s_LastSpectrumHash = specHash;
                    s_HasValidH0 = true;
                    s_H0RebuildCount++;
                }
                if (needRebuildH0B)
                {
                    s_LastSpectrumHashB = specHashB;
                    s_HasValidH0B = true;
                    s_H0RebuildCount++;
                }
                s_HasValidFoamHistory = true;
            }

            // Publish global FFT cascade contract on Graphics pre-graph cmd (ComputeCommandBuffer does not allow SetGlobal*/SetKeyword)
            preGraphCmd.SetGlobalTexture(GlobalDisplacementArrayId, s_DisplacementArray);
            preGraphCmd.SetGlobalTexture(GlobalDerivativesArrayId, s_DerivativesArray);
            preGraphCmd.SetGlobalTexture(GlobalSlopeMomentsArrayId, s_SlopeMomentsArray);
            preGraphCmd.SetGlobalTexture(GlobalOrbitalArrayId, s_OrbitalArray);
            preGraphCmd.SetGlobalTexture(GlobalWhitecapMaskMapId, ResolveWhitecapMaskOrFallback());
            preGraphCmd.SetGlobalFloat(GlobalSimTimeId, s_SimTime);
            Vector4 cascadeParams = new Vector4(
                effectiveChoppiness,
                cascadeCount,
                effectiveWindSpeed,
                settings.foamScale);
            preGraphCmd.SetGlobalVector(GlobalCascadePatchSizesId, patchSizes);
            preGraphCmd.SetGlobalVector(GlobalCascadeParamsId, cascadeParams);
            preGraphCmd.SetGlobalVector(GlobalStormParamsId, new Vector4(
                stormIntensity,
                Mathf.Clamp(settings.stormCrestJadeGlow, 0.0f, 2.0f),
                effectiveAmplitudeScale,
                dualBlend));
            preGraphCmd.SetKeyword(s_FftKeyword, true);
            s_LastStepDeltaSeconds = shouldDispatch ? dt : 0.0f;
            s_ActiveCascadePatchSizes = patchSizes;
            s_ActiveCascadeParams = cascadeParams;
            s_ActiveEffectiveAmplitudeScale = effectiveAmplitudeScale;
            s_ActiveWindDir = windDir;
            s_ActiveWindSpeed = effectiveWindSpeed;
            s_IsActiveThisFrame = true;
        }

        /// <summary>
        /// Records <c>Ocean.StockhamFFT</c> as a RenderGraph Async Compute pass at the beginning of the frame
        /// so it overlaps with early Graphics passes (PreDepth, GlobalSDF, Visibility, GBuffer, DeferredLighting)
        /// before the cross-queue fence ahead of <c>ForwardRefractionPass</c>.
        /// </summary>
        internal static void RecordRenderGraphPass(
            RenderGraph renderGraph,
            TextureHandle displacementHandle,
            TextureHandle derivativesHandle,
            TextureHandle slopeMomentsHandle,
            TextureHandle orbitalHandle,
            BufferHandle buoyancyHandle,
            bool enableAsyncCompute)
        {
            if (!s_HasPendingGraphJob)
                return;

            s_HasPendingGraphJob = false;

            if (renderGraph == null || !IsReady || !displacementHandle.IsValid() || !derivativesHandle.IsValid() || !slopeMomentsHandle.IsValid()
                || !orbitalHandle.IsValid()
                || s_H0SpectrumRTH == null || s_SpectrumARTH == null || s_SpectrumBRTH == null
                || s_TempARTH == null || s_TempBRTH == null)
            {
                s_PendingBuoyancySlot = -1;
                return;
            }

            PendingGraphJob job = s_PendingJob;
            BufferHandle buoyancyReqHandle = default;
            if (job.RunBuoyancyProbes)
            {
                if (!buoyancyHandle.IsValid() || s_BuoyancyRequestGpuBuffer == null || job.ActiveProbeCount <= 0)
                {
                    job.RunBuoyancyProbes = false;
                    s_PendingBuoyancySlot = -1;
                }
                else
                {
                    buoyancyReqHandle = renderGraph.ImportBuffer(s_BuoyancyRequestGpuBuffer);
                }
            }

            TextureHandle h0Handle = renderGraph.ImportTexture(s_H0SpectrumRTH);
            TextureHandle h0BHandle = (job.DualSpectrumEnabled && s_H0SpectrumBRTH != null)
                ? renderGraph.ImportTexture(s_H0SpectrumBRTH)
                : h0Handle;
            TextureHandle specAHandle = renderGraph.ImportTexture(s_SpectrumARTH);
            TextureHandle specBHandle = renderGraph.ImportTexture(s_SpectrumBRTH);
            TextureHandle tempAHandle = renderGraph.ImportTexture(s_TempARTH);
            TextureHandle tempBHandle = renderGraph.ImportTexture(s_TempBRTH);

            using var builder = renderGraph.AddComputePass<OceanFftPassData>(
                "Ocean.StockhamFFT",
                out var passData,
                s_OceanFftSampler);

            passData.Compute = s_Compute;
            passData.InitKernel = s_InitKernel;
            passData.EvolveKernel = s_EvolveKernel;
            passData.FftHorizKernel = s_FftHorizKernel;
            passData.DiffuseFoamKernel = s_DiffuseFoamKernel;
            passData.FftVertKernel = s_FftVertKernel;
            passData.BuoyancyKernel = s_BuoyancyKernel;
            passData.DownsampleMipsKernel = s_DownsampleMipsKernel;
            passData.Job = job;
            passData.H0Spectrum = h0Handle;
            passData.H0SpectrumB = h0BHandle;
            passData.SpectrumA = specAHandle;
            passData.SpectrumB = specBHandle;
            passData.TempA = tempAHandle;
            passData.TempB = tempBHandle;
            passData.DisplacementArray = displacementHandle;
            passData.DerivativesArray = derivativesHandle;
            passData.SlopeMomentsArray = slopeMomentsHandle;
            passData.OrbitalArray = orbitalHandle;
            passData.BuoyancyRequestBuffer = buoyancyReqHandle;
            passData.BuoyancyResultBuffer = buoyancyHandle;

            builder.UseTexture(h0Handle, job.NeedRebuildH0 ? AccessFlags.ReadWrite : AccessFlags.Read);
            if (job.DualSpectrumEnabled && s_H0SpectrumBRTH != null)
                builder.UseTexture(h0BHandle, job.NeedRebuildH0B ? AccessFlags.ReadWrite : AccessFlags.Read);
            builder.UseTexture(specAHandle, AccessFlags.ReadWrite);
            builder.UseTexture(specBHandle, AccessFlags.ReadWrite);
            builder.UseTexture(tempAHandle, AccessFlags.ReadWrite);
            builder.UseTexture(tempBHandle, AccessFlags.ReadWrite);
            builder.UseTexture(displacementHandle, AccessFlags.ReadWrite);
            builder.UseTexture(derivativesHandle, AccessFlags.ReadWrite);
            builder.UseTexture(slopeMomentsHandle, AccessFlags.ReadWrite);
            builder.UseTexture(orbitalHandle, AccessFlags.ReadWrite);
            if (job.RunBuoyancyProbes)
            {
                builder.UseBuffer(buoyancyReqHandle, AccessFlags.Read);
                builder.UseBuffer(buoyancyHandle, AccessFlags.Write);
            }

            builder.AllowPassCulling(false);
            if (enableAsyncCompute && SystemInfo.supportsAsyncCompute)
                builder.EnableAsyncCompute(true);

            builder.SetRenderFunc(s_ExecuteOceanFftPass);
        }

        /// <summary>
        /// Records the deferred <c>Ocean.BuoyancyReadback</c> request AFTER <c>ForwardRefractionPass</c>
        /// (at the end of the RenderGraph) so Graphics never stalls early on Async Compute before refraction.
        /// </summary>
        internal static void RecordBuoyancyReadbackPass(
            RenderGraph renderGraph,
            BufferHandle buoyancyHandle)
        {
            if (s_PendingBuoyancySlot < 0)
                return;

            int slot = s_PendingBuoyancySlot;
            s_PendingBuoyancySlot = -1;

            if (renderGraph == null || !buoyancyHandle.IsValid() || s_BuoyancyResultGpuBuffer == null || !s_BuoyancyRingAllocated)
                return;

            using var builder = renderGraph.AddUnsafePass<OceanBuoyancyReadbackPassData>(
                "Ocean.BuoyancyReadback",
                out var passData,
                s_OceanBuoyancyReadbackSampler);

            passData.BuoyancySlot = slot;
            passData.ProbeCount = s_PendingBuoyancyProbeCount;
            passData.FrameCount = s_PendingBuoyancyFrame;

            builder.UseBuffer(buoyancyHandle, AccessFlags.Read);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(s_ExecuteBuoyancyReadbackPass);
        }

        private static void ExecuteOceanFftPass(OceanFftPassData data, ComputeGraphContext ctx)
        {
            var cmd = ctx.cmd;
            ComputeShader cs = data.Compute;
            PendingGraphJob job = data.Job;

            s_GridIntScratch[0] = job.Resolution;
            s_GridIntScratch[1] = job.Log2N;
            s_GridIntScratch[2] = job.CascadeCount;
            s_GridIntScratch[3] = job.SpectrumSeed;
            cmd.SetComputeIntParams(cs, GridId, s_GridIntScratch);
            cmd.SetComputeVectorParam(cs, PatchSizesId, job.PatchSizes);
            cmd.SetComputeVectorParam(cs, CutoffLowId, job.CutoffLow);
            cmd.SetComputeVectorParam(cs, CutoffHighId, job.CutoffHigh);
            cmd.SetComputeVectorParam(cs, WindParamsId, job.WindParams);
            cmd.SetComputeVectorParam(cs, SpectrumParamsId, job.SpectrumParams);

            if (job.NeedRebuildH0)
            {
                cmd.SetComputeTextureParam(cs, data.InitKernel, H0SpectrumId, data.H0Spectrum);
                cmd.DispatchCompute(cs, data.InitKernel, job.Groups8, job.Groups8, job.CascadeCount);
            }

            if (job.NeedRebuildH0B && job.DualSpectrumEnabled)
            {
                s_GridIntScratch[3] = job.SpectrumSeedB;
                cmd.SetComputeIntParams(cs, GridId, s_GridIntScratch);
                cmd.SetComputeVectorParam(cs, WindParamsId, job.WindParamsB);
                cmd.SetComputeVectorParam(cs, SpectrumParamsId, job.SpectrumParamsB);
                cmd.SetComputeTextureParam(cs, data.InitKernel, H0SpectrumId, data.H0SpectrumB);
                cmd.DispatchCompute(cs, data.InitKernel, job.Groups8, job.Groups8, job.CascadeCount);
            }

            // 1. Time evolve spectrum (with optional phase-continuous Dual-H0 cross-fade) + pack 8 real spatial fields
            cmd.SetComputeVectorParam(cs, TimeParamsId, job.TimeParams);
            cmd.SetComputeVectorParam(cs, FoamParamsId, job.FoamParams);
            cmd.SetComputeVectorParam(cs, BlendParamsId, job.BlendParams);
            cmd.SetComputeTextureParam(cs, data.EvolveKernel, H0SpectrumId, data.H0Spectrum);
            cmd.SetComputeTextureParam(cs, data.EvolveKernel, H0SpectrumBId, data.H0SpectrumB);
            cmd.SetComputeTextureParam(cs, data.EvolveKernel, SpectrumAId, data.SpectrumA);
            cmd.SetComputeTextureParam(cs, data.EvolveKernel, SpectrumBId, data.SpectrumB);
            cmd.DispatchCompute(cs, data.EvolveKernel, job.Groups8, job.Groups8, job.CascadeCount);

            // 2. Full in-LDS Stockham radix-2 Horizontal IFFT
            cmd.SetComputeTextureParam(cs, data.FftHorizKernel, SpectrumAId, data.SpectrumA);
            cmd.SetComputeTextureParam(cs, data.FftHorizKernel, SpectrumBId, data.SpectrumB);
            cmd.SetComputeTextureParam(cs, data.FftHorizKernel, TempAId, data.TempA);
            cmd.SetComputeTextureParam(cs, data.FftHorizKernel, TempBId, data.TempB);
            cmd.DispatchCompute(cs, data.FftHorizKernel, 1, job.Resolution, job.CascadeCount);

            // 2b. Zero-VRAM periodic 9-tap downwind-biased spatial foam diffusion (reuses dead SpectrumA)
            cmd.SetComputeVectorParam(cs, WindParamsId, Vector4.Lerp(job.WindParams, job.WindParamsB, job.BlendParams.x));
            cmd.SetComputeTextureParam(cs, data.DiffuseFoamKernel, DisplacementOutId, data.DisplacementArray, 0);
            cmd.SetComputeTextureParam(cs, data.DiffuseFoamKernel, SpectrumAId, data.SpectrumA);
            cmd.DispatchCompute(cs, data.DiffuseFoamKernel, job.Groups8, job.Groups8, job.CascadeCount);

            // 3. Full in-LDS Stockham radix-2 Vertical IFFT + sign shift + Jacobian + diffused temporal foam + LEADR moments (mip 0)
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, TempAId, data.TempA);
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, TempBId, data.TempB);
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, SpectrumAId, data.SpectrumA);
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, DisplacementOutId, data.DisplacementArray, 0);
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, DerivativesOutId, data.DerivativesArray, 0);
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, SlopeMomentsOutId, data.SlopeMomentsArray, 0);
            cmd.SetComputeTextureParam(cs, data.FftVertKernel, OrbitalOutId, data.OrbitalArray);
            cmd.DispatchCompute(cs, data.FftVertKernel, job.Resolution, 1, job.CascadeCount);

            // 3b. Generate complete Mip Chain for Displacement, Derivatives, and LEADR Slope Moments (Async Compute)
            if (data.DownsampleMipsKernel >= 0)
            {
                int dstRes = job.Resolution >> 1;
                for (int mip = 1; mip <= job.Log2N && dstRes >= 1; mip++, dstRes >>= 1)
                {
                    s_MipParamsScratch[0] = dstRes;
                    s_MipParamsScratch[1] = dstRes;
                    s_MipParamsScratch[2] = job.CascadeCount;
                    s_MipParamsScratch[3] = mip - 1;
                    cmd.SetComputeIntParams(cs, MipParamsId, s_MipParamsScratch);
                    cmd.SetComputeTextureParam(cs, data.DownsampleMipsKernel, DispMipSrcId, data.DisplacementArray, mip - 1);
                    cmd.SetComputeTextureParam(cs, data.DownsampleMipsKernel, DispMipDstId, data.DisplacementArray, mip);
                    cmd.SetComputeTextureParam(cs, data.DownsampleMipsKernel, DerivMipSrcId, data.DerivativesArray, mip - 1);
                    cmd.SetComputeTextureParam(cs, data.DownsampleMipsKernel, DerivMipDstId, data.DerivativesArray, mip);
                    cmd.SetComputeTextureParam(cs, data.DownsampleMipsKernel, MomentsMipSrcId, data.SlopeMomentsArray, mip - 1);
                    cmd.SetComputeTextureParam(cs, data.DownsampleMipsKernel, MomentsMipDstId, data.SlopeMomentsArray, mip);
                    int groups = (dstRes + 7) / 8;
                    cmd.DispatchCompute(cs, data.DownsampleMipsKernel, groups, groups, job.CascadeCount);
                }
            }

            // 4. WaveWorks P1: On-demand GPU buoyancy probe sampling (256 probes x 16 B = 4 KB, 3-iter Lagrangian inversion)
            if (job.RunBuoyancyProbes && job.ActiveProbeCount > 0 && data.BuoyancyKernel >= 0
                && data.BuoyancyRequestBuffer.IsValid() && data.BuoyancyResultBuffer.IsValid())
            {
                s_ProbeParamsScratch[0] = job.ActiveProbeCount;
                s_ProbeParamsScratch[1] = job.CascadeCount;
                s_ProbeParamsScratch[2] = 0;
                s_ProbeParamsScratch[3] = 0;
                cmd.SetComputeIntParams(cs, BuoyancyProbeParamsId, s_ProbeParamsScratch);
                cmd.SetComputeTextureParam(cs, data.BuoyancyKernel, DisplacementOutId, data.DisplacementArray, 0);
                cmd.SetComputeTextureParam(cs, data.BuoyancyKernel, DerivativesOutId, data.DerivativesArray, 0);
                cmd.SetComputeBufferParam(cs, data.BuoyancyKernel, BuoyancyProbeRequestsId, data.BuoyancyRequestBuffer);
                cmd.SetComputeBufferParam(cs, data.BuoyancyKernel, BuoyancyProbeResultsId, data.BuoyancyResultBuffer);
                int groups = (job.ActiveProbeCount + 63) / 64;
                cmd.DispatchCompute(cs, data.BuoyancyKernel, groups, 1, 1);
            }
        }

        private static void ExecuteBuoyancyReadbackPass(OceanBuoyancyReadbackPassData data, UnsafeGraphContext ctx)
        {
            int slot = data.BuoyancySlot;
            if (slot < 0 || slot >= BuoyancyRingDepth || !s_BuoyancyRingAllocated || s_BuoyancyResultGpuBuffer == null || s_BuoyancySlotInFlight[slot])
                return;

            s_BuoyancySlotInFlight[slot] = true;
            s_SlotProbeCount[slot] = data.ProbeCount;
            s_NextBuoyancyWriteSlot = (slot + 1) % BuoyancyRingDepth;
            s_LastBuoyancyReadbackFrame = data.FrameCount;

            var nativeCmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
            nativeCmd.RequestAsyncReadbackIntoNativeArray(
                ref s_BuoyancyRing[slot],
                s_BuoyancyResultGpuBuffer,
                s_BuoyancyCallbacks[slot]);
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

            cmd.SetGlobalVector(GlobalSwellShelterId, settings.SwellShelterParams);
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

            bool freezeForFrameDebugger = !overrideDeltaTime.HasValue && IsFrameDebuggerFrozen;

            // Advance monotonic simulation clock once per rendered frame (works in Play Mode & Edit Mode)
            float dt = 0.0f;
            bool shouldDispatch = false;
            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 0.0f, MaxFrameDeltaSeconds);
                s_SimTime += dt * Mathf.Max(settings.timeScale, 0.0f);
                shouldDispatch = true;
            }
            else if (!freezeForFrameDebugger)
            {
                dt = AdvanceClockOncePerFrame(settings.timeScale, out shouldDispatch);
            }

            int specHash = s_LastSpectrumHash;
            bool needRebuildH0 = false;
            if (!freezeForFrameDebugger)
            {
                specHash = ComputeSpectrumHash(
                    resolution, cascadeCount, settings.spectrumSeed,
                    patchSizes, windDir, windSpeed,
                    settings.fetchKilometers, settings.waterDepthMeters,
                    settings.swell, settings.spreadBlend, settings.amplitudeScale);

                needRebuildH0 = !s_HasValidH0 || specHash != s_LastSpectrumHash;
            }

            ComputeEffectiveStormState(settings, windSpeed, out float stormIntensity, out float effectiveDecayRate);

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
                        effectiveDecayRate, 1.0f, s_HasValidFoamHistory ? 0.0f : 1.0f, stormIntensity));
                    cmd.SetComputeVectorParam(s_Compute, BlendParamsId, new Vector4(
                        0.0f, 0.0f, ConsumeOrbitalStep(needRebuildH0), Mathf.Max(settings.foamDissipationSpeed, 0.0f) * 18.0f));

                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, H0SpectrumId, s_H0Spectrum);
                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, H0SpectrumBId, s_H0Spectrum);
                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, SpectrumAId, s_SpectrumA);
                    cmd.SetComputeTextureParam(s_Compute, s_EvolveKernel, SpectrumBId, s_SpectrumB);
                    cmd.DispatchCompute(s_Compute, s_EvolveKernel, groups8, groups8, cascadeCount);

                    // 2. Full in-LDS Stockham radix-2 Horizontal IFFT (1 dispatch for all cascades)
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, SpectrumAId, s_SpectrumA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, SpectrumBId, s_SpectrumB);
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, TempAId, s_TempA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftHorizKernel, TempBId, s_TempB);
                    cmd.DispatchCompute(s_Compute, s_FftHorizKernel, 1, resolution, cascadeCount);

                    // 2b. Zero-VRAM periodic 9-tap downwind-biased spatial foam diffusion (reuses dead SpectrumA)
                    cmd.SetComputeTextureParam(s_Compute, s_DiffuseFoamKernel, DisplacementOutId, s_DisplacementArray, 0);
                    cmd.SetComputeTextureParam(s_Compute, s_DiffuseFoamKernel, SpectrumAId, s_SpectrumA);
                    cmd.DispatchCompute(s_Compute, s_DiffuseFoamKernel, groups8, groups8, cascadeCount);

                    // 3. Full in-LDS Stockham radix-2 Vertical IFFT + sign shift + Jacobian + diffused temporal foam + LEADR moments
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, TempAId, s_TempA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, TempBId, s_TempB);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, SpectrumAId, s_SpectrumA);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, DisplacementOutId, s_DisplacementArray, 0);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, DerivativesOutId, s_DerivativesArray, 0);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, SlopeMomentsOutId, s_SlopeMomentsArray, 0);
                    cmd.SetComputeTextureParam(s_Compute, s_FftVertKernel, OrbitalOutId, s_OrbitalArray);
                    cmd.DispatchCompute(s_Compute, s_FftVertKernel, resolution, 1, cascadeCount);

                    // 3b. Generate complete Mip Chain for Displacement, Derivatives, and LEADR Slope Moments
                    if (s_DownsampleMipsKernel >= 0)
                    {
                        int dstRes = resolution >> 1;
                        for (int mip = 1; mip <= log2N && dstRes >= 1; mip++, dstRes >>= 1)
                        {
                            s_MipParamsScratch[0] = dstRes;
                            s_MipParamsScratch[1] = dstRes;
                            s_MipParamsScratch[2] = cascadeCount;
                            s_MipParamsScratch[3] = mip - 1;
                            cmd.SetComputeIntParams(s_Compute, MipParamsId, s_MipParamsScratch);
                            cmd.SetComputeTextureParam(s_Compute, s_DownsampleMipsKernel, DispMipSrcId, s_DisplacementArray, mip - 1);
                            cmd.SetComputeTextureParam(s_Compute, s_DownsampleMipsKernel, DispMipDstId, s_DisplacementArray, mip);
                            cmd.SetComputeTextureParam(s_Compute, s_DownsampleMipsKernel, DerivMipSrcId, s_DerivativesArray, mip - 1);
                            cmd.SetComputeTextureParam(s_Compute, s_DownsampleMipsKernel, DerivMipDstId, s_DerivativesArray, mip);
                            cmd.SetComputeTextureParam(s_Compute, s_DownsampleMipsKernel, MomentsMipSrcId, s_SlopeMomentsArray, mip - 1);
                            cmd.SetComputeTextureParam(s_Compute, s_DownsampleMipsKernel, MomentsMipDstId, s_SlopeMomentsArray, mip);
                            int groups = (dstRes + 7) / 8;
                            cmd.DispatchCompute(s_Compute, s_DownsampleMipsKernel, groups, groups, cascadeCount);
                        }
                    }

                    // 4. WaveWorks P1: On-demand GPU buoyancy probes (256 x 16 B = 4 KB readback, 3-iter Lagrangian inversion)
                    if (settings.enableBuoyancyReadback && s_BuoyancyKernel >= 0 && (s_AllocatedProbeCount > 0 || VividOceanBuoyancyBody.HasActiveBodies))
                    {
                        GatherBodyBuoyancyProbes(windSpeed);
                        if (s_HighWaterProbeCount > 0)
                        {
                            EnqueueBuoyancyReadback(
                                cmd,
                                cascadeCount,
                                s_HighWaterProbeCount,
                                Mathf.Clamp(settings.buoyancyReadbackInterval, 1, 4),
                                forceImmediate: overrideDeltaTime.HasValue || !s_HasCpuBuoyancyData);
                        }
                    }

                    s_HasValidFoamHistory = true;
                }
            }

            // Publish global FFT cascade contract to Ocean.shader / VividOceanSampling.hlsl
            cmd.SetGlobalTexture(GlobalDisplacementArrayId, s_DisplacementArray);
            cmd.SetGlobalTexture(GlobalDerivativesArrayId, s_DerivativesArray);
            cmd.SetGlobalTexture(GlobalSlopeMomentsArrayId, s_SlopeMomentsArray);
            cmd.SetGlobalTexture(GlobalOrbitalArrayId, s_OrbitalArray);
            cmd.SetGlobalTexture(GlobalWhitecapMaskMapId, ResolveWhitecapMaskOrFallback());
            cmd.SetGlobalFloat(GlobalSimTimeId, s_SimTime);
            cmd.SetGlobalVector(GlobalCascadePatchSizesId, patchSizes);
            cmd.SetGlobalVector(GlobalCascadeParamsId, new Vector4(
                settings.choppiness,
                cascadeCount,
                windSpeed,
                settings.foamScale));
            cmd.SetGlobalVector(GlobalStormParamsId, new Vector4(
                stormIntensity,
                Mathf.Clamp(settings.stormCrestJadeGlow, 0.0f, 2.0f),
                settings.amplitudeScale,
                0.0f));
            cmd.SetKeyword(s_FftKeyword, true);
            s_IsActiveThisFrame = true;
        }

        private static void ComputeEffectiveStormState(
            VividOceanSpectrumSettings settings,
            float windSpeed,
            out float stormIntensity,
            out float effectiveDecayRate)
        {
            float autoStorm = settings.autoStormFromWind
                ? Mathf.SmoothStep(0.0f, 1.0f, Mathf.InverseLerp(15.0f, 25.0f, windSpeed))
                : 0.0f;
            stormIntensity = Mathf.Clamp(Mathf.Max(settings.stormIntensity, autoStorm), 0.0f, 1.5f);
            float stormBlend = Mathf.Clamp01(stormIntensity);
            effectiveDecayRate = Mathf.Lerp(
                settings.foamDecayRate,
                Mathf.Min(settings.foamDecayRate, settings.stormFoamDecayRate),
                stormBlend);
        }

        private static Texture2D ResolveWhitecapMaskOrFallback()
        {
            if (s_WhitecapMaskTexture == null)
                s_WhitecapMaskTexture = VividOceanResources.ResolveOceanWhitecapMaskTexture();
            return s_WhitecapMaskTexture != null ? s_WhitecapMaskTexture : Texture2D.whiteTexture;
        }

        private static void PublishInactive(CommandBuffer cmd)
        {
            s_IsActiveThisFrame = false;
            s_LastStepDeltaSeconds = 0.0f;
            cmd.SetGlobalTexture(GlobalWhitecapMaskMapId, ResolveWhitecapMaskOrFallback());
            cmd.SetGlobalFloat(GlobalSimTimeId, 0.0f);
            cmd.SetGlobalVector(GlobalStormParamsId, Vector4.zero);
            cmd.SetGlobalVector(GlobalSwellShelterId, Vector4.zero);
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

        // Inverse simulated step between the FFT evaluation held in s_OrbitalArray and the one about
        // to be dispatched. Zero restarts the orbital velocity: there is no comparable previous field
        // after allocation or a spectrum rebuild, and a paused or very long step cannot resolve waves.
        private static float ConsumeOrbitalStep(bool spectrumRebuilt)
        {
            const float MaxOrbitalStepSeconds = 0.25f;
            float step = s_SimTime - s_OrbitalSimTime;
            float inverse = s_HasOrbitalState && !spectrumRebuilt && step > 1e-5f && step <= MaxOrbitalStepSeconds
                ? 1.0f / step
                : 0.0f;
            s_OrbitalSimTime = s_SimTime;
            s_HasOrbitalState = true;
            return inverse;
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
                && s_H0Spectrum != null && s_H0SpectrumRTH != null
                && s_SpectrumA != null && s_SpectrumARTH != null
                && s_SpectrumB != null && s_SpectrumBRTH != null
                && s_TempA != null && s_TempARTH != null
                && s_TempB != null && s_TempBRTH != null
                && s_DisplacementArray != null && s_DisplacementRTH != null
                && s_DerivativesArray != null && s_DerivativesRTH != null
                && s_SlopeMomentsArray != null && s_SlopeMomentsRTH != null
                && s_OrbitalArray != null && s_OrbitalRTH != null)
            {
                return;
            }

            DestroyRT(ref s_H0Spectrum, ref s_H0SpectrumRTH);
            DestroyRT(ref s_H0SpectrumB, ref s_H0SpectrumBRTH);
            DestroyRT(ref s_SpectrumA, ref s_SpectrumARTH);
            DestroyRT(ref s_SpectrumB, ref s_SpectrumBRTH);
            DestroyRT(ref s_TempA, ref s_TempARTH);
            DestroyRT(ref s_TempB, ref s_TempBRTH);
            DestroyRT(ref s_DisplacementArray, ref s_DisplacementRTH);
            DestroyRT(ref s_DerivativesArray, ref s_DerivativesRTH);
            DestroyRT(ref s_SlopeMomentsArray, ref s_SlopeMomentsRTH);
            DestroyRT(ref s_OrbitalArray, ref s_OrbitalRTH);

            // Float32 for spectral/FFT working buffers ensures zero half-precision butterfly drift
            s_H0Spectrum = CreateArrayRT("VividOcean_H0Spectrum", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, useMipMap: false, anisoLevel: 0);
            s_SpectrumA = CreateArrayRT("VividOcean_SpectrumA", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, useMipMap: false, anisoLevel: 0);
            s_SpectrumB = CreateArrayRT("VividOcean_SpectrumB", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, useMipMap: false, anisoLevel: 0);
            s_TempA = CreateArrayRT("VividOcean_FftTempA", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, useMipMap: false, anisoLevel: 0);
            s_TempB = CreateArrayRT("VividOcean_FftTempB", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, useMipMap: false, anisoLevel: 0);

            // Half16 repeat + trilinear + Aniso 8x + full Mip Chain for WaveWorks-grade grazing-angle anti-aliasing & LEADR moments
            s_DisplacementArray = CreateArrayRT("VividOcean_DisplacementArray", resolution, cascadeCount, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Trilinear, useMipMap: true, anisoLevel: 8);
            s_DerivativesArray = CreateArrayRT("VividOcean_DerivativesArray", resolution, cascadeCount, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Trilinear, useMipMap: true, anisoLevel: 8);
            s_SlopeMomentsArray = CreateArrayRT("VividOcean_SlopeMomentsArray", resolution, cascadeCount, GraphicsFormat.R16G16B16A16_SFloat, FilterMode.Trilinear, useMipMap: true, anisoLevel: 8);
            // Float32 excursion state keeps the per-frame velocity difference above half-precision noise.
            s_OrbitalArray = CreateArrayRT("VividOcean_OrbitalArray", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Bilinear, useMipMap: false, anisoLevel: 0);

            s_H0SpectrumRTH = RTHandles.Alloc(s_H0Spectrum);
            s_SpectrumARTH = RTHandles.Alloc(s_SpectrumA);
            s_SpectrumBRTH = RTHandles.Alloc(s_SpectrumB);
            s_TempARTH = RTHandles.Alloc(s_TempA);
            s_TempBRTH = RTHandles.Alloc(s_TempB);
            s_DisplacementRTH = RTHandles.Alloc(s_DisplacementArray);
            s_DerivativesRTH = RTHandles.Alloc(s_DerivativesArray);
            s_SlopeMomentsRTH = RTHandles.Alloc(s_SlopeMomentsArray);
            s_OrbitalRTH = RTHandles.Alloc(s_OrbitalArray);

            s_AllocatedResolution = resolution;
            s_AllocatedCascadeCount = cascadeCount;
            s_HasValidH0 = false;
            s_HasValidH0B = false;
            s_HasValidFoamHistory = false;
            s_HasOrbitalState = false;
        }

        private static void EnsureSecondaryH0Texture(int resolution, int cascadeCount)
        {
            if (s_H0SpectrumB != null && s_H0SpectrumBRTH != null
                && s_H0SpectrumB.width == resolution
                && s_H0SpectrumB.volumeDepth == cascadeCount)
            {
                return;
            }

            DestroyRT(ref s_H0SpectrumB, ref s_H0SpectrumBRTH);
            s_H0SpectrumB = CreateArrayRT("VividOcean_H0SpectrumB", resolution, cascadeCount, GraphicsFormat.R32G32B32A32_SFloat, FilterMode.Point, useMipMap: false, anisoLevel: 0);
            s_H0SpectrumBRTH = RTHandles.Alloc(s_H0SpectrumB);
            s_HasValidH0B = false;
        }

        private static Vector2 AzimuthDegreesToDirXZ(float azimuthDeg)
        {
            float rad = azimuthDeg * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(rad), Mathf.Cos(rad));
        }

        private static RenderTexture CreateArrayRT(
            string name,
            int resolution,
            int slices,
            GraphicsFormat format,
            FilterMode filterMode,
            bool useMipMap,
            int anisoLevel)
        {
            var desc = new RenderTextureDescriptor(resolution, resolution, format, 0)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = slices,
                enableRandomWrite = true,
                useMipMap = useMipMap,
                autoGenerateMips = false,
                msaaSamples = 1,
                sRGB = false
            };

            var rt = new RenderTexture(desc)
            {
                name = name,
                filterMode = filterMode,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = anisoLevel,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        private static void DestroyRT(ref RenderTexture rt, ref RTHandle rth)
        {
            if (rth != null)
            {
                rth.Release();
                rth = null;
            }

            if (rt != null)
            {
                rt.Release();
                CoreUtils.Destroy(rt);
                rt = null;
            }
        }

        // ====================================================================
        // WaveWorks P1: Zero-GC On-Demand 4 KB GPU Buoyancy Probe Ring Buffer
        // ====================================================================

        /// <summary>
        /// Reserves a contiguous block of GPU buoyancy probe slots (0 B GC).
        /// Returns the base slot index, or -1 if the 256-probe pool is exhausted.
        /// </summary>
        public static int AcquireBuoyancyProbeBlock(int count)
        {
            if (count <= 0 || count > MaxBuoyancyProbes)
                return -1;

            int runStart = -1;
            int runLen = 0;
            for (int i = 0; i < MaxBuoyancyProbes; i++)
            {
                if (!s_ProbeAllocated[i])
                {
                    if (runStart < 0)
                        runStart = i;
                    runLen++;
                    if (runLen == count)
                    {
                        for (int j = runStart; j < runStart + count; j++)
                            s_ProbeAllocated[j] = true;
                        s_AllocatedProbeCount += count;
                        if (runStart + count > s_HighWaterProbeCount)
                            s_HighWaterProbeCount = runStart + count;
                        return runStart;
                    }
                }
                else
                {
                    runStart = -1;
                    runLen = 0;
                }
            }

            return -1;
        }

        /// <summary>
        /// Releases a previously acquired contiguous block of GPU buoyancy probe slots (0 B GC).
        /// </summary>
        public static void ReleaseBuoyancyProbeBlock(int baseIndex, int count)
        {
            if (baseIndex < 0 || count <= 0)
                return;

            int end = Mathf.Min(baseIndex + count, MaxBuoyancyProbes);
            for (int i = baseIndex; i < end; i++)
            {
                if (s_ProbeAllocated[i])
                {
                    s_ProbeAllocated[i] = false;
                    if (s_AllocatedProbeCount > 0)
                        s_AllocatedProbeCount--;
                }
            }

            // Recompute tight active prefix length so Compute only dispatches active probes
            int newHigh = 0;
            for (int i = MaxBuoyancyProbes - 1; i >= 0; i--)
            {
                if (s_ProbeAllocated[i])
                {
                    newHigh = i + 1;
                    break;
                }
            }
            s_HighWaterProbeCount = newHigh;
        }

        /// <summary>
        /// Updates the world-space XZ query coordinates and wave scale parameters for a registered probe slot (0 B GC).
        /// </summary>
        public static void SetBuoyancyProbeQuery(
            int probeIndex,
            float worldX,
            float worldZ,
            float effectiveWaveHeightScale,
            float waveChopScale)
        {
            if (probeIndex < 0 || probeIndex >= MaxBuoyancyProbes)
                return;

            EnsureBuoyancyReadbackResources();
            s_CpuProbeRequests[probeIndex] = new OceanBuoyancyProbeRequest
            {
                WorldX = worldX,
                WorldZ = worldZ,
                WaveHeightScale = Mathf.Max(effectiveWaveHeightScale, 0.0f),
                WaveChopScale = Mathf.Max(waveChopScale, 0.0f)
            };
            s_ProbeLastQueryX[probeIndex] = worldX;
            s_ProbeLastQueryZ[probeIndex] = worldZ;
        }

        /// <summary>
        /// Zero-GC O(1) lookup of the latest GPU-solved centimeter-accurate ocean surface height,
        /// horizontal orbital surge, analytical choppy normal, breaking foam, and Lagrangian
        /// inverse-displacement convergence residual for a registered probe slot.
        /// </summary>
        public static bool TryGetBuoyancyProbeResult(
            int probeIndex,
            float seaLevelY,
            out Vector3 surfacePointWS,
            out Vector3 surfaceNormalWS,
            out float foam,
            out float convergenceErrorMeters)
        {
            if (!HasCpuBuoyancyData
                || probeIndex < 0
                || probeIndex >= s_ReadableProbeCount
                || !s_ProbeAllocated[probeIndex])
            {
                surfacePointWS = new Vector3(
                    probeIndex >= 0 && probeIndex < MaxBuoyancyProbes ? s_ProbeLastQueryX[probeIndex] : 0.0f,
                    seaLevelY,
                    probeIndex >= 0 && probeIndex < MaxBuoyancyProbes ? s_ProbeLastQueryZ[probeIndex] : 0.0f);
                surfaceNormalWS = Vector3.up;
                foam = 0.0f;
                convergenceErrorMeters = 0.0f;
                return false;
            }

            OceanBuoyancyProbeResult r = s_BuoyancyRing[s_ReadableBuoyancySlot][probeIndex];
            float dispX = Mathf.HalfToFloat(r.DispXHalf);
            float dispZ = Mathf.HalfToFloat(r.DispZHalf);
            float slopeX = Mathf.HalfToFloat(r.SlopeXHalf);
            float slopeZ = Mathf.HalfToFloat(r.SlopeZHalf);
            foam = Mathf.Clamp01(Mathf.HalfToFloat(r.FoamHalf));
            convergenceErrorMeters = Mathf.Max(Mathf.HalfToFloat(r.ResidualHalf), 0.0f);

            surfacePointWS = new Vector3(
                s_ProbeLastQueryX[probeIndex] + dispX,
                seaLevelY + r.HeightY,
                s_ProbeLastQueryZ[probeIndex] + dispZ);

            float invLen = 1.0f / Mathf.Sqrt(slopeX * slopeX + 1.0f + slopeZ * slopeZ);
            surfaceNormalWS = new Vector3(-slopeX * invLen, invLen, -slopeZ * invLen);
            return true;
        }

        private static void GatherBodyBuoyancyProbes(float windSpeed)
        {
            List<VividOceanBuoyancyBody> bodies = VividOceanBuoyancyBody.ActiveBodies;
            for (int i = 0; i < bodies.Count; i++)
            {
                VividOceanBuoyancyBody body = bodies[i];
                if (body != null && body.isActiveAndEnabled)
                    body.WriteBuoyancyProbes(windSpeed);
            }
        }

        private static void UploadActiveBuoyancyProbeRequests(int activeProbeCount)
        {
            if (activeProbeCount <= 0 || s_BuoyancyRequestGpuBuffer == null || !s_CpuProbeRequests.IsCreated)
                return;

            int count = Mathf.Min(activeProbeCount, MaxBuoyancyProbes);
            s_BuoyancyRequestGpuBuffer.SetData(s_CpuProbeRequests, 0, 0, count);
        }

        private static void EnsureBuoyancyReadbackResources()
        {
            if (s_BuoyancyRequestGpuBuffer == null)
            {
                s_BuoyancyRequestGpuBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    MaxBuoyancyProbes,
                    sizeof(float) * 4);
            }

            if (s_BuoyancyResultGpuBuffer == null)
            {
                s_BuoyancyResultGpuBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    MaxBuoyancyProbes,
                    sizeof(uint) * 4);
            }

            if (!s_CpuProbeRequests.IsCreated)
            {
                s_CpuProbeRequests = new NativeArray<OceanBuoyancyProbeRequest>(
                    MaxBuoyancyProbes,
                    Allocator.Persistent,
                    NativeArrayOptions.ClearMemory);
            }

            if (!s_BuoyancyRingAllocated)
            {
                for (int i = 0; i < BuoyancyRingDepth; i++)
                {
                    s_BuoyancyRing[i] = new NativeArray<OceanBuoyancyProbeResult>(MaxBuoyancyProbes, Allocator.Persistent, NativeArrayOptions.ClearMemory);
                    s_BuoyancySlotInFlight[i] = false;
                    s_SlotProbeCount[i] = 0;
                }
                s_BuoyancyRingAllocated = true;
                s_ReadableBuoyancySlot = -1;
                s_ReadableProbeCount = 0;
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
                    s_SlotProbeCount[i] = 0;
                }
                s_BuoyancyRingAllocated = false;
            }

            if (s_CpuProbeRequests.IsCreated)
                s_CpuProbeRequests.Dispose();

            if (s_BuoyancyRequestGpuBuffer != null)
            {
                s_BuoyancyRequestGpuBuffer.Release();
                s_BuoyancyRequestGpuBuffer = null;
            }

            if (s_BuoyancyResultGpuBuffer != null)
            {
                s_BuoyancyResultGpuBuffer.Release();
                s_BuoyancyResultGpuBuffer = null;
            }

            s_ReadableBuoyancySlot = -1;
            s_ReadableProbeCount = 0;
            s_NextBuoyancyWriteSlot = 0;
            s_HasCpuBuoyancyData = false;
            s_CompletedBuoyancyReadbacks = 0;
            s_LastBuoyancyReadbackFrame = -1;
            s_BuoyancyDispatchCounter = 0;
        }

        private static bool TrySelectBuoyancySlot(int intervalFrames, bool forceImmediate, out int targetSlot)
        {
            targetSlot = -1;
            EnsureBuoyancyReadbackResources();

            // Avoid enqueuing duplicate readbacks for the same Unity frame when multiple cameras render
            int frame = Time.frameCount;
            if (Application.isPlaying && frame == s_LastBuoyancyReadbackFrame)
                return false;

            // Cadence throttling (default every 2nd dispatch = 30 Hz @ 60 FPS; 4 KB transfer)
            s_BuoyancyDispatchCounter++;
            if (!forceImmediate && intervalFrames > 1 && (s_BuoyancyDispatchCounter % intervalFrames) != 0)
                return false;

            // Pick a free ring slot that is neither currently in-flight nor the active CPU-readable snapshot
            for (int attempt = 0; attempt < BuoyancyRingDepth; attempt++)
            {
                int candidate = (s_NextBuoyancyWriteSlot + attempt) % BuoyancyRingDepth;
                if (!s_BuoyancySlotInFlight[candidate] && candidate != s_ReadableBuoyancySlot)
                {
                    targetSlot = candidate;
                    return true;
                }
            }

            return false;
        }

        private static void EnqueueBuoyancyReadback(
            CommandBuffer cmd,
            int cascadeCount,
            int activeProbeCount,
            int intervalFrames,
            bool forceImmediate)
        {
            if (activeProbeCount <= 0 || !TrySelectBuoyancySlot(intervalFrames, forceImmediate, out int targetSlot))
                return;

            UploadActiveBuoyancyProbeRequests(activeProbeCount);

            int frame = Time.frameCount;
            s_ProbeParamsScratch[0] = activeProbeCount;
            s_ProbeParamsScratch[1] = cascadeCount;
            s_ProbeParamsScratch[2] = 0;
            s_ProbeParamsScratch[3] = 0;
            cmd.SetComputeIntParams(s_Compute, BuoyancyProbeParamsId, s_ProbeParamsScratch);
            cmd.SetComputeTextureParam(s_Compute, s_BuoyancyKernel, DisplacementOutId, s_DisplacementArray, 0);
            cmd.SetComputeTextureParam(s_Compute, s_BuoyancyKernel, DerivativesOutId, s_DerivativesArray, 0);
            cmd.SetComputeBufferParam(s_Compute, s_BuoyancyKernel, BuoyancyProbeRequestsId, s_BuoyancyRequestGpuBuffer);
            cmd.SetComputeBufferParam(s_Compute, s_BuoyancyKernel, BuoyancyProbeResultsId, s_BuoyancyResultGpuBuffer);
            int groups = (activeProbeCount + 63) / 64;
            cmd.DispatchCompute(s_Compute, s_BuoyancyKernel, groups, 1, 1);

            s_BuoyancySlotInFlight[targetSlot] = true;
            s_SlotProbeCount[targetSlot] = activeProbeCount;
            s_NextBuoyancyWriteSlot = (targetSlot + 1) % BuoyancyRingDepth;
            s_LastBuoyancyReadbackFrame = frame;

            cmd.RequestAsyncReadbackIntoNativeArray(
                ref s_BuoyancyRing[targetSlot],
                s_BuoyancyResultGpuBuffer,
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
            s_ReadableProbeCount = s_SlotProbeCount[slot];
            s_HasCpuBuoyancyData = true;
            s_CompletedBuoyancyReadbacks++;
        }

        /// <summary>
        /// Backward-compatible zero-GC CPU query: resolves the nearest registered GPU buoyancy probe
        /// within 6 m of <paramref name="worldPos"/>. For exact per-pontoon queries, prefer
        /// <see cref="AcquireBuoyancyProbeBlock"/> + <see cref="TryGetBuoyancyProbeResult"/>.
        /// </summary>
        public static bool TrySampleOceanSurface(
            Vector3 worldPos,
            float seaLevelY,
            float waveHeightScale,
            float waveChoppinessScale,
            out Vector3 surfacePointWS,
            out Vector3 surfaceNormalWS)
        {
            if (HasCpuBuoyancyData && s_ReadableProbeCount > 0)
            {
                int bestIdx = -1;
                float bestDistSq = 36.0f; // 6m matching tolerance
                for (int i = 0; i < s_ReadableProbeCount; i++)
                {
                    if (!s_ProbeAllocated[i])
                        continue;
                    float dx = worldPos.x - s_ProbeLastQueryX[i];
                    float dz = worldPos.z - s_ProbeLastQueryZ[i];
                    float dSq = dx * dx + dz * dz;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        bestIdx = i;
                    }
                }

                if (bestIdx >= 0 && TryGetBuoyancyProbeResult(bestIdx, seaLevelY, out surfacePointWS, out surfaceNormalWS, out _, out _))
                    return true;
            }

            surfacePointWS = new Vector3(worldPos.x, seaLevelY, worldPos.z);
            surfaceNormalWS = Vector3.up;
            return false;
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
    }
}
