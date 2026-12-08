using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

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

        // Global shader bindings matching VividShallowWaterSampling.hlsl
        private static readonly int GlobalFieldTexId = Shader.PropertyToID("_VividShallowWaterField");
        private static readonly int GlobalBoundsId = Shader.PropertyToID("_VividShallowWaterBounds");
        private static readonly int GlobalParamsId = Shader.PropertyToID("_VividShallowWaterParams");
        private static readonly int GlobalTexelId = Shader.PropertyToID("_VividShallowWaterTexel");

        private static readonly List<VividShallowWaterDisturber> s_DisturberScratch = new(MaxDisturbers);
        private static readonly VividShallowWaterDisturberGpuData[] s_DisturberGpuScratch = new VividShallowWaterDisturberGpuData[MaxDisturbers];

        private static ComputeShader s_Compute;
        private static int s_ClearKernel = -1;
        private static int s_StepKernel = -1;
        private static int s_BakeKernel = -1;

        private static RenderTexture s_StateA;
        private static RenderTexture s_StateB;
        private static RenderTexture s_OutputField;
        private static GraphicsBuffer s_DisturberBuffer;
        private static GlobalKeyword s_GlobalFieldKeyword;
        private static bool s_KeywordInitialized;

        private static int s_AllocatedResolution;
        private static int s_PingPongIndex;
        private static bool s_HasValidHistory;
        private static int s_LastSimulatedFrame = -1;
        private static double s_LastEditorClock = -1.0;
        private static float s_SimTime;

        private static Vector2Int s_DomainOriginTexel;
        private static float s_LastCellSize;
        private static EntityId s_LastDomainEntityId;

        private static Vector4 s_LastPublishedBounds;
        private static Vector4 s_LastPublishedParams;
        private static Vector4 s_LastPublishedTexel;

        public static bool IsReady => s_Compute != null && s_ClearKernel >= 0 && s_StepKernel >= 0 && s_BakeKernel >= 0;
        public static RenderTexture ActiveFieldTexture => s_OutputField;
        public static Vector4 ActiveWorldBounds => s_LastPublishedBounds;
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

            s_Compute = VividShallowWaterResources.ResolveShallowWaterSimCompute();
            if (s_Compute != null)
            {
                s_ClearKernel = s_Compute.HasKernel("ClearShallowWaterCS") ? s_Compute.FindKernel("ClearShallowWaterCS") : -1;
                s_StepKernel = s_Compute.HasKernel("StepShallowWaterCS") ? s_Compute.FindKernel("StepShallowWaterCS") : -1;
                s_BakeKernel = s_Compute.HasKernel("BakeShallowWaterFieldCS") ? s_Compute.FindKernel("BakeShallowWaterFieldCS") : -1;
            }

            EnsureKeyword();
            EnsureDisturberBuffer();
        }

        public static void Deinitialize()
        {
            DestroyRT(ref s_StateA);
            DestroyRT(ref s_StateB);
            DestroyRT(ref s_OutputField);
            if (s_DisturberBuffer != null)
            {
                s_DisturberBuffer.Release();
                s_DisturberBuffer = null;
            }

            if (s_KeywordInitialized)
                Shader.DisableKeyword(s_GlobalFieldKeyword);

            s_Compute = null;
            s_ClearKernel = -1;
            s_StepKernel = -1;
            s_BakeKernel = -1;
            s_AllocatedResolution = 0;
            s_PingPongIndex = 0;
            s_HasValidHistory = false;
            s_LastSimulatedFrame = -1;
            s_LastEditorClock = -1.0;
            s_SimTime = 0.0f;
            s_LastCellSize = 0.0f;
            s_LastDomainEntityId = EntityId.None;
            s_LastPublishedBounds = Vector4.zero;
            s_LastPublishedParams = Vector4.zero;
            s_LastPublishedTexel = Vector4.zero;
        }

        /// <summary>
        /// Clears simulation heightfield history cleanly to mirror calm on the next dispatch.
        /// </summary>
        public static void RequestResetHistory()
        {
            s_HasValidHistory = false;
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

            // Compute integer-texel snapped domain origin
            Vector3 anchor = domain.followMode == VividShallowWaterFollowMode.FollowActiveCamera && camera != null
                ? camera.transform.position
                : domain.transform.position;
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
                cmd.SetComputeIntParams(s_Compute, GridParamsId, res, res, 0, 0);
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
            if (Mathf.Abs(scrollShift.x) >= res || Mathf.Abs(scrollShift.y) >= res)
                scrollShift = Vector2Int.zero;

            int substeps = Mathf.Clamp(domain.substeps, 1, 4);
            float dtSub = dt / substeps;
            int groups = CoreUtils.DivRoundUp(res, GroupSize);

            using (new ProfilingScope(cmd, s_SimSampler))
            {
                cmd.SetComputeVectorParam(s_Compute, DomainBoundsId, new Vector4(originWS.x, originWS.y, cellSize, cellSize));
                cmd.SetComputeVectorParam(s_Compute, SimParamsId, new Vector4(dtSub, domain.waveSpeed, domain.waveDamping, domain.foamDecayRate));
                cmd.SetComputeVectorParam(s_Compute, RainParamsId, new Vector4(domain.rainRippleRate, s_SimTime, domain.maxWaveHeight, domain.absorbingBorderFraction));
                cmd.SetComputeBufferParam(s_Compute, s_StepKernel, DisturbersId, s_DisturberBuffer);

                for (int step = 0; step < substeps; step++)
                {
                    RenderTexture prevRT = (s_PingPongIndex & 1) == 0 ? s_StateA : s_StateB;
                    RenderTexture nextRT = (s_PingPongIndex & 1) == 0 ? s_StateB : s_StateA;

                    int shiftX = step == 0 ? scrollShift.x : 0;
                    int shiftZ = step == 0 ? scrollShift.y : 0;
                    int applyDisturbers = step == 0 ? 1 : 0;

                    cmd.SetComputeIntParams(s_Compute, GridParamsId, res, res, count, step);
                    cmd.SetComputeIntParams(s_Compute, ScrollShiftId, shiftX, shiftZ, 1, applyDisturbers);
                    cmd.SetComputeTextureParam(s_Compute, s_StepKernel, PrevStateId, prevRT);
                    cmd.SetComputeTextureParam(s_Compute, s_StepKernel, NextStateId, nextRT);
                    cmd.DispatchCompute(s_Compute, s_StepKernel, groups, groups, 1);

                    s_PingPongIndex ^= 1;
                }

                // Bake packed (h, dh/dx, dh/dz, foam) for single-tap linear sampling in ShallowWater.shader
                RenderTexture latestState = (s_PingPongIndex & 1) == 0 ? s_StateA : s_StateB;
                cmd.SetComputeIntParams(s_Compute, GridParamsId, res, res, count, 0);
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

            cmd.SetKeyword(s_GlobalFieldKeyword, true);
            cmd.SetGlobalTexture(GlobalFieldTexId, s_OutputField);
            cmd.SetGlobalVector(GlobalBoundsId, s_LastPublishedBounds);
            cmd.SetGlobalVector(GlobalParamsId, s_LastPublishedParams);
            cmd.SetGlobalVector(GlobalTexelId, s_LastPublishedTexel);
        }

        private static void DisableGlobalField(CommandBuffer cmd)
        {
            cmd.SetKeyword(s_GlobalFieldKeyword, false);
            cmd.SetGlobalVector(GlobalParamsId, Vector4.zero);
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
        }

        private static bool EnsureTextures(int res)
        {
            if (s_AllocatedResolution == res
                && s_StateA != null && s_StateA.IsCreated()
                && s_StateB != null && s_StateB.IsCreated()
                && s_OutputField != null && s_OutputField.IsCreated())
            {
                return false;
            }

            DestroyRT(ref s_StateA);
            DestroyRT(ref s_StateB);
            DestroyRT(ref s_OutputField);

            s_StateA = CreateSimRT(res, "VividShallowWater_StateA", FilterMode.Point);
            s_StateB = CreateSimRT(res, "VividShallowWater_StateB", FilterMode.Point);
            s_OutputField = CreateSimRT(res, "VividShallowWater_Field", FilterMode.Bilinear);
            s_AllocatedResolution = res;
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

        private static void DestroyRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                CoreUtils.Destroy(rt);
                rt = null;
            }
        }
    }
}
