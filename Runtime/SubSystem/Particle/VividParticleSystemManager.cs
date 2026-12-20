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
using VividRP.Runtime.Particle.GPU;
using VividRP.Runtime.Particle.Trail;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace VividRP.Runtime.Particle
{
    public static partial class VividParticleSystemManager
    {
        public const string DefaultShaderName = "VividRP/Particles/Unlit";
        public const string PickingShaderName = DefaultShaderName;

        internal const uint PerInstanceMetadataMask = 0x80000000u;
        internal const int SizeOfFloat3 = sizeof(float) * 3;
        internal const int SizeOfFloat4 = sizeof(float) * 4;
        internal const int SizeOfPackedColor = sizeof(uint);
        internal const int SizeOfSharedGpuData = SizeOfFloat4 * 2;
        internal const int ZeroBlockByteSize = SizeOfFloat4;
        internal const int BillboardPageSize = VividEcsConstants.PageEntryCount;
        internal const int SharedDataFloat4Count = 14;
        internal const int MaxSharedDataCopyRangeCount = (SharedDataFloat4Count + 1) / 2;
        internal const int SharedDataByteSize = SharedDataFloat4Count * SizeOfFloat4;
        internal const int SpanSharedDataByteSize = SizeOfFloat4;
        internal const int SharedDataLocalToWorldColumn0Index = 0;
        internal const int SharedDataLocalToWorldColumn1Index = 1;
        internal const int SharedDataLocalToWorldColumn2Index = 2;
        internal const int SharedDataLocalToWorldColumn3Index = 3;
        internal const int SharedDataRendererParametersIndex = 6;
        internal const int SharedDataVisibilityIndex = 8;
        internal const int SharedDataRuntimeFlagsIndex = 9;
        internal const int SharedDataPickingIndex = 10;
        internal const int SharedDataPivotIndex = 12;
        internal const int SharedDataFlipIndex = 13;
        internal const uint SharedDataAllFloat4Mask = (1u << SharedDataFloat4Count) - 1u;
        internal const uint SharedDataTransformFloat4Mask = (1u << SharedDataLocalToWorldColumn0Index)
            | (1u << SharedDataLocalToWorldColumn1Index)
            | (1u << SharedDataLocalToWorldColumn2Index)
            | (1u << SharedDataLocalToWorldColumn3Index);
        internal const uint SharedDataActiveCountFloat4Mask = (1u << 5) | (1u << SharedDataVisibilityIndex);
        internal const uint SharedDataRendererParametersFloat4Mask = 1u << SharedDataRendererParametersIndex;
        internal const uint SharedDataRuntimeFlagsFloat4Mask = 1u << SharedDataRuntimeFlagsIndex;
        internal const uint SharedDataPickingFloat4Mask = 1u << SharedDataPickingIndex;
        internal const uint SharedDataPivotFloat4Mask = 1u << SharedDataPivotIndex;
        internal const uint SharedDataFlipFloat4Mask = 1u << SharedDataFlipIndex;
        internal const uint SharedDataSizeFloat4Mask = 1u << 5;
        internal const int UploadColumnPositionSizeMask = 1 << 0;
        internal const int UploadColumnBaseColorMask = 1 << 1;
        internal const int UploadColumnRotationMask = 1 << 2;
        internal const int UploadColumnVelocityStretchMask = 1 << 3;
        internal const int UploadColumnScaleMask = 1 << 4;
        internal const int UploadColumnUVMask = 1 << 5;
        internal const int UploadColumnCustomData1Mask = 1 << 6;
        internal const int UploadColumnCustomData2Mask = 1 << 7;
        internal const int UploadColumnMeshIndexMask = 1 << 8;
        internal const uint RenderJobTransformUploadFlag = 1u << 0;
        internal const uint RenderJobColorUploadFlag = 1u << 1;
        internal const uint RenderJobVelocityStretchUploadFlag = 1u << 2;
        internal const uint RenderJobUVUploadFlag = 1u << 3;
        internal const uint RenderJobCustomDataUploadFlag = 1u << 4;
        internal const uint RenderJobMeshIndexUploadFlag = 1u << 5;
        internal const uint RenderJobExtraDataUploadFlag = RenderJobUVUploadFlag
            | RenderJobCustomDataUploadFlag
            | RenderJobMeshIndexUploadFlag;
        internal const uint RenderJobSharedDataFlag = 1u << 6;
        internal const uint RenderJobAllPageUploadFlags = RenderJobTransformUploadFlag
            | RenderJobColorUploadFlag
            | RenderJobVelocityStretchUploadFlag
            | RenderJobExtraDataUploadFlag;

        private const int UploadColumnTransformMask = UploadColumnPositionSizeMask
            | UploadColumnRotationMask
            | UploadColumnScaleMask;
        private const int UploadColumnExtraDataMask = UploadColumnUVMask
            | UploadColumnCustomData1Mask
            | UploadColumnCustomData2Mask
            | UploadColumnMeshIndexMask;
        private const int UploadColumnCustomDataMask = UploadColumnCustomData1Mask | UploadColumnCustomData2Mask;
        private const int InstanceDataBufferCount = 3;
        private const int BillboardPageInstanceBaseMask = 0x00ffffff;
        private const int BillboardPageInstanceCountShift = 24;
        private const float GravityAcceleration = 9.81f;
        private const float MinimumSimulationStep = 0.000001f;
        private const float EmissionAccumulatorTolerance = 0.0001f;
        private const float MaximumEditorSimulationStep = 0.1f;
        private const int SimulationPrepareScheduleThreshold = 256;
        private const int MaximumSubEmitterCommandDepth = 4;
        private const int MaximumSubEmitterCommandsPerFlush = 65536;
        private const VividParticleModuleFlags IntegrationModuleFlags =
            VividParticleModuleFlags.VelocityOverLifetime
            | VividParticleModuleFlags.InheritVelocity
            | VividParticleModuleFlags.LimitVelocityOverLifetime
            | VividParticleModuleFlags.RotationBySpeed
            | VividParticleModuleFlags.Noise
            | VividParticleModuleFlags.ExternalForces
            | VividParticleModuleFlags.Collision
            | VividParticleModuleFlags.Trigger;

        [Flags]
        private enum PostSimulationFlags
        {
            None = 0,
            CollisionMessages = 1 << 0,
            TriggerMessages = 1 << 1,
            SubEmitterEvents = 1 << 2,
        }

        private static readonly ProfilerMarker s_PlayerLoopKickMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick");
        private static readonly ProfilerMarker s_KickCompleteSimulationMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.CompleteSimulation");
        private static readonly ProfilerMarker s_KickCollectActiveMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.CollectActive");
        private static readonly ProfilerMarker s_KickPrepareSnapshotsMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.PrepareSnapshots");
        private static readonly ProfilerMarker s_KickPrepareSnapshotsScheduleMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.PrepareSnapshots.Schedule");
        private static readonly ProfilerMarker s_KickPrepareSnapshotsWaitMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.PrepareSnapshots.Wait");
        private static readonly ProfilerMarker s_KickScheduleSimulationJobsMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.ScheduleSimulationJobs");
        private static readonly ProfilerMarker s_KickBuildSimulationWorksMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.ScheduleSimulationJobs.BuildWorks");
        private static readonly ProfilerMarker s_KickScheduleIntegrateMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.ScheduleSimulationJobs.ScheduleIntegrate");
        private static readonly ProfilerMarker s_KickScheduleEmissionMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.ScheduleSimulationJobs.ScheduleEmission");
        private static readonly ProfilerMarker s_KickInitializeEmittedParticlesMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.Kick.InitializeEmittedParticles");
        private static readonly ProfilerMarker s_RendererUpdateMarker = new("VividRP.PlayerLoop.PreLateUpdate/VividParticleSystemManager.RendererUpdate");
        private static readonly ProfilerMarker s_BeginCameraCompleteMarker = new("VividRP.RenderPipeline.BeginCameraRendering/VividParticleSystemManager.Complete");
        private static readonly ProfilerMarker s_ManualDrainMarker = new("VividRP.Particle.Manager.ManualDrain");
        private static readonly ProfilerMarker s_BRGUploadUpdateAllMarker = new("VividRP.Particle.Manager.BRGUpload.UpdateAll");
        private static readonly ProfilerMarker s_BRGUploadUpdateOneMarker = new("VividRP.Particle.Manager.BRGUpload.UpdateOne");
        private static readonly ProfilerMarker s_SubEmitterProduceMarker =
            new("VividRP.Particle.Manager.SubEmitter.Produce");
        private static readonly ProfilerMarker s_SubEmitterConsumeSortMarker =
            new("VividRP.Particle.Manager.SubEmitter.Consume.Sort");
        private static readonly ProfilerMarker s_SubEmitterConsumeReserveMarker =
            new("VividRP.Particle.Manager.SubEmitter.Consume.Reserve");
        private static readonly ProfilerMarker s_SubEmitterConsumeInitializeMarker =
            new("VividRP.Particle.Manager.SubEmitter.Consume.Initialize");
        private static readonly ProfilerMarker s_PostSimulationInitializeCompleteMarker =
            new("VividRP.Particle.Manager.PostSimulationInitialize.Complete");

        private static readonly VividEcsManagerJobRegistry<ParticleSimulationJobContext> s_SimulationJobRegistry =
            CreateSimulationJobRegistry();
        private static readonly VividEcsWorld s_ParticleEcsWorld = new();
        private static readonly Dictionary<VividParticleSystem, ParticleSystemState> s_States = new();
        private static readonly Dictionary<int, ParticleSystemState> s_StatesBySystemId = new();
        private static readonly List<ParticleSystemState> s_StateSlots = new();
        private static readonly List<int> s_StateSlotVersions = new();
        private static readonly Stack<int> s_FreeStateSlots = new();
        private static int s_NextStateSlotVersion = 1;
        private static readonly Stack<int> s_FreeNativeSimulationConfigSlots = new();
        private static readonly VividParticleRendererManager s_RendererManager = new();
        private static readonly VividParticleLightManager s_LightManager = new();
        private static readonly VividParticleTrailManager s_TrailManager = new();
        private static readonly VividParticleTrailRenderer s_TrailRenderer = new();
        private static readonly VividParticleSortScratch s_SortScratch = new();
        private static NativeList<VividParticleNativeSimulationConfig> s_NativeSimulationConfigs;
        private static NativeList<VividParticleNativeRenderModuleConfig> s_NativeRenderModuleConfigs;
        private static NativeList<VividParticleNativeBurst> s_NativeSimulationBursts;
        private static NativeList<VividParticleSimulationPrepareInput> s_SimulationPrepareInputs;
        private static NativeList<VividParticleSimulationPrepareOutput> s_SimulationPrepareOutputs;
        private static readonly List<ParticleSystemState> s_SimulationPrepareStates = new(64);
        private static NativeList<VividParticleEmissionPlanInput> s_EmissionPlanInputs;
        private static NativeList<VividParticleEcsInitializeParticlesWork> s_EmissionInitializeTemplates;
        private static NativeList<VividParticleEmissionPlanOutput> s_EmissionPlanOutputs;
        private static NativeList<VividParticleSystemHandle> s_PendingSimulationHandles;
        private static NativeList<VividParticleSubEmitterCommand> s_SubEmitterCommands;
        private static NativeList<VividParticleSubEmitterCommand> s_SubEmitterConsumeCommands;
        private static NativeList<VividParticleSubEmitterEventWork> s_SubEmitterEventWorks;
        private static NativeList<VividParticleSubEmitterInitializeWork> s_SubEmitterInitializeWorks;
        private static NativeList<VividParticleSubEmitterCommand> s_SubEmitterInitializeCommands;
        private static NativeList<VividParticleSubEmitterInitializeWork> s_PendingSubEmitterInitializeWorks;
        private static NativeList<VividParticleSubEmitterCommand> s_PendingSubEmitterInitializeCommands;
        private static readonly List<ParticleSystemState> s_SubEmitterProducerSources = new();
        private static readonly HashSet<ParticleSystemState> s_SubEmitterProducerSourceSet = new();
        private static readonly List<ParticleSystemState> s_PendingSubEmitterProducerStates = new();
        private static readonly HashSet<ParticleSystemState> s_SubEmitterTouchedStates = new();
        private static readonly List<VividParticleSubEmitterInitializedRange>
            s_SubEmitterInitializedRanges = new();
        private static int s_LastSubEmitterCommandCount;
        private static int s_LastSubEmitterDroppedCommandCount;
        private static int s_PendingSubEmitterDroppedCommandCount;
        private static int s_LastSubEmitterProducerWorkCount;
        private static int s_LastSubEmitterProducerInlineWorkCount;
        private static int s_LastSubEmitterProducerScheduledWorkCount;
        private static int s_LastSubEmitterProducerCandidateCount;
        private static int s_SubEmitterProducerReservedCommandCount;
        private static int s_LastSubEmitterConsumeGroupCount;
        private static int s_LastSubEmitterConsumeTargetResolveCount;
        private static int s_LastSubEmitterConsumeInitializeWorkCount;
        private static int s_LastSubEmitterConsumeSortCount;
        private static int s_LastSubEmitterConsumePassCount;
        private static int s_LastSubEmitterConsumeImmediateWorkCount;
        private static int s_LastSubEmitterConsumeDeferredWorkCount;
        private static int s_SubEmitterDeferredScheduleCount;
        private static int s_SubEmitterDeferredCompleteCount;
        private static bool s_SubEmitterCommandsRequireSort;
        private static JobHandle s_PendingSubEmitterInitializeHandle;
        private static bool s_HasPendingSubEmitterInitialization;
        private static NativeList<VividParticleEcsIntegratePageWork> s_SimulationLineWorks;
        private static NativeList<VividParticleEcsIntegratePageDispatch> s_SimulationPageDispatches;
        private static NativeList<VividParticleEcsIntegratePageDispatchBuildWork>
            s_SimulationPageDispatchBuildWorks;
        private static NativeList<VividParticleEcsIntegratePageWork> s_VelocitySimulationLineWorks;
        private static NativeList<VividParticleEcsIntegratePageDispatch> s_VelocitySimulationPageDispatches;
        private static NativeList<VividParticleEcsIntegratePageDispatchBuildWork>
            s_VelocitySimulationPageDispatchBuildWorks;
        private static NativeList<VividParticleEcsCompactWork> s_SimulationCompactWorks;
        private static NativeList<VividParticleEcsInitializeParticlesWork> s_EmissionInitializeWorks;
        private static NativeList<VividParticleEcsInitializeParticlesWork> s_PendingEmissionInitializeWorks;
        private static NativeList<VividParticleEcsInitializeParticlesWork> s_EmissionInitializeLineWorks;
        private static NativeList<VividParticleEcsInitializePageDispatch> s_EmissionInitializePageDispatches;
        private static JobHandle s_PendingEmissionInitializeHandle;
        private static bool s_HasPendingEmissionInitialization;
        private static JobHandle s_PendingSimulationBatchHandle;
        private static bool s_Initialized;
        private static bool s_ShuttingDown;
        private static bool s_HasPendingSimulationBatch;
        private static bool s_PendingSimulationRequiresImmediateCompletion;
        private static bool s_RendererUpdatePreparedByKick;
        private static int s_KickTransformSnapshotVersion;
        private static int s_ActiveRendererTransformSnapshotVersion;
        private static bool s_ApplyingPendingSimulations;
        private static VividEcsQuery s_ActiveSimulationLineQuery;
        private static VividEcsArchetypeLineGroupCache s_ActiveSimulationModuleLineGroupCache;
        private static VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
            VividParticleSimulationKernelSharedKey,
            VividParticleSystemHandle> s_ActiveSimulationHandleGroupCache;
        private static VividEcsTypeIndex s_ActiveSimulationKernelSharedKeyTypeIndex = VividEcsTypeIndex.Invalid;
        private static VividEcsQuery s_ActiveRendererLineQuery;
        private static VividEcsQuery s_ActiveLightLineQuery;
        private static VividEcsQuery s_ActiveTrailLineQuery;
        private static VividEcsArchetypeLineGroupCache s_ActiveRendererSharedLineGroupCache;
        private static VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
            VividParticleRendererSharedKey,
            VividParticleSystemHandle> s_ActiveRendererHandleGroupCache;
        private static VividEcsTypeIndex s_ActiveRendererSharedKeyTypeIndex = VividEcsTypeIndex.Invalid;
        private static VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle>
            s_ActiveLightSystemHandleCache;
        private static VividEcsQueryNativeAttachmentCache<VividParticleSystemHandle>
            s_ActiveTrailSystemHandleCache;
        private static int s_NextParticleSystemId = 1;
        private static int s_LastEmissionInitializeWorkCount;
        private static int s_LastEmissionInitializeInlineWorkCount;
        private static int s_LastEmissionInitializeScheduledWorkCount;
        private static int s_LastEmissionInitializePageWorkCount;
        private static int s_LastEmissionInitializeLineWorkCount;
        private static int s_LastEmissionManagedInitializeImmediateWorkCount;
        private static int s_LastEmissionManagedInitializeDeferredWorkCount;
        private static int s_EmissionManagedDeferredScheduleCount;
        private static int s_EmissionManagedDeferredCompleteCount;
        private static int s_LastActiveSimulationQueryLineCount;
        private static int s_LastInvalidActiveSimulationQueryLineCount;
        private static int s_LastActiveSimulationModuleGroupCount;
        private static int s_LastSimulationModuleGroupCacheBuildCount;
        private static int s_LastSimulationModuleGroupCacheHitCount;
        private static int s_LastSimulationModuleGroupSourceScanCount;
        private static int s_LastBaseSimulationPageWorkCount;
        private static int s_LastVelocitySimulationPageWorkCount;
        private static int s_PendingSimulationPageWorkCount;
        private static int s_LastBaseSimulationLineWorkCount;
        private static int s_LastVelocitySimulationLineWorkCount;
        private static int s_LastSimulationPrepareInlineCount;
        private static int s_LastSimulationPrepareScheduledCount;
        private static int s_NativeSimulationConfigUpdateCount;
        private static int s_NativeSimulationBurstRebuildCount;
        private static int s_LastEmissionPlanWorkCount;
        private static int s_LastEmissionPlanManagedFallbackCount;
        private static int s_LastEmissionPlanNativeReservationCount;
        private static int s_LastEmissionPlanReservedParticleCount;
        private static int s_LastActiveRendererQueryLineCount;
        private static int s_LastInvalidActiveRendererQueryLineCount;
        private static int s_LastActiveRendererSharedGroupCount;
        private static int s_LastRendererSharedGroupCacheBuildCount;
        private static int s_LastRendererSharedGroupCacheHitCount;
        private static int s_LastRendererSharedGroupSourceScanCount;
        private static int s_LastActiveLightQueryLineCount;
        private static int s_LastInvalidActiveLightQueryLineCount;
        private static int s_LastActiveTrailQueryLineCount;
        private static int s_LastInvalidActiveTrailQueryLineCount;
        private static int s_LastPlayerLoopFrame = -1;
        private static int s_LastRendererUpdateFrame = -1;
        private static int s_LastCompleteAndUploadFrame = -1;
        private static int s_LastPipelinePreparedFrame = -1;
#if UNITY_EDITOR
        private static readonly HashSet<ulong> s_EditorSelectedEntityIds = new();
        private static bool s_EditorSelectionCacheInitialized;
#endif

        public static int registeredSystemCount => s_States.Count;

        internal static int registeredSimulationJobCount => s_SimulationJobRegistry.count;

        internal static int lastSubEmitterCommandCount => s_LastSubEmitterCommandCount;

        internal static int lastSubEmitterDroppedCommandCount => s_LastSubEmitterDroppedCommandCount;

        internal static int lastSubEmitterProducerWorkCount => s_LastSubEmitterProducerWorkCount;

        internal static int lastSubEmitterProducerInlineWorkCount =>
            s_LastSubEmitterProducerInlineWorkCount;

        internal static int lastSubEmitterProducerScheduledWorkCount =>
            s_LastSubEmitterProducerScheduledWorkCount;

        internal static int lastSubEmitterProducerCandidateCount =>
            s_LastSubEmitterProducerCandidateCount;

        internal static int lastSubEmitterConsumeGroupCount => s_LastSubEmitterConsumeGroupCount;

        internal static int lastSubEmitterConsumeTargetResolveCount =>
            s_LastSubEmitterConsumeTargetResolveCount;

        internal static int lastSubEmitterConsumeInitializeWorkCount =>
            s_LastSubEmitterConsumeInitializeWorkCount;

        internal static int lastSubEmitterConsumeSortCount => s_LastSubEmitterConsumeSortCount;

        internal static int lastSubEmitterConsumePassCount => s_LastSubEmitterConsumePassCount;

        internal static int lastSubEmitterConsumeImmediateWorkCount =>
            s_LastSubEmitterConsumeImmediateWorkCount;

        internal static int lastSubEmitterConsumeDeferredWorkCount =>
            s_LastSubEmitterConsumeDeferredWorkCount;

        internal static int subEmitterDeferredScheduleCount => s_SubEmitterDeferredScheduleCount;

        internal static int subEmitterDeferredCompleteCount => s_SubEmitterDeferredCompleteCount;

        internal static bool hasPendingSubEmitterInitializationForTests =>
            s_HasPendingSubEmitterInitialization;

        internal static int lastEmissionManagedInitializeImmediateWorkCount =>
            s_LastEmissionManagedInitializeImmediateWorkCount;

        internal static int lastEmissionManagedInitializeDeferredWorkCount =>
            s_LastEmissionManagedInitializeDeferredWorkCount;

        internal static int emissionManagedDeferredScheduleCount =>
            s_EmissionManagedDeferredScheduleCount;

        internal static int emissionManagedDeferredCompleteCount =>
            s_EmissionManagedDeferredCompleteCount;

        internal static bool hasPendingEmissionInitializationForTests =>
            s_HasPendingEmissionInitialization;

        internal static bool hasPendingParticleDataInitializationForTests =>
            s_HasPendingSubEmitterInitialization || s_HasPendingEmissionInitialization;

        internal static int subEmitterBindingRebuildCount
        {
            get
            {
                int count = 0;
                foreach (ParticleSystemState state in s_States.Values)
                    count += state?.subEmitterBindingRebuildCount ?? 0;
                return count;
            }
        }

        internal static int subEmitterBindingCacheHitCount
        {
            get
            {
                int count = 0;
                foreach (ParticleSystemState state in s_States.Values)
                    count += state?.subEmitterBindingCacheHitCount ?? 0;
                return count;
            }
        }

        internal static int registeredRenderJobCount => VividParticleRenderJobPipeline.registeredJobCount;

        internal static int registeredRenderPageJobDescriptorCount =>
            VividParticleRenderJobPipeline.pageJobDescriptorCount;

        internal static uint registeredRenderPageJobDescriptorFlagsForTests =>
            VividParticleRenderJobPipeline.pageJobDescriptorFlags;

        internal static int registeredRenderPageJobDescriptorColumnMaskForTests =>
            VividParticleRenderJobPipeline.pageJobDescriptorColumnMask;

        internal static int activeRendererSystemCountForTests => CountActiveRendererStatesFromEcs();

        internal static int particleSystemHandleSlotCountForTests => s_StateSlots.Count;

        internal static int freeParticleSystemHandleSlotCountForTests => s_FreeStateSlots.Count;

        internal static int rendererSystemHandleCacheRebuildCountForTests =>
            s_ActiveRendererHandleGroupCache?.cacheRebuildCount ?? 0;

        internal static int rendererSystemHandleCacheHitCountForTests =>
            s_ActiveRendererHandleGroupCache?.cacheHitCount ?? 0;

        internal static int lastActiveRendererSharedGroupCount =>
            s_LastActiveRendererSharedGroupCount;

        internal static int lastRendererSharedGroupCacheBuildCount =>
            s_LastRendererSharedGroupCacheBuildCount;

        internal static int lastRendererSharedGroupCacheHitCount =>
            s_LastRendererSharedGroupCacheHitCount;

        internal static int lastRendererSharedGroupSourceScanCount =>
            s_LastRendererSharedGroupSourceScanCount;

        internal static int lightSystemHandleCacheRebuildCountForTests =>
            s_ActiveLightSystemHandleCache?.cacheRebuildCount ?? 0;

        internal static int lightSystemHandleCacheHitCountForTests =>
            s_ActiveLightSystemHandleCache?.cacheHitCount ?? 0;

        internal static int trailSystemHandleCacheRebuildCountForTests =>
            s_ActiveTrailSystemHandleCache?.cacheRebuildCount ?? 0;

        internal static int trailSystemHandleCacheHitCountForTests =>
            s_ActiveTrailSystemHandleCache?.cacheHitCount ?? 0;

        internal static int particleLightSourceCountForTests => s_LightManager.sourceCount;

        internal static int particleLightCountForTests => s_LightManager.lightCount;

        internal static int particleLightEstimatedCount => s_LightManager.estimatedLightCount;

        internal static int lastActiveLightQueryLineCount => s_LastActiveLightQueryLineCount;

        internal static int lastInvalidActiveLightQueryLineCount => s_LastInvalidActiveLightQueryLineCount;

        internal static int particleTrailSourceCountForTests => s_TrailManager.sourceCount;

        internal static int particleTrailPageWorkCountForTests => s_TrailManager.pageWorkCount;

        internal static int particleTrailCountForTests => s_TrailManager.allocatedTrailCount;

        internal static int particleTrailTileCapacityForTests => s_TrailManager.tileCapacity;

        internal static int lastRenderedTrailMeshCountForTests => s_TrailRenderer.lastRenderedMeshCount;

        internal static int lastRenderedTrailVertexCountForTests => s_TrailRenderer.lastRenderedVertexCount;

        internal static int lastActiveTrailQueryLineCount => s_LastActiveTrailQueryLineCount;

        internal static int lastInvalidActiveTrailQueryLineCount => s_LastInvalidActiveTrailQueryLineCount;

        internal static int lastActiveRendererQueryLineCount => s_LastActiveRendererQueryLineCount;

        internal static int lastInvalidActiveRendererQueryLineCount => s_LastInvalidActiveRendererQueryLineCount;

        internal static int lastRendererUploadPageRangeWorkCount =>
            s_RendererManager.lastUploadPageRangeWorkCount;

        internal static uint lastRendererSharedDataFloat4Mask =>
            s_RendererManager.lastSharedDataFloat4Mask;

        internal static int lastRendererSharedDataWorkGroupCount =>
            s_RendererManager.lastSharedDataWorkGroupCount;

        internal static int lastRendererHandleRecordLookupCount =>
            s_RendererManager.lastHandleRecordLookupCount;

        internal static int lastRendererManagedRecordFallbackCount =>
            s_RendererManager.lastManagedRecordFallbackCount;

        internal static int lastRendererRecordSlotFallbackScanCount =>
            s_RendererManager.lastRecordSlotFallbackScanCount;

        internal static int lastRendererHandleBindingWriteCount =>
            s_RendererManager.lastHandleBindingWriteCount;

        internal static int lastRendererBatchSeedAttachmentLookupCount =>
            s_RendererManager.lastBatchSeedAttachmentLookupCount;

        internal static int lastRendererManagedBatchSeedFallbackCount =>
            s_RendererManager.lastManagedBatchSeedFallbackCount;

        internal static int lastRendererCombinedUpdateBoundsLineCount =>
            s_RendererManager.lastCombinedUpdateBoundsLineCount;

        internal static int lastRendererFallbackBoundsRecordScanCount =>
            s_RendererManager.lastFallbackBoundsRecordScanCount;

        internal static int lastRendererCullingCollectScheduledRecordCount =>
            s_RendererManager.lastCullingCollectScheduledRecordCount;

        internal static int lastRendererCullingCollectValidRecordCount =>
            s_RendererManager.lastCullingCollectValidRecordCount;

        internal static int activeSimulationSystemCountForTests => CountActiveSimulationStatesFromEcs();

        internal static int lastActiveSimulationQueryLineCount => s_LastActiveSimulationQueryLineCount;

        internal static int lastInvalidActiveSimulationQueryLineCount =>
            s_LastInvalidActiveSimulationQueryLineCount;

        internal static int pendingSimulationSystemCount =>
            s_PendingSimulationHandles.IsCreated ? s_PendingSimulationHandles.Length : 0;

        internal static int pendingSimulationSystemCountForTests => pendingSimulationSystemCount;

        internal static int nativeSimulationConfigCount =>
            s_NativeSimulationConfigs.IsCreated
                ? s_NativeSimulationConfigs.Length - s_FreeNativeSimulationConfigSlots.Count
                : 0;

        internal static int nativeRenderModuleConfigCount =>
            s_NativeRenderModuleConfigs.IsCreated
                ? s_NativeRenderModuleConfigs.Length - s_FreeNativeSimulationConfigSlots.Count
                : 0;

        internal static int nativeSimulationBurstCount =>
            s_NativeSimulationBursts.IsCreated ? s_NativeSimulationBursts.Length : 0;

        internal static int lastSimulationPrepareInlineCount => s_LastSimulationPrepareInlineCount;

        internal static int lastSimulationPrepareScheduledCount => s_LastSimulationPrepareScheduledCount;

        internal static int nativeSimulationConfigUpdateCount => s_NativeSimulationConfigUpdateCount;

        internal static int nativeSimulationBurstRebuildCount => s_NativeSimulationBurstRebuildCount;

        internal static int lastEmissionPlanWorkCount => s_LastEmissionPlanWorkCount;

        internal static int lastEmissionPlanManagedFallbackCount => s_LastEmissionPlanManagedFallbackCount;

        internal static int lastEmissionPlanNativeReservationCount => s_LastEmissionPlanNativeReservationCount;

        internal static int lastEmissionPlanReservedParticleCount => s_LastEmissionPlanReservedParticleCount;

        internal static int lastEmissionInitializePageWorkCount => s_LastEmissionInitializePageWorkCount;

        internal static int lastEmissionInitializeLineWorkCount => s_LastEmissionInitializeLineWorkCount;

        internal static int pendingRendererRemoveCount => s_RendererManager.pendingRemoveCount;

        internal static int pendingRendererRemoveCountForTests => pendingRendererRemoveCount;

        internal static int lastRendererRemoveQueueEntryCount =>
            s_RendererManager.lastRemoveQueueEntryCount;

        internal static int lastRendererProcessedRemoveCount =>
            s_RendererManager.lastProcessedRemoveCount;

        internal static int lastRendererCanceledRemoveEntryCount =>
            s_RendererManager.lastCanceledRemoveEntryCount;

        internal static int lastRendererStaleRemoveEntryCount =>
            s_RendererManager.lastStaleRemoveEntryCount;

        internal static int pendingSimulationPageWorkCountForTests => s_PendingSimulationPageWorkCount;

        internal static int lastActiveSimulationModuleGroupCount => s_LastActiveSimulationModuleGroupCount;

        internal static int lastSimulationModuleGroupCacheBuildCount =>
            s_LastSimulationModuleGroupCacheBuildCount;

        internal static int lastSimulationModuleGroupCacheHitCount =>
            s_LastSimulationModuleGroupCacheHitCount;

        internal static int lastSimulationModuleGroupSourceScanCount =>
            s_LastSimulationModuleGroupSourceScanCount;

        internal static int lastBaseSimulationPageWorkCount => s_LastBaseSimulationPageWorkCount;

        internal static int lastVelocitySimulationPageWorkCount => s_LastVelocitySimulationPageWorkCount;

        internal static int lastBaseSimulationLineWorkCount => s_LastBaseSimulationLineWorkCount;

        internal static int lastVelocitySimulationLineWorkCount => s_LastVelocitySimulationLineWorkCount;

        internal static uint lastRenderKernelFlags => s_RendererManager.lastRenderKernelFlags;

        internal static int lastAnimatedTransformPageWorkCount =>
            s_RendererManager.lastAnimatedTransformPageWorkCount;

        internal static int lastAnimatedColorPageWorkCount =>
            s_RendererManager.lastAnimatedColorPageWorkCount;

        internal static int lastAnimatedVelocityPageWorkCount =>
            s_RendererManager.lastAnimatedVelocityPageWorkCount;

        internal static int ResolveRenderJobModuleFlagsForTests(
            bool requestPageUpload,
            bool requestSharedData,
            bool hasPageWorks,
            bool hasSharedDataWorks)
        {
            uint enabledModuleFlags = 0u;
            if (requestPageUpload)
                enabledModuleFlags |= (uint)ParticleRenderJobFlags.AllPageUpload;

            if (requestSharedData)
                enabledModuleFlags |= (uint)ParticleRenderJobFlags.SharedData;

            return (int)VividParticleRenderJobPipeline.FilterEnabledFlags(
                hasPageWorks,
                hasPageWorks,
                hasPageWorks,
                hasPageWorks,
                hasPageWorks,
                hasPageWorks,
                hasSharedDataWorks,
                enabledModuleFlags);
        }

        internal static int ResolveRenderJobModuleFlagsForPageAvailabilityForTests(
            bool hasTransformPageWorks,
            bool hasColorPageWorks,
            bool hasVelocityStretchPageWorks,
            bool hasUVPageWorks,
            bool hasCustomDataPageWorks,
            bool hasMeshIndexPageWorks,
            bool hasSharedDataWorks,
            uint requestedModuleFlags)
        {
            return (int)VividParticleRenderJobPipeline.FilterEnabledFlags(
                hasTransformPageWorks,
                hasColorPageWorks,
                hasVelocityStretchPageWorks,
                hasUVPageWorks,
                hasCustomDataPageWorks,
                hasMeshIndexPageWorks,
                hasSharedDataWorks,
                requestedModuleFlags);
        }

        internal static int ResolveRenderJobModuleFlagsForUploadColumnMaskForTests(int columnMask)
        {
            return (int)GetRenderJobFlagsForUploadColumnMask(columnMask);
        }

        internal static int CountRenderPageJobModulesForTests(uint renderJobModuleFlags)
        {
            return CountRenderPageJobModules(renderJobModuleFlags);
        }

        internal static bool isInitializedForTests => s_Initialized;

        internal static void ShutdownForTests()
        {
            if (VividParticleSubsystem.IsInitialized)
                VividParticleSubsystem.Deinitialize();
            else
                Shutdown();
        }

        public static bool Contains(VividParticleSystem system)
        {
            return system != null && s_States.ContainsKey(system);
        }

        public static void Register(VividParticleSystem system)
        {
            if (system == null)
                return;

            VividParticleSubsystem.EnsureInitialized();
            if (system.main.simulationBackend == VividParticleSimulationBackend.GpuCompute)
            {
                if (s_States.ContainsKey(system))
                    UnregisterCpuState(system);
                VividGpuParticleManager.Register(system);
                return;
            }

            if (VividGpuParticleManager.Contains(system))
                VividGpuParticleManager.Unregister(system);

            if (!s_States.ContainsKey(system))
            {
                s_RendererManager.CompletePendingUpload();
                CompletePendingSimulations();
                VividParticleSystemId systemId = AllocateParticleSystemId();
                VividParticleSystemHandle systemHandle = AllocateParticleSystemHandle();
                int nativeSimulationConfigSlot = AllocateNativeSimulationConfigSlot();
                ParticleSystemState state = new(
                    system,
                    systemId,
                    systemHandle,
                    nativeSimulationConfigSlot);
                s_States.Add(system, state);
                s_StatesBySystemId.Add(systemId.Value, state);
                s_StateSlots[systemHandle.Slot] = state;
                SyncNativeSimulationConfig(state);
                state.RefreshNativeBurstHash();
                RebuildNativeSimulationBursts();
                RefreshActiveSimulationState(state);
                RefreshActiveRendererState(state);
            }
        }

        public static void Unregister(VividParticleSystem system)
        {
            if (system == null)
                return;

            if (VividGpuParticleManager.Contains(system))
                VividGpuParticleManager.Unregister(system);

            UnregisterCpuState(system);
        }

        private static void UnregisterCpuState(VividParticleSystem system)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return;

            CompletePendingParticleDataInitialization();
            s_TrailManager.Complete();
            state.SetSimulationActive(false);
            state.SetRendererActive(false);
            RemovePendingSimulationState(state);
            s_StatesBySystemId.Remove(state.systemId.Value);
            ReleaseParticleSystemHandle(state.systemHandle, state);
            state.Dispose();
            s_States.Remove(system);
            ReleaseNativeSimulationConfigSlot(state.nativeSimulationConfigSlot);
            RebuildNativeSimulationBursts();
            if (s_States.Count == 0)
            {
                s_LightManager.Clear();
                s_TrailManager.Clear();
                s_TrailRenderer.Clear();
            }
        }

        public static void UpdateSystem(VividParticleSystem system)
        {
            if (system == null)
                return;

            if (Application.isPlaying)
            {
                UpdateSystem(system, Time.deltaTime);
                return;
            }

            UpdateRendering(system);
        }

        internal static void UpdateSystem(VividParticleSystem system, float deltaTime)
        {
            if (system == null)
                return;

            ParticleSystemState state = GetOrCreateState(system);
            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                CompletePendingSimulations();
                VividParticleForceFieldRegistry.Prepare();
                PrepareSceneParticleRegistriesIfNeeded(system);
                state.ScheduleAutomatic(deltaTime, requireActive: false);
                state.CompletePending();
            }

            UploadRenderingState(state, forceUpload: true);
            RequestEditorRenderUpdateIfNeeded(system);
        }

        public static void UpdateRendering(VividParticleSystem system)
        {
            if (system == null)
                return;

            if (system.main.simulationBackend == VividParticleSimulationBackend.GpuCompute
                || VividGpuParticleManager.Contains(system))
            {
                VividGpuParticleManager.MarkRendererDirty(system);
                return;
            }

            ParticleSystemState state = GetOrCreateState(system);
            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }

            UploadRenderingState(state, forceUpload: true);
        }

        public static void MarkRendererDirty(VividParticleSystem system)
        {
            if (system == null)
                return;

            if (VividGpuParticleManager.Contains(system))
            {
                VividGpuParticleManager.MarkRendererDirty(system);
                return;
            }

            if (s_States.TryGetValue(system, out ParticleSystemState state))
            {
                state.MarkResourcesDirty();
                RefreshActiveRendererState(state);
            }
        }

        internal static void MarkRendererModuleDirty(VividParticleSystem system)
        {
            if (system == null)
                return;

            if (VividGpuParticleManager.Contains(system))
            {
                VividGpuParticleManager.MarkRendererDirty(system);
                return;
            }

            if (s_States.TryGetValue(system, out ParticleSystemState state))
            {
                state.MarkRendererModuleDirty();
                RefreshActiveRendererState(state);
            }
        }

        internal static void MarkParticleDataDirty(VividParticleSystem system, int columnMask)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return;

            state.MarkParticleDataDirty(columnMask);
            s_LastRendererUpdateFrame = -1;
            s_LastCompleteAndUploadFrame = -1;
            s_LastPipelinePreparedFrame = -1;
        }

        internal static void NotifySimulationStateChanged(VividParticleSystem system)
        {
            if (system != null && s_States.TryGetValue(system, out ParticleSystemState state))
                RefreshActiveSimulationState(state);
        }

        internal static void NotifySettingsChanged(VividParticleSystem system)
        {
            if (system == null)
                return;

            bool wantsGpu = system.main.simulationBackend == VividParticleSimulationBackend.GpuCompute;
            if (wantsGpu)
            {
                if (s_States.ContainsKey(system))
                {
                    UnregisterCpuState(system);
                    if (system.isActiveAndEnabled)
                        VividGpuParticleManager.Register(system);
                }
                else if (VividGpuParticleManager.Contains(system))
                {
                    VividGpuParticleManager.NotifySettingsChanged(system);
                }
                else if (system.isActiveAndEnabled)
                {
                    VividGpuParticleManager.Register(system);
                }
                return;
            }

            if (VividGpuParticleManager.Contains(system))
            {
                VividGpuParticleManager.Unregister(system);
                if (system.isActiveAndEnabled)
                    Register(system);
                return;
            }

            if (!s_States.TryGetValue(system, out ParticleSystemState state))
                return;

            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                s_TrailManager.Complete();
                state.CompletePending();
            }

            state.NotifySettingsChanged();
            SyncNativeSimulationConfig(state);
            if (state.RefreshNativeBurstHash())
                RebuildNativeSimulationBursts();
            RefreshActiveRendererState(state);
        }

        internal static void Drain(VividParticleSystem system)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return;

            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                s_TrailManager.Complete();
                state.CompletePending();
            }
        }

        internal static int GetParticleCount(VividParticleSystem system)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return 0;

            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }

            return state.activeCount;
        }

        internal static float GetTime(VividParticleSystem system)
        {
            if (system == null)
                return 0.0f;

            if (VividGpuParticleManager.Contains(system))
                return VividGpuParticleManager.GetTime(system);

            if (!s_States.TryGetValue(system, out ParticleSystemState state))
                return 0.0f;

            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }

            return state.time;
        }

        internal static int GetCollisionEvents(
            VividParticleSystem system,
            List<VividParticleCollisionEvent> collisionEvents)
        {
            collisionEvents.Clear();
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return 0;
            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }
            return state.CopyCollisionEvents(collisionEvents);
        }

        internal static int GetTriggerEvents(
            VividParticleSystem system,
            VividParticleTriggerEventType eventType,
            List<VividParticleTriggerEvent> triggerEvents)
        {
            triggerEvents.Clear();
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return 0;
            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }
            return state.CopyTriggerEvents(eventType, triggerEvents);
        }

        internal static int GetParticleStoragePageSize(VividParticleSystem system)
        {
            return VividEcsConstants.PageEntryCount;
        }

        internal static int GetParticleStorageCapacity(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.storageCapacity
                : 0;
        }

        internal static int GetParticleStoragePageCount(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.storagePageCount
                : 0;
        }

        internal static bool UsesEcsStorage(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state) && state.usesEcsStorage;
        }

        internal static Matrix4x4 GetParticleObjectToWorldMatrix(VividParticleSystem system, int particleIndex)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return Matrix4x4.identity;

            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }

            return state.GetParticleObjectToWorldMatrix(particleIndex);
        }

        internal static Color GetParticleRenderColor(VividParticleSystem system, int particleIndex)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return Color.clear;

            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }

            return state.GetParticleRenderColor(particleIndex);
        }

        internal static float GetParticleStartLifetimeForTests(
            VividParticleSystem system,
            int particleIndex)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return 0.0f;

            Drain(system);
            return state.GetParticleStartLifetime(particleIndex);
        }

        internal static Bounds GetWorldBounds(VividParticleSystem system)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return new Bounds(system != null ? system.transform.position : Vector3.zero, Vector3.zero);

            using (s_ManualDrainMarker.Auto())
            {
                state.CompletePending();
            }

            return state.GetWorldBounds();
        }

        internal static void Emit(VividParticleSystem system, int count)
        {
            if (system == null || count <= 0)
                return;

            if (system.main.simulationBackend == VividParticleSimulationBackend.GpuCompute)
            {
                VividGpuParticleManager.Emit(system, count);
                return;
            }

            ParticleSystemState state = GetOrCreateState(system);
            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                state.CompletePending();
                VividParticleSystemFrameSnapshot snapshot = state.CaptureFrameSnapshot(0.0f);
                state.RefreshEmitterVelocityForExplicitEmit(snapshot);
                state.Emit(count, snapshot);
                state.FlushPendingSubEmitterEvents();
                FlushSubEmitterCommands();
            }

            RefreshActiveRendererState(state);
            UploadRenderingState(state, forceUpload: true);
        }

        internal static void TriggerSubEmitter(
            VividParticleSystem system,
            int subEmitterIndex,
            int count)
        {
            if (system == null || count <= 0)
                return;

            VividParticleSubEmittersModule module = system.subEmitters;
            if ((uint)subEmitterIndex >= (uint)module.subEmittersCount)
                throw new ArgumentOutOfRangeException(nameof(subEmitterIndex));

            VividParticleSubEmitter entry = module.GetEntryUnchecked(subEmitterIndex);
            if (!module.enabled || entry.type != VividParticleSubEmitterType.Manual)
                return;

            ParticleSystemState sourceState = GetOrCreateState(system);
            sourceState.CompletePending();
            for (int index = 0; index < count; index++)
            {
                var particle = new VividParticleSubEmitterParticleData
                {
                    Position = ToFloat3(system.transform.position),
                    Velocity = float3.zero,
                    Rotation = math.radians(ToFloat3(system.transform.eulerAngles)),
                    Color = new float4(1.0f),
                    StartLifetime = system.main.startLifetime,
                    RemainingLifetime = system.main.startLifetime,
                    Size = 1.0f,
                    RandomSeed = unchecked((uint)(system.GetEntityId().GetHashCode() * 397) + (uint)(index + 1)),
                };
                QueueSubEmitterEntry(sourceState, entry, subEmitterIndex, particle, 0);
            }

            FlushSubEmitterCommands();
        }

        internal static void Simulate(
            VividParticleSystem system,
            float t,
            bool restart,
            bool fixedTimeStep)
        {
            if (system == null)
                return;

            if (system.main.simulationBackend == VividParticleSimulationBackend.GpuCompute)
            {
                if (restart)
                    VividGpuParticleManager.Clear(system);
                VividGpuParticleManager.SimulateImmediate(system, Mathf.Max(0.0f, t), allowAutoEmission: true);
                return;
            }

            ParticleSystemState state = GetOrCreateState(system);
            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                CompletePendingSimulations();
                VividParticleForceFieldRegistry.Prepare();
                PrepareSceneParticleRegistriesIfNeeded(system);

                if (restart)
                    state.ResetSimulation(state.CaptureFrameSnapshot(0.0f), clearParticles: true);

                if (t > 0.0f)
                {
                    float remaining = t;
                    if (fixedTimeStep)
                    {
                        float fixedStep = VividParticleSystem.FixedSimulationStep;
                        int fixedStepCount = Mathf.Max(
                            0,
                            Mathf.FloorToInt(t / fixedStep + 0.0001f));
                        for (int stepIndex = 0; stepIndex < fixedStepCount; stepIndex++)
                        {
                            state.SimulateDeltaImmediate(
                                state.CaptureFrameSnapshot(fixedStep),
                                allowEmission: true);
                        }

                        remaining = Mathf.Max(0.0f, t - fixedStepCount * fixedStep);
                        if (remaining > MinimumSimulationStep)
                            state.SimulateDeltaImmediate(state.CaptureFrameSnapshot(remaining), allowEmission: true);
                    }
                    else
                    {
                        state.SimulateDeltaImmediate(state.CaptureFrameSnapshot(remaining), allowEmission: true);
                    }
                }
            }

            RefreshActiveRendererState(state);
            UploadRenderingState(state, forceUpload: true);
        }

        internal static void SimulateDeltaImmediate(
            VividParticleSystem system,
            float deltaTime,
            bool allowEmission)
        {
            if (system == null || deltaTime <= 0.0f)
                return;

            ParticleSystemState state = GetOrCreateState(system);
            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                CompletePendingSimulations();
                VividParticleForceFieldRegistry.Prepare();
                PrepareSceneParticleRegistriesIfNeeded(system);
                state.SimulateDeltaImmediate(state.CaptureFrameSnapshot(deltaTime), allowEmission);
            }

            RefreshActiveRendererState(state);
            UploadRenderingState(state, forceUpload: true);
        }

        internal static void ResetSimulation(VividParticleSystem system, bool clearParticles)
        {
            if (system == null)
                return;

            if (VividGpuParticleManager.Contains(system))
            {
                if (clearParticles)
                    VividGpuParticleManager.Clear(system);
                return;
            }

            if (!s_States.TryGetValue(system, out ParticleSystemState state))
                return;

            using (s_ManualDrainMarker.Auto())
            {
                s_RendererManager.CompletePendingUpload();
                state.CompletePending();
                state.ResetSimulation(state.CaptureFrameSnapshot(0.0f), clearParticles);
                RefreshActiveSimulationState(state);
                RefreshActiveRendererState(state);
            }
        }

        internal static void ResetEditorUpdateTime(VividParticleSystem system)
        {
            if (system != null && s_States.TryGetValue(system, out ParticleSystemState state))
                state.ResetEditorUpdateTime();
        }

        internal static void RunPlayerLoopForTests(float deltaTime)
        {
            PlayerLoopKick(deltaTime);
        }

        internal static void RunRendererUpdateForTests()
        {
            if (s_RendererUpdatePreparedByKick)
            {
                s_RendererUpdatePreparedByKick = false;
                return;
            }

            ScheduleRendererUpdate(forceUpload: false, oncePerFrame: false);
        }

        internal static void CompletePendingRendererUploadForTests()
        {
            CompletePendingUploadForRendering(oncePerFrame: false);
        }

        internal static void CompleteAndUploadForTests()
        {
            CompleteAndUploadAll(forceUpload: true, oncePerFrame: false);
        }

        internal static bool RemoveRendererBatchSeedAndForceGroupRebuildForTests(
            VividParticleSystem system)
        {
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return false;

            bool removed = state.RemoveRendererBatchSeed();
            s_RendererManager.ForceEcsGroupRebuildForTests();
            return removed;
        }

        internal static void ForceRendererGroupRebuildForTests()
        {
            s_RendererManager.ForceEcsGroupRebuildForTests();
        }

        internal static bool ClearRendererHandleBindingForTests(VividParticleSystem system)
        {
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && state.SetRendererHandle(VividParticleRendererHandle.Invalid);
        }

        internal static VividParticleSystemHandle GetParticleSystemHandleForTests(
            VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.systemHandle
                : VividParticleSystemHandle.Invalid;
        }

        internal static bool IsParticleSystemHandleValidForTests(VividParticleSystemHandle handle)
        {
            return TryResolveParticleState(handle, out _);
        }

        internal static void ClearForTests()
        {
            CompletePendingParticleDataInitialization();
            s_TrailManager.Clear();
            s_TrailRenderer.Clear();
            s_LightManager.Clear();
            DisposeActiveSystemHandleCaches();
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
                pair.Value.Dispose();

            s_States.Clear();
            s_StatesBySystemId.Clear();
            s_StateSlots.Clear();
            s_StateSlotVersions.Clear();
            s_FreeStateSlots.Clear();
            s_FreeNativeSimulationConfigSlots.Clear();
            if (s_NativeSimulationConfigs.IsCreated)
                s_NativeSimulationConfigs.Dispose();
            if (s_NativeRenderModuleConfigs.IsCreated)
                s_NativeRenderModuleConfigs.Dispose();
            if (s_NativeSimulationBursts.IsCreated)
                s_NativeSimulationBursts.Dispose();
            if (s_SimulationPrepareInputs.IsCreated)
                s_SimulationPrepareInputs.Dispose();
            if (s_SimulationPrepareOutputs.IsCreated)
                s_SimulationPrepareOutputs.Dispose();
            if (s_EmissionPlanInputs.IsCreated)
                s_EmissionPlanInputs.Dispose();
            if (s_EmissionInitializeTemplates.IsCreated)
                s_EmissionInitializeTemplates.Dispose();
            if (s_EmissionPlanOutputs.IsCreated)
                s_EmissionPlanOutputs.Dispose();
            s_NativeSimulationConfigs = default;
            s_NativeRenderModuleConfigs = default;
            s_NativeSimulationBursts = default;
            s_SimulationPrepareInputs = default;
            s_SimulationPrepareOutputs = default;
            s_SimulationPrepareStates.Clear();
            s_EmissionPlanInputs = default;
            s_EmissionInitializeTemplates = default;
            s_EmissionPlanOutputs = default;
            if (s_PendingSimulationHandles.IsCreated)
                s_PendingSimulationHandles.Dispose();
            if (s_SimulationLineWorks.IsCreated)
                s_SimulationLineWorks.Dispose();
            if (s_SimulationPageDispatches.IsCreated)
                s_SimulationPageDispatches.Dispose();
            if (s_SimulationPageDispatchBuildWorks.IsCreated)
                s_SimulationPageDispatchBuildWorks.Dispose();
            if (s_VelocitySimulationLineWorks.IsCreated)
                s_VelocitySimulationLineWorks.Dispose();
            if (s_VelocitySimulationPageDispatches.IsCreated)
                s_VelocitySimulationPageDispatches.Dispose();
            if (s_VelocitySimulationPageDispatchBuildWorks.IsCreated)
                s_VelocitySimulationPageDispatchBuildWorks.Dispose();
            s_PendingSimulationHandles = default;
            if (s_SimulationCompactWorks.IsCreated)
                s_SimulationCompactWorks.Dispose();
            if (s_EmissionInitializeWorks.IsCreated)
                s_EmissionInitializeWorks.Dispose();
            if (s_PendingEmissionInitializeWorks.IsCreated)
                s_PendingEmissionInitializeWorks.Dispose();
            if (s_EmissionInitializeLineWorks.IsCreated)
                s_EmissionInitializeLineWorks.Dispose();
            if (s_EmissionInitializePageDispatches.IsCreated)
                s_EmissionInitializePageDispatches.Dispose();
            if (s_SubEmitterCommands.IsCreated)
                s_SubEmitterCommands.Dispose();
            if (s_SubEmitterConsumeCommands.IsCreated)
                s_SubEmitterConsumeCommands.Dispose();
            if (s_SubEmitterEventWorks.IsCreated)
                s_SubEmitterEventWorks.Dispose();
            if (s_SubEmitterInitializeWorks.IsCreated)
                s_SubEmitterInitializeWorks.Dispose();
            if (s_SubEmitterInitializeCommands.IsCreated)
                s_SubEmitterInitializeCommands.Dispose();
            if (s_PendingSubEmitterInitializeWorks.IsCreated)
                s_PendingSubEmitterInitializeWorks.Dispose();
            if (s_PendingSubEmitterInitializeCommands.IsCreated)
                s_PendingSubEmitterInitializeCommands.Dispose();
            s_SimulationLineWorks = default;
            s_SimulationPageDispatches = default;
            s_SimulationPageDispatchBuildWorks = default;
            s_VelocitySimulationLineWorks = default;
            s_VelocitySimulationPageDispatches = default;
            s_VelocitySimulationPageDispatchBuildWorks = default;
            s_SimulationCompactWorks = default;
            s_EmissionInitializeWorks = default;
            s_PendingEmissionInitializeWorks = default;
            s_EmissionInitializeLineWorks = default;
            s_EmissionInitializePageDispatches = default;
            s_SubEmitterCommands = default;
            s_SubEmitterConsumeCommands = default;
            s_SubEmitterEventWorks = default;
            s_SubEmitterInitializeWorks = default;
            s_SubEmitterInitializeCommands = default;
            s_PendingSubEmitterInitializeWorks = default;
            s_PendingSubEmitterInitializeCommands = default;
            s_PendingSubEmitterInitializeHandle = default;
            s_HasPendingSubEmitterInitialization = false;
            s_PendingEmissionInitializeHandle = default;
            s_HasPendingEmissionInitialization = false;
            s_SubEmitterProducerSources.Clear();
            s_SubEmitterProducerSourceSet.Clear();
            s_PendingSubEmitterProducerStates.Clear();
            s_SubEmitterTouchedStates.Clear();
            s_SubEmitterInitializedRanges.Clear();
            s_LastSubEmitterCommandCount = 0;
            s_LastSubEmitterDroppedCommandCount = 0;
            s_PendingSubEmitterDroppedCommandCount = 0;
            s_LastSubEmitterProducerWorkCount = 0;
            s_LastSubEmitterProducerInlineWorkCount = 0;
            s_LastSubEmitterProducerScheduledWorkCount = 0;
            s_LastSubEmitterProducerCandidateCount = 0;
            s_SubEmitterProducerReservedCommandCount = 0;
            s_LastSubEmitterConsumeGroupCount = 0;
            s_LastSubEmitterConsumeTargetResolveCount = 0;
            s_LastSubEmitterConsumeInitializeWorkCount = 0;
            s_LastSubEmitterConsumeSortCount = 0;
            s_LastSubEmitterConsumePassCount = 0;
            s_LastSubEmitterConsumeImmediateWorkCount = 0;
            s_LastSubEmitterConsumeDeferredWorkCount = 0;
            s_SubEmitterDeferredScheduleCount = 0;
            s_SubEmitterDeferredCompleteCount = 0;
            s_SubEmitterCommandsRequireSort = false;
            s_PendingSimulationBatchHandle = default;
            s_HasPendingSimulationBatch = false;
            s_PendingSimulationPageWorkCount = 0;
            s_PendingSimulationRequiresImmediateCompletion = false;
            s_RendererUpdatePreparedByKick = false;
            s_KickTransformSnapshotVersion = 0;
            s_ActiveRendererTransformSnapshotVersion = 0;
            s_ApplyingPendingSimulations = false;
            s_LastEmissionInitializeWorkCount = 0;
            s_LastEmissionInitializeInlineWorkCount = 0;
            s_LastEmissionInitializeScheduledWorkCount = 0;
            s_LastEmissionInitializePageWorkCount = 0;
            s_LastEmissionInitializeLineWorkCount = 0;
            s_LastEmissionManagedInitializeImmediateWorkCount = 0;
            s_LastEmissionManagedInitializeDeferredWorkCount = 0;
            s_EmissionManagedDeferredScheduleCount = 0;
            s_EmissionManagedDeferredCompleteCount = 0;
            s_LastActiveSimulationQueryLineCount = 0;
            s_LastInvalidActiveSimulationQueryLineCount = 0;
            s_LastActiveSimulationModuleGroupCount = 0;
            s_LastSimulationModuleGroupCacheBuildCount = 0;
            s_LastSimulationModuleGroupCacheHitCount = 0;
            s_LastSimulationModuleGroupSourceScanCount = 0;
            s_LastBaseSimulationPageWorkCount = 0;
            s_LastVelocitySimulationPageWorkCount = 0;
            s_LastBaseSimulationLineWorkCount = 0;
            s_LastVelocitySimulationLineWorkCount = 0;
            s_LastSimulationPrepareInlineCount = 0;
            s_LastSimulationPrepareScheduledCount = 0;
            s_NativeSimulationConfigUpdateCount = 0;
            s_NativeSimulationBurstRebuildCount = 0;
            s_LastEmissionPlanWorkCount = 0;
            s_LastEmissionPlanManagedFallbackCount = 0;
            s_LastEmissionPlanNativeReservationCount = 0;
            s_LastEmissionPlanReservedParticleCount = 0;
            s_LastActiveRendererQueryLineCount = 0;
            s_LastInvalidActiveRendererQueryLineCount = 0;
            s_LastActiveRendererSharedGroupCount = 0;
            s_LastRendererSharedGroupCacheBuildCount = 0;
            s_LastRendererSharedGroupCacheHitCount = 0;
            s_LastRendererSharedGroupSourceScanCount = 0;
            s_LastActiveLightQueryLineCount = 0;
            s_LastInvalidActiveLightQueryLineCount = 0;
            s_LastActiveTrailQueryLineCount = 0;
            s_LastInvalidActiveTrailQueryLineCount = 0;
            s_RendererManager.Dispose();
            s_LightManager.Dispose();
            s_TrailManager.Dispose();
            s_TrailRenderer.Dispose();
            s_SortScratch.Dispose();
            VividParticleShapeMeshCache.Clear();
            VividGpuParticleManager.ClearForTests();
            VividParticleForceFieldRegistry.ClearForTests();
            VividParticleWindZoneRegistry.ClearForTests();
            VividParticleColliderRegistry.ClearForTests();
            s_ParticleEcsWorld.Dispose();
            s_ActiveSimulationLineQuery = null;
            s_ActiveSimulationModuleLineGroupCache = null;
            s_ActiveSimulationHandleGroupCache = null;
            s_ActiveSimulationKernelSharedKeyTypeIndex = VividEcsTypeIndex.Invalid;
            s_ActiveRendererLineQuery = null;
            s_ActiveRendererSharedLineGroupCache = null;
            s_ActiveRendererSharedKeyTypeIndex = VividEcsTypeIndex.Invalid;
            s_ActiveLightLineQuery = null;
            s_ActiveTrailLineQuery = null;
            s_NextParticleSystemId = 1;
            s_LastPlayerLoopFrame = -1;
            s_LastRendererUpdateFrame = -1;
            s_LastCompleteAndUploadFrame = -1;
            s_LastPipelinePreparedFrame = -1;
#if UNITY_EDITOR
            s_EditorSelectedEntityIds.Clear();
            s_EditorSelectionCacheInitialized = false;
#endif
        }

        internal static bool TryGetStats(
            VividParticleSystem system,
            out VividParticleSystemManagerStats stats)
        {
            stats = default;
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return false;

            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            stats = state.stats;
            return true;
        }

        internal static bool TryGetRuntimeStats(
            VividParticleSystem system,
            out VividParticleSystemRuntimeStats stats)
        {
            stats = default;
            if (system == null || !s_States.TryGetValue(system, out ParticleSystemState state))
                return false;

            stats = state.runtimeStats;
            return true;
        }

        internal static int GetRenderIdentityRefreshCountForTests(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.renderIdentityRefreshCount
                : 0;
        }

        internal static int GetRenderEntryBuildCount(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.renderEntryBuildCount
                : 0;
        }

        internal static int GetRenderDynamicFastPathCount(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.renderDynamicFastPathCount
                : 0;
        }

        internal static VividParticleModuleFlags GetSimulationKernelFlagsForTests(
            VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.simulationKernelSharedKey.EnabledFlags
                : VividParticleModuleFlags.None;
        }

        internal static VividParticleModuleFlags GetModuleFlagsForTests(VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.moduleSharedKey.EnabledFlags
                : VividParticleModuleFlags.None;
        }

        internal static VividParticleModuleFlags GetRenderKernelFlagsForTests(
            VividParticleSystem system)
        {
            return system != null && s_States.TryGetValue(system, out ParticleSystemState state)
                ? state.renderKernelSharedKey.EnabledFlags
                : VividParticleModuleFlags.None;
        }

        internal static unsafe bool TryGetNativeTrailsLutSampleForTests(
            VividParticleSystem system,
            float normalizedValue,
            out float lifetime,
            out float width,
            out Color colorOverLifetime,
            out Color colorOverTrail)
        {
            lifetime = 0.0f;
            width = 0.0f;
            colorOverLifetime = Color.white;
            colorOverTrail = Color.white;
            if (system == null
                || !s_States.TryGetValue(system, out ParticleSystemState state)
                || !s_NativeRenderModuleConfigs.IsCreated
                || (uint)state.nativeSimulationConfigSlot >= (uint)s_NativeRenderModuleConfigs.Length)
            {
                return false;
            }

            int slot = state.nativeSimulationConfigSlot;
            SyncNativeRenderModuleConfig(state, slot);
            VividParticleNativeRenderModuleConfig config = s_NativeRenderModuleConfigs[slot];
            int sampleIndex = Mathf.Clamp(
                Mathf.RoundToInt(Mathf.Clamp01(normalizedValue)
                    * (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1)),
                0,
                VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
            int colorOffset = sampleIndex * 4;
            lifetime = config.TrailsLifetimeLut[sampleIndex];
            width = config.TrailsWidthLut[sampleIndex];
            colorOverLifetime = new Color(
                config.TrailsColorOverLifetimeLut[colorOffset],
                config.TrailsColorOverLifetimeLut[colorOffset + 1],
                config.TrailsColorOverLifetimeLut[colorOffset + 2],
                config.TrailsColorOverLifetimeLut[colorOffset + 3]);
            colorOverTrail = new Color(
                config.TrailsColorOverTrailLut[colorOffset],
                config.TrailsColorOverTrailLut[colorOffset + 1],
                config.TrailsColorOverTrailLut[colorOffset + 2],
                config.TrailsColorOverTrailLut[colorOffset + 3]);
            return true;
        }

        internal static unsafe Vector4 GetCustomDataLutValueForTests(
            VividParticleSystem system,
            VividParticleCustomDataStream stream,
            float normalizedLifetime)
        {
            if (system == null
                || !s_States.TryGetValue(system, out ParticleSystemState state)
                || !TryGetNativeCustomData(
                    state.nativeSimulationConfigSlot,
                    out float4* customData1Lut,
                    out float4* customData2Lut,
                    out _,
                    out _))
            {
                return Vector4.zero;
            }

            float4* lut = stream == VividParticleCustomDataStream.Custom2
                ? customData2Lut
                : customData1Lut;
            if (lut == null)
                return Vector4.zero;

            float samplePosition = math.saturate(normalizedLifetime)
                * (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
            int firstIndex = (int)math.floor(samplePosition);
            int secondIndex = math.min(
                firstIndex + 1,
                VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
            float4 value = math.lerp(lut[firstIndex], lut[secondIndex], samplePosition - firstIndex);
            return new Vector4(value.x, value.y, value.z, value.w);
        }

        internal static Vector4 GetPerSharpGpuDataValueForTests(
            VividParticleSystem system,
            VividParticleGpuDataId dataId)
        {
            if (system == null
                || !s_States.TryGetValue(system, out ParticleSystemState state)
                || !s_RendererManager.TryGetPerSharpGpuDataValueSnapshot(state, dataId, out float4 value))
            {
                return Vector4.zero;
            }

            return new Vector4(value.x, value.y, value.z, value.w);
        }

        internal static bool HasNoiseStateColumnForTests(VividParticleSystem system)
        {
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && state.hasNoiseStateColumn;
        }

        internal static bool HasInheritVelocityStateColumnForTests(VividParticleSystem system)
        {
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && state.hasInheritVelocityStateColumn;
        }

        internal static bool HasTriggerStateColumnForTests(VividParticleSystem system)
        {
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && state.hasTriggerStateColumn;
        }

        internal static int PrepareForceFieldRegistryForTests()
        {
            CompletePendingSimulations();
            VividParticleForceFieldRegistry.Prepare();
            return VividParticleForceFieldRegistry.count;
        }

        internal static int GetForceFieldRegistryVersionForTests()
        {
            return VividParticleForceFieldRegistry.version;
        }

        internal static int PrepareWindZoneRegistryForTests()
        {
            CompletePendingSimulations();
            VividParticleWindZoneRegistry.Prepare();
            return VividParticleWindZoneRegistry.count;
        }

        private static void PrepareSceneParticleRegistriesIfNeeded(VividParticleSystem singleSystem = null)
        {
            bool needsWind = false;
            bool needsColliders = false;
            if (singleSystem != null)
            {
                needsWind = singleSystem.externalForces.enabled;
                needsColliders = singleSystem.collision.enabled || singleSystem.trigger.enabled;
            }
            else
            {
                foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
                {
                    VividParticleSystem sys = pair.Key;
                    if (sys == null)
                        continue;
                    if (sys.externalForces.enabled)
                        needsWind = true;
                    if (sys.collision.enabled || sys.trigger.enabled)
                        needsColliders = true;
                    if (needsWind && needsColliders)
                        break;
                }
            }

            if (needsWind)
                VividParticleWindZoneRegistry.Prepare();
            if (needsColliders)
                VividParticleColliderRegistry.Prepare();
        }

        internal static int GetWindZoneRegistryVersionForTests() =>
            VividParticleWindZoneRegistry.version;

        internal static int GetWindZoneDiscoveryCountForTests() =>
            VividParticleWindZoneRegistry.discoveryCount;

        internal static int PrepareColliderRegistryForTests()
        {
            CompletePendingSimulations();
            VividParticleColliderRegistry.Prepare();
            return VividParticleColliderRegistry.count;
        }

        internal static int GetColliderRegistryVersionForTests() =>
            VividParticleColliderRegistry.version;

        internal static int GetColliderDiscoveryCountForTests() =>
            VividParticleColliderRegistry.discoveryCount;

        internal static int GetUnsupportedColliderCountForTests() =>
            VividParticleColliderRegistry.unsupportedColliderCount;

        internal static VividParticleRendererManagerStats GetRendererStats()
        {
            return s_RendererManager.stats;
        }

        internal static VividParticleRendererManagerStats GetRendererStatsForTests()
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return GetRendererStats();
        }

        internal static ulong GetRendererDrawCommandSceneCullingMaskForTests(BatchCullingViewType viewType)
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return s_RendererManager.GetDrawCommandSceneCullingMask(viewType);
        }

        internal static int[] GetRendererDrawRangeRendererPrioritiesForTests(BatchCullingViewType viewType)
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return s_RendererManager.GetDrawRangeRendererPriorities(viewType);
        }

        internal static int[] GetRendererDrawRangeLayersForTests(BatchCullingViewType viewType)
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return s_RendererManager.GetDrawRangeLayers(viewType);
        }

        internal static int[] GetMeshVisibleCountsForTests()
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return s_RendererManager.GetMeshVisibleCountsSnapshot();
        }

        internal static int[] GetMeshBatchVisibleCountsForTests()
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return s_RendererManager.GetMeshBatchVisibleCountsSnapshot();
        }

        internal static Vector3[] GetRendererCullingRecordBoundsCentersForTests()
        {
            s_RendererManager.CompletePendingUpload();
            s_RendererManager.DrainCullingResults();
            return s_RendererManager.GetCullingRecordBoundsCentersSnapshot();
        }

        internal static bool TryGetRendererNativeDynamicRecordForTests(
            VividParticleSystem system,
            out int activeCount,
            out float4x4 localToWorld,
            out ulong sceneCullingMask,
            out bool isEditorSelected)
        {
            activeCount = 0;
            localToWorld = float4x4.identity;
            sceneCullingMask = 0UL;
            isEditorSelected = false;
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && s_RendererManager.TryGetNativeRendererRecordSnapshot(
                    state,
                    out activeCount,
                    out localToWorld,
                    out sceneCullingMask,
                    out isEditorSelected);
        }

        internal static bool TryGetRendererNativeStorageView(
            VividParticleSystem system,
            out int storageCapacity,
            out bool isRenderable,
            out bool hasPositions,
            out bool hasMeshIndices)
        {
            storageCapacity = 0;
            isRenderable = false;
            hasPositions = false;
            hasMeshIndices = false;
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && s_RendererManager.TryGetNativeRendererStorageViewSnapshot(
                    state,
                    out storageCapacity,
                    out isRenderable,
                    out hasPositions,
                    out hasMeshIndices);
        }

        internal static bool TryGetRendererNativeBoundsCache(
            VividParticleSystem system,
            out int boundsVersion,
            out int completedBoundsVersion,
            out int cachedActiveCount,
            out bool hasCachedBounds)
        {
            boundsVersion = 0;
            completedBoundsVersion = 0;
            cachedActiveCount = 0;
            hasCachedBounds = false;
            return system != null
                && s_States.TryGetValue(system, out ParticleSystemState state)
                && s_RendererManager.TryGetNativeRendererBoundsCacheSnapshot(
                    state,
                    out boundsVersion,
                    out completedBoundsVersion,
                    out cachedActiveCount,
                    out hasCachedBounds);
        }

        internal static bool MarkFirstRendererBatchZeroBlockDirtyForTests()
        {
            return s_RendererManager.MarkFirstBatchZeroBlockDirtyForTests();
        }

        internal static bool HasRendererPickingMaterialForTests()
        {
            return s_RendererManager.hasPickingMaterial;
        }

        internal static int GetRendererNativeBatchRecordRefCountForTests()
        {
            return s_RendererManager.GetNativeBatchRecordRefCountForTests();
        }

        internal static int GetRendererNativeDrawBatchRecordCountForTests()
        {
            return s_RendererManager.GetNativeDrawBatchRecordCountForTests();
        }

        internal static int GetRendererNativeRecordCopyDescriptorCountForTests()
        {
            return rendererNativeRecordCopyDescriptorCount;
        }

        internal static int rendererNativeRecordCopyDescriptorCount =>
            s_RendererManager.nativeRecordCopyDescriptorCount;

        internal static int rendererNativeSharedValueBufferInfoCount =>
            s_RendererManager.nativeSharedValueBufferInfoCount;

        internal static int rendererNativePerSharpValueBufferInfoCount =>
            s_RendererManager.nativePerSharpValueBufferInfoCount;

        internal static int lastRendererUploadCopyCollectWorkCount =>
            s_RendererManager.lastUploadCopyCollectWorkCount;

        internal static bool HasPendingRendererUploadForTests()
        {
            return s_RendererManager.hasPendingUpload;
        }

        internal static bool HasPendingRendererBoundsForTests()
        {
            return s_RendererManager.hasPendingBounds;
        }

        internal static void GetRendererUploadCollectPathCounts(
            out int nativeRequestCount,
            out int managedFallbackCount)
        {
            nativeRequestCount = s_RendererManager.lastNativeUploadRequestCollectCount;
            managedFallbackCount = s_RendererManager.lastManagedUploadRequestCollectCount;
        }

        internal static void GetRendererUploadCollectPathCountsForTests(
            out int nativeRequestCount,
            out int managedFallbackCount)
        {
            GetRendererUploadCollectPathCounts(out nativeRequestCount, out managedFallbackCount);
        }

        internal static bool HasPendingCullingRecordBuildForTests()
        {
            return s_RendererManager.hasPendingCullingRecordBuild;
        }

        internal static MetadataValue CreatePerInstanceMetadata(int nameId, int byteAddress)
        {
            return new MetadataValue
            {
                NameID = nameId,
                Value = PerInstanceMetadataMask | (uint)byteAddress,
            };
        }

        internal static MetadataValue CreateSharedMetadata(int nameId, int byteAddress)
        {
            return new MetadataValue
            {
                NameID = nameId,
                Value = (uint)byteAddress,
            };
        }

        internal static bool UsesPageBillboardRenderMode(VividParticleRenderMode renderMode)
        {
            return renderMode is VividParticleRenderMode.Billboard
                or VividParticleRenderMode.Stretch
                or VividParticleRenderMode.HorizontalBillboard
                or VividParticleRenderMode.VerticalBillboard;
        }

        internal static int GetVisibleInstanceCount(VividParticleRenderMode renderMode, int particleCount)
        {
            particleCount = Mathf.Max(0, particleCount);
            return UsesPageBillboardRenderMode(renderMode)
                ? (particleCount + BillboardPageSize - 1) / BillboardPageSize
                : particleCount;
        }

        internal static int GetCullingRecordCount(int particleCount)
        {
            particleCount = Mathf.Max(0, particleCount);
            return (particleCount + BillboardPageSize - 1) / BillboardPageSize;
        }

        internal static int ResolveMeshIndexSlot(int meshIndex, int meshCount)
        {
            meshCount = math.max(1, meshCount);
            return meshIndex < 0 || meshIndex >= meshCount ? 0 : meshIndex;
        }

        internal static unsafe int[] RemapMultiMeshVisibleInstancesForTests(
            int[] meshIndices,
            int meshCount,
            out int[] visibleCounts,
            out int particleVisitCount)
        {
            meshIndices ??= Array.Empty<int>();
            meshCount = math.max(1, meshCount);
            visibleCounts = new int[meshCount];
            for (int particleIndex = 0; particleIndex < meshIndices.Length; particleIndex++)
                visibleCounts[ResolveMeshIndexSlot(meshIndices[particleIndex], meshCount)]++;

            using var nativeMeshIndices = new NativeArray<int>(meshIndices, Allocator.TempJob);
            using var records = new NativeArray<ParticleCullingRecord>(
                1,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);
            var cullingRecord = new ParticleCullingRecord
            {
                BoundsCenter = float3.zero,
                BoundsExtents = new float3(1.0f),
                BatchBaseIndex = 100,
                ActiveCount = meshIndices.Length,
                UsesPageBillboard = 0,
                SceneCullingMask = ulong.MaxValue,
                ParticleStart = 0,
                MeshIndices = nativeMeshIndices.Length > 0
                    ? (int*)nativeMeshIndices.GetUnsafeReadOnlyPtr()
                    : null,
                PositionCapacity = nativeMeshIndices.Length,
                LocalToWorld = float4x4.identity,
                SimulationSpace = (int)VividParticleSystemSimulationSpace.World,
            };
            UnsafeUtility.WriteArrayElement(records.GetUnsafePtr(), 0, cullingRecord);

            using var commands = new NativeArray<ParticleDrawCommandInput>(
                meshCount,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);
            using var ranges = new NativeArray<ParticleDrawRangeInput>(
                meshCount,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);
            int visibleOffset = 0;
            for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
            {
                var command = new ParticleDrawCommandInput
                {
                    RecordStart = 0,
                    RecordCount = 1,
                    VisibleOffset = visibleOffset,
                    MaxVisibleCount = visibleCounts[meshIndex],
                    Layer = 0,
                    RenderingLayerMask = uint.MaxValue,
                    SceneCullingMask = ulong.MaxValue,
                    ShadowCastingMode = ShadowCastingMode.On,
                    ReceiveShadows = 1,
                    MeshIndexFilter = meshIndex,
                    MeshCount = meshCount,
                };
                UnsafeUtility.WriteArrayElement(commands.GetUnsafePtr(), meshIndex, command);
                var range = new ParticleDrawRangeInput
                {
                    DrawCommandsBegin = meshIndex,
                    DrawCommandsCount = 1,
                    RenderingLayerMask = uint.MaxValue,
                    Layer = 0,
                    ShadowCastingMode = ShadowCastingMode.On,
                    ReceiveShadows = 1,
                    SceneCullingMask = ulong.MaxValue,
                };
                UnsafeUtility.WriteArrayElement(ranges.GetUnsafePtr(), meshIndex, range);
                visibleOffset += visibleCounts[meshIndex];
            }

            using var outputCommands = new NativeArray<BatchDrawCommand>(
                meshCount,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);
            using var outputRanges = new NativeArray<BatchDrawRange>(
                meshCount,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);
            using var visibleInstances = new NativeArray<int>(
                meshIndices.Length,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);
            using var visitCount = new NativeArray<int>(
                1,
                Allocator.TempJob,
                NativeArrayOptions.ClearMemory);

            var outputJob = new ParticleDrawCommandOutputJob
            {
                Commands = commands,
                Ranges = ranges,
                CullingRecords = records,
                CullingLayerMask = 1u,
                SceneCullingMask = ulong.MaxValue,
                ViewType = (int)BatchCullingViewType.Camera,
                DrawCommands = (BatchDrawCommand*)outputCommands.GetUnsafePtr(),
                DrawRanges = (BatchDrawRange*)outputRanges.GetUnsafePtr(),
                VisibleInstances = (int*)visibleInstances.GetUnsafePtr(),
                ParticleVisitCount = (int*)visitCount.GetUnsafePtr(),
            };
            for (int commandIndex = 0; commandIndex < meshCount; commandIndex++)
                outputJob.Execute(commandIndex);

            for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
                visibleCounts[meshIndex] = (int)outputCommands[meshIndex].visibleCount;
            particleVisitCount = visitCount[0];
            var remappedInstances = new int[visibleInstances.Length];
            for (int index = 0; index < visibleInstances.Length; index++)
                remappedInstances[index] = visibleInstances[index];
            return remappedInstances;
        }

        internal static bool IsLayerVisibleInCullingMask(uint cullingLayerMask, int layer)
        {
            layer = Mathf.Clamp(layer, 0, 31);
            return (cullingLayerMask & (1u << layer)) != 0u;
        }

        internal static bool HasAnyLayerVisibleInCullingMaskForTests(uint cullingLayerMask, params int[] layers)
        {
            if (layers == null || layers.Length == 0)
                return false;

            for (int index = 0; index < layers.Length; index++)
            {
                if (IsLayerVisibleInCullingMask(cullingLayerMask, layers[index]))
                    return true;
            }

            return false;
        }

        internal static bool CanUseUnfilteredDrawLayout(uint cullingLayerMask)
        {
            return cullingLayerMask == uint.MaxValue;
        }

        internal static bool CanUseUnfilteredDrawLayout(uint cullingLayerMask, uint commandLayerMask)
        {
            return commandLayerMask == 0u || (commandLayerMask & ~cullingLayerMask) == 0u;
        }

        internal static bool HasAnyVisibleCommandLayer(uint cullingLayerMask, uint commandLayerMask)
        {
            return commandLayerMask == 0u || (commandLayerMask & cullingLayerMask) != 0u;
        }

        internal static bool CanUseUnfilteredSceneCullingLayout(
            ulong cullingSceneMask,
            ulong commandSceneCullingMask)
        {
            return cullingSceneMask == 0UL
                || commandSceneCullingMask == 0UL
                || (commandSceneCullingMask & ~cullingSceneMask) == 0UL;
        }

        internal static bool HasAnyVisibleCommandScene(
            ulong cullingSceneMask,
            ulong commandSceneCullingMask)
        {
            return cullingSceneMask == 0UL
                || commandSceneCullingMask == 0UL
                || (cullingSceneMask & commandSceneCullingMask) != 0UL;
        }

        internal static bool IsBackfacingReceiverPlaneForLight(
            float4 plane,
            bool isOrthographic,
            float3 lightDirection,
            float3 lightPosition)
        {
            float3 normal = plane.xyz;
            const float epsilon = 1e-12f;
            return isOrthographic
                ? math.dot(normal, lightDirection) < -epsilon
                : math.dot(normal, lightPosition) + plane.w > 0.0f;
        }

        internal static int GetSortingPositionFloatCount(int visibleInstanceCount)
        {
            return Mathf.Max(0, visibleInstanceCount) * 3;
        }

        internal static bool RequiresSortingPositionsByDefault()
        {
            return false;
        }

        internal static bool RequiresSortingPositions(VividParticleSortMode sortMode)
        {
            return sortMode == VividParticleSortMode.ByDistance;
        }

        internal static int ResolveRendererPriority(int sortingPriority)
        {
            return sortingPriority;
        }

        internal static int ResolveBatchLayer(int batchLayer)
        {
            return Mathf.Clamp(
                batchLayer,
                VividParticleRendererModule.MinimumBatchLayer,
                VividParticleRendererModule.MaximumBatchLayer);
        }

        internal static ulong ResolveDefaultSceneCullingMask()
        {
#if UNITY_EDITOR
            return SceneCullingMasks.DefaultSceneCullingMask;
#else
            return ulong.MaxValue;
#endif
        }

        internal static ulong ResolveParticleSceneCullingMask(ulong sceneCullingMask)
        {
            return sceneCullingMask != 0UL
                ? sceneCullingMask
                : ResolveDefaultSceneCullingMask();
        }

        internal static bool IsSceneVisibleInCullingMask(
            ulong cullingSceneMask,
            ulong rendererSceneMask)
        {
            if (cullingSceneMask == 0UL)
                return true;

            return (cullingSceneMask & ResolveParticleSceneCullingMask(rendererSceneMask)) != 0UL;
        }

        internal static ulong ResolveGameObjectSceneCullingMask(GameObject gameObject)
        {
            if (gameObject == null)
                return ResolveDefaultSceneCullingMask();

#if UNITY_EDITOR
            var scene = gameObject.scene;
            if (scene.IsValid())
                return ResolveParticleSceneCullingMask(EditorSceneManager.GetSceneCullingMask(scene));
#endif
            return ResolveDefaultSceneCullingMask();
        }

        internal static BatchDrawCommandFlags ResolveParticleDrawCommandFlags(
            bool hasSortingPosition,
            bool hasMotion)
        {
            BatchDrawCommandFlags flags = BatchDrawCommandFlags.None;
            if (hasSortingPosition)
                flags |= BatchDrawCommandFlags.HasSortingPosition;
            if (hasMotion)
                flags |= BatchDrawCommandFlags.HasMotion;
            return flags;
        }

        internal static bool HasParticleMotion(MotionVectorGenerationMode motionMode)
        {
            return motionMode == MotionVectorGenerationMode.Object;
        }

        internal static bool UsesParticleMotionVectorPass()
        {
            // The particle shader owns camera-only and explicit no-motion output. Marking every
            // particle command keeps BRG draws out of the generic override-material fallback.
            return true;
        }

        internal static MotionVectorGenerationMode ResolveSupportedParticleMotionMode(
            MotionVectorGenerationMode motionMode)
        {
            return motionMode switch
            {
                MotionVectorGenerationMode.Camera => MotionVectorGenerationMode.Camera,
                MotionVectorGenerationMode.Object => MotionVectorGenerationMode.Object,
                _ => MotionVectorGenerationMode.ForceNoMotion,
            };
        }

        internal static bool IsPickingOrSelectionView(BatchCullingViewType viewType)
        {
            return viewType is BatchCullingViewType.Picking or BatchCullingViewType.SelectionOutline;
        }

        internal static bool ShouldWritePickingEntityIdsForView(BatchCullingViewType viewType)
        {
            return IsPickingOrSelectionView(viewType);
        }

        internal static bool DoesPickingEntityPassFilterForTests(
            ulong entityId,
            bool includeEnabled,
            ulong[] includeRenderers,
            ulong[] includeEntities,
            ulong[] excludeRenderers,
            ulong[] excludeEntities)
        {
            return DoesPickingEntityPassFilter(
                entityId,
                includeEnabled ? 1 : 0,
                includeRenderers,
                includeEntities,
                excludeRenderers,
                excludeEntities);
        }

        internal static bool ShouldWriteSortingPositionsForView(BatchCullingViewType viewType)
        {
            return viewType == BatchCullingViewType.Camera;
        }

        internal static int ResolveAllDepthSortedFlag(bool hasSortingPosition)
        {
            return hasSortingPosition ? 1 : 0;
        }

        internal static float3 ResolveParticleSortingPosition(
            float3 position,
            float4x4 localToWorld,
            int simulationSpace)
        {
            return simulationSpace == (int)VividParticleSystemSimulationSpace.Local
                ? math.transform(localToWorld, position)
                : position;
        }

        internal static float3 ResolvePageSortingPosition(float3 pageBoundsCenter)
        {
            return pageBoundsCenter;
        }

        internal static float4 ResolveSharedVelocityStretchData(
            float4x4 localToWorld,
            VividParticleSystemSimulationSpace simulationSpace,
            float startSpeed,
            float startSize)
        {
            float3 direction = simulationSpace == VividParticleSystemSimulationSpace.Local
                ? new float3(0.0f, 0.0f, 1.0f)
                : math.normalizesafe(localToWorld.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
            float renderSize = math.max(VividParticleMainModule.MinimumStartSize, startSize);
            return new float4(direction * startSpeed, renderSize);
        }

        internal static float4 ResolveTextureSheetAnimationUV(
            int tilesX,
            int tilesY,
            VividParticleTextureSheetAnimationType animationType,
            int rowIndex,
            float startFrame,
            float cycleCount,
            float frameOverTime)
        {
            tilesX = math.max(1, tilesX);
            tilesY = math.max(1, tilesY);
            bool singleRow = animationType == VividParticleTextureSheetAnimationType.SingleRow;
            int frameCount = singleRow ? tilesX : tilesX * tilesY;
            float frameTime = startFrame + frameOverTime * math.max(0.0f, cycleCount);
            float wrappedFrameTime = frameTime - math.floor(frameTime);
            int frameIndex = math.min(frameCount - 1, (int)math.floor(wrappedFrameTime * frameCount));
            int column = frameIndex % tilesX;
            int row = singleRow
                ? math.clamp(rowIndex, 0, tilesY - 1)
                : frameIndex / tilesX;
            float invTilesX = 1.0f / tilesX;
            float invTilesY = 1.0f / tilesY;
            return new float4(
                column * invTilesX,
                1.0f - invTilesY - row * invTilesY,
                invTilesX,
                invTilesY);
        }

        internal static int ResolveSplitVisibilityMaskForView(
            BatchCullingViewType viewType,
            int splitVisibilityMask,
            int splitCount)
        {
            return ResolveSplitVisibilityMaskForView(
                viewType,
                splitVisibilityMask,
                splitCount,
                splitExclusionMask: 0);
        }

        internal static int ResolveSplitVisibilityMaskForView(
            BatchCullingViewType viewType,
            int splitVisibilityMask,
            int splitCount,
            int splitExclusionMask)
        {
            if (viewType != BatchCullingViewType.Light || splitCount <= 0)
                return 0xff;

            int validSplitMask = splitCount >= 8
                ? 0xff
                : (1 << math.max(0, splitCount)) - 1;
            return splitVisibilityMask & validSplitMask & ~splitExclusionMask & 0xff;
        }

        private static bool DoesPickingEntityPassFilter(
            ulong entityId,
            int includeEnabled,
            ulong[] includeRenderers,
            ulong[] includeEntities,
            ulong[] excludeRenderers,
            ulong[] excludeEntities)
        {
            if (includeEnabled != 0
                && !ContainsEntityId(includeRenderers, entityId)
                && !ContainsEntityId(includeEntities, entityId))
            {
                return false;
            }

            if (ContainsEntityId(excludeRenderers, entityId)
                || ContainsEntityId(excludeEntities, entityId))
            {
                return false;
            }

            return true;
        }

        private static bool ContainsEntityId(ulong[] entityIds, ulong entityId)
        {
            if (entityIds == null)
                return false;

            for (int index = 0; index < entityIds.Length; index++)
            {
                if (entityIds[index] == entityId)
                    return true;
            }

            return false;
        }

        internal static bool ShouldRenderBatchForView(
            ShadowCastingMode shadowCastingMode,
            BatchCullingViewType viewType)
        {
            if (viewType == BatchCullingViewType.Light)
                return shadowCastingMode != ShadowCastingMode.Off;

            return shadowCastingMode != ShadowCastingMode.ShadowsOnly;
        }

        internal static bool ShouldKeepDrawCommandForCulling(
            uint cullingLayerMask,
            int layer,
            int recordCount,
            int maxVisibleCount,
            ShadowCastingMode shadowCastingMode,
            BatchCullingViewType viewType)
        {
            return ShouldKeepDrawCommandForCulling(
                cullingLayerMask,
                cullingSceneMask: 0UL,
                layer,
                sceneCullingMask: 0UL,
                recordCount,
                maxVisibleCount,
                shadowCastingMode,
                viewType);
        }

        internal static bool ShouldKeepDrawCommandForCulling(
            uint cullingLayerMask,
            ulong cullingSceneMask,
            int layer,
            ulong sceneCullingMask,
            int recordCount,
            int maxVisibleCount,
            ShadowCastingMode shadowCastingMode,
            BatchCullingViewType viewType)
        {
            return recordCount > 0
                && maxVisibleCount > 0
                && IsLayerVisibleInCullingMask(cullingLayerMask, layer)
                && IsSceneVisibleInCullingMask(cullingSceneMask, sceneCullingMask)
                && ShouldRenderBatchForView(shadowCastingMode, viewType);
        }

        internal static void CalculateFilteredDrawLayoutCountsForTests(
            uint cullingLayerMask,
            BatchCullingViewType viewType,
            int[] layers,
            int[] visibleCounts,
            bool[] hasSortingPositions,
            out int drawCommandCount,
            out int drawRangeCount,
            out int visibleInstanceCount,
            out int sortingPositionCount)
        {
            CalculateFilteredDrawLayoutCountsForTests(
                cullingLayerMask,
                cullingSceneMask: 0UL,
                viewType,
                layers,
                sceneCullingMasks: null,
                visibleCounts,
                hasSortingPositions,
                out drawCommandCount,
                out drawRangeCount,
                out visibleInstanceCount,
                out sortingPositionCount);
        }

        internal static void CalculateFilteredDrawLayoutCountsForTests(
            uint cullingLayerMask,
            ulong cullingSceneMask,
            BatchCullingViewType viewType,
            int[] layers,
            ulong[] sceneCullingMasks,
            int[] visibleCounts,
            bool[] hasSortingPositions,
            out int drawCommandCount,
            out int drawRangeCount,
            out int visibleInstanceCount,
            out int sortingPositionCount)
        {
            CalculateFilteredDrawLayoutCountsForTests(
                cullingLayerMask,
                cullingSceneMask,
                viewType,
                layers,
                sceneCullingMasks,
                visibleCounts,
                hasSortingPositions,
                motionModes: null,
                staticShadowCasters: null,
                out drawCommandCount,
                out drawRangeCount,
                out visibleInstanceCount,
                out sortingPositionCount);
        }

        internal static void CalculateFilteredDrawLayoutCountsForTests(
            uint cullingLayerMask,
            ulong cullingSceneMask,
            BatchCullingViewType viewType,
            int[] layers,
            ulong[] sceneCullingMasks,
            int[] visibleCounts,
            bool[] hasSortingPositions,
            MotionVectorGenerationMode[] motionModes,
            bool[] staticShadowCasters,
            out int drawCommandCount,
            out int drawRangeCount,
            out int visibleInstanceCount,
            out int sortingPositionCount)
        {
            int commandLength = layers?.Length ?? 0;
            var commands = new ParticleDrawCommandInput[commandLength];
            for (int index = 0; index < commandLength; index++)
            {
                int visibleCount = visibleCounts != null && index < visibleCounts.Length ? visibleCounts[index] : 0;
                bool sorting = hasSortingPositions != null && index < hasSortingPositions.Length && hasSortingPositions[index];
                MotionVectorGenerationMode motionMode =
                    motionModes != null && index < motionModes.Length
                        ? motionModes[index]
                        : MotionVectorGenerationMode.ForceNoMotion;
                ulong sceneCullingMask = sceneCullingMasks != null && index < sceneCullingMasks.Length
                    ? sceneCullingMasks[index]
                    : 0UL;
                commands[index] = new ParticleDrawCommandInput
                {
                    RecordCount = visibleCount > 0 ? 1 : 0,
                    MaxVisibleCount = Mathf.Max(0, visibleCount),
                    Layer = layers[index],
                    RendererPriority = 0,
                    RenderingLayerMask = uint.MaxValue,
                    SceneCullingMask = ResolveParticleSceneCullingMask(sceneCullingMask),
                    ShadowCastingMode = ShadowCastingMode.On,
                    MotionMode = motionMode,
                    ReceiveShadows = 1,
                    StaticShadowCaster =
                        staticShadowCasters != null && index < staticShadowCasters.Length && staticShadowCasters[index]
                            ? 1
                            : 0,
                    AllDepthSorted = ResolveAllDepthSortedFlag(sorting),
                    HasSortingPositions = sorting ? 1 : 0,
                };
            }

            CalculateSinglePassFilteredDrawLayoutCounts(
                commands,
                cullingLayerMask,
                cullingSceneMask,
                viewType,
                default,
                out drawCommandCount,
                out drawRangeCount,
                out visibleInstanceCount,
                out sortingPositionCount);
        }

        internal static void CalculateFilteredDrawLayoutCountsWithPickingFilterForTests(
            uint cullingLayerMask,
            ulong cullingSceneMask,
            BatchCullingViewType viewType,
            int[] layers,
            ulong[] sceneCullingMasks,
            int[] visibleCounts,
            bool[] hasSortingPositions,
            ulong[] pickingEntityIds,
            bool includeEnabled,
            ulong[] includeRenderers,
            ulong[] includeEntities,
            ulong[] excludeRenderers,
            ulong[] excludeEntities,
            out int drawCommandCount,
            out int drawRangeCount,
            out int visibleInstanceCount,
            out int sortingPositionCount)
        {
            int commandLength = layers?.Length ?? 0;
            var commands = new ParticleDrawCommandInput[commandLength];
            for (int index = 0; index < commandLength; index++)
            {
                int visibleCount = visibleCounts != null && index < visibleCounts.Length ? visibleCounts[index] : 0;
                bool sorting = hasSortingPositions != null && index < hasSortingPositions.Length && hasSortingPositions[index];
                ulong sceneCullingMask = sceneCullingMasks != null && index < sceneCullingMasks.Length
                    ? sceneCullingMasks[index]
                    : 0UL;
                ulong pickingEntityId = pickingEntityIds != null && index < pickingEntityIds.Length
                    ? pickingEntityIds[index]
                    : 0UL;
                commands[index] = new ParticleDrawCommandInput
                {
                    RecordCount = visibleCount > 0 ? 1 : 0,
                    MaxVisibleCount = Mathf.Max(0, visibleCount),
                    Layer = layers[index],
                    RendererPriority = 0,
                    RenderingLayerMask = uint.MaxValue,
                    SceneCullingMask = ResolveParticleSceneCullingMask(sceneCullingMask),
                    ShadowCastingMode = ShadowCastingMode.On,
                    MotionMode = MotionVectorGenerationMode.ForceNoMotion,
                    ReceiveShadows = 1,
                    StaticShadowCaster = 0,
                    AllDepthSorted = ResolveAllDepthSortedFlag(sorting),
                    HasSortingPositions = sorting ? 1 : 0,
                    PickingEntityIdLow = (uint)(pickingEntityId & uint.MaxValue),
                    PickingEntityIdHigh = (uint)(pickingEntityId >> 32),
                };
            }

            ParticlePickingIncludeExcludeFilterScope filterScope = CreatePickingIncludeExcludeFilterForTests(
                includeEnabled,
                includeRenderers,
                includeEntities,
                excludeRenderers,
                excludeEntities);
            try
            {
                CalculateSinglePassFilteredDrawLayoutCounts(
                    commands,
                    cullingLayerMask,
                    cullingSceneMask,
                    viewType,
                    filterScope.Filter,
                    out drawCommandCount,
                    out drawRangeCount,
                    out visibleInstanceCount,
                    out sortingPositionCount);
            }
            finally
            {
                filterScope.Dispose();
            }
        }

        internal static bool UsesPerInstanceRotationData(VividParticleRenderMode renderMode)
        {
            return false;
        }

        internal static bool UsesPerInstanceRotationData(VividParticleGpuDataMode rotationDataMode)
        {
            return rotationDataMode == VividParticleGpuDataMode.PerParticle;
        }

        internal static bool UsesPerInstanceVelocityStretchData(VividParticleRenderMode renderMode)
        {
            return renderMode == VividParticleRenderMode.Stretch;
        }

        internal static bool UsesPerInstanceVelocityStretchData(
            VividParticleRenderMode renderMode,
            VividParticleGpuDataMode velocityDataMode)
        {
            return renderMode == VividParticleRenderMode.Stretch
                || velocityDataMode == VividParticleGpuDataMode.PerParticle;
        }

        internal static int EncodeBillboardPageVisibleInstance(int baseParticleIndex, int pageParticleCount)
        {
            int count = pageParticleCount < 1 ? 1 : pageParticleCount > BillboardPageSize ? BillboardPageSize : pageParticleCount;
            return (baseParticleIndex & BillboardPageInstanceBaseMask)
                | ((count - 1) << BillboardPageInstanceCountShift);
        }

        internal static uint ResolveBufferWindowSize()
        {
            return BatchRendererGroup.BufferTarget == BatchBufferTarget.ConstantBuffer
                ? (uint)BatchRendererGroup.GetConstantBufferMaxWindowSize()
                : 0u;
        }

        internal static int BufferCountForBytes(int byteCount)
        {
            return (byteCount + sizeof(int) - 1) / sizeof(int);
        }

        internal static int ResolvePersistentScratchCapacity(int requiredCount)
        {
            int required = Mathf.Max(1, requiredCount);
            int capacity = 1;
            while (capacity < required && capacity <= int.MaxValue / 2)
                capacity <<= 1;
            return Mathf.Max(required, capacity);
        }

        private static int AlignTo16(int value)
        {
            return (value + 15) & ~15;
        }

        private static int AlignTo4(int value)
        {
            return (value + 3) & ~3;
        }

        private static GraphicsBuffer.Target ResolveBufferTarget()
        {
            GraphicsBuffer.Target target = GraphicsBuffer.Target.Raw;
            if (BatchRendererGroup.BufferTarget == BatchBufferTarget.ConstantBuffer
                || SystemInfo.graphicsDeviceType is GraphicsDeviceType.OpenGLCore or GraphicsDeviceType.OpenGLES3)
            {
                target |= GraphicsBuffer.Target.Constant;
            }

            return target;
        }

        internal static bool IntersectsCullingPlanes(Bounds bounds, Plane[] planes)
        {
            if (planes == null || planes.Length == 0)
                return true;

            for (int i = 0; i < planes.Length; i++)
            {
                if (IsOutsidePlane(bounds, planes[i]))
                    return false;
            }

            return true;
        }

        internal static void Initialize()
        {
            if (s_Initialized)
                return;

            s_Initialized = true;
            InsertIntoPlayerLoop();
            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
            Application.quitting -= Shutdown;
            Application.quitting += Shutdown;
#if UNITY_EDITOR
            Selection.selectionChanged -= OnEditorSelectionChanged;
            Selection.selectionChanged += OnEditorSelectionChanged;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Shutdown;
            EditorApplication.quitting -= Shutdown;
            EditorApplication.quitting += Shutdown;
#endif
        }

        internal static void Shutdown()
        {
            if (s_ShuttingDown)
                return;

            s_ShuttingDown = true;
            try
            {
                RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
                Application.quitting -= Shutdown;
#if UNITY_EDITOR
                Selection.selectionChanged -= OnEditorSelectionChanged;
                UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= Shutdown;
                EditorApplication.quitting -= Shutdown;
#endif
                ClearForTests();
                RemoveFromPlayerLoop();
                s_Initialized = false;
            }
            finally
            {
                s_ShuttingDown = false;
            }
        }

#if UNITY_EDITOR
        private static void OnEditorSelectionChanged()
        {
            RefreshEditorSelectionIdCache();
            bool changedRendererSelection = false;
            foreach (KeyValuePair<VividParticleSystem, ParticleSystemState> pair in s_States)
            {
                ParticleSystemState state = pair.Value;
                if (state == null || !state.RefreshEditorSelectionState())
                    continue;

                changedRendererSelection |= s_RendererManager.SyncEditorSelectionState(state);
            }

            if (changedRendererSelection)
            {
                s_RendererManager.RebuildCullingLayoutForEditorSelection();
                s_LastRendererUpdateFrame = -1;
                s_LastCompleteAndUploadFrame = -1;
            s_LastPipelinePreparedFrame = -1;
            }

            EditorApplication.QueuePlayerLoopUpdate();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
        }

        internal static void RefreshEditorSelectionForTests()
        {
            OnEditorSelectionChanged();
        }

        private static void RefreshEditorSelectionIdCache()
        {
            s_EditorSelectedEntityIds.Clear();
            UnityEngine.Object[] selectedObjects = Selection.objects;
            for (int index = 0; index < selectedObjects.Length; index++)
            {
                UnityEngine.Object selectedObject = selectedObjects[index];
                if (selectedObject != null)
                    s_EditorSelectedEntityIds.Add(EntityId.ToULong(selectedObject.GetEntityId()));
            }

            s_EditorSelectionCacheInitialized = true;
        }
#endif

        private static ParticleSystemState GetOrCreateState(VividParticleSystem system)
        {
            Register(system);
            return s_States[system];
        }


        private static void InsertIntoPlayerLoop()
        {
            PlayerLoopSystem rootLoop = PlayerLoop.GetCurrentPlayerLoop();
            if (rootLoop.subSystemList == null)
                return;

            bool changed = RemovePlayerLoopSystem(
                ref rootLoop,
                typeof(VividParticleSystemManagerPlayerLoopMarker));

            changed |= RemovePlayerLoopSystem(
                ref rootLoop,
                typeof(VividParticleSystemManagerRendererUpdateMarker));

            Type lateUpdateAnchorType = ResolvePlayerLoopNestedType(
                typeof(PreLateUpdate),
                "ScriptRunBehaviourLateUpdate");
            Type rendererAnchorType = ResolvePlayerLoopNestedType(
                typeof(PreLateUpdate),
                "UpdateAllRenderers");

            changed |= InsertPlayerLoopSystem(
                ref rootLoop,
                typeof(PreLateUpdate),
                typeof(VividParticleSystemManagerPlayerLoopMarker),
                PlayerLoopKick,
                insertAfterType: lateUpdateAnchorType,
                insertBeforeType: null);

            changed |= InsertPlayerLoopSystem(
                ref rootLoop,
                typeof(PreLateUpdate),
                typeof(VividParticleSystemManagerRendererUpdateMarker),
                RendererUpdateKick,
                insertAfterType: null,
                insertBeforeType: rendererAnchorType);

            if (changed)
                PlayerLoop.SetPlayerLoop(rootLoop);
        }

        private static void RemoveFromPlayerLoop()
        {
            PlayerLoopSystem rootLoop = PlayerLoop.GetCurrentPlayerLoop();
            if (rootLoop.subSystemList == null)
                return;

            bool changed = RemovePlayerLoopSystem(
                ref rootLoop,
                typeof(VividParticleSystemManagerPlayerLoopMarker));
            changed |= RemovePlayerLoopSystem(
                ref rootLoop,
                typeof(VividParticleSystemManagerRendererUpdateMarker));
            if (changed)
                PlayerLoop.SetPlayerLoop(rootLoop);
        }

        private static bool InsertPlayerLoopSystem(
            ref PlayerLoopSystem rootLoop,
            Type parentType,
            Type markerType,
            PlayerLoopSystem.UpdateFunction updateFunction,
            Type insertAfterType,
            Type insertBeforeType)
        {
            for (int index = 0; index < rootLoop.subSystemList.Length; index++)
            {
                PlayerLoopSystem subSystem = rootLoop.subSystemList[index];
                if (subSystem.type != parentType)
                    continue;

                PlayerLoopSystem[] nestedSystems = subSystem.subSystemList ?? Array.Empty<PlayerLoopSystem>();
                var updatedSubSystems = new List<PlayerLoopSystem>(nestedSystems.Length + 1);
                bool alreadyPresent = false;
                bool inserted = false;
                foreach (PlayerLoopSystem nestedSystem in nestedSystems)
                {
                    if (nestedSystem.type == markerType)
                        alreadyPresent = true;

                    if (!alreadyPresent
                        && !inserted
                        && insertBeforeType != null
                        && nestedSystem.type == insertBeforeType)
                    {
                        updatedSubSystems.Add(CreatePlayerLoopSystem(markerType, updateFunction));
                        inserted = true;
                    }

                    updatedSubSystems.Add(nestedSystem);

                    if (!alreadyPresent
                        && !inserted
                        && insertAfterType != null
                        && nestedSystem.type == insertAfterType)
                    {
                        updatedSubSystems.Add(CreatePlayerLoopSystem(markerType, updateFunction));
                        inserted = true;
                    }
                }

                if (!alreadyPresent && !inserted)
                    updatedSubSystems.Add(CreatePlayerLoopSystem(markerType, updateFunction));

                subSystem.subSystemList = updatedSubSystems.ToArray();
                rootLoop.subSystemList[index] = subSystem;
                return !alreadyPresent;
            }

            return false;
        }

        private static bool RemovePlayerLoopSystem(
            ref PlayerLoopSystem rootLoop,
            Type markerType)
        {
            bool changed = false;
            for (int index = 0; index < rootLoop.subSystemList.Length; index++)
            {
                PlayerLoopSystem subSystem = rootLoop.subSystemList[index];
                PlayerLoopSystem[] nestedSystems = subSystem.subSystemList;
                if (nestedSystems == null || nestedSystems.Length == 0)
                    continue;

                var updatedSubSystems = new List<PlayerLoopSystem>(nestedSystems.Length);
                for (int nestedIndex = 0; nestedIndex < nestedSystems.Length; nestedIndex++)
                {
                    if (nestedSystems[nestedIndex].type == markerType)
                    {
                        changed = true;
                        continue;
                    }

                    updatedSubSystems.Add(nestedSystems[nestedIndex]);
                }

                if (updatedSubSystems.Count == nestedSystems.Length)
                    continue;

                subSystem.subSystemList = updatedSubSystems.ToArray();
                rootLoop.subSystemList[index] = subSystem;
            }

            return changed;
        }

        private static Type ResolvePlayerLoopNestedType(Type parentType, string nestedTypeName)
        {
            Type nestedType = parentType.GetNestedType(nestedTypeName);
            if (nestedType != null)
                return nestedType;

            return Type.GetType(parentType.FullName + "+" + nestedTypeName + ", UnityEngine.CoreModule");
        }

        private static PlayerLoopSystem CreatePlayerLoopSystem(
            Type markerType,
            PlayerLoopSystem.UpdateFunction updateFunction)
        {
            return new PlayerLoopSystem
            {
                type = markerType,
                updateDelegate = updateFunction,
            };
        }

        private static void RequestEditorRenderUpdateIfNeeded(VividParticleSystem system)
        {
#if UNITY_EDITOR
            if (Application.isPlaying
                || system == null
                || !s_States.TryGetValue(system, out ParticleSystemState state)
                || !state.shouldBeInActiveSimulationList)
            {
                return;
            }

            EditorApplication.QueuePlayerLoopUpdate();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
#endif
        }

        private static void RequestEditorRenderUpdateForActiveSystems()
        {
#if UNITY_EDITOR
            if (Application.isPlaying)
                return;

            if (CountActiveSimulationStatesFromEcs() > 0)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
#endif
        }

        private static bool IntersectsCullingPlanes(
            Bounds bounds,
            NativeArray<Plane> planes,
            int start,
            int count)
        {
            if (!planes.IsCreated || count <= 0)
                return true;

            int end = Mathf.Min(planes.Length, start + count);
            for (int i = Mathf.Max(0, start); i < end; i++)
            {
                if (IsOutsidePlane(bounds, planes[i]))
                    return false;
            }

            return true;
        }

        private static bool IsOutsidePlane(Bounds bounds, Plane plane)
        {
            Vector3 normal = plane.normal;
            Vector3 positiveVertex = bounds.center + new Vector3(
                normal.x >= 0.0f ? bounds.extents.x : -bounds.extents.x,
                normal.y >= 0.0f ? bounds.extents.y : -bounds.extents.y,
                normal.z >= 0.0f ? bounds.extents.z : -bounds.extents.z);

            return plane.GetDistanceToPoint(positiveVertex) < 0.0f;
        }

        private static float4 ToFloat4(Color value)
        {
            return new float4(value.r, value.g, value.b, value.a);
        }

        private static uint PackParticleColor(float4 value)
        {
            uint4 rgba = (uint4)math.round(math.saturate(value) * 255.0f);
            return rgba.x | (rgba.y << 8) | (rgba.z << 16) | (rgba.w << 24);
        }

        internal static uint PackParticleColorForTests(Color value)
        {
            return PackParticleColor(ToFloat4(value));
        }

        private static float4 ToFloat4(Vector4 value)
        {
            return new float4(value.x, value.y, value.z, value.w);
        }

        private static float3 ToFloat3(Vector3 value)
        {
            return new float3(value.x, value.y, value.z);
        }

        private static Vector3 ToVector3(float3 value)
        {
            return new Vector3(value.x, value.y, value.z);
        }

        private static Color ToColor(float4 value)
        {
            return new Color(value.x, value.y, value.z, value.w);
        }

        private static Vector3 ResolveSimulationAcceleration(VividParticleSystemFrameSnapshot snapshot)
        {
            Vector3 acceleration = Vector3.down * (GravityAcceleration * snapshot.GravityModifier);
            if (!snapshot.ForceOverLifetimeEnabled)
                return acceleration;

            Vector3 force = snapshot.ForceOverLifetime;
            bool particlesUseWorldSpace = snapshot.SimulationSpace == VividParticleSystemSimulationSpace.World;
            bool forceUsesWorldSpace = snapshot.ForceOverLifetimeSpace == VividParticleForceSpace.World;
            if (particlesUseWorldSpace != forceUsesWorldSpace)
            {
                force = particlesUseWorldSpace
                    ? snapshot.WorldRotation * force
                    : Quaternion.Inverse(snapshot.WorldRotation) * force;
            }

            return acceleration + force;
        }

        private static float4x4 ToFloat4x4(Matrix4x4 value)
        {
            return new float4x4(
                new float4(value.m00, value.m10, value.m20, value.m30),
                new float4(value.m01, value.m11, value.m21, value.m31),
                new float4(value.m02, value.m12, value.m22, value.m32),
                new float4(value.m03, value.m13, value.m23, value.m33));
        }


        private sealed class VividParticleSystemManagerPlayerLoopMarker
        {
        }

        private sealed class VividParticleSystemManagerRendererUpdateMarker
        {
        }

    }
}
