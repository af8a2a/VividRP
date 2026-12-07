using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Runtime
{
    /// <summary>
    /// Owns and dispatches the real-time 3D fluid smoke GPU simulation (<c>FluidSmokeSim.compute</c>).
    /// Enforces single-step-per-world-frame gating so multiple cameras (GameView / SceneView / Probes)
    /// never double-advance the fluid, and allocates 0 B managed heap memory after resource warmup.
    /// </summary>
    public static class VividFluidSmokeSystem
    {
        public const int MaxEmittersPerVolume = 32;
        public const int MaxCollidersPerVolume = 32;

        private const int GroupSize = 4;
        private const float MaxFrameDeltaSeconds = 0.1f;

        private static readonly ProfilingSampler s_SimVolumeSampler = new("FluidSmoke.SimulateVolume");
        private static readonly ProfilingSampler s_DebugSliceSampler = new("FluidSmoke.DebugSlice");

        // Constant buffer & structured buffer IDs
        private static readonly int SimCBId = Shader.PropertyToID("VividFluidSmokeSimCB");
        private static readonly int FluidEmittersId = Shader.PropertyToID("_FluidEmitters");
        private static readonly int FluidCollidersId = Shader.PropertyToID("_FluidColliders");
        private static readonly int FluidAdvectDtSignId = Shader.PropertyToID("_FluidAdvectDtSign");
        private static readonly int FluidDebugSliceParamsId = Shader.PropertyToID("_FluidDebugSliceParams");

        // Texture IDs
        private static readonly int VelocityReadId = Shader.PropertyToID("_VelocityRead");
        private static readonly int VelocityAuxReadAId = Shader.PropertyToID("_VelocityAuxReadA");
        private static readonly int VelocityAuxReadBId = Shader.PropertyToID("_VelocityAuxReadB");
        private static readonly int CurlReadId = Shader.PropertyToID("_CurlRead");
        private static readonly int SolidSdfVelReadId = Shader.PropertyToID("_SolidSdfVelRead");
        private static readonly int DivergenceReadId = Shader.PropertyToID("_DivergenceRead");
        private static readonly int PressureReadId = Shader.PropertyToID("_PressureRead");
        private static readonly int DensityTempReadId = Shader.PropertyToID("_DensityTempRead");
        private static readonly int DensityAuxReadAId = Shader.PropertyToID("_DensityAuxReadA");
        private static readonly int DensityAuxReadBId = Shader.PropertyToID("_DensityAuxReadB");

        private static readonly int RwVelocityId = Shader.PropertyToID("_RWVelocity");
        private static readonly int RwSolidSdfVelId = Shader.PropertyToID("_RWSolidSdfVel");
        private static readonly int RwCurlId = Shader.PropertyToID("_RWCurl");
        private static readonly int RwDivergenceId = Shader.PropertyToID("_RWDivergence");
        private static readonly int RwPressureId = Shader.PropertyToID("_RWPressure");
        private static readonly int RwDensityTempId = Shader.PropertyToID("_RWDensityTemp");
        private static readonly int RwDebugSliceId = Shader.PropertyToID("_RWDebugSlice");

        // GlobalSDF IDs (matching GlobalSdf.hlsl)
        private static readonly int GlobalSdfMipId = Shader.PropertyToID("_GlobalSdfMip");
        private static readonly int GlobalSdfUseMipTraceId = Shader.PropertyToID("_GlobalSdfUseMipTrace");
        private static readonly int GlobalSdfNearId = Shader.PropertyToID("_GlobalSdfNear");
        private static readonly int GlobalSdfMiddleId = Shader.PropertyToID("_GlobalSdfMiddle");
        private static readonly int GlobalSdfFarId = Shader.PropertyToID("_GlobalSdfFar");
        private static readonly int GlobalSdfPagesId = Shader.PropertyToID("_GlobalSdfPages");
        private static readonly int GlobalSdfLevelsId = Shader.PropertyToID("_GlobalSdfLevels");
        private static readonly int GlobalSdfScrollId = Shader.PropertyToID("_GlobalSdfScroll");

        internal sealed class VolumeGpuState : IDisposable
        {
            public Vector3Int DensityResolution;
            public Vector3Int VelocityResolution;
            public bool HasMacCormackDensityAux;

            public RenderTexture VelocityA;
            public RenderTexture VelocityB;
            public RenderTexture VelocityAuxA;
            public RenderTexture VelocityAuxB;
            public RenderTexture SolidSdfVel;
            public RenderTexture Divergence;
            public RenderTexture PressureA;
            public RenderTexture PressureB;

            public RenderTexture DensityTempA;
            public RenderTexture DensityTempB;
            public RenderTexture DensityAuxA;
            public RenderTexture DensityAuxB;

            public int VelocityIndex;
            public int DensityIndex;
            public int PressureIndex;

            public bool NeedsClear = true;
            public int LastSimulatedFrame = -1;
            public int LastTouchedFrame = -1;
            public int SimTick;
            public float TimeAccumulator;
            public float SimTime;
            public double LastRealtimeSeconds = -1.0;

            public RenderTexture CurrentVelocity => (VelocityIndex & 1) == 0 ? VelocityA : VelocityB;
            public RenderTexture NextVelocity => (VelocityIndex & 1) == 0 ? VelocityB : VelocityA;

            public RenderTexture CurrentDensityTemp => (DensityIndex & 1) == 0 ? DensityTempA : DensityTempB;
            public RenderTexture NextDensityTemp => (DensityIndex & 1) == 0 ? DensityTempB : DensityTempA;

            public RenderTexture CurrentPressure => (PressureIndex & 1) == 0 ? PressureA : PressureB;
            public RenderTexture NextPressure => (PressureIndex & 1) == 0 ? PressureB : PressureA;

            public void SwapVelocity() => VelocityIndex ^= 1;
            public void SwapDensity() => DensityIndex ^= 1;
            public void SwapPressure() => PressureIndex ^= 1;

            public bool EnsureTextures(Vector3Int densityRes, Vector3Int velocityRes, bool needMacCormack)
            {
                bool resized = false;
                if (DensityResolution != densityRes
                    || DensityTempA == null || !DensityTempA.IsCreated()
                    || DensityTempB == null || !DensityTempB.IsCreated())
                {
                    DestroyRT(ref DensityTempA);
                    DestroyRT(ref DensityTempB);
                    DestroyRT(ref DensityAuxA);
                    DestroyRT(ref DensityAuxB);

                    DensityTempA = Create3D(densityRes, GraphicsFormat.R16G16_SFloat, "VividFluidDensityTempA");
                    DensityTempB = Create3D(densityRes, GraphicsFormat.R16G16_SFloat, "VividFluidDensityTempB");
                    DensityResolution = densityRes;
                    HasMacCormackDensityAux = false;
                    DensityIndex = 0;
                    NeedsClear = true;
                    resized = true;
                }

                if (needMacCormack && (!HasMacCormackDensityAux || DensityAuxA == null || !DensityAuxA.IsCreated() || DensityAuxB == null || !DensityAuxB.IsCreated()))
                {
                    DestroyRT(ref DensityAuxA);
                    DestroyRT(ref DensityAuxB);
                    DensityAuxA = Create3D(densityRes, GraphicsFormat.R16G16_SFloat, "VividFluidDensityAuxA");
                    DensityAuxB = Create3D(densityRes, GraphicsFormat.R16G16_SFloat, "VividFluidDensityAuxB");
                    HasMacCormackDensityAux = true;
                }
                else if (!needMacCormack && HasMacCormackDensityAux)
                {
                    DestroyRT(ref DensityAuxA);
                    DestroyRT(ref DensityAuxB);
                    HasMacCormackDensityAux = false;
                }

                if (VelocityResolution != velocityRes
                    || VelocityA == null || !VelocityA.IsCreated()
                    || VelocityB == null || !VelocityB.IsCreated()
                    || VelocityAuxA == null || !VelocityAuxA.IsCreated()
                    || VelocityAuxB == null || !VelocityAuxB.IsCreated()
                    || SolidSdfVel == null || !SolidSdfVel.IsCreated()
                    || Divergence == null || !Divergence.IsCreated()
                    || PressureA == null || !PressureA.IsCreated()
                    || PressureB == null || !PressureB.IsCreated())
                {
                    DestroyRT(ref VelocityA);
                    DestroyRT(ref VelocityB);
                    DestroyRT(ref VelocityAuxA);
                    DestroyRT(ref VelocityAuxB);
                    DestroyRT(ref SolidSdfVel);
                    DestroyRT(ref Divergence);
                    DestroyRT(ref PressureA);
                    DestroyRT(ref PressureB);

                    VelocityA = Create3D(velocityRes, GraphicsFormat.R16G16B16A16_SFloat, "VividFluidVelocityA");
                    VelocityB = Create3D(velocityRes, GraphicsFormat.R16G16B16A16_SFloat, "VividFluidVelocityB");
                    VelocityAuxA = Create3D(velocityRes, GraphicsFormat.R16G16B16A16_SFloat, "VividFluidVelocityAuxA");
                    VelocityAuxB = Create3D(velocityRes, GraphicsFormat.R16G16B16A16_SFloat, "VividFluidVelocityAuxB");
                    SolidSdfVel = Create3D(velocityRes, GraphicsFormat.R16G16B16A16_SFloat, "VividFluidSolidSdfVel");
                    Divergence = Create3D(velocityRes, GraphicsFormat.R16_SFloat, "VividFluidDivergence");
                    PressureA = Create3D(velocityRes, GraphicsFormat.R16_SFloat, "VividFluidPressureA");
                    PressureB = Create3D(velocityRes, GraphicsFormat.R16_SFloat, "VividFluidPressureB");
                    VelocityResolution = velocityRes;
                    VelocityIndex = 0;
                    PressureIndex = 0;
                    NeedsClear = true;
                    resized = true;
                }

                return resized;
            }

            public void Dispose()
            {
                DestroyRT(ref VelocityA);
                DestroyRT(ref VelocityB);
                DestroyRT(ref VelocityAuxA);
                DestroyRT(ref VelocityAuxB);
                DestroyRT(ref SolidSdfVel);
                DestroyRT(ref Divergence);
                DestroyRT(ref PressureA);
                DestroyRT(ref PressureB);
                DestroyRT(ref DensityTempA);
                DestroyRT(ref DensityTempB);
                DestroyRT(ref DensityAuxA);
                DestroyRT(ref DensityAuxB);
                DensityResolution = Vector3Int.zero;
                VelocityResolution = Vector3Int.zero;
                HasMacCormackDensityAux = false;
                NeedsClear = true;
            }
        }

        private static readonly Dictionary<EntityId, VolumeGpuState> s_VolumeStates = new(16);
        private static readonly List<EntityId> s_StaleVolumeIds = new(16);
        private static readonly List<VividFluidSmokeEmitter> s_EmitterScratch = new(MaxEmittersPerVolume);
        private static readonly List<VividFluidSmokeCollider> s_ColliderScratch = new(MaxCollidersPerVolume);
        private static readonly VividFluidSmokeEmitterGpuData[] s_EmitterGpuScratch = new VividFluidSmokeEmitterGpuData[MaxEmittersPerVolume];
        private static readonly VividFluidSmokeColliderGpuData[] s_ColliderGpuScratch = new VividFluidSmokeColliderGpuData[MaxCollidersPerVolume];
        private static readonly Vector4[] s_FallbackSdfLevels =
        {
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f)
        };
        private static readonly Vector4[] s_FallbackSdfScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private static readonly uint[] s_FallbackPages = new uint[1];

        private static ComputeShader s_SimCompute;
        private static int s_ClearVelocityKernel = -1;
        private static int s_ClearDensityKernel = -1;
        private static int s_BuildSolidKernel = -1;
        private static int s_EmitVelKernel = -1;
        private static int s_ComputeCurlKernel = -1;
        private static int s_ApplyVorticityKernel = -1;
        private static int s_AdvectVelSemiLagKernel = -1;
        private static int s_MacCormackVelKernel = -1;
        private static int s_ComputeDivKernel = -1;
        private static int s_PressureJacobiKernel = -1;
        private static int s_ProjectVelKernel = -1;
        private static int s_AdvectDensityKernel = -1;
        private static int s_MacCormackDensityKernel = -1;
        private static int s_EmitDensityKernel = -1;
        private static int s_DebugSliceKernel = -1;

        private static GraphicsBuffer s_EmitterBuffer;
        private static GraphicsBuffer s_ColliderBuffer;
        private static GraphicsBuffer s_FallbackGlobalSdfPagesBuffer;
        private static Texture3D s_FallbackSdf3D;

        private static bool s_Initialized;
        private static int s_LastPruneFrame = -1;

        public static bool IsReady =>
            s_SimCompute != null
            && s_ClearVelocityKernel >= 0
            && s_ClearDensityKernel >= 0
            && s_BuildSolidKernel >= 0
            && s_EmitVelKernel >= 0
            && s_ComputeCurlKernel >= 0
            && s_ApplyVorticityKernel >= 0
            && s_AdvectVelSemiLagKernel >= 0
            && s_MacCormackVelKernel >= 0
            && s_ComputeDivKernel >= 0
            && s_PressureJacobiKernel >= 0
            && s_ProjectVelKernel >= 0
            && s_AdvectDensityKernel >= 0
            && s_MacCormackDensityKernel >= 0
            && s_EmitDensityKernel >= 0
            && s_DebugSliceKernel >= 0;

        public static int ActiveGpuVolumeCount => s_VolumeStates.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (s_Initialized && IsReady)
                return;

            ResolveComputeAndKernels();
            EnsureSharedBuffers();
            s_Initialized = true;
        }

        public static void Deinitialize()
        {
            VividHeterogeneousVolumeRenderer.Deinitialize();

            foreach (var kvp in s_VolumeStates)
                kvp.Value?.Dispose();
            s_VolumeStates.Clear();
            s_StaleVolumeIds.Clear();

            ReleaseBuffer(ref s_EmitterBuffer);
            ReleaseBuffer(ref s_ColliderBuffer);
            ReleaseBuffer(ref s_FallbackGlobalSdfPagesBuffer);

            if (s_FallbackSdf3D != null)
            {
                CoreUtils.Destroy(s_FallbackSdf3D);
                s_FallbackSdf3D = null;
            }

            s_SimCompute = null;
            s_ClearVelocityKernel = -1;
            s_ClearDensityKernel = -1;
            s_BuildSolidKernel = -1;
            s_EmitVelKernel = -1;
            s_ComputeCurlKernel = -1;
            s_ApplyVorticityKernel = -1;
            s_AdvectVelSemiLagKernel = -1;
            s_MacCormackVelKernel = -1;
            s_ComputeDivKernel = -1;
            s_PressureJacobiKernel = -1;
            s_ProjectVelKernel = -1;
            s_AdvectDensityKernel = -1;
            s_MacCormackDensityKernel = -1;
            s_EmitDensityKernel = -1;
            s_DebugSliceKernel = -1;
            s_Initialized = false;
            s_LastPruneFrame = -1;
        }

        /// <summary>
        /// Collects active fluid smoke volumes for the current camera into <see cref="VividFluidSmokeFrameData"/>.
        /// Zero managed heap allocations after warmup.
        /// </summary>
        public static bool PrepareFrame(ContextContainer frameData)
        {
            if (frameData == null)
                return false;

            var smokeData = frameData.GetOrCreate<VividFluidSmokeFrameData>();
            var cameraData = frameData.Contains<VividCameraData>() ? frameData.Get<VividCameraData>() : null;
            var camera = cameraData?.camera;

            smokeData.activeVolumes.Clear();
            smokeData.activeSparseVolumes.Clear();
            smokeData.simulatedThisFrame = false;
            smokeData.renderedThisFrame = false;
            smokeData.compositedThisFrame = false;
            smokeData.compositeRadianceTex = null;

            var camFrameIndex = cameraData != null ? cameraData.frameIndex : -1;
            if (camera != null && camera.cameraType == CameraType.Preview)
            {
                smokeData.isActive = false;
                smokeData.updatedFrameCount = Time.frameCount;
                smokeData.updatedCameraFrameIndex = camFrameIndex;
                smokeData.updatedCameraId = camera.GetEntityId();
                return false;
            }

            var count = VividFluidSmokeSceneRegistry.CollectVolumes(camera, smokeData.activeVolumes);
            var sparseCount = VividSparseVolumeSceneRegistry.CollectVolumes(camera, smokeData.activeSparseVolumes);
            smokeData.isActive = count > 0 || sparseCount > 0;
            smokeData.updatedFrameCount = Time.frameCount;
            smokeData.updatedCameraFrameIndex = camFrameIndex;
            smokeData.updatedCameraId = camera != null ? camera.GetEntityId() : EntityId.None;

            if (count > 0)
                Initialize();
            if (sparseCount > 0)
                VividSparseVolumeStreamingManager.Initialize();

            return smokeData.isActive && (count == 0 || IsReady);
        }

        /// <summary>
        /// Dispatches fluid smoke simulation for all active volumes in <paramref name="smokeData"/>.
        /// Each volume advances at most once per <c>Time.frameCount</c> unless <paramref name="overrideDeltaTime"/>
        /// is explicitly supplied (for deterministic offline/scripted verification).
        /// </summary>
        public static void DispatchSimulation(
            CommandBuffer cmd,
            ContextContainer frameData,
            VividFluidSmokeFrameData smokeData,
            float? overrideDeltaTime = null)
        {
            if (cmd == null || smokeData == null || !smokeData.isActive || smokeData.activeVolumes.Count == 0)
                return;

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                    return;
            }

            EnsureSharedBuffers();

            var globalSdf = frameData != null && frameData.Contains<VividGlobalSdfFrameData>()
                ? frameData.Get<VividGlobalSdfFrameData>()
                : null;
            var currentFrame = Time.frameCount;

            for (int i = 0; i < smokeData.activeVolumes.Count; i++)
            {
                var volume = smokeData.activeVolumes[i];
                if (volume == null || !volume.isActiveAndEnabled)
                    continue;

                SimulateVolume(cmd, volume, globalSdf, currentFrame, overrideDeltaTime);
            }

            smokeData.simulatedThisFrame = true;
            PruneStaleVolumesIfNeeded(currentFrame);
        }

        /// <summary>
        /// Direct single-volume simulation helper for deterministic verification or standalone compute execution.
        /// </summary>
        public static bool SimulateSingleVolume(
            CommandBuffer cmd,
            VividFluidSmokeVolume volume,
            float? overrideDeltaTime = null)
        {
            return SimulateSingleVolume(cmd, volume, null, overrideDeltaTime);
        }

        internal static bool SimulateSingleVolume(
            CommandBuffer cmd,
            VividFluidSmokeVolume volume,
            VividGlobalSdfFrameData globalSdf,
            float? overrideDeltaTime = null)
        {
            if (cmd == null || volume == null || !volume.isActiveAndEnabled)
                return false;

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                    return false;
            }

            EnsureSharedBuffers();
            SimulateVolume(cmd, volume, globalSdf, Time.frameCount, overrideDeltaTime);
            return true;
        }

        internal static bool TryGetVolumeState(VividFluidSmokeVolume volume, out VolumeGpuState state)
        {
            if (volume == null)
            {
                state = null;
                return false;
            }

            return s_VolumeStates.TryGetValue(volume.GetEntityId(), out state) && state != null;
        }

        /// <summary>
        /// Exposes the current 3D Density/Temperature RenderTexture (<c>R16G16_SFloat</c>) for rendering or diagnostics.
        /// </summary>
        public static RenderTexture GetDensityTempTexture(VividFluidSmokeVolume volume)
        {
            return TryGetVolumeState(volume, out var state) ? state.CurrentDensityTemp : null;
        }

        /// <summary>
        /// Exposes the current 3D Velocity RenderTexture (<c>R16G16B16A16_SFloat</c>) for diagnostics or particle coupling.
        /// </summary>
        public static RenderTexture GetVelocityTexture(VividFluidSmokeVolume volume)
        {
            return TryGetVolumeState(volume, out var state) ? state.CurrentVelocity : null;
        }

        /// <summary>
        /// Exposes the current 3D Solid SDF/Velocity RenderTexture (<c>R16G16B16A16_SFloat</c>) for diagnostics.
        /// </summary>
        public static RenderTexture GetSolidSdfTexture(VividFluidSmokeVolume volume)
        {
            return TryGetVolumeState(volume, out var state) ? state.SolidSdfVel : null;
        }

        /// <summary>
        /// Writes a 2D diagnostic slice (mode: 0=Density, 1=Temperature, 2=Velocity, 3=SolidMask) into <paramref name="target2D"/>.
        /// </summary>
        public static bool DispatchDebugSlice(
            CommandBuffer cmd,
            VividFluidSmokeVolume volume,
            RenderTexture target2D,
            int sliceAxis = 2,
            float normalizedSlice = 0.5f,
            int mode = 0,
            float visScale = 1.0f)
        {
            if (cmd == null || target2D == null || !target2D.enableRandomWrite || !IsReady)
                return false;

            if (!TryGetVolumeState(volume, out var state)
                || state.CurrentDensityTemp == null
                || state.CurrentVelocity == null
                || state.SolidSdfVel == null)
            {
                return false;
            }

            using (new ProfilingScope(cmd, s_DebugSliceSampler))
            {
                cmd.SetComputeVectorParam(s_SimCompute, FluidDebugSliceParamsId, new Vector4(sliceAxis, normalizedSlice, mode, visScale));
                cmd.SetComputeTextureParam(s_SimCompute, s_DebugSliceKernel, DensityTempReadId, state.CurrentDensityTemp);
                cmd.SetComputeTextureParam(s_SimCompute, s_DebugSliceKernel, VelocityReadId, state.CurrentVelocity);
                cmd.SetComputeTextureParam(s_SimCompute, s_DebugSliceKernel, SolidSdfVelReadId, state.SolidSdfVel);
                cmd.SetComputeTextureParam(s_SimCompute, s_DebugSliceKernel, RwDebugSliceId, target2D);

                int gx = (target2D.width + 7) / 8;
                int gy = (target2D.height + 7) / 8;
                cmd.DispatchCompute(s_SimCompute, s_DebugSliceKernel, gx, gy, 1);
            }

            return true;
        }

        private static void SimulateVolume(
            CommandBuffer cmd,
            VividFluidSmokeVolume volume,
            VividGlobalSdfFrameData globalSdf,
            int currentFrame,
            float? overrideDeltaTime)
        {
            var id = volume.GetEntityId();
            if (!s_VolumeStates.TryGetValue(id, out var state))
            {
                state = new VolumeGpuState();
                s_VolumeStates[id] = state;
            }

            state.LastTouchedFrame = currentFrame;

            var densityRes = volume.GetClampedGridResolution();
            var velocityRes = volume.GetVelocityGridResolution();
            var useMacCormack = volume.advectionMethod == VividFluidAdvectionMethod.MacCormack;
            state.EnsureTextures(densityRes, velocityRes, useMacCormack);

            if (volume.ConsumeResetRequest())
            {
                state.NeedsClear = true;
                state.TimeAccumulator = 0.0f;
                state.SimTime = 0.0f;
            }

            var velGroupsX = (velocityRes.x + GroupSize - 1) / GroupSize;
            var velGroupsY = (velocityRes.y + GroupSize - 1) / GroupSize;
            var velGroupsZ = (velocityRes.z + GroupSize - 1) / GroupSize;

            var densGroupsX = (densityRes.x + GroupSize - 1) / GroupSize;
            var densGroupsY = (densityRes.y + GroupSize - 1) / GroupSize;
            var densGroupsZ = (densityRes.z + GroupSize - 1) / GroupSize;

            // Multi-camera guard: advance each volume at most once per world frame unless explicitly overridden.
            if (!overrideDeltaTime.HasValue && state.LastSimulatedFrame == currentFrame && !state.NeedsClear)
                return;

            var fixedDt = Mathf.Clamp(volume.fixedDeltaTime, 1.0f / 120.0f, 1.0f / 15.0f);
            int substeps;
            float stepDt;

            if (overrideDeltaTime.HasValue)
            {
                stepDt = Mathf.Clamp(overrideDeltaTime.Value, 1e-4f, MaxFrameDeltaSeconds);
                substeps = 1;
            }
            else if (!Application.isPlaying && !volume.simulateInEditMode)
            {
                substeps = 0;
                stepDt = fixedDt;
            }
            else
            {
                float frameDt;
                if (Application.isPlaying)
                {
                    frameDt = Mathf.Clamp(Time.deltaTime, 0.0f, MaxFrameDeltaSeconds);
                }
                else
                {
                    var now = Time.realtimeSinceStartupAsDouble;
                    frameDt = state.LastRealtimeSeconds < 0.0
                        ? fixedDt
                        : Mathf.Clamp((float)(now - state.LastRealtimeSeconds), 0.0f, MaxFrameDeltaSeconds);
                    state.LastRealtimeSeconds = now;
                }

                state.TimeAccumulator = Mathf.Min(state.TimeAccumulator + frameDt, fixedDt * volume.maxSubsteps);
                substeps = 0;
                while (state.TimeAccumulator >= fixedDt && substeps < volume.maxSubsteps)
                {
                    state.TimeAccumulator -= fixedDt;
                    substeps++;
                }

                // Ensure newly created volumes take at least one clear pass even before the first fixed step
                stepDt = fixedDt;
            }

            var hasGlobalSdf = volume.enableGlobalSdfCollision && IsGlobalSdfValid(globalSdf);

            // Gather overlapping emitters & colliders (zero-alloc)
            var emitterCount = Mathf.Min(
                VividFluidSmokeSceneRegistry.CollectOverlappingEmitters(volume, s_EmitterScratch),
                MaxEmittersPerVolume);
            var colliderCount = Mathf.Min(
                VividFluidSmokeSceneRegistry.CollectOverlappingColliders(volume, s_ColliderScratch),
                MaxCollidersPerVolume);

            var localToWorld = volume.GetMeterLocalToWorldMatrix();
            var worldToLocal = volume.GetMeterWorldToLocalMatrix();
            var worldSize = volume.GetWorldBoundsSizeMeters();
            var localExtent = worldSize * 0.5f;

            var densityVoxelSize = new Vector3(
                worldSize.x / densityRes.x,
                worldSize.y / densityRes.y,
                worldSize.z / densityRes.z);
            var velVoxelSize = new Vector3(
                worldSize.x / velocityRes.x,
                worldSize.y / velocityRes.y,
                worldSize.z / velocityRes.z);

            uint simFlags = 0u;
            if (hasGlobalSdf)
                simFlags |= VividFluidSmokeSimCB.FlagEnableGlobalSdfCollision;
            if (useMacCormack)
                simFlags |= VividFluidSmokeSimCB.FlagUseMacCormack;
            if (volume.windTurbulenceAmplitude > 1e-5f && volume.windTurbulenceFrequency > 1e-5f)
                simFlags |= VividFluidSmokeSimCB.FlagEnableWindTurbulence;

            using (new ProfilingScope(cmd, s_SimVolumeSampler))
            {
                if (state.NeedsClear)
                {
                    var clearCb = BuildSimCB(
                        volume, densityRes, velocityRes, localExtent, densityVoxelSize, velVoxelSize,
                        localToWorld, stepDt, state.SimTime, 0u, 0u, simFlags);
                    ConstantBuffer.Push(cmd, clearCb, s_SimCompute, SimCBId);

                    DispatchClearVelocity(cmd, state.VelocityA, state.PressureA, state.SolidSdfVel, velGroupsX, velGroupsY, velGroupsZ);
                    DispatchClearVelocity(cmd, state.VelocityB, state.PressureB, state.SolidSdfVel, velGroupsX, velGroupsY, velGroupsZ);
                    DispatchClearDensity(cmd, state.DensityTempA, densGroupsX, densGroupsY, densGroupsZ);
                    DispatchClearDensity(cmd, state.DensityTempB, densGroupsX, densGroupsY, densGroupsZ);

                    state.VelocityIndex = 0;
                    state.DensityIndex = 0;
                    state.PressureIndex = 0;
                    state.NeedsClear = false;
                }

                if (substeps <= 0)
                {
                    state.LastSimulatedFrame = currentFrame;
                    return;
                }

                // Update per-tick motion velocities & upload GPU primitive buffers once for this frame's substeps.
                var motionDt = stepDt * substeps;
                var motionTick = state.SimTick + 1;
                for (int e = 0; e < emitterCount; e++)
                {
                    s_EmitterScratch[e].UpdateMotionState(motionTick, motionDt);
                    s_EmitterGpuScratch[e] = s_EmitterScratch[e].PackGpuData(worldToLocal);
                }

                for (int c = 0; c < colliderCount; c++)
                {
                    s_ColliderScratch[c].UpdateMotionState(motionTick, motionDt);
                    s_ColliderGpuScratch[c] = s_ColliderScratch[c].PackGpuData(worldToLocal);
                }

                if (emitterCount > 0)
                    s_EmitterBuffer.SetData(s_EmitterGpuScratch, 0, 0, emitterCount);
                if (colliderCount > 0)
                    s_ColliderBuffer.SetData(s_ColliderGpuScratch, 0, 0, colliderCount);

                for (int step = 0; step < substeps; step++)
                {
                    state.SimTime += stepDt;
                    state.SimTick++;

                    var cb = BuildSimCB(
                        volume, densityRes, velocityRes, localExtent, densityVoxelSize, velVoxelSize,
                        localToWorld, stepDt, state.SimTime, (uint)emitterCount, (uint)colliderCount, simFlags);
                    ConstantBuffer.Push(cmd, cb, s_SimCompute, SimCBId);

                    // 1. BuildSolidBoundaryCS (GlobalSDF + dynamic colliders + domain walls)
                    BindGlobalSdf(cmd, s_SimCompute, s_BuildSolidKernel, hasGlobalSdf ? globalSdf : null);
                    cmd.SetComputeBufferParam(s_SimCompute, s_BuildSolidKernel, FluidCollidersId, s_ColliderBuffer);
                    cmd.SetComputeTextureParam(s_SimCompute, s_BuildSolidKernel, RwSolidSdfVelId, state.SolidSdfVel);
                    cmd.DispatchCompute(s_SimCompute, s_BuildSolidKernel, velGroupsX, velGroupsY, velGroupsZ);

                    // 2. EmitAndForcesVelocityCS
                    VividWindSystem.BindToCompute(cmd, s_SimCompute, s_EmitVelKernel);
                    cmd.SetComputeBufferParam(s_SimCompute, s_EmitVelKernel, FluidEmittersId, s_EmitterBuffer);
                    cmd.SetComputeBufferParam(s_SimCompute, s_EmitVelKernel, FluidCollidersId, s_ColliderBuffer);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitVelKernel, VelocityReadId, state.CurrentVelocity);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitVelKernel, DensityTempReadId, state.CurrentDensityTemp);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitVelKernel, SolidSdfVelReadId, state.SolidSdfVel);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitVelKernel, RwVelocityId, state.NextVelocity);
                    cmd.DispatchCompute(s_SimCompute, s_EmitVelKernel, velGroupsX, velGroupsY, velGroupsZ);
                    state.SwapVelocity();

                    // 3. Vorticity Confinement (optional)
                    if (volume.vorticityStrength > 1e-4f)
                    {
                        cmd.SetComputeTextureParam(s_SimCompute, s_ComputeCurlKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_ComputeCurlKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_ComputeCurlKernel, RwCurlId, state.VelocityAuxA);
                        cmd.DispatchCompute(s_SimCompute, s_ComputeCurlKernel, velGroupsX, velGroupsY, velGroupsZ);

                        cmd.SetComputeTextureParam(s_SimCompute, s_ApplyVorticityKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_ApplyVorticityKernel, CurlReadId, state.VelocityAuxA);
                        cmd.SetComputeTextureParam(s_SimCompute, s_ApplyVorticityKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_ApplyVorticityKernel, RwVelocityId, state.NextVelocity);
                        cmd.DispatchCompute(s_SimCompute, s_ApplyVorticityKernel, velGroupsX, velGroupsY, velGroupsZ);
                        state.SwapVelocity();
                    }

                    // 4. Velocity Advection (Semi-Lagrangian or Clamped MacCormack)
                    if (useMacCormack)
                    {
                        // Forward step: phiHat = Advect(phiN, +dt) -> VelocityAuxA
                        cmd.SetComputeFloatParam(s_SimCompute, FluidAdvectDtSignId, 1.0f);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, VelocityAuxReadAId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, RwVelocityId, state.VelocityAuxA);
                        cmd.DispatchCompute(s_SimCompute, s_AdvectVelSemiLagKernel, velGroupsX, velGroupsY, velGroupsZ);

                        // Reverse step: phiTilde = Advect(phiHat, -dt) -> VelocityAuxB
                        cmd.SetComputeFloatParam(s_SimCompute, FluidAdvectDtSignId, -1.0f);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, VelocityAuxReadAId, state.VelocityAuxA);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, RwVelocityId, state.VelocityAuxB);
                        cmd.DispatchCompute(s_SimCompute, s_AdvectVelSemiLagKernel, velGroupsX, velGroupsY, velGroupsZ);

                        // Clamped correction -> NextVelocity
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackVelKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackVelKernel, VelocityAuxReadAId, state.VelocityAuxA);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackVelKernel, VelocityAuxReadBId, state.VelocityAuxB);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackVelKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackVelKernel, RwVelocityId, state.NextVelocity);
                        cmd.DispatchCompute(s_SimCompute, s_MacCormackVelKernel, velGroupsX, velGroupsY, velGroupsZ);
                        state.SwapVelocity();
                    }
                    else
                    {
                        cmd.SetComputeFloatParam(s_SimCompute, FluidAdvectDtSignId, 1.0f);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, VelocityAuxReadAId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectVelSemiLagKernel, RwVelocityId, state.NextVelocity);
                        cmd.DispatchCompute(s_SimCompute, s_AdvectVelSemiLagKernel, velGroupsX, velGroupsY, velGroupsZ);
                        state.SwapVelocity();
                    }

                    // 5. Pressure Projection (ComputeDivergence -> Jacobi x N -> ProjectVelocity)
                    cmd.SetComputeTextureParam(s_SimCompute, s_ComputeDivKernel, VelocityReadId, state.CurrentVelocity);
                    cmd.SetComputeTextureParam(s_SimCompute, s_ComputeDivKernel, SolidSdfVelReadId, state.SolidSdfVel);
                    cmd.SetComputeTextureParam(s_SimCompute, s_ComputeDivKernel, RwDivergenceId, state.Divergence);
                    cmd.DispatchCompute(s_SimCompute, s_ComputeDivKernel, velGroupsX, velGroupsY, velGroupsZ);

                    // Warm-start pressure from previous step for faster convergence (UE EnforceWarmStart pattern)
                    int iterations = Mathf.Clamp(volume.pressureIterations, 4, 64);
                    for (int iter = 0; iter < iterations; iter++)
                    {
                        cmd.SetComputeTextureParam(s_SimCompute, s_PressureJacobiKernel, PressureReadId, state.CurrentPressure);
                        cmd.SetComputeTextureParam(s_SimCompute, s_PressureJacobiKernel, DivergenceReadId, state.Divergence);
                        cmd.SetComputeTextureParam(s_SimCompute, s_PressureJacobiKernel, SolidSdfVelReadId, state.SolidSdfVel);
                        cmd.SetComputeTextureParam(s_SimCompute, s_PressureJacobiKernel, RwPressureId, state.NextPressure);
                        cmd.DispatchCompute(s_SimCompute, s_PressureJacobiKernel, velGroupsX, velGroupsY, velGroupsZ);
                        state.SwapPressure();
                    }

                    cmd.SetComputeTextureParam(s_SimCompute, s_ProjectVelKernel, VelocityReadId, state.CurrentVelocity);
                    cmd.SetComputeTextureParam(s_SimCompute, s_ProjectVelKernel, PressureReadId, state.CurrentPressure);
                    cmd.SetComputeTextureParam(s_SimCompute, s_ProjectVelKernel, SolidSdfVelReadId, state.SolidSdfVel);
                    cmd.SetComputeTextureParam(s_SimCompute, s_ProjectVelKernel, RwVelocityId, state.NextVelocity);
                    cmd.DispatchCompute(s_SimCompute, s_ProjectVelKernel, velGroupsX, velGroupsY, velGroupsZ);
                    state.SwapVelocity();

                    // 6. Scalar Density & Temperature Advection
                    if (useMacCormack && state.HasMacCormackDensityAux)
                    {
                        cmd.SetComputeFloatParam(s_SimCompute, FluidAdvectDtSignId, 1.0f);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, DensityAuxReadAId, state.CurrentDensityTemp);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, RwDensityTempId, state.DensityAuxA);
                        cmd.DispatchCompute(s_SimCompute, s_AdvectDensityKernel, densGroupsX, densGroupsY, densGroupsZ);

                        cmd.SetComputeFloatParam(s_SimCompute, FluidAdvectDtSignId, -1.0f);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, DensityAuxReadAId, state.DensityAuxA);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, RwDensityTempId, state.DensityAuxB);
                        cmd.DispatchCompute(s_SimCompute, s_AdvectDensityKernel, densGroupsX, densGroupsY, densGroupsZ);

                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackDensityKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackDensityKernel, DensityTempReadId, state.CurrentDensityTemp);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackDensityKernel, DensityAuxReadAId, state.DensityAuxA);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackDensityKernel, DensityAuxReadBId, state.DensityAuxB);
                        cmd.SetComputeTextureParam(s_SimCompute, s_MacCormackDensityKernel, RwDensityTempId, state.NextDensityTemp);
                        cmd.DispatchCompute(s_SimCompute, s_MacCormackDensityKernel, densGroupsX, densGroupsY, densGroupsZ);
                        state.SwapDensity();
                    }
                    else
                    {
                        cmd.SetComputeFloatParam(s_SimCompute, FluidAdvectDtSignId, 1.0f);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, VelocityReadId, state.CurrentVelocity);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, DensityAuxReadAId, state.CurrentDensityTemp);
                        cmd.SetComputeTextureParam(s_SimCompute, s_AdvectDensityKernel, RwDensityTempId, state.NextDensityTemp);
                        cmd.DispatchCompute(s_SimCompute, s_AdvectDensityKernel, densGroupsX, densGroupsY, densGroupsZ);
                        state.SwapDensity();
                    }

                    // 7. Emit & Dissipate Density/Temperature + Solid Masking
                    cmd.SetComputeBufferParam(s_SimCompute, s_EmitDensityKernel, FluidEmittersId, s_EmitterBuffer);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitDensityKernel, DensityTempReadId, state.CurrentDensityTemp);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitDensityKernel, SolidSdfVelReadId, state.SolidSdfVel);
                    cmd.SetComputeTextureParam(s_SimCompute, s_EmitDensityKernel, RwDensityTempId, state.NextDensityTemp);
                    cmd.DispatchCompute(s_SimCompute, s_EmitDensityKernel, densGroupsX, densGroupsY, densGroupsZ);
                    state.SwapDensity();
                }

                state.LastSimulatedFrame = currentFrame;
            }
        }

        private static VividFluidSmokeSimCB BuildSimCB(
            VividFluidSmokeVolume volume,
            Vector3Int densityRes,
            Vector3Int velocityRes,
            Vector3 localExtent,
            Vector3 densityVoxelSize,
            Vector3 velVoxelSize,
            Matrix4x4 localToWorld,
            float dt,
            float simTime,
            uint emitterCount,
            uint colliderCount,
            uint simFlags)
        {
            return new VividFluidSmokeSimCB
            {
                _FluidDensityResolution = new Vector4(densityRes.x, densityRes.y, densityRes.z, Mathf.Max(volume.windTurbulenceFrequency, 0.0f)),
                _FluidInvDensityResolution = new Vector4(1.0f / densityRes.x, 1.0f / densityRes.y, 1.0f / densityRes.z, dt),
                _FluidVelocityResolution = new Vector4(velocityRes.x, velocityRes.y, velocityRes.z, simTime),
                _FluidInvVelocityResolution = new Vector4(1.0f / velocityRes.x, 1.0f / velocityRes.y, 1.0f / velocityRes.z, dt > 1e-6f ? 1.0f / dt : 0.0f),
                _FluidLocalBoundsExtentAndBias = new Vector4(localExtent.x, localExtent.y, localExtent.z, Mathf.Max(volume.globalSdfSurfaceBiasMeters, 0.0f)),
                _FluidDensityVoxelSizeAndScale = new Vector4(densityVoxelSize.x, densityVoxelSize.y, densityVoxelSize.z, (float)volume.velocityResolutionScale),
                _FluidVelocityVoxelSizeAndPad = new Vector4(velVoxelSize.x, velVoxelSize.y, velVoxelSize.z, 0.0f),
                _FluidBuoyancyAndDissipation = new Vector4(volume.buoyancy, volume.ambientTemperature, Mathf.Max(volume.densityDissipation, 0.0f), Mathf.Max(volume.temperatureDissipation, 0.0f)),
                _FluidDynamicsParams = new Vector4(Mathf.Max(volume.velocityDissipation, 0.0f), Mathf.Max(volume.vorticityStrength, 0.0f), Mathf.Max(volume.windInfluence, 0.0f), 0.0f),
                _FluidAmbientWindWS = new Vector4(volume.ambientWindVelocity.x, volume.ambientWindVelocity.y, volume.ambientWindVelocity.z, Mathf.Max(volume.windTurbulenceAmplitude, 0.0f)),
                _FluidOpenBoundaryMask = (uint)volume.openBoundaries,
                _FluidEmitterCount = emitterCount,
                _FluidColliderCount = colliderCount,
                _FluidSimFlags = simFlags,
                _FluidReserved = Vector4.zero,
                _FluidLocalToWorld = localToWorld
            };
        }

        private static void DispatchClearVelocity(
            CommandBuffer cmd,
            RenderTexture velocity,
            RenderTexture pressure,
            RenderTexture solidSdf,
            int gx,
            int gy,
            int gz)
        {
            cmd.SetComputeTextureParam(s_SimCompute, s_ClearVelocityKernel, RwVelocityId, velocity);
            cmd.SetComputeTextureParam(s_SimCompute, s_ClearVelocityKernel, RwPressureId, pressure);
            cmd.SetComputeTextureParam(s_SimCompute, s_ClearVelocityKernel, RwSolidSdfVelId, solidSdf);
            cmd.DispatchCompute(s_SimCompute, s_ClearVelocityKernel, gx, gy, gz);
        }

        private static void DispatchClearDensity(CommandBuffer cmd, RenderTexture densityTemp, int gx, int gy, int gz)
        {
            cmd.SetComputeTextureParam(s_SimCompute, s_ClearDensityKernel, RwDensityTempId, densityTemp);
            cmd.DispatchCompute(s_SimCompute, s_ClearDensityKernel, gx, gy, gz);
        }

        private static bool IsGlobalSdfValid(VividGlobalSdfFrameData globalSdf)
        {
            return globalSdf != null
                && globalSdf.Recorded
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount
                && globalSdf.Pages != null
                && globalSdf.Pages.innerHandle.IsValid();
        }

        private static void BindGlobalSdf(CommandBuffer cmd, ComputeShader shader, int kernel, VividGlobalSdfFrameData globalSdf)
        {
            if (IsGlobalSdfValid(globalSdf))
            {
                var nearTex = globalSdf.Outputs[0]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                var midTex = globalSdf.Outputs[1]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                var farTex = globalSdf.Outputs[2]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                var mipTex = globalSdf.Mip?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                GraphicsBuffer pagesBuf = globalSdf.Pages.innerHandle;
                if (pagesBuf == null || !pagesBuf.IsValid())
                    pagesBuf = s_FallbackGlobalSdfPagesBuffer;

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

            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, s_FallbackSdf3D);
            cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, s_FallbackGlobalSdfPagesBuffer);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, s_FallbackSdfLevels);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, s_FallbackSdfScroll);
            cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, 0);
        }

        private static void PruneStaleVolumesIfNeeded(int currentFrame)
        {
            if (currentFrame - s_LastPruneFrame < 120 || s_VolumeStates.Count == 0)
                return;

            s_LastPruneFrame = currentFrame;
            s_StaleVolumeIds.Clear();

            foreach (var kvp in s_VolumeStates)
            {
                if (currentFrame - kvp.Value.LastTouchedFrame > 180)
                    s_StaleVolumeIds.Add(kvp.Key);
            }

            for (int i = 0; i < s_StaleVolumeIds.Count; i++)
            {
                var key = s_StaleVolumeIds[i];
                if (s_VolumeStates.TryGetValue(key, out var stale))
                {
                    stale.Dispose();
                    s_VolumeStates.Remove(key);
                }
            }
        }

        private static void ResolveComputeAndKernels()
        {
            s_SimCompute = VividFluidSmokeResources.ResolveFluidSmokeSimCompute();
            s_ClearVelocityKernel = FindKernel(s_SimCompute, "ClearVelocityGridCS");
            s_ClearDensityKernel = FindKernel(s_SimCompute, "ClearDensityGridCS");
            s_BuildSolidKernel = FindKernel(s_SimCompute, "BuildSolidBoundaryCS");
            s_EmitVelKernel = FindKernel(s_SimCompute, "EmitAndForcesVelocityCS");
            s_ComputeCurlKernel = FindKernel(s_SimCompute, "ComputeCurlCS");
            s_ApplyVorticityKernel = FindKernel(s_SimCompute, "ApplyVorticityConfinementCS");
            s_AdvectVelSemiLagKernel = FindKernel(s_SimCompute, "AdvectVelocitySemiLagCS");
            s_MacCormackVelKernel = FindKernel(s_SimCompute, "MacCormackCorrectVelocityCS");
            s_ComputeDivKernel = FindKernel(s_SimCompute, "ComputeDivergenceCS");
            s_PressureJacobiKernel = FindKernel(s_SimCompute, "PressureJacobiCS");
            s_ProjectVelKernel = FindKernel(s_SimCompute, "ProjectVelocityCS");
            s_AdvectDensityKernel = FindKernel(s_SimCompute, "AdvectDensityTempCS");
            s_MacCormackDensityKernel = FindKernel(s_SimCompute, "MacCormackCorrectDensityCS");
            s_EmitDensityKernel = FindKernel(s_SimCompute, "EmitAndDissipateDensityCS");
            s_DebugSliceKernel = FindKernel(s_SimCompute, "DebugSliceCS");
        }

        private static void EnsureSharedBuffers()
        {
            if (s_EmitterBuffer == null || !s_EmitterBuffer.IsValid())
            {
                ReleaseBuffer(ref s_EmitterBuffer);
                s_EmitterBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxEmittersPerVolume, VividFluidSmokeEmitterGpuData.Stride)
                {
                    name = "VividFluidSmokeEmitters"
                };
            }

            if (s_ColliderBuffer == null || !s_ColliderBuffer.IsValid())
            {
                ReleaseBuffer(ref s_ColliderBuffer);
                s_ColliderBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxCollidersPerVolume, VividFluidSmokeColliderGpuData.Stride)
                {
                    name = "VividFluidSmokeColliders"
                };
            }

            if (s_FallbackGlobalSdfPagesBuffer == null || !s_FallbackGlobalSdfPagesBuffer.IsValid())
            {
                ReleaseBuffer(ref s_FallbackGlobalSdfPagesBuffer);
                s_FallbackGlobalSdfPagesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "VividFluidFallbackSdfPages"
                };
                s_FallbackGlobalSdfPagesBuffer.SetData(s_FallbackPages);
            }

            if (s_FallbackSdf3D == null)
            {
                s_FallbackSdf3D = new Texture3D(1, 1, 1, TextureFormat.RHalf, false)
                {
                    name = "VividFluidFallbackSdf3D",
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackSdf3D.SetPixel(0, 0, 0, new Color(8.0f, 0.0f, 0.0f, 0.0f));
                s_FallbackSdf3D.Apply(false, true);
            }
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
