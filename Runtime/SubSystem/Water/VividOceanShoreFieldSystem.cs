using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC World-Space Coastal Height &amp; 2D Jump Flooding Algorithm (JFA) Shore Distance Field System.
    /// Captures a cached camera-centered 256 m x 256 m top-down orthographic heightmap of solid scene geometry
    /// (MeshRenderers, Terrains, rocks, piers) and runs a 9-step 2D JFA compute pipeline to produce a bilinear
    /// <c>RGBA16F</c> world-space shore field:
    /// <list type="bullet">
    ///   <item><c>R</c>: exact view-independent horizontal distance to nearest shoreline (meters, 0 on land)</item>
    ///   <item><c>G</c>: exact view-independent vertical water depth straight down to seabed (meters)</item>
    ///   <item><c>B, A</c>: smooth 360-degree outward seaward shoreline normal XZ</item>
    /// </list>
    /// The height capture and JFA stay cached within 24 m of the window center.
    /// Tracked swash updates world-space sand moisture and a finer foam history during refraction.
    /// </summary>
    public static class VividOceanShoreFieldSystem
    {
        public const int Resolution = 512;
        public const float WorldSizeMeters = 256.0f;
        private const float HalfSizeMeters = WorldSizeMeters * 0.5f;
        private const float TexelSizeMeters = WorldSizeMeters / Resolution;
        private const float SnapStepMeters = 8.0f;
        private const float RecenterThresholdMeters = 24.0f;
        private const float HistoryIntervalSeconds = 1f / 20f;
        // 512x512 over 96m (~0.1875m/texel) world-space shallow-film rock overtopping & gravity runoff buffer.
        private const float FoamWorldSize = 96f;
        private const int RockRunoffResolution = 512;
        // A finer, integral-texel window for flow on the actual rock mesh. The
        // existing 96 m history remains the input to coastal splashback.
        private const float RockFilmExtent = 64f;
        private const float TopOffsetMeters = 64.0f;
        private const float BottomOffsetMeters = 48.0f;
        private const int MaxVesselExclusions = 8;

        private const string ShoreFieldKeywordName = "VIVID_OCEAN_SHORE_FIELD";

        private static readonly int ShoreFieldMapId = Shader.PropertyToID("_VividOceanShoreFieldMap");
        private static readonly int ShoreSmoothDepthMapId = Shader.PropertyToID("_VividOceanShoreSmoothDepthMap");
        private static readonly int ShoreFieldParamsId = Shader.PropertyToID("_VividOceanShoreFieldParams");
        private static readonly int ShoreDepthAttenParamsId = Shader.PropertyToID("_VividOceanShoreDepthAttenParams");
        private static readonly int ShoreCaptureBoundsId = Shader.PropertyToID("_ShoreCaptureBounds");
        private static readonly int ShoreCaptureDepthRangeId = Shader.PropertyToID("_ShoreCaptureDepthRange");

        private static readonly int ShoreHeightTexId = Shader.PropertyToID("_ShoreHeightTex");
        private static readonly int ShoreHeightTexRWId = Shader.PropertyToID("_ShoreHeightTexRW");
        private static readonly int ShoreUndersideTexId = Shader.PropertyToID("_ShoreUndersideTex");
        private static readonly int ShoreWaterlineTexId = Shader.PropertyToID("_ShoreWaterlineTex");
        private static readonly int ShoreJfaReadId = Shader.PropertyToID("_ShoreJfaRead");
        private static readonly int ShoreJfaWriteId = Shader.PropertyToID("_ShoreJfaWrite");
        private static readonly int ShoreFieldOutId = Shader.PropertyToID("_ShoreFieldOut");
        private static readonly int ShoreSmoothDepthSeedOutId = Shader.PropertyToID("_ShoreSmoothDepthSeedOut");
        private static readonly int ShoreSmoothDepthOutId = Shader.PropertyToID("_ShoreSmoothDepthOut");
        private static readonly int TempShoreDepthId = Shader.PropertyToID("_VividTempOceanShoreDepth");
        private static readonly int TempShoreJfaPingId = Shader.PropertyToID("_VividTempOceanShoreJfaPing");
        private static readonly int TempShoreJfaPongId = Shader.PropertyToID("_VividTempOceanShoreJfaPong");
        private static readonly int ShoreFieldGridId = Shader.PropertyToID("_ShoreFieldGrid");
        private static readonly int ShoreFieldOriginAndStepId = Shader.PropertyToID("_ShoreFieldOriginAndStep");
        private static readonly int ShoreExclusionCenterFwdId = Shader.PropertyToID("_ShoreExclusionCenterFwd");
        private static readonly int ShoreExclusionExtentsId = Shader.PropertyToID("_ShoreExclusionExtents");
        private static readonly int ShoreTerrainHeightTexId = Shader.PropertyToID("_ShoreTerrainHeightTex");
        private static readonly int ShoreTerrainHolesTexId = Shader.PropertyToID("_ShoreTerrainHolesTex");
        private static readonly int ShoreTerrainOriginId = Shader.PropertyToID("_ShoreTerrainOrigin");
        private static readonly int ShoreTerrainSizeAndInvXId = Shader.PropertyToID("_ShoreTerrainSizeAndInvX");
        private static readonly int ShoreTerrainHeightTexParamsId = Shader.PropertyToID("_ShoreTerrainHeightTexParams");
        private static readonly int ShoreTerrainInvSizeZAndFlagsId = Shader.PropertyToID("_ShoreTerrainInvSizeZAndFlags");

        private const int TerrainHeightCapturePassIndex = 3;

        private static readonly ProfilingSampler s_CaptureSampler = new("Ocean.ShoreFieldCaptureAndJFA");
        private static readonly ProfilingSampler s_MoistureSampler = new("Ocean.SandMoisture");
        private static readonly ProfilingSampler s_RockRunoffSampler = new("Ocean.RockRunoffHistory");
        private static readonly int RockRunoffId = Shader.PropertyToID("_VividOceanRockRunoff");
        private static readonly int RockRunoffGridId = Shader.PropertyToID("_VividOceanRockRunoffGrid");
        private static readonly int RockRunoffPreviousId = Shader.PropertyToID("_OceanRockRunoffPrevious");
        private static readonly int RockRunoffUpdateId = Shader.PropertyToID("_OceanRockRunoffUpdate");
        private static readonly ProfilingSampler s_RockFilmSampler = new("Ocean.RockFilmTransport");
        private static readonly int RockBedId = Shader.PropertyToID("_OceanRockBed");
        private static readonly int RockFilmId = Shader.PropertyToID("_OceanRockFilm");
        private static readonly int RockFilmGridId = Shader.PropertyToID("_OceanRockFilmGrid");
        private static readonly int RockFilmUpdateId = Shader.PropertyToID("_OceanRockFilmUpdate");
        private static readonly int RockFilmPreviousId = Shader.PropertyToID("_OceanRockFilmPrevious");
        private static readonly int RockCrashWashId = Shader.PropertyToID("_RockCrashWashIntensity");
        private static readonly int ShoreWetHeightId = Shader.PropertyToID("_ShoreWetHeight");
        private static readonly int SandMoistureId = Shader.PropertyToID("_VividOceanSandMoisture");
        private static readonly int SandHeightId = Shader.PropertyToID("_OceanSandHeight");
        private static readonly int SandUpdateId = Shader.PropertyToID("_OceanSandUpdate");
        private static readonly int SandHalfLifeId = Shader.PropertyToID("_SandDryHalfLife");
        private static readonly int ShoreFoamModeId = Shader.PropertyToID("_ShoreFoamMode");
        private static readonly int ShoreFoamLifecycleId = Shader.PropertyToID("_ShoreFoamLifecycle");

        private static readonly ShaderTagId[] s_CaptureShaderTags =
        {
            new("VividPreDepth"),
            new("VividGBuffer"),
            new("VividForward"),
            new("SRPDefaultUnlit"),
            new("UniversalForward"),
        };

        private static readonly Vector4[] s_ExclusionCenterFwd = new Vector4[MaxVesselExclusions];
        private static readonly Vector4[] s_ExclusionExtents = new Vector4[MaxVesselExclusions];
        private static readonly List<Renderer> s_PassiveFloats = new(MaxVesselExclusions);
        private static readonly List<Terrain> s_ScratchUnityTerrains = new(4);
        private static readonly HashSet<EntityId> s_DrawnTerrainIds = new();
        private static MaterialPropertyBlock s_TerrainCaptureProperties;

        private static Shader s_HeightCaptureShader;
        private static Material s_HeightCaptureMaterial;
        private static ComputeShader s_JfaCompute;
        private static int s_CleanOverhangsKernel = -1;
        private static int s_SeedKernel = -1;
        private static int s_StepKernel = -1;
        private static int s_FinalizeKernel = -1;
        private static int s_SmoothDepthHorizKernel = -1;
        private static int s_SmoothDepthVertKernel = -1;

        private static GameObject s_OrthoCameraGo;
        private static Camera s_OrthoCamera;

        private static RenderTexture s_HeightRT;
        private static RenderTexture s_ShoreFieldRT;
        private static RenderTexture s_SmoothDepthRT;
        private static RTHandle s_ShoreFieldRTH;
        private static RTHandle s_SmoothDepthRTH;
        private static RTHandle s_HeightRTH;
        private static RTHandle s_SandMoisture;
        private static MaterialPropertyBlock s_HistoryProperties;
        private static Renderer s_HistoryRenderer;
        private static Shader s_HistoryShader;
        private static int s_HistoryPassCount;
        private static int s_SandPass;
        private static bool s_HasMoisture;
        private static Vector2 s_MoistureOrigin;
        private static float s_MoistureTime;
        private static RTHandle s_RockRunoffHistory;
        private static RTHandle s_RockRunoffNext;
        private static int s_RockRunoffPass;
        private static bool s_HasRockRunoff;
        private static Vector2 s_RockRunoffOrigin;
        private static float s_RockRunoffTime;
        private static RTHandle s_RockBed;
        private static RTHandle s_RockFilm;
        private static RTHandle s_RockFilmNext;
        private static int s_RockFilmPass = -1;
        private static bool s_HasRockFilm;
        private static Vector2 s_RockFilmOrigin;
        private static float s_RockFilmTime;

        private static GlobalKeyword s_ShoreFieldKeyword;
        private static bool s_KeywordInitialized;

        private static bool s_HasValidCapture;
        private static bool s_IsActiveThisFrame;
        private static Vector2 s_CachedCenterXZ;
        private static float s_CachedSeaLevelY;
        private static ulong s_CachedSceneHandle;
        private static int s_CaptureCount;

        public static bool IsReady =>
            s_HeightCaptureMaterial != null
            && s_JfaCompute != null
            && s_SeedKernel >= 0
            && s_StepKernel >= 0
            && s_FinalizeKernel >= 0;

        public static bool IsActive => s_IsActiveThisFrame && s_HasValidCapture && s_ShoreFieldRT != null;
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
        public static Vector2 CachedOriginMinXZ => new(s_CachedCenterXZ.x - HalfSizeMeters, s_CachedCenterXZ.y - HalfSizeMeters);
        public static int TotalCaptureCount => s_CaptureCount;
        internal static RenderTexture ShoreFieldTexture => s_ShoreFieldRT;
        internal static RTHandle ShoreFieldRTHandle => s_ShoreFieldRTH;
        internal static RenderTexture SmoothDepthTexture => s_SmoothDepthRT;
        internal static RTHandle SmoothDepthRTHandle => s_SmoothDepthRTH;
        internal static RTHandle HeightRTHandle => s_HeightRTH;
        internal static RTHandle RockRunoffRTHandle => s_HasRockRunoff && s_RockRunoffHistory != null && s_RockRunoffHistory.rt != null && s_RockRunoffHistory.rt.IsCreated()
            ? s_RockRunoffHistory
            : null;
        internal static Vector4 ActiveRockRunoffGrid => s_HasRockRunoff
            ? new Vector4(s_RockRunoffOrigin.x, s_RockRunoffOrigin.y, 1f / FoamWorldSize, FoamWorldSize)
            : Vector4.zero;
        internal static Vector4 ActiveShoreFieldParams => new(
            s_CachedCenterXZ.x - HalfSizeMeters,
            s_CachedCenterXZ.y - HalfSizeMeters,
            1.0f / WorldSizeMeters,
            WorldSizeMeters);
        internal static float ActiveSeaLevelY => s_CachedSeaLevelY;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        /// <summary>
        /// Forces the cached world-space coastal shore field to re-capture on the next rendered frame.
        /// Call after procedurally rebuilding terrain, islands, or static coastal geometry in Editor scripts.
        /// </summary>
        public static void Invalidate()
        {
            s_HasValidCapture = false;
            s_HasMoisture = s_HasRockRunoff = false;
        }

        /// <summary>Exclude a small floating object without registering a wake or hull. Pair with UnregisterPassiveFloat.</summary>
        public static void RegisterPassiveFloat(Renderer renderer)
        {
            if (!renderer || s_PassiveFloats.Contains(renderer))
                return;
            s_PassiveFloats.Add(renderer);
            Invalidate();
        }

        public static void UnregisterPassiveFloat(Renderer renderer)
        {
            if (s_PassiveFloats.Remove(renderer))
                Invalidate();
        }

        public static void Initialize()
        {
            if (!s_KeywordInitialized)
            {
                s_ShoreFieldKeyword = GlobalKeyword.Create(ShoreFieldKeywordName);
                s_KeywordInitialized = true;
            }

            if (s_HeightCaptureShader == null)
                s_HeightCaptureShader = VividOceanResources.ResolveOceanShoreHeightCaptureShader();

            if (s_HeightCaptureMaterial == null && s_HeightCaptureShader != null && s_HeightCaptureShader.isSupported)
                s_HeightCaptureMaterial = CoreUtils.CreateEngineMaterial(s_HeightCaptureShader);

            if (s_JfaCompute == null)
            {
                s_JfaCompute = VividOceanResources.ResolveOceanShoreFieldJfaCompute();
                if (s_JfaCompute != null)
                {
                    s_CleanOverhangsKernel = s_JfaCompute.HasKernel("CleanSuspendedOverhangsCS") ? s_JfaCompute.FindKernel("CleanSuspendedOverhangsCS") : -1;
                    s_SeedKernel = s_JfaCompute.HasKernel("SeedShoreJfaCS") ? s_JfaCompute.FindKernel("SeedShoreJfaCS") : -1;
                    s_StepKernel = s_JfaCompute.HasKernel("StepShoreJfaCS") ? s_JfaCompute.FindKernel("StepShoreJfaCS") : -1;
                    s_FinalizeKernel = s_JfaCompute.HasKernel("FinalizeShoreJfaCS") ? s_JfaCompute.FindKernel("FinalizeShoreJfaCS") : -1;
                    s_SmoothDepthHorizKernel = s_JfaCompute.HasKernel("SmoothDepthHorizCS") ? s_JfaCompute.FindKernel("SmoothDepthHorizCS") : -1;
                    s_SmoothDepthVertKernel = s_JfaCompute.HasKernel("SmoothDepthVertCS") ? s_JfaCompute.FindKernel("SmoothDepthVertCS") : -1;
                }
            }
        }

        public static void Deinitialize()
        {
            s_RockBed?.Release();
            s_RockBed = null;
            s_RockFilm?.Release();
            s_RockFilm = null;
            s_RockFilmNext?.Release();
            s_RockFilmNext = null;
            s_HasRockFilm = false;
            s_RockFilmPass = -1;
            s_RockRunoffHistory?.Release();
            s_RockRunoffHistory = null;
            s_RockRunoffNext?.Release();
            s_RockRunoffNext = null;
            s_SandMoisture?.Release();
            s_SandMoisture = null;
            s_HeightRTH?.Release();
            s_HeightRTH = null;
            s_HistoryProperties = null;
            s_TerrainCaptureProperties = null;
            s_ScratchUnityTerrains.Clear();
            s_DrawnTerrainIds.Clear();
            s_HistoryRenderer = null;
            s_HistoryShader = null;
            s_HasMoisture = s_HasRockRunoff = false;
            if (s_ShoreFieldRTH != null)
            {
                s_ShoreFieldRTH.Release();
                s_ShoreFieldRTH = null;
            }
            if (s_SmoothDepthRTH != null)
            {
                s_SmoothDepthRTH.Release();
                s_SmoothDepthRTH = null;
            }
            ReleaseRT(ref s_HeightRT);
            ReleaseRT(ref s_ShoreFieldRT);
            ReleaseRT(ref s_SmoothDepthRT);

            if (s_HeightCaptureMaterial != null)
            {
                CoreUtils.Destroy(s_HeightCaptureMaterial);
                s_HeightCaptureMaterial = null;
            }
            if (s_OrthoCameraGo != null)
            {
                CoreUtils.Destroy(s_OrthoCameraGo);
                s_OrthoCameraGo = null;
                s_OrthoCamera = null;
            }

            s_HeightCaptureShader = null;
            s_JfaCompute = null;
            s_CleanOverhangsKernel = -1;
            s_SeedKernel = -1;
            s_StepKernel = -1;
            s_FinalizeKernel = -1;
            s_SmoothDepthHorizKernel = -1;
            s_SmoothDepthVertKernel = -1;
            s_HasValidCapture = false;
            s_IsActiveThisFrame = false;
            s_CachedSceneHandle = 0UL;
            s_CaptureCount = 0;
        }

        internal static void PrepareForRenderGraph(
            ScriptableRenderContext context,
            CommandBuffer cmd,
            ContextContainer frameData)
        {
            s_IsActiveThisFrame = false;
            if (cmd == null || frameData == null)
                return;

            Initialize();

            VividOceanSpectrumSettings settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null || !settings.isActiveAndEnabled || !IsReady || !SystemInfo.supportsComputeShaders)
            {
                s_HasMoisture = s_HasRockRunoff = false;
                cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                cmd.SetGlobalVector(ShoreDepthAttenParamsId, Vector4.zero);
                return;
            }

            VividCameraData cameraData = frameData.Contains<VividCameraData>() ? frameData.Get<VividCameraData>() : null;
            Camera camera = cameraData?.camera;
            if (camera == null || camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection)
            {
                if (s_HasValidCapture && s_ShoreFieldRT != null && s_SmoothDepthRT != null)
                    BindGlobals(cmd, settings);
                else
                {
                    cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                    cmd.SetGlobalVector(ShoreDepthAttenParamsId, Vector4.zero);
                }
                return;
            }

            if (IsFrameDebuggerFrozen)
            {
                if (s_HasValidCapture && s_ShoreFieldRT != null && s_ShoreFieldRT.IsCreated()
                    && s_SmoothDepthRT != null && s_SmoothDepthRT.IsCreated()
                    && s_HeightRT != null && s_HeightRT.IsCreated())
                {
                    s_ShoreFieldRTH ??= RTHandles.Alloc(s_ShoreFieldRT);
                    s_SmoothDepthRTH ??= RTHandles.Alloc(s_SmoothDepthRT);
                    s_IsActiveThisFrame = true;
                    BindGlobals(cmd, settings);
                }
                else
                {
                    cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                    cmd.SetGlobalVector(ShoreDepthAttenParamsId, Vector4.zero);
                }
                return;
            }

            EnsureResources();
            if (s_ShoreFieldRT == null || s_SmoothDepthRT == null || s_OrthoCamera == null)
            {
                cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                cmd.SetGlobalVector(ShoreDepthAttenParamsId, Vector4.zero);
                return;
            }

            Vector3 camPos = camera.transform.position;
            float seaLevelY = settings.seaLevelY;
            ulong sceneHandle = camera.scene.handle.GetRawData();

            if ((s_RockBed == null || !s_RockBed.rt.IsCreated()) && settings.TryGetComponent(out Renderer surface)
                && surface.enabled && RockWashEnabled(surface.sharedMaterial))
            {
                s_RockBed?.Release();
                s_RockBed = RTHandles.Alloc(Resolution, Resolution, GraphicsFormat.R32_SFloat,
                    filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: "Ocean.RockBed");
                s_HasRockFilm = false;
                s_HasValidCapture = false;
            }

            bool needsRecapture = !s_HasValidCapture
                || sceneHandle != s_CachedSceneHandle
                || Mathf.Abs(seaLevelY - s_CachedSeaLevelY) > 0.05f
                || Mathf.Abs(camPos.x - s_CachedCenterXZ.x) > RecenterThresholdMeters
                || Mathf.Abs(camPos.z - s_CachedCenterXZ.y) > RecenterThresholdMeters;

            if (needsRecapture)
            {
                float snappedX = Mathf.Round(camPos.x / SnapStepMeters) * SnapStepMeters;
                float snappedZ = Mathf.Round(camPos.z / SnapStepMeters) * SnapStepMeters;

                if (CaptureAndComputeShoreField(context, cmd, camera, snappedX, snappedZ, seaLevelY))
                {
                    if (sceneHandle != s_CachedSceneHandle || Mathf.Abs(seaLevelY - s_CachedSeaLevelY) > 0.05f)
                        s_HasMoisture = s_HasRockRunoff = false;
                    s_CachedCenterXZ = new Vector2(snappedX, snappedZ);
                    s_CachedSeaLevelY = seaLevelY;
                    s_CachedSceneHandle = sceneHandle;
                    s_HasValidCapture = true;
                    s_CaptureCount++;
                }
            }

            if (s_HasValidCapture)
            {
                s_IsActiveThisFrame = true;
                BindGlobals(cmd, settings);
            }
            else
            {
                cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                cmd.SetGlobalVector(ShoreDepthAttenParamsId, Vector4.zero);
            }
        }

        private static bool RockWashEnabled(Material material)
        {
            return material != null && material.HasProperty(RockCrashWashId) && material.GetFloat(RockCrashWashId) > 1e-3f
                && material.HasProperty(ShoreWetHeightId) && material.GetFloat(ShoreWetHeightId) > 1e-3f;
        }

        internal static void PrepareShoreHistory(IRenderPass pass, out bool sand, out bool rockRunoff)
        {
            sand = rockRunoff = false;
            if (!IsActive || !VividOceanSystem.IsActive)
                return;

            // Always import the cached shore field + cliff-protected smooth depth for ForwardRefractionPass
            // even when shoreline history passes are disabled (per-cascade FFT depth attenuation reads it!).
            if (s_HeightRT != null && s_HeightRT.IsCreated())
            {
                s_HeightRTH ??= RTHandles.Alloc(s_HeightRT);
                PassRecorder.ImportTextureForPass(pass, s_HeightRTH);
            }
            if (s_ShoreFieldRTH != null)
                PassRecorder.ImportTextureForPass(pass, s_ShoreFieldRTH);
            if (s_SmoothDepthRTH != null)
                PassRecorder.ImportTextureForPass(pass, s_SmoothDepthRTH);

            var settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null || !settings.TryGetComponent(out Renderer surface) || !surface.enabled)
            {
                s_HasMoisture = s_HasRockRunoff = false;
                return;
            }

            Material material = surface.sharedMaterial;
            if (material == null || !material.HasProperty(ShoreFoamLifecycleId) || !material.HasProperty(ShoreFoamModeId)
                || material.GetFloat(ShoreFoamModeId) <= 0.5f || material.GetFloat(ShoreFoamLifecycleId) <= 0f)
            {
                s_HasMoisture = s_HasRockRunoff = false;
                return;
            }

            // A shader reimport can add or remove a history pass without replacing the Shader object.
            if (s_HistoryShader != material.shader || s_HistoryPassCount != material.passCount)
            {
                s_HistoryShader = material.shader;
                s_HistoryPassCount = material.passCount;
                s_SandPass = material.FindPass("VividOceanSandMoisture");
                s_RockRunoffPass = material.FindPass("VividOceanRockRunoff");
                s_RockFilmPass = material.FindPass("VividOceanRockFilm");
            }
            if (s_HistoryRenderer != surface)
                s_HasMoisture = s_HasRockRunoff = false;
            s_HistoryRenderer = surface;
            rockRunoff = s_RockRunoffPass >= 0 && RockWashEnabled(material);
            // The signed R16 history also retains water on low rock shelves.
            // Disabling sand drying must not disable that short-lived film.
            sand = s_SandPass >= 0 && material.HasProperty(SandHalfLifeId)
                && (rockRunoff || material.GetFloat(SandHalfLifeId) > 0f);
            s_HasMoisture &= sand;
            s_HasRockRunoff &= rockRunoff;
            s_HasRockFilm &= s_HasRockRunoff && s_RockFilmPass >= 0;

            bool freezeForFrameDebugger = IsFrameDebuggerFrozen;

            if (freezeForFrameDebugger)
            {
                sand = sand && s_HasMoisture && s_SandMoisture != null && s_SandMoisture.rt != null && s_SandMoisture.rt.IsCreated();
                rockRunoff = rockRunoff && s_HasRockRunoff && s_RockRunoffHistory != null && s_RockRunoffHistory.rt != null && s_RockRunoffHistory.rt.IsCreated();
                if (sand)
                    PassRecorder.ImportTextureForPass(pass, s_SandMoisture, AccessFlags.Read);
                if (rockRunoff)
                    PassRecorder.ImportTextureForPass(pass, s_RockRunoffHistory, AccessFlags.Read);
                if (rockRunoff && s_HasRockFilm && s_RockFilm.rt.IsCreated() && s_RockBed.rt.IsCreated())
                {
                    PassRecorder.ImportTextureForPass(pass, s_RockBed, AccessFlags.Read);
                    PassRecorder.ImportTextureForPass(pass, s_RockFilm, AccessFlags.Read);
                }
                else
                    s_HasRockFilm = false;
                return;
            }

            if (sand)
            {
                if (s_SandMoisture == null || !s_SandMoisture.rt.IsCreated())
                {
                    s_SandMoisture?.Release();
                    s_SandMoisture = RTHandles.Alloc(Resolution, Resolution, GraphicsFormat.R16_SFloat,
                        filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Repeat, name: "Ocean.SandMoisture");
                    s_HasMoisture = false;
                }
                PassRecorder.ImportTextureForPass(pass, s_SandMoisture, AccessFlags.ReadWrite);
            }
            if (rockRunoff)
            {
                EnsureRockTexture(ref s_RockRunoffHistory, "Ocean.RockRunoffA", RockRunoffResolution, ref s_HasRockRunoff);
                EnsureRockTexture(ref s_RockRunoffNext, "Ocean.RockRunoffB", RockRunoffResolution, ref s_HasRockRunoff);
                PassRecorder.ImportTextureForPass(pass, s_RockRunoffHistory, AccessFlags.ReadWrite);
                PassRecorder.ImportTextureForPass(pass, s_RockRunoffNext, AccessFlags.ReadWrite);
                if (s_RockFilmPass >= 0 && s_RockBed != null)
                {
                    EnsureRockTexture(ref s_RockFilm, "Ocean.RockFilmA", Resolution, ref s_HasRockFilm);
                    EnsureRockTexture(ref s_RockFilmNext, "Ocean.RockFilmB", Resolution, ref s_HasRockFilm);
                    PassRecorder.ImportTextureForPass(pass, s_RockBed, AccessFlags.Read);
                    PassRecorder.ImportTextureForPass(pass, s_RockFilm, AccessFlags.ReadWrite);
                    PassRecorder.ImportTextureForPass(pass, s_RockFilmNext, AccessFlags.ReadWrite);
                }
            }
        }

        private static void EnsureRockTexture(ref RTHandle texture, string name, int size, ref bool hasHistory)
        {
            if (texture != null && texture.rt.IsCreated())
                return;

            texture?.Release();
            texture = RTHandles.Alloc(size, size, GraphicsFormat.R16G16B16A16_SFloat,
                filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: name);
            hasHistory = false;
        }

        // Run after the Async Compute FFT/SWE fence, before the waterline draw.
        // Coastal surface foam now evolves at 60Hz on Async Compute inside VividShallowWaterSystem (StepCoastalFoamCS),
        // reading the previous frame's RockRunoffHistory for closed-loop waterline splashback without stalling Graphics.
        internal static void UpdateShoreHistory(CommandBuffer cmd, bool sand, bool rockRunoff)
        {
            bool freezeForFrameDebugger = IsFrameDebuggerFrozen;
            if (!freezeForFrameDebugger && (sand || rockRunoff))
            {
                s_HistoryProperties ??= new MaterialPropertyBlock();
                s_HistoryRenderer.GetPropertyBlock(s_HistoryProperties);
            }
            if (sand)
                UpdateSandMoisture(cmd, freezeForFrameDebugger);
            else
                cmd.SetGlobalTexture(SandMoistureId, Texture2D.blackTexture);

            if (rockRunoff)
                UpdateRockRunoff(cmd, freezeForFrameDebugger);
            else
            {
                cmd.SetGlobalVector(RockRunoffGridId, Vector4.zero);
                cmd.SetGlobalTexture(RockRunoffId, Texture2D.blackTexture);
            }

            if (rockRunoff && s_RockFilmPass >= 0 && s_RockBed != null && (!freezeForFrameDebugger || s_HasRockFilm))
                UpdateRockFilm(cmd, freezeForFrameDebugger);
            else
            {
                s_HasRockFilm = false;
                cmd.SetGlobalVector(RockFilmGridId, Vector4.zero);
                cmd.SetGlobalTexture(RockFilmId, Texture2D.blackTexture);
                cmd.SetGlobalTexture(RockBedId, Texture2D.blackTexture);
            }
        }

        private static void UpdateRockFilm(CommandBuffer cmd, bool frozen)
        {
            Vector2 origin = frozen ? s_RockFilmOrigin : s_CachedCenterXZ - Vector2.one * (RockFilmExtent * 0.5f);
            cmd.SetGlobalTexture(RockBedId, s_RockBed.nameID);
            cmd.SetGlobalVector(RockFilmGridId, new Vector4(origin.x, origin.y, 1f / RockFilmExtent, RockFilmExtent));
            float now = VividOceanSystem.SimTime;
            float elapsed = now - s_RockFilmTime;
            if (!frozen && (!s_HasRockFilm || elapsed != 0f || origin != s_RockFilmOrigin))
            {
                using (new ProfilingScope(cmd, s_RockFilmSampler))
                {
                    if (!s_HasRockFilm || elapsed < 0f || elapsed > 0.5f)
                    {
                        cmd.SetRenderTarget(s_RockFilm.nameID, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                        cmd.ClearRenderTarget(false, true, Color.clear);
                    }
                    else
                    {
                        // Keep the donor-cell step below one texel. At a window shift
                        // reproject by an exact integer offset, once, even when paused.
                        float dt = Mathf.Min(elapsed, 0.12f);
                        int steps = Mathf.Clamp(Mathf.CeilToInt(dt / 0.025f - 1e-4f), 1, 5);
                        Vector2 shift = (origin - s_RockFilmOrigin) * (Resolution / RockFilmExtent);
                        for (int i = 0; i < steps; ++i)
                        {
                            s_HistoryProperties.SetTexture(RockFilmPreviousId, s_RockFilm.rt);
                            s_HistoryProperties.SetVector(RockFilmUpdateId, new Vector4(shift.x, shift.y, s_CachedSeaLevelY, dt / steps));
                            cmd.SetRenderTarget(s_RockFilmNext.nameID, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                            cmd.DrawProcedural(Matrix4x4.identity, s_HistoryRenderer.sharedMaterial, s_RockFilmPass,
                                MeshTopology.Triangles, 3, 1, s_HistoryProperties);
                            (s_RockFilm, s_RockFilmNext) = (s_RockFilmNext, s_RockFilm);
                            shift = Vector2.zero;
                        }
                    }
                    s_RockFilmTime = now;
                    s_RockFilmOrigin = origin;
                    s_HasRockFilm = true;
                }
            }
            cmd.SetGlobalTexture(RockFilmId, s_RockFilm.nameID);
        }

        private static void UpdateSandMoisture(CommandBuffer cmd, bool freezeForFrameDebugger)
        {
            if (freezeForFrameDebugger)
            {
                if (s_HasMoisture && s_SandMoisture != null)
                    cmd.SetGlobalTexture(SandMoistureId, s_SandMoisture.nameID);
                else
                    cmd.SetGlobalTexture(SandMoistureId, Texture2D.blackTexture);
                return;
            }

            float now = VividOceanSystem.SimTime;
            Vector2 origin = CachedOriginMinXZ;
            bool reset = !s_HasMoisture || now < s_MoistureTime;
            float elapsed = reset ? 0f : now - s_MoistureTime;
            // Throttle by simulation time so multiple cameras cannot soak the same step twice.
            if (reset || elapsed + 1e-4f >= HistoryIntervalSeconds || origin != s_MoistureOrigin)
            {
                using (new ProfilingScope(cmd, s_MoistureSampler))
                {
                    s_HistoryProperties.SetVector(SandUpdateId,
                        new Vector4(s_MoistureOrigin.x, s_MoistureOrigin.y, s_CachedSeaLevelY, elapsed));
                    cmd.SetRenderTarget(s_SandMoisture.nameID,
                        reset ? RenderBufferLoadAction.DontCare : RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
                    if (reset)
                        cmd.ClearRenderTarget(false, true, Color.clear);
                    cmd.DrawProcedural(Matrix4x4.identity, s_HistoryRenderer.sharedMaterial, s_SandPass,
                        MeshTopology.Triangles, 3, 1, s_HistoryProperties);
                }
                s_MoistureTime = now;
                s_MoistureOrigin = origin;
                s_HasMoisture = true;
            }
            cmd.SetGlobalTexture(SandMoistureId, s_SandMoisture.nameID);
        }

        private static void UpdateRockRunoff(CommandBuffer cmd, bool freezeForFrameDebugger)
        {
            if (freezeForFrameDebugger)
            {
                if (s_HasRockRunoff && s_RockRunoffHistory != null)
                {
                    cmd.SetGlobalVector(RockRunoffGridId, new Vector4(s_RockRunoffOrigin.x, s_RockRunoffOrigin.y, 1f / FoamWorldSize, FoamWorldSize));
                    cmd.SetGlobalTexture(RockRunoffId, s_RockRunoffHistory.nameID);
                }
                else
                {
                    cmd.SetGlobalVector(RockRunoffGridId, Vector4.zero);
                    cmd.SetGlobalTexture(RockRunoffId, Texture2D.blackTexture);
                }
                return;
            }

            float now = VividOceanSystem.SimTime;
            Vector2 origin = s_CachedCenterXZ - Vector2.one * (FoamWorldSize * 0.5f);
            bool reset = !s_HasRockRunoff || now < s_RockRunoffTime;
            float elapsed = reset ? 0f : now - s_RockRunoffTime;
            cmd.SetGlobalVector(RockRunoffGridId, new Vector4(origin.x, origin.y, 1f / FoamWorldSize, FoamWorldSize));
            if (reset || elapsed + 1e-4f >= HistoryIntervalSeconds || origin != s_RockRunoffOrigin)
            {
                using (new ProfilingScope(cmd, s_RockRunoffSampler))
                {
                    if (reset)
                    {
                        s_HistoryProperties.SetTexture(RockRunoffPreviousId, Texture2D.blackTexture);
                        s_HistoryProperties.SetVector(RockRunoffUpdateId,
                            new Vector4(origin.x, origin.y, s_CachedSeaLevelY, -1f));
                        cmd.SetRenderTarget(s_RockRunoffNext.nameID, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                        cmd.DrawProcedural(Matrix4x4.identity, s_HistoryRenderer.sharedMaterial, s_RockRunoffPass,
                            MeshTopology.Triangles, 3, 1, s_HistoryProperties);
                        (s_RockRunoffHistory, s_RockRunoffNext) = (s_RockRunoffNext, s_RockRunoffHistory);
                    }
                    else
                    {
                        float clampedTotal = Mathf.Min(elapsed, 0.12f);
                        int subSteps = clampedTotal > 0.036f ? 2 : 1;
                        float subDt = clampedTotal / subSteps;
                        for (int step = 0; step < subSteps; step++)
                        {
                            Vector2 prevOrigin = step == 0 ? s_RockRunoffOrigin : origin;
                            s_HistoryProperties.SetTexture(RockRunoffPreviousId, s_RockRunoffHistory.rt);
                            s_HistoryProperties.SetVector(RockRunoffUpdateId,
                                new Vector4(prevOrigin.x, prevOrigin.y, s_CachedSeaLevelY, subDt));
                            cmd.SetRenderTarget(s_RockRunoffNext.nameID, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                            cmd.DrawProcedural(Matrix4x4.identity, s_HistoryRenderer.sharedMaterial, s_RockRunoffPass,
                                MeshTopology.Triangles, 3, 1, s_HistoryProperties);
                            (s_RockRunoffHistory, s_RockRunoffNext) = (s_RockRunoffNext, s_RockRunoffHistory);
                        }
                    }
                }
                s_RockRunoffTime = now;
                s_RockRunoffOrigin = origin;
                s_HasRockRunoff = true;
            }
            cmd.SetGlobalTexture(RockRunoffId, s_RockRunoffHistory.nameID);
        }

        private static bool CaptureAndComputeShoreField(
            ScriptableRenderContext context,
            CommandBuffer cmd,
            Camera activeCamera,
            float centerX,
            float centerZ,
            float seaLevelY)
        {
#if UNITY_EDITOR
            // An async placeholder writes zero height. Caching that draw would turn
            // the whole bay into shoreline until the capture window moves.
            int capturePassCount = Mathf.Min(s_HeightCaptureMaterial.passCount, TerrainHeightCapturePassIndex + 1);
            for (int pass = 0; pass < capturePassCount; pass++)
            {
                if (!UnityEditor.ShaderUtil.IsPassCompiled(s_HeightCaptureMaterial, pass))
                {
                    UnityEditor.ShaderUtil.CompilePass(s_HeightCaptureMaterial, pass, forceSync: true);
                    if (!UnityEditor.ShaderUtil.IsPassCompiled(s_HeightCaptureMaterial, pass))
                        return false;
                }
            }
#endif

            float topY = seaLevelY + TopOffsetMeters;
            float spanY = TopOffsetMeters + BottomOffsetMeters;

            s_OrthoCamera.scene = activeCamera.scene;
            s_OrthoCamera.cullingMask = activeCamera.cullingMask;
            s_OrthoCamera.orthographic = true;
            s_OrthoCamera.orthographicSize = HalfSizeMeters;
            s_OrthoCamera.aspect = 1.0f;
            s_OrthoCamera.nearClipPlane = 0.5f;
            s_OrthoCamera.farClipPlane = spanY;
            s_OrthoCamera.ResetProjectionMatrix();

            Transform t = s_OrthoCamera.transform;
            t.position = new Vector3(centerX, topY, centerZ);
            t.rotation = Quaternion.Euler(90.0f, 0.0f, 0.0f);

            if (!s_OrthoCamera.TryGetCullingParameters(out ScriptableCullingParameters cullParams))
                return false;

            cullParams.isOrthographic = true;
            CullingResults cullResults = context.Cull(ref cullParams);

            var sortingSettings = new SortingSettings(s_OrthoCamera)
            {
                criteria = SortingCriteria.CommonOpaque
            };
            var drawingSettings = new DrawingSettings(s_CaptureShaderTags[0], sortingSettings)
            {
                overrideMaterial = s_HeightCaptureMaterial,
                overrideMaterialPassIndex = 0,
                enableInstancing = true,
                perObjectData = PerObjectData.None
            };
            for (int i = 1; i < s_CaptureShaderTags.Length; i++)
                drawingSettings.SetShaderPassName(i, s_CaptureShaderTags[i]);

            // The override material has no source alpha mask. Rasterizing cutout
            // cards as solid surfaces would replace the beach with the canopy.
            var solidQueues = RenderQueueRange.opaque;
            solidQueues.upperBound = (int)RenderQueue.AlphaTest - 1;
            var filteringSettings = new FilteringSettings(solidQueues, activeCamera.cullingMask);
            var rlParams = new RendererListParams(cullResults, drawingSettings, filteringSettings);
            RendererList rendererList = context.CreateRendererList(ref rlParams);
            // A renderer list is single-use, but both draws share the same cull.
            RendererList bedList = s_RockBed != null ? context.CreateRendererList(ref rlParams) : default;

            bool cleanOverhangs = s_CleanOverhangsKernel >= 0
                && s_HeightRT != null && s_HeightRT.enableRandomWrite
                && s_HeightCaptureMaterial.passCount >= 3;
            RendererList undersideList = default;
            RendererList waterlineList = default;
            if (cleanOverhangs)
            {
                var undersideSettings = drawingSettings;
                undersideSettings.overrideMaterialPassIndex = 1;
                var undersideParams = new RendererListParams(cullResults, undersideSettings, filteringSettings);
                undersideList = context.CreateRendererList(ref undersideParams);

                var waterlineSettings = drawingSettings;
                waterlineSettings.overrideMaterialPassIndex = 2;
                var waterlineParams = new RendererListParams(cullResults, waterlineSettings, filteringSettings);
                waterlineList = context.CreateRendererList(ref waterlineParams);
            }

            // Collect active moving vessel exclusion OBBs so cruising ships never leave frozen ghost islands in the cached shore map
            int exclusionCount = CollectVesselExclusions();

            float originMinX = centerX - HalfSizeMeters;
            float originMinZ = centerZ - HalfSizeMeters;
            int groups = (Resolution + 7) / 8;

            using (new ProfilingScope(cmd, s_CaptureSampler))
            {
                // Transient capture & JFA scratch RTs (-5.00 MiB persistent VRAM; pooled & released right after capture!)
                var depthDesc = new RenderTextureDescriptor(Resolution, Resolution, GraphicsFormat.None, 24)
                {
                    msaaSamples = 1,
                    useMipMap = false,
                    autoGenerateMips = false,
                    sRGB = false
                };
                var jfaDesc = new RenderTextureDescriptor(Resolution, Resolution, GraphicsFormat.R32G32_SFloat, 0)
                {
                    msaaSamples = 1,
                    useMipMap = false,
                    autoGenerateMips = false,
                    enableRandomWrite = true,
                    sRGB = false
                };
                cmd.GetTemporaryRT(TempShoreDepthId, depthDesc, FilterMode.Point);
                cmd.GetTemporaryRT(TempShoreJfaPingId, jfaDesc, FilterMode.Point);
                cmd.GetTemporaryRT(TempShoreJfaPongId, jfaDesc, FilterMode.Point);

                RenderTargetIdentifier depthId = TempShoreDepthId;
                RenderTargetIdentifier pingId = TempShoreJfaPingId;
                RenderTargetIdentifier pongId = TempShoreJfaPongId;

                // 1. Render top-down orthographic world-Y heightmap via explicit world->clip bounds (never alters unity_MatrixVP)
                cmd.SetGlobalVector(ShoreCaptureBoundsId, new Vector4(centerX, centerZ, 1.0f / HalfSizeMeters, topY));
                cmd.SetGlobalVector(ShoreCaptureDepthRangeId, new Vector4(topY, 1.0f / spanY, seaLevelY, seaLevelY + 0.85f));
                cmd.SetRenderTarget(s_HeightRT, depthId);
                cmd.ClearRenderTarget(true, true, new Color(-100.0f, 0.0f, 0.0f, 1.0f));
                cmd.DrawRendererList(rendererList);
                DrawActiveTerrainsToShoreCapture(cmd, activeCamera, centerX, centerZ, HalfSizeMeters);

                // Reuse the culled geometry and depth scratch at 12.5 cm per cell.
                // Leave the height map used by FFT attenuation and coastal foam intact.
                if (s_RockBed != null)
                {
                    float rockHalfExtent = RockFilmExtent * 0.5f;
                    cmd.SetGlobalVector(ShoreCaptureBoundsId, new Vector4(centerX, centerZ, 1.0f / rockHalfExtent, topY));
                    cmd.SetRenderTarget(s_RockBed.nameID, depthId);
                    cmd.ClearRenderTarget(true, true, new Color(-100.0f, 0.0f, 0.0f, 1.0f));
                    cmd.DrawRendererList(bedList);
                    DrawActiveTerrainsToShoreCapture(cmd, activeCamera, centerX, centerZ, rockHalfExtent);
                    cmd.SetGlobalVector(ShoreCaptureBoundsId, new Vector4(centerX, centerZ, 1.0f / HalfSizeMeters, topY));
                }

                // 1b. Strip suspended overhead slabs (wooden pier decks, bridges, canopies) so waves & foam
                //     flow naturally underneath them and elevated planks never register as coastal rock cliffs.
                //     Reuses transient pingId / pongId before JFA starts (0 extra VRAM).
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldGridId, new Vector4(Resolution, seaLevelY, WorldSizeMeters, TexelSizeMeters));
                if (cleanOverhangs)
                {
                    cmd.SetRenderTarget(pingId, depthId);
                    cmd.ClearRenderTarget(true, true, new Color(10000.0f, 10000.0f, 0.0f, 1.0f));
                    cmd.DrawRendererList(undersideList);

                    cmd.SetGlobalTexture(ShoreUndersideTexId, pingId);
                    cmd.SetRenderTarget(pongId, depthId);
                    cmd.ClearRenderTarget(true, true, new Color(-100.0f, 0.0f, 0.0f, 1.0f));
                    cmd.DrawRendererList(waterlineList);
                    // Terrain is the floor even where a neighbouring rock underside
                    // intersects it. Keep that height for the air-gap test in
                    // CleanSuspendedOverhangsCS instead of leaving a deep void.
                    DrawActiveTerrainsToShoreCapture(cmd, activeCamera, centerX, centerZ, HalfSizeMeters);

                    cmd.SetComputeTextureParam(s_JfaCompute, s_CleanOverhangsKernel, ShoreHeightTexRWId, s_HeightRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_CleanOverhangsKernel, ShoreUndersideTexId, pingId);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_CleanOverhangsKernel, ShoreWaterlineTexId, pongId);
                    cmd.DispatchCompute(s_JfaCompute, s_CleanOverhangsKernel, groups, groups, 1);
                }

                // 2. Seed 2D Jump Flooding Algorithm (JFA) land mask & exclude dynamic vessels
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, 1.0f, exclusionCount));
                if (exclusionCount > 0)
                {
                    cmd.SetComputeVectorArrayParam(s_JfaCompute, ShoreExclusionCenterFwdId, s_ExclusionCenterFwd);
                    cmd.SetComputeVectorArrayParam(s_JfaCompute, ShoreExclusionExtentsId, s_ExclusionExtents);
                }

                cmd.SetComputeTextureParam(s_JfaCompute, s_SeedKernel, ShoreHeightTexId, s_HeightRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_SeedKernel, ShoreJfaWriteId, pingId);
                cmd.DispatchCompute(s_JfaCompute, s_SeedKernel, groups, groups, 1);

                // 3. 9-step Jump Flooding (256 -> 128 -> 64 -> 32 -> 16 -> 8 -> 4 -> 2 -> 1)
                RenderTargetIdentifier readId = pingId;
                RenderTargetIdentifier writeId = pongId;
                for (int step = Resolution >> 1; step >= 1; step >>= 1)
                {
                    cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, step, exclusionCount));
                    cmd.SetComputeTextureParam(s_JfaCompute, s_StepKernel, ShoreJfaReadId, readId);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_StepKernel, ShoreJfaWriteId, writeId);
                    cmd.DispatchCompute(s_JfaCompute, s_StepKernel, groups, groups, 1);

                    RenderTargetIdentifier tmp = readId;
                    readId = writeId;
                    writeId = tmp;
                }

                // 4. Finalize bilinear RGBA16F (shoreDistMeters, trueDepthMeters, shoreNormalX, shoreNormalZ)
                //    and seed cliff-protected (depth * weight, weight) into the spare transient JFA RT (writeId).
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, 1.0f, exclusionCount));
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreHeightTexId, s_HeightRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreJfaReadId, readId);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreFieldOutId, s_ShoreFieldRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreSmoothDepthSeedOutId, writeId);
                cmd.DispatchCompute(s_JfaCompute, s_FinalizeKernel, groups, groups, 1);

                // 5. Separable 17-tap cliff-protected smooth depth (reusing writeId -> readId -> s_SmoothDepthRT)
                if (s_SmoothDepthHorizKernel >= 0 && s_SmoothDepthVertKernel >= 0 && s_SmoothDepthRT != null)
                {
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthHorizKernel, ShoreJfaReadId, writeId);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthHorizKernel, ShoreJfaWriteId, readId);
                    cmd.DispatchCompute(s_JfaCompute, s_SmoothDepthHorizKernel, groups, groups, 1);

                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthVertKernel, ShoreJfaReadId, readId);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthVertKernel, ShoreSmoothDepthOutId, s_SmoothDepthRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthVertKernel, ShoreFieldOutId, s_ShoreFieldRT);
                    cmd.DispatchCompute(s_JfaCompute, s_SmoothDepthVertKernel, groups, groups, 1);
                }

                cmd.ReleaseTemporaryRT(TempShoreJfaPongId);
                cmd.ReleaseTemporaryRT(TempShoreJfaPingId);
                cmd.ReleaseTemporaryRT(TempShoreDepthId);
            }

            return true;
        }

        private static void DrawActiveTerrainsToShoreCapture(
            CommandBuffer cmd,
            Camera activeCamera,
            float centerX,
            float centerZ,
            float halfSize)
        {
            if (s_HeightCaptureMaterial == null || TerrainHeightCapturePassIndex >= s_HeightCaptureMaterial.passCount)
                return;

            s_TerrainCaptureProperties ??= new MaterialPropertyBlock();
            s_DrawnTerrainIds.Clear();

            float minX = centerX - halfSize;
            float maxX = centerX + halfSize;
            float minZ = centerZ - halfSize;
            float maxZ = centerZ + halfSize;
            int cullingMask = activeCamera.cullingMask;
            bool filterByCameraScene = activeCamera.scene.IsValid();

            IReadOnlyList<VividTerrain> vividTerrains = VividTerrain.ActiveTerrains;
            for (int i = 0; i < vividTerrains.Count; i++)
            {
                VividTerrain vividTerrain = vividTerrains[i];
                if (vividTerrain == null || !vividTerrain.isActiveAndEnabled)
                    continue;
                if (filterByCameraScene && vividTerrain.gameObject.scene != activeCamera.scene)
                    continue;
                if ((cullingMask & (1 << vividTerrain.gameObject.layer)) == 0)
                    continue;

                UnityEngine.Terrain sourceTerrain = vividTerrain.SourceTerrain;
                if (sourceTerrain != null)
                    s_DrawnTerrainIds.Add(sourceTerrain.GetEntityId());

                Texture heightTex = null;
                Texture holesTex = null;
                Vector3 origin = vividTerrain.transform.position;
                Vector3 size = Vector3.zero;
                int validResolution = 0;
                bool isUnityHeightmap = false;

                if (sourceTerrain != null
                    && sourceTerrain.terrainData != null
                    && sourceTerrain.terrainData.heightmapTexture != null)
                {
                    TerrainData td = sourceTerrain.terrainData;
                    heightTex = td.heightmapTexture;
                    holesTex = td.holesTexture;
                    origin = sourceTerrain.transform.position;
                    size = td.size;
                    validResolution = td.heightmapResolution;
                    isUnityHeightmap = true;
                }
                else if (vividTerrain.Data != null && vividTerrain.Data.NormalizedHeightTexture != null)
                {
                    VividTerrainData vtd = vividTerrain.Data;
                    heightTex = vtd.NormalizedHeightTexture;
                    size = vtd.Size;
                    validResolution = vtd.SourceHeightmapResolution > 1
                        ? vtd.SourceHeightmapResolution
                        : heightTex.width;
                    isUnityHeightmap = false;
                }

                DrawSingleTerrainToShoreCapture(
                    cmd,
                    heightTex,
                    holesTex,
                    origin,
                    size,
                    validResolution,
                    isUnityHeightmap,
                    minX,
                    maxX,
                    minZ,
                    maxZ);
            }

            s_ScratchUnityTerrains.Clear();
            UnityEngine.Terrain.GetActiveTerrains(s_ScratchUnityTerrains);
            for (int i = 0; i < s_ScratchUnityTerrains.Count; i++)
            {
                UnityEngine.Terrain terrain = s_ScratchUnityTerrains[i];
                if (terrain == null || !terrain.isActiveAndEnabled || !terrain.drawHeightmap)
                    continue;
                if (s_DrawnTerrainIds.Contains(terrain.GetEntityId()))
                    continue;
                if (filterByCameraScene && terrain.gameObject.scene != activeCamera.scene)
                    continue;
                if ((cullingMask & (1 << terrain.gameObject.layer)) == 0)
                    continue;

                TerrainData td = terrain.terrainData;
                if (td == null || td.heightmapTexture == null)
                    continue;

                DrawSingleTerrainToShoreCapture(
                    cmd,
                    td.heightmapTexture,
                    td.holesTexture,
                    terrain.transform.position,
                    td.size,
                    td.heightmapResolution,
                    isUnityHeightmap: true,
                    minX,
                    maxX,
                    minZ,
                    maxZ);
            }
            s_ScratchUnityTerrains.Clear();
        }

        private static void DrawSingleTerrainToShoreCapture(
            CommandBuffer cmd,
            Texture heightTex,
            Texture holesTex,
            Vector3 origin,
            Vector3 size,
            int validResolution,
            bool isUnityHeightmap,
            float minX,
            float maxX,
            float minZ,
            float maxZ)
        {
            if (heightTex == null || size.x <= 1e-4f || size.z <= 1e-4f || validResolution < 2)
                return;

            if (origin.x + size.x < minX || origin.x > maxX || origin.z + size.z < minZ || origin.z > maxZ)
                return;

            s_TerrainCaptureProperties.Clear();
            s_TerrainCaptureProperties.SetTexture(ShoreTerrainHeightTexId, heightTex);
            s_TerrainCaptureProperties.SetTexture(
                ShoreTerrainHolesTexId,
                holesTex != null ? holesTex : Texture2D.whiteTexture);
            s_TerrainCaptureProperties.SetVector(
                ShoreTerrainOriginId,
                new Vector4(origin.x, origin.y, origin.z, 0.0f));
            s_TerrainCaptureProperties.SetVector(
                ShoreTerrainSizeAndInvXId,
                new Vector4(size.x, size.y, size.z, 1.0f / size.x));
            s_TerrainCaptureProperties.SetVector(
                ShoreTerrainHeightTexParamsId,
                new Vector4(
                    validResolution - 1,
                    1.0f / Mathf.Max(1, heightTex.width),
                    1.0f / Mathf.Max(1, heightTex.height),
                    isUnityHeightmap ? 1.0f : 0.0f));
            s_TerrainCaptureProperties.SetVector(
                ShoreTerrainInvSizeZAndFlagsId,
                new Vector4(1.0f / size.z, holesTex != null ? 1.0f : 0.0f, 0.0f, 0.0f));

            cmd.DrawProcedural(
                Matrix4x4.identity,
                s_HeightCaptureMaterial,
                TerrainHeightCapturePassIndex,
                MeshTopology.Triangles,
                3,
                1,
                s_TerrainCaptureProperties);
        }

        private static int CollectVesselExclusions()
        {
            var bodies = VividOceanBuoyancyBody.ActiveBodies;
            int count = 0;
            for (int i = 0; i < bodies.Count && count < MaxVesselExclusions; i++)
            {
                VividOceanBuoyancyBody body = bodies[i];
                if (body == null || !body.isActiveAndEnabled)
                    continue;

                Vector3 pos = body.transform.position;
                Vector3 fwd = body.transform.forward;
                fwd.y = 0.0f;
                float lenSq = fwd.x * fwd.x + fwd.z * fwd.z;
                if (lenSq > 1e-4f)
                {
                    float inv = 1.0f / Mathf.Sqrt(lenSq);
                    fwd.x *= inv;
                    fwd.z *= inv;
                }
                else
                {
                    fwd.x = 0.0f;
                    fwd.z = 1.0f;
                }

                // Pad hull footprint slightly (+1.6m) so masts, decks, and bow overhangs are completely excluded
                float halfW = Mathf.Max(body.pontoonHalfBeam, 1.0f) + 1.6f;
                float halfL = Mathf.Max(body.pontoonHalfLength, 2.0f) + 2.2f;
                s_ExclusionCenterFwd[count] = new Vector4(pos.x, pos.z, fwd.x, fwd.z);
                s_ExclusionExtents[count] = new Vector4(halfW, halfL, 0.0f, 0.0f);
                count++;
            }
            // Keep ships first. The shore map is cached, so only sample bounds on capture.
            for (int i = 0; i < s_PassiveFloats.Count && count < MaxVesselExclusions; i++)
            {
                Renderer floating = s_PassiveFloats[i];
                if (!floating || !floating.enabled || !floating.gameObject.activeInHierarchy)
                    continue;
                Bounds bounds = floating.bounds;
                s_ExclusionCenterFwd[count] = new Vector4(bounds.center.x, bounds.center.z, 0f, 1f);
                s_ExclusionExtents[count] = new Vector4(bounds.extents.x + TexelSizeMeters * 0.71f,
                    bounds.extents.z + TexelSizeMeters * 0.71f, 0f, 0f);
                count++;
            }
            return count;
        }

        private static void BindGlobals(CommandBuffer cmd, VividOceanSpectrumSettings settings)
        {
            float originMinX = s_CachedCenterXZ.x - HalfSizeMeters;
            float originMinZ = s_CachedCenterXZ.y - HalfSizeMeters;
            cmd.SetGlobalTexture(ShoreFieldMapId, s_ShoreFieldRT);
            cmd.SetGlobalTexture(ShoreSmoothDepthMapId, s_SmoothDepthRT != null ? (Texture)s_SmoothDepthRT : Texture2D.whiteTexture);
            cmd.SetGlobalTexture(SandHeightId, s_HeightRT);
            cmd.SetGlobalVector(ShoreFieldParamsId, new Vector4(originMinX, originMinZ, 1.0f / WorldSizeMeters, WorldSizeMeters));
            cmd.SetGlobalVector(ShoreDepthAttenParamsId, settings != null ? settings.CoastalDepthAttenParams : Vector4.zero);
            cmd.SetKeyword(in s_ShoreFieldKeyword, true);
        }

        private static void EnsureResources()
        {
            if (s_OrthoCameraGo == null || s_OrthoCamera == null)
            {
                s_OrthoCameraGo = new GameObject("VividOceanShoreFieldCamera")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_OrthoCamera = s_OrthoCameraGo.AddComponent<Camera>();
                s_OrthoCamera.enabled = false;
                s_OrthoCamera.clearFlags = CameraClearFlags.Nothing;
                s_OrthoCamera.orthographic = true;
                s_OrthoCamera.allowHDR = false;
                s_OrthoCamera.allowMSAA = false;
            }

            if (s_HeightRT == null || !s_HeightRT.IsCreated())
            {
                s_HeightRTH?.Release();
                s_HeightRTH = null;
                Invalidate();
                bool heightRandomWrite = SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, GraphicsFormatUsage.LoadStore);
                s_HeightRT = CreateRT("VividOceanShoreHeight", GraphicsFormat.R32_SFloat, DepthBits.None, heightRandomWrite, FilterMode.Point);
            }
            if (s_HeightRTH == null && s_HeightRT != null)
            {
                s_HeightRTH = RTHandles.Alloc(s_HeightRT);
            }
            if (s_ShoreFieldRT == null || !s_ShoreFieldRT.IsCreated())
            {
                if (s_ShoreFieldRTH != null)
                {
                    s_ShoreFieldRTH.Release();
                    s_ShoreFieldRTH = null;
                }
                s_ShoreFieldRT = CreateRT("VividOceanShoreField", GraphicsFormat.R16G16B16A16_SFloat, DepthBits.None, true, FilterMode.Bilinear);
            }
            if (s_ShoreFieldRTH == null && s_ShoreFieldRT != null)
            {
                s_ShoreFieldRTH = RTHandles.Alloc(s_ShoreFieldRT);
            }
            if (s_SmoothDepthRT == null || !s_SmoothDepthRT.IsCreated())
            {
                if (s_SmoothDepthRTH != null)
                {
                    s_SmoothDepthRTH.Release();
                    s_SmoothDepthRTH = null;
                }
                Invalidate();
                s_SmoothDepthRT = CreateRT("VividOceanShoreSmoothDepth", GraphicsFormat.R16_SFloat, DepthBits.None, true, FilterMode.Bilinear);
            }
            if (s_SmoothDepthRTH == null && s_SmoothDepthRT != null)
            {
                s_SmoothDepthRTH = RTHandles.Alloc(s_SmoothDepthRT);
            }
        }

        private static RenderTexture CreateRT(
            string name,
            GraphicsFormat format,
            DepthBits depthBits,
            bool randomWrite,
            FilterMode filterMode)
        {
            var desc = new RenderTextureDescriptor(Resolution, Resolution, format, (int)depthBits)
            {
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
                enableRandomWrite = randomWrite,
                sRGB = false
            };
            var rt = new RenderTexture(desc)
            {
                name = name,
                filterMode = filterMode,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt == null)
                return;
            rt.Release();
            CoreUtils.Destroy(rt);
            rt = null;
        }
    }
}
