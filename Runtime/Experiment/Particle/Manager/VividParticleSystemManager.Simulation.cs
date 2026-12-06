using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;
using VividRP.Runtime.ECS;
using VividRP.Runtime.Particle.ECS;
using VividRP.Runtime.Particle.Trail;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace VividRP.Runtime.Particle
{
    public static partial class VividParticleSystemManager
    {
        private static VividEcsManagerJobRegistry<ParticleSimulationJobContext> CreateSimulationJobRegistry()
        {
            var registry = new VividEcsManagerJobRegistry<ParticleSimulationJobContext>();
            registry.RegisterModule(
                "VividParticle.Simulation.Integrate",
                0,
                (uint)ParticleSimulationJobFlags.Integrate,
                ScheduleParticleIntegrateJob);
            return registry;
        }

        private static JobHandle ScheduleParticleIntegrateJob(
            ParticleSimulationJobContext context,
            JobHandle dependency)
        {
            return context.State != null
                ? context.State.ScheduleIntegrateJob(context.Snapshot, dependency)
                : dependency;
        }

        internal static void PrepareForPipelineCamera(Camera camera, int frameIndex)
        {
            if (camera == null || camera.cameraType == CameraType.Preview || s_States.Count == 0)
                return;

            using (s_BeginCameraCompleteMarker.Auto())
            {
                bool isNewPipelineFrame = s_LastPipelinePreparedFrame != frameIndex;
                if (isNewPipelineFrame && s_LastPlayerLoopFrame != Time.frameCount)
                    ScheduleAutomaticUpdates(null);

                if (isNewPipelineFrame && s_LastRendererUpdateFrame != Time.frameCount)
                    ScheduleRendererUpdate(forceUpload: false, oncePerFrame: true);

                if (isNewPipelineFrame)
                {
                    if (SortDistanceSortedBillboardsForCamera(camera))
                    {
                        s_LastRendererUpdateFrame = -1;
                        ScheduleRendererUpdate(forceUpload: false, oncePerFrame: false);
                    }
                    s_RendererManager.CompletePendingUpload(deferComputeDispatch: true);
                    CompletePendingParticleDataInitialization();
                    s_RendererManager.DrainCullingOutputResults();
                    s_LastCompleteAndUploadFrame = Time.frameCount;
                    s_LastPipelinePreparedFrame = frameIndex;
                }
                else
                {
                    s_RendererManager.DrainCullingOutputResults();
                }

                RenderTrailsForCamera(camera);
            }
        }

        private static void SortAgeSortedSystemsIfNeeded()
        {
            bool anyAgeSorted = false;
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                VividParticleSystem system = pair.Key;
                if (system == null || !system.isActiveAndEnabled)
                    continue;

                VividParticleSortMode mode = system.rendererModule.sortMode;
                if (mode is VividParticleSortMode.OldestInFront or VividParticleSortMode.YoungestInFront
                    && pair.Value != null
                    && pair.Value.activeCount > 1)
                {
                    anyAgeSorted = true;
                    break;
                }
            }

            if (!anyAgeSorted)
                return;

            CompletePendingParticleDataInitialization();
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                VividParticleSystem system = pair.Key;
                ParticleSystemState state = pair.Value;
                if (system == null || !system.isActiveAndEnabled || state == null || state.activeCount <= 1)
                    continue;

                VividParticleSortMode mode = system.rendererModule.sortMode;
                if (mode is VividParticleSortMode.OldestInFront or VividParticleSortMode.YoungestInFront)
                    state.SortParticles(mode, Vector3.zero, s_SortScratch);
            }
        }

        private static bool SortDistanceSortedBillboardsForCamera(Camera camera)
        {
            if (camera == null)
                return false;

            bool anyDistanceBillboard = false;
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                VividParticleSystem system = pair.Key;
                ParticleSystemState state = pair.Value;
                if (system == null || !system.isActiveAndEnabled || state == null || state.activeCount <= 1)
                    continue;

                VividParticleRendererModule renderer = system.rendererModule;
                if (renderer.sortMode == VividParticleSortMode.ByDistance
                    && UsesPageBillboardRenderMode(renderer.renderMode))
                {
                    anyDistanceBillboard = true;
                    break;
                }
            }

            if (!anyDistanceBillboard)
                return false;

            s_RendererManager.CompletePendingUpload();
            CompletePendingParticleDataInitialization();
            Vector3 cameraPos = camera.transform.position;
            bool reorderedAny = false;
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                VividParticleSystem system = pair.Key;
                ParticleSystemState state = pair.Value;
                if (system == null || !system.isActiveAndEnabled || state == null || state.activeCount <= 1)
                    continue;

                VividParticleRendererModule renderer = system.rendererModule;
                if (renderer.sortMode == VividParticleSortMode.ByDistance
                    && UsesPageBillboardRenderMode(renderer.renderMode))
                {
                    reorderedAny |= state.SortParticles(VividParticleSortMode.ByDistance, cameraPos, s_SortScratch);
                }
            }

            return reorderedAny;
        }

        internal static void RenderTrailsForCamera(Camera camera)
        {
            if (camera == null || camera.cameraType == CameraType.Preview || !s_NativeRenderModuleConfigs.IsCreated)
                return;

            bool hasAnyTrailSystem = s_TrailManager.sourceCount > 0;
            if (!hasAnyTrailSystem)
            {
                foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
                {
                    VividParticleSystem system = pair.Key;
                    if (system != null && system.isActiveAndEnabled && system.trails.isActive)
                    {
                        hasAnyTrailSystem = true;
                        break;
                    }
                }
            }

            if (!hasAnyTrailSystem)
                return;

            s_TrailManager.Complete();
            VividParticleTrailTableView tableView = s_TrailManager.tableView;
            NativeArray<VividParticleNativeRenderModuleConfig> configs = s_NativeRenderModuleConfigs.AsArray();

            s_TrailRenderer.BeginCameraRender();
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                ParticleSystemState state = pair.Value;
                if (state == null || !state.TryCreateParticleTrailRenderSource(out VividParticleTrailRenderSource source))
                    continue;

                VividParticleSystem system = pair.Key;
                VividParticleRendererModule rendererModule = system.rendererModule;
                s_TrailRenderer.RenderSystemTrails(
                    camera,
                    in source,
                    configs,
                    tableView,
                    rendererModule.trailMaterial,
                    system.gameObject.layer,
                    rendererModule.renderingLayerMask,
                    rendererModule.shadowCastingMode,
                    rendererModule.receiveShadows);
            }
            s_TrailRenderer.PruneUnusedSlots();
        }

        internal static void FlushDeferredGpuUpload(CommandBuffer cmd)
        {
            s_RendererManager.FlushDeferredGpuUpload(cmd);
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            // VividRenderPipeline drives particles explicitly through VividParticleSubsystem.PrepareForCamera
            // prior to VividLightSystem culling and PreGraph CommandBuffer execution.
            if (RenderPipelineManager.currentPipeline is VividRenderPipeline)
                return;

            if (camera == null || camera.cameraType == CameraType.Preview || s_States.Count == 0)
                return;

            using (s_BeginCameraCompleteMarker.Auto())
            {
                if (s_LastPlayerLoopFrame != Time.frameCount)
                    ScheduleAutomaticUpdates(null);

                if (s_LastRendererUpdateFrame != Time.frameCount)
                    ScheduleRendererUpdate(forceUpload: false, oncePerFrame: true);

                CompletePendingUploadForRendering(oncePerFrame: true);
                RenderTrailsForCamera(camera);
            }
        }

        private static void PlayerLoopKick()
        {
            PlayerLoopKick(null);
        }

        private static void PlayerLoopKick(float? deltaTimeOverride)
        {
            if (s_States.Count == 0)
                return;

            using (s_PlayerLoopKickMarker.Auto())
            {
                ScheduleAutomaticUpdates(deltaTimeOverride);
            }
        }

        private static void RendererUpdateKick()
        {
            if (s_States.Count == 0)
                return;

            using (s_RendererUpdateMarker.Auto())
            {
                if (s_RendererUpdatePreparedByKick)
                {
                    s_RendererUpdatePreparedByKick = false;
                    return;
                }

                ScheduleRendererUpdate(forceUpload: false, oncePerFrame: true);
            }
        }

        private static void ScheduleAutomaticUpdates(float? deltaTimeOverride)
        {
            s_RendererUpdatePreparedByKick = false;
            s_RendererManager.CompletePendingUpload();
            CompletePendingSimulations();
            VividParticleForceFieldRegistry.Prepare();
            VividParticleWindZoneRegistry.Prepare();
            VividParticleColliderRegistry.Prepare();

            VividEcsQuery activeSimulationQuery = GetOrCreateActiveSimulationLineQuery();
            int matchingLineCount;
            NativeArray<VividEcsLineGroupSharedAttachmentRange<VividParticleSimulationKernelSharedKey>>
                moduleGroups;
            NativeArray<VividEcsLineGroupAttachment<VividParticleSystemHandle>> moduleHandles;
            using (s_KickCollectActiveMarker.Auto())
            {
                VividEcsArchetypeLineGroupCache moduleGroupCache =
                    GetOrCreateActiveSimulationModuleLineGroupCache(activeSimulationQuery);
                int previousBuildCount = moduleGroupCache.cacheRebuildCount;
                int previousHitCount = moduleGroupCache.cacheHitCount;
                bool groupsRebuilt = moduleGroupCache.Prepare();
                VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                    VividParticleSimulationKernelSharedKey,
                    VividParticleSystemHandle> handleGroupCache =
                    GetOrCreateActiveSimulationHandleGroupCache(moduleGroupCache);
                handleGroupCache.Prepare(groupsRebuilt);
                moduleGroups = handleGroupCache.groups;
                moduleHandles = handleGroupCache.attachments;
                matchingLineCount = activeSimulationQuery.cachedMatchingLineCount;

                s_LastActiveSimulationModuleGroupCount = moduleGroups.Length;
                s_LastSimulationModuleGroupCacheBuildCount =
                    moduleGroupCache.cacheRebuildCount - previousBuildCount;
                s_LastSimulationModuleGroupCacheHitCount =
                    moduleGroupCache.cacheHitCount - previousHitCount;
                s_LastSimulationModuleGroupSourceScanCount = moduleGroupCache.lastSourceLineScanCount;
                s_LastActiveSimulationQueryLineCount = matchingLineCount;
                s_LastInvalidActiveSimulationQueryLineCount = math.max(
                    0,
                    matchingLineCount - moduleHandles.Length);
            }

            using (s_KickPrepareSnapshotsMarker.Auto())
            {
                s_KickTransformSnapshotVersion = s_KickTransformSnapshotVersion == int.MaxValue
                    ? 1
                    : s_KickTransformSnapshotVersion + 1;
                EnsureNativeSimulationData();
                s_SimulationPrepareInputs.Clear();
                s_SimulationPrepareStates.Clear();
                for (int groupIndex = 0; groupIndex < moduleGroups.Length; groupIndex++)
                {
                    VividEcsLineGroupSharedAttachmentRange<VividParticleSimulationKernelSharedKey> group =
                        moduleGroups[groupIndex];
                    int handleEnd = math.min(moduleHandles.Length, group.Start + group.Count);
                    for (int handleIndex = math.max(0, group.Start);
                         handleIndex < handleEnd;
                         handleIndex++)
                    {
                        if (!TryResolveParticleState(
                                moduleHandles[handleIndex].Value,
                                out ParticleSystemState state))
                        {
                            s_LastInvalidActiveSimulationQueryLineCount++;
                            continue;
                        }

                        if (state.TryCreateAutomaticPrepareInput(
                            deltaTimeOverride,
                            out VividParticleSimulationPrepareInput input))
                        {
                            s_SimulationPrepareInputs.Add(input);
                            s_SimulationPrepareStates.Add(state);
                        }
                    }
                }

                int prepareCount = s_SimulationPrepareInputs.Length;
                s_SimulationPrepareOutputs.ResizeUninitialized(prepareCount);
                s_LastSimulationPrepareInlineCount = 0;
                s_LastSimulationPrepareScheduledCount = 0;
                if (prepareCount > 0)
                {
                    var prepareJob = new VividParticleSimulationPrepareJob
                    {
                        Configs = s_NativeSimulationConfigs.AsArray(),
                        Inputs = s_SimulationPrepareInputs.AsArray(),
                        Outputs = s_SimulationPrepareOutputs.AsArray(),
                        GravityAcceleration = GravityAcceleration,
                    };
                    if (prepareCount < SimulationPrepareScheduleThreshold)
                    {
                        prepareJob.Run(prepareCount);
                        s_LastSimulationPrepareInlineCount = prepareCount;
                    }
                    else
                    {
                        JobHandle prepareHandle;
                        using (s_KickPrepareSnapshotsScheduleMarker.Auto())
                        {
                            prepareHandle = prepareJob.Schedule(
                                prepareCount,
                                innerloopBatchCount: 16);
                        }

                        using (s_KickPrepareSnapshotsWaitMarker.Auto())
                            prepareHandle.Complete();
                        s_LastSimulationPrepareScheduledCount = prepareCount;
                    }
                }
            }

            bool hasPreparedAutomaticSimulation = false;
            s_PendingSimulationRequiresImmediateCompletion = false;
            for (int prepareIndex = 0; prepareIndex < s_SimulationPrepareOutputs.Length; prepareIndex++)
            {
                VividParticleSimulationPrepareOutput output = s_SimulationPrepareOutputs[prepareIndex];
                ParticleSystemState state = s_SimulationPrepareStates[prepareIndex];
                if (output.ShouldSchedule == 0
                    || state == null
                    || !state.systemHandle.Equals(output.SystemHandle))
                {
                    continue;
                }

                hasPreparedAutomaticSimulation = true;
                s_PendingSimulationRequiresImmediateCompletion |=
                    state.requiresCurrentFrameSimulationCompletion;
            }

            JobHandle rendererReadDependency = default;
            bool hasRendererReadDependency = false;
            if (hasPreparedAutomaticSimulation
                && !s_PendingSimulationRequiresImmediateCompletion)
            {
                // Capture the last completed simulation for rendering before the next simulation
                // starts writing the ECS particle columns in place. The new simulation depends on
                // every asynchronous renderer-side reader of those columns.
                s_ActiveRendererTransformSnapshotVersion = s_KickTransformSnapshotVersion;
                try
                {
                    ScheduleRendererUpdate(
                        forceUpload: false,
                        oncePerFrame: false,
                        forceSimulationCompletion: false);
                }
                finally
                {
                    s_ActiveRendererTransformSnapshotVersion = 0;
                }
                s_RendererUpdatePreparedByKick = true;
                rendererReadDependency = GetPendingRendererReadDependency(
                    out hasRendererReadDependency);
            }

            bool scheduledAnyJob = false;
            bool scheduledAnySimulation = false;
            using (s_KickScheduleSimulationJobsMarker.Auto())
            {
                EnsureSimulationPageWorkList();
                s_PendingSimulationHandles.Clear();
                s_SimulationLineWorks.Clear();
                s_SimulationPageDispatches.Clear();
                s_SimulationPageDispatchBuildWorks.Clear();
                s_VelocitySimulationLineWorks.Clear();
                s_VelocitySimulationPageDispatches.Clear();
                s_VelocitySimulationPageDispatchBuildWorks.Clear();
                s_SimulationCompactWorks.Clear();
                s_EmissionPlanInputs.Clear();
                s_EmissionInitializeTemplates.Clear();
                s_EmissionPlanOutputs.Clear();
                s_EmissionInitializeLineWorks.Clear();
                s_EmissionInitializePageDispatches.Clear();
                int requiredEmissionInitializePageCapacity = 0;
                using (s_KickBuildSimulationWorksMarker.Auto())
                {
                    for (int prepareIndex = 0;
                         prepareIndex < s_SimulationPrepareOutputs.Length;
                         prepareIndex++)
                    {
                        VividParticleSimulationPrepareOutput output =
                            s_SimulationPrepareOutputs[prepareIndex];
                        ParticleSystemState state = s_SimulationPrepareStates[prepareIndex];
                        if (output.ShouldSchedule == 0
                            || state == null
                            || !state.systemHandle.Equals(output.SystemHandle)
                            || !state.PrepareAutomaticSimulation(output))
                        {
                            continue;
                        }

                        bool usesModuleKernel = state.simulationKernelSharedKey.EnabledFlags
                            != VividParticleModuleFlags.None;
                        NativeList<VividParticleEcsIntegratePageWork> lineWorks = usesModuleKernel
                            ? s_VelocitySimulationLineWorks
                            : s_SimulationLineWorks;
                        NativeList<VividParticleEcsIntegratePageDispatch> pageDispatches =
                            usesModuleKernel
                                ? s_VelocitySimulationPageDispatches
                                : s_SimulationPageDispatches;
                        NativeList<VividParticleEcsIntegratePageDispatchBuildWork>
                            pageDispatchBuildWorks = usesModuleKernel
                                ? s_VelocitySimulationPageDispatchBuildWorks
                                : s_SimulationPageDispatchBuildWorks;
                        if (!state.SchedulePreparedAutomaticBatch(
                                lineWorks,
                                pageDispatches,
                                pageDispatchBuildWorks,
                                s_SimulationCompactWorks))
                        {
                            continue;
                        }

                        s_PendingSimulationHandles.Add(state.systemHandle);
                        VividParticleEmissionPlanInput emissionPlanInput =
                            state.CreatePreparedEmissionPlanInput(
                                out VividParticleEcsInitializeParticlesWork initializeTemplate);
                        int particleCapacity = 0;
                        if (emissionPlanInput.CanReserveNative != 0)
                        {
                            emissionPlanInput.InitializeTemplateIndex =
                                s_EmissionInitializeTemplates.Length;
                            s_EmissionInitializeTemplates.Add(initializeTemplate);
                            particleCapacity = math.max(0, initializeTemplate.Capacity);
                        }
                        s_EmissionPlanInputs.Add(emissionPlanInput);
                        int pageCapacity = particleCapacity <= 0
                            ? 0
                            : (particleCapacity - 1) / VividEcsConstants.PageEntryCount + 1;
                        requiredEmissionInitializePageCapacity =
                            requiredEmissionInitializePageCapacity
                                > int.MaxValue - pageCapacity
                                ? int.MaxValue
                                : requiredEmissionInitializePageCapacity + pageCapacity;
                        scheduledAnySimulation = true;
                    }
                }

                JobHandle simulationGraphHandle = default;
                bool hasSimulationGraphHandle = false;
                using (s_KickScheduleIntegrateMarker.Auto())
                {
                    JobHandle integrateHandle = default;
                    bool hasIntegrateHandle = false;
                    s_LastBaseSimulationPageWorkCount = s_SimulationPageDispatches.Length;
                    s_LastVelocitySimulationPageWorkCount =
                        s_VelocitySimulationPageDispatches.Length;
                    s_PendingSimulationPageWorkCount =
                        s_LastBaseSimulationPageWorkCount + s_LastVelocitySimulationPageWorkCount;
                    s_LastBaseSimulationLineWorkCount = s_SimulationLineWorks.Length;
                    s_LastVelocitySimulationLineWorkCount = s_VelocitySimulationLineWorks.Length;
                    if (s_SimulationPageDispatches.Length > 0)
                    {
                        var buildDispatchesJob =
                            new VividParticleEcsBuildIntegratePageDispatchesJob
                            {
                                Works = s_SimulationPageDispatchBuildWorks.AsArray(),
                                Dispatches = s_SimulationPageDispatches.AsArray(),
                            };
                        JobHandle buildDispatchesHandle = buildDispatchesJob.Schedule(
                            s_SimulationPageDispatchBuildWorks.Length,
                            innerloopBatchCount: 16);
                        JobHandle baseIntegrateDependency = hasRendererReadDependency
                            ? JobHandle.CombineDependencies(
                                rendererReadDependency,
                                buildDispatchesHandle)
                            : buildDispatchesHandle;
                        var integrateJob = new VividParticleEcsIntegrateLinePagesJob
                        {
                            LineWorks = s_SimulationLineWorks.AsArray(),
                            PageDispatches = s_SimulationPageDispatches.AsArray(),
                        };
                        integrateHandle = integrateJob.ScheduleParallelEmbedded(
                            s_SimulationPageDispatches.AsArray(),
                            pageInfoByteOffset: 0,
                            dependency: baseIntegrateDependency,
                            innerloopBatchCount: 1,
                            dispatchMode: VividEcsPageDispatchMode.Average);
                        hasIntegrateHandle = true;
                    }

                    if (s_VelocitySimulationPageDispatches.Length > 0)
                    {
                        var buildVelocityDispatchesJob =
                            new VividParticleEcsBuildIntegratePageDispatchesJob
                            {
                                Works = s_VelocitySimulationPageDispatchBuildWorks.AsArray(),
                                Dispatches = s_VelocitySimulationPageDispatches.AsArray(),
                            };
                        JobHandle buildVelocityDispatchesHandle =
                            buildVelocityDispatchesJob.Schedule(
                                s_VelocitySimulationPageDispatchBuildWorks.Length,
                                innerloopBatchCount: 16);
                        JobHandle velocityIntegrateDependency = hasRendererReadDependency
                            ? JobHandle.CombineDependencies(
                                rendererReadDependency,
                                buildVelocityDispatchesHandle)
                            : buildVelocityDispatchesHandle;
                        var velocityIntegrateJob = new VividParticleEcsIntegrateLinePagesJob
                        {
                            LineWorks = s_VelocitySimulationLineWorks.AsArray(),
                            PageDispatches = s_VelocitySimulationPageDispatches.AsArray(),
                        };
                        JobHandle velocityIntegrateHandle =
                            velocityIntegrateJob.ScheduleParallelEmbedded(
                                s_VelocitySimulationPageDispatches.AsArray(),
                                pageInfoByteOffset: 0,
                                dependency: velocityIntegrateDependency,
                                innerloopBatchCount: 1,
                                dispatchMode: VividEcsPageDispatchMode.Average);
                        integrateHandle = hasIntegrateHandle
                            ? JobHandle.CombineDependencies(
                                integrateHandle,
                                velocityIntegrateHandle)
                            : velocityIntegrateHandle;
                        hasIntegrateHandle = true;
                    }

                    if (hasIntegrateHandle)
                    {
                        if (s_SimulationCompactWorks.Length > 0)
                        {
                            var compactJob = new VividParticleEcsCompactWorksJob
                            {
                                Works = s_SimulationCompactWorks.AsArray(),
                            };
                            simulationGraphHandle = compactJob.Schedule(
                                s_SimulationCompactWorks.Length,
                                innerloopBatchCount: 1,
                                integrateHandle);
                        }
                        else
                        {
                            simulationGraphHandle = integrateHandle;
                        }

                        hasSimulationGraphHandle = true;
                    }
                }

                using (s_KickScheduleEmissionMarker.Auto())
                {
                    int emissionPlanCount = s_EmissionPlanInputs.Length;
                    s_EmissionPlanOutputs.ResizeUninitialized(emissionPlanCount);
                    s_LastEmissionPlanWorkCount = emissionPlanCount;
                    s_LastEmissionPlanManagedFallbackCount = 0;
                    if (emissionPlanCount > 0)
                    {
                        var emissionPlanJob = new VividParticleEmissionPlanJob
                        {
                            Configs = s_NativeSimulationConfigs.AsArray(),
                            Bursts = s_NativeSimulationBursts.AsArray(),
                            Inputs = s_EmissionPlanInputs.AsArray(),
                            InitializeTemplates = s_EmissionInitializeTemplates.AsArray(),
                            Outputs = s_EmissionPlanOutputs.AsArray(),
                            MinimumSimulationStep = MinimumSimulationStep,
                            EmissionAccumulatorTolerance = EmissionAccumulatorTolerance,
                        };
                        JobHandle emissionPlanHandle = emissionPlanJob.Schedule(
                            emissionPlanCount,
                            innerloopBatchCount: 16,
                            hasSimulationGraphHandle
                                ? simulationGraphHandle
                                : hasRendererReadDependency
                                    ? rendererReadDependency
                                    : default);
                        s_EmissionInitializeLineWorks.ResizeUninitialized(emissionPlanCount);
                        EnsureEmissionInitializePageDispatchCapacity(
                            requiredEmissionInitializePageCapacity);
                        var buildInitializePageWorksJob =
                            new VividParticleEcsBuildInitializeLinePagesJob
                            {
                                Plans = s_EmissionPlanOutputs.AsArray(),
                                LineWorks = s_EmissionInitializeLineWorks.AsArray(),
                                PageDispatches =
                                    s_EmissionInitializePageDispatches.AsParallelWriter(),
                            };
                        JobHandle buildInitializePageWorksHandle =
                            buildInitializePageWorksJob.Schedule(
                                emissionPlanCount,
                                innerloopBatchCount: 1,
                                emissionPlanHandle);
                        var initializeParticlePagesJob =
                            new VividParticleEcsInitializeParticlePagesJob
                            {
                                LineWorks = s_EmissionInitializeLineWorks.AsArray(),
                                PageDispatches =
                                    s_EmissionInitializePageDispatches.AsDeferredJobArray(),
                            };
                        simulationGraphHandle = initializeParticlePagesJob.Schedule(
                            s_EmissionInitializePageDispatches,
                            innerloopBatchCount: 1,
                            buildInitializePageWorksHandle);
                        hasSimulationGraphHandle = true;
                    }
                }

                if (hasSimulationGraphHandle)
                {
                    s_PendingSimulationBatchHandle = simulationGraphHandle;
                    s_HasPendingSimulationBatch = true;
                    scheduledAnyJob = true;
                }
            }

            if (scheduledAnyJob)
            {
                JobHandle.ScheduleBatchedJobs();
            }

            if (scheduledAnySimulation)
            {
                if (!s_RendererUpdatePreparedByKick)
                    s_LastRendererUpdateFrame = -1;
                s_LastCompleteAndUploadFrame = -1;
            s_LastPipelinePreparedFrame = -1;
            }
            else
            {
                s_PendingSimulationRequiresImmediateCompletion = false;
            }

            s_LastPlayerLoopFrame = Time.frameCount;
            RequestEditorRenderUpdateForActiveSystems();
        }

        private static void EnsureSimulationPageWorkList()
        {
            if (!s_PendingSimulationHandles.IsCreated)
            {
                s_PendingSimulationHandles =
                    new NativeList<VividParticleSystemHandle>(64, Allocator.Persistent);
            }
            if (!s_SimulationLineWorks.IsCreated)
                s_SimulationLineWorks = new NativeList<VividParticleEcsIntegratePageWork>(64, Allocator.Persistent);
            if (!s_SimulationPageDispatches.IsCreated)
                s_SimulationPageDispatches =
                    new NativeList<VividParticleEcsIntegratePageDispatch>(64, Allocator.Persistent);
            if (!s_SimulationPageDispatchBuildWorks.IsCreated)
            {
                s_SimulationPageDispatchBuildWorks =
                    new NativeList<VividParticleEcsIntegratePageDispatchBuildWork>(64, Allocator.Persistent);
            }
            if (!s_VelocitySimulationLineWorks.IsCreated)
                s_VelocitySimulationLineWorks =
                    new NativeList<VividParticleEcsIntegratePageWork>(32, Allocator.Persistent);
            if (!s_VelocitySimulationPageDispatches.IsCreated)
                s_VelocitySimulationPageDispatches =
                    new NativeList<VividParticleEcsIntegratePageDispatch>(32, Allocator.Persistent);
            if (!s_VelocitySimulationPageDispatchBuildWorks.IsCreated)
            {
                s_VelocitySimulationPageDispatchBuildWorks =
                    new NativeList<VividParticleEcsIntegratePageDispatchBuildWork>(32, Allocator.Persistent);
            }
            if (!s_SimulationCompactWorks.IsCreated)
                s_SimulationCompactWorks = new NativeList<VividParticleEcsCompactWork>(32, Allocator.Persistent);
            if (!s_EmissionInitializeWorks.IsCreated)
                s_EmissionInitializeWorks = new NativeList<VividParticleEcsInitializeParticlesWork>(32, Allocator.Persistent);
            if (!s_PendingEmissionInitializeWorks.IsCreated)
                s_PendingEmissionInitializeWorks =
                    new NativeList<VividParticleEcsInitializeParticlesWork>(32, Allocator.Persistent);
            if (!s_EmissionInitializeLineWorks.IsCreated)
                s_EmissionInitializeLineWorks =
                    new NativeList<VividParticleEcsInitializeParticlesWork>(32, Allocator.Persistent);
            if (!s_EmissionInitializePageDispatches.IsCreated)
                s_EmissionInitializePageDispatches =
                    new NativeList<VividParticleEcsInitializePageDispatch>(32, Allocator.Persistent);
        }

        private static void EnsureEmissionInitializePageDispatchCapacity(int requiredCapacity)
        {
            requiredCapacity = math.max(0, requiredCapacity);
            if (s_EmissionInitializePageDispatches.Capacity < requiredCapacity)
                s_EmissionInitializePageDispatches.Capacity = requiredCapacity;
        }

        private static void CompletePendingSimulations(bool allowDeferredParticleDataInitialization = false)
        {
            CompletePendingParticleDataInitialization();
            int pendingSystemCount = s_PendingSimulationHandles.IsCreated
                ? s_PendingSimulationHandles.Length
                : 0;
            if (pendingSystemCount == 0 && !s_HasPendingSimulationBatch)
            {
                s_PendingSimulationRequiresImmediateCompletion = false;
                return;
            }

            using (s_KickCompleteSimulationMarker.Auto())
            {
                s_PendingSimulationRequiresImmediateCompletion = false;
                JobHandle combinedHandle = default;
                bool hasJob = false;
                if (s_HasPendingSimulationBatch)
                {
                    combinedHandle = s_PendingSimulationBatchHandle;
                    hasJob = true;
                }

                if (!s_HasPendingSimulationBatch)
                {
                    for (int index = 0; index < pendingSystemCount; index++)
                    {
                        if (!TryResolveParticleState(
                                s_PendingSimulationHandles[index],
                                out ParticleSystemState state)
                            || state == null
                            || !state.hasPendingSimulationJob)
                        {
                            continue;
                        }

                        combinedHandle = hasJob
                            ? JobHandle.CombineDependencies(combinedHandle, state.pendingSimulationJob)
                            : state.pendingSimulationJob;
                        hasJob = true;
                    }
                }

                if (hasJob)
                    combinedHandle.Complete();

                s_LastEmissionInitializePageWorkCount = s_EmissionInitializePageDispatches.IsCreated
                    ? s_EmissionInitializePageDispatches.Length
                    : 0;
                if (s_EmissionInitializeLineWorks.IsCreated)
                    s_EmissionInitializeLineWorks.Clear();
                if (s_EmissionInitializePageDispatches.IsCreated)
                    s_EmissionInitializePageDispatches.Clear();

                s_PendingSimulationBatchHandle = default;
                s_HasPendingSimulationBatch = false;
                s_PendingSimulationPageWorkCount = 0;
                if (s_SimulationLineWorks.IsCreated)
                    s_SimulationLineWorks.Clear();
                if (s_SimulationPageDispatches.IsCreated)
                    s_SimulationPageDispatches.Clear();
                if (s_SimulationPageDispatchBuildWorks.IsCreated)
                    s_SimulationPageDispatchBuildWorks.Clear();
                if (s_VelocitySimulationLineWorks.IsCreated)
                    s_VelocitySimulationLineWorks.Clear();
                if (s_VelocitySimulationPageDispatches.IsCreated)
                    s_VelocitySimulationPageDispatches.Clear();
                if (s_VelocitySimulationPageDispatchBuildWorks.IsCreated)
                    s_VelocitySimulationPageDispatchBuildWorks.Clear();
                if (s_SimulationCompactWorks.IsCreated)
                    s_SimulationCompactWorks.Clear();
                EnsureSimulationPageWorkList();
                s_EmissionInitializeWorks.Clear();
                s_LastEmissionInitializeWorkCount = 0;
                s_LastEmissionInitializeInlineWorkCount = 0;
                s_LastEmissionInitializeScheduledWorkCount = 0;
                s_LastEmissionInitializeLineWorkCount = 0;
                s_LastEmissionManagedInitializeImmediateWorkCount = 0;
                s_LastEmissionManagedInitializeDeferredWorkCount = 0;
                s_LastEmissionPlanNativeReservationCount = 0;
                s_LastEmissionPlanReservedParticleCount = 0;

                bool managedInitializeRequiresImmediateCompletion = false;
                s_PendingSubEmitterProducerStates.Clear();
                s_ApplyingPendingSimulations = true;
                try
                {
                    for (int index = pendingSystemCount - 1; index >= 0; index--)
                    {
                        if (!TryResolveParticleState(
                                s_PendingSimulationHandles[index],
                                out ParticleSystemState state)
                            || state == null)
                        {
                            continue;
                        }

                        int managedInitializeWorkStart = s_EmissionInitializeWorks.Length;
                        if (s_EmissionPlanOutputs.IsCreated
                            && index < s_EmissionPlanOutputs.Length)
                        {
                            VividParticleEmissionPlanOutput emissionPlan = s_EmissionPlanOutputs[index];
                            if (emissionPlan.RequiresManagedFallback != 0)
                                s_LastEmissionPlanManagedFallbackCount++;
                            if (emissionPlan.ReservedCount > 0)
                            {
                                s_LastEmissionInitializeLineWorkCount++;
                                s_LastEmissionPlanNativeReservationCount++;
                                s_LastEmissionPlanReservedParticleCount += emissionPlan.ReservedCount;
                                s_LastEmissionInitializeWorkCount++;
                                s_LastEmissionInitializeScheduledWorkCount++;
                            }
                            state.ApplyPendingSimulationResult(emissionPlan, s_EmissionInitializeWorks);
                        }
                        else
                        {
                            s_LastEmissionPlanManagedFallbackCount++;
                            state.ApplyPendingSimulationResult(s_EmissionInitializeWorks);
                        }
                        if (s_EmissionInitializeWorks.Length > managedInitializeWorkStart
                            && state.hasPendingBirthSubEmitterRanges)
                        {
                            managedInitializeRequiresImmediateCompletion = true;
                        }
                        if (state.hasPendingSubEmitterProducerWorks)
                            s_PendingSubEmitterProducerStates.Add(state);
                    }
                }
                finally
                {
                    s_ApplyingPendingSimulations = false;
                }

                if (s_EmissionPlanInputs.IsCreated)
                    s_EmissionPlanInputs.Clear();
                if (s_EmissionInitializeTemplates.IsCreated)
                    s_EmissionInitializeTemplates.Clear();
                if (s_EmissionPlanOutputs.IsCreated)
                    s_EmissionPlanOutputs.Clear();

                bool deferManagedInitialization = false;
                if (s_EmissionInitializeWorks.Length > 0)
                {
                    int initializeWorkCount = s_EmissionInitializeWorks.Length;
                    s_LastEmissionInitializeWorkCount += initializeWorkCount;
                    deferManagedInitialization = allowDeferredParticleDataInitialization
                        && !managedInitializeRequiresImmediateCompletion;
                    if (!deferManagedInitialization)
                    {
                        using (s_KickInitializeEmittedParticlesMarker.Auto())
                        {
                            var initializeJob = new VividParticleEcsInitializeParticlesJob
                            {
                                Works = s_EmissionInitializeWorks.AsArray(),
                            };
                            if (ShouldRunEmissionInitializeInline(initializeWorkCount))
                            {
                                for (int workIndex = 0; workIndex < initializeWorkCount; workIndex++)
                                    initializeJob.Execute(workIndex);

                                s_LastEmissionInitializeInlineWorkCount += initializeWorkCount;
                            }
                            else
                            {
                                initializeJob.Schedule(
                                    initializeWorkCount,
                                    innerloopBatchCount: 1).Complete();
                                s_LastEmissionInitializeScheduledWorkCount += initializeWorkCount;
                            }

                            s_LastEmissionManagedInitializeImmediateWorkCount +=
                                initializeWorkCount;
                            s_EmissionInitializeWorks.Clear();
                        }
                    }
                }

                for (int index = 0; index < s_PendingSubEmitterProducerStates.Count; index++)
                    s_PendingSubEmitterProducerStates[index]?.AppendPendingSubEmitterProducerWorks();
                s_PendingSubEmitterProducerStates.Clear();

                RunSubEmitterCommandProducer();
                FlushSubEmitterCommands(allowDeferredParticleDataInitialization);
                if (deferManagedInitialization)
                {
                    JobHandle particleDataDependency =
                        GetPendingParticleDataInitializationDependency(
                            out bool hasParticleDataDependency);
                    int initializeWorkCount = s_EmissionInitializeWorks.Length;
                    DeferEmissionInitialization(
                        particleDataDependency,
                        hasParticleDataDependency,
                        initializeWorkCount);
                    s_LastEmissionInitializeScheduledWorkCount += initializeWorkCount;
                }
                s_PendingSimulationHandles.Clear();
            }
        }

        private static void RefreshActiveSimulationState(ParticleSystemState state)
        {
            if (state == null)
                return;

            state.SetSimulationActive(state.shouldBeInActiveSimulationList);
        }

        private static int CountActiveSimulationStatesFromEcs()
        {
            return GetOrCreateActiveSimulationLineQuery().PrepareMatchingLines();
        }

        private static VividEcsQuery GetOrCreateActiveSimulationLineQuery()
        {
            if (s_ActiveSimulationLineQuery != null)
                return s_ActiveSimulationLineQuery;

            VividParticleEcsBootstrap.RegisterTypes();
            VividEcsTypeIndex commonTypeIndex = VividEcsTypeManager.GetTypeIndex<VividParticleCommon>();
            VividEcsTypeIndex activeTypeIndex = VividEcsTypeManager.GetTypeIndex<VividParticleSimulationActive>();
            s_ActiveSimulationLineQuery = s_ParticleEcsWorld.CreateQuery()
                .WithAll(commonTypeIndex, activeTypeIndex);
            return s_ActiveSimulationLineQuery;
        }

        private static VividEcsArchetypeLineGroupCache GetOrCreateActiveSimulationModuleLineGroupCache(
            VividEcsQuery query)
        {
            VividParticleEcsBootstrap.RegisterTypes();
            VividEcsTypeIndex moduleSharedKeyTypeIndex =
                VividEcsTypeManager.GetTypeIndex<VividParticleSimulationKernelSharedKey>();
            if (s_ActiveSimulationModuleLineGroupCache == null
                || s_ActiveSimulationKernelSharedKeyTypeIndex != moduleSharedKeyTypeIndex
                || !s_ActiveSimulationModuleLineGroupCache.Matches(query, moduleSharedKeyTypeIndex))
            {
                s_ActiveSimulationHandleGroupCache?.Dispose();
                s_ActiveSimulationHandleGroupCache = null;
                s_ActiveSimulationModuleLineGroupCache = new VividEcsArchetypeLineGroupCache(
                    query,
                    moduleSharedKeyTypeIndex);
                s_ActiveSimulationKernelSharedKeyTypeIndex = moduleSharedKeyTypeIndex;
            }

            return s_ActiveSimulationModuleLineGroupCache;
        }

        private static VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
            VividParticleSimulationKernelSharedKey,
            VividParticleSystemHandle> GetOrCreateActiveSimulationHandleGroupCache(
                VividEcsArchetypeLineGroupCache lineGroupCache)
        {
            if (s_ActiveSimulationHandleGroupCache == null
                || !s_ActiveSimulationHandleGroupCache.Matches(
                    s_ParticleEcsWorld,
                    lineGroupCache))
            {
                s_ActiveSimulationHandleGroupCache?.Dispose();
                s_ActiveSimulationHandleGroupCache =
                    new VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                        VividParticleSimulationKernelSharedKey,
                        VividParticleSystemHandle>(
                        s_ParticleEcsWorld,
                        lineGroupCache);
            }

            return s_ActiveSimulationHandleGroupCache;
        }

        private static void RemovePendingSimulationState(ParticleSystemState state)
        {
            if (state == null || !s_PendingSimulationHandles.IsCreated)
                return;

            VividParticleSystemHandle systemHandle = state.systemHandle;
            for (int index = s_PendingSimulationHandles.Length - 1; index >= 0; index--)
            {
                if (!s_PendingSimulationHandles[index].Equals(systemHandle))
                    continue;

                s_PendingSimulationHandles.RemoveAtSwapBack(index);
                return;
            }
        }

        private static void EnsureNativeSimulationData()
        {
            if (!s_NativeSimulationConfigs.IsCreated)
                s_NativeSimulationConfigs = new NativeList<VividParticleNativeSimulationConfig>(64, Allocator.Persistent);
            if (!s_NativeRenderModuleConfigs.IsCreated)
                s_NativeRenderModuleConfigs = new NativeList<VividParticleNativeRenderModuleConfig>(64, Allocator.Persistent);
            if (!s_NativeSimulationBursts.IsCreated)
                s_NativeSimulationBursts = new NativeList<VividParticleNativeBurst>(64, Allocator.Persistent);
            if (!s_SimulationPrepareInputs.IsCreated)
                s_SimulationPrepareInputs = new NativeList<VividParticleSimulationPrepareInput>(64, Allocator.Persistent);
            if (!s_SimulationPrepareOutputs.IsCreated)
                s_SimulationPrepareOutputs = new NativeList<VividParticleSimulationPrepareOutput>(64, Allocator.Persistent);
            if (!s_EmissionPlanInputs.IsCreated)
                s_EmissionPlanInputs = new NativeList<VividParticleEmissionPlanInput>(64, Allocator.Persistent);
            if (!s_EmissionInitializeTemplates.IsCreated)
            {
                s_EmissionInitializeTemplates =
                    new NativeList<VividParticleEcsInitializeParticlesWork>(64, Allocator.Persistent);
            }
            if (!s_EmissionPlanOutputs.IsCreated)
                s_EmissionPlanOutputs = new NativeList<VividParticleEmissionPlanOutput>(64, Allocator.Persistent);
        }

        private static int AllocateNativeSimulationConfigSlot()
        {
            EnsureNativeSimulationData();
            if (s_FreeNativeSimulationConfigSlots.Count > 0)
                return s_FreeNativeSimulationConfigSlots.Pop();

            int slot = s_NativeSimulationConfigs.Length;
            s_NativeSimulationConfigs.Add(default);
            s_NativeRenderModuleConfigs.Add(default);
            return slot;
        }

        private static void ReleaseNativeSimulationConfigSlot(int slot)
        {
            if (!s_NativeSimulationConfigs.IsCreated
                || (uint)slot >= (uint)s_NativeSimulationConfigs.Length)
            {
                return;
            }

            s_NativeSimulationConfigs[slot] = default;
            if (s_NativeRenderModuleConfigs.IsCreated
                && (uint)slot < (uint)s_NativeRenderModuleConfigs.Length)
            {
                s_NativeRenderModuleConfigs[slot] = default;
            }
            s_FreeNativeSimulationConfigSlots.Push(slot);
        }

        private static unsafe void SyncNativeSimulationConfig(ParticleSystemState state)
        {
            if (state == null || state.system == null)
                return;

            EnsureNativeSimulationData();
            int slot = state.nativeSimulationConfigSlot;
            if ((uint)slot >= (uint)s_NativeSimulationConfigs.Length)
                return;

            VividParticleSystem system = state.system;
            VividParticleMainModule main = system.main;
            VividParticleEmissionModule emission = system.emission;
            VividParticleShapeModule shape = system.shape;
            VividParticleForceOverLifetimeModule forceOverLifetime = system.forceOverLifetime;
            VividParticleLifetimeByEmitterSpeedModule lifetimeByEmitterSpeed = system.lifetimeByEmitterSpeed;
            VividParticleNativeSimulationConfig previous = s_NativeSimulationConfigs[slot];
            Color startColor = main.startColor;
            Vector3 boxSize = shape.boxSize;
            Vector3 force = forceOverLifetime.force;
            var config = new VividParticleNativeSimulationConfig
            {
                Duration = main.duration,
                StartLifetime = main.startLifetime,
                StartSpeed = main.startSpeed,
                StartSize = main.startSize,
                GravityModifier = main.gravityModifier,
                RateOverTime = emission.rateOverTime,
                ShapeRadius = shape.radius,
                ShapeAngleRadians = math.radians(shape.angle),
                ShapeDonutRadius = shape.donutRadius,
                ShapeArcRadians = math.radians(shape.arc),
                ShapeRadiusThickness = shape.radiusThickness,
                ShapeMeshShapeType = (int)shape.meshShapeType,
                ShapeBoxSize = new float3(boxSize.x, boxSize.y, boxSize.z),
                ForceOverLifetime = new float3(force.x, force.y, force.z),
                StartColor = new float4(startColor.r, startColor.g, startColor.b, startColor.a),
                RandomSeed = main.randomSeed,
                MaxParticles = main.maxParticles,
                Loop = main.loop ? 1 : 0,
                UseAutoRandomSeed = main.useAutoRandomSeed ? 1 : 0,
                EmissionEnabled = emission.enabled ? 1 : 0,
                ShapeEnabled = shape.enabled ? 1 : 0,
                ShapeType = (int)shape.shapeType,
                SimulationSpace = (int)main.simulationSpace,
                ForceOverLifetimeEnabled = forceOverLifetime.enabled ? 1 : 0,
                ForceOverLifetimeSpace = (int)forceOverLifetime.space,
                LifetimeByEmitterSpeedEnabled = lifetimeByEmitterSpeed.enabled ? 1 : 0,
                LifetimeByEmitterSpeedRange = new float2(
                    lifetimeByEmitterSpeed.range.x,
                    lifetimeByEmitterSpeed.range.y),
                BurstOffset = previous.BurstOffset,
                BurstCount = previous.BurstCount,
                Version = previous.Version + 1,
            };

            float* lifetimeByEmitterSpeedLut = config.LifetimeByEmitterSpeedLut;
            for (int sampleIndex = 0;
                 sampleIndex < VividParticleNativeSimulationConfig.LifetimeByEmitterSpeedLutResolution;
                 sampleIndex++)
            {
                float normalizedSpeed = sampleIndex
                    / (float)(VividParticleNativeSimulationConfig.LifetimeByEmitterSpeedLutResolution - 1);
                lifetimeByEmitterSpeedLut[sampleIndex] = Mathf.Max(
                    0.0f,
                    lifetimeByEmitterSpeed.curve.Evaluate(normalizedSpeed)
                    * lifetimeByEmitterSpeed.curveMultiplier);
            }

            s_NativeSimulationConfigs[slot] = config;
            SyncNativeRenderModuleConfig(state, slot);
            s_NativeSimulationConfigUpdateCount++;
        }

        private static unsafe void SyncNativeRenderModuleConfig(ParticleSystemState state, int slot)
        {
            if (state == null
                || state.system == null
                || !s_NativeRenderModuleConfigs.IsCreated
                || (uint)slot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return;
            }

            VividParticleColorOverLifetimeModule colorOverLifetime = state.system.colorOverLifetime;
            VividParticleColorBySpeedModule colorBySpeed = state.system.colorBySpeed;
            VividParticleSizeOverLifetimeModule sizeOverLifetime = state.system.sizeOverLifetime;
            VividParticleSizeBySpeedModule sizeBySpeed = state.system.sizeBySpeed;
            VividParticleRotationOverLifetimeModule rotationOverLifetime = state.system.rotationOverLifetime;
            VividParticleRotationBySpeedModule rotationBySpeed = state.system.rotationBySpeed;
            VividParticleNoiseModule noiseModule = state.system.noise;
            VividParticleVelocityOverLifetimeModule velocityOverLifetime = state.system.velocityOverLifetime;
            VividParticleInheritVelocityModule inheritVelocity = state.system.inheritVelocity;
            VividParticleLimitVelocityOverLifetimeModule limitVelocityOverLifetime =
                state.system.limitVelocityOverLifetime;
            VividParticleTextureSheetAnimationModule textureSheetAnimation = state.system.textureSheetAnimation;
            VividParticleCustomDataModule customData = state.system.customData;
            VividParticleExternalForcesModule externalForces = state.system.externalForces;
            VividParticleTrailsModule trails = state.system.trails;
            VividParticleLightsModule lights = state.system.lights;
            VividParticleNativeRenderModuleConfig previous = s_NativeRenderModuleConfigs[slot];
            var config = new VividParticleNativeRenderModuleConfig
            {
                ColorOverLifetimeEnabled = colorOverLifetime.enabled ? 1 : 0,
                ColorBySpeedEnabled = colorBySpeed.enabled ? 1 : 0,
                SizeOverLifetimeEnabled = sizeOverLifetime.enabled ? 1 : 0,
                SizeBySpeedEnabled = sizeBySpeed.enabled ? 1 : 0,
                RotationOverLifetimeEnabled = rotationOverLifetime.enabled ? 1 : 0,
                RotationBySpeedEnabled = rotationBySpeed.enabled ? 1 : 0,
                NoiseEnabled = noiseModule.enabled ? 1 : 0,
                NoiseDamping = noiseModule.damping ? 1 : 0,
                NoiseQuality = (int)noiseModule.quality,
                NoiseRemapEnabled = noiseModule.remapEnabled ? 1 : 0,
                NoiseOctaveCount = noiseModule.octaveCount,
                VelocityOverLifetimeEnabled = velocityOverLifetime.enabled ? 1 : 0,
                VelocityOverLifetimeSpace = (int)velocityOverLifetime.space,
                InheritVelocityEnabled = inheritVelocity.enabled ? 1 : 0,
                InheritVelocityMode = (int)inheritVelocity.mode,
                LimitVelocityOverLifetimeEnabled = limitVelocityOverLifetime.enabled ? 1 : 0,
                LimitVelocitySeparateAxes = limitVelocityOverLifetime.separateAxes ? 1 : 0,
                LimitVelocitySpace = (int)limitVelocityOverLifetime.space,
                LimitVelocityMultiplyDragByParticleSize =
                    limitVelocityOverLifetime.multiplyDragByParticleSize ? 1 : 0,
                LimitVelocityMultiplyDragByParticleVelocity =
                    limitVelocityOverLifetime.multiplyDragByParticleVelocity ? 1 : 0,
                LimitVelocityDampen = limitVelocityOverLifetime.dampen,
                TextureSheetAnimationEnabled = textureSheetAnimation.enabled ? 1 : 0,
                CustomData1Mode = (int)customData.mode1,
                CustomData2Mode = (int)customData.mode2,
                LightsEnabled = lights.isActive ? 1 : 0,
                LightsUseRandomDistribution = lights.useRandomDistribution ? 1 : 0,
                LightsUseParticleColor = lights.useParticleColor ? 1 : 0,
                LightsSizeAffectsRange = lights.sizeAffectsRange ? 1 : 0,
                LightsAlphaAffectsIntensity = lights.alphaAffectsIntensity ? 1 : 0,
                LightsRatio = lights.ratio,
                LightsMaxLights = lights.maxLights,
                TrailsEnabled = trails.isActive ? 1 : 0,
                TrailsMode = (int)trails.mode,
                TrailsWorldSpace = trails.worldSpace ? 1 : 0,
                TrailsDieWithParticles = trails.dieWithParticles ? 1 : 0,
                TrailsSizeAffectsWidth = trails.sizeAffectsWidth ? 1 : 0,
                TrailsSizeAffectsLifetime = trails.sizeAffectsLifetime ? 1 : 0,
                TrailsInheritParticleColor = trails.inheritParticleColor ? 1 : 0,
                TrailsGenerateLightingData = trails.generateLightingData ? 1 : 0,
                TrailsTextureMode = (int)trails.textureMode,
                TrailsRibbonCount = trails.ribbonCount,
                TrailsSplitSubEmitterRibbons = trails.splitSubEmitterRibbons ? 1 : 0,
                TrailsAttachRibbonsToTransform = trails.attachRibbonsToTransform ? 1 : 0,
                TrailsRatio = trails.ratio,
                TrailsMinimumVertexDistance = trails.minimumVertexDistance,
                TrailsShadowBias = trails.shadowBias,
                TrailsTextureScale = new float2(trails.textureScale.x, trails.textureScale.y),
                TextureSheetTilesX = textureSheetAnimation.numTilesX,
                TextureSheetTilesY = textureSheetAnimation.numTilesY,
                TextureSheetAnimationType = (int)textureSheetAnimation.animation,
                TextureSheetRowIndex = textureSheetAnimation.rowIndex,
                TextureSheetStartFrame = textureSheetAnimation.startFrame,
                TextureSheetCycleCount = textureSheetAnimation.cycleCount,
                ColorBySpeedRange = new float2(colorBySpeed.range.x, colorBySpeed.range.y),
                SizeBySpeedRange = new float2(sizeBySpeed.range.x, sizeBySpeed.range.y),
                RotationBySpeedRange = new float2(rotationBySpeed.range.x, rotationBySpeed.range.y),
                NoiseFrequency = noiseModule.frequency,
                NoiseOctaveMultiplier = noiseModule.octaveMultiplier,
                NoiseOctaveScale = noiseModule.octaveScale,
                NoiseSizeMaxMultiplier = 1.0f,
                SizeOverLifetimeMaxMultiplier = 1.0f,
                SizeBySpeedMaxMultiplier = 1.0f,
                Version = previous.Version + 1,
            };

            float maxSizeMultiplier = 0.0f;
            float maxSizeBySpeedMultiplier = 0.0f;
            float* colorLut = config.ColorOverLifetimeLut;
            float* colorBySpeedLut = config.ColorBySpeedLut;
            float* sizeLut = config.SizeOverLifetimeLut;
            float* sizeBySpeedLut = config.SizeBySpeedLut;
            float* rotationLut = config.RotationOverLifetimeLut;
            float* rotationBySpeedLut = config.RotationBySpeedLut;
            float* noiseStrengthLut = config.NoiseStrengthLut;
            float* noiseScrollSpeedLut = config.NoiseScrollSpeedLut;
            float* noiseRemapLut = config.NoiseRemapLut;
            float* noisePositionAmountLut = config.NoisePositionAmountLut;
            float* noiseRotationAmountLut = config.NoiseRotationAmountLut;
            float* noiseSizeAmountLut = config.NoiseSizeAmountLut;
            float* velocityLut = config.VelocityOverLifetimeLut;
            float* inheritVelocityLut = config.InheritVelocityLut;
            float* limitVelocityLut = config.LimitVelocityLut;
            float* limitVelocityDragLut = config.LimitVelocityDragLut;
            float* textureSheetFrameLut = config.TextureSheetFrameOverTimeLut;
            float* customData1Lut = config.CustomData1Lut;
            float* customData2Lut = config.CustomData2Lut;
            float* externalForcesMultiplierLut = config.ExternalForcesMultiplierLut;
            float* lightsRangeLut = config.LightsRangeLut;
            float* lightsIntensityLut = config.LightsIntensityLut;
            float* trailsLifetimeLut = config.TrailsLifetimeLut;
            float* trailsWidthLut = config.TrailsWidthLut;
            float* trailsColorOverLifetimeLut = config.TrailsColorOverLifetimeLut;
            float* trailsColorOverTrailLut = config.TrailsColorOverTrailLut;
            float previousAngularVelocity = rotationOverLifetime.EvaluateAngularVelocity(0.0f) * Mathf.Deg2Rad;
            float integratedRotation = 0.0f;
            float maxNoiseStrength = 0.0f;
            float maxNoiseSizeAmount = 0.0f;
            for (int sampleIndex = 0;
                 sampleIndex < VividParticleNativeRenderModuleConfig.LifetimeLutResolution;
                 sampleIndex++)
            {
                float normalizedLifetime = sampleIndex
                    / (float)(VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
                Color colorSample = colorOverLifetime.Evaluate(normalizedLifetime);
                int colorOffset = sampleIndex * 4;
                colorLut[colorOffset] = Mathf.Max(0.0f, colorSample.r);
                colorLut[colorOffset + 1] = Mathf.Max(0.0f, colorSample.g);
                colorLut[colorOffset + 2] = Mathf.Max(0.0f, colorSample.b);
                colorLut[colorOffset + 3] = Mathf.Max(0.0f, colorSample.a);
                float speedSample = Mathf.Lerp(colorBySpeed.range.x, colorBySpeed.range.y, normalizedLifetime);
                Color colorBySpeedSample = colorBySpeed.Evaluate(speedSample);
                colorBySpeedLut[colorOffset] = Mathf.Max(0.0f, colorBySpeedSample.r);
                colorBySpeedLut[colorOffset + 1] = Mathf.Max(0.0f, colorBySpeedSample.g);
                colorBySpeedLut[colorOffset + 2] = Mathf.Max(0.0f, colorBySpeedSample.b);
                colorBySpeedLut[colorOffset + 3] = Mathf.Max(0.0f, colorBySpeedSample.a);

                float sizeSample = sizeOverLifetime.Evaluate(normalizedLifetime);
                sizeLut[sampleIndex] = sizeSample;
                maxSizeMultiplier = Mathf.Max(maxSizeMultiplier, sizeSample);
                float sizeSpeedSample = Mathf.Lerp(sizeBySpeed.range.x, sizeBySpeed.range.y, normalizedLifetime);
                float sizeBySpeedSample = sizeBySpeed.Evaluate(sizeSpeedSample);
                sizeBySpeedLut[sampleIndex] = sizeBySpeedSample;
                maxSizeBySpeedMultiplier = Mathf.Max(maxSizeBySpeedMultiplier, sizeBySpeedSample);

                if (sampleIndex > 0)
                {
                    float angularVelocity = rotationOverLifetime.EvaluateAngularVelocity(normalizedLifetime)
                        * Mathf.Deg2Rad;
                    integratedRotation += (previousAngularVelocity + angularVelocity)
                        * 0.5f
                        / (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
                    previousAngularVelocity = angularVelocity;
                }

                rotationLut[sampleIndex] = integratedRotation;
                float rotationSpeedSample = Mathf.Lerp(
                    rotationBySpeed.range.x,
                    rotationBySpeed.range.y,
                    normalizedLifetime);
                Vector3 rotationBySpeedSample = rotationBySpeed.EvaluateAngularVelocity(rotationSpeedSample);
                int rotationBySpeedOffset = sampleIndex * 3;
                rotationBySpeedLut[rotationBySpeedOffset] = rotationBySpeedSample.x;
                rotationBySpeedLut[rotationBySpeedOffset + 1] = rotationBySpeedSample.y;
                rotationBySpeedLut[rotationBySpeedOffset + 2] = rotationBySpeedSample.z;
                Vector3 noiseStrengthSample = noiseModule.EvaluateStrength(normalizedLifetime);
                noiseStrengthLut[rotationBySpeedOffset] = noiseStrengthSample.x;
                noiseStrengthLut[rotationBySpeedOffset + 1] = noiseStrengthSample.y;
                noiseStrengthLut[rotationBySpeedOffset + 2] = noiseStrengthSample.z;
                noiseScrollSpeedLut[sampleIndex] = noiseModule.EvaluateScrollSpeed(normalizedLifetime);
                Vector3 noiseRemapSample = noiseModule.EvaluateRemap(
                    new Vector3(normalizedLifetime, normalizedLifetime, normalizedLifetime));
                noiseRemapLut[rotationBySpeedOffset] = noiseRemapSample.x;
                noiseRemapLut[rotationBySpeedOffset + 1] = noiseRemapSample.y;
                noiseRemapLut[rotationBySpeedOffset + 2] = noiseRemapSample.z;
                noisePositionAmountLut[sampleIndex] = noiseModule.EvaluatePositionAmount(normalizedLifetime);
                noiseRotationAmountLut[sampleIndex] = noiseModule.EvaluateRotationAmount(normalizedLifetime);
                float noiseSizeAmount = noiseModule.EvaluateSizeAmount(normalizedLifetime);
                noiseSizeAmountLut[sampleIndex] = noiseSizeAmount;
                maxNoiseStrength = Mathf.Max(
                    maxNoiseStrength,
                    Mathf.Abs(noiseStrengthSample.x),
                    Mathf.Abs(noiseStrengthSample.y),
                    Mathf.Abs(noiseStrengthSample.z));
                maxNoiseSizeAmount = Mathf.Max(maxNoiseSizeAmount, Mathf.Abs(noiseSizeAmount));
                Vector3 velocitySample = velocityOverLifetime.Evaluate(normalizedLifetime);
                int velocityOffset = sampleIndex * 3;
                velocityLut[velocityOffset] = velocitySample.x;
                velocityLut[velocityOffset + 1] = velocitySample.y;
                velocityLut[velocityOffset + 2] = velocitySample.z;
                inheritVelocityLut[sampleIndex] = inheritVelocity.Evaluate(normalizedLifetime);
                Vector3 limitVelocitySample = limitVelocityOverLifetime.EvaluateLimit(normalizedLifetime);
                limitVelocityLut[velocityOffset] = limitVelocitySample.x;
                limitVelocityLut[velocityOffset + 1] = limitVelocitySample.y;
                limitVelocityLut[velocityOffset + 2] = limitVelocitySample.z;
                limitVelocityDragLut[sampleIndex] =
                    limitVelocityOverLifetime.EvaluateDrag(normalizedLifetime);
                textureSheetFrameLut[sampleIndex] = textureSheetAnimation.EvaluateFrame(normalizedLifetime);
                Vector4 customData1 = customData.Evaluate(
                    VividParticleCustomDataStream.Custom1,
                    normalizedLifetime);
                Vector4 customData2 = customData.Evaluate(
                    VividParticleCustomDataStream.Custom2,
                    normalizedLifetime);
                customData1Lut[colorOffset] = customData1.x;
                customData1Lut[colorOffset + 1] = customData1.y;
                customData1Lut[colorOffset + 2] = customData1.z;
                customData1Lut[colorOffset + 3] = customData1.w;
                customData2Lut[colorOffset] = customData2.x;
                customData2Lut[colorOffset + 1] = customData2.y;
                customData2Lut[colorOffset + 2] = customData2.z;
                customData2Lut[colorOffset + 3] = customData2.w;
                externalForcesMultiplierLut[sampleIndex] =
                    externalForces.EvaluateMultiplier(normalizedLifetime);
                lightsRangeLut[sampleIndex] = lights.EvaluateRange(normalizedLifetime);
                lightsIntensityLut[sampleIndex] = lights.EvaluateIntensity(normalizedLifetime);
                trailsLifetimeLut[sampleIndex] = trails.EvaluateLifetime(normalizedLifetime);
                trailsWidthLut[sampleIndex] = trails.EvaluateWidth(normalizedLifetime);
                Color trailLifetimeColor = trails.colorOverLifetime.Evaluate(normalizedLifetime);
                Color trailLengthColor = trails.colorOverTrail.Evaluate(normalizedLifetime);
                trailsColorOverLifetimeLut[colorOffset] = trailLifetimeColor.r;
                trailsColorOverLifetimeLut[colorOffset + 1] = trailLifetimeColor.g;
                trailsColorOverLifetimeLut[colorOffset + 2] = trailLifetimeColor.b;
                trailsColorOverLifetimeLut[colorOffset + 3] = trailLifetimeColor.a;
                trailsColorOverTrailLut[colorOffset] = trailLengthColor.r;
                trailsColorOverTrailLut[colorOffset + 1] = trailLengthColor.g;
                trailsColorOverTrailLut[colorOffset + 2] = trailLengthColor.b;
                trailsColorOverTrailLut[colorOffset + 3] = trailLengthColor.a;
            }

            config.SizeOverLifetimeMaxMultiplier = sizeOverLifetime.enabled
                ? maxSizeMultiplier
                : 1.0f;
            config.SizeBySpeedMaxMultiplier = sizeBySpeed.enabled
                ? maxSizeBySpeedMultiplier
                : 1.0f;
            config.NoiseSizeMaxMultiplier = noiseModule.enabled && noiseModule.hasSizeEffect
                ? Mathf.Max(1.0f, 1.0f + maxNoiseStrength * maxNoiseSizeAmount * 0.5f)
                : 1.0f;
            s_NativeRenderModuleConfigs[slot] = config;
        }

        private static unsafe bool TryGetNativeSpeedModuleData(
            int configSlot,
            out float4* colorLut,
            out float* sizeLut,
            out int colorEnabled,
            out int sizeEnabled,
            out float2 colorRange,
            out float2 sizeRange,
            out float maxSizeMultiplier)
        {
            colorLut = null;
            sizeLut = null;
            colorEnabled = 0;
            sizeEnabled = 0;
            colorRange = new float2(0.0f, 1.0f);
            sizeRange = new float2(0.0f, 1.0f);
            maxSizeMultiplier = 1.0f;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            colorLut = (float4*)config->ColorBySpeedLut;
            sizeLut = config->SizeBySpeedLut;
            colorEnabled = config->ColorBySpeedEnabled;
            sizeEnabled = config->SizeBySpeedEnabled;
            colorRange = config->ColorBySpeedRange;
            sizeRange = config->SizeBySpeedRange;
            maxSizeMultiplier = math.max(0.0f, config->SizeBySpeedMaxMultiplier);
            return true;
        }

        private static unsafe bool TryGetNativeRenderModuleConfig(
            int configSlot,
            out VividParticleNativeRenderModuleConfig* config)
        {
            config = null;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            config = (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                .AsArray()
                .GetUnsafeReadOnlyPtr() + configSlot;
            return true;
        }

        private static unsafe bool TryGetNativeRotationBySpeedData(
            int configSlot,
            out float3* rotationLut,
            out int enabled,
            out float2 speedRange)
        {
            rotationLut = null;
            enabled = 0;
            speedRange = new float2(0.0f, 1.0f);
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            rotationLut = (float3*)config->RotationBySpeedLut;
            enabled = config->RotationBySpeedEnabled;
            speedRange = config->RotationBySpeedRange;
            return true;
        }

        private static unsafe bool TryGetNativeNoiseData(
            int configSlot,
            out float3* strengthLut,
            out float* scrollSpeedLut,
            out float3* remapLut,
            out float* positionAmountLut,
            out float* rotationAmountLut,
            out float* sizeAmountLut,
            out float noiseSizeMaxMultiplier,
            out int enabled,
            out int quality,
            out int remapEnabled,
            out float frequency,
            out int damping,
            out int octaveCount,
            out float octaveMultiplier,
            out float octaveScale)
        {
            strengthLut = null;
            scrollSpeedLut = null;
            remapLut = null;
            positionAmountLut = null;
            rotationAmountLut = null;
            sizeAmountLut = null;
            noiseSizeMaxMultiplier = 1.0f;
            enabled = 0;
            quality = (int)VividParticleNoiseQuality.High;
            remapEnabled = 0;
            frequency = 0.0f;
            damping = 0;
            octaveCount = 1;
            octaveMultiplier = 0.5f;
            octaveScale = 2.0f;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
                return false;

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            strengthLut = (float3*)config->NoiseStrengthLut;
            scrollSpeedLut = config->NoiseScrollSpeedLut;
            remapLut = (float3*)config->NoiseRemapLut;
            positionAmountLut = config->NoisePositionAmountLut;
            rotationAmountLut = config->NoiseRotationAmountLut;
            sizeAmountLut = config->NoiseSizeAmountLut;
            noiseSizeMaxMultiplier = math.max(1.0f, config->NoiseSizeMaxMultiplier);
            enabled = config->NoiseEnabled;
            quality = math.clamp(
                config->NoiseQuality,
                (int)VividParticleNoiseQuality.High,
                (int)VividParticleNoiseQuality.Low);
            remapEnabled = config->NoiseRemapEnabled;
            frequency = math.max(0.0f, config->NoiseFrequency);
            damping = config->NoiseDamping;
            octaveCount = math.clamp(config->NoiseOctaveCount, 1, 4);
            octaveMultiplier = math.saturate(config->NoiseOctaveMultiplier);
            octaveScale = math.max(1.0f, config->NoiseOctaveScale);
            return true;
        }

        private static unsafe bool TryGetNativeInheritVelocityData(
            int configSlot,
            out float* curveLut,
            out int enabled,
            out int mode)
        {
            curveLut = null;
            enabled = 0;
            mode = (int)VividParticleInheritVelocityMode.Initial;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            curveLut = config->InheritVelocityLut;
            enabled = config->InheritVelocityEnabled;
            mode = math.clamp(
                config->InheritVelocityMode,
                (int)VividParticleInheritVelocityMode.Initial,
                (int)VividParticleInheritVelocityMode.Current);
            return true;
        }

        private static unsafe bool TryGetNativeLifetimeModuleData(
            int configSlot,
            out float4* colorLut,
            out float* sizeLut,
            out float* rotationLut,
            out float3* velocityLut,
            out int colorEnabled,
            out int sizeEnabled,
            out int rotationEnabled,
            out int velocityEnabled,
            out int velocitySpace,
            out float maxSizeMultiplier)
        {
            colorLut = null;
            sizeLut = null;
            rotationLut = null;
            velocityLut = null;
            colorEnabled = 0;
            sizeEnabled = 0;
            rotationEnabled = 0;
            velocityEnabled = 0;
            velocitySpace = 0;
            maxSizeMultiplier = 1.0f;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            colorLut = (float4*)config->ColorOverLifetimeLut;
            sizeLut = config->SizeOverLifetimeLut;
            rotationLut = config->RotationOverLifetimeLut;
            velocityLut = (float3*)config->VelocityOverLifetimeLut;
            colorEnabled = config->ColorOverLifetimeEnabled;
            sizeEnabled = config->SizeOverLifetimeEnabled;
            rotationEnabled = config->RotationOverLifetimeEnabled;
            velocityEnabled = config->VelocityOverLifetimeEnabled;
            velocitySpace = config->VelocityOverLifetimeSpace;
            maxSizeMultiplier = math.max(0.0f, config->SizeOverLifetimeMaxMultiplier);
            return true;
        }

        private static unsafe bool TryGetNativeTextureSheetAnimationData(
            int configSlot,
            out float* frameOverTimeLut,
            out int enabled,
            out int tilesX,
            out int tilesY,
            out int animationType,
            out int rowIndex,
            out float startFrame,
            out float cycleCount)
        {
            frameOverTimeLut = null;
            enabled = 0;
            tilesX = 1;
            tilesY = 1;
            animationType = 0;
            rowIndex = 0;
            startFrame = 0.0f;
            cycleCount = 1.0f;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            frameOverTimeLut = config->TextureSheetFrameOverTimeLut;
            enabled = config->TextureSheetAnimationEnabled;
            tilesX = math.max(1, config->TextureSheetTilesX);
            tilesY = math.max(1, config->TextureSheetTilesY);
            animationType = config->TextureSheetAnimationType;
            rowIndex = math.clamp(config->TextureSheetRowIndex, 0, tilesY - 1);
            startFrame = config->TextureSheetStartFrame;
            cycleCount = math.max(0.0f, config->TextureSheetCycleCount);
            return true;
        }

        private static unsafe bool TryGetNativeCustomData(
            int configSlot,
            out float4* customData1Lut,
            out float4* customData2Lut,
            out int customData1Mode,
            out int customData2Mode)
        {
            customData1Lut = null;
            customData2Lut = null;
            customData1Mode = (int)VividParticleCustomDataMode.Disabled;
            customData2Mode = (int)VividParticleCustomDataMode.Disabled;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            customData1Lut = (float4*)config->CustomData1Lut;
            customData2Lut = (float4*)config->CustomData2Lut;
            customData1Mode = config->CustomData1Mode;
            customData2Mode = config->CustomData2Mode;
            return true;
        }

        private static unsafe bool TryGetNativeExternalForcesMultiplier(
            int configSlot,
            out float* multiplierLut)
        {
            multiplierLut = null;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            multiplierLut = (configs + configSlot)->ExternalForcesMultiplierLut;
            return true;
        }

        private static unsafe bool TryGetNativeLimitVelocityData(
            int configSlot,
            out float3* limitLut,
            out float* dragLut,
            out int enabled,
            out int separateAxes,
            out int space,
            out float dampen,
            out int multiplyDragByParticleSize,
            out int multiplyDragByParticleVelocity)
        {
            limitLut = null;
            dragLut = null;
            enabled = 0;
            separateAxes = 0;
            space = 0;
            dampen = 0.0f;
            multiplyDragByParticleSize = 0;
            multiplyDragByParticleVelocity = 0;
            if (!s_NativeRenderModuleConfigs.IsCreated
                || (uint)configSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            VividParticleNativeRenderModuleConfig* configs =
                (VividParticleNativeRenderModuleConfig*)s_NativeRenderModuleConfigs
                    .AsArray()
                    .GetUnsafeReadOnlyPtr();
            VividParticleNativeRenderModuleConfig* config = configs + configSlot;
            limitLut = (float3*)config->LimitVelocityLut;
            dragLut = config->LimitVelocityDragLut;
            enabled = config->LimitVelocityOverLifetimeEnabled;
            separateAxes = config->LimitVelocitySeparateAxes;
            space = config->LimitVelocitySpace;
            dampen = math.saturate(config->LimitVelocityDampen);
            multiplyDragByParticleSize = config->LimitVelocityMultiplyDragByParticleSize;
            multiplyDragByParticleVelocity = config->LimitVelocityMultiplyDragByParticleVelocity;
            return true;
        }

        private static void RebuildNativeSimulationBursts()
        {
            EnsureNativeSimulationData();
            s_NativeSimulationBursts.Clear();
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                ParticleSystemState state = pair.Value;
                int slot = state.nativeSimulationConfigSlot;
                if ((uint)slot >= (uint)s_NativeSimulationConfigs.Length)
                    continue;

                VividParticleBurst[] bursts = pair.Key != null
                    ? pair.Key.emission.bursts
                    : null;
                int burstOffset = s_NativeSimulationBursts.Length;
                int burstCount = bursts?.Length ?? 0;
                for (int burstIndex = 0; burstIndex < burstCount; burstIndex++)
                {
                    s_NativeSimulationBursts.Add(new VividParticleNativeBurst
                    {
                        Time = bursts[burstIndex].time,
                        Count = bursts[burstIndex].count,
                    });
                }

                VividParticleNativeSimulationConfig config = s_NativeSimulationConfigs[slot];
                config.BurstOffset = burstOffset;
                config.BurstCount = burstCount;
                s_NativeSimulationConfigs[slot] = config;
            }

            s_NativeSimulationBurstRebuildCount++;
        }

        private static VividParticleSystemId AllocateParticleSystemId()
        {
            int firstCandidate = s_NextParticleSystemId;
            do
            {
                int candidate = s_NextParticleSystemId;
                s_NextParticleSystemId = s_NextParticleSystemId == int.MaxValue
                    ? 1
                    : s_NextParticleSystemId + 1;
                if (!s_StatesBySystemId.ContainsKey(candidate))
                    return new VividParticleSystemId(candidate);
            }
            while (s_NextParticleSystemId != firstCandidate);

            throw new InvalidOperationException("No Vivid particle system ids are available.");
        }

        private static VividParticleSystemHandle AllocateParticleSystemHandle()
        {
            if (s_FreeStateSlots.Count > 0)
            {
                int reusedSlot = s_FreeStateSlots.Pop();
                return new VividParticleSystemHandle(reusedSlot, s_StateSlotVersions[reusedSlot]);
            }

            int slot = s_StateSlots.Count;
            int version = s_NextStateSlotVersion;
            s_NextStateSlotVersion = s_NextStateSlotVersion == int.MaxValue
                ? 1
                : s_NextStateSlotVersion + 1;
            s_StateSlots.Add(null);
            s_StateSlotVersions.Add(version);
            return new VividParticleSystemHandle(slot, version);
        }

        private static void ReleaseParticleSystemHandle(
            VividParticleSystemHandle handle,
            ParticleSystemState expectedState)
        {
            if (!handle.IsValid
                || (uint)handle.Slot >= (uint)s_StateSlots.Count
                || s_StateSlotVersions[handle.Slot] != handle.Version
                || !ReferenceEquals(s_StateSlots[handle.Slot], expectedState))
            {
                return;
            }

            s_StateSlots[handle.Slot] = null;
            s_StateSlotVersions[handle.Slot] = handle.Version == int.MaxValue
                ? 1
                : handle.Version + 1;
            s_FreeStateSlots.Push(handle.Slot);
        }

        private static bool TryResolveParticleState(
            VividParticleSystemHandle handle,
            out ParticleSystemState state)
        {
            state = null;
            if (!handle.IsValid
                || (uint)handle.Slot >= (uint)s_StateSlots.Count
                || s_StateSlotVersions[handle.Slot] != handle.Version)
            {
                return false;
            }

            state = s_StateSlots[handle.Slot];
            return state != null && state.systemHandle.Equals(handle);
        }

        private static void DisposeActiveSystemHandleCaches()
        {
            s_ActiveSimulationHandleGroupCache?.Dispose();
            s_ActiveSimulationHandleGroupCache = null;
            s_ActiveRendererHandleGroupCache?.Dispose();
            s_ActiveRendererHandleGroupCache = null;
            s_ActiveLightSystemHandleCache?.Dispose();
            s_ActiveLightSystemHandleCache = null;
            s_ActiveTrailSystemHandleCache?.Dispose();
            s_ActiveTrailSystemHandleCache = null;
        }

        private static void RefreshActiveRendererState(ParticleSystemState state)
        {
            if (state == null)
                return;

            bool active = state.shouldBeInActiveRendererList;
            if (!state.SetRendererActive(active))
                return;

            if (active)
            {
                s_RendererManager.CancelQueuedRemove(state);
                return;
            }

            if (state.hasRendererHandle)
                s_RendererManager.QueueRemove(state);
        }

        private static int CountActiveRendererStatesFromEcs()
        {
            return GetOrCreateActiveRendererLineQuery().PrepareMatchingLines();
        }

        private static VividEcsQuery GetOrCreateActiveRendererLineQuery()
        {
            if (s_ActiveRendererLineQuery != null)
                return s_ActiveRendererLineQuery;

            VividParticleEcsBootstrap.RegisterTypes();
            VividEcsTypeIndex commonTypeIndex = VividEcsTypeManager.GetTypeIndex<VividParticleCommon>();
            VividEcsTypeIndex activeTypeIndex = VividEcsTypeManager.GetTypeIndex<VividParticleRendererActive>();
            s_ActiveRendererLineQuery = s_ParticleEcsWorld.CreateQuery()
                .WithAll(commonTypeIndex, activeTypeIndex);
            return s_ActiveRendererLineQuery;
        }

        private static VividEcsArchetypeLineGroupCache GetOrCreateActiveRendererSharedLineGroupCache(
            VividEcsQuery query)
        {
            VividParticleEcsBootstrap.RegisterTypes();
            VividEcsTypeIndex sharedKeyTypeIndex =
                VividEcsTypeManager.GetTypeIndex<VividParticleRendererSharedKey>();
            if (s_ActiveRendererSharedLineGroupCache == null
                || s_ActiveRendererSharedKeyTypeIndex != sharedKeyTypeIndex
                || !s_ActiveRendererSharedLineGroupCache.Matches(query, sharedKeyTypeIndex))
            {
                s_ActiveRendererHandleGroupCache?.Dispose();
                s_ActiveRendererHandleGroupCache = null;
                s_ActiveRendererSharedLineGroupCache = new VividEcsArchetypeLineGroupCache(
                    query,
                    sharedKeyTypeIndex);
                s_ActiveRendererSharedKeyTypeIndex = sharedKeyTypeIndex;
            }

            return s_ActiveRendererSharedLineGroupCache;
        }

        private static VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
            VividParticleRendererSharedKey,
            VividParticleSystemHandle> GetOrCreateActiveRendererHandleGroupCache(
                VividEcsArchetypeLineGroupCache lineGroupCache)
        {
            if (s_ActiveRendererHandleGroupCache == null
                || !s_ActiveRendererHandleGroupCache.Matches(
                    s_ParticleEcsWorld,
                    lineGroupCache))
            {
                s_ActiveRendererHandleGroupCache?.Dispose();
                s_ActiveRendererHandleGroupCache =
                    new VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                        VividParticleRendererSharedKey,
                        VividParticleSystemHandle>(
                        s_ParticleEcsWorld,
                        lineGroupCache);
            }

            return s_ActiveRendererHandleGroupCache;
        }

        private static void CompleteAndUploadAll(bool forceUpload, bool oncePerFrame)
        {
            s_RendererUpdatePreparedByKick = false;
            ScheduleRendererUpdate(
                forceUpload,
                oncePerFrame,
                forceSimulationCompletion: true);
            CompletePendingUploadForRendering(oncePerFrame);
        }

        private static void ScheduleRendererUpdate(
            bool forceUpload,
            bool oncePerFrame,
            bool forceSimulationCompletion = false)
        {
            if (oncePerFrame && s_LastRendererUpdateFrame == Time.frameCount)
                return;

            s_RendererManager.DrainCullingResults();
            s_RendererManager.CompletePendingUpload();
            if (forceSimulationCompletion || s_PendingSimulationRequiresImmediateCompletion)
            {
                CompletePendingSimulations(
                    allowDeferredParticleDataInitialization: true);
            }
            SortAgeSortedSystemsIfNeeded();
            JobHandle particleDataDependency =
                GetPendingParticleDataInitializationDependency(out bool hasParticleDataDependency);
            VividEcsQuery activeRendererQuery = GetOrCreateActiveRendererLineQuery();
            VividEcsArchetypeLineGroupCache rendererGroupCache =
                GetOrCreateActiveRendererSharedLineGroupCache(activeRendererQuery);
            int previousGroupBuildCount = rendererGroupCache.cacheRebuildCount;
            int previousGroupHitCount = rendererGroupCache.cacheHitCount;
            bool rendererGroupsRebuilt = rendererGroupCache.Prepare();
            VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                VividParticleRendererSharedKey,
                VividParticleSystemHandle> rendererHandleGroupCache =
                    GetOrCreateActiveRendererHandleGroupCache(rendererGroupCache);
            rendererHandleGroupCache.Prepare(rendererGroupsRebuilt);
            NativeArray<VividEcsLineGroupSharedAttachmentRange<VividParticleRendererSharedKey>>
                rendererGroups = rendererHandleGroupCache.groups;
            NativeArray<VividEcsLineGroupAttachment<VividParticleSystemHandle>> rendererHandles =
                rendererHandleGroupCache.attachments;
            s_LastActiveRendererSharedGroupCount = rendererGroups.Length;
            s_LastRendererSharedGroupCacheBuildCount =
                rendererGroupCache.cacheRebuildCount - previousGroupBuildCount;
            s_LastRendererSharedGroupCacheHitCount =
                rendererGroupCache.cacheHitCount - previousGroupHitCount;
            s_LastRendererSharedGroupSourceScanCount = rendererGroupCache.lastSourceLineScanCount;
            ScheduleParticleLightUpdate(particleDataDependency);
            ScheduleParticleTrailUpdate(particleDataDependency);

            using (s_BRGUploadUpdateAllMarker.Auto())
            {
                s_RendererManager.UpdateAll(
                    rendererGroups,
                    rendererHandles,
                    activeRendererQuery.cachedMatchingLineCount,
                    forceUpload,
                    particleDataDependency,
                    hasParticleDataDependency);
            }

            s_RendererManager.Commit();
            s_LastRendererUpdateFrame = Time.frameCount;
            s_LastCompleteAndUploadFrame = -1;
            s_LastPipelinePreparedFrame = -1;
            RequestEditorRenderUpdateForActiveSystems();
        }

        private static JobHandle GetPendingRendererReadDependency(out bool hasDependency)
        {
            JobHandle dependency = default;
            hasDependency = false;
            if (s_RendererManager.hasPendingBounds)
            {
                dependency = s_RendererManager.pendingBounds;
                hasDependency = true;
            }

            if (s_RendererManager.hasPendingUpload)
            {
                dependency = hasDependency
                    ? JobHandle.CombineDependencies(
                        dependency,
                        s_RendererManager.pendingUpload)
                    : s_RendererManager.pendingUpload;
                hasDependency = true;
            }

            if (s_LightManager.hasPendingJob)
            {
                dependency = hasDependency
                    ? JobHandle.CombineDependencies(dependency, s_LightManager.pendingJob)
                    : s_LightManager.pendingJob;
                hasDependency = true;
            }

            if (s_TrailManager.hasPendingJob)
            {
                dependency = hasDependency
                    ? JobHandle.CombineDependencies(dependency, s_TrailManager.pendingJob)
                    : s_TrailManager.pendingJob;
                hasDependency = true;
            }

            return dependency;
        }

        private static void ScheduleParticleLightUpdate(JobHandle particleDataDependency)
        {
            s_LightManager.BeginCollect();
            s_LastActiveLightQueryLineCount = 0;
            s_LastInvalidActiveLightQueryLineCount = 0;
            if (!s_NativeRenderModuleConfigs.IsCreated)
                return;

            VividEcsQuery query = GetOrCreateActiveLightLineQuery();
            VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle> handleCache =
                GetOrCreateSystemHandleCache(query, ref s_ActiveLightSystemHandleCache);
            handleCache.Prepare();
            int lineCount = query.cachedMatchingLineCount;
            s_LastActiveLightQueryLineCount = lineCount;
            NativeArray<VividEcsQueryLineAttachment<VividParticleSystemHandle>> handles =
                handleCache.attachments;
            s_LastInvalidActiveLightQueryLineCount = math.max(0, lineCount - handles.Length);
            for (int handleIndex = 0; handleIndex < handles.Length; handleIndex++)
            {
                if (TryResolveParticleState(handles[handleIndex].Value, out ParticleSystemState state)
                    && state.TryCreateParticleLightSource(out VividParticleLightSource source))
                {
                    s_LightManager.AddSource(source);
                }
                else
                {
                    s_LastInvalidActiveLightQueryLineCount++;
                }
            }

            s_LightManager.Schedule(
                s_NativeRenderModuleConfigs.AsArray(),
                particleDataDependency);
        }

        private static void ScheduleParticleTrailUpdate(JobHandle particleDataDependency)
        {
            s_TrailManager.BeginCollect();
            s_LastActiveTrailQueryLineCount = 0;
            s_LastInvalidActiveTrailQueryLineCount = 0;
            if (!s_NativeRenderModuleConfigs.IsCreated)
                return;

            VividEcsQuery query = GetOrCreateActiveTrailLineQuery();
            VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle> handleCache =
                GetOrCreateSystemHandleCache(query, ref s_ActiveTrailSystemHandleCache);
            handleCache.Prepare();
            int lineCount = query.cachedMatchingLineCount;
            s_LastActiveTrailQueryLineCount = lineCount;
            NativeArray<VividEcsQueryLineAttachment<VividParticleSystemHandle>> handles =
                handleCache.attachments;
            s_LastInvalidActiveTrailQueryLineCount = math.max(0, lineCount - handles.Length);
            for (int handleIndex = 0; handleIndex < handles.Length; handleIndex++)
            {
                if (TryResolveParticleState(handles[handleIndex].Value, out ParticleSystemState state)
                    && state.TryCreateParticleTrailSource(out VividParticleTrailSource source))
                {
                    s_TrailManager.AddSource(source);
                }
                else
                {
                    s_LastInvalidActiveTrailQueryLineCount++;
                }
            }

            s_TrailManager.Schedule(
                s_NativeRenderModuleConfigs.AsArray(),
                Time.realtimeSinceStartup,
                particleDataDependency);
        }

        private static VividEcsQuery GetOrCreateActiveLightLineQuery()
        {
            if (s_ActiveLightLineQuery != null)
                return s_ActiveLightLineQuery;

            VividParticleEcsBootstrap.RegisterTypes();
            s_ActiveLightLineQuery = s_ParticleEcsWorld.CreateQuery()
                .WithAll(
                    VividEcsTypeManager.GetTypeIndex<VividParticleCommon>(),
                    VividEcsTypeManager.GetTypeIndex<VividParticleRendererActive>(),
                    VividEcsTypeManager.GetTypeIndex<VividParticleLightsActive>());
            return s_ActiveLightLineQuery;
        }

        private static VividEcsQuery GetOrCreateActiveTrailLineQuery()
        {
            if (s_ActiveTrailLineQuery != null)
                return s_ActiveTrailLineQuery;

            VividParticleEcsBootstrap.RegisterTypes();
            s_ActiveTrailLineQuery = s_ParticleEcsWorld.CreateQuery()
                .WithAll(
                    VividEcsTypeManager.GetTypeIndex<VividParticleCommon>(),
                    VividEcsTypeManager.GetTypeIndex<VividParticleRendererActive>(),
                    VividEcsTypeManager.GetTypeIndex<VividParticleTrailsActive>());
            return s_ActiveTrailLineQuery;
        }

        private static VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle>
            GetOrCreateSystemHandleCache(
                VividEcsQuery query,
                ref VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle> cache)
        {
            if (cache == null || !cache.Matches(s_ParticleEcsWorld, query))
            {
                cache?.Dispose();
                cache = new VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle>(
                    s_ParticleEcsWorld,
                    query);
            }

            return cache;
        }

        private static void CompletePendingUploadForRendering(bool oncePerFrame)
        {
            if (oncePerFrame && s_LastCompleteAndUploadFrame == Time.frameCount)
            {
                s_RendererManager.DrainCullingOutputResults();
                return;
            }

            s_RendererManager.CompletePendingUpload();
            CompletePendingParticleDataInitialization();

            s_RendererManager.DrainCullingOutputResults();
            s_LastCompleteAndUploadFrame = Time.frameCount;
        }

        private static void UploadRenderingState(ParticleSystemState state, bool forceUpload)
        {
            if (state == null)
                return;

            s_RendererManager.CompletePendingUpload();
            CompletePendingParticleDataInitialization();
            using (s_BRGUploadUpdateOneMarker.Auto())
            {
                s_RendererManager.Update(state, forceUpload);
            }
            s_LastCompleteAndUploadFrame = -1;
            s_LastPipelinePreparedFrame = -1;
        }

        [Flags]
        private enum ParticleSimulationJobFlags : uint
        {
            None = 0u,
            Integrate = 1u << 0,
        }

        private readonly struct ParticleSimulationJobContext : IVividEcsManagerJobModuleFlags
        {
            public ParticleSimulationJobContext(
                ParticleSystemState state,
                VividParticleSystemFrameSnapshot snapshot)
            {
                State = state;
                Snapshot = snapshot;
                EnabledModuleFlags = state != null && state.CanScheduleIntegrateJob(snapshot)
                    ? (uint)ParticleSimulationJobFlags.Integrate
                    : 0u;
            }

            public readonly ParticleSystemState State;
            public readonly VividParticleSystemFrameSnapshot Snapshot;

            public uint EnabledModuleFlags { get; }
        }
    }
}
