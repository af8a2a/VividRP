using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC World-Space Coastal Height &amp; 2D Jump Flooding Algorithm (JFA) Shore Distance Field System.
    /// Captures a cached camera-centered 256 m x 256 m top-down orthographic heightmap of all opaque scene geometry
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
        // Eight texels per metre. Recentring the shore capture moves by whole foam texels.
        private const int FoamResolution = 768;
        private const float FoamWorldSize = 96f;
        // 512x512 over 96m (~0.1875m/texel) world-space shallow-film rock overtopping & gravity runoff buffer.
        private const int RockRunoffResolution = 512;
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
        private static readonly int ShoreFieldGridId = Shader.PropertyToID("_ShoreFieldGrid");
        private static readonly int ShoreFieldOriginAndStepId = Shader.PropertyToID("_ShoreFieldOriginAndStep");
        private static readonly int ShoreExclusionCenterFwdId = Shader.PropertyToID("_ShoreExclusionCenterFwd");
        private static readonly int ShoreExclusionExtentsId = Shader.PropertyToID("_ShoreExclusionExtents");

        private static readonly ProfilingSampler s_CaptureSampler = new("Ocean.ShoreFieldCaptureAndJFA");
        private static readonly ProfilingSampler s_MoistureSampler = new("Ocean.SandMoisture");
        private static readonly ProfilingSampler s_RockRunoffSampler = new("Ocean.RockRunoffHistory");
        private static readonly ProfilingSampler s_FoamSampler = new("Ocean.ShoreFoamHistory");
        private static readonly int FoamHistoryId = Shader.PropertyToID("_VividOceanShoreFoamHistory");
        private static readonly int FoamGridId = Shader.PropertyToID("_VividOceanShoreFoamGrid");
        private static readonly int FoamPreviousId = Shader.PropertyToID("_OceanShoreFoamPrevious");
        private static readonly int FoamUpdateId = Shader.PropertyToID("_OceanShoreFoamUpdate");
        private static readonly int FoamHalfLifeId = Shader.PropertyToID("_ShoreFoamHalfLife");
        private static readonly int RockRunoffId = Shader.PropertyToID("_VividOceanRockRunoff");
        private static readonly int RockRunoffGridId = Shader.PropertyToID("_VividOceanRockRunoffGrid");
        private static readonly int RockRunoffPreviousId = Shader.PropertyToID("_OceanRockRunoffPrevious");
        private static readonly int RockRunoffUpdateId = Shader.PropertyToID("_OceanRockRunoffUpdate");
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
        private static RenderTexture s_DepthRT;
        private static RenderTexture s_JfaPingRT;
        private static RenderTexture s_JfaPongRT;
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
        private static RTHandle s_ShoreFoamHistory;
        private static RTHandle s_ShoreFoamNext;
        private static int s_FoamPass;
        private static bool s_HasShoreFoam;
        private static Vector2 s_ShoreFoamOrigin;
        private static float s_ShoreFoamTime;
        private static RTHandle s_RockRunoffHistory;
        private static RTHandle s_RockRunoffNext;
        private static int s_RockRunoffPass;
        private static bool s_HasRockRunoff;
        private static Vector2 s_RockRunoffOrigin;
        private static float s_RockRunoffTime;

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
            s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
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
            s_RockRunoffHistory?.Release();
            s_RockRunoffHistory = null;
            s_RockRunoffNext?.Release();
            s_RockRunoffNext = null;
            s_ShoreFoamHistory?.Release();
            s_ShoreFoamHistory = null;
            s_ShoreFoamNext?.Release();
            s_ShoreFoamNext = null;
            s_SandMoisture?.Release();
            s_SandMoisture = null;
            s_HeightRTH?.Release();
            s_HeightRTH = null;
            s_HistoryProperties = null;
            s_HistoryRenderer = null;
            s_HistoryShader = null;
            s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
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
            ReleaseRT(ref s_DepthRT);
            ReleaseRT(ref s_JfaPingRT);
            ReleaseRT(ref s_JfaPongRT);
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
                s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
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
                        s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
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

        internal static void PrepareShoreHistory(IRenderPass pass, out bool sand, out bool foam, out bool rockRunoff)
        {
            sand = foam = rockRunoff = false;
            if (!IsActive || !VividOceanSystem.IsActive)
                return;

            // Always import the cached shore field + cliff-protected smooth depth for ForwardRefractionPass
            // even when shoreline foam history passes are disabled (per-cascade FFT depth attenuation reads it!).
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
                s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
                return;
            }

            Material material = surface.sharedMaterial;
            if (material == null || !material.HasProperty(ShoreFoamLifecycleId) || !material.HasProperty(ShoreFoamModeId)
                || material.GetFloat(ShoreFoamModeId) <= 0.5f || material.GetFloat(ShoreFoamLifecycleId) <= 0f)
            {
                s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
                return;
            }

            // A shader reimport can add or remove a history pass without replacing the Shader object.
            if (s_HistoryShader != material.shader || s_HistoryPassCount != material.passCount)
            {
                s_HistoryShader = material.shader;
                s_HistoryPassCount = material.passCount;
                s_SandPass = material.FindPass("VividOceanSandMoisture");
                s_FoamPass = material.FindPass("VividOceanShoreFoamHistory");
                s_RockRunoffPass = material.FindPass("VividOceanRockRunoff");
            }
            if (s_HistoryRenderer != surface)
                s_HasMoisture = s_HasShoreFoam = s_HasRockRunoff = false;
            s_HistoryRenderer = surface;
            sand = s_SandPass >= 0 && material.HasProperty(SandHalfLifeId) && material.GetFloat(SandHalfLifeId) > 0f;
            foam = s_FoamPass >= 0 && material.HasProperty(FoamHalfLifeId) && material.GetFloat(FoamHalfLifeId) > 0f;
            rockRunoff = s_RockRunoffPass >= 0
                && material.HasProperty(RockCrashWashId) && material.GetFloat(RockCrashWashId) > 1e-3f
                && material.HasProperty(ShoreWetHeightId) && material.GetFloat(ShoreWetHeightId) > 1e-3f;
            s_HasMoisture &= sand;
            s_HasShoreFoam &= foam;
            s_HasRockRunoff &= rockRunoff;

            bool freezeForFrameDebugger = IsFrameDebuggerFrozen;

            if (freezeForFrameDebugger)
            {
                sand = sand && s_HasMoisture && s_SandMoisture != null && s_SandMoisture.rt != null && s_SandMoisture.rt.IsCreated();
                foam = foam && s_HasShoreFoam && s_ShoreFoamHistory != null && s_ShoreFoamHistory.rt != null && s_ShoreFoamHistory.rt.IsCreated();
                rockRunoff = rockRunoff && s_HasRockRunoff && s_RockRunoffHistory != null && s_RockRunoffHistory.rt != null && s_RockRunoffHistory.rt.IsCreated();
                if (sand)
                    PassRecorder.ImportTextureForPass(pass, s_SandMoisture, AccessFlags.Read);
                if (rockRunoff)
                    PassRecorder.ImportTextureForPass(pass, s_RockRunoffHistory, AccessFlags.Read);
                if (foam)
                    PassRecorder.ImportTextureForPass(pass, s_ShoreFoamHistory, AccessFlags.Read);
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
                EnsureRockRunoffTexture(ref s_RockRunoffHistory, "Ocean.RockRunoffA");
                EnsureRockRunoffTexture(ref s_RockRunoffNext, "Ocean.RockRunoffB");
                PassRecorder.ImportTextureForPass(pass, s_RockRunoffHistory, AccessFlags.ReadWrite);
                PassRecorder.ImportTextureForPass(pass, s_RockRunoffNext, AccessFlags.ReadWrite);
            }
            if (foam)
            {
                EnsureFoamTexture(ref s_ShoreFoamHistory, "Ocean.ShoreFoamA");
                EnsureFoamTexture(ref s_ShoreFoamNext, "Ocean.ShoreFoamB");
                PassRecorder.ImportTextureForPass(pass, s_ShoreFoamHistory, AccessFlags.Read);
                PassRecorder.ImportTextureForPass(pass, s_ShoreFoamNext, AccessFlags.ReadWrite);
            }
        }

        private static void EnsureFoamTexture(ref RTHandle texture, string name)
        {
            if (texture != null && texture.rt.IsCreated())
                return;

            texture?.Release();
            texture = RTHandles.Alloc(FoamResolution, FoamResolution, GraphicsFormat.R16G16B16A16_SFloat,
                filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: name);
            s_HasShoreFoam = false;
        }

        private static void EnsureRockRunoffTexture(ref RTHandle texture, string name)
        {
            if (texture != null && texture.rt.IsCreated())
                return;

            texture?.Release();
            texture = RTHandles.Alloc(RockRunoffResolution, RockRunoffResolution, GraphicsFormat.R16G16B16A16_SFloat,
                filterMode: FilterMode.Bilinear, wrapMode: TextureWrapMode.Clamp, name: name);
            s_HasRockRunoff = false;
        }

        // Run after the FFT fence, before either waterline draw. Rock runoff runs BEFORE shore foam
        // so FragShoreFoam reads freshly evolved leeward/windward rock splashback for closed-loop waterline foam.
        internal static void UpdateShoreHistory(CommandBuffer cmd, bool sand, bool foam, bool rockRunoff)
        {
            bool freezeForFrameDebugger = IsFrameDebuggerFrozen;
            if (!freezeForFrameDebugger && (sand || foam || rockRunoff))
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

            if (foam)
                UpdateShoreFoam(cmd, freezeForFrameDebugger);
            else
            {
                cmd.SetGlobalVector(FoamGridId, Vector4.zero);
                cmd.SetGlobalTexture(FoamHistoryId, Texture2D.blackTexture);
            }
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

        private static void UpdateShoreFoam(CommandBuffer cmd, bool freezeForFrameDebugger)
        {
            if (freezeForFrameDebugger)
            {
                if (s_HasShoreFoam && s_ShoreFoamHistory != null)
                {
                    cmd.SetGlobalVector(FoamGridId, new Vector4(s_ShoreFoamOrigin.x, s_ShoreFoamOrigin.y, 1f / FoamWorldSize, FoamWorldSize));
                    cmd.SetGlobalTexture(FoamHistoryId, s_ShoreFoamHistory.nameID);
                }
                else
                {
                    cmd.SetGlobalVector(FoamGridId, Vector4.zero);
                    cmd.SetGlobalTexture(FoamHistoryId, Texture2D.blackTexture);
                }
                return;
            }

            float now = VividOceanSystem.SimTime;
            Vector2 origin = s_CachedCenterXZ - Vector2.one * (FoamWorldSize * 0.5f);
            bool reset = !s_HasShoreFoam || now < s_ShoreFoamTime;
            float elapsed = reset ? 0f : now - s_ShoreFoamTime;
            cmd.SetGlobalVector(FoamGridId, new Vector4(origin.x, origin.y, 1f / FoamWorldSize, FoamWorldSize));
            if (reset || elapsed + 1e-4f >= HistoryIntervalSeconds || origin != s_ShoreFoamOrigin)
            {
                using (new ProfilingScope(cmd, s_FoamSampler))
                {
                    s_HistoryProperties.SetTexture(FoamPreviousId, reset ? (Texture)Texture2D.blackTexture : s_ShoreFoamHistory.rt);
                    s_HistoryProperties.SetVector(FoamUpdateId,
                        new Vector4(s_ShoreFoamOrigin.x, s_ShoreFoamOrigin.y, s_CachedSeaLevelY, reset ? -1f : elapsed));
                    cmd.SetRenderTarget(s_ShoreFoamNext.nameID, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
                    cmd.DrawProcedural(Matrix4x4.identity, s_HistoryRenderer.sharedMaterial, s_FoamPass,
                        MeshTopology.Triangles, 3, 1, s_HistoryProperties);
                }
                (s_ShoreFoamHistory, s_ShoreFoamNext) = (s_ShoreFoamNext, s_ShoreFoamHistory);
                s_ShoreFoamTime = now;
                s_ShoreFoamOrigin = origin;
                s_HasShoreFoam = true;
            }
            cmd.SetGlobalTexture(FoamHistoryId, s_ShoreFoamHistory.nameID);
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
            int capturePassCount = Mathf.Min(s_HeightCaptureMaterial.passCount, 3);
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

            var filteringSettings = new FilteringSettings(RenderQueueRange.opaque, activeCamera.cullingMask);
            var rlParams = new RendererListParams(cullResults, drawingSettings, filteringSettings);
            RendererList rendererList = context.CreateRendererList(ref rlParams);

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
                // 1. Render top-down orthographic world-Y heightmap via explicit world->clip bounds (never alters unity_MatrixVP)
                cmd.SetGlobalVector(ShoreCaptureBoundsId, new Vector4(centerX, centerZ, 1.0f / HalfSizeMeters, topY));
                cmd.SetGlobalVector(ShoreCaptureDepthRangeId, new Vector4(topY, 1.0f / spanY, seaLevelY, seaLevelY + 0.85f));
                cmd.SetRenderTarget(s_HeightRT, s_DepthRT);
                cmd.ClearRenderTarget(true, true, new Color(-100.0f, 0.0f, 0.0f, 1.0f));
                cmd.DrawRendererList(rendererList);

                // 1b. Strip suspended overhead slabs (wooden pier decks, bridges, canopies) so waves & foam
                //     flow naturally underneath them and elevated planks never register as coastal rock cliffs.
                //     Reuses already-allocated s_JfaPingRT / s_JfaPongRT before JFA starts (0 extra VRAM).
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldGridId, new Vector4(Resolution, seaLevelY, WorldSizeMeters, TexelSizeMeters));
                if (cleanOverhangs)
                {
                    cmd.SetRenderTarget(s_JfaPingRT, s_DepthRT);
                    cmd.ClearRenderTarget(true, true, new Color(10000.0f, 10000.0f, 0.0f, 1.0f));
                    cmd.DrawRendererList(undersideList);

                    cmd.SetGlobalTexture(ShoreUndersideTexId, s_JfaPingRT);
                    cmd.SetRenderTarget(s_JfaPongRT, s_DepthRT);
                    cmd.ClearRenderTarget(true, true, new Color(-100.0f, 0.0f, 0.0f, 1.0f));
                    cmd.DrawRendererList(waterlineList);

                    cmd.SetComputeTextureParam(s_JfaCompute, s_CleanOverhangsKernel, ShoreHeightTexRWId, s_HeightRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_CleanOverhangsKernel, ShoreUndersideTexId, s_JfaPingRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_CleanOverhangsKernel, ShoreWaterlineTexId, s_JfaPongRT);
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
                cmd.SetComputeTextureParam(s_JfaCompute, s_SeedKernel, ShoreJfaWriteId, s_JfaPingRT);
                cmd.DispatchCompute(s_JfaCompute, s_SeedKernel, groups, groups, 1);

                // 3. 9-step Jump Flooding (256 -> 128 -> 64 -> 32 -> 16 -> 8 -> 4 -> 2 -> 1)
                RenderTexture readRT = s_JfaPingRT;
                RenderTexture writeRT = s_JfaPongRT;
                for (int step = Resolution >> 1; step >= 1; step >>= 1)
                {
                    cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, step, exclusionCount));
                    cmd.SetComputeTextureParam(s_JfaCompute, s_StepKernel, ShoreJfaReadId, readRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_StepKernel, ShoreJfaWriteId, writeRT);
                    cmd.DispatchCompute(s_JfaCompute, s_StepKernel, groups, groups, 1);

                    RenderTexture tmp = readRT;
                    readRT = writeRT;
                    writeRT = tmp;
                }

                // 4. Finalize bilinear RGBA16F (shoreDistMeters, trueDepthMeters, shoreNormalX, shoreNormalZ)
                //    and seed cliff-protected (depth * weight, weight) into the spare JFA RT (writeRT).
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, 1.0f, exclusionCount));
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreHeightTexId, s_HeightRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreJfaReadId, readRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreFieldOutId, s_ShoreFieldRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreSmoothDepthSeedOutId, writeRT);
                cmd.DispatchCompute(s_JfaCompute, s_FinalizeKernel, groups, groups, 1);

                // 5. Separable 17-tap cliff-protected smooth depth (reusing writeRT -> readRT -> s_SmoothDepthRT)
                if (s_SmoothDepthHorizKernel >= 0 && s_SmoothDepthVertKernel >= 0 && s_SmoothDepthRT != null)
                {
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthHorizKernel, ShoreJfaReadId, writeRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthHorizKernel, ShoreJfaWriteId, readRT);
                    cmd.DispatchCompute(s_JfaCompute, s_SmoothDepthHorizKernel, groups, groups, 1);

                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthVertKernel, ShoreJfaReadId, readRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_SmoothDepthVertKernel, ShoreSmoothDepthOutId, s_SmoothDepthRT);
                    cmd.DispatchCompute(s_JfaCompute, s_SmoothDepthVertKernel, groups, groups, 1);
                }
            }

            return true;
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
            if (s_DepthRT == null || !s_DepthRT.IsCreated())
            {
                s_DepthRT = new RenderTexture(Resolution, Resolution, 24, RenderTextureFormat.Depth)
                {
                    name = "VividOceanShoreDepth",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_DepthRT.Create();
            }
            if (s_JfaPingRT == null || !s_JfaPingRT.IsCreated())
            {
                s_JfaPingRT = CreateRT("VividOceanShoreJfaPing", GraphicsFormat.R32G32_SFloat, DepthBits.None, true, FilterMode.Point);
            }
            if (s_JfaPongRT == null || !s_JfaPongRT.IsCreated())
            {
                s_JfaPongRT = CreateRT("VividOceanShoreJfaPong", GraphicsFormat.R32G32_SFloat, DepthBits.None, true, FilterMode.Point);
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
