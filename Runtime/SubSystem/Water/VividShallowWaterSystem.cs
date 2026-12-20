using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Runtime
{
    /// <summary>
    /// Owns and dispatches VividRP's zero-GC GPU Compute 2D Shallow Water Wave Simulation:
    ///   - Ping-pong RGBAHalf state heightfields (height, vertical velocity, foam, obstacle mask)
    ///   - Integer-texel domain scrolling (supports fixed pools and camera-following rivers/puddles)
    ///   - 9-point isotropic Laplacian with CFL-safe substepping & PML absorbing boundaries
    ///   - Swept-capsule moving disturber V-wakes, entry splashes, and static obstacle wave reflection
    ///   - Publishes global shader bindings (<c>_VividShallowWaterField</c>, <c>_VividShallowWaterBounds</c>,
    ///     <c>_VividShallowWaterParams</c>, <c>_VividShallowWaterTexel</c>, and keyword
    ///     <c>VIVID_SHALLOW_WATER_GLOBAL_FIELD</c>) consumed by <c>ShallowWater.shader</c>.
    /// </summary>
    public static class VividShallowWaterSystem
    {
        public const int MaxDisturbers = 32;

        private const int GroupSize = 8;
        private const float MaxFrameDeltaSeconds = 0.05f;
        private const string GlobalFieldKeywordName = "VIVID_SHALLOW_WATER_GLOBAL_FIELD";

        private static readonly ProfilingSampler s_SimSampler = new("ShallowWater.Simulate2D");

        // Compute shader parameter IDs
        private static readonly int DisturbersId = Shader.PropertyToID("_SWDisturbers");
        private static readonly int PrevStateId = Shader.PropertyToID("_SWPrevState");
        private static readonly int NextStateId = Shader.PropertyToID("_SWNextState");
        private static readonly int OutputFieldId = Shader.PropertyToID("_SWOutputField");
        private static readonly int GridParamsId = Shader.PropertyToID("_SWGridParams");
        private static readonly int ScrollShiftId = Shader.PropertyToID("_SWScrollShift");
        private static readonly int DomainBoundsId = Shader.PropertyToID("_SWDomainBounds");
        private static readonly int SimParamsId = Shader.PropertyToID("_SWSimParams");
        private static readonly int RainParamsId = Shader.PropertyToID("_SWRainParams");
        private static readonly int SdfParamsId = Shader.PropertyToID("_SWSdfParams");
        private static readonly int SdfExtraId = Shader.PropertyToID("_SWSdfExtra");

        // Coastal Ocean Scattered-Wave Coupling IDs (Path B2)
        private static readonly int ShoreFieldMapId = Shader.PropertyToID("_SWShoreFieldMap");
        private static readonly int ShoreHeightMapId = Shader.PropertyToID("_SWShoreHeightMap");
        private static readonly int ShoreSmoothDepthMapId = Shader.PropertyToID("_SWShoreSmoothDepthMap");
        private static readonly int OceanOrbitalArrayId = Shader.PropertyToID("_SWOceanOrbitalArray");
        private static readonly int ShoreFieldParamsId = Shader.PropertyToID("_SWShoreFieldParams");
        private static readonly int CoastalParamsId = Shader.PropertyToID("_SWCoastalParams");
        private static readonly int CoastalExtraId = Shader.PropertyToID("_SWCoastalExtra");
        private static readonly int OceanCascadePatchSizesId = Shader.PropertyToID("_SWOceanCascadePatchSizes");
        private static readonly int OceanCascadeParamsId = Shader.PropertyToID("_SWOceanCascadeParams");
        private static readonly int ShoreDepthAttenParamsId = Shader.PropertyToID("_SWShoreDepthAttenParams");
        private static readonly int OceanSwellShelterId = Shader.PropertyToID("_SWOceanSwellShelter");

        // Unified Async Compute Coastal Foam IDs (Path B3)
        private static readonly int OceanDisplacementArrayId = Shader.PropertyToID("_SWOceanDisplacementArray");
        private static readonly int RockRunoffMapId = Shader.PropertyToID("_SWRockRunoffMap");
        private static readonly int BakedFieldReadId = Shader.PropertyToID("_SWBakedFieldRead");
        private static readonly int CoastalFoamPrevId = Shader.PropertyToID("_SWCoastalFoamPrev");
        private static readonly int CoastalFoamNextId = Shader.PropertyToID("_SWCoastalFoamNext");
        private static readonly int CoastalFoamPrevBoundsId = Shader.PropertyToID("_SWCoastalFoamPrevBounds");
        private static readonly int RockRunoffGridId = Shader.PropertyToID("_SWRockRunoffGrid");
        private static readonly int CoastalFoamParams0Id = Shader.PropertyToID("_SWCoastalFoamParams0");
        private static readonly int CoastalFoamParams1Id = Shader.PropertyToID("_SWCoastalFoamParams1");
        private static readonly int CoastalFoamParams2Id = Shader.PropertyToID("_SWCoastalFoamParams2");
        private static readonly int CoastalFoamParams3Id = Shader.PropertyToID("_SWCoastalFoamParams3");
        private static readonly int CoastalFoamParams4Id = Shader.PropertyToID("_SWCoastalFoamParams4");
        private static readonly int CoastalFoamParams5Id = Shader.PropertyToID("_SWCoastalFoamParams5");
        private static readonly int CoastalFoamParams6Id = Shader.PropertyToID("_SWCoastalFoamParams6");

        // Global Ocean shore-foam contract published directly from Async Compute CoastalFoam (retires 768x768 Graphics pass)
        private static readonly int GlobalShoreFoamHistoryId = Shader.PropertyToID("_VividOceanShoreFoamHistory");
        private static readonly int GlobalShoreFoamGridId = Shader.PropertyToID("_VividOceanShoreFoamGrid");

        // Ocean material property IDs mirrored into StepCoastalFoamCS (0 B GC)
        private static readonly int MatWaveHeightScaleId = Shader.PropertyToID("_WaveHeightScale");
        private static readonly int MatWindCouplingId = Shader.PropertyToID("_WindCoupling");
        private static readonly int MatShoreSurfIntensityId = Shader.PropertyToID("_ShoreSurfIntensity");
        private static readonly int MatShoreFoamHalfLifeId = Shader.PropertyToID("_ShoreFoamHalfLife");
        private static readonly int MatShoreFoamFlowSpeedId = Shader.PropertyToID("_ShoreFoamFlowSpeed");
        private static readonly int MatRockCrashWashId = Shader.PropertyToID("_RockCrashWashIntensity");
        private static readonly int MatShoreWetHeightId = Shader.PropertyToID("_ShoreWetHeight");
        private static readonly int MatShoalingDepthId = Shader.PropertyToID("_ShoalingDepth");
        private static readonly int MatCoastalRefractionId = Shader.PropertyToID("_CoastalRefractionStrength");
        private static readonly int MatCoastalBreakerAmpId = Shader.PropertyToID("_CoastalBreakerAmplitude");
        private static readonly int MatCoastalBreakerWavelengthId = Shader.PropertyToID("_CoastalBreakerWavelength");
        private static readonly int MatShoreFoamModeId = Shader.PropertyToID("_ShoreFoamMode");
        private static readonly int MatShoreFoamLifecycleId = Shader.PropertyToID("_ShoreFoamLifecycle");
        private static readonly int MatReefBaseDecayId = Shader.PropertyToID("_ReefFoamBaseDecay");
        private static readonly int MatReefBoilCollapseId = Shader.PropertyToID("_ReefFoamBoilCollapse");
        private static readonly int MatReefDistanceFadeId = Shader.PropertyToID("_ReefFoamDistanceFade");
        private static readonly int MatReefFootDecayId = Shader.PropertyToID("_ReefFoamFootDecay");
        private static readonly int MatReefImpactRateId = Shader.PropertyToID("_ReefFoamImpactRate");
        private static readonly int MatReefRippleSuppressId = Shader.PropertyToID("_ReefFoamRippleSuppress");
        private static readonly int MatReefDriftScaleId = Shader.PropertyToID("_ReefFoamDriftScale");
        private static readonly int MatReefOrbitalScaleId = Shader.PropertyToID("_ReefFoamOrbitalScale");
        private static readonly int MatReefSplashReachId = Shader.PropertyToID("_ReefFoamSplashReach");
        private static readonly int MatReefSplashStrengthId = Shader.PropertyToID("_ReefFoamSplashStrength");

        // GlobalSDF bindings (matching GlobalSdf.hlsl)
        private static readonly int GlobalSdfMipId = Shader.PropertyToID("_GlobalSdfMip");
        private static readonly int GlobalSdfUseMipTraceId = Shader.PropertyToID("_GlobalSdfUseMipTrace");
        private static readonly int GlobalSdfNearId = Shader.PropertyToID("_GlobalSdfNear");
        private static readonly int GlobalSdfMiddleId = Shader.PropertyToID("_GlobalSdfMiddle");
        private static readonly int GlobalSdfFarId = Shader.PropertyToID("_GlobalSdfFar");
        private static readonly int GlobalSdfPagesId = Shader.PropertyToID("_GlobalSdfPages");
        private static readonly int GlobalSdfLevelsId = Shader.PropertyToID("_GlobalSdfLevels");
        private static readonly int GlobalSdfScrollId = Shader.PropertyToID("_GlobalSdfScroll");

        // Global shader bindings matching VividShallowWaterSampling.hlsl
        private static readonly int GlobalFieldTexId = Shader.PropertyToID("_VividShallowWaterField");
        private static readonly int GlobalBoundsId = Shader.PropertyToID("_VividShallowWaterBounds");
        private static readonly int GlobalParamsId = Shader.PropertyToID("_VividShallowWaterParams");
        private static readonly int GlobalTexelId = Shader.PropertyToID("_VividShallowWaterTexel");

        private static readonly List<VividShallowWaterDisturber> s_DisturberScratch = new(MaxDisturbers);
        private static readonly VividShallowWaterDisturberGpuData[] s_DisturberGpuScratch = new VividShallowWaterDisturberGpuData[MaxDisturbers];
        private static readonly int[] s_Int4Scratch = new int[4];
        private static readonly Vector4[] s_FallbackSdfLevels =
        {
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f)
        };
        private static readonly Vector4[] s_FallbackSdfScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private static readonly uint[] s_FallbackSdfPages = new uint[1];

        private static ComputeShader s_Compute;
        private static int s_ClearKernel = -1;
        private static int s_StepKernel = -1;
        private static int s_BakeKernel = -1;
        private static int s_ClearCoastalFoamKernel = -1;
        private static int s_StepCoastalFoamKernel = -1;

        private static RenderTexture s_StateA;
        private static RenderTexture s_StateB;
        private static RenderTexture s_OutputField;
        private static RenderTexture s_CoastalFoamA;
        private static RenderTexture s_CoastalFoamB;
        private static RTHandle s_StateARTH;
        private static RTHandle s_StateBRTH;
        private static RTHandle s_OutputFieldRTH;
        private static RTHandle s_CoastalFoamARTH;
        private static RTHandle s_CoastalFoamBRTH;
        private static GraphicsBuffer s_DisturberBuffer;
        private static GraphicsBuffer s_FallbackSdfPagesBuffer;
        private static Texture3D s_FallbackSdf3D;
        private static RTHandle s_FallbackSdf3DRTH;
        private static Texture2D s_Fallback2D;
        private static RTHandle s_Fallback2DRTH;
        private static Texture2DArray s_Fallback2DArray;
        private static RTHandle s_Fallback2DArrayRTH;
        private static GlobalKeyword s_GlobalFieldKeyword;
        private static bool s_KeywordInitialized;
        private static bool s_LastDispatchUsedGlobalSdf;
        private static bool s_IsActiveThisFrame;
        private static bool s_IsCoastalModeActive;
        private static bool s_LastWasCoastalMode;

        private struct PendingGraphJob
        {
            public Camera Camera;
            public int Resolution;
            public int Groups;
            public int ClearGroups;
            public int DisturberCount;
            public int Substeps;
            public int StartPingPongIndex;
            public int StartCoastalFoamPingPong;
            public Vector2Int ScrollShift;
            public bool ResetNeeded;
            public bool RunSimulation;
            public bool JumpedOutOfDomain;
            public bool WantsGlobalSdf;
            public bool IsCoastalOceanMode;
            public bool HasCoastalFoamHistory;
            public Vector4 DomainBounds;
            public Vector4 SimParams;
            public Vector4 RainParams;
            public Vector4 SdfParamsBase;
            public Vector4 SdfExtra;
            public Vector4 ShoreFieldParams;
            public Vector4 CoastalParams;
            public Vector4 CoastalExtra;
            public Vector4 OceanCascadePatchSizes;
            public Vector4 OceanCascadeParams;
            public Vector4 ShoreDepthAttenParams;
            public Vector4 OceanSwellShelter;
            public Vector4 CoastalFoamPrevBounds;
            public Vector4 RockRunoffGrid;
            public Vector4 CoastalFoamParams0;
            public Vector4 CoastalFoamParams1;
            public Vector4 CoastalFoamParams2;
            public Vector4 CoastalFoamParams3;
            public Vector4 CoastalFoamParams4;
            public Vector4 CoastalFoamParams5;
            public Vector4 CoastalFoamParams6;
        }

        private sealed class ShallowWaterPassData
        {
            public ComputeShader Compute;
            public int ClearKernel;
            public int StepKernel;
            public int BakeKernel;
            public int ClearCoastalFoamKernel;
            public int StepCoastalFoamKernel;
            public PendingGraphJob Job;
            public bool HasGlobalSdf;
            public int UseMipTrace;
            public Vector4[] SdfLevels;
            public Vector4[] SdfScroll;
            public TextureHandle StateA;
            public TextureHandle StateB;
            public TextureHandle OutputField;
            public BufferHandle Disturbers;
            public TextureHandle SdfNear;
            public TextureHandle SdfMiddle;
            public TextureHandle SdfFar;
            public TextureHandle SdfMip;
            public BufferHandle SdfPages;
            public TextureHandle ShoreField;
            public TextureHandle ShoreHeight;
            public TextureHandle ShoreSmoothDepth;
            public TextureHandle OceanDisp;
            public TextureHandle OceanOrbital;
            public TextureHandle CoastalFoamA;
            public TextureHandle CoastalFoamB;
            public TextureHandle RockRunoff;
        }

        private static readonly BaseRenderFunc<ShallowWaterPassData, ComputeGraphContext> s_ExecuteShallowWaterPass = ExecuteShallowWaterPass;
        private static PendingGraphJob s_PendingJob;
        private static bool s_HasPendingGraphJob;

        private static int s_AllocatedResolution;
        private static int s_AllocatedCoastalFoamRes;
        private static int s_PingPongIndex;
        private static int s_CoastalFoamPingPong;
        private static bool s_HasValidHistory;
        private static bool s_HasValidCoastalFoamHistory;
        private static int s_LastSimulatedFrame = -1;
        private static double s_LastEditorClock = -1.0;
        private static float s_SimTime;

        private static Vector2Int s_DomainOriginTexel;
        private static float s_LastCellSize;
        private static EntityId s_LastDomainEntityId;

        private static Vector4 s_LastPublishedBounds;
        private static Vector4 s_LastPublishedParams;
        private static Vector4 s_LastPublishedTexel;
        private static Vector4 s_LastPublishedFoamGrid;
        private static Vector4 s_PrevCoastalFoamBounds;

        public static bool IsReady => s_Compute != null && s_ClearKernel >= 0 && s_StepKernel >= 0 && s_BakeKernel >= 0;
        public static bool IsActive => s_IsActiveThisFrame && IsReady && s_OutputField != null;
        public static bool IsCoastalOceanModeActive => IsActive && s_IsCoastalModeActive;
        public static RenderTexture ActiveFieldTexture => s_OutputField;
        public static RenderTexture ActiveStateTexture => (s_PingPongIndex & 1) == 0 ? s_StateA : s_StateB;
        public static RenderTexture ActiveCoastalFoamTexture => (s_CoastalFoamPingPong & 1) == 0 ? s_CoastalFoamA : s_CoastalFoamB;
        internal static RTHandle OutputFieldRTHandle => s_OutputFieldRTH;
        internal static RTHandle CoastalFoamARTHandle => s_CoastalFoamARTH;
        internal static RTHandle CoastalFoamBRTHandle => s_CoastalFoamBRTH;
        internal static RTHandle CoastalFoamRTHandle => (s_CoastalFoamPingPong & 1) == 0 ? s_CoastalFoamARTH : s_CoastalFoamBRTH;
        internal static bool HasPendingRenderGraphDispatch => s_HasPendingGraphJob;
        internal static bool PendingWantsGlobalSdf => s_HasPendingGraphJob && s_PendingJob.RunSimulation && s_PendingJob.WantsGlobalSdf;
        public static Vector4 ActiveWorldBounds => s_LastPublishedBounds;
        public static float ActiveCellSizeMeters => s_LastCellSize;
        public static Vector2Int ActiveOriginTexel => s_DomainOriginTexel;
        public static float SimTime => s_SimTime;
        public static bool LastDispatchUsedGlobalSdf => s_LastDispatchUsedGlobalSdf;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (IsReady)
                return;

            s_Compute = VividShallowWaterResources.ResolveShallowWaterSimCompute();
            if (s_Compute != null)
            {
                s_ClearKernel = s_Compute.HasKernel("ClearShallowWaterCS") ? s_Compute.FindKernel("ClearShallowWaterCS") : -1;
                s_StepKernel = s_Compute.HasKernel("StepShallowWaterCS") ? s_Compute.FindKernel("StepShallowWaterCS") : -1;
                s_BakeKernel = s_Compute.HasKernel("BakeShallowWaterFieldCS") ? s_Compute.FindKernel("BakeShallowWaterFieldCS") : -1;
                s_ClearCoastalFoamKernel = s_Compute.HasKernel("ClearCoastalFoamCS") ? s_Compute.FindKernel("ClearCoastalFoamCS") : -1;
                s_StepCoastalFoamKernel = s_Compute.HasKernel("StepCoastalFoamCS") ? s_Compute.FindKernel("StepCoastalFoamCS") : -1;
            }

            EnsureKeyword();
            EnsureDisturberBuffer();
        }

        public static void Deinitialize()
        {
            DestroyRT(ref s_StateA, ref s_StateARTH);
            DestroyRT(ref s_StateB, ref s_StateBRTH);
            DestroyRT(ref s_OutputField, ref s_OutputFieldRTH);
            DestroyRT(ref s_CoastalFoamA, ref s_CoastalFoamARTH);
            DestroyRT(ref s_CoastalFoamB, ref s_CoastalFoamBRTH);
            if (s_DisturberBuffer != null)
            {
                s_DisturberBuffer.Release();
                s_DisturberBuffer = null;
            }
            if (s_FallbackSdfPagesBuffer != null)
            {
                s_FallbackSdfPagesBuffer.Release();
                s_FallbackSdfPagesBuffer = null;
            }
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
            if (s_Fallback2DRTH != null)
            {
                s_Fallback2DRTH.Release();
                s_Fallback2DRTH = null;
            }
            if (s_Fallback2D != null)
            {
                CoreUtils.Destroy(s_Fallback2D);
                s_Fallback2D = null;
            }
            if (s_Fallback2DArrayRTH != null)
            {
                s_Fallback2DArrayRTH.Release();
                s_Fallback2DArrayRTH = null;
            }
            if (s_Fallback2DArray != null)
            {
                CoreUtils.Destroy(s_Fallback2DArray);
                s_Fallback2DArray = null;
            }

            if (s_KeywordInitialized)
                Shader.DisableKeyword(s_GlobalFieldKeyword);

            s_Compute = null;
            s_ClearKernel = -1;
            s_StepKernel = -1;
            s_BakeKernel = -1;
            s_ClearCoastalFoamKernel = -1;
            s_StepCoastalFoamKernel = -1;
            s_AllocatedResolution = 0;
            s_AllocatedCoastalFoamRes = 0;
            s_PingPongIndex = 0;
            s_CoastalFoamPingPong = 0;
            s_HasValidHistory = false;
            s_HasValidCoastalFoamHistory = false;
            s_LastSimulatedFrame = -1;
            s_LastEditorClock = -1.0;
            s_SimTime = 0.0f;
            s_LastCellSize = 0.0f;
            s_LastDomainEntityId = EntityId.None;
            s_LastDispatchUsedGlobalSdf = false;
            s_IsActiveThisFrame = false;
            s_IsCoastalModeActive = false;
            s_LastWasCoastalMode = false;
            s_HasPendingGraphJob = false;
            s_PendingJob = default;
            s_LastPublishedBounds = Vector4.zero;
            s_LastPublishedParams = Vector4.zero;
            s_LastPublishedTexel = Vector4.zero;
            s_LastPublishedFoamGrid = Vector4.zero;
            s_PrevCoastalFoamBounds = Vector4.zero;
        }

        /// <summary>
        /// Zero-dispatch pre-graph preparation: ensures persistent ping-pong textures/RTHandles,
        /// uploads active disturbers, publishes global shader bindings/keywords on <paramref name="preGraphCmd"/>,
        /// and stages the pending 2D shallow water job for RenderGraph Async Compute recording.
        /// </summary>
        public static void PrepareForRenderGraph(
            CommandBuffer preGraphCmd,
            ContextContainer frameData,
            float? overrideDeltaTime = null)
        {
            s_HasPendingGraphJob = false;
            s_PendingJob = default;

            if (preGraphCmd == null)
                return;

            EnsureKeyword();

            Camera camera = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera != null && camera.cameraType == CameraType.Preview)
                return;

            VividShallowWaterDomain domain = VividShallowWaterSceneRegistry.HasAnyDomain
                ? VividShallowWaterSceneRegistry.ResolveDomain(camera)
                : null;

            VividOceanSpectrumSettings coastalOcean = null;
            bool isCoastalMode = false;
            if (domain == null)
            {
                VividOceanSpectrumSettings primaryOcean = VividOceanSceneRegistry.SelectPrimary();
                if (primaryOcean != null
                    && primaryOcean.isActiveAndEnabled
                    && primaryOcean.enableCoastalSwe
                    && VividOceanSystem.IsActive
                    && VividOceanShoreFieldSystem.IsActive
                    && VividOceanSystem.OrbitalRTHandle != null
                    && VividOceanShoreFieldSystem.ShoreFieldRTHandle != null
                    && VividOceanShoreFieldSystem.HeightRTHandle != null
                    && VividOceanShoreFieldSystem.SmoothDepthRTHandle != null)
                {
                    coastalOcean = primaryOcean;
                    isCoastalMode = true;
                }
            }

            if (domain == null && !isCoastalMode)
            {
                s_IsCoastalModeActive = false;
                DisableGlobalField(preGraphCmd);
                return;
            }

            // Reflection probes reuse the already-simulated field without scrolling or stepping
            if (camera != null && camera.cameraType == CameraType.Reflection)
            {
                if (s_HasValidHistory && s_OutputField != null)
                    BindGlobalField(preGraphCmd);
                else
                    DisableGlobalField(preGraphCmd);
                return;
            }

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                {
                    s_IsCoastalModeActive = false;
                    DisableGlobalField(preGraphCmd);
                    return;
                }
            }

            int res = isCoastalMode
                ? Mathf.Clamp((int)coastalOcean.coastalSweResolution, 128, 1024)
                : domain.GridResolution;
            bool reallocated = EnsureTextures(res);
            bool foamReallocated = EnsureCoastalFoamTextures(res, isCoastalMode);
            EnsureDisturberBuffer();

            EntityId domainId = isCoastalMode ? coastalOcean.GetEntityId() : domain.GetEntityId();
            float domainSize = isCoastalMode
                ? Mathf.Clamp(coastalOcean.coastalSweDomainSizeMeters, 32.0f, 160.0f)
                : Mathf.Max(domain.domainSizeMeters, 2.0f);
            float cellSize = domainSize / res;

            bool resetNeeded = reallocated
                || foamReallocated
                || !s_HasValidHistory
                || s_LastWasCoastalMode != isCoastalMode
                || s_LastDomainEntityId != domainId
                || Mathf.Abs(s_LastCellSize - cellSize) > 1e-4f;

            // Compute integer-texel snapped domain origin (keeps spatial resolution 100% invariant regardless of water mesh size)
            Vector3 anchor;
            if (isCoastalMode)
            {
                if (camera != null)
                {
                    Vector3 camPos = camera.transform.position;
                    Vector3 camFwd = camera.transform.forward;
                    camFwd.y = 0.0f;
                    float fwdLenSq = camFwd.sqrMagnitude;
                    Vector3 horizFwd = fwdLenSq > 1e-4f ? (camFwd / Mathf.Sqrt(fwdLenSq)) : Vector3.zero;
                    anchor = camPos + horizFwd * (domainSize * 0.28f);
                }
                else
                {
                    anchor = coastalOcean.transform.position;
                }
            }
            else if (domain.followMode == VividShallowWaterFollowMode.FollowTarget && domain.followTarget != null)
            {
                anchor = domain.followTarget.position;
            }
            else if ((domain.followMode == VividShallowWaterFollowMode.FollowActiveCamera
                      || domain.followMode == VividShallowWaterFollowMode.FollowTarget)
                     && camera != null)
            {
                Vector3 camPos = camera.transform.position;
                Vector3 camFwd = camera.transform.forward;
                camFwd.y = 0.0f;
                float fwdLenSq = camFwd.sqrMagnitude;
                Vector3 horizFwd = fwdLenSq > 1e-4f ? (camFwd / Mathf.Sqrt(fwdLenSq)) : Vector3.zero;
                anchor = camPos + horizFwd * (domainSize * Mathf.Clamp(domain.cameraForwardBias, 0.0f, 0.45f));
            }
            else
            {
                anchor = domain.transform.position;
            }

            float halfSize = domainSize * 0.5f;
            Vector2Int newOriginTexel = new Vector2Int(
                Mathf.RoundToInt((anchor.x - halfSize) / cellSize),
                Mathf.RoundToInt((anchor.z - halfSize) / cellSize));

            Vector2 originWS = new Vector2(newOriginTexel.x * cellSize, newOriginTexel.y * cellSize);
            float invSize = 1.0f / domainSize;
            float invRes = 1.0f / res;

            s_IsCoastalModeActive = isCoastalMode;
            s_LastPublishedBounds = new Vector4(originWS.x, originWS.y, invSize, invSize);
            s_LastPublishedFoamGrid = isCoastalMode
                ? new Vector4(originWS.x, originWS.y, invSize, domainSize)
                : Vector4.zero;
            s_LastPublishedParams = isCoastalMode
                ? new Vector4(
                    1.0f,
                    Mathf.Max(coastalOcean.coastalSweHeightScale, 0.0f),
                    Mathf.Max(coastalOcean.coastalSweNormalScale, 0.0f),
                    Mathf.Max(coastalOcean.coastalSweFoamScale, 0.0f))
                : new Vector4(
                    1.0f,
                    Mathf.Max(domain.outputHeightScale, 0.0f),
                    Mathf.Max(domain.outputNormalScale, 0.0f),
                    Mathf.Max(domain.outputFoamScale, 0.0f));
            s_LastPublishedTexel = new Vector4(invRes, invRes, cellSize, cellSize);

            if (resetNeeded)
            {
                s_PingPongIndex = 0;
                s_CoastalFoamPingPong = 0;
                s_HasValidHistory = true;
                s_HasValidCoastalFoamHistory = false;
                s_PrevCoastalFoamBounds = s_LastPublishedFoamGrid;
                s_LastWasCoastalMode = isCoastalMode;
                s_DomainOriginTexel = newOriginTexel;
                s_LastCellSize = cellSize;
                s_LastDomainEntityId = domainId;
            }

            // Decide whether to advance wave physics this render pass
            bool shouldStep = true;
            float dt;
            int currentFrame = Time.frameCount;

            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 1e-4f, MaxFrameDeltaSeconds);
            }
            else if (isCoastalMode)
            {
                // Phase-lock Coastal SWE cleanly to VividOceanSystem's monotonic step clock (Play Mode & Edit Mode)
                if (VividOceanSystem.IsFrameDebuggerFrozen)
                {
                    shouldStep = false;
                    dt = 0.0f;
                }
                else
                {
                    dt = Mathf.Clamp(VividOceanSystem.LastStepDeltaSeconds, 0.0f, MaxFrameDeltaSeconds);
                    shouldStep = dt > 1e-6f;
                }
            }
            else if (Application.isPlaying)
            {
                if (s_LastSimulatedFrame == currentFrame)
                {
                    shouldStep = false;
                    dt = 0.0f;
                }
                else
                {
                    dt = Mathf.Clamp(Time.deltaTime, 0.0f, MaxFrameDeltaSeconds);
                    s_LastSimulatedFrame = currentFrame;
                }
            }
            else
            {
                bool editorActive = domain.editorPreview
                    && (domain.rainRippleRate > 1e-4f
#if UNITY_EDITOR
                        || VividShallowWaterDisturber.IsEditorPreviewSimulating
#endif
                       );

                if (!editorActive)
                {
                    s_LastEditorClock = -1.0;
                    shouldStep = false;
                    dt = 0.0f;
                }
                else
                {
                    double now = GetEditModeClockSeconds();
                    double elapsed = now - s_LastEditorClock;
                    if (s_LastEditorClock >= 0.0 && elapsed >= 0.0 && elapsed < 0.004)
                    {
                        shouldStep = false;
                        dt = 0.0f;
                    }
                    else
                    {
                        dt = (s_LastEditorClock < 0.0 || elapsed < 0.0)
                            ? (1.0f / 60.0f)
                            : Mathf.Clamp((float)elapsed, 1e-4f, MaxFrameDeltaSeconds);
                        s_LastEditorClock = now;
                    }
                }
            }

            int groups = CoreUtils.DivRoundUp(res, GroupSize);
            if (!shouldStep || dt <= 1e-6f)
            {
                if (resetNeeded)
                {
                    s_PendingJob = new PendingGraphJob
                    {
                        Camera = camera,
                        Resolution = res,
                        Groups = groups,
                        ClearGroups = groups,
                        ResetNeeded = true,
                        RunSimulation = false,
                        IsCoastalOceanMode = isCoastalMode
                    };
                    s_HasPendingGraphJob = true;
                }

                BindGlobalField(preGraphCmd);
                return;
            }

            s_SimTime += dt;

            // Collect & upload active disturbers and static obstacles (0 B GC)
            int count = Mathf.Min(VividShallowWaterSceneRegistry.CollectDisturbers(camera, s_DisturberScratch), MaxDisturbers);
            float waterY = isCoastalMode ? VividOceanShoreFieldSystem.ActiveSeaLevelY : domain.WaterSurfaceY;
            for (int i = 0; i < count; i++)
                s_DisturberGpuScratch[i] = s_DisturberScratch[i].PackGpuDataAndConsumeFrame(waterY, consumeTransient: true);
            if (count > 0)
                s_DisturberBuffer.SetData(s_DisturberGpuScratch, 0, 0, count);

            Vector2Int scrollShift = newOriginTexel - s_DomainOriginTexel;
            s_DomainOriginTexel = newOriginTexel;
            bool jumpedOutOfDomain = Mathf.Abs(scrollShift.x) >= res || Mathf.Abs(scrollShift.y) >= res;
            if (jumpedOutOfDomain)
                scrollShift = Vector2Int.zero;

            // Coastal mode targets ~120 Hz substepping (2..4 substeps) so shallow waves stay CFL-exact even at 30 fps
            int substeps = isCoastalMode
                ? Mathf.Clamp(Mathf.CeilToInt(dt * 120.0f), 2, 4)
                : Mathf.Clamp(domain.substeps, 1, 4);
            float dtSub = dt / substeps;
            int startPingPong = s_PingPongIndex;
            s_PingPongIndex ^= (substeps & 1);

            int startFoamPingPong = s_CoastalFoamPingPong;
            bool hasFoamHistory = isCoastalMode && s_HasValidCoastalFoamHistory && !jumpedOutOfDomain && !resetNeeded;
            Vector4 prevFoamBounds = s_PrevCoastalFoamBounds;
            Vector4 foamParams0 = Vector4.zero;
            Vector4 foamParams1 = Vector4.zero;
            Vector4 foamParams2 = Vector4.zero;
            Vector4 foamParams3 = Vector4.zero;
            Vector4 foamParams4 = Vector4.zero;
            Vector4 foamParams5 = Vector4.zero;
            Vector4 foamParams6 = Vector4.zero;
            Vector4 rockRunoffGrid = Vector4.zero;
            if (isCoastalMode)
            {
                s_CoastalFoamPingPong ^= 1;
                s_HasValidCoastalFoamHistory = true;
                s_PrevCoastalFoamBounds = s_LastPublishedFoamGrid;
                rockRunoffGrid = VividOceanShoreFieldSystem.ActiveRockRunoffGrid;
                PackCoastalFoamParams(
                    coastalOcean, dt, rockRunoffGrid.z > 1e-6f,
                    out foamParams0, out foamParams1, out foamParams2,
                    out foamParams3, out foamParams4, out foamParams5, out foamParams6);
            }

            s_PendingJob = new PendingGraphJob
            {
                Camera = camera,
                Resolution = res,
                Groups = groups,
                ClearGroups = groups,
                DisturberCount = count,
                Substeps = substeps,
                StartPingPongIndex = startPingPong,
                StartCoastalFoamPingPong = startFoamPingPong,
                ScrollShift = scrollShift,
                ResetNeeded = resetNeeded,
                RunSimulation = true,
                JumpedOutOfDomain = jumpedOutOfDomain,
                WantsGlobalSdf = !isCoastalMode && domain.enableGlobalSdfObstacles,
                IsCoastalOceanMode = isCoastalMode,
                HasCoastalFoamHistory = hasFoamHistory,
                DomainBounds = new Vector4(originWS.x, originWS.y, cellSize, cellSize),
                SimParams = isCoastalMode
                    ? new Vector4(dtSub, coastalOcean.coastalSweMaxWaveSpeed, coastalOcean.coastalSweDamping, 1.35f)
                    : new Vector4(dtSub, domain.waveSpeed, domain.waveDamping, domain.foamDecayRate),
                RainParams = isCoastalMode
                    ? new Vector4(0.0f, s_SimTime, 0.32f, 0.11f)
                    : new Vector4(domain.rainRippleRate, s_SimTime, domain.maxWaveHeight, domain.absorbingBorderFraction),
                SdfParamsBase = isCoastalMode
                    ? Vector4.zero
                    : new Vector4(
                        0.0f,
                        waterY + domain.sdfProbeHeightOffset,
                        domain.sdfObstacleThreshold,
                        domain.sdfShoreTransitionWidth),
                SdfExtra = isCoastalMode
                    ? Vector4.zero
                    : new Vector4(
                        domain.sdfShoreDamping,
                        domain.sdfShoreLapFoam,
                        0.0f,
                        0.0f),
                ShoreFieldParams = isCoastalMode ? VividOceanShoreFieldSystem.ActiveShoreFieldParams : Vector4.zero,
                CoastalParams = isCoastalMode
                    ? new Vector4(
                        1.0f,
                        waterY,
                        Mathf.Max(coastalOcean.coastalSweReflectionStrength, 0.0f),
                        Mathf.Max(VividOceanSystem.ActiveEffectiveAmplitudeScale, 0.0f))
                    : Vector4.zero,
                CoastalExtra = isCoastalMode
                    ? new Vector4(
                        0.05f,
                        2.8f,
                        Mathf.Clamp(coastalOcean.coastalSweMaxWaveSpeed, 1.5f, 8.0f),
                        Mathf.Max(coastalOcean.coastalSweFoamScale, 0.0f))
                    : Vector4.zero,
                OceanCascadePatchSizes = isCoastalMode ? VividOceanSystem.ActiveCascadePatchSizes : Vector4.zero,
                OceanCascadeParams = isCoastalMode ? VividOceanSystem.ActiveCascadeParams : Vector4.zero,
                ShoreDepthAttenParams = isCoastalMode ? coastalOcean.CoastalDepthAttenParams : Vector4.zero,
                OceanSwellShelter = isCoastalMode ? coastalOcean.SwellShelterParams : Vector4.zero,
                CoastalFoamPrevBounds = prevFoamBounds,
                RockRunoffGrid = rockRunoffGrid,
                CoastalFoamParams0 = foamParams0,
                CoastalFoamParams1 = foamParams1,
                CoastalFoamParams2 = foamParams2,
                CoastalFoamParams3 = foamParams3,
                CoastalFoamParams4 = foamParams4,
                CoastalFoamParams5 = foamParams5,
                CoastalFoamParams6 = foamParams6
            };
            s_HasPendingGraphJob = true;

            BindGlobalField(preGraphCmd);
        }

        private static float GetMatFloatOrDefault(Material mat, int propId, float fallback)
        {
            return (mat != null && mat.HasProperty(propId)) ? mat.GetFloat(propId) : fallback;
        }

        private static void PackCoastalFoamParams(
            VividOceanSpectrumSettings ocean,
            float dtFrame,
            bool hasRockRunoff,
            out Vector4 p0,
            out Vector4 p1,
            out Vector4 p2,
            out Vector4 p3,
            out Vector4 p4,
            out Vector4 p5,
            out Vector4 p6)
        {
            Material mat = null;
            if (ocean != null && ocean.TryGetComponent(out Renderer rend) && rend.enabled)
                mat = rend.sharedMaterial;

            Vector2 windDir = VividOceanSystem.ActiveWindDir;
            float windSpeed = VividOceanSystem.ActiveWindSpeed;
            float waveHeightScale = GetMatFloatOrDefault(mat, MatWaveHeightScaleId, ocean != null ? ocean.amplitudeScale : 1.0f);
            float windCoupling = GetMatFloatOrDefault(mat, MatWindCouplingId, 0.75f);
            float effWaveScale = waveHeightScale * (1.0f + Mathf.Clamp01((windSpeed - 2.0f) * 0.06f) * windCoupling);

            float foamMode = GetMatFloatOrDefault(mat, MatShoreFoamModeId, 1.0f);
            float foamLifecycle = GetMatFloatOrDefault(mat, MatShoreFoamLifecycleId, 1.0f);
            float foamHalfLife = GetMatFloatOrDefault(mat, MatShoreFoamHalfLifeId, 2.8f);
            bool foamEnabled = foamMode > 0.5f && foamLifecycle > 0.0f && foamHalfLife > 0.0f;

            p0 = new Vector4(dtFrame, windDir.x, windDir.y, windSpeed);
            p1 = new Vector4(
                GetMatFloatOrDefault(mat, MatShoreSurfIntensityId, 0.72f),
                foamHalfLife,
                GetMatFloatOrDefault(mat, MatShoreFoamFlowSpeedId, 0.36f),
                GetMatFloatOrDefault(mat, MatRockCrashWashId, 1.15f));
            p2 = new Vector4(
                GetMatFloatOrDefault(mat, MatReefBaseDecayId, 0.25f),
                GetMatFloatOrDefault(mat, MatReefBoilCollapseId, 0.92f),
                GetMatFloatOrDefault(mat, MatReefDistanceFadeId, 0.38f),
                GetMatFloatOrDefault(mat, MatReefFootDecayId, 0.11f));
            p3 = new Vector4(
                GetMatFloatOrDefault(mat, MatReefImpactRateId, 20.0f),
                GetMatFloatOrDefault(mat, MatReefRippleSuppressId, 0.65f),
                GetMatFloatOrDefault(mat, MatReefDriftScaleId, 1.0f),
                GetMatFloatOrDefault(mat, MatReefOrbitalScaleId, 1.0f));
            p4 = new Vector4(
                GetMatFloatOrDefault(mat, MatReefSplashReachId, 0.68f),
                GetMatFloatOrDefault(mat, MatReefSplashStrengthId, 1.0f),
                GetMatFloatOrDefault(mat, MatShoreWetHeightId, 1.65f),
                GetMatFloatOrDefault(mat, MatCoastalBreakerWavelengthId, 12.5f));
            p5 = new Vector4(
                GetMatFloatOrDefault(mat, MatShoalingDepthId, 4.2f),
                GetMatFloatOrDefault(mat, MatCoastalBreakerAmpId, 0.32f),
                GetMatFloatOrDefault(mat, MatCoastalRefractionId, 0.85f),
                effWaveScale);
            p6 = new Vector4(
                VividOceanSystem.SimTime,
                hasRockRunoff ? 1.0f : 0.0f,
                foamEnabled ? 1.0f : 0.0f,
                Mathf.Clamp01(foamLifecycle));
        }

        internal static void RecordRenderGraphPass(
            RenderGraph renderGraph,
            TextureHandle outputFieldHandle,
            ContextContainer frameData,
            bool enableAsyncCompute)
        {
            RecordRenderGraphPass(renderGraph, outputFieldHandle, default, default, default, default, default, frameData, enableAsyncCompute);
        }

        /// <summary>
        /// Records <c>ShallowWater.Simulate2D</c> as a RenderGraph Async Compute pass.
        /// Scheduled back-to-back after <c>Ocean.StockhamFFT</c> in coastal ocean mode (intra-queue Async barrier),
        /// running 2D variable-speed SWE + Bake + 60Hz unified coastal foam advection before <c>ForwardRefractionPass</c>.
        /// </summary>
        internal static void RecordRenderGraphPass(
            RenderGraph renderGraph,
            TextureHandle outputFieldHandle,
            TextureHandle oceanDispHandle,
            TextureHandle oceanOrbitalHandle,
            TextureHandle coastalFoamAHandle,
            TextureHandle coastalFoamBHandle,
            TextureHandle rockRunoffPrevHandle,
            ContextContainer frameData,
            bool enableAsyncCompute)
        {
            if (!s_HasPendingGraphJob)
                return;

            s_HasPendingGraphJob = false;
            PendingGraphJob job = s_PendingJob;
            s_PendingJob = default;

            if (renderGraph == null || !IsReady || !outputFieldHandle.IsValid()
                || s_StateARTH == null || s_StateBRTH == null)
            {
                return;
            }

            TextureHandle stateAHandle = renderGraph.ImportTexture(s_StateARTH);
            TextureHandle stateBHandle = renderGraph.ImportTexture(s_StateBRTH);

            BufferHandle disturbersHandle = default;
            TextureHandle sdfNear = default;
            TextureHandle sdfMid = default;
            TextureHandle sdfFar = default;
            TextureHandle sdfMip = default;
            BufferHandle sdfPages = default;
            TextureHandle shoreField = default;
            TextureHandle shoreHeight = default;
            TextureHandle shoreSmoothDepth = default;
            TextureHandle oceanDisp = default;
            TextureHandle oceanOrbital = default;
            TextureHandle coastalFoamA = default;
            TextureHandle coastalFoamB = default;
            TextureHandle rockRunoff = default;
            Vector4[] sdfLevels = s_FallbackSdfLevels;
            Vector4[] sdfScroll = s_FallbackSdfScroll;
            bool hasGlobalSdf = false;
            int useMipTrace = 0;

            EnsureDisturberBuffer();
            TextureHandle fallback2DHandle = renderGraph.ImportTexture(s_Fallback2DRTH);
            TextureHandle fallback2DArrayHandle = renderGraph.ImportTexture(s_Fallback2DArrayRTH);

            if (job.IsCoastalOceanMode && s_CoastalFoamARTH != null && s_CoastalFoamBRTH != null)
            {
                coastalFoamA = coastalFoamAHandle.IsValid() ? coastalFoamAHandle : renderGraph.ImportTexture(s_CoastalFoamARTH);
                coastalFoamB = coastalFoamBHandle.IsValid() ? coastalFoamBHandle : renderGraph.ImportTexture(s_CoastalFoamBRTH);
            }

            if (job.RunSimulation)
            {
                disturbersHandle = renderGraph.ImportBuffer(s_DisturberBuffer);

                TextureHandle fallbackSdfHandle = renderGraph.ImportTexture(s_FallbackSdf3DRTH);
                BufferHandle fallbackPagesHandle = renderGraph.ImportBuffer(s_FallbackSdfPagesBuffer);

                if (job.IsCoastalOceanMode)
                {
                    shoreField = VividOceanShoreFieldSystem.ShoreFieldRTHandle != null
                        ? renderGraph.ImportTexture(VividOceanShoreFieldSystem.ShoreFieldRTHandle)
                        : fallback2DHandle;
                    shoreHeight = VividOceanShoreFieldSystem.HeightRTHandle != null
                        ? renderGraph.ImportTexture(VividOceanShoreFieldSystem.HeightRTHandle)
                        : fallback2DHandle;
                    shoreSmoothDepth = VividOceanShoreFieldSystem.SmoothDepthRTHandle != null
                        ? renderGraph.ImportTexture(VividOceanShoreFieldSystem.SmoothDepthRTHandle)
                        : fallback2DHandle;
                    oceanDisp = oceanDispHandle.IsValid()
                        ? oceanDispHandle
                        : (VividOceanSystem.DisplacementRTHandle != null
                            ? renderGraph.ImportTexture(VividOceanSystem.DisplacementRTHandle)
                            : fallback2DArrayHandle);
                    oceanOrbital = oceanOrbitalHandle.IsValid()
                        ? oceanOrbitalHandle
                        : (VividOceanSystem.OrbitalRTHandle != null
                            ? renderGraph.ImportTexture(VividOceanSystem.OrbitalRTHandle)
                            : fallback2DArrayHandle);
                    rockRunoff = rockRunoffPrevHandle.IsValid()
                        ? rockRunoffPrevHandle
                        : fallback2DHandle;
                }
                else
                {
                    shoreField = fallback2DHandle;
                    shoreHeight = fallback2DHandle;
                    shoreSmoothDepth = fallback2DHandle;
                    oceanDisp = fallback2DArrayHandle;
                    oceanOrbital = fallback2DArrayHandle;
                    rockRunoff = fallback2DHandle;
                }

                if (job.WantsGlobalSdf)
                {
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
                    else if (VividGlobalSdfClipmap.TryGetCommittedState(job.Camera, out var committedSdf) && IsCommittedSdfValid(committedSdf))
                    {
                        sdfNear = renderGraph.ImportTexture(committedSdf.Textures[0]);
                        sdfMid = renderGraph.ImportTexture(committedSdf.Textures[1]);
                        sdfFar = renderGraph.ImportTexture(committedSdf.Textures[2]);
                        bool hasMip = committedSdf.Mip?.rt != null;
                        sdfMip = hasMip ? renderGraph.ImportTexture(committedSdf.Mip) : fallbackSdfHandle;
                        sdfPages = renderGraph.ImportBuffer(committedSdf.Pages);
                        sdfLevels = committedSdf.CommittedLevels;
                        sdfScroll = committedSdf.CommittedScroll;
                        useMipTrace = hasMip ? 1 : 0;
                        hasGlobalSdf = true;
                    }
                }

                if (!hasGlobalSdf)
                {
                    sdfNear = fallbackSdfHandle;
                    sdfMid = fallbackSdfHandle;
                    sdfFar = fallbackSdfHandle;
                    sdfMip = fallbackSdfHandle;
                    sdfPages = fallbackPagesHandle;
                    sdfLevels = s_FallbackSdfLevels;
                    sdfScroll = s_FallbackSdfScroll;
                    useMipTrace = 0;
                }

                s_LastDispatchUsedGlobalSdf = hasGlobalSdf;
            }

            using var builder = renderGraph.AddComputePass<ShallowWaterPassData>(
                "ShallowWater.Simulate2D",
                out var passData,
                s_SimSampler);

            passData.Compute = s_Compute;
            passData.ClearKernel = s_ClearKernel;
            passData.StepKernel = s_StepKernel;
            passData.BakeKernel = s_BakeKernel;
            passData.ClearCoastalFoamKernel = s_ClearCoastalFoamKernel;
            passData.StepCoastalFoamKernel = s_StepCoastalFoamKernel;
            passData.Job = job;
            passData.HasGlobalSdf = hasGlobalSdf;
            passData.UseMipTrace = useMipTrace;
            passData.SdfLevels = sdfLevels;
            passData.SdfScroll = sdfScroll;
            passData.StateA = stateAHandle;
            passData.StateB = stateBHandle;
            passData.OutputField = outputFieldHandle;
            passData.Disturbers = disturbersHandle;
            passData.SdfNear = sdfNear;
            passData.SdfMiddle = sdfMid;
            passData.SdfFar = sdfFar;
            passData.SdfMip = sdfMip;
            passData.SdfPages = sdfPages;
            passData.ShoreField = shoreField;
            passData.ShoreHeight = shoreHeight;
            passData.ShoreSmoothDepth = shoreSmoothDepth;
            passData.OceanDisp = oceanDisp;
            passData.OceanOrbital = oceanOrbital;
            passData.CoastalFoamA = coastalFoamA;
            passData.CoastalFoamB = coastalFoamB;
            passData.RockRunoff = rockRunoff;

            builder.UseTexture(stateAHandle, AccessFlags.ReadWrite);
            builder.UseTexture(stateBHandle, AccessFlags.ReadWrite);
            builder.UseTexture(outputFieldHandle, job.IsCoastalOceanMode ? AccessFlags.ReadWrite : AccessFlags.Write);
            if (coastalFoamA.IsValid())
                builder.UseTexture(coastalFoamA, AccessFlags.ReadWrite);
            if (coastalFoamB.IsValid())
                builder.UseTexture(coastalFoamB, AccessFlags.ReadWrite);

            if (job.RunSimulation)
            {
                builder.UseBuffer(disturbersHandle, AccessFlags.Read);
                builder.UseTexture(sdfNear, AccessFlags.Read);
                if (hasGlobalSdf)
                {
                    builder.UseTexture(sdfMid, AccessFlags.Read);
                    builder.UseTexture(sdfFar, AccessFlags.Read);
                    builder.UseTexture(sdfMip, AccessFlags.Read);
                }
                builder.UseBuffer(sdfPages, AccessFlags.Read);
                builder.UseTexture(shoreField, AccessFlags.Read);
                if (job.IsCoastalOceanMode)
                {
                    builder.UseTexture(shoreHeight, AccessFlags.Read);
                    builder.UseTexture(shoreSmoothDepth, AccessFlags.Read);
                    builder.UseTexture(oceanDisp, AccessFlags.Read);
                    if (rockRunoff.IsValid())
                        builder.UseTexture(rockRunoff, AccessFlags.Read);
                }
                builder.UseTexture(oceanOrbital, AccessFlags.Read);
            }

            builder.AllowPassCulling(false);
            if (enableAsyncCompute && SystemInfo.supportsAsyncCompute)
                builder.EnableAsyncCompute(true);

            builder.SetRenderFunc(s_ExecuteShallowWaterPass);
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

        private static void ExecuteShallowWaterPass(ShallowWaterPassData data, ComputeGraphContext ctx)
        {
            var cmd = ctx.cmd;
            ComputeShader cs = data.Compute;
            PendingGraphJob job = data.Job;

            if (job.ResetNeeded)
            {
                s_Int4Scratch[0] = job.Resolution;
                s_Int4Scratch[1] = job.Resolution;
                s_Int4Scratch[2] = 0;
                s_Int4Scratch[3] = 0;
                cmd.SetComputeIntParams(cs, GridParamsId, s_Int4Scratch);
                cmd.SetComputeTextureParam(cs, data.ClearKernel, NextStateId, data.StateA);
                cmd.SetComputeTextureParam(cs, data.ClearKernel, OutputFieldId, data.OutputField);
                cmd.DispatchCompute(cs, data.ClearKernel, job.ClearGroups, job.ClearGroups, 1);
                cmd.SetComputeTextureParam(cs, data.ClearKernel, NextStateId, data.StateB);
                cmd.DispatchCompute(cs, data.ClearKernel, job.ClearGroups, job.ClearGroups, 1);

                if (job.IsCoastalOceanMode && data.ClearCoastalFoamKernel >= 0 && data.CoastalFoamA.IsValid() && data.CoastalFoamB.IsValid())
                {
                    cmd.SetComputeTextureParam(cs, data.ClearCoastalFoamKernel, CoastalFoamNextId, data.CoastalFoamA);
                    cmd.DispatchCompute(cs, data.ClearCoastalFoamKernel, job.ClearGroups, job.ClearGroups, 1);
                    cmd.SetComputeTextureParam(cs, data.ClearCoastalFoamKernel, CoastalFoamNextId, data.CoastalFoamB);
                    cmd.DispatchCompute(cs, data.ClearCoastalFoamKernel, job.ClearGroups, job.ClearGroups, 1);
                }
            }

            if (!job.RunSimulation)
                return;

            Vector4 sdfParams = job.SdfParamsBase;
            sdfParams.x = data.HasGlobalSdf ? 1.0f : 0.0f;

            cmd.SetComputeVectorParam(cs, DomainBoundsId, job.DomainBounds);
            cmd.SetComputeVectorParam(cs, SimParamsId, job.SimParams);
            cmd.SetComputeVectorParam(cs, RainParamsId, job.RainParams);
            cmd.SetComputeVectorParam(cs, SdfParamsId, sdfParams);
            cmd.SetComputeVectorParam(cs, SdfExtraId, job.SdfExtra);
            cmd.SetComputeVectorParam(cs, ShoreFieldParamsId, job.ShoreFieldParams);
            cmd.SetComputeVectorParam(cs, CoastalParamsId, job.CoastalParams);
            cmd.SetComputeVectorParam(cs, CoastalExtraId, job.CoastalExtra);
            cmd.SetComputeVectorParam(cs, OceanCascadePatchSizesId, job.OceanCascadePatchSizes);
            cmd.SetComputeVectorParam(cs, OceanCascadeParamsId, job.OceanCascadeParams);
            cmd.SetComputeVectorParam(cs, ShoreDepthAttenParamsId, job.ShoreDepthAttenParams);
            cmd.SetComputeVectorParam(cs, OceanSwellShelterId, job.OceanSwellShelter);
            cmd.SetComputeBufferParam(cs, data.StepKernel, DisturbersId, data.Disturbers);

            cmd.SetComputeTextureParam(cs, data.StepKernel, GlobalSdfNearId, data.SdfNear);
            cmd.SetComputeTextureParam(cs, data.StepKernel, GlobalSdfMiddleId, data.SdfMiddle);
            cmd.SetComputeTextureParam(cs, data.StepKernel, GlobalSdfFarId, data.SdfFar);
            cmd.SetComputeTextureParam(cs, data.StepKernel, GlobalSdfMipId, data.SdfMip);
            cmd.SetComputeBufferParam(cs, data.StepKernel, GlobalSdfPagesId, data.SdfPages);
            cmd.SetComputeVectorArrayParam(cs, GlobalSdfLevelsId, data.SdfLevels);
            cmd.SetComputeVectorArrayParam(cs, GlobalSdfScrollId, data.SdfScroll);
            cmd.SetComputeIntParam(cs, GlobalSdfUseMipTraceId, data.UseMipTrace);

            cmd.SetComputeTextureParam(cs, data.StepKernel, ShoreFieldMapId, data.ShoreField);
            cmd.SetComputeTextureParam(cs, data.StepKernel, ShoreHeightMapId, data.ShoreHeight);
            cmd.SetComputeTextureParam(cs, data.StepKernel, ShoreSmoothDepthMapId, data.ShoreSmoothDepth);
            cmd.SetComputeTextureParam(cs, data.StepKernel, OceanOrbitalArrayId, data.OceanOrbital);

            int pingPong = job.StartPingPongIndex;
            for (int step = 0; step < job.Substeps; step++)
            {
                TextureHandle prevTex = (pingPong & 1) == 0 ? data.StateA : data.StateB;
                TextureHandle nextTex = (pingPong & 1) == 0 ? data.StateB : data.StateA;

                int shiftX = step == 0 ? job.ScrollShift.x : 0;
                int shiftZ = step == 0 ? job.ScrollShift.y : 0;
                int hasHistory = (step == 0 && job.JumpedOutOfDomain) ? 0 : 1;
                int applyDisturbers = step == 0 ? 1 : 0;

                s_Int4Scratch[0] = job.Resolution;
                s_Int4Scratch[1] = job.Resolution;
                s_Int4Scratch[2] = job.DisturberCount;
                s_Int4Scratch[3] = step;
                cmd.SetComputeIntParams(cs, GridParamsId, s_Int4Scratch);
                s_Int4Scratch[0] = shiftX;
                s_Int4Scratch[1] = shiftZ;
                s_Int4Scratch[2] = hasHistory;
                s_Int4Scratch[3] = applyDisturbers;
                cmd.SetComputeIntParams(cs, ScrollShiftId, s_Int4Scratch);
                cmd.SetComputeTextureParam(cs, data.StepKernel, PrevStateId, prevTex);
                cmd.SetComputeTextureParam(cs, data.StepKernel, NextStateId, nextTex);
                cmd.DispatchCompute(cs, data.StepKernel, job.Groups, job.Groups, 1);

                pingPong ^= 1;
            }

            // Bake packed (h, dh/dx, dh/dz, foam) for single-tap linear sampling in ShallowWater.shader / Ocean.shader
            TextureHandle latestState = (pingPong & 1) == 0 ? data.StateA : data.StateB;
            s_Int4Scratch[0] = job.Resolution;
            s_Int4Scratch[1] = job.Resolution;
            s_Int4Scratch[2] = job.DisturberCount;
            s_Int4Scratch[3] = 0;
            cmd.SetComputeIntParams(cs, GridParamsId, s_Int4Scratch);
            cmd.SetComputeTextureParam(cs, data.BakeKernel, PrevStateId, latestState);
            cmd.SetComputeTextureParam(cs, data.BakeKernel, OutputFieldId, data.OutputField);
            cmd.DispatchCompute(cs, data.BakeKernel, job.Groups, job.Groups, 1);

            // Path B3: Full-framerate (60Hz) unified coastal foam advection & lifecycle on Async Compute
            if (job.IsCoastalOceanMode
                && data.StepCoastalFoamKernel >= 0
                && data.CoastalFoamA.IsValid()
                && data.CoastalFoamB.IsValid())
            {
                TextureHandle prevFoam = (job.StartCoastalFoamPingPong & 1) == 0 ? data.CoastalFoamA : data.CoastalFoamB;
                TextureHandle nextFoam = (job.StartCoastalFoamPingPong & 1) == 0 ? data.CoastalFoamB : data.CoastalFoamA;

                cmd.SetComputeVectorParam(cs, CoastalFoamPrevBoundsId, job.CoastalFoamPrevBounds);
                cmd.SetComputeVectorParam(cs, RockRunoffGridId, job.RockRunoffGrid);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams0Id, job.CoastalFoamParams0);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams1Id, job.CoastalFoamParams1);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams2Id, job.CoastalFoamParams2);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams3Id, job.CoastalFoamParams3);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams4Id, job.CoastalFoamParams4);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams5Id, job.CoastalFoamParams5);
                cmd.SetComputeVectorParam(cs, CoastalFoamParams6Id, job.CoastalFoamParams6);

                s_Int4Scratch[0] = 0;
                s_Int4Scratch[1] = 0;
                s_Int4Scratch[2] = job.HasCoastalFoamHistory ? 1 : 0;
                s_Int4Scratch[3] = 0;
                cmd.SetComputeIntParams(cs, ScrollShiftId, s_Int4Scratch);

                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, PrevStateId, latestState);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, BakedFieldReadId, data.OutputField);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, ShoreFieldMapId, data.ShoreField);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, ShoreHeightMapId, data.ShoreHeight);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, ShoreSmoothDepthMapId, data.ShoreSmoothDepth);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, OceanDisplacementArrayId, data.OceanDisp);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, OceanOrbitalArrayId, data.OceanOrbital);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, RockRunoffMapId, data.RockRunoff);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, CoastalFoamPrevId, prevFoam);
                cmd.SetComputeTextureParam(cs, data.StepCoastalFoamKernel, CoastalFoamNextId, nextFoam);
                cmd.DispatchCompute(cs, data.StepCoastalFoamKernel, job.Groups, job.Groups, 1);
            }
        }

        /// <summary>
        /// Clears simulation heightfield history cleanly to mirror calm on the next dispatch.
        /// </summary>
        public static void RequestResetHistory()
        {
            s_HasValidHistory = false;
            s_HasValidCoastalFoamHistory = false;
            s_LastEditorClock = -1.0;
        }

        private static double GetEditModeClockSeconds()
        {
#if UNITY_EDITOR
            return UnityEditor.EditorApplication.timeSinceStartup;
#else
            return Time.realtimeSinceStartupAsDouble;
#endif
        }

        /// <summary>
        /// Steps the 2D GPU Shallow Water simulation at most once per world frame and publishes
        /// global bindings for <c>ShallowWater.shader</c>. Zero managed allocations after warmup.
        /// </summary>
        public static void DispatchSimulation(
            CommandBuffer cmd,
            ContextContainer frameData,
            float? overrideDeltaTime = null)
        {
            if (cmd == null)
                return;

            EnsureKeyword();

            if (!VividShallowWaterSceneRegistry.HasAnyDomain)
            {
                DisableGlobalField(cmd);
                return;
            }

            Camera camera = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera != null && camera.cameraType == CameraType.Preview)
                return;

            VividShallowWaterDomain domain = VividShallowWaterSceneRegistry.ResolveDomain(camera);
            if (domain == null)
            {
                DisableGlobalField(cmd);
                return;
            }

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                {
                    DisableGlobalField(cmd);
                    return;
                }
            }

            int res = domain.GridResolution;
            bool reallocated = EnsureTextures(res);
            EnsureDisturberBuffer();

            EntityId domainId = domain.GetEntityId();
            float domainSize = Mathf.Max(domain.domainSizeMeters, 2.0f);
            float cellSize = domainSize / res;

            bool resetNeeded = reallocated
                || !s_HasValidHistory
                || s_LastDomainEntityId != domainId
                || Mathf.Abs(s_LastCellSize - cellSize) > 1e-4f;

            // Compute integer-texel snapped domain origin (keeps spatial resolution 100% invariant regardless of water mesh size)
            Vector3 anchor;
            if (domain.followMode == VividShallowWaterFollowMode.FollowTarget && domain.followTarget != null)
            {
                anchor = domain.followTarget.position;
            }
            else if ((domain.followMode == VividShallowWaterFollowMode.FollowActiveCamera
                      || domain.followMode == VividShallowWaterFollowMode.FollowTarget)
                     && camera != null)
            {
                Vector3 camPos = camera.transform.position;
                Vector3 camFwd = camera.transform.forward;
                camFwd.y = 0.0f;
                float fwdLenSq = camFwd.sqrMagnitude;
                Vector3 horizFwd = fwdLenSq > 1e-4f ? (camFwd / Mathf.Sqrt(fwdLenSq)) : Vector3.zero;
                anchor = camPos + horizFwd * (domainSize * Mathf.Clamp(domain.cameraForwardBias, 0.0f, 0.45f));
            }
            else
            {
                anchor = domain.transform.position;
            }
            float halfSize = domainSize * 0.5f;
            Vector2Int newOriginTexel = new Vector2Int(
                Mathf.RoundToInt((anchor.x - halfSize) / cellSize),
                Mathf.RoundToInt((anchor.z - halfSize) / cellSize));

            Vector2 originWS = new Vector2(newOriginTexel.x * cellSize, newOriginTexel.y * cellSize);
            float invSize = 1.0f / domainSize;
            float invRes = 1.0f / res;

            s_LastPublishedBounds = new Vector4(originWS.x, originWS.y, invSize, invSize);
            s_LastPublishedParams = new Vector4(
                1.0f,
                Mathf.Max(domain.outputHeightScale, 0.0f),
                Mathf.Max(domain.outputNormalScale, 0.0f),
                Mathf.Max(domain.outputFoamScale, 0.0f));
            s_LastPublishedTexel = new Vector4(invRes, invRes, cellSize, cellSize);

            if (resetNeeded)
            {
                int clearGroups = CoreUtils.DivRoundUp(res, GroupSize);
                s_Int4Scratch[0] = res; s_Int4Scratch[1] = res; s_Int4Scratch[2] = 0; s_Int4Scratch[3] = 0;
                cmd.SetComputeIntParams(s_Compute, GridParamsId, s_Int4Scratch);
                cmd.SetComputeTextureParam(s_Compute, s_ClearKernel, NextStateId, s_StateA);
                cmd.SetComputeTextureParam(s_Compute, s_ClearKernel, OutputFieldId, s_OutputField);
                cmd.DispatchCompute(s_Compute, s_ClearKernel, clearGroups, clearGroups, 1);
                cmd.SetComputeTextureParam(s_Compute, s_ClearKernel, NextStateId, s_StateB);
                cmd.DispatchCompute(s_Compute, s_ClearKernel, clearGroups, clearGroups, 1);

                s_PingPongIndex = 0;
                s_HasValidHistory = true;
                s_DomainOriginTexel = newOriginTexel;
                s_LastCellSize = cellSize;
                s_LastDomainEntityId = domainId;
            }

            // Decide whether to advance wave physics this render pass
            bool shouldStep = true;
            float dt;
            int currentFrame = Time.frameCount;

            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 1e-4f, MaxFrameDeltaSeconds);
            }
            else if (Application.isPlaying)
            {
                if (s_LastSimulatedFrame == currentFrame)
                {
                    BindGlobalField(cmd);
                    return;
                }
                dt = Mathf.Clamp(Time.deltaTime, 0.0f, MaxFrameDeltaSeconds);
                s_LastSimulatedFrame = currentFrame;
            }
            else
            {
                // Edit Mode: only step when a disturber is actively being dragged / settling or ambient rain is enabled.
                bool editorActive = domain.editorPreview
                    && (domain.rainRippleRate > 1e-4f
#if UNITY_EDITOR
                        || VividShallowWaterDisturber.IsEditorPreviewSimulating
#endif
                       );

                if (!editorActive)
                {
                    s_LastEditorClock = -1.0;
                    shouldStep = false;
                    dt = 0.0f;
                }
                else
                {
                    double now = GetEditModeClockSeconds();
                    double elapsed = now - s_LastEditorClock;
                    if (s_LastEditorClock >= 0.0 && elapsed >= 0.0 && elapsed < 0.004)
                    {
                        BindGlobalField(cmd);
                        return;
                    }

                    dt = (s_LastEditorClock < 0.0 || elapsed < 0.0)
                        ? (1.0f / 60.0f)
                        : Mathf.Clamp((float)elapsed, 1e-4f, MaxFrameDeltaSeconds);
                    s_LastEditorClock = now;
                }
            }

            if (!shouldStep || dt <= 1e-6f)
            {
                BindGlobalField(cmd);
                return;
            }

            s_SimTime += dt;

            // Collect & upload active disturbers and static obstacles (0 B GC)
            int count = Mathf.Min(VividShallowWaterSceneRegistry.CollectDisturbers(camera, s_DisturberScratch), MaxDisturbers);
            float waterY = domain.WaterSurfaceY;
            for (int i = 0; i < count; i++)
                s_DisturberGpuScratch[i] = s_DisturberScratch[i].PackGpuDataAndConsumeFrame(waterY, consumeTransient: true);
            if (count > 0)
                s_DisturberBuffer.SetData(s_DisturberGpuScratch, 0, 0, count);

            Vector2Int scrollShift = newOriginTexel - s_DomainOriginTexel;
            s_DomainOriginTexel = newOriginTexel;
            bool jumpedOutOfDomain = Mathf.Abs(scrollShift.x) >= res || Mathf.Abs(scrollShift.y) >= res;
            if (jumpedOutOfDomain)
                scrollShift = Vector2Int.zero;

            int substeps = Mathf.Clamp(domain.substeps, 1, 4);
            float dtSub = dt / substeps;
            int groups = CoreUtils.DivRoundUp(res, GroupSize);

            // Resolve GlobalSDF (prefer committed per-camera clipmap valid pre-graph; fallback to frameData if recorded)
            VividGlobalSdfCameraState committedSdf = null;
            VividGlobalSdfFrameData frameSdf = null;
            bool hasGlobalSdf = false;
            if (domain.enableGlobalSdfObstacles)
            {
                if (VividGlobalSdfClipmap.TryGetCommittedState(camera, out committedSdf) && IsCommittedSdfValid(committedSdf))
                {
                    hasGlobalSdf = true;
                }
                else if (frameData != null && frameData.Contains<VividGlobalSdfFrameData>())
                {
                    frameSdf = frameData.Get<VividGlobalSdfFrameData>();
                    hasGlobalSdf = IsFrameSdfValid(frameSdf);
                }
            }
            s_LastDispatchUsedGlobalSdf = hasGlobalSdf;

            using (new ProfilingScope(cmd, s_SimSampler))
            {
                cmd.SetComputeVectorParam(s_Compute, DomainBoundsId, new Vector4(originWS.x, originWS.y, cellSize, cellSize));
                cmd.SetComputeVectorParam(s_Compute, SimParamsId, new Vector4(dtSub, domain.waveSpeed, domain.waveDamping, domain.foamDecayRate));
                cmd.SetComputeVectorParam(s_Compute, RainParamsId, new Vector4(domain.rainRippleRate, s_SimTime, domain.maxWaveHeight, domain.absorbingBorderFraction));
                cmd.SetComputeVectorParam(s_Compute, SdfParamsId, new Vector4(
                    hasGlobalSdf ? 1.0f : 0.0f,
                    waterY + domain.sdfProbeHeightOffset,
                    domain.sdfObstacleThreshold,
                    domain.sdfShoreTransitionWidth));
                cmd.SetComputeVectorParam(s_Compute, SdfExtraId, new Vector4(
                    domain.sdfShoreDamping,
                    domain.sdfShoreLapFoam,
                    0.0f,
                    0.0f));
                cmd.SetComputeVectorParam(s_Compute, ShoreFieldParamsId, Vector4.zero);
                cmd.SetComputeVectorParam(s_Compute, CoastalParamsId, Vector4.zero);
                cmd.SetComputeVectorParam(s_Compute, CoastalExtraId, Vector4.zero);
                cmd.SetComputeVectorParam(s_Compute, OceanCascadePatchSizesId, Vector4.zero);
                cmd.SetComputeVectorParam(s_Compute, OceanCascadeParamsId, Vector4.zero);
                cmd.SetComputeVectorParam(s_Compute, ShoreDepthAttenParamsId, Vector4.zero);
                cmd.SetComputeVectorParam(s_Compute, OceanSwellShelterId, Vector4.zero);
                cmd.SetComputeBufferParam(s_Compute, s_StepKernel, DisturbersId, s_DisturberBuffer);
                cmd.SetComputeTextureParam(s_Compute, s_StepKernel, ShoreFieldMapId, s_Fallback2D);
                cmd.SetComputeTextureParam(s_Compute, s_StepKernel, ShoreHeightMapId, s_Fallback2D);
                cmd.SetComputeTextureParam(s_Compute, s_StepKernel, ShoreSmoothDepthMapId, s_Fallback2D);
                cmd.SetComputeTextureParam(s_Compute, s_StepKernel, OceanOrbitalArrayId, s_Fallback2DArray);
                BindGlobalSdf(cmd, s_Compute, s_StepKernel, hasGlobalSdf, committedSdf, frameSdf);

                for (int step = 0; step < substeps; step++)
                {
                    RenderTexture prevRT = (s_PingPongIndex & 1) == 0 ? s_StateA : s_StateB;
                    RenderTexture nextRT = (s_PingPongIndex & 1) == 0 ? s_StateB : s_StateA;

                    int shiftX = step == 0 ? scrollShift.x : 0;
                    int shiftZ = step == 0 ? scrollShift.y : 0;
                    int hasHistory = (step == 0 && jumpedOutOfDomain) ? 0 : 1;
                    int applyDisturbers = step == 0 ? 1 : 0;

                    s_Int4Scratch[0] = res; s_Int4Scratch[1] = res; s_Int4Scratch[2] = count; s_Int4Scratch[3] = step;
                    cmd.SetComputeIntParams(s_Compute, GridParamsId, s_Int4Scratch);
                    s_Int4Scratch[0] = shiftX; s_Int4Scratch[1] = shiftZ; s_Int4Scratch[2] = hasHistory; s_Int4Scratch[3] = applyDisturbers;
                    cmd.SetComputeIntParams(s_Compute, ScrollShiftId, s_Int4Scratch);
                    cmd.SetComputeTextureParam(s_Compute, s_StepKernel, PrevStateId, prevRT);
                    cmd.SetComputeTextureParam(s_Compute, s_StepKernel, NextStateId, nextRT);
                    cmd.DispatchCompute(s_Compute, s_StepKernel, groups, groups, 1);

                    s_PingPongIndex ^= 1;
                }

                // Bake packed (h, dh/dx, dh/dz, foam) for single-tap linear sampling in ShallowWater.shader
                RenderTexture latestState = (s_PingPongIndex & 1) == 0 ? s_StateA : s_StateB;
                s_Int4Scratch[0] = res; s_Int4Scratch[1] = res; s_Int4Scratch[2] = count; s_Int4Scratch[3] = 0;
                cmd.SetComputeIntParams(s_Compute, GridParamsId, s_Int4Scratch);
                cmd.SetComputeTextureParam(s_Compute, s_BakeKernel, PrevStateId, latestState);
                cmd.SetComputeTextureParam(s_Compute, s_BakeKernel, OutputFieldId, s_OutputField);
                cmd.DispatchCompute(s_Compute, s_BakeKernel, groups, groups, 1);
            }

            BindGlobalField(cmd);
        }

        private static void BindGlobalField(CommandBuffer cmd)
        {
            if (s_OutputField == null)
            {
                DisableGlobalField(cmd);
                return;
            }

            s_IsActiveThisFrame = true;
            cmd.SetKeyword(s_GlobalFieldKeyword, true);
            cmd.SetGlobalTexture(GlobalFieldTexId, s_OutputField);
            cmd.SetGlobalVector(GlobalBoundsId, s_LastPublishedBounds);
            cmd.SetGlobalVector(GlobalParamsId, s_LastPublishedParams);
            cmd.SetGlobalVector(GlobalTexelId, s_LastPublishedTexel);

            RenderTexture activeFoam = s_IsCoastalModeActive ? ActiveCoastalFoamTexture : null;
            if (activeFoam != null && s_LastPublishedFoamGrid.z > 1e-6f)
            {
                cmd.SetGlobalTexture(GlobalShoreFoamHistoryId, activeFoam);
                cmd.SetGlobalVector(GlobalShoreFoamGridId, s_LastPublishedFoamGrid);
            }
            else
            {
                cmd.SetGlobalTexture(GlobalShoreFoamHistoryId, Texture2D.blackTexture);
                cmd.SetGlobalVector(GlobalShoreFoamGridId, Vector4.zero);
            }
        }

        private static void DisableGlobalField(CommandBuffer cmd)
        {
            s_IsActiveThisFrame = false;
            cmd.SetKeyword(s_GlobalFieldKeyword, false);
            cmd.SetGlobalVector(GlobalParamsId, Vector4.zero);
            cmd.SetGlobalTexture(GlobalShoreFoamHistoryId, Texture2D.blackTexture);
            cmd.SetGlobalVector(GlobalShoreFoamGridId, Vector4.zero);
        }

        private static void EnsureKeyword()
        {
            if (!s_KeywordInitialized)
            {
                s_GlobalFieldKeyword = GlobalKeyword.Create(GlobalFieldKeywordName);
                s_KeywordInitialized = true;
            }
        }

        private static void EnsureDisturberBuffer()
        {
            if (s_DisturberBuffer == null || !s_DisturberBuffer.IsValid())
            {
                s_DisturberBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    MaxDisturbers,
                    VividShallowWaterDisturberGpuData.Stride);
                s_DisturberBuffer.SetData(s_DisturberGpuScratch);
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
                    name = "VividShallowWater_FallbackSdf3D",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackSdf3D.SetPixels(new[] { new Color(1000.0f, 0.0f, 0.0f, 0.0f) });
                s_FallbackSdf3D.Apply(false, true);
            }

            if (s_FallbackSdf3DRTH == null)
                s_FallbackSdf3DRTH = RTHandles.Alloc(s_FallbackSdf3D);

            if (s_Fallback2D == null)
            {
                s_Fallback2D = new Texture2D(1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None)
                {
                    name = "VividShallowWater_Fallback2D",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_Fallback2D.SetPixel(0, 0, Color.clear);
                s_Fallback2D.Apply(false, true);
            }

            if (s_Fallback2DRTH == null)
                s_Fallback2DRTH = RTHandles.Alloc(s_Fallback2D);

            if (s_Fallback2DArray == null)
            {
                s_Fallback2DArray = new Texture2DArray(1, 1, 1, GraphicsFormat.R16G16B16A16_SFloat, TextureCreationFlags.None)
                {
                    name = "VividShallowWater_Fallback2DArray",
                    wrapMode = TextureWrapMode.Repeat,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_Fallback2DArray.SetPixels(new[] { Color.clear }, 0);
                s_Fallback2DArray.Apply(false, true);
            }

            if (s_Fallback2DArrayRTH == null)
                s_Fallback2DArrayRTH = RTHandles.Alloc(s_Fallback2DArray);
        }

        private static bool IsCommittedSdfValid(VividGlobalSdfCameraState sdfState)
        {
            return sdfState != null
                && sdfState.Valid
                && sdfState.Pages != null
                && sdfState.Pages.IsValid()
                && sdfState.Textures != null
                && sdfState.Textures.Length >= VividGlobalSdfClipmap.LevelCount
                && sdfState.Textures[0]?.rt != null
                && sdfState.Textures[1]?.rt != null
                && sdfState.Textures[2]?.rt != null;
        }

        private static bool IsFrameSdfValid(VividGlobalSdfFrameData globalSdf)
        {
            return globalSdf != null
                && globalSdf.Recorded
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount
                && globalSdf.Pages != null
                && globalSdf.Pages.innerHandle.IsValid();
        }

        private static void BindGlobalSdf(
            CommandBuffer cmd,
            ComputeShader shader,
            int kernel,
            bool hasGlobalSdf,
            VividGlobalSdfCameraState committedSdf,
            VividGlobalSdfFrameData frameSdf)
        {
            if (hasGlobalSdf && committedSdf != null)
            {
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, committedSdf.Textures[0].rt);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, committedSdf.Textures[1].rt);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, committedSdf.Textures[2].rt);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId,
                    committedSdf.Mip?.rt != null ? (Texture)committedSdf.Mip.rt : s_FallbackSdf3D);
                cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, committedSdf.Pages);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, committedSdf.CommittedLevels);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, committedSdf.CommittedScroll);
                cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, committedSdf.Mip?.rt != null ? 1 : 0);
                return;
            }

            if (hasGlobalSdf && frameSdf != null)
            {
                Texture nearTex = frameSdf.Outputs[0]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                Texture midTex = frameSdf.Outputs[1]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                Texture farTex = frameSdf.Outputs[2]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                Texture mipTex = frameSdf.Mip?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                GraphicsBuffer pagesBuf = frameSdf.Pages.innerHandle;
                if (pagesBuf == null || !pagesBuf.IsValid())
                    pagesBuf = s_FallbackSdfPagesBuffer;

                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, nearTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, midTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, farTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, mipTex);
                cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, pagesBuf);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, frameSdf.Levels);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, frameSdf.Scroll);
                cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, frameSdf.Mip != null ? 1 : 0);
                return;
            }

            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, s_FallbackSdf3D);
            cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, s_FallbackSdfPagesBuffer);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, s_FallbackSdfLevels);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, s_FallbackSdfScroll);
            cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, 0);
        }

        private static bool EnsureTextures(int res)
        {
            if (s_AllocatedResolution == res
                && s_StateA != null && s_StateA.IsCreated() && s_StateARTH != null
                && s_StateB != null && s_StateB.IsCreated() && s_StateBRTH != null
                && s_OutputField != null && s_OutputField.IsCreated() && s_OutputFieldRTH != null)
            {
                return false;
            }

            DestroyRT(ref s_StateA, ref s_StateARTH);
            DestroyRT(ref s_StateB, ref s_StateBRTH);
            DestroyRT(ref s_OutputField, ref s_OutputFieldRTH);
            DestroyRT(ref s_CoastalFoamA, ref s_CoastalFoamARTH);
            DestroyRT(ref s_CoastalFoamB, ref s_CoastalFoamBRTH);

            s_StateA = CreateSimRT(res, "VividShallowWater_StateA", FilterMode.Point);
            s_StateB = CreateSimRT(res, "VividShallowWater_StateB", FilterMode.Point);
            s_OutputField = CreateSimRT(res, "VividShallowWater_Field", FilterMode.Bilinear);
            s_StateARTH = RTHandles.Alloc(s_StateA);
            s_StateBRTH = RTHandles.Alloc(s_StateB);
            s_OutputFieldRTH = RTHandles.Alloc(s_OutputField);
            s_AllocatedResolution = res;
            return true;
        }

        private static bool EnsureCoastalFoamTextures(int res, bool isCoastalMode)
        {
            if (!isCoastalMode)
            {
                if (s_CoastalFoamA != null || s_CoastalFoamB != null)
                {
                    DestroyRT(ref s_CoastalFoamA, ref s_CoastalFoamARTH);
                    DestroyRT(ref s_CoastalFoamB, ref s_CoastalFoamBRTH);
                    s_AllocatedCoastalFoamRes = 0;
                    s_HasValidCoastalFoamHistory = false;
                }
                return false;
            }

            if (s_AllocatedCoastalFoamRes == res
                && s_CoastalFoamA != null && s_CoastalFoamA.IsCreated() && s_CoastalFoamARTH != null
                && s_CoastalFoamB != null && s_CoastalFoamB.IsCreated() && s_CoastalFoamBRTH != null)
            {
                return false;
            }

            DestroyRT(ref s_CoastalFoamA, ref s_CoastalFoamARTH);
            DestroyRT(ref s_CoastalFoamB, ref s_CoastalFoamBRTH);

            s_CoastalFoamA = CreateSimRT(res, "VividShallowWater_CoastalFoamA", FilterMode.Bilinear);
            s_CoastalFoamB = CreateSimRT(res, "VividShallowWater_CoastalFoamB", FilterMode.Bilinear);
            s_CoastalFoamARTH = RTHandles.Alloc(s_CoastalFoamA);
            s_CoastalFoamBRTH = RTHandles.Alloc(s_CoastalFoamB);
            s_AllocatedCoastalFoamRes = res;
            s_HasValidCoastalFoamHistory = false;
            return true;
        }

        private static RenderTexture CreateSimRT(int res, string name, FilterMode filterMode)
        {
            var rt = new RenderTexture(res, res, 0, GraphicsFormat.R16G16B16A16_SFloat)
            {
                name = name,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = filterMode,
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
    }
}
