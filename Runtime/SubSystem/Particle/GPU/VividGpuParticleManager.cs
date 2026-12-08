using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Runtime.Particle.GPU
{
    /// <summary>
    /// Stage 3 GPU Compute particle backend managing zero-GC compute simulation (emit, integrate,
    /// curl/value noise, analytical planes, Global SDF 3D clipmap collision, and screen-space depth
    /// collision) and indirect instanced rendering via Graphics.RenderMeshIndirect.
    /// </summary>
    internal static class VividGpuParticleManager
    {
        private const string GpuParticlesKeyword = "VIVID_GPU_PARTICLES";

        private static readonly ProfilerMarker s_PrepareCameraMarker =
            new("VividRP.GpuParticles.PrepareForCamera");
        private static readonly ProfilerMarker s_SimulateMarker =
            new("VividRP.GpuParticles.ExecuteSimulation");

        // Compute shader parameter IDs
        private static readonly int s_ParticlesId = Shader.PropertyToID("_VividGpuParticles");
        private static readonly int s_DeadListId = Shader.PropertyToID("_VividGpuParticleDeadList");
        private static readonly int s_AliveListReadId = Shader.PropertyToID("_VividGpuParticleAliveListRead");
        private static readonly int s_AliveListWriteId = Shader.PropertyToID("_VividGpuParticleAliveListWrite");
        private static readonly int s_AliveListRenderId = Shader.PropertyToID("_VividGpuParticleAliveList");
        private static readonly int s_CountersId = Shader.PropertyToID("_VividGpuParticleCounters");
        private static readonly int s_SimArgsId = Shader.PropertyToID("_VividGpuParticleSimArgs");
        private static readonly int s_DrawArgsId = Shader.PropertyToID("_VividGpuParticleDrawArgs");
        private static readonly int s_LutsId = Shader.PropertyToID("_VividGpuParticleLuts");
        private static readonly int s_PrevDepthId = Shader.PropertyToID("_VividGpuParticlePrevDepth");

        private static readonly int s_CapacityId = Shader.PropertyToID("_GpuParticleCapacity");
        private static readonly int s_EmitCountId = Shader.PropertyToID("_GpuParticleEmitCount");
        private static readonly int s_FrameSeedId = Shader.PropertyToID("_GpuParticleFrameSeed");
        private static readonly int s_SimSpaceId = Shader.PropertyToID("_GpuParticleSimulationSpace");
        private static readonly int s_MeshIndexCountId = Shader.PropertyToID("_GpuParticleMeshIndexCount");
        private static readonly int s_FlagsId = Shader.PropertyToID("_GpuParticleFlags");
        private static readonly int s_DeltaTimeId = Shader.PropertyToID("_GpuParticleDeltaTime");
        private static readonly int s_TimeId = Shader.PropertyToID("_GpuParticleTime");
        private static readonly int s_StartLifetimeId = Shader.PropertyToID("_GpuParticleStartLifetime");
        private static readonly int s_StartSpeedId = Shader.PropertyToID("_GpuParticleStartSpeed");
        private static readonly int s_StartSizeId = Shader.PropertyToID("_GpuParticleStartSize");
        private static readonly int s_GravityModifierId = Shader.PropertyToID("_GpuParticleGravityModifier");
        private static readonly int s_WindMultiplierId = Shader.PropertyToID("_GpuParticleWindMultiplier");
        private static readonly int s_StartColorId = Shader.PropertyToID("_GpuParticleStartColor");
        private static readonly int s_ForceId = Shader.PropertyToID("_GpuParticleForce");
        private static readonly int s_LimitVelocityId = Shader.PropertyToID("_GpuParticleLimitVelocity");
        private static readonly int s_NoiseParamsId = Shader.PropertyToID("_GpuParticleNoiseParams");
        private static readonly int s_ShapeParams0Id = Shader.PropertyToID("_GpuParticleShapeParams0");
        private static readonly int s_ShapeParams1Id = Shader.PropertyToID("_GpuParticleShapeParams1");
        private static readonly int s_ShapeParams2Id = Shader.PropertyToID("_GpuParticleShapeParams2");
        private static readonly int s_RotationParamsId = Shader.PropertyToID("_GpuParticleRotationParams");
        private static readonly int s_AeroParams0Id = Shader.PropertyToID("_GpuParticleAeroParams0");
        private static readonly int s_AeroParams1Id = Shader.PropertyToID("_GpuParticleAeroParams1");
        private static readonly int s_AeroParams2Id = Shader.PropertyToID("_GpuParticleAeroParams2");
        private static readonly int s_LocalToWorldId = Shader.PropertyToID("_GpuParticleLocalToWorld");
        private static readonly int s_WorldToLocalId = Shader.PropertyToID("_GpuParticleWorldToLocal");

        private static readonly int s_CollisionModeId = Shader.PropertyToID("_GpuParticleCollisionMode");
        private static readonly int s_CollisionPlaneCountId = Shader.PropertyToID("_GpuParticleCollisionPlaneCount");
        private static readonly int s_HasGlobalSdfId = Shader.PropertyToID("_GpuParticleHasGlobalSdf");
        private static readonly int s_HasPrevDepthId = Shader.PropertyToID("_GpuParticleHasPrevDepth");
        private static readonly int s_CollisionParams0Id = Shader.PropertyToID("_GpuParticleCollisionParams0");
        private static readonly int s_CollisionParams1Id = Shader.PropertyToID("_GpuParticleCollisionParams1");
        private static readonly int s_CollisionPlanesId = Shader.PropertyToID("_GpuParticleCollisionPlanes");

        private static readonly int s_PrevViewProjId = Shader.PropertyToID("_GpuParticlePrevViewProj");
        private static readonly int s_PrevInvViewProjId = Shader.PropertyToID("_GpuParticlePrevInvViewProj");
        private static readonly int s_PrevDepthSizeId = Shader.PropertyToID("_GpuParticlePrevDepthSize");
        private static readonly int s_PrevCameraPosId = Shader.PropertyToID("_GpuParticlePrevCameraPos");

        // Global SDF binding IDs (matching GlobalSdf.hlsl)
        private static readonly int s_GlobalSdfNearId = Shader.PropertyToID("_GlobalSdfNear");
        private static readonly int s_GlobalSdfMiddleId = Shader.PropertyToID("_GlobalSdfMiddle");
        private static readonly int s_GlobalSdfFarId = Shader.PropertyToID("_GlobalSdfFar");
        private static readonly int s_GlobalSdfMipId = Shader.PropertyToID("_GlobalSdfMip");
        private static readonly int s_GlobalSdfPagesId = Shader.PropertyToID("_GlobalSdfPages");
        private static readonly int s_GlobalSdfLevelsId = Shader.PropertyToID("_GlobalSdfLevels");
        private static readonly int s_GlobalSdfScrollId = Shader.PropertyToID("_GlobalSdfScroll");
        private static readonly int s_GlobalSdfUseMipTraceId = Shader.PropertyToID("_GlobalSdfUseMipTrace");

        // Material property IDs (matching ParticleCommon.hlsl VIVID_GPU_PARTICLES path)
        private static readonly int s_GpuRendererParamsId = Shader.PropertyToID("_VividGpuRendererParams");
        private static readonly int s_GpuSharedSizeId = Shader.PropertyToID("_VividGpuSharedSize");
        private static readonly int s_GpuPivotId = Shader.PropertyToID("_VividGpuPivot");
        private static readonly int s_GpuFlipId = Shader.PropertyToID("_VividGpuFlip");
        private static readonly int s_GpuRendererColorId = Shader.PropertyToID("_VividGpuRendererColor");
        private static readonly int s_GpuLocalToWorld0Id = Shader.PropertyToID("_VividGpuLocalToWorld0");
        private static readonly int s_GpuLocalToWorld1Id = Shader.PropertyToID("_VividGpuLocalToWorld1");
        private static readonly int s_GpuLocalToWorld2Id = Shader.PropertyToID("_VividGpuLocalToWorld2");
        private static readonly int s_GpuLocalToWorld3Id = Shader.PropertyToID("_VividGpuLocalToWorld3");

        private static readonly Dictionary<VividParticleSystem, GpuSystemState> s_Systems = new();
        private static readonly List<GpuSystemState> s_SystemList = new();
        private static readonly Vector4[] s_CollisionPlaneScratch = new Vector4[VividGpuParticleConstants.MaxCollisionPlanes];
        private static readonly Vector4[] s_FallbackSdfLevels = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private static readonly Vector4[] s_FallbackSdfScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private static readonly uint[] s_FallbackPageData = new uint[1];

        private static ComputeShader s_SimShader;
        private static int s_InitKernel = -1;
        private static int s_EmitKernel = -1;
        private static int s_PrepareArgsKernel = -1;
        private static int s_SimulateKernel = -1;
        private static int s_FinalizeArgsKernel = -1;

        private static Mesh s_SingleQuadMesh;
        private static RenderTexture s_Fallback3DZero;
        private static Texture2D s_FallbackDepthZero;
        private static GraphicsBuffer s_FallbackPagesBuffer;

#if UNITY_EDITOR
        private static double s_LastEditorSimRealtime = -1.0;
        private static int s_EditorSimTickId;
        private static float s_CachedEditorSimDt;
#endif

        internal static int registeredSystemCount => s_SystemList.Count;

        internal static bool Contains(VividParticleSystem system)
        {
            return system != null && s_Systems.ContainsKey(system);
        }

        internal static void Register(VividParticleSystem system)
        {
            if (system == null || s_Systems.ContainsKey(system))
                return;

            var state = new GpuSystemState(system);
            s_Systems.Add(system, state);
            s_SystemList.Add(state);
        }

        internal static void Unregister(VividParticleSystem system)
        {
            if (system == null || !s_Systems.TryGetValue(system, out GpuSystemState state))
                return;

            s_Systems.Remove(system);
            s_SystemList.Remove(state);
            state.Dispose();
        }

        internal static void NotifySettingsChanged(VividParticleSystem system)
        {
            if (system != null && s_Systems.TryGetValue(system, out GpuSystemState state))
            {
                state.LutDirty = true;
                state.MaterialDirty = true;
            }
        }

        internal static void MarkRendererDirty(VividParticleSystem system)
        {
            if (system != null && s_Systems.TryGetValue(system, out GpuSystemState state))
                state.MaterialDirty = true;
        }

        internal static void Emit(VividParticleSystem system, int count)
        {
            if (system == null || count <= 0)
                return;

            if (!s_Systems.TryGetValue(system, out GpuSystemState state))
            {
                Register(system);
                state = s_Systems[system];
            }

            state.PendingExplicitEmitCount += count;
        }

        internal static void Clear(VividParticleSystem system)
        {
            if (system != null && s_Systems.TryGetValue(system, out GpuSystemState state))
            {
                state.NeedsReset = true;
                state.PendingExplicitEmitCount = 0;
                state.EmissionAccumulator = 0.0f;
                state.SimulationTime = 0.0f;
            }
        }

        internal static float GetTime(VividParticleSystem system)
        {
            return system != null && s_Systems.TryGetValue(system, out GpuSystemState state)
                ? state.SimulationTime
                : 0.0f;
        }

        internal static void PrepareForCamera(Camera camera, int frameIndex)
        {
            if (camera == null || camera.cameraType == CameraType.Preview || s_SystemList.Count == 0)
                return;

            if (!SystemInfo.supportsComputeShaders)
                return;

            using (s_PrepareCameraMarker.Auto())
            {
                EnsureSharedResources();
                int cullingMask = camera.cullingMask;

                for (int i = 0; i < s_SystemList.Count; i++)
                {
                    GpuSystemState state = s_SystemList[i];
                    VividParticleSystem system = state.System;
                    if (system == null || !system.isActiveAndEnabled)
                        continue;

                    VividParticleRendererModule renderer = system.rendererModule;
                    if (!renderer.enabled || renderer.renderMode == VividParticleRenderMode.None)
                        continue;

                    int layer = system.gameObject.layer;
                    if ((cullingMask & (1 << layer)) == 0)
                        continue;

                    Mesh mesh = ResolveRenderMesh(renderer);
                    if (mesh == null)
                        continue;

                    int capacity = Mathf.Max(1, system.main.maxParticles);
                    uint meshIndexCount = mesh.GetIndexCount(0);
                    state.EnsureBuffers(capacity, meshIndexCount);
                    if (!state.AreBuffersValid)
                        continue;

                    Material material = state.GetOrCreateVariantMaterial(renderer);
                    if (material == null)
                        continue;

                    UpdateRenderPropertyBlock(state, system, renderer);

                    Bounds worldBounds = ComputeConservativeWorldBounds(system);
                    var renderParams = new RenderParams(material)
                    {
                        camera = camera,
                        layer = layer,
                        renderingLayerMask = renderer.renderingLayerMask,
                        shadowCastingMode = renderer.shadowCastingMode,
                        receiveShadows = renderer.receiveShadows,
                        motionVectorMode = VividParticleSystemManager.ResolveSupportedParticleMotionMode(
                            renderer.motionVectorGenerationMode),
                        worldBounds = worldBounds,
                        matProps = state.PropertyBlock,
                    };

                    Graphics.RenderMeshIndirect(renderParams, mesh, state.DrawArgsBuffer, commandCount: 1);
                }
            }
        }

        internal static void ExecuteSimulation(ContextContainer frameData, CommandBuffer cmd)
        {
            if (cmd == null || s_SystemList.Count == 0 || !SystemInfo.supportsComputeShaders)
                return;

            if (!EnsureComputeShader())
                return;

            using (s_SimulateMarker.Auto())
            {
                EnsureSharedResources();

                Camera camera = null;
                int depthWidth = 0;
                int depthHeight = 0;
                Matrix4x4 prevViewProj = Matrix4x4.identity;
                Matrix4x4 prevInvViewProj = Matrix4x4.identity;
                Vector3 prevCameraPos = Vector3.zero;
                RTHandle prevDepthHandle = null;
                VividGlobalSdfCameraState sdfState = null;

                if (frameData != null && frameData.Contains<VividCameraData>())
                {
                    VividCameraData cameraData = frameData.Get<VividCameraData>();
                    camera = cameraData.camera;
                    if (camera != null && camera.cameraType != CameraType.Preview)
                    {
                        VividGlobalSdfClipmap.TryGetCommittedState(camera, out sdfState);
                        int curW = cameraData.actualWidth > 0 ? cameraData.actualWidth : camera.pixelWidth;
                        int curH = cameraData.actualHeight > 0 ? cameraData.actualHeight : camera.pixelHeight;
                        if (VividGPUDrivenOcclusionHistorySystem.TryGetPreviousParameters(
                                camera,
                                featureEnabled: true,
                                resetHistory: false,
                                curW,
                                curH,
                                out VividGPUDrivenOcclusionCullingParameters occParams))
                        {
                            prevDepthHandle = occParams.DepthPyramid;
                            depthWidth = occParams.Width;
                            depthHeight = occParams.Height;
                            prevViewProj = occParams.ViewProjectionMatrix;
                            prevInvViewProj = prevViewProj.inverse;
                            prevCameraPos = camera.transform.position;
                        }
                    }
                }

                float dt = Application.isPlaying ? Time.deltaTime : 0.0f;
                int currentFrame = Time.frameCount;

#if UNITY_EDITOR
                bool editorPreviewEnabled = !Application.isPlaying && VividWindWakeDisturber.HasAnyEditorPreview;
                bool editorPreviewSimulating = editorPreviewEnabled && VividWindWakeDisturber.IsEditorPreviewSimulating;
                float editorDt = 0.0f;
                if (editorPreviewSimulating)
                {
                    double now = UnityEditor.EditorApplication.timeSinceStartup;
                    double elapsed = now - s_LastEditorSimRealtime;
                    if (s_LastEditorSimRealtime < 0.0 || elapsed < 0.0 || elapsed >= 0.004)
                    {
                        editorDt = (s_LastEditorSimRealtime < 0.0 || elapsed < 0.0)
                            ? (1.0f / 60.0f)
                            : Mathf.Clamp((float)elapsed, 1e-4f, 0.05f);
                        s_LastEditorSimRealtime = now;
                        s_EditorSimTickId++;
                        s_CachedEditorSimDt = editorDt;
                    }
                    else
                    {
                        editorDt = s_CachedEditorSimDt;
                    }
                }
                else
                {
                    s_LastEditorSimRealtime = -1.0;
                    s_CachedEditorSimDt = 0.0f;
                }
#endif

                if (VividWindSceneRegistry.HasAnyWind && frameData != null)
                {
                    if (!Application.isPlaying
                        || !frameData.Contains<VividWindFrameData>()
                        || frameData.Get<VividWindFrameData>().updatedFrameCount != currentFrame)
                    {
                        VividWindSystem.PrepareFrame(frameData);
                    }
                    VividWindFrameData windData = frameData.Get<VividWindFrameData>();
                    if (windData != null && windData.isActive && !windData.simulatedThisFrame)
                        VividWindSystem.DispatchSimulation(cmd, frameData, windData);
                }

                for (int i = 0; i < s_SystemList.Count; i++)
                {
                    GpuSystemState state = s_SystemList[i];
                    VividParticleSystem system = state.System;
                    if (system == null || !system.isActiveAndEnabled)
                        continue;

                    bool hasExplicitWork = state.PendingExplicitEmitCount > 0 || state.NeedsReset;
                    bool alreadySimulatedThisPass = Application.isPlaying
                        ? (state.LastSimulatedFrame == currentFrame)
#if UNITY_EDITOR
                        : (editorPreviewSimulating && state.LastSimulatedEditorTick == s_EditorSimTickId);
#else
                        : (state.LastSimulatedFrame == currentFrame);
#endif
                    if (alreadySimulatedThisPass && !hasExplicitWork)
                        continue;

                    bool isSystemActive = system.isPlaying && !system.isPaused;
                    float stepDt = isSystemActive ? dt : 0.0f;

#if UNITY_EDITOR
                    if (!Application.isPlaying && isSystemActive && editorPreviewEnabled)
                    {
                        VividParticleExternalForcesModule extForces = system.externalForces;
                        bool windCoupled = extForces.enabled
                            && (extForces.aerodynamicLeaves
                                || (extForces.multiplier != null && extForces.multiplier.Evaluate(0.5f) > 1e-5f));
                        if (editorPreviewSimulating && windCoupled)
                        {
                            stepDt = editorDt;
                        }
                        else if (extForces.enabled && extForces.aerodynamicLeaves && state.SimulationTime <= 0.0f)
                        {
                            // Bootstrap persistent ground leaf carpet once on scene open so leaves rest flat before dragging
                            stepDt = 1.0f / 60.0f;
                        }
                    }
#endif

                    if (stepDt <= 0.0f && !hasExplicitWork)
                        continue;

                    RecordSystemSimulation(
                        cmd,
                        state,
                        stepDt,
                        allowAutoEmission: isSystemActive,
                        sdfState,
                        prevDepthHandle,
                        depthWidth,
                        depthHeight,
                        prevViewProj,
                        prevInvViewProj,
                        prevCameraPos);
                    state.LastSimulatedFrame = currentFrame;
#if UNITY_EDITOR
                    if (!Application.isPlaying)
                        state.LastSimulatedEditorTick = s_EditorSimTickId;
#endif
                }
            }
        }

        internal static void SimulateImmediate(VividParticleSystem system, float deltaTime, bool allowAutoEmission)
        {
            if (system == null || !SystemInfo.supportsComputeShaders)
                return;

            if (!s_Systems.TryGetValue(system, out GpuSystemState state))
            {
                Register(system);
                state = s_Systems[system];
            }

            if (!EnsureComputeShader())
                return;

            EnsureSharedResources();
            CommandBuffer cmd = CommandBufferPool.Get("VividRP.GpuParticles.SimulateImmediate");
            try
            {
                RecordSystemSimulation(
                    cmd,
                    state,
                    Mathf.Max(0.0f, deltaTime),
                    allowAutoEmission,
                    sdfState: null,
                    prevDepthHandle: null,
                    depthWidth: 0,
                    depthHeight: 0,
                    prevViewProj: Matrix4x4.identity,
                    prevInvViewProj: Matrix4x4.identity,
                    prevCameraPos: Vector3.zero);
                Graphics.ExecuteCommandBuffer(cmd);
            }
            finally
            {
                CommandBufferPool.Release(cmd);
            }
        }

        internal static void RecordSystemSimulationForTests(
            VividParticleSystem system,
            CommandBuffer cmd,
            float deltaTime)
        {
            if (system == null || cmd == null || !SystemInfo.supportsComputeShaders)
                return;

            if (!s_Systems.TryGetValue(system, out GpuSystemState state))
                return;

            if (!EnsureComputeShader())
                return;

            EnsureSharedResources();
            RecordSystemSimulation(
                cmd,
                state,
                Mathf.Max(0.0f, deltaTime),
                allowAutoEmission: true,
                sdfState: null,
                prevDepthHandle: null,
                depthWidth: 0,
                depthHeight: 0,
                prevViewProj: Matrix4x4.identity,
                prevInvViewProj: Matrix4x4.identity,
                prevCameraPos: Vector3.zero);
        }

        internal static bool TryGetBuffersForTests(
            VividParticleSystem system,
            out GraphicsBuffer particleBuffer,
            out GraphicsBuffer aliveListBuffer,
            out GraphicsBuffer countersBuffer,
            out GraphicsBuffer drawArgsBuffer)
        {
            particleBuffer = null;
            aliveListBuffer = null;
            countersBuffer = null;
            drawArgsBuffer = null;
            if (system == null || !s_Systems.TryGetValue(system, out GpuSystemState state) || !state.AreBuffersValid)
                return false;

            particleBuffer = state.ParticleBuffer;
            aliveListBuffer = state.CurrentAliveBuffer;
            countersBuffer = state.CountersBuffer;
            drawArgsBuffer = state.DrawArgsBuffer;
            return true;
        }

        internal static void ClearForTests()
        {
            Shutdown();
        }

        internal static void Shutdown()
        {
            for (int i = 0; i < s_SystemList.Count; i++)
                s_SystemList[i]?.Dispose();

            s_SystemList.Clear();
            s_Systems.Clear();

            if (s_SingleQuadMesh != null)
            {
                CoreUtils.Destroy(s_SingleQuadMesh);
                s_SingleQuadMesh = null;
            }

            if (s_Fallback3DZero != null)
            {
                s_Fallback3DZero.Release();
                CoreUtils.Destroy(s_Fallback3DZero);
                s_Fallback3DZero = null;
            }

            if (s_FallbackDepthZero != null)
            {
                CoreUtils.Destroy(s_FallbackDepthZero);
                s_FallbackDepthZero = null;
            }

            s_FallbackPagesBuffer?.Dispose();
            s_FallbackPagesBuffer = null;

            s_SimShader = null;
            s_InitKernel = -1;
            s_EmitKernel = -1;
            s_PrepareArgsKernel = -1;
            s_SimulateKernel = -1;
            s_FinalizeArgsKernel = -1;
#if UNITY_EDITOR
            s_LastEditorSimRealtime = -1.0;
            s_EditorSimTickId = 0;
            s_CachedEditorSimDt = 0.0f;
#endif
        }

        private static void RecordSystemSimulation(
            CommandBuffer cmd,
            GpuSystemState state,
            float deltaTime,
            bool allowAutoEmission,
            VividGlobalSdfCameraState sdfState,
            RTHandle prevDepthHandle,
            int depthWidth,
            int depthHeight,
            Matrix4x4 prevViewProj,
            Matrix4x4 prevInvViewProj,
            Vector3 prevCameraPos)
        {
            VividParticleSystem system = state.System;
            VividParticleMainModule main = system.main;
            VividParticleRendererModule renderer = system.rendererModule;

            Mesh mesh = ResolveRenderMesh(renderer);
            uint meshIndexCount = mesh != null ? mesh.GetIndexCount(0) : 6u;
            int capacity = Mathf.Max(1, main.maxParticles);
            bool newlyAllocated = state.EnsureBuffers(capacity, meshIndexCount);
            if (!state.AreBuffersValid)
                return;

            // 1. Reset / InitDeadList when newly allocated or cleared
            if (newlyAllocated || state.NeedsReset)
            {
                cmd.SetComputeIntParam(s_SimShader, s_CapacityId, capacity);
                cmd.SetComputeIntParam(s_SimShader, s_MeshIndexCountId, (int)meshIndexCount);
                cmd.SetComputeBufferParam(s_SimShader, s_InitKernel, s_DeadListId, state.DeadListBuffer);
                cmd.SetComputeBufferParam(s_SimShader, s_InitKernel, s_CountersId, state.CountersBuffer);
                cmd.SetComputeBufferParam(s_SimShader, s_InitKernel, s_DrawArgsId, state.DrawArgsBuffer);
                int initGroups = CoreUtils.DivRoundUp(capacity, VividGpuParticleConstants.ThreadGroupSize);
                cmd.DispatchCompute(s_SimShader, s_InitKernel, initGroups, 1, 1);
                state.NeedsReset = false;
                state.AliveAIsCurrent = true;
            }

            // 2. Refresh curve LUTs only when dirty
            if (state.LutDirty)
                state.UploadLuts(cmd);

            // 3. Calculate emit count (rateOverTime + bursts + explicit Emit calls)
            int emitCount = state.PendingExplicitEmitCount;
            state.PendingExplicitEmitCount = 0;

            float previousTime = state.SimulationTime;
            float duration = Mathf.Max(VividParticleMainModule.MinimumDuration, main.duration);
            if (deltaTime > 0.0f)
            {
                state.SimulationTime += deltaTime;
                if (main.loop && state.SimulationTime >= duration)
                    state.SimulationTime %= duration;
            }

            if (allowAutoEmission && system.emission.enabled && deltaTime > 0.0f)
            {
                if (main.loop || previousTime < duration)
                {
                    state.EmissionAccumulator += system.emission.rateOverTime * deltaTime;
                    int rateEmit = Mathf.FloorToInt(state.EmissionAccumulator);
                    if (rateEmit > 0)
                    {
                        state.EmissionAccumulator -= rateEmit;
                        emitCount += rateEmit;
                    }

                    VividParticleBurst[] bursts = system.emission.bursts;
                    if (bursts != null)
                    {
                        float nextTime = previousTime + deltaTime;
                        for (int b = 0; b < bursts.Length; b++)
                        {
                            float bt = bursts[b].time;
                            if (bt >= previousTime && bt < nextTime)
                                emitCount += Mathf.Max(0, bursts[b].count);
                        }
                    }
                }
            }

            emitCount = Mathf.Clamp(emitCount, 0, capacity);

            // 4. Bind common system parameters
            Transform tr = system.transform;
            Matrix4x4 localToWorld = tr.localToWorldMatrix;
            Matrix4x4 worldToLocal = tr.worldToLocalMatrix;
            int simSpace = main.simulationSpace == VividParticleSystemSimulationSpace.World ? 1 : 0;

            uint flags = 0u;
            if (system.colorOverLifetime.enabled) flags |= 1u << 0;
            if (system.sizeOverLifetime.enabled) flags |= 1u << 1;
            if (system.velocityOverLifetime.enabled) flags |= 1u << 2;
            if (system.forceOverLifetime.enabled) flags |= 1u << 3;
            if (system.limitVelocityOverLifetime.enabled) flags |= 1u << 4;
            if (system.noise.enabled) flags |= 1u << 5;
            if (system.shape.enabled) flags |= 1u << 6;
            VividParticleExternalForcesModule extForces = system.externalForces;
            bool aeroLeaves = extForces.enabled && extForces.aerodynamicLeaves;
            if (aeroLeaves)
            {
                flags |= 1u << 7;
                if (extForces.spawnGrounded) flags |= 1u << 8;
                if (extForces.persistentLeaves) flags |= 1u << 9;
            }

            state.FrameSeedCounter++;
            uint seed = main.useAutoRandomSeed
                ? unchecked((uint)(system.GetEntityId().GetHashCode() * 73856093) ^ (state.FrameSeedCounter * 19349663u))
                : unchecked(main.randomSeed ^ (state.FrameSeedCounter * 19349663u));

            cmd.SetComputeIntParam(s_SimShader, s_CapacityId, capacity);
            cmd.SetComputeIntParam(s_SimShader, s_EmitCountId, emitCount);
            cmd.SetComputeIntParam(s_SimShader, s_FrameSeedId, unchecked((int)seed));
            cmd.SetComputeIntParam(s_SimShader, s_SimSpaceId, simSpace);
            cmd.SetComputeIntParam(s_SimShader, s_MeshIndexCountId, (int)meshIndexCount);
            cmd.SetComputeIntParam(s_SimShader, s_FlagsId, unchecked((int)flags));

            cmd.SetComputeFloatParam(s_SimShader, s_DeltaTimeId, deltaTime);
            cmd.SetComputeFloatParam(s_SimShader, s_TimeId, state.SimulationTime);
            cmd.SetComputeFloatParam(s_SimShader, s_StartLifetimeId, Mathf.Max(0.001f, main.startLifetime));
            cmd.SetComputeFloatParam(s_SimShader, s_StartSpeedId, main.startSpeed);
            cmd.SetComputeFloatParam(s_SimShader, s_StartSizeId, Mathf.Max(0.001f, main.startSize));
            cmd.SetComputeFloatParam(s_SimShader, s_GravityModifierId, main.gravityModifier);
            float windMultiplier = extForces.enabled && extForces.multiplier != null
                ? Mathf.Max(0.0f, extForces.multiplier.Evaluate(0.5f))
                : 0.0f;
            cmd.SetComputeFloatParam(s_SimShader, s_WindMultiplierId, windMultiplier);
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_AeroParams0Id,
                new Vector4(
                    extForces.normalDrag,
                    extForces.tangentDrag,
                    extForces.liftStrength,
                    extForces.flutterStrength));
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_AeroParams1Id,
                new Vector4(
                    extForces.tumbleTorque,
                    extForces.groundFriction,
                    extForces.liftOffWindSpeed,
                    extForces.sizeVariation));
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_AeroParams2Id,
                new Vector4(extForces.colorVariation, 0.0f, 0.0f, 0.0f));
            cmd.SetComputeVectorParam(s_SimShader, s_StartColorId, main.startColor.linear);

            VividParticleForceOverLifetimeModule forceMod = system.forceOverLifetime;
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_ForceId,
                new Vector4(
                    forceMod.force.x,
                    forceMod.force.y,
                    forceMod.force.z,
                    forceMod.space == VividParticleForceSpace.World ? 1.0f : 0.0f));

            VividParticleLimitVelocityOverLifetimeModule limitMod = system.limitVelocityOverLifetime;
            float speedLimit = limitMod.limit != null ? limitMod.limit.Evaluate(0.5f) : 1.0f;
            float drag = limitMod.drag != null ? limitMod.drag.Evaluate(0.5f) : 0.0f;
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_LimitVelocityId,
                new Vector4(
                    Mathf.Max(0.0f, speedLimit),
                    limitMod.dampen,
                    Mathf.Max(0.0f, drag),
                    system.velocityOverLifetime.space == VividParticleForceSpace.World ? 1.0f : 0.0f));

            VividParticleNoiseModule noiseMod = system.noise;
            float noiseStrength = noiseMod.strength != null ? noiseMod.strength.Evaluate(0.5f) : 1.0f;
            float noiseScroll = noiseMod.scrollSpeed != null ? noiseMod.scrollSpeed.Evaluate(0.5f) : 0.0f;
            float noisePosAmount = noiseMod.positionAmount != null ? noiseMod.positionAmount.Evaluate(0.5f) : 1.0f;
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_NoiseParamsId,
                new Vector4(noiseStrength, noiseMod.frequency, noiseScroll, noisePosAmount));

            VividParticleShapeModule shapeMod = system.shape;
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_ShapeParams0Id,
                new Vector4(
                    (float)shapeMod.shapeType,
                    shapeMod.radius,
                    shapeMod.angle * Mathf.Deg2Rad,
                    shapeMod.radiusThickness));
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_ShapeParams1Id,
                new Vector4(
                    shapeMod.arc * Mathf.Deg2Rad,
                    shapeMod.donutRadius,
                    shapeMod.boxSize.x,
                    shapeMod.boxSize.y));
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_ShapeParams2Id,
                new Vector4(shapeMod.boxSize.z, 0.0f, 0.0f, 0.0f));

            float angularVelZ = system.rotationOverLifetime.enabled && system.rotationOverLifetime.angularVelocity != null
                ? system.rotationOverLifetime.angularVelocity.Evaluate(0.5f) * Mathf.Deg2Rad
                : 0.0f;
            cmd.SetComputeVectorParam(s_SimShader, s_RotationParamsId, new Vector4(0.0f, angularVelZ, 0.0f, 0.0f));

            cmd.SetComputeMatrixParam(s_SimShader, s_LocalToWorldId, localToWorld);
            cmd.SetComputeMatrixParam(s_SimShader, s_WorldToLocalId, worldToLocal);

            // 5. Emit kernel (appends to CurrentAliveBuffer)
            if (emitCount > 0)
            {
                cmd.SetComputeBufferParam(s_SimShader, s_EmitKernel, s_ParticlesId, state.ParticleBuffer);
                cmd.SetComputeBufferParam(s_SimShader, s_EmitKernel, s_DeadListId, state.DeadListBuffer);
                cmd.SetComputeBufferParam(s_SimShader, s_EmitKernel, s_AliveListWriteId, state.CurrentAliveBuffer);
                cmd.SetComputeBufferParam(s_SimShader, s_EmitKernel, s_CountersId, state.CountersBuffer);
                int emitGroups = CoreUtils.DivRoundUp(emitCount, VividGpuParticleConstants.ThreadGroupSize);
                cmd.DispatchCompute(s_SimShader, s_EmitKernel, emitGroups, 1, 1);
            }

            // 6. PrepareSimulateArgs
            cmd.SetComputeBufferParam(s_SimShader, s_PrepareArgsKernel, s_CountersId, state.CountersBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_PrepareArgsKernel, s_SimArgsId, state.SimulateArgsBuffer);
            cmd.DispatchCompute(s_SimShader, s_PrepareArgsKernel, 1, 1, 1);

            // 7. Bind collision parameters (Planes / Global SDF / Screen-Space Depth)
            BindCollisionResources(
                cmd,
                system.collision,
                sdfState,
                prevDepthHandle,
                depthWidth,
                depthHeight,
                prevViewProj,
                prevInvViewProj,
                prevCameraPos);

            // 8. SimulateParticles (indirect dispatch over alive particles)
            VividWindSystem.BindToCompute(cmd, s_SimShader, s_SimulateKernel);
            cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_ParticlesId, state.ParticleBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_DeadListId, state.DeadListBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_AliveListReadId, state.CurrentAliveBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_AliveListWriteId, state.NextAliveBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_CountersId, state.CountersBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_LutsId, state.LutBuffer);
            cmd.DispatchCompute(s_SimShader, s_SimulateKernel, state.SimulateArgsBuffer, 0u);

            // 9. FinalizeDrawArgs + swap ping-pong alive buffers
            cmd.SetComputeBufferParam(s_SimShader, s_FinalizeArgsKernel, s_CountersId, state.CountersBuffer);
            cmd.SetComputeBufferParam(s_SimShader, s_FinalizeArgsKernel, s_DrawArgsId, state.DrawArgsBuffer);
            cmd.DispatchCompute(s_SimShader, s_FinalizeArgsKernel, 1, 1, 1);
            state.SwapAliveBuffers();
        }

        private static void BindCollisionResources(
            CommandBuffer cmd,
            VividParticleCollisionModule collision,
            VividGlobalSdfCameraState sdfState,
            RTHandle prevDepthHandle,
            int depthWidth,
            int depthHeight,
            Matrix4x4 prevViewProj,
            Matrix4x4 prevInvViewProj,
            Vector3 prevCameraPos)
        {
            int collisionMode = VividGpuParticleConstants.CollisionModeNone;
            int planeCount = 0;

            if (collision.enabled)
            {
                switch (collision.type)
                {
                    case VividParticleCollisionType.Planes:
                        collisionMode = VividGpuParticleConstants.CollisionModePlanes;
                        int maxPlanes = Mathf.Min(collision.planeCount, VividGpuParticleConstants.MaxCollisionPlanes);
                        for (int i = 0; i < maxPlanes; i++)
                        {
                            Transform planeTr = collision.GetPlane(i);
                            if (planeTr == null)
                                continue;
                            Vector3 n = planeTr.up.normalized;
                            float d = -Vector3.Dot(n, planeTr.position);
                            s_CollisionPlaneScratch[planeCount++] = new Vector4(n.x, n.y, n.z, d);
                        }
                        break;
                    case VividParticleCollisionType.GlobalSdf:
                    case VividParticleCollisionType.World:
                        collisionMode = VividGpuParticleConstants.CollisionModeGlobalSdf;
                        break;
                    case VividParticleCollisionType.ScreenSpaceDepth:
                        collisionMode = VividGpuParticleConstants.CollisionModeScreenSpaceDepth;
                        break;
                }
            }

            bool hasSdf = sdfState != null
                && sdfState.Valid
                && sdfState.Pages != null
                && sdfState.Pages.IsValid()
                && sdfState.Textures[0]?.rt != null
                && sdfState.Textures[1]?.rt != null
                && sdfState.Textures[2]?.rt != null;

            bool hasPrevDepth = prevDepthHandle?.rt != null && depthWidth > 0 && depthHeight > 0;

            cmd.SetComputeIntParam(s_SimShader, s_CollisionModeId, collisionMode);
            cmd.SetComputeIntParam(s_SimShader, s_CollisionPlaneCountId, planeCount);
            cmd.SetComputeIntParam(s_SimShader, s_HasGlobalSdfId, hasSdf ? 1 : 0);
            cmd.SetComputeIntParam(s_SimShader, s_HasPrevDepthId, hasPrevDepth ? 1 : 0);
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_CollisionParams0Id,
                new Vector4(collision.bounce, collision.dampen, collision.lifetimeLoss, collision.radiusScale));
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_CollisionParams1Id,
                new Vector4(collision.minKillSpeed, collision.maxKillSpeed, collision.depthCollisionThickness, 0.0f));
            cmd.SetComputeVectorArrayParam(s_SimShader, s_CollisionPlanesId, s_CollisionPlaneScratch);

            // Global SDF bindings (always bind valid textures/buffers for DX12 root signature safety)
            if (hasSdf)
            {
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfNearId, sdfState.Textures[0].rt);
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfMiddleId, sdfState.Textures[1].rt);
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfFarId, sdfState.Textures[2].rt);
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfMipId,
                    sdfState.Mip?.rt != null ? (Texture)sdfState.Mip.rt : s_Fallback3DZero);
                cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_GlobalSdfPagesId, sdfState.Pages);
                cmd.SetComputeVectorArrayParam(s_SimShader, s_GlobalSdfLevelsId, sdfState.CommittedLevels);
                cmd.SetComputeVectorArrayParam(s_SimShader, s_GlobalSdfScrollId, sdfState.CommittedScroll);
                cmd.SetComputeIntParam(s_SimShader, s_GlobalSdfUseMipTraceId, sdfState.Mip?.rt != null ? 1 : 0);
            }
            else
            {
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfNearId, s_Fallback3DZero);
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfMiddleId, s_Fallback3DZero);
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfFarId, s_Fallback3DZero);
                cmd.SetComputeTextureParam(s_SimShader, s_SimulateKernel, s_GlobalSdfMipId, s_Fallback3DZero);
                cmd.SetComputeBufferParam(s_SimShader, s_SimulateKernel, s_GlobalSdfPagesId, s_FallbackPagesBuffer);
                cmd.SetComputeVectorArrayParam(s_SimShader, s_GlobalSdfLevelsId, s_FallbackSdfLevels);
                cmd.SetComputeVectorArrayParam(s_SimShader, s_GlobalSdfScrollId, s_FallbackSdfScroll);
                cmd.SetComputeIntParam(s_SimShader, s_GlobalSdfUseMipTraceId, 0);
            }

            // Screen-space depth bindings
            cmd.SetComputeTextureParam(
                s_SimShader,
                s_SimulateKernel,
                s_PrevDepthId,
                hasPrevDepth ? (Texture)prevDepthHandle.rt : s_FallbackDepthZero);
            cmd.SetComputeMatrixParam(s_SimShader, s_PrevViewProjId, prevViewProj);
            cmd.SetComputeMatrixParam(s_SimShader, s_PrevInvViewProjId, prevInvViewProj);
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_PrevDepthSizeId,
                new Vector4(
                    depthWidth,
                    depthHeight,
                    hasPrevDepth ? prevDepthHandle.rt.width : 1,
                    hasPrevDepth ? prevDepthHandle.rt.height : 1));
            cmd.SetComputeVectorParam(
                s_SimShader,
                s_PrevCameraPosId,
                new Vector4(prevCameraPos.x, prevCameraPos.y, prevCameraPos.z, 0.0f));
        }

        private static void UpdateRenderPropertyBlock(
            GpuSystemState state,
            VividParticleSystem system,
            VividParticleRendererModule renderer)
        {
            MaterialPropertyBlock block = state.PropertyBlock;
            block.SetBuffer(s_ParticlesId, state.ParticleBuffer);
            block.SetBuffer(s_AliveListRenderId, state.CurrentAliveBuffer);

            float motionMode = (float)VividParticleSystemManager.ResolveSupportedParticleMotionMode(
                renderer.motionVectorGenerationMode);
            block.SetVector(
                s_GpuRendererParamsId,
                new Vector4(
                    renderer.stretchLengthScale,
                    renderer.stretchSpeedScale,
                    motionMode,
                    (float)renderer.renderMode));

            float simSpace = system.main.simulationSpace == VividParticleSystemSimulationSpace.World ? 1.0f : 0.0f;
            block.SetVector(
                s_GpuSharedSizeId,
                new Vector4(
                    renderer.sizeScale,
                    renderer.minParticleSize,
                    renderer.maxParticleSize,
                    simSpace));
            block.SetVector(s_GpuPivotId, new Vector4(renderer.pivot.x, renderer.pivot.y, renderer.pivot.z, 0.0f));
            block.SetVector(s_GpuFlipId, new Vector4(renderer.flip.x, renderer.flip.y, renderer.flip.z, 0.0f));
            block.SetVector(s_GpuRendererColorId, renderer.color.linear);

            Matrix4x4 l2w = system.transform.localToWorldMatrix;
            block.SetVector(s_GpuLocalToWorld0Id, l2w.GetColumn(0));
            block.SetVector(s_GpuLocalToWorld1Id, l2w.GetColumn(1));
            block.SetVector(s_GpuLocalToWorld2Id, l2w.GetColumn(2));
            block.SetVector(s_GpuLocalToWorld3Id, l2w.GetColumn(3));
        }

        private static Bounds ComputeConservativeWorldBounds(VividParticleSystem system)
        {
            VividParticleMainModule main = system.main;
            float lifetime = Mathf.Max(0.1f, main.startLifetime);
            float windExtent = system.externalForces.enabled && system.externalForces.aerodynamicLeaves
                ? Mathf.Min(lifetime * 12.0f, 80.0f)
                : 0.0f;
            float maxTravel = Mathf.Abs(main.startSpeed) * lifetime
                + 0.5f * 9.81f * Mathf.Abs(main.gravityModifier) * lifetime * lifetime
                + system.shape.radius + system.shape.donutRadius
                + Mathf.Max(system.shape.boxSize.x, Mathf.Max(system.shape.boxSize.y, system.shape.boxSize.z))
                + main.startSize * 2.0f + windExtent + 5.0f;
            float extent = Mathf.Clamp(maxTravel, 5.0f, 500.0f);
            return new Bounds(system.transform.position, new Vector3(extent * 2.0f, extent * 2.0f, extent * 2.0f));
        }

        private static Mesh ResolveRenderMesh(VividParticleRendererModule renderer)
        {
            if (renderer.renderMode == VividParticleRenderMode.Mesh && renderer.mesh != null)
                return renderer.mesh;

            return s_SingleQuadMesh;
        }

        private static bool EnsureComputeShader()
        {
            if (s_SimShader != null && s_SimulateKernel >= 0)
                return true;

            s_SimShader = VividParticleResources.ResolveGpuSimulateShader();
            if (s_SimShader == null)
                return false;

            if (!s_SimShader.HasKernel("InitDeadList")
                || !s_SimShader.HasKernel("EmitParticles")
                || !s_SimShader.HasKernel("PrepareSimulateArgs")
                || !s_SimShader.HasKernel("SimulateParticles")
                || !s_SimShader.HasKernel("FinalizeDrawArgs"))
            {
                s_SimShader = null;
                return false;
            }

            s_InitKernel = s_SimShader.FindKernel("InitDeadList");
            s_EmitKernel = s_SimShader.FindKernel("EmitParticles");
            s_PrepareArgsKernel = s_SimShader.FindKernel("PrepareSimulateArgs");
            s_SimulateKernel = s_SimShader.FindKernel("SimulateParticles");
            s_FinalizeArgsKernel = s_SimShader.FindKernel("FinalizeDrawArgs");
            return true;
        }

        private static void EnsureSharedResources()
        {
            if (s_SingleQuadMesh == null)
            {
                s_SingleQuadMesh = new Mesh
                {
                    name = "VividGpuParticleQuad",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                s_SingleQuadMesh.SetVertices(new[]
                {
                    new Vector3(-0.5f, -0.5f, 0.0f),
                    new Vector3( 0.5f, -0.5f, 0.0f),
                    new Vector3( 0.5f,  0.5f, 0.0f),
                    new Vector3(-0.5f,  0.5f, 0.0f),
                });
                s_SingleQuadMesh.SetNormals(new[]
                {
                    Vector3.back,
                    Vector3.back,
                    Vector3.back,
                    Vector3.back,
                });
                s_SingleQuadMesh.SetTangents(new[]
                {
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                    new Vector4(1.0f, 0.0f, 0.0f, 1.0f),
                });
                s_SingleQuadMesh.SetUVs(0, new[]
                {
                    new Vector2(0.0f, 0.0f),
                    new Vector2(1.0f, 0.0f),
                    new Vector2(1.0f, 1.0f),
                    new Vector2(0.0f, 1.0f),
                });
                s_SingleQuadMesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
                s_SingleQuadMesh.RecalculateBounds();
            }

            if (s_Fallback3DZero == null)
            {
                s_Fallback3DZero = new RenderTexture(1, 1, 0, GraphicsFormat.R16_SFloat)
                {
                    name = "VividGpuParticleFallbackSdf3D",
                    hideFlags = HideFlags.HideAndDontSave,
                    dimension = TextureDimension.Tex3D,
                    volumeDepth = 1,
                    enableRandomWrite = false,
                };
                s_Fallback3DZero.Create();
            }

            if (s_FallbackDepthZero == null)
            {
                s_FallbackDepthZero = new Texture2D(1, 1, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                {
                    name = "VividGpuParticleFallbackDepth",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                s_FallbackDepthZero.SetPixel(0, 0, Color.black);
                s_FallbackDepthZero.Apply(false, true);
            }

            if (s_FallbackPagesBuffer == null || !s_FallbackPagesBuffer.IsValid())
            {
                s_FallbackPagesBuffer?.Dispose();
                s_FallbackPagesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "VividGpuParticleFallbackSdfPages",
                };
                s_FallbackPageData[0] = 0u;
                s_FallbackPagesBuffer.SetData(s_FallbackPageData);
            }
        }

        private sealed class GpuSystemState : IDisposable
        {
            public readonly VividParticleSystem System;
            public readonly MaterialPropertyBlock PropertyBlock = new();
            public readonly Vector4[] LutScratch = new Vector4[VividGpuParticleConstants.LutBufferEntryCount];

            public GraphicsBuffer ParticleBuffer;
            public GraphicsBuffer DeadListBuffer;
            public GraphicsBuffer AliveListA;
            public GraphicsBuffer AliveListB;
            public GraphicsBuffer CountersBuffer;
            public GraphicsBuffer SimulateArgsBuffer;
            public GraphicsBuffer DrawArgsBuffer;
            public GraphicsBuffer LutBuffer;

            public Material VariantMaterial;
            public Material SourceMaterial;
            public VividParticleRenderMode CachedRenderMode;
            public int Capacity;
            public uint CachedMeshIndexCount;
            public bool AliveAIsCurrent = true;
            public bool NeedsReset = true;
            public bool LutDirty = true;
            public bool MaterialDirty = true;

            public float SimulationTime;
            public float EmissionAccumulator;
            public int PendingExplicitEmitCount;
            public uint FrameSeedCounter;
            public int LastSimulatedFrame = -1;
#if UNITY_EDITOR
            public int LastSimulatedEditorTick = -1;
#endif

            public GpuSystemState(VividParticleSystem system)
            {
                System = system;
            }

            public GraphicsBuffer CurrentAliveBuffer => AliveAIsCurrent ? AliveListA : AliveListB;
            public GraphicsBuffer NextAliveBuffer => AliveAIsCurrent ? AliveListB : AliveListA;

            public bool AreBuffersValid =>
                ParticleBuffer != null && ParticleBuffer.IsValid()
                && DeadListBuffer != null && DeadListBuffer.IsValid()
                && AliveListA != null && AliveListA.IsValid()
                && AliveListB != null && AliveListB.IsValid()
                && CountersBuffer != null && CountersBuffer.IsValid()
                && SimulateArgsBuffer != null && SimulateArgsBuffer.IsValid()
                && DrawArgsBuffer != null && DrawArgsBuffer.IsValid()
                && LutBuffer != null && LutBuffer.IsValid();

            public void SwapAliveBuffers() => AliveAIsCurrent = !AliveAIsCurrent;

            public bool EnsureBuffers(int capacity, uint meshIndexCount)
            {
                capacity = Mathf.Max(1, capacity);
                if (AreBuffersValid && Capacity == capacity)
                {
                    CachedMeshIndexCount = meshIndexCount;
                    return false;
                }

                ReleaseBuffers();
                Capacity = capacity;
                CachedMeshIndexCount = meshIndexCount;

                int particleStride = Marshal.SizeOf<VividGpuParticle>();
                ParticleBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, particleStride)
                {
                    name = "VividGpuParticles",
                };
                DeadListBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint))
                {
                    name = "VividGpuParticleDeadList",
                };
                AliveListA = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint))
                {
                    name = "VividGpuParticleAliveA",
                };
                AliveListB = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, sizeof(uint))
                {
                    name = "VividGpuParticleAliveB",
                };
                CountersBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    VividGpuParticleConstants.CounterCount,
                    sizeof(uint))
                {
                    name = "VividGpuParticleCounters",
                };
                SimulateArgsBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.IndirectArguments,
                    VividGpuParticleConstants.SimulateArgsCount,
                    sizeof(uint))
                {
                    name = "VividGpuParticleSimArgs",
                };
                DrawArgsBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.IndirectArguments,
                    VividGpuParticleConstants.DrawArgsCount,
                    sizeof(uint))
                {
                    name = "VividGpuParticleDrawArgs",
                };
                LutBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    VividGpuParticleConstants.LutBufferEntryCount,
                    sizeof(float) * 4)
                {
                    name = "VividGpuParticleLuts",
                };

                NeedsReset = true;
                LutDirty = true;
                AliveAIsCurrent = true;
                return true;
            }

            public void UploadLuts(CommandBuffer cmd)
            {
                VividParticleColorOverLifetimeModule colMod = System.colorOverLifetime;
                VividParticleSizeOverLifetimeModule sizeMod = System.sizeOverLifetime;
                VividParticleVelocityOverLifetimeModule velMod = System.velocityOverLifetime;

                const int n = VividGpuParticleConstants.LutSampleCount;
                float inv = 1.0f / (n - 1);
                for (int i = 0; i < n; i++)
                {
                    float t = i * inv;
                    Color c = colMod.enabled && colMod.color != null ? colMod.color.Evaluate(t).linear : Color.white;
                    LutScratch[i] = new Vector4(c.r, c.g, c.b, c.a);

                    float size = sizeMod.enabled && sizeMod.size != null
                        ? sizeMod.size.Evaluate(t)
                        : 1.0f;
                    float vx = velMod.enabled && velMod.x != null ? velMod.x.Evaluate(t) : 0.0f;
                    float vy = velMod.enabled && velMod.y != null ? velMod.y.Evaluate(t) : 0.0f;
                    float vz = velMod.enabled && velMod.z != null ? velMod.z.Evaluate(t) : 0.0f;
                    LutScratch[n + i] = new Vector4(size, vx, vy, vz);
                }

                cmd.SetBufferData(LutBuffer, LutScratch);
                LutDirty = false;
            }

            public Material GetOrCreateVariantMaterial(VividParticleRendererModule renderer)
            {
                Material source = renderer.material;
                if (!MaterialDirty
                    && VariantMaterial != null
                    && ReferenceEquals(SourceMaterial, source)
                    && CachedRenderMode == renderer.renderMode)
                {
                    return VariantMaterial;
                }

                if (VariantMaterial != null)
                {
                    CoreUtils.Destroy(VariantMaterial);
                    VariantMaterial = null;
                }

                SourceMaterial = source;
                CachedRenderMode = renderer.renderMode;
                MaterialDirty = false;

                if (source != null)
                {
                    VariantMaterial = new Material(source)
                    {
                        name = $"{source.name} (Vivid GPU Particle)",
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                }
                else
                {
                    Shader shader = VividParticleResources.ResolveParticleUnlitShader();
                    if (shader == null)
                        return null;
                    VariantMaterial = new Material(shader)
                    {
                        name = "Vivid GPU Particle Default",
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                }

                VariantMaterial.EnableKeyword(GpuParticlesKeyword);
                return VariantMaterial;
            }

            private void ReleaseBuffers()
            {
                ParticleBuffer?.Dispose();
                DeadListBuffer?.Dispose();
                AliveListA?.Dispose();
                AliveListB?.Dispose();
                CountersBuffer?.Dispose();
                SimulateArgsBuffer?.Dispose();
                DrawArgsBuffer?.Dispose();
                LutBuffer?.Dispose();

                ParticleBuffer = null;
                DeadListBuffer = null;
                AliveListA = null;
                AliveListB = null;
                CountersBuffer = null;
                SimulateArgsBuffer = null;
                DrawArgsBuffer = null;
                LutBuffer = null;
            }

            public void Dispose()
            {
                ReleaseBuffers();
                if (VariantMaterial != null)
                {
                    CoreUtils.Destroy(VariantMaterial);
                    VariantMaterial = null;
                }
                SourceMaterial = null;
            }
        }
    }
}
