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
        private sealed class ParticleSystemState : IDisposable
        {
            private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
            private static readonly int s_UnlitColorId = Shader.PropertyToID("_UnlitColor");
            private static readonly int s_SurfaceTypeId = Shader.PropertyToID("_SurfaceType");
            private static readonly int s_BlendModeId = Shader.PropertyToID("_BlendMode");
            private static readonly int s_CullModeId = Shader.PropertyToID("_CullMode");
            private static readonly int s_TransparentZWriteId = Shader.PropertyToID("_TransparentZWrite");
            private static readonly int s_QueueOffsetId = Shader.PropertyToID("_QueueOffset");
            private static readonly int s_SrcBlendId = Shader.PropertyToID("_SrcBlend");
            private static readonly int s_DstBlendId = Shader.PropertyToID("_DstBlend");
            private static readonly int s_AlphaSrcBlendId = Shader.PropertyToID("_AlphaSrcBlend");
            private static readonly int s_AlphaDstBlendId = Shader.PropertyToID("_AlphaDstBlend");
            private static readonly int s_ZWriteId = Shader.PropertyToID("_ZWrite");
            private static readonly int s_ParticleRenderModeId = Shader.PropertyToID("_VividParticleRenderMode");

            private readonly VividParticleSystem m_System;
            private readonly VividParticleEcsStorage m_Storage;
            private readonly InstanceUploadDirtyRanges m_InstanceDirtyRanges = new();
            private NativeList<int> m_ExternalForceInfluenceIndices;
            private NativeList<VividParticleNativeCollisionPlane> m_CollisionPlanes;
            private NativeArray<VividParticleNativeCollisionEvent> m_CollisionEvents;
            private NativeArray<int> m_CollisionEventCount;
            private readonly HashSet<ulong> m_CollisionMessageTargets = new();
            private NativeList<int> m_TriggerColliderIndices;
            private NativeArray<VividParticleNativeTriggerEvent> m_TriggerEvents;
            private NativeArray<int> m_TriggerEventCount;
            private int m_TriggerColliderRegistryVersion = -1;
            private bool m_TriggerColliderListDirty = true;
            private bool m_LastTriggerEnabled;
            private int m_ExternalForcesRegistryVersion = -1;
            private bool m_ExternalForcesInfluencesDirty = true;
            private Mesh m_QuadMesh;
            private Mesh[] m_RenderMeshBuffer = Array.Empty<Mesh>();
            private int m_RenderMeshCount;
            private Material m_RegisteredMaterial;
            private Material m_SourceMaterial;
            private Mesh m_SourceMesh;
            private System.Random m_Random;
            private bool[] m_BurstTriggered = Array.Empty<bool>();
            private ulong m_BurstTriggeredMask;
            private int m_BurstStateCount = -1;
            private int m_NativeBurstHash = int.MinValue;
            private uint m_AutomaticRandomState;
            private VividParticleBurst[] m_BurstSnapshotBuffer = Array.Empty<VividParticleBurst>();
            private JobHandle m_PendingJob;
            private VividParticleSystemFrameSnapshot m_PendingSnapshot;
            private VividParticleSystemFrameSnapshot m_PreparedAutomaticSnapshot;
            private VividParticleSimulationTimeStep m_PreparedAutomaticTimeStep;
            private float3 m_PreparedAutomaticGravity;
            private Matrix4x4 m_KickRendererLocalToWorld;
            private int m_KickRendererLayer;
            private int m_KickRendererTransformSnapshotVersion;
            private VividParticleSystemFrameSnapshot m_CachedAutomaticSnapshot;
            private double m_LastEditorUpdateTime;
            private float m_Time;
            private float m_EmissionAccumulator;
            private Vector3 m_PreviousEmitterPosition;
            private Vector3 m_EmitterVelocity;
            private VividParticleEmitterVelocityMode m_EmitterVelocityMode;
            private Vector3 m_CustomEmitterVelocity;
            private bool m_HasPreviousEmitterPosition;
            private Rigidbody m_EmitterRigidbody;
            private int m_Capacity;
            private int m_EnsuredStorageMaxParticles = -1;
            private int m_LastUploadedCount;
            private int m_LastCompletedUploadActiveCount;
            private int m_LastUploadedFrame = -1;
            private int m_LastUploadOperationCount;
            private int m_LastUploadByteCount;
            private int m_LastUploadBufferIndex = -1;
            private int m_RenderQueueOffset;
            private VividParticleRenderMode m_RenderMode = VividParticleRenderMode.Billboard;
            private int m_PendingFrame = -1;
            private Matrix4x4 m_LastUploadedLocalToWorldMatrix;
            private Color m_LastUploadedRendererColor;
            private float m_LastUploadedSizeScale;
            private float m_LastUploadedStretchLengthScale;
            private float m_LastUploadedStretchSpeedScale;
            private Vector3 m_LastUploadedPivot;
            private float m_LastUploadedMinParticleSize;
            private float m_LastUploadedMaxParticleSize;
            private Vector3 m_LastUploadedFlip;
            private int m_LastUploadedRenderStateActiveCount;
            private VividParticleRenderMode m_LastUploadedRenderMode;
            private VividParticleSystemSimulationSpace m_LastUploadedSimulationSpace;
            private VividParticleGpuDataLayoutDescriptor m_CachedGpuLayoutDescriptor;
            private VividParticleGpuDataLayout m_CachedGpuLayout;
            private VividParticleSystemFrameSnapshot m_LastSettingsSnapshot;
            private VividParticleRendererSharedKey m_LastRendererSharedKey;
            private ParticleRenderEntry m_CachedRenderIdentity;
            private Bounds m_CachedWorldBounds;
            private Matrix4x4 m_CachedBoundsLocalToWorld;
            private int m_CachedBoundsParticleCount = -1;
            private bool m_BatchCreated;
            private bool m_ResourcesDirty = true;
            private bool m_MissingShaderWarningLogged;
            private bool m_HasPendingJob;
            private bool m_HasPendingStandaloneJob;
            private bool m_HasPendingSimulation;
            private bool m_PendingAllowEmission;
            private bool m_HasPreparedAutomaticSimulation;
            private bool m_BoundsDirty = true;
            private bool m_RendererBoundsDirty = true;
            private bool m_RendererBoundsSourceDirty = true;
            private int m_BoundsVersion = 1;
            private bool m_IsEditorSelected;
            private bool m_HasUploadedRenderStateSnapshot;
            private bool m_HasCachedAutomaticSnapshot;
            private bool m_HasLastSettingsSnapshot;
            private bool m_AutomaticSnapshotDirty = true;
            private bool m_SubEmitterDriven;
            private bool m_HasCachedGpuLayout;
            private bool m_HasRendererSharedKey;
            private bool m_HasCachedRenderIdentity;
            private bool m_RenderIdentityDirty = true;
            private bool m_HasCachedWorldBounds;
            private bool m_HasCachedBoundsTransform;
            private bool m_SharedDataDirty;
            private bool m_SimulationActive;
            private bool m_RendererActive;
            private bool m_LightsActive;
            private bool m_TrailsActive;
            private PostSimulationFlags m_PostSimulationFlags;
            private uint m_SharedDataDirtyBits;
            private uint m_SharedDataDirtyFloat4Mask;
            private bool m_RendererInitialized;
            private int m_RenderIdentityVersion;
            private int m_RenderIdentityRefreshCount;
            private int m_RenderEntryBuildCount;
            private int m_RenderDynamicFastPathCount;
            private readonly VividParticleSystemHandle m_SystemHandle;
            private readonly int m_NativeSimulationConfigSlot;
            private readonly List<VividParticleSubEmitterBirthRange> m_PendingBirthRanges = new(4);
            private NativeList<VividParticleSubEmitterBinding> m_SubEmitterBindings;
            private int2 m_BirthSubEmitterBindingRange;
            private int2 m_CollisionSubEmitterBindingRange;
            private int2 m_DeathSubEmitterBindingRange;
            private int2 m_TriggerSubEmitterBindingRange;
            private int2 m_ManualSubEmitterBindingRange;
            private bool m_SubEmitterBindingsDirty = true;
            private bool m_SubEmitterEventsPending;
            private int m_SubEmitterBindingRebuildCount;
            private int m_SubEmitterBindingCacheHitCount;

            public ParticleSystemState(
                VividParticleSystem system,
                VividParticleSystemId systemId,
                VividParticleSystemHandle systemHandle,
                int nativeSimulationConfigSlot)
            {
                m_System = system;
                m_NativeSimulationConfigSlot = nativeSimulationConfigSlot;
                m_Storage = new VividParticleEcsStorage(s_ParticleEcsWorld);
                m_Storage.systemId = systemId;
                m_SystemHandle = systemHandle;
                m_Storage.SetLineAttachment(systemHandle);
                SyncEcsModuleSharedKey();
                if (system != null
                    && (system.velocityOverLifetime.enabled
                        || system.inheritVelocity.enabled
                        || (system.noise.enabled && system.noise.hasPositionEffect)))
                    m_Storage.EnsureAnimatedMotionColumn();
                if (system != null && system.inheritVelocity.enabled)
                    m_Storage.EnsureInheritVelocityStateColumn(Vector3.zero);
                if (system != null && system.noise.enabled)
                    m_Storage.EnsureNoiseStateColumn();
                if (system != null && system.trigger.enabled)
                    m_Storage.EnsureTriggerStateColumn();
                if (system != null && system.trails.isActive)
                    m_Storage.EnsureTrailLinkColumn();
                if (system != null)
                {
                    m_PreviousEmitterPosition = system.transform.position;
                    m_HasPreviousEmitterPosition = true;
                }
                m_LastTriggerEnabled = system != null && system.trigger.enabled;
                RefreshEditorSelectionState();
                ResetEditorUpdateTime();
            }

            public int activeCount => Mathf.Min(m_Storage.activeCount, m_System != null ? m_System.main.maxParticles : 0);

            internal int subEmitterBindingRebuildCount => m_SubEmitterBindingRebuildCount;

            internal int subEmitterBindingCacheHitCount => m_SubEmitterBindingCacheHitCount;

            internal bool hasPendingBirthSubEmitterRanges => m_PendingBirthRanges.Count > 0;

            internal bool hasPendingSubEmitterProducerWorks => m_SubEmitterEventsPending;

            public int storageCapacity => m_Storage.capacity;

            public int storagePageCount => m_Storage.pageCount;

            internal bool hasNoiseStateColumn => m_Storage.hasNoiseStateColumn;

            internal bool hasInheritVelocityStateColumn =>
                m_Storage.hasInheritVelocityStateColumn;

            internal bool hasTriggerStateColumn => m_Storage.hasTriggerStateColumn;

            internal bool hasTrailLinkColumn => m_Storage.hasTrailLinkColumn;

            public bool usesEcsStorage => true;

            internal VividParticleSystemId systemId => m_Storage.systemId;

            internal VividParticleSystemHandle systemHandle => m_SystemHandle;

            internal VividParticleSystem system => m_System;

            internal int nativeSimulationConfigSlot => m_NativeSimulationConfigSlot;

            public float time => m_Time;

            public bool requiresAutomaticUpdate => m_System != null
                && (m_System.requiresAutomaticUpdate || (m_SubEmitterDriven && activeCount > 0));

            internal bool shouldBeInActiveSimulationList => m_System != null
                && m_System.isActiveAndEnabled
                && !m_System.isPaused
                && (m_System.isPlaying
                    || (m_System.stopEmitting && activeCount > 0)
                    || (m_SubEmitterDriven && activeCount > 0));

            internal bool shouldBeInActiveRendererList => m_System != null
                && m_System.isActiveAndEnabled
                && CanRender(m_System.rendererModule)
                && activeCount > 0;

            internal bool hasRendererHandle => m_Storage.rendererHandle.IsValid;

            internal VividParticleRendererHandle rendererHandle => m_Storage.rendererHandle;

            internal int renderIdentityRefreshCount => m_RenderIdentityRefreshCount;

            internal int renderEntryBuildCount => m_RenderEntryBuildCount;

            internal int renderDynamicFastPathCount => m_RenderDynamicFastPathCount;

            internal VividParticleModuleSharedKey moduleSharedKey => m_Storage.moduleSharedKey;

            internal VividParticleSimulationKernelSharedKey simulationKernelSharedKey =>
                m_Storage.simulationKernelSharedKey;

            internal VividParticleRenderKernelSharedKey renderKernelSharedKey =>
                m_Storage.renderKernelSharedKey;

            internal bool SetSimulationActive(bool active)
            {
                if (m_SimulationActive == active)
                    return false;

                m_Storage.simulationActive = active;
                m_SimulationActive = active;
                return true;
            }

            internal bool SetRendererActive(bool active)
            {
                bool lightsActive = active
                    && m_System != null
                    && m_System.lights.isActive
                    && m_System.lights.light != null
                    && m_System.lights.maxLights > 0;
                bool trailsActive = active
                    && m_System != null
                    && m_System.trails.isActive
                    && m_System.trails.mode == VividParticleTrailMode.PerParticle;
                if (m_RendererActive == active
                    && m_LightsActive == lightsActive
                    && m_TrailsActive == trailsActive)
                {
                    return false;
                }

                if (m_RendererActive != active)
                    m_Storage.rendererActive = active;
                if (m_LightsActive != lightsActive)
                    m_Storage.lightsActive = lightsActive;
                if (m_TrailsActive != trailsActive)
                    m_Storage.trailsActive = trailsActive;
                m_RendererActive = active;
                m_LightsActive = lightsActive;
                m_TrailsActive = trailsActive;
                return true;
            }

            internal bool hasPendingSimulation => m_HasPendingSimulation || m_HasPendingJob;

            internal bool hasPendingSimulationJob => m_HasPendingStandaloneJob;

            internal JobHandle pendingSimulationJob => m_PendingJob;

            internal bool requiresCurrentFrameSimulationCompletion
            {
                get
                {
                    if (LastCompletedFrame < 0 || m_System == null)
                        return true;

                    VividParticleSubEmittersModule subEmitters = m_System.subEmitters;
                    if (subEmitters.enabled)
                    {
                        for (int index = 0; index < subEmitters.subEmittersCount; index++)
                        {
                            if (subEmitters.GetSubEmitterSystem(index) != null)
                                return true;
                        }
                    }

                    if (m_System.collision.enabled
                        && m_System.collision.sendCollisionMessages)
                    {
                        return true;
                    }

                    VividParticleTriggerModule trigger = m_System.trigger;
                    return trigger.enabled
                        && (trigger.inside == VividParticleOverlapAction.Callback
                            || trigger.outside == VividParticleOverlapAction.Callback
                            || trigger.enter == VividParticleOverlapAction.Callback
                            || trigger.exit == VividParticleOverlapAction.Callback);
                }
            }

            public VividParticleSystemManagerStats stats => new(
                IsInitialized,
                m_Capacity,
                m_LastUploadedCount,
                CullingCallCount,
                VisibleCullingCallCount,
                LastVisible,
                LastViewType,
                LastDrawCommandCount,
                LastVisibleInstanceCount,
                m_HasPendingJob ? 1 : 0,
                ScheduledJobCount,
                CompletedJobCount,
                LastScheduledFrame,
                LastCompletedFrame,
                InstanceDataBufferCount,
                m_LastUploadBufferIndex,
                m_LastUploadOperationCount,
                m_LastUploadByteCount);

            public VividParticleSystemRuntimeStats runtimeStats => new(
                activeCount,
                m_Time,
                VividEcsConstants.PageEntryCount,
                storageCapacity,
                storagePageCount,
                usesEcsStorage,
                hasPendingSimulation,
                m_HasPendingJob ? 1 : 0,
                s_LastEmissionInitializeWorkCount,
                s_LastEmissionInitializeInlineWorkCount,
                s_LastEmissionInitializeScheduledWorkCount);

            private bool IsInitialized => m_BatchCreated && m_Capacity > 0;

            private int CullingCallCount { get; set; }

            private int VisibleCullingCallCount { get; set; }

            private bool LastVisible { get; set; }

            private BatchCullingViewType LastViewType { get; set; }

            private int LastDrawCommandCount { get; set; }

            private int LastVisibleInstanceCount { get; set; }

            private int ScheduledJobCount { get; set; }

            private int CompletedJobCount { get; set; }

            private int LastScheduledFrame { get; set; } = -1;

            private int LastCompletedFrame { get; set; } = -1;

            public void Dispose()
            {
                CompletePending();
                CompletePendingBoundsJob();
                m_Storage.simulationActive = false;
                m_Storage.rendererActive = false;
                s_RendererManager.Unregister(this);
                ReleaseResources();
                m_Storage.Dispose();
                if (m_ExternalForceInfluenceIndices.IsCreated)
                    m_ExternalForceInfluenceIndices.Dispose();
                m_ExternalForceInfluenceIndices = default;
                if (m_CollisionPlanes.IsCreated)
                    m_CollisionPlanes.Dispose();
                m_CollisionPlanes = default;
                if (m_CollisionEvents.IsCreated)
                    m_CollisionEvents.Dispose();
                if (m_CollisionEventCount.IsCreated)
                    m_CollisionEventCount.Dispose();
                m_CollisionEvents = default;
                m_CollisionEventCount = default;
                if (m_TriggerColliderIndices.IsCreated)
                    m_TriggerColliderIndices.Dispose();
                if (m_TriggerEvents.IsCreated)
                    m_TriggerEvents.Dispose();
                if (m_TriggerEventCount.IsCreated)
                    m_TriggerEventCount.Dispose();
                if (m_SubEmitterBindings.IsCreated)
                    m_SubEmitterBindings.Dispose();
                m_TriggerColliderIndices = default;
                m_TriggerEvents = default;
                m_TriggerEventCount = default;
                m_SubEmitterBindings = default;
                m_BirthSubEmitterBindingRange = default;
                m_CollisionSubEmitterBindingRange = default;
                m_DeathSubEmitterBindingRange = default;
                m_TriggerSubEmitterBindingRange = default;
                m_ManualSubEmitterBindingRange = default;
                m_PendingBirthRanges.Clear();
                m_SubEmitterEventsPending = false;
                m_Random = null;
                m_HasPreparedAutomaticSimulation = false;
                m_BurstTriggered = Array.Empty<bool>();
                m_BurstTriggeredMask = 0UL;
                m_BurstStateCount = -1;
                m_AutomaticRandomState = 0u;
                m_BurstSnapshotBuffer = Array.Empty<VividParticleBurst>();
                ResetCachedRenderBounds();
            }

            public void MarkResourcesDirty()
            {
                SyncEcsModuleSharedKey();
                m_ResourcesDirty = true;
                m_RenderIdentityDirty = true;
                InvalidateAutomaticSnapshot();
                MarkBoundsDirty();
                MarkAllInstanceDataDirty();
            }

            public void MarkRendererModuleDirty()
            {
                SyncEcsModuleSharedKey();
                m_LastUploadedFrame = -1;
                m_RenderIdentityDirty = true;
                if (m_System == null
                    || !IsInitialized
                    || m_SourceMaterial != m_System.rendererModule.material
                    || m_SourceMesh != ResolveRenderMesh(m_System.rendererModule)
                    || m_RenderMode != m_System.rendererModule.renderMode
                    || m_RenderQueueOffset != m_System.rendererModule.renderQueueOffset)
                {
                    m_ResourcesDirty = true;
                }
                MarkBoundsDirty();
            }

            internal void MarkParticleDataDirty(int columnMask)
            {
                MarkInstanceRangeDirty(0, activeCount, columnMask);
            }

            public void NotifySettingsChanged()
            {
                if (m_System == null)
                    return;

                SyncEcsModuleSharedKey();
                m_SubEmitterBindingsDirty = true;
                m_RenderIdentityDirty = true;
                m_ExternalForcesInfluencesDirty = true;
                m_TriggerColliderListDirty = true;
                CompletePending();
                if (m_System.velocityOverLifetime.enabled
                    || m_System.inheritVelocity.enabled
                    || (m_System.noise.enabled && m_System.noise.hasPositionEffect))
                    m_Storage.EnsureAnimatedMotionColumn();
                else
                    m_Storage.ClearAnimatedMotion();
                if (m_System.noise.enabled)
                    m_Storage.EnsureNoiseStateColumn();
                if (m_System.inheritVelocity.enabled)
                    m_Storage.EnsureInheritVelocityStateColumn(m_EmitterVelocity);
                if (m_System.trigger.enabled)
                    m_Storage.EnsureTriggerStateColumn();
                if (m_System.trails.isActive)
                    m_Storage.EnsureTrailLinkColumn();
                if (m_LastTriggerEnabled != m_System.trigger.enabled)
                {
                    m_Storage.ClearTriggerState();
                    m_LastTriggerEnabled = m_System.trigger.enabled;
                }
                InvalidateAutomaticSnapshot();
                VividParticleSystemFrameSnapshot snapshot = CaptureFrameSnapshot(0.0f);
                int oldCapacity = storageCapacity;
                EnsureStorageCapacity(snapshot.MaxParticles);
                EnsureBurstState(snapshot.Bursts);
                VividParticleGpuDataLayoutDescriptor layoutDescriptor = GetCurrentGpuDataLayoutDescriptor();
                bool layoutChanged = m_HasCachedGpuLayout
                    && !m_CachedGpuLayoutDescriptor.Equals(layoutDescriptor);
                VividParticleGpuDataLayout layout = GetGpuDataLayout(layoutDescriptor);
                uint sharedDataBits = GetSettingsSharedDataDirtyBits(
                    snapshot,
                    layout,
                    out uint sharedDataFloat4Mask);
                m_LastSettingsSnapshot = snapshot;
                m_HasLastSettingsSnapshot = true;
                if (oldCapacity != storageCapacity || layoutChanged)
                    MarkResourcesDirty();
                else
                {
                    MarkSharedDataDirty(sharedDataBits, sharedDataFloat4Mask);
                    MarkBoundsDirty();
                }
            }

            internal bool RefreshNativeBurstHash()
            {
                VividParticleBurst[] bursts = m_System != null
                    ? m_System.emission.bursts
                    : null;
                int burstCount = bursts?.Length ?? 0;
                int hash = 17;
                unchecked
                {
                    hash = hash * 31 + burstCount;
                    for (int index = 0; index < burstCount; index++)
                    {
                        hash = hash * 31 + bursts[index].time.GetHashCode();
                        hash = hash * 31 + bursts[index].count;
                    }
                }

                if (hash == m_NativeBurstHash)
                    return false;

                m_NativeBurstHash = hash;
                return true;
            }

            private uint GetSettingsSharedDataDirtyBits(
                VividParticleSystemFrameSnapshot snapshot,
                VividParticleGpuDataLayout layout,
                out uint sharedDataFloat4Mask)
            {
                sharedDataFloat4Mask = 0u;
                if (!m_HasLastSettingsSnapshot)
                    return layout.PerSharpValueBits;

                uint dataBits = 0u;
                if (snapshot.StartColor != m_LastSettingsSnapshot.StartColor)
                    dataBits |= GetGpuDataBit(VividParticleGpuDataId.BaseColor);

                if (!Mathf.Approximately(snapshot.StartSize, m_LastSettingsSnapshot.StartSize))
                    dataBits |= GetGpuDataBit(VividParticleGpuDataId.Scale);

                if (!Mathf.Approximately(snapshot.StartSpeed, m_LastSettingsSnapshot.StartSpeed))
                    dataBits |= GetGpuDataBit(VividParticleGpuDataId.VelocityStretch);

                if (snapshot.SimulationSpace != m_LastSettingsSnapshot.SimulationSpace)
                {
                    dataBits |= layout.SharedDataBlockBits;
                    sharedDataFloat4Mask |= SharedDataRuntimeFlagsFloat4Mask;
                }

                dataBits |= layout.PerSharpValueBits & (
                    GetGpuDataBit(VividParticleGpuDataId.CustomData1)
                    | GetGpuDataBit(VividParticleGpuDataId.CustomData2));

                return dataBits;
            }

            public void ResetEditorUpdateTime()
            {
#if UNITY_EDITOR
                if (!Application.isPlaying)
                    m_LastEditorUpdateTime = EditorApplication.timeSinceStartup;
#endif
            }

            internal bool RefreshEditorSelectionState()
            {
#if UNITY_EDITOR
                bool isEditorSelected = IsSelectedForEditorOutline(m_System);
#else
                bool isEditorSelected = false;
#endif
                if (m_IsEditorSelected == isEditorSelected)
                    return false;

                m_IsEditorSelected = isEditorSelected;
                return true;
            }

            internal bool isEditorSelected => m_IsEditorSelected;

            public bool ScheduleAutomatic(float? deltaTimeOverride, bool requireActive)
            {
                return TryPrepareAutomaticSnapshot(
                        deltaTimeOverride,
                        requireActive,
                        out VividParticleSystemFrameSnapshot snapshot)
                    && ScheduleAutomatic(snapshot, requireActive);
            }

            public bool TryPrepareAutomaticSnapshot(
                float? deltaTimeOverride,
                bool requireActive,
                out VividParticleSystemFrameSnapshot snapshot)
            {
                return TryPrepareAutomaticSnapshot(deltaTimeOverride, requireActive, out snapshot, out _);
            }

            public bool TryPrepareAutomaticSnapshot(
                float? deltaTimeOverride,
                bool requireActive,
                out VividParticleSystemFrameSnapshot snapshot,
                out VividParticleSimulationTimeStep timeStep)
            {
                if (m_System == null)
                {
                    snapshot = default;
                    timeStep = default;
                    return false;
                }

                if (!TryPrepareAutomaticTimeStep(deltaTimeOverride, requireActive, out timeStep))
                {
                    snapshot = default;
                    return false;
                }

                snapshot = CaptureAutomaticFrameSnapshot(timeStep);
                return true;
            }

            public bool PrepareAutomaticSimulation(float? deltaTimeOverride, bool requireActive)
            {
                m_HasPreparedAutomaticSimulation = TryPrepareAutomaticSnapshot(
                    deltaTimeOverride,
                    requireActive,
                    out m_PreparedAutomaticSnapshot,
                    out m_PreparedAutomaticTimeStep);
                m_PreparedAutomaticGravity = ToFloat3(
                    ResolveSimulationAcceleration(m_PreparedAutomaticSnapshot));
                return m_HasPreparedAutomaticSimulation;
            }

            public bool TryCreateAutomaticPrepareInput(
                float? deltaTimeOverride,
                out VividParticleSimulationPrepareInput input)
            {
                input = default;
                if (!TryCreateAutomaticTimeStep(deltaTimeOverride, out VividParticleSimulationTimeStep timeStep))
                    return false;

                input = new VividParticleSimulationPrepareInput
                {
                    SystemHandle = m_SystemHandle,
                    ConfigSlot = m_NativeSimulationConfigSlot,
                    ActiveCount = activeCount,
                    TimeStep = timeStep,
                };
                return true;
            }

            public bool PrepareAutomaticSimulation(VividParticleSimulationPrepareOutput output)
            {
                if (output.ShouldSchedule == 0 || !output.SystemHandle.Equals(m_SystemHandle))
                {
                    m_HasPreparedAutomaticSimulation = false;
                    return false;
                }

                m_PreparedAutomaticTimeStep = output.TimeStep;
                m_PreparedAutomaticSnapshot = CaptureAutomaticFrameSnapshot(output.TimeStep);
                m_PreparedAutomaticGravity = output.Gravity;
                m_HasPreparedAutomaticSimulation = true;
                return true;
            }

            public bool SchedulePreparedAutomaticBatch(
                NativeList<VividParticleEcsIntegratePageWork> lineWorks,
                NativeList<VividParticleEcsIntegratePageDispatch> pageDispatches,
                NativeList<VividParticleEcsIntegratePageDispatchBuildWork> pageDispatchBuildWorks,
                NativeList<VividParticleEcsCompactWork> compactWorks)
            {
                if (!m_HasPreparedAutomaticSimulation)
                    return false;

                m_HasPreparedAutomaticSimulation = false;
                return ScheduleAutomaticBatch(
                    m_PreparedAutomaticSnapshot,
                    m_PreparedAutomaticTimeStep,
                    m_PreparedAutomaticGravity,
                    lineWorks,
                    pageDispatches,
                    pageDispatchBuildWorks,
                    compactWorks);
            }

            public bool ScheduleAutomatic(VividParticleSystemFrameSnapshot snapshot)
            {
                return ScheduleAutomatic(snapshot, requireActive: true);
            }

            public bool ScheduleAutomatic(VividParticleSystemFrameSnapshot snapshot, bool requireActive)
            {
                if (!RequiresAutomaticUpdate(snapshot, requireActive))
                    return false;

                return ScheduleSimulation(snapshot, snapshot.IsPlaying && !snapshot.StopEmitting);
            }

            public bool ScheduleAutomaticBatch(
                VividParticleSystemFrameSnapshot snapshot,
                VividParticleSimulationTimeStep timeStep,
                NativeList<VividParticleEcsIntegratePageWork> lineWorks,
                NativeList<VividParticleEcsIntegratePageDispatch> pageDispatches,
                NativeList<VividParticleEcsIntegratePageDispatchBuildWork> pageDispatchBuildWorks,
                NativeList<VividParticleEcsCompactWork> compactWorks)
            {
                return ScheduleAutomaticBatch(
                    snapshot,
                    timeStep,
                    ToFloat3(ResolveSimulationAcceleration(snapshot)),
                    lineWorks,
                    pageDispatches,
                    pageDispatchBuildWorks,
                    compactWorks);
            }

            private bool ScheduleAutomaticBatch(
                VividParticleSystemFrameSnapshot snapshot,
                VividParticleSimulationTimeStep timeStep,
                float3 gravity,
                NativeList<VividParticleEcsIntegratePageWork> lineWorks,
                NativeList<VividParticleEcsIntegratePageDispatch> pageDispatches,
                NativeList<VividParticleEcsIntegratePageDispatchBuildWork> pageDispatchBuildWorks,
                NativeList<VividParticleEcsCompactWork> compactWorks)
            {
                if (!RequiresAutomaticUpdate(timeStep, requireActive: true))
                    return false;

                return ScheduleSimulationBatch(
                    snapshot,
                    timeStep.allowEmission,
                    gravity,
                    lineWorks,
                    pageDispatches,
                    pageDispatchBuildWorks,
                    compactWorks);
            }

            public VividParticleSystemFrameSnapshot CaptureFrameSnapshot(float deltaTime)
            {
                return m_System != null
                    ? m_System.CaptureFrameSnapshot(deltaTime, ref m_BurstSnapshotBuffer)
                    : default;
            }

            private bool TryPrepareAutomaticTimeStep(
                float? deltaTimeOverride,
                bool requireActive,
                out VividParticleSimulationTimeStep timeStep)
            {
                return TryCreateAutomaticTimeStep(deltaTimeOverride, out timeStep)
                    && RequiresAutomaticUpdate(timeStep, requireActive);
            }

            private bool TryCreateAutomaticTimeStep(
                float? deltaTimeOverride,
                out VividParticleSimulationTimeStep timeStep)
            {
                timeStep = default;
                if (m_System == null)
                    return false;

                float deltaTime = ResolveDeltaTime(deltaTimeOverride);
                if (deltaTime <= 0.0f)
                    return false;

                Transform systemTransform = m_System.transform;
                Vector3 transformPosition = systemTransform.position;
                Matrix4x4 localToWorldMatrix = systemTransform.localToWorldMatrix;
                Quaternion worldRotation = systemTransform.rotation;
                int layer = m_System.gameObject.layer;
                m_KickRendererLocalToWorld = localToWorldMatrix;
                m_KickRendererLayer = layer;
                m_KickRendererTransformSnapshotVersion = s_KickTransformSnapshotVersion;
                timeStep = new VividParticleSimulationTimeStep(
                    deltaTime,
                    m_System.isActiveAndEnabled,
                    m_System.isPlaying || m_SubEmitterDriven,
                    m_System.isPaused,
                    m_System.stopEmitting || m_SubEmitterDriven,
                    layer,
                    transformPosition,
                    localToWorldMatrix,
                    worldRotation);
                return true;
            }

            private Matrix4x4 GetRendererLocalToWorldMatrix()
            {
                if (s_ActiveRendererTransformSnapshotVersion != 0
                    && m_KickRendererTransformSnapshotVersion
                        == s_ActiveRendererTransformSnapshotVersion)
                {
                    return m_KickRendererLocalToWorld;
                }

                return m_System != null
                    ? m_System.transform.localToWorldMatrix
                    : Matrix4x4.identity;
            }

            private int GetRendererLayer()
            {
                if (s_ActiveRendererTransformSnapshotVersion != 0
                    && m_KickRendererTransformSnapshotVersion
                        == s_ActiveRendererTransformSnapshotVersion)
                {
                    return m_KickRendererLayer;
                }

                return m_System != null ? m_System.gameObject.layer : 0;
            }

            private bool RequiresAutomaticUpdate(VividParticleSimulationTimeStep timeStep, bool requireActive)
            {
                return timeStep.RequiresAutomaticUpdate(activeCount, requireActive);
            }

            private VividParticleSystemFrameSnapshot CaptureAutomaticFrameSnapshot(VividParticleSimulationTimeStep timeStep)
            {
                if (m_System == null)
                    return default;

                if (NeedsAutomaticSnapshotRebuild())
                {
                    m_CachedAutomaticSnapshot = CaptureFrameSnapshot(0.0f);
                    m_HasCachedAutomaticSnapshot = true;
                    m_AutomaticSnapshotDirty = false;
                }

                return m_CachedAutomaticSnapshot.WithFrameState(timeStep);
            }

            private bool NeedsAutomaticSnapshotRebuild()
            {
                return m_System == null || m_AutomaticSnapshotDirty || !m_HasCachedAutomaticSnapshot;
            }

            private void InvalidateAutomaticSnapshot()
            {
                m_AutomaticSnapshotDirty = true;
            }

            public void CompletePending()
            {
                if (!s_ApplyingPendingSimulations)
                    VividParticleSystemManager.CompletePendingSimulations();
                VividParticleSystemManager.CompletePendingParticleDataInitialization();

                if (!m_HasPendingSimulation && !m_HasPendingJob)
                    return;

                if (m_HasPendingStandaloneJob)
                {
                    m_PendingJob.Complete();
                }

                ApplyPendingSimulationResult();
                FlushPendingSubEmitterEvents();
                VividParticleSystemManager.FlushSubEmitterCommands();
            }

            public void ApplyPendingSimulationResult()
            {
                ApplyPendingSimulationResult(default);
            }

            public void ApplyPendingSimulationResult(NativeList<VividParticleEcsInitializeParticlesWork> initializeWorks)
            {
                if (!m_HasPendingSimulation && !m_HasPendingJob)
                    return;

                int previousActiveCount = activeCount;
                ApplyPendingIntegrationResult();
                if (m_HasPendingSimulation)
                {
                    AdvanceEmission(m_PendingSnapshot, m_PendingAllowEmission, initializeWorks);
                    FinalizePendingSimulation();
                }

                LastCompletedFrame = Time.frameCount;
                if ((previousActiveCount > 0) != (activeCount > 0))
                    VividParticleSystemManager.RefreshActiveRendererState(this);
            }

            public void ApplyPendingSimulationResult(
                VividParticleEmissionPlanOutput emissionPlan,
                NativeList<VividParticleEcsInitializeParticlesWork> initializeWorks)
            {
                if (!m_HasPendingSimulation && !m_HasPendingJob)
                    return;

                int previousActiveCount = activeCount;
                bool hadPendingIntegration = m_HasPendingJob;
                ApplyPendingIntegrationResult();
                if (m_HasPendingSimulation)
                {
                    if (emissionPlan.SystemHandle.Equals(m_SystemHandle)
                        && emissionPlan.RequiresManagedFallback == 0)
                    {
                        m_Time = emissionPlan.Time;
                        m_EmissionAccumulator = emissionPlan.EmissionAccumulator;
                        m_BurstTriggeredMask = emissionPlan.BurstTriggeredMask;
                        m_AutomaticRandomState = emissionPlan.RandomState;
                        if (emissionPlan.ReservedCount > 0)
                        {
                            if (!hadPendingIntegration)
                                m_Storage.ApplyScheduledIntegrateResult();

                            MarkInstanceRangeDirty(
                                emissionPlan.InitializeWork.StartIndex,
                                emissionPlan.ReservedCount);
                            MarkBoundsDirty();
                            QueueBirthRange(
                                emissionPlan.InitializeWork.StartIndex,
                                emissionPlan.ReservedCount);
                        }
                    }
                    else
                    {
                        AdvanceEmission(m_PendingSnapshot, m_PendingAllowEmission, initializeWorks);
                    }

                    FinalizePendingSimulation();
                }

                LastCompletedFrame = Time.frameCount;
                if ((previousActiveCount > 0) != (activeCount > 0))
                    VividParticleSystemManager.RefreshActiveRendererState(this);
            }

            public unsafe VividParticleEmissionPlanInput CreatePreparedEmissionPlanInput(
                out VividParticleEcsInitializeParticlesWork initializeTemplate)
            {
                EnsureBurstState(m_PreparedAutomaticSnapshot.Bursts);
                EnsureAutomaticRandomState(m_PreparedAutomaticSnapshot);
                bool canEmit = m_PreparedAutomaticTimeStep.allowEmission
                    && m_PreparedAutomaticSnapshot.EmissionEnabled
                    && (m_PreparedAutomaticSnapshot.RateOverTime > 0.0f
                        || (m_PreparedAutomaticSnapshot.Bursts?.Length ?? 0) > 0);
                initializeTemplate = default;
                int* activeCountOutput = null;
                bool canReserveNative = canEmit
                    && m_Storage.TryCreateInitializeParticlesTemplate(
                        m_PreparedAutomaticSnapshot,
                        m_AutomaticRandomState,
                        m_EmitterVelocity,
                        out initializeTemplate,
                        out activeCountOutput);
                return new VividParticleEmissionPlanInput
                {
                    SystemHandle = m_SystemHandle,
                    ConfigSlot = m_NativeSimulationConfigSlot,
                    AllowEmission = m_PreparedAutomaticTimeStep.allowEmission ? 1 : 0,
                    DeltaTime = m_PreparedAutomaticSnapshot.DeltaTime,
                    Time = m_Time,
                    EmissionAccumulator = m_EmissionAccumulator,
                    BurstTriggeredMask = m_BurstTriggeredMask,
                    RandomState = m_AutomaticRandomState,
                    CanReserveNative = canReserveNative ? 1 : 0,
                    InitializeTemplateIndex = -1,
                    ActiveCountOutput = activeCountOutput,
                };
            }

            private void ApplyPendingIntegrationResult()
            {
                if (!m_HasPendingJob)
                    return;

                int previousActiveCount = activeCount;
                m_PendingJob = default;
                m_HasPendingStandaloneJob = false;
                m_HasPendingJob = false;
                m_Storage.ApplyScheduledIntegrateResult();
                if ((m_PostSimulationFlags & PostSimulationFlags.SubEmitterEvents) != 0)
                    QueueCollisionAndTriggerSubEmitterEvents();
                if ((m_PostSimulationFlags & PostSimulationFlags.CollisionMessages) != 0)
                    DispatchCollisionMessages();
                if ((m_PostSimulationFlags & PostSimulationFlags.TriggerMessages) != 0)
                    DispatchTriggerMessages();
                MarkInstanceRangeDirty(0, previousActiveCount);
                MarkBoundsDirty();
                CompletedJobCount++;
            }

            private void FinalizePendingSimulation()
            {
                m_HasPendingSimulation = false;
                m_PendingAllowEmission = false;
                m_PendingFrame = -1;
                bool simulationActivityChanged = false;
                if (activeCount <= 0)
                {
                    simulationActivityChanged = m_SubEmitterDriven;
                    m_SubEmitterDriven = false;
                }
                simulationActivityChanged |= m_System != null
                    && m_System.CompleteStopEmittingIfEmpty(activeCount);
                if (simulationActivityChanged)
                    VividParticleSystemManager.RefreshActiveSimulationState(this);
            }

            public void SimulateDeltaImmediate(VividParticleSystemFrameSnapshot snapshot, bool allowEmission)
            {
                if (snapshot.DeltaTime <= 0.0f)
                    return;

                EnsureStorageCapacity(snapshot.MaxParticles);
                UpdateEmitterVelocity(snapshot);
                int previousActiveCount = activeCount;
                if (ScheduleIntegrateViaRegistry(snapshot))
                {
                    m_PendingJob.Complete();
                    m_PendingJob = default;
                    m_HasPendingJob = false;
                    m_HasPendingStandaloneJob = false;
                    CompletedJobCount++;
                    LastCompletedFrame = Time.frameCount;
                    m_Storage.ApplyScheduledIntegrateResult();
                    QueueCollisionAndTriggerSubEmitterEvents();
                    DispatchCollisionMessages();
                    DispatchTriggerMessages();
                    MarkInstanceRangeDirty(0, previousActiveCount);
                }

                AdvanceEmission(snapshot, allowEmission);
                FlushPendingSubEmitterEvents();
                VividParticleSystemManager.FlushSubEmitterCommands();
                if (m_System != null && m_System.CompleteStopEmittingIfEmpty(activeCount))
                    VividParticleSystemManager.RefreshActiveSimulationState(this);

                VividParticleSystemManager.RefreshActiveRendererState(this);
            }

            private void UpdateEmitterVelocity(VividParticleSystemFrameSnapshot snapshot)
            {
                if (m_System == null)
                    return;

                Vector3 currentPosition = snapshot.TransformPosition;
                Vector3 transformVelocity = m_HasPreviousEmitterPosition && snapshot.DeltaTime > 0.0f
                    ? (currentPosition - m_PreviousEmitterPosition) / snapshot.DeltaTime
                    : Vector3.zero;
                m_PreviousEmitterPosition = currentPosition;
                m_HasPreviousEmitterPosition = true;

                switch (m_EmitterVelocityMode)
                {
                    case VividParticleEmitterVelocityMode.Custom:
                        m_EmitterVelocity = m_CustomEmitterVelocity;
                        break;
                    case VividParticleEmitterVelocityMode.Rigidbody:
                        m_EmitterRigidbody ??= m_System.GetComponent<Rigidbody>();
                        m_EmitterVelocity = m_EmitterRigidbody != null
                            ? m_EmitterRigidbody.linearVelocity
                            : transformVelocity;
                        break;
                    default:
                        m_EmitterVelocity = transformVelocity;
                        break;
                }
            }

            public void RefreshEmitterVelocityForExplicitEmit(
                VividParticleSystemFrameSnapshot snapshot)
            {
                if (m_System == null)
                    return;

                m_PreviousEmitterPosition = snapshot.TransformPosition;
                m_HasPreviousEmitterPosition = true;
                switch (m_EmitterVelocityMode)
                {
                    case VividParticleEmitterVelocityMode.Custom:
                        m_EmitterVelocity = m_CustomEmitterVelocity;
                        break;
                    case VividParticleEmitterVelocityMode.Rigidbody:
                        m_EmitterRigidbody ??= m_System.GetComponent<Rigidbody>();
                        if (m_EmitterRigidbody != null)
                            m_EmitterVelocity = m_EmitterRigidbody.linearVelocity;
                        break;
                }
            }

            public void Emit(int count, VividParticleSystemFrameSnapshot snapshot)
            {
                Emit(count, snapshot, default);
            }

            private void Emit(
                int count,
                VividParticleSystemFrameSnapshot snapshot,
                NativeList<VividParticleEcsInitializeParticlesWork> initializeWorks)
            {
                if (count <= 0)
                    return;

                EnsureStorageCapacity(snapshot.MaxParticles);
                EnsureRandom(snapshot);

                int available = Mathf.Max(0, snapshot.MaxParticles - activeCount);
                int spawnCount = Mathf.Min(count, available);
                int firstSpawnIndex = activeCount;
                if (spawnCount <= 0)
                    return;

                if (initializeWorks.IsCreated
                    && m_Storage.ReserveInitializeParticles(
                        spawnCount,
                        snapshot,
                        NextRandomSeed(snapshot),
                        m_EmitterVelocity,
                        initializeWorks,
                        out firstSpawnIndex,
                        out int reservedCount))
                {
                    int workIndex = initializeWorks.Length - 1;
                    if (workIndex >= 0)
                    {
                        VividParticleEcsInitializeParticlesWork initializeWork = initializeWorks[workIndex];
                        ConfigureLifetimeByEmitterSpeed(ref initializeWork);
                        initializeWorks[workIndex] = initializeWork;
                    }
                    MarkInstanceRangeDirty(firstSpawnIndex, reservedCount);
                    MarkBoundsDirty();
                    QueueBirthRange(firstSpawnIndex, reservedCount);
                    return;
                }

                for (int index = 0; index < spawnCount; index++)
                    SpawnParticle(snapshot);

                MarkInstanceRangeDirty(firstSpawnIndex, activeCount - firstSpawnIndex);
                QueueBirthRange(firstSpawnIndex, activeCount - firstSpawnIndex);
            }

            public void ResetSimulation(VividParticleSystemFrameSnapshot snapshot, bool clearParticles)
            {
                m_Time = 0.0f;
                m_EmissionAccumulator = 0.0f;
                m_EmitterVelocity = Vector3.zero;
                m_PreviousEmitterPosition = snapshot.TransformPosition;
                m_HasPreviousEmitterPosition = true;
                ResetCollisionEvents();
                ResetTriggerEvents();
                m_PendingBirthRanges.Clear();
                m_Storage.ClearDeathEvents();
                m_SubEmitterDriven = false;
                ResetBurstState(snapshot.Bursts);
                if (clearParticles)
                {
                    CompletePendingBoundsJob();
                    m_Storage.Clear();
                    MarkInstanceRangeDirty(0, m_LastUploadedCount);
                    MarkBoundsDirty();
                }
                ResetRandom(snapshot);
                VividParticleSystemManager.RefreshActiveRendererState(this);
            }

            public void UpdateRendering(bool forceUpload)
            {
                s_RendererManager.Update(this, forceUpload);
            }

            internal bool TryPrepareCachedRenderDynamicUpdate(
                bool forceUpload,
                out int count,
                out Matrix4x4 localToWorldMatrix)
            {
                count = 0;
                localToWorldMatrix = Matrix4x4.identity;
                if (forceUpload
                    || m_System == null
                    || !m_RendererActive
                    || !m_HasCachedRenderIdentity
                    || m_RenderIdentityDirty
                    || m_ResourcesDirty
                    || !IsInitialized
                    || m_RegisteredMaterial == null
                    || m_QuadMesh == null
                    || m_Capacity <= 0
                    || m_CachedRenderIdentity.Layer != Mathf.Clamp(GetRendererLayer(), 0, 31))
                {
                    return false;
                }

                count = GetRenderActiveCount();
                localToWorldMatrix = GetRendererLocalToWorldMatrix();
                m_LastUploadedCount = count;
                m_LastUploadOperationCount = 0;
                m_LastUploadByteCount = 0;
                if (!m_HasUploadedRenderStateSnapshot
                    || m_LastUploadedRenderStateActiveCount != count
                    || m_LastUploadedLocalToWorldMatrix != localToWorldMatrix)
                {
                    MarkRenderStateDirtyIfNeeded(count, localToWorldMatrix);
                }
                m_LastUploadedFrame = Time.frameCount;
                m_RenderDynamicFastPathCount++;
                return true;
            }

            internal bool PrepareRenderEntry(bool forceUpload, out ParticleRenderEntry entry)
            {
                entry = default;
                if (m_System == null)
                    return false;

                if (!ParticleSystemState.CanRender(m_System.rendererModule))
                {
                    SetRendererInactive();
                    return false;
                }

                if (!m_System.isActiveAndEnabled || activeCount <= 0)
                {
                    if (forceUpload)
                        EnsureResources();

                    m_LastUploadedCount = 0;
                    m_LastUploadOperationCount = 0;
                    m_LastUploadByteCount = 0;
                    LastVisible = false;
                    LastDrawCommandCount = 0;
                    LastVisibleInstanceCount = 0;
                    ResetCachedRenderBounds();
                    return false;
                }

                if (!forceUpload && !m_ResourcesDirty && m_LastUploadedFrame == Time.frameCount)
                    return CreateRenderEntry(out entry);

                if ((!IsInitialized || m_ResourcesDirty) && !EnsureResources())
                {
                    SetRendererInactive();
                    return false;
                }

                if (!CreateRenderEntry(out entry))
                {
                    SetRendererInactive();
                    return false;
                }

                m_LastUploadedFrame = Time.frameCount;
                return true;
            }

            private bool CreateRenderEntry(out ParticleRenderEntry entry)
            {
                entry = default;
                if (m_System == null || m_RegisteredMaterial == null || m_QuadMesh == null || m_Capacity <= 0)
                    return false;

                int count = Mathf.Min(activeCount, m_Capacity);
                m_LastUploadedCount = count;
                m_LastUploadOperationCount = 0;
                m_LastUploadByteCount = 0;
                int layer = Mathf.Clamp(GetRendererLayer(), 0, 31);
                if (!m_HasCachedRenderIdentity
                    || m_RenderIdentityDirty
                    || m_CachedRenderIdentity.Layer != layer)
                {
                    if (!RefreshRenderIdentity(layer))
                        return false;
                }

                Matrix4x4 localToWorldMatrix = GetRendererLocalToWorldMatrix();
                MarkRenderStateDirtyIfNeeded(count, localToWorldMatrix);
                ParticleRenderEntry identity = m_CachedRenderIdentity;
                float sharedSize = Mathf.Max(
                    VividParticleMainModule.MinimumStartSize,
                    m_System.main.startSize * identity.SizeScale);
                entry = new ParticleRenderEntry(
                    this,
                    identity.IdentityVersion,
                    identity.EcsLineId,
                    identity.Material,
                    identity.Mesh,
                    identity.Meshes,
                    identity.MeshCount,
                    identity.RenderMode,
                    identity.GpuLayout,
                    identity.RendererSharedKey,
                    identity.Layer,
                    ResolveGameObjectSceneCullingMask(m_System.gameObject),
                    identity.Capacity,
                    count,
                    localToWorldMatrix,
                    identity.SimulationSpace,
                    identity.RendererColor,
                    identity.SizeScale,
                    identity.StretchLengthScale,
                    identity.StretchSpeedScale,
                    identity.Pivot,
                    identity.MinParticleSize,
                    identity.MaxParticleSize,
                    identity.Flip,
                    identity.ShadowCastingMode,
                    identity.MotionMode,
                    identity.RenderingLayerMask,
                    identity.ReceiveShadows,
                    identity.StaticShadowCaster,
                    m_System.gameObject.GetEntityId(),
                    m_IsEditorSelected,
                    identity.SortMode,
                    identity.SortingPriority,
                    identity.BatchLayer,
                    ToFloat4(m_System.main.startColor * identity.RendererColor),
                    new float4(sharedSize, sharedSize, sharedSize, 1.0f),
                    new float4(0.0f, 0.0f, 0.0f, 1.0f),
                    ResolveSharedVelocityStretchData(
                        ToFloat4x4(localToWorldMatrix),
                        identity.SimulationSpace,
                        m_System.main.startSpeed,
                        m_System.main.startSize),
                    identity.PerSharpCustomData1,
                    identity.PerSharpCustomData2);
                m_RenderEntryBuildCount++;
                return true;
            }

            private bool RefreshRenderIdentity(int layer)
            {
                if (m_System == null || m_RegisteredMaterial == null || m_QuadMesh == null || m_Capacity <= 0)
                    return false;

                VividParticleGpuDataLayoutDescriptor gpuLayoutDescriptor =
                    GetCurrentGpuDataLayoutDescriptor();
                VividParticleGpuDataLayout gpuLayout = GetGpuDataLayout(gpuLayoutDescriptor);
                EnsureRenderMeshBuffer();
                MotionVectorGenerationMode motionMode = ResolveSupportedParticleMotionMode(
                    m_System.rendererModule.motionVectorGenerationMode);
                int meshSetHash = m_RenderMode == VividParticleRenderMode.Mesh
                    ? m_System.rendererModule.meshSetHash
                    : m_QuadMesh.GetEntityId().GetHashCode();
                var rendererSharedKey = new VividParticleRendererSharedKey(
                    m_RegisteredMaterial.GetEntityId().GetHashCode(),
                    meshSetHash,
                    (int)m_RenderMode,
                    layer,
                    gpuLayout.Hash,
                    gpuLayout.DataPerSharpBits,
                    (int)m_System.rendererModule.shadowCastingMode,
                    (int)m_System.rendererModule.sortMode,
                    m_System.rendererModule.renderingLayerMask,
                    m_System.rendererModule.receiveShadows,
                    m_System.rendererModule.staticShadowCaster,
                    m_System.rendererModule.sortingPriority,
                    m_System.rendererModule.batchLayer,
                    (int)motionMode);
                UpdateRendererSharedKey(rendererSharedKey);
                m_RenderIdentityVersion = m_RenderIdentityVersion == int.MaxValue
                    ? 1
                    : m_RenderIdentityVersion + 1;
                m_CachedRenderIdentity = new ParticleRenderEntry(
                    this,
                    m_RenderIdentityVersion,
                    m_Storage.archetypeLineId,
                    m_RegisteredMaterial,
                    m_QuadMesh,
                    m_RenderMeshBuffer,
                    m_RenderMeshCount,
                    m_RenderMode,
                    gpuLayout,
                    rendererSharedKey,
                    layer,
                    ResolveGameObjectSceneCullingMask(m_System.gameObject),
                    m_Capacity,
                    Mathf.Min(activeCount, m_Capacity),
                    GetRendererLocalToWorldMatrix(),
                    m_System.main.simulationSpace,
                    m_System.rendererModule.color,
                    m_System.rendererModule.sizeScale,
                    m_System.rendererModule.stretchLengthScale,
                    m_System.rendererModule.stretchSpeedScale,
                    m_System.rendererModule.pivot,
                    m_System.rendererModule.minParticleSize,
                    m_System.rendererModule.maxParticleSize,
                    m_System.rendererModule.flip,
                    m_System.rendererModule.shadowCastingMode,
                    motionMode,
                    m_System.rendererModule.renderingLayerMask,
                    m_System.rendererModule.receiveShadows,
                    m_System.rendererModule.staticShadowCaster,
                    m_System.gameObject.GetEntityId(),
                    m_IsEditorSelected,
                    m_System.rendererModule.sortMode,
                    m_System.rendererModule.sortingPriority,
                    m_System.rendererModule.batchLayer,
                    default,
                    default,
                    default,
                    default,
                    ToFloat4(m_System.customData.GetConstantValue(VividParticleCustomDataStream.Custom1)),
                    ToFloat4(m_System.customData.GetConstantValue(VividParticleCustomDataStream.Custom2)));
                m_HasCachedRenderIdentity = true;
                m_RendererBoundsSourceDirty = true;
                m_RenderIdentityDirty = false;
                m_RenderIdentityRefreshCount++;
                return true;
            }

            private void UpdateRendererSharedKey(VividParticleRendererSharedKey rendererSharedKey)
            {
                if (m_HasRendererSharedKey && m_LastRendererSharedKey.Equals(rendererSharedKey))
                    return;

                m_Storage.rendererSharedKey = rendererSharedKey;
                m_LastRendererSharedKey = rendererSharedKey;
                m_HasRendererSharedKey = true;
            }

            private void SyncEcsModuleSharedKey()
            {
                if (m_System == null)
                {
                    m_Storage.moduleSharedKey = VividParticleModuleSharedKey.None;
                    m_Storage.simulationKernelSharedKey = VividParticleSimulationKernelSharedKey.Base;
                    m_Storage.renderKernelSharedKey = VividParticleRenderKernelSharedKey.Base;
                    m_Storage.captureDeathEvents = false;
                    m_EmitterVelocityMode = VividParticleEmitterVelocityMode.Transform;
                    m_CustomEmitterVelocity = Vector3.zero;
                    m_PostSimulationFlags = PostSimulationFlags.None;
                    return;
                }

                m_EmitterVelocityMode = m_System.main.emitterVelocityMode;
                m_CustomEmitterVelocity = m_System.main.customEmitterVelocity;
                VividParticleModuleFlags flags = VividParticleModuleFlags.None;
                if (m_System.forceOverLifetime.enabled)
                    flags |= VividParticleModuleFlags.ForceOverLifetime;
                if (m_System.velocityOverLifetime.enabled)
                    flags |= VividParticleModuleFlags.VelocityOverLifetime;
                if (m_System.inheritVelocity.enabled)
                    flags |= VividParticleModuleFlags.InheritVelocity;
                if (m_System.lifetimeByEmitterSpeed.enabled)
                    flags |= VividParticleModuleFlags.LifetimeByEmitterSpeed;
                if (m_System.limitVelocityOverLifetime.enabled)
                    flags |= VividParticleModuleFlags.LimitVelocityOverLifetime;
                if (m_System.colorOverLifetime.enabled)
                    flags |= VividParticleModuleFlags.ColorOverLifetime;
                if (m_System.colorBySpeed.enabled)
                    flags |= VividParticleModuleFlags.ColorBySpeed;
                if (m_System.sizeOverLifetime.enabled)
                    flags |= VividParticleModuleFlags.SizeOverLifetime;
                if (m_System.sizeBySpeed.enabled)
                    flags |= VividParticleModuleFlags.SizeBySpeed;
                if (m_System.rotationOverLifetime.enabled)
                    flags |= VividParticleModuleFlags.RotationOverLifetime;
                if (m_System.rotationBySpeed.enabled)
                    flags |= VividParticleModuleFlags.RotationBySpeed;
                if (m_System.noise.enabled)
                    flags |= VividParticleModuleFlags.Noise;
                if (m_System.textureSheetAnimation.enabled)
                    flags |= VividParticleModuleFlags.TextureSheetAnimation;
                if (m_System.externalForces.enabled)
                    flags |= VividParticleModuleFlags.ExternalForces;
                if (m_System.collision.enabled)
                    flags |= VividParticleModuleFlags.Collision;
                if (m_System.trigger.enabled)
                    flags |= VividParticleModuleFlags.Trigger;
                if (m_System.lights.isActive)
                    flags |= VividParticleModuleFlags.Lights;
                if (m_System.trails.isActive)
                    flags |= VividParticleModuleFlags.Trails;
                if (m_System.customData.enabled)
                    flags |= VividParticleModuleFlags.CustomData;
                if (m_System.rendererModule.renderMode == VividParticleRenderMode.Mesh)
                    flags |= VividParticleModuleFlags.MeshRenderer;
                if (m_System.rendererModule.renderMode == VividParticleRenderMode.Stretch)
                    flags |= VividParticleModuleFlags.StretchRenderer;
                if (m_System.rendererModule.sortMode != VividParticleSortMode.None)
                    flags |= VividParticleModuleFlags.Sorting;

                m_Storage.moduleSharedKey = new VividParticleModuleSharedKey(flags);
                m_Storage.simulationKernelSharedKey = new VividParticleSimulationKernelSharedKey(flags);
                m_Storage.renderKernelSharedKey = new VividParticleRenderKernelSharedKey(flags);
                m_Storage.captureDeathEvents = m_System.subEmitters.HasType(
                    VividParticleSubEmitterType.Death);

                PostSimulationFlags postSimulationFlags = PostSimulationFlags.None;
                if (m_System.collision.enabled && m_System.collision.sendCollisionMessages)
                    postSimulationFlags |= PostSimulationFlags.CollisionMessages;
                if (m_System.trigger.enabled
                    && (m_System.trigger.inside == VividParticleOverlapAction.Callback
                        || m_System.trigger.outside == VividParticleOverlapAction.Callback
                        || m_System.trigger.enter == VividParticleOverlapAction.Callback
                        || m_System.trigger.exit == VividParticleOverlapAction.Callback))
                {
                    postSimulationFlags |= PostSimulationFlags.TriggerMessages;
                }

                if (m_System.subEmitters.enabled
                    && (m_System.subEmitters.HasType(VividParticleSubEmitterType.Death)
                        || m_System.subEmitters.HasType(VividParticleSubEmitterType.Collision)
                        || m_System.subEmitters.HasType(VividParticleSubEmitterType.Trigger)))
                {
                    postSimulationFlags |= PostSimulationFlags.SubEmitterEvents;
                }

                m_PostSimulationFlags = postSimulationFlags;
            }

            internal bool SetRendererHandle(VividParticleRendererHandle rendererHandle)
            {
                return m_Storage.SetRendererHandle(rendererHandle);
            }

            internal void SetRendererBatchSeed(ParticleRendererBatchSeed seed)
            {
                m_Storage.SetLineAttachment(seed);
            }

            internal bool RemoveRendererBatchSeed()
            {
                return m_Storage.RemoveLineAttachment<ParticleRendererBatchSeed>();
            }

            private VividParticleGpuDataLayout GetGpuDataLayout(VividParticleGpuDataLayoutDescriptor descriptor)
            {
                if (!m_HasCachedGpuLayout || !m_CachedGpuLayoutDescriptor.Equals(descriptor))
                {
                    m_CachedGpuLayoutDescriptor = descriptor;
                    m_CachedGpuLayout = VividParticleGpuDataLayout.Create(descriptor);
                    m_HasCachedGpuLayout = true;
                }

                return m_CachedGpuLayout;
            }

            private VividParticleGpuDataLayout GetCurrentGpuDataLayout()
            {
                return m_System != null
                    ? GetGpuDataLayout(GetCurrentGpuDataLayoutDescriptor())
                    : VividParticleGpuDataLayout.Create(VividParticleRenderMode.Billboard);
            }

            private VividParticleGpuDataLayout GetRenderGpuDataLayout()
            {
                if (m_HasCachedRenderIdentity
                    && !m_RenderIdentityDirty
                    && !m_ResourcesDirty)
                {
                    return m_CachedRenderIdentity.GpuLayout;
                }

                return GetCurrentGpuDataLayout();
            }

            private int GetRenderActiveCount()
            {
                return m_Storage.isCreated
                    ? Mathf.Min(m_Storage.activeCount, m_Capacity)
                    : 0;
            }

            private VividParticleGpuDataLayoutDescriptor GetCurrentGpuDataLayoutDescriptor()
            {
                if (m_System == null)
                    return VividParticleGpuDataLayoutDescriptor.Create(VividParticleRenderMode.Billboard);

                VividParticleCustomDataModule customData = m_System.customData;
                bool includeCustomData1 = customData.mode1 != VividParticleCustomDataMode.Disabled;
                bool includeCustomData2 = customData.mode2 != VividParticleCustomDataMode.Disabled;
                return VividParticleGpuDataLayoutDescriptor.Create(
                    m_System.rendererModule,
                    m_System.colorOverLifetime.enabled || m_System.colorBySpeed.enabled,
                    m_System.sizeOverLifetime.enabled
                        || m_System.sizeBySpeed.enabled
                        || (m_System.noise.enabled && m_System.noise.hasSizeEffect),
                    m_System.rotationOverLifetime.enabled
                        || m_System.rotationBySpeed.enabled
                        || (m_System.noise.enabled && m_System.noise.hasRotationEffect),
                    m_System.velocityOverLifetime.enabled
                        || m_System.inheritVelocity.enabled
                        || (m_System.noise.enabled && m_System.noise.hasPositionEffect)
                        || m_System.rendererModule.motionVectorGenerationMode == MotionVectorGenerationMode.Object,
                    m_System.textureSheetAnimation.enabled,
                    includeCustomData1,
                    includeCustomData2,
                    includeCustomData1 && !customData.IsStreamConstant(VividParticleCustomDataStream.Custom1)
                        ? VividParticleGpuDataMode.PerParticle
                        : VividParticleGpuDataMode.Shared,
                    includeCustomData2 && !customData.IsStreamConstant(VividParticleCustomDataStream.Custom2)
                        ? VividParticleGpuDataMode.PerParticle
                        : VividParticleGpuDataMode.Shared);
            }

            private void EnsureRenderMeshBuffer()
            {
                if (m_System == null || m_QuadMesh == null)
                {
                    m_RenderMeshBuffer = Array.Empty<Mesh>();
                    m_RenderMeshCount = 0;
                    return;
                }

                if (m_RenderMode != VividParticleRenderMode.Mesh)
                {
                    if (m_RenderMeshBuffer.Length != 1)
                        m_RenderMeshBuffer = new Mesh[1];

                    m_RenderMeshBuffer[0] = m_QuadMesh;
                    m_RenderMeshCount = 1;
                    return;
                }

                int meshCount = Mathf.Max(1, m_System.rendererModule.meshCount);
                if (m_RenderMeshBuffer.Length != meshCount)
                    m_RenderMeshBuffer = new Mesh[meshCount];

                m_RenderMeshCount = m_System.rendererModule.GetMeshes(m_RenderMeshBuffer);
                if (m_RenderMeshCount <= 0)
                {
                    m_RenderMeshBuffer[0] = m_QuadMesh;
                    m_RenderMeshCount = 1;
                }
            }

            private void SetRendererInactive()
            {
                m_RendererInitialized = false;
                m_LastUploadedCount = 0;
                LastVisible = false;
                LastDrawCommandCount = 0;
                LastVisibleInstanceCount = 0;
                ResetCachedRenderBounds();
            }

            public Matrix4x4 GetParticleObjectToWorldMatrix(int particleIndex)
            {
                if (particleIndex < 0
                    || particleIndex >= activeCount
                    || !m_Storage.IsValidIndex(particleIndex)
                    || m_System == null)
                {
                    return Matrix4x4.identity;
                }

                Vector3 position = GetParticleWorldPosition(m_Storage.GetPosition(particleIndex));
                float size = GetParticleRenderSize(particleIndex);
                VividParticleRenderMode renderMode = m_System.rendererModule.renderMode;

                if (renderMode == VividParticleRenderMode.Stretch)
                    return GetStretchParticleMatrix(particleIndex, position, size);

                return Matrix4x4.TRS(position, GetParticleRenderRotation(particleIndex), Vector3.one * size);
            }

            public Color GetParticleRenderColor(int particleIndex)
            {
                if (particleIndex < 0
                    || particleIndex >= activeCount
                    || !m_Storage.IsValidIndex(particleIndex)
                    || m_System == null)
                {
                    return Color.clear;
                }

                float startLifetime = m_Storage.GetStartLifetime(particleIndex);
                float lifetimeRatio = startLifetime > 0.0f
                    ? Mathf.Clamp01(m_Storage.GetRemainingLifetime(particleIndex) / startLifetime)
                    : 0.0f;
                Color color = m_Storage.GetColor(particleIndex) * m_System.rendererModule.color;
                if (m_System.colorOverLifetime.enabled)
                    color *= m_System.colorOverLifetime.Evaluate(1.0f - lifetimeRatio);
                if (m_System.colorBySpeed.enabled)
                    color *= m_System.colorBySpeed.Evaluate(GetParticleSpeed(particleIndex));
                color.a *= lifetimeRatio;
                return color;
            }

            public float GetParticleStartLifetime(int particleIndex)
            {
                return (uint)particleIndex < (uint)activeCount
                    ? m_Storage.GetStartLifetime(particleIndex)
                    : 0.0f;
            }

            public Bounds GetWorldBounds()
            {
                EnsureCachedCullingBounds();
                return m_CachedWorldBounds;
            }

            private void CompletePendingBoundsJob()
            {
                s_RendererManager.CompletePendingBoundsUpdates();
                s_RendererManager.SyncCachedBoundsToState(this);
            }

            internal bool NeedsBoundsUpdate(int count)
            {
                count = Mathf.Clamp(count, 0, activeCount);
                return m_BoundsDirty
                    || !m_HasCachedWorldBounds
                    || !m_HasCachedBoundsTransform
                    || m_System == null
                    || m_CachedBoundsLocalToWorld != GetRendererLocalToWorldMatrix()
                    || m_CachedBoundsParticleCount != count;
            }

            internal void RefreshRendererDynamicBoundsData(
                ref ParticleRendererDynamicRecord dynamicRecord)
            {
                RefreshRendererDynamicBoundsData(
                    ref dynamicRecord,
                    Mathf.Clamp(activeCount, 0, m_Capacity),
                    GetRendererLocalToWorldMatrix());
            }

            internal void RefreshRendererDynamicBoundsData(
                ref ParticleRendererDynamicRecord dynamicRecord,
                int count,
                Matrix4x4 localToWorldMatrix)
            {
                RefreshRendererDynamicBoundsData(
                    ref dynamicRecord,
                    count,
                    localToWorldMatrix,
                    out _);
            }

            internal void RefreshRendererDynamicBoundsData(
                ref ParticleRendererDynamicRecord dynamicRecord,
                int count,
                Matrix4x4 localToWorldMatrix,
                out VividParticleEcsColumnView columnView)
            {
                columnView = default;
                if (m_System == null)
                {
                    dynamicRecord.ActiveCount = 0;
                    return;
                }

                float4x4 localToWorld = ToFloat4x4(localToWorldMatrix);
                int simulationSpace = (int)(m_HasCachedRenderIdentity
                    ? m_CachedRenderIdentity.SimulationSpace
                    : m_System.main.simulationSpace);
                if (!dynamicRecord.LocalToWorld.Equals(localToWorld)
                    || dynamicRecord.SimulationSpace != simulationSpace)
                {
                    MarkBoundsDirty();
                }

                dynamicRecord.ActiveCount = Mathf.Clamp(count, 0, m_Capacity);
                dynamicRecord.LocalToWorld = localToWorld;
                dynamicRecord.SimulationSpace = simulationSpace;
                RefreshRendererDynamicStorageData(ref dynamicRecord, out columnView);
            }

            internal unsafe void RefreshRendererDynamicStorageData(
                ref ParticleRendererDynamicRecord dynamicRecord)
            {
                RefreshRendererDynamicStorageData(ref dynamicRecord, out _);
            }

            internal unsafe void RefreshRendererDynamicStorageData(
                ref ParticleRendererDynamicRecord dynamicRecord,
                out VividParticleEcsColumnView columnView)
            {
                columnView = default;
                int previousStorageCapacity = dynamicRecord.StorageCapacity;
                float3* previousPositions = dynamicRecord.Positions;
                int* previousMeshIndices = dynamicRecord.MeshIndices;
                dynamicRecord.IsRenderable = 0;
                dynamicRecord.StorageCapacity = 0;
                dynamicRecord.Positions = null;
                dynamicRecord.MeshIndices = null;
                if (m_System == null
                    || !m_RendererActive
                    || !m_Storage.isCreated
                    || !m_Storage.TryGetColumnView(out columnView))
                {
                    return;
                }

                bool sourceDirty = m_RendererBoundsSourceDirty
                    || previousStorageCapacity != columnView.Capacity
                    || previousPositions != columnView.Positions
                    || previousMeshIndices != columnView.MeshIndices
                    || dynamicRecord.BoundsSource.Positions != columnView.Positions
                    || dynamicRecord.BoundsSource.Velocities != columnView.Velocities
                    || dynamicRecord.BoundsSource.AnimatedVelocities
                        != columnView.AnimatedVelocities
                    || dynamicRecord.BoundsSource.NoiseSizeMultipliers
                        != columnView.NoiseSizeMultipliers
                    || dynamicRecord.BoundsSource.Sizes != columnView.Sizes;
                dynamicRecord.IsRenderable = 1;
                dynamicRecord.StorageCapacity = Mathf.Max(0, columnView.Capacity);
                dynamicRecord.Positions = columnView.Positions;
                dynamicRecord.MeshIndices = columnView.MeshIndices;
                dynamicRecord.BoundsVersion = m_BoundsVersion;
                if (sourceDirty)
                {
                    dynamicRecord.BoundsSource = default;
                    ParticleRenderEntry renderIdentity = m_CachedRenderIdentity;
                    if (dynamicRecord.ActiveCount > 0
                        && TryCreateBoundsSource(
                            dynamicRecord.ActiveCount,
                            dynamicRecord.LocalToWorld,
                            dynamicRecord.SimulationSpace,
                            renderIdentity.RenderMode,
                            renderIdentity.Mesh,
                            renderIdentity.SizeScale,
                            renderIdentity.StretchLengthScale,
                            renderIdentity.StretchSpeedScale,
                            columnView,
                            out ParticleBoundsSource boundsSource))
                    {
                        dynamicRecord.BoundsSource = boundsSource;
                    }
                }
                else
                {
                    dynamicRecord.BoundsSource.ActiveCount = dynamicRecord.ActiveCount;
                    dynamicRecord.BoundsSource.LocalToWorld = dynamicRecord.LocalToWorld;
                    dynamicRecord.BoundsSource.SimulationSpace = dynamicRecord.SimulationSpace;
                }

                m_RendererBoundsDirty = false;
                m_RendererBoundsSourceDirty = false;
            }

            internal unsafe bool TryCreateCurrentBoundsSource(
                out ParticleBoundsSource source,
                out VividParticleRenderMode renderMode,
                out int count)
            {
                source = default;
                renderMode = VividParticleRenderMode.None;
                count = activeCount;
                if (m_System == null
                    || !m_System.isActiveAndEnabled
                    || !ParticleSystemState.CanRender(m_System.rendererModule)
                    || !m_Storage.isCreated)
                {
                    count = 0;
                    return false;
                }

                renderMode = m_System.rendererModule.renderMode;
                count = Mathf.Clamp(count, 0, Mathf.Max(0, m_System.main.maxParticles));
                return TryCreateBoundsSource(
                    count,
                    ToFloat4x4(GetRendererLocalToWorldMatrix()),
                    (int)m_System.main.simulationSpace,
                    renderMode,
                    m_System.rendererModule.renderMesh,
                    m_System.rendererModule.sizeScale,
                    m_System.rendererModule.stretchLengthScale,
                    m_System.rendererModule.stretchSpeedScale,
                    out source);
            }

            private unsafe bool TryCreateBoundsSource(
                int count,
                float4x4 localToWorld,
                int simulationSpace,
                VividParticleRenderMode renderMode,
                Mesh mesh,
                float sizeScale,
                float stretchLengthScale,
                float stretchSpeedScale,
                out ParticleBoundsSource source)
            {
                source = default;
                if (m_System == null || !m_Storage.isCreated)
                    return false;

                count = Mathf.Clamp(count, 0, activeCount);
                if (count <= 0 || !m_Storage.IsValidIndex(0))
                    return false;

                if (!m_Storage.TryGetColumnView(out VividParticleEcsColumnView columnView))
                    return false;

                return TryCreateBoundsSource(
                    count,
                    localToWorld,
                    simulationSpace,
                    renderMode,
                    mesh,
                    sizeScale,
                    stretchLengthScale,
                    stretchSpeedScale,
                    columnView,
                    out source);
            }

            private unsafe bool TryCreateBoundsSource(
                int count,
                float4x4 localToWorld,
                int simulationSpace,
                VividParticleRenderMode renderMode,
                Mesh mesh,
                float sizeScale,
                float stretchLengthScale,
                float stretchSpeedScale,
                VividParticleEcsColumnView columnView,
                out ParticleBoundsSource source)
            {
                source = default;
                if (!columnView.IsValid || count <= 0)
                    return false;

                float meshExtent = 0.0f;
                if (renderMode == VividParticleRenderMode.Mesh && mesh != null)
                    meshExtent = mesh.bounds.extents.magnitude;

                TryGetNativeRenderModuleConfig(
                    m_NativeSimulationConfigSlot,
                    out VividParticleNativeRenderModuleConfig* config);
                float sizeOverLifetimeMaxMultiplier = config != null
                    ? math.max(0.0f, config->SizeOverLifetimeMaxMultiplier)
                        * math.max(0.0f, config->SizeBySpeedMaxMultiplier)
                    : 1.0f;
                int animatedVelocityEnabled = config != null
                    && (config->VelocityOverLifetimeEnabled != 0
                        || config->InheritVelocityEnabled != 0
                        || config->NoiseEnabled != 0)
                        ? 1
                        : 0;

                source = new ParticleBoundsSource
                {
                    Positions = columnView.Positions,
                    Velocities = columnView.Velocities,
                    AnimatedVelocities = columnView.AnimatedVelocities,
                    NoiseSizeMultipliers = columnView.NoiseSizeMultipliers,
                    Sizes = columnView.Sizes,
                    ActiveCount = count,
                    LocalToWorld = localToWorld,
                    SimulationSpace = simulationSpace,
                    RenderMode = (int)renderMode,
                    SizeScale = sizeScale,
                    StretchLengthScale = stretchLengthScale,
                    StretchSpeedScale = stretchSpeedScale,
                    MeshExtent = meshExtent,
                    SizeOverLifetimeMaxMultiplier = sizeOverLifetimeMaxMultiplier,
                    AnimatedVelocityEnabled = animatedVelocityEnabled,
                };
                return true;
            }

            internal void ApplyCachedWorldBounds(ParticleBoundsData worldBounds, int count)
            {
                m_CachedWorldBounds = ToBounds(
                    worldBounds,
                    m_System != null ? m_System.transform.position : Vector3.zero);
                m_CachedBoundsParticleCount = Mathf.Clamp(count, 0, activeCount);
                m_HasCachedWorldBounds = true;
                CaptureCachedBoundsTransform();
                m_BoundsDirty = false;
            }

            internal void InvalidateRendererBoundsCache()
            {
                MarkBoundsDirty();
            }

            private void SetEmptyCachedRenderBounds(Vector3 center, int count)
            {
                m_CachedWorldBounds = new Bounds(center, Vector3.zero);
                m_CachedBoundsParticleCount = count;
                m_HasCachedWorldBounds = true;
                CaptureCachedBoundsTransform();
                m_BoundsDirty = false;
            }

            internal void SetEmptyCachedRenderBounds(int count)
            {
                SetEmptyCachedRenderBounds(m_System != null ? m_System.transform.position : Vector3.zero, count);
            }

            private void MarkBoundsDirty()
            {
                m_BoundsDirty = true;
                if (m_RendererBoundsDirty)
                    return;

                m_RendererBoundsDirty = true;
                m_BoundsVersion = m_BoundsVersion == int.MaxValue ? 1 : m_BoundsVersion + 1;
            }

            private static Bounds ToBounds(ParticleBoundsData bounds, Vector3 fallbackCenter)
            {
                if (bounds.IsValid == 0)
                    return new Bounds(fallbackCenter, Vector3.zero);

                var center = new Vector3(bounds.Center.x, bounds.Center.y, bounds.Center.z);
                var size = new Vector3(
                    Mathf.Max(0.0f, bounds.Extents.x) * 2.0f,
                    Mathf.Max(0.0f, bounds.Extents.y) * 2.0f,
                    Mathf.Max(0.0f, bounds.Extents.z) * 2.0f);
                return new Bounds(center, size);
            }

            private void ResetCachedRenderBounds()
            {
                CompletePendingBoundsJob();
                m_CachedWorldBounds = new Bounds(m_System != null ? m_System.transform.position : Vector3.zero, Vector3.zero);
                m_CachedBoundsParticleCount = -1;
                m_HasCachedWorldBounds = false;
                m_HasCachedBoundsTransform = false;
                MarkBoundsDirty();
            }

            internal bool IsVisibleInCullingContext(BatchCullingContext cullingContext)
            {
                return m_System != null
                    && m_System.isActiveAndEnabled
                    && ParticleSystemState.CanRender(m_System.rendererModule)
                    && activeCount > 0
                    && IsVisibleInCullingContext(m_HasCachedWorldBounds ? m_CachedWorldBounds : GetWorldBounds(), cullingContext);
            }

            private static bool IsVisibleInCullingContext(Bounds bounds, BatchCullingContext cullingContext)
            {
                NativeArray<Plane> planes = cullingContext.cullingPlanes;
                if (!planes.IsCreated || planes.Length == 0)
                    return true;

                var splits = cullingContext.cullingSplits;
                if (!splits.IsCreated || splits.Length == 0)
                    return IntersectsCullingPlanes(bounds, planes, 0, planes.Length);

                for (int splitIndex = 0; splitIndex < splits.Length; splitIndex++)
                {
                    var split = splits[splitIndex];
                    if (split.cullingPlaneCount <= 0)
                        return true;

                    if (IntersectsCullingPlanes(bounds, planes, split.cullingPlaneOffset, split.cullingPlaneCount))
                        return true;
                }

                return false;
            }

            private void EnsureCachedCullingBounds()
            {
                CompletePendingBoundsJob();

                int count = Mathf.Max(0, activeCount);
                if (!NeedsBoundsUpdate(count))
                    return;

                UpdateCachedRenderBoundsImmediate(count);
            }

            private unsafe void UpdateCachedRenderBoundsImmediate(int count)
            {
                if (m_System == null)
                {
                    SetEmptyCachedRenderBounds(Vector3.zero, 0);
                    return;
                }

                count = Mathf.Clamp(count, 0, activeCount);
                VividParticleRenderMode renderMode = m_System.rendererModule.renderMode;
                if (count <= 0
                    || !TryCreateBoundsSource(
                        count,
                        ToFloat4x4(m_System.transform.localToWorldMatrix),
                        (int)m_System.main.simulationSpace,
                        renderMode,
                        m_System.rendererModule.renderMesh,
                        m_System.rendererModule.sizeScale,
                        m_System.rendererModule.stretchLengthScale,
                        m_System.rendererModule.stretchSpeedScale,
                        out ParticleBoundsSource source))
                {
                    SetEmptyCachedRenderBounds(count);
                    return;
                }

                int pageCount = Mathf.Max(1, GetCullingRecordCount(count));

                float3 min = new(float.MaxValue, float.MaxValue, float.MaxValue);
                float3 max = new(float.MinValue, float.MinValue, float.MinValue);
                bool hasBounds = false;
                for (int pageIndex = 0; pageIndex < pageCount; pageIndex++)
                {
                    int pageStart = pageIndex * BillboardPageSize;
                    int pageCountForBounds = Mathf.Min(BillboardPageSize, count - pageStart);
                    ParticleBoundsData pageBounds = CalculateParticleBoundsPage(source, pageStart, pageCountForBounds);

                    if (pageBounds.IsValid == 0)
                        continue;

                    min = math.min(min, pageBounds.Center - pageBounds.Extents);
                    max = math.max(max, pageBounds.Center + pageBounds.Extents);
                    hasBounds = true;
                }

                m_CachedWorldBounds = hasBounds
                    ? ToBounds(CreateBoundsData(min, max), m_System.transform.position)
                    : new Bounds(m_System.transform.position, Vector3.zero);
                m_CachedBoundsParticleCount = count;
                m_HasCachedWorldBounds = true;
                CaptureCachedBoundsTransform();
                m_BoundsDirty = false;
            }

            private void CaptureCachedBoundsTransform()
            {
                if (m_System == null)
                {
                    m_HasCachedBoundsTransform = false;
                    return;
                }

                m_CachedBoundsLocalToWorld = GetRendererLocalToWorldMatrix();
                m_HasCachedBoundsTransform = true;
            }

            private bool RequiresAutomaticUpdate(VividParticleSystemFrameSnapshot snapshot, bool requireActive)
            {
                return (!requireActive || snapshot.IsActiveAndEnabled)
                    && !snapshot.IsPaused
                    && (snapshot.IsPlaying || (snapshot.StopEmitting && activeCount > 0));
            }

            private bool ScheduleSimulation(VividParticleSystemFrameSnapshot snapshot, bool allowEmission)
            {
                CompletePending();
                EnsureStorageCapacity(snapshot.MaxParticles);
                UpdateEmitterVelocity(snapshot);

                m_PendingSnapshot = snapshot;
                m_PendingAllowEmission = allowEmission;
                m_HasPendingSimulation = true;
                m_PendingFrame = Time.frameCount;

                return ScheduleIntegrateViaRegistry(snapshot);
            }

            private unsafe VividParticleExternalForcesJobConfig CreateExternalForcesJobConfig(
                VividParticleSystemFrameSnapshot snapshot)
            {
                if (m_System == null || !m_System.externalForces.enabled)
                    return default;

                if (!m_ExternalForceInfluenceIndices.IsCreated)
                {
                    m_ExternalForceInfluenceIndices = new NativeList<int>(
                        4,
                        Allocator.Persistent);
                    m_ExternalForcesInfluencesDirty = true;
                }

                int registryVersion = VividParticleForceFieldRegistry.version;
                if (m_ExternalForcesInfluencesDirty
                    || m_ExternalForcesRegistryVersion != registryVersion)
                {
                    VividParticleForceFieldRegistry.ResolveInfluences(
                        m_System.externalForces,
                        m_ExternalForceInfluenceIndices);
                    m_ExternalForcesRegistryVersion = registryVersion;
                    m_ExternalForcesInfluencesDirty = false;
                }

                bool includesWindZones = m_System.externalForces.influenceFilter
                    != VividParticleGameObjectFilter.List;
                int windZoneCount = includesWindZones
                    ? VividParticleWindZoneRegistry.count
                    : 0;
                if ((m_ExternalForceInfluenceIndices.Length <= 0 && windZoneCount <= 0)
                    || !TryGetNativeExternalForcesMultiplier(
                        m_NativeSimulationConfigSlot,
                        out float* multiplierLut))
                {
                    return default;
                }

                Matrix4x4 localToWorld = snapshot.LocalToWorldMatrix;
                return new VividParticleExternalForcesJobConfig
                {
                    Enabled = 1,
                    InfluenceCount = m_ExternalForceInfluenceIndices.Length,
                    ForceFieldCount = VividParticleForceFieldRegistry.count,
                    VectorFieldValueCount = VividParticleForceFieldRegistry.vectorFieldValueCount,
                    WindZoneCount = windZoneCount,
                    SimulationSpace = (int)snapshot.SimulationSpace,
                    TimeSinceLevelLoad = Time.timeSinceLevelLoad,
                    ParticleLocalToWorld = ToFloat4x4(localToWorld),
                    ParticleWorldToLocal = ToFloat4x4(localToWorld.inverse),
                    InfluenceIndices = m_ExternalForceInfluenceIndices.Length > 0
                        ? (int*)m_ExternalForceInfluenceIndices.GetUnsafeReadOnlyPtr()
                        : null,
                    ForceFields = VividParticleForceFieldRegistry.fields,
                    VectorFieldData = VividParticleForceFieldRegistry.vectorFieldData,
                    MultiplierLut = multiplierLut,
                    WindZones = includesWindZones ? VividParticleWindZoneRegistry.zones : null,
                };
            }

            private unsafe VividParticleCollisionJobConfig CreateCollisionJobConfig(
                VividParticleSystemFrameSnapshot snapshot)
            {
                ResetCollisionEvents();
                if (m_System == null
                    || !m_System.collision.enabled)
                {
                    return default;
                }

                int nativePlaneCount = 0;
                if (m_System.collision.type == VividParticleCollisionType.Planes)
                {
                    if (!m_CollisionPlanes.IsCreated)
                    {
                        m_CollisionPlanes = new NativeList<VividParticleNativeCollisionPlane>(
                            4,
                            Allocator.Persistent);
                    }

                    m_CollisionPlanes.Clear();
                    int planeCount = math.min(
                        m_System.collision.planeCount,
                        m_System.collision.maxCollisionShapes);
                    for (int planeIndex = 0; planeIndex < planeCount; planeIndex++)
                    {
                        Transform plane = m_System.collision.GetPlane(planeIndex);
                        if (plane == null || !plane.gameObject.activeInHierarchy)
                            continue;
                        Vector3 position = plane.position;
                        Vector3 normal = plane.up;
                        m_CollisionPlanes.Add(new VividParticleNativeCollisionPlane
                        {
                            EntityId = EntityId.ToULong(plane.GetEntityId()),
                            Position = new float3(position.x, position.y, position.z),
                            Normal = math.normalizesafe(
                                new float3(normal.x, normal.y, normal.z),
                                new float3(0.0f, 1.0f, 0.0f)),
                        });
                    }
                    nativePlaneCount = m_CollisionPlanes.Length;
                }

                int nativeColliderCount = m_System.collision.type == VividParticleCollisionType.World
                    ? VividParticleColliderRegistry.count
                    : 0;
                if (nativePlaneCount == 0 && nativeColliderCount == 0)
                    return default;

                Matrix4x4 localToWorld = snapshot.LocalToWorldMatrix;
                float minKillSpeed = math.max(0.0f, m_System.collision.minKillSpeed);
                float maxKillSpeed = math.max(minKillSpeed, m_System.collision.maxKillSpeed);
                bool capturesCollisionSubEmitters =
                    m_System.subEmitters.HasType(VividParticleSubEmitterType.Collision);
                bool sendsCollisionEvents = m_System.collision.sendCollisionMessages;
                bool capturesCollisionEvents = sendsCollisionEvents || capturesCollisionSubEmitters;
                if (capturesCollisionEvents)
                    EnsureCollisionEventCapacity();
                return new VividParticleCollisionJobConfig
                {
                    Enabled = 1,
                    PlaneCount = nativePlaneCount,
                    ColliderCount = nativeColliderCount,
                    MaxCollisionShapes = m_System.collision.maxCollisionShapes,
                    CollidesWith = m_System.collision.collidesWith.value,
                    EnableDynamicColliders = m_System.collision.enableDynamicColliders ? 1 : 0,
                    Quality = (int)m_System.collision.quality,
                    SimulationSpace = (int)snapshot.SimulationSpace,
                    Dampen = m_System.collision.dampen,
                    Bounce = m_System.collision.bounce,
                    LifetimeLoss = m_System.collision.lifetimeLoss,
                    MinKillSpeedSquared = minKillSpeed * minKillSpeed,
                    MaxKillSpeedSquared = maxKillSpeed * maxKillSpeed,
                    RadiusScale = m_System.collision.radiusScale,
                    SendCollisionEvents = sendsCollisionEvents ? 1 : 0,
                    CaptureSubEmitterEvents = capturesCollisionSubEmitters ? 1 : 0,
                    CollisionEventCapacity = capturesCollisionEvents && m_CollisionEvents.IsCreated
                        ? m_CollisionEvents.Length
                        : 0,
                    ParticleLocalToWorld = ToFloat4x4(localToWorld),
                    ParticleWorldToLocal = ToFloat4x4(localToWorld.inverse),
                    Planes = nativePlaneCount > 0
                        ? (VividParticleNativeCollisionPlane*)m_CollisionPlanes.GetUnsafeReadOnlyPtr()
                        : null,
                    Colliders = nativeColliderCount > 0
                        ? VividParticleColliderRegistry.colliders
                        : null,
                    CollisionEvents = capturesCollisionEvents && m_CollisionEvents.IsCreated
                        ? (VividParticleNativeCollisionEvent*)m_CollisionEvents.GetUnsafePtr()
                        : null,
                    CollisionEventCount = capturesCollisionEvents && m_CollisionEventCount.IsCreated
                        ? (int*)m_CollisionEventCount.GetUnsafePtr()
                        : null,
                };
            }

            private void ResetCollisionEvents()
            {
                if (m_CollisionEventCount.IsCreated)
                    m_CollisionEventCount[0] = 0;
            }

            private void EnsureCollisionEventCapacity()
            {
                int maxEventsPerParticle = math.clamp(m_System.collision.maxCollisionShapes, 1, 16);
                int requiredCapacity = math.max(1, activeCount * maxEventsPerParticle);
                if (!m_CollisionEvents.IsCreated || m_CollisionEvents.Length < requiredCapacity)
                {
                    if (m_CollisionEvents.IsCreated)
                        m_CollisionEvents.Dispose();
                    m_CollisionEvents = new NativeArray<VividParticleNativeCollisionEvent>(
                        requiredCapacity,
                        Allocator.Persistent,
                        NativeArrayOptions.UninitializedMemory);
                }
                if (!m_CollisionEventCount.IsCreated)
                    m_CollisionEventCount = new NativeArray<int>(1, Allocator.Persistent);
                m_CollisionEventCount[0] = 0;
            }

            public int CopyCollisionEvents(List<VividParticleCollisionEvent> destination)
            {
                if (!m_CollisionEvents.IsCreated || !m_CollisionEventCount.IsCreated)
                    return 0;
                int count = math.clamp(m_CollisionEventCount[0], 0, m_CollisionEvents.Length);
                if (destination.Capacity < count)
                    destination.Capacity = count;
                int copiedCount = 0;
                for (int eventIndex = 0; eventIndex < count; eventIndex++)
                {
                    VividParticleNativeCollisionEvent source = m_CollisionEvents[eventIndex];
                    if (source.IsUserEvent == 0)
                        continue;
                    destination.Add(new VividParticleCollisionEvent(
                        source.ParticleIndex,
                        ResolveCollisionComponent(source.ColliderEntityId),
                        new Vector3(source.Intersection.x, source.Intersection.y, source.Intersection.z),
                        new Vector3(source.Normal.x, source.Normal.y, source.Normal.z),
                        new Vector3(source.Velocity.x, source.Velocity.y, source.Velocity.z)));
                    copiedCount++;
                }
                return copiedCount;
            }

            private void DispatchCollisionMessages()
            {
                if (m_System == null
                    || !m_System.collision.sendCollisionMessages
                    || !m_CollisionEvents.IsCreated
                    || !m_CollisionEventCount.IsCreated)
                {
                    return;
                }
                int count = math.clamp(m_CollisionEventCount[0], 0, m_CollisionEvents.Length);
                m_CollisionMessageTargets.Clear();
                for (int eventIndex = 0; eventIndex < count; eventIndex++)
                {
                    ulong entityId = m_CollisionEvents[eventIndex].ColliderEntityId;
                    if (!m_CollisionMessageTargets.Add(entityId))
                        continue;
                    Component component = ResolveCollisionComponent(entityId);
                    if (component != null)
                    {
                        m_System.SendMessage(
                            "OnParticleCollision",
                            component.gameObject,
                            SendMessageOptions.DontRequireReceiver);
                    }
                }
            }

            private Component ResolveCollisionComponent(ulong entityId)
            {
                if (VividParticleColliderRegistry.TryGetCollider(entityId, out Collider collider))
                    return collider;
                if (m_System == null)
                    return null;
                for (int planeIndex = 0; planeIndex < m_System.collision.planeCount; planeIndex++)
                {
                    Transform plane = m_System.collision.GetPlane(planeIndex);
                    if (plane != null && EntityId.ToULong(plane.GetEntityId()) == entityId)
                        return plane;
                }
                return null;
            }

            private unsafe VividParticleTriggerJobConfig CreateTriggerJobConfig(
                VividParticleSystemFrameSnapshot snapshot)
            {
                ResetTriggerEvents();
                if (m_System == null || !m_System.trigger.enabled)
                    return default;
                m_Storage.EnsureTriggerStateColumn();
                if (!m_TriggerColliderIndices.IsCreated)
                {
                    m_TriggerColliderIndices = new NativeList<int>(
                        4,
                        Allocator.Persistent);
                    m_TriggerColliderListDirty = true;
                }
                int registryVersion = VividParticleColliderRegistry.version;
                if (m_TriggerColliderListDirty
                    || m_TriggerColliderRegistryVersion != registryVersion)
                {
                    VividParticleColliderRegistry.ResolveTriggerColliders(
                        m_System.trigger,
                        m_TriggerColliderIndices);
                    m_TriggerColliderRegistryVersion = registryVersion;
                    m_TriggerColliderListDirty = false;
                }
                if (m_TriggerColliderIndices.Length == 0)
                    return default;

                bool hasCallbacks = m_System.trigger.inside == VividParticleOverlapAction.Callback
                    || m_System.trigger.outside == VividParticleOverlapAction.Callback
                    || m_System.trigger.enter == VividParticleOverlapAction.Callback
                    || m_System.trigger.exit == VividParticleOverlapAction.Callback;
                bool capturesTriggerSubEmitters =
                    m_System.subEmitters.HasType(VividParticleSubEmitterType.Trigger);
                bool capturesEvents = hasCallbacks || capturesTriggerSubEmitters;
                if (capturesEvents)
                    EnsureTriggerEventCapacity();
                return new VividParticleTriggerJobConfig
                {
                    Enabled = 1,
                    ColliderCount = VividParticleColliderRegistry.count,
                    SelectedColliderCount = m_TriggerColliderIndices.Length,
                    InsideAction = (int)m_System.trigger.inside,
                    OutsideAction = (int)m_System.trigger.outside,
                    EnterAction = (int)m_System.trigger.enter,
                    ExitAction = (int)m_System.trigger.exit,
                    ColliderQueryMode = (int)m_System.trigger.colliderQueryMode,
                    SimulationSpace = (int)snapshot.SimulationSpace,
                    RadiusScale = m_System.trigger.radiusScale,
                    TriggerEventCapacity = capturesEvents && m_TriggerEvents.IsCreated
                        ? m_TriggerEvents.Length
                        : 0,
                    CaptureSubEmitterEvents = capturesTriggerSubEmitters ? 1 : 0,
                    ParticleLocalToWorld = ToFloat4x4(snapshot.LocalToWorldMatrix),
                    SelectedColliderIndices = (int*)m_TriggerColliderIndices.GetUnsafeReadOnlyPtr(),
                    Colliders = VividParticleColliderRegistry.colliders,
                    TriggerEvents = capturesEvents && m_TriggerEvents.IsCreated
                        ? (VividParticleNativeTriggerEvent*)m_TriggerEvents.GetUnsafePtr()
                        : null,
                    TriggerEventCount = capturesEvents && m_TriggerEventCount.IsCreated
                        ? (int*)m_TriggerEventCount.GetUnsafePtr()
                        : null,
                };
            }

            private void QueueCollisionAndTriggerSubEmitterEvents()
            {
                if (m_System == null || !m_System.subEmitters.enabled)
                    return;

                bool hasDeathEvents = m_Storage.deathEventCount > 0
                    && m_System.subEmitters.HasType(VividParticleSubEmitterType.Death);
                bool hasCollisionEvents = m_CollisionEvents.IsCreated
                    && m_CollisionEventCount.IsCreated
                    && m_CollisionEventCount[0] > 0
                    && m_System.subEmitters.HasType(VividParticleSubEmitterType.Collision);
                bool hasTriggerEvents = m_TriggerEvents.IsCreated
                    && m_TriggerEventCount.IsCreated
                    && m_TriggerEventCount[0] > 0
                    && m_System.subEmitters.HasType(VividParticleSubEmitterType.Trigger);
                m_SubEmitterEventsPending |= hasDeathEvents || hasCollisionEvents || hasTriggerEvents;
            }

            private void ResetTriggerEvents()
            {
                if (m_TriggerEventCount.IsCreated)
                    m_TriggerEventCount[0] = 0;
            }

            private void EnsureTriggerEventCapacity()
            {
                int eventsPerParticle = m_System.trigger.colliderQueryMode
                        == VividParticleColliderQueryMode.All
                    ? math.max(1, m_TriggerColliderIndices.IsCreated
                        ? m_TriggerColliderIndices.Length
                        : 1)
                    : 1;
                int requiredCapacity = (int)Math.Min(
                    int.MaxValue,
                    Math.Max(1L, (long)activeCount * eventsPerParticle));
                if (!m_TriggerEvents.IsCreated || m_TriggerEvents.Length < requiredCapacity)
                {
                    if (m_TriggerEvents.IsCreated)
                        m_TriggerEvents.Dispose();
                    m_TriggerEvents = new NativeArray<VividParticleNativeTriggerEvent>(
                        requiredCapacity,
                        Allocator.Persistent,
                        NativeArrayOptions.UninitializedMemory);
                }
                if (!m_TriggerEventCount.IsCreated)
                    m_TriggerEventCount = new NativeArray<int>(1, Allocator.Persistent);
                m_TriggerEventCount[0] = 0;
            }

            public int CopyTriggerEvents(
                VividParticleTriggerEventType eventType,
                List<VividParticleTriggerEvent> destination)
            {
                if (!m_TriggerEvents.IsCreated || !m_TriggerEventCount.IsCreated)
                    return 0;
                int count = math.clamp(m_TriggerEventCount[0], 0, m_TriggerEvents.Length);
                for (int eventIndex = 0; eventIndex < count; eventIndex++)
                {
                    VividParticleNativeTriggerEvent source = m_TriggerEvents[eventIndex];
                    if (source.IsCallback == 0 || source.EventType != (int)eventType)
                        continue;
                    VividParticleColliderRegistry.TryGetCollider(
                        source.ColliderEntityId,
                        out Collider collider);
                    destination.Add(new VividParticleTriggerEvent(
                        source.ParticleIndex,
                        collider,
                        (VividParticleTriggerEventType)source.EventType));
                }
                return destination.Count;
            }

            private void DispatchTriggerMessages()
            {
                if (m_System == null
                    || !m_TriggerEventCount.IsCreated
                    || m_TriggerEventCount[0] <= 0)
                {
                    return;
                }
                int count = math.clamp(m_TriggerEventCount[0], 0, m_TriggerEvents.Length);
                bool hasCallback = false;
                for (int eventIndex = 0; eventIndex < count; eventIndex++)
                {
                    if (m_TriggerEvents[eventIndex].IsCallback != 0)
                    {
                        hasCallback = true;
                        break;
                    }
                }
                if (!hasCallback)
                    return;
                m_System.SendMessage(
                    "OnParticleTrigger",
                    SendMessageOptions.DontRequireReceiver);
            }

            private unsafe bool ScheduleSimulationBatch(
                VividParticleSystemFrameSnapshot snapshot,
                bool allowEmission,
                float3 gravity,
                NativeList<VividParticleEcsIntegratePageWork> lineWorks,
                NativeList<VividParticleEcsIntegratePageDispatch> pageDispatches,
                NativeList<VividParticleEcsIntegratePageDispatchBuildWork> pageDispatchBuildWorks,
                NativeList<VividParticleEcsCompactWork> compactWorks)
            {
                EnsureStorageCapacity(
                    snapshot.MaxParticles,
                    completePendingBoundsWhenUnchanged: false);
                UpdateEmitterVelocity(snapshot);

                m_PendingSnapshot = snapshot;
                m_PendingAllowEmission = allowEmission;
                m_HasPendingSimulation = true;
                m_PendingFrame = Time.frameCount;
                m_PendingJob = default;
                m_HasPendingStandaloneJob = false;
                m_HasPendingJob = false;

                VividParticleModuleFlags enabledFlags =
                    m_Storage.simulationKernelSharedKey.EnabledFlags;
                if ((enabledFlags & IntegrationModuleFlags) == 0)
                {
                    ResetCollisionEvents();
                    ResetTriggerEvents();
                    if (m_Storage.AddIntegratePageWorks(
                        snapshot.DeltaTime,
                        new Vector3(gravity.x, gravity.y, gravity.z),
                        lineWorks,
                        pageDispatches,
                        pageDispatchBuildWorks,
                        compactWorks))
                    {
                        m_HasPendingJob = true;
                        ScheduledJobCount++;
                    }

                    LastScheduledFrame = Time.frameCount;
                    return true;
                }

                TryGetNativeRenderModuleConfig(
                    m_NativeSimulationConfigSlot,
                    out VividParticleNativeRenderModuleConfig* config);
                float3* velocityOverLifetimeLut = config != null
                    ? (float3*)config->VelocityOverLifetimeLut
                    : null;
                int velocityOverLifetimeEnabled = config != null
                    ? config->VelocityOverLifetimeEnabled
                    : 0;
                int velocityOverLifetimeSpace = config != null
                    ? config->VelocityOverLifetimeSpace
                    : 0;
                float3x3 velocityTransform = ResolveVelocityOverLifetimeTransform(
                    snapshot,
                    velocityOverLifetimeSpace);
                float* inheritVelocityLut = config != null
                    ? config->InheritVelocityLut
                    : null;
                int inheritVelocityEnabled = config != null
                    ? config->InheritVelocityEnabled
                    : 0;
                int inheritVelocityMode = config != null
                    ? config->InheritVelocityMode
                    : (int)VividParticleInheritVelocityMode.Initial;
                if (snapshot.SimulationSpace != VividParticleSystemSimulationSpace.World)
                    inheritVelocityEnabled = 0;
                float3* limitVelocityLut = config != null
                    ? (float3*)config->LimitVelocityLut
                    : null;
                float* limitVelocityDragLut = config != null
                    ? config->LimitVelocityDragLut
                    : null;
                int limitVelocityEnabled = config != null
                    ? config->LimitVelocityOverLifetimeEnabled
                    : 0;
                int limitVelocitySeparateAxes = config != null
                    ? config->LimitVelocitySeparateAxes
                    : 0;
                int limitVelocitySpace = config != null
                    ? config->LimitVelocitySpace
                    : 0;
                float limitVelocityDampen = config != null
                    ? config->LimitVelocityDampen
                    : 0.0f;
                int limitVelocityMultiplyDragByParticleSize = config != null
                    ? config->LimitVelocityMultiplyDragByParticleSize
                    : 0;
                int limitVelocityMultiplyDragByParticleVelocity = config != null
                    ? config->LimitVelocityMultiplyDragByParticleVelocity
                    : 0;
                float3x3 limitVelocityTransform = ResolveVelocityOverLifetimeTransform(
                    snapshot,
                    limitVelocitySpace);
                float3* rotationBySpeedLut = config != null
                    ? (float3*)config->RotationBySpeedLut
                    : null;
                int rotationBySpeedEnabled = config != null
                    ? config->RotationBySpeedEnabled
                    : 0;
                float2 rotationBySpeedRange = config != null
                    ? config->RotationBySpeedRange
                    : new float2(0.0f, 1.0f);
                float3* noiseStrengthLut = config != null
                    ? (float3*)config->NoiseStrengthLut
                    : null;
                float* noiseScrollSpeedLut = config != null
                    ? config->NoiseScrollSpeedLut
                    : null;
                float3* noiseRemapLut = config != null
                    ? (float3*)config->NoiseRemapLut
                    : null;
                float* noisePositionAmountLut = config != null
                    ? config->NoisePositionAmountLut
                    : null;
                float* noiseRotationAmountLut = config != null
                    ? config->NoiseRotationAmountLut
                    : null;
                float* noiseSizeAmountLut = config != null
                    ? config->NoiseSizeAmountLut
                    : null;
                int noiseEnabled = config != null ? config->NoiseEnabled : 0;
                int noiseQuality = config != null
                    ? math.clamp(
                        config->NoiseQuality,
                        (int)VividParticleNoiseQuality.High,
                        (int)VividParticleNoiseQuality.Low)
                    : (int)VividParticleNoiseQuality.High;
                int noiseRemapEnabled = config != null ? config->NoiseRemapEnabled : 0;
                float noiseFrequency = config != null
                    ? math.max(0.0f, config->NoiseFrequency)
                    : 0.0f;
                int noiseDamping = config != null ? config->NoiseDamping : 0;
                int noiseOctaveCount = config != null
                    ? math.clamp(config->NoiseOctaveCount, 1, 4)
                    : 1;
                float noiseOctaveMultiplier = config != null
                    ? math.saturate(config->NoiseOctaveMultiplier)
                    : 0.5f;
                float noiseOctaveScale = config != null
                    ? math.max(1.0f, config->NoiseOctaveScale)
                    : 2.0f;

                if (m_Storage.AddIntegratePageWorks(
                    snapshot.DeltaTime,
                    new Vector3(gravity.x, gravity.y, gravity.z),
                    CreateCollisionJobConfig(snapshot),
                    CreateTriggerJobConfig(snapshot),
                    CreateExternalForcesJobConfig(snapshot),
                    velocityOverLifetimeLut,
                    velocityOverLifetimeEnabled,
                    velocityTransform,
                    inheritVelocityLut,
                    inheritVelocityEnabled,
                    inheritVelocityMode,
                    ToFloat3(m_EmitterVelocity),
                    limitVelocityLut,
                    limitVelocityDragLut,
                    limitVelocityEnabled,
                    limitVelocitySeparateAxes,
                    limitVelocityDampen,
                    limitVelocityMultiplyDragByParticleSize,
                    limitVelocityMultiplyDragByParticleVelocity,
                    limitVelocityTransform,
                    rotationBySpeedLut,
                    rotationBySpeedEnabled,
                    rotationBySpeedRange,
                    noiseStrengthLut,
                    noiseScrollSpeedLut,
                    noiseRemapLut,
                    noisePositionAmountLut,
                    noiseRotationAmountLut,
                    noiseSizeAmountLut,
                    noiseEnabled,
                    noiseQuality,
                    noiseRemapEnabled,
                    noiseFrequency,
                    noiseDamping,
                    noiseOctaveCount,
                    noiseOctaveMultiplier,
                    noiseOctaveScale,
                    lineWorks,
                    pageDispatches,
                    pageDispatchBuildWorks,
                    compactWorks))
                {
                    m_HasPendingJob = true;
                    ScheduledJobCount++;
                    LastScheduledFrame = Time.frameCount;
                }
                else
                {
                    LastScheduledFrame = Time.frameCount;
                }

                return true;
            }

            internal bool CanScheduleIntegrateJob(VividParticleSystemFrameSnapshot snapshot)
            {
                return m_Storage.isCreated && activeCount > 0 && snapshot.DeltaTime > 0.0f;
            }

            internal unsafe JobHandle ScheduleIntegrateJob(
                VividParticleSystemFrameSnapshot snapshot,
                JobHandle dependency)
            {
                TryGetNativeLifetimeModuleData(
                    m_NativeSimulationConfigSlot,
                    out _,
                    out _,
                    out _,
                    out float3* velocityOverLifetimeLut,
                    out _,
                    out _,
                    out _,
                    out int velocityOverLifetimeEnabled,
                    out int velocityOverLifetimeSpace,
                    out _);
                float3x3 velocityTransform = ResolveVelocityOverLifetimeTransform(
                    snapshot,
                    velocityOverLifetimeSpace);
                TryGetNativeInheritVelocityData(
                    m_NativeSimulationConfigSlot,
                    out float* inheritVelocityLut,
                    out int inheritVelocityEnabled,
                    out int inheritVelocityMode);
                if (snapshot.SimulationSpace != VividParticleSystemSimulationSpace.World)
                    inheritVelocityEnabled = 0;
                TryGetNativeLimitVelocityData(
                    m_NativeSimulationConfigSlot,
                    out float3* limitVelocityLut,
                    out float* limitVelocityDragLut,
                    out int limitVelocityEnabled,
                    out int limitVelocitySeparateAxes,
                    out int limitVelocitySpace,
                    out float limitVelocityDampen,
                    out int limitVelocityMultiplyDragByParticleSize,
                    out int limitVelocityMultiplyDragByParticleVelocity);
                float3x3 limitVelocityTransform = ResolveVelocityOverLifetimeTransform(
                    snapshot,
                    limitVelocitySpace);
                TryGetNativeRotationBySpeedData(
                    m_NativeSimulationConfigSlot,
                    out float3* rotationBySpeedLut,
                    out int rotationBySpeedEnabled,
                    out float2 rotationBySpeedRange);
                TryGetNativeNoiseData(
                    m_NativeSimulationConfigSlot,
                    out float3* noiseStrengthLut,
                    out float* noiseScrollSpeedLut,
                    out float3* noiseRemapLut,
                    out float* noisePositionAmountLut,
                    out float* noiseRotationAmountLut,
                    out float* noiseSizeAmountLut,
                    out _,
                    out int noiseEnabled,
                    out int noiseQuality,
                    out int noiseRemapEnabled,
                    out float noiseFrequency,
                    out int noiseDamping,
                    out int noiseOctaveCount,
                    out float noiseOctaveMultiplier,
                    out float noiseOctaveScale);
                if (!m_Storage.ScheduleIntegrate(
                    snapshot.DeltaTime,
                    ResolveSimulationAcceleration(snapshot),
                    CreateCollisionJobConfig(snapshot),
                    CreateTriggerJobConfig(snapshot),
                    CreateExternalForcesJobConfig(snapshot),
                    velocityOverLifetimeLut,
                    velocityOverLifetimeEnabled,
                    velocityTransform,
                    inheritVelocityLut,
                    inheritVelocityEnabled,
                    inheritVelocityMode,
                    ToFloat3(m_EmitterVelocity),
                    limitVelocityLut,
                    limitVelocityDragLut,
                    limitVelocityEnabled,
                    limitVelocitySeparateAxes,
                    limitVelocityDampen,
                    limitVelocityMultiplyDragByParticleSize,
                    limitVelocityMultiplyDragByParticleVelocity,
                    limitVelocityTransform,
                    rotationBySpeedLut,
                    rotationBySpeedEnabled,
                    rotationBySpeedRange,
                    noiseStrengthLut,
                    noiseScrollSpeedLut,
                    noiseRemapLut,
                    noisePositionAmountLut,
                    noiseRotationAmountLut,
                    noiseSizeAmountLut,
                    noiseEnabled,
                    noiseQuality,
                    noiseRemapEnabled,
                    noiseFrequency,
                    noiseDamping,
                    noiseOctaveCount,
                    noiseOctaveMultiplier,
                    noiseOctaveScale,
                    dependency,
                    out JobHandle handle))
                {
                    return dependency;
                }

                m_HasPendingJob = true;
                m_HasPendingStandaloneJob = true;
                ScheduledJobCount++;
                LastScheduledFrame = Time.frameCount;
                return handle;
            }

            private static float3x3 ResolveVelocityOverLifetimeTransform(
                VividParticleSystemFrameSnapshot snapshot,
                int velocityOverLifetimeSpace)
            {
                bool particlesUseWorldSpace = snapshot.SimulationSpace
                    == VividParticleSystemSimulationSpace.World;
                bool velocityUsesWorldSpace = velocityOverLifetimeSpace
                    == (int)VividParticleForceSpace.World;
                if (particlesUseWorldSpace == velocityUsesWorldSpace)
                    return float3x3.identity;

                quaternion rotation = new(
                    snapshot.WorldRotation.x,
                    snapshot.WorldRotation.y,
                    snapshot.WorldRotation.z,
                    snapshot.WorldRotation.w);
                return new float3x3(
                    particlesUseWorldSpace ? rotation : math.inverse(rotation));
            }

            private bool ScheduleIntegrateViaRegistry(VividParticleSystemFrameSnapshot snapshot)
            {
                m_PendingJob = default;
                m_HasPendingJob = false;
                m_HasPendingStandaloneJob = false;

                var context = new ParticleSimulationJobContext(this, snapshot);
                JobHandle scheduledHandle = s_SimulationJobRegistry.ScheduleEnabled(
                    context,
                    context.EnabledModuleFlags);
                if (!m_HasPendingJob)
                {
                    LastScheduledFrame = Time.frameCount;
                    return false;
                }

                m_PendingJob = scheduledHandle;
                m_HasPendingStandaloneJob = true;
                return true;
            }

            private float ResolveDeltaTime(float? deltaTimeOverride)
            {
                if (deltaTimeOverride.HasValue)
                    return Mathf.Max(0.0f, deltaTimeOverride.Value);

                if (Application.isPlaying)
                    return Mathf.Max(0.0f, Time.deltaTime);

#if UNITY_EDITOR
                double currentTime = EditorApplication.timeSinceStartup;
                if (m_LastEditorUpdateTime <= 0.0)
                {
                    m_LastEditorUpdateTime = currentTime;
                    return 0.0f;
                }

                float deltaTime = (float)(currentTime - m_LastEditorUpdateTime);
                m_LastEditorUpdateTime = currentTime;
                return Mathf.Clamp(deltaTime, 0.0f, MaximumEditorSimulationStep);
#else
                return 0.0f;
#endif
            }

            private void EnsureStorageCapacity(
                int maxParticles,
                bool completePendingBoundsWhenUnchanged = true)
            {
                maxParticles = Mathf.Max(1, maxParticles);
                if (m_EnsuredStorageMaxParticles == maxParticles
                    && m_Storage.maxParticles == maxParticles)
                {
                    if (completePendingBoundsWhenUnchanged)
                        CompletePendingBoundsJob();
                    return;
                }

                CompletePendingBoundsJob();
                m_Storage.EnsureCapacity(maxParticles);
                m_EnsuredStorageMaxParticles = m_Storage.maxParticles;
                MarkBoundsDirty();
            }

            private static bool IsSelectedForEditorOutline(VividParticleSystem system)
            {
#if UNITY_EDITOR
                if (!s_EditorSelectionCacheInitialized)
                    RefreshEditorSelectionIdCache();

                return system != null
                    && system.gameObject != null
                    && (s_EditorSelectedEntityIds.Contains(EntityId.ToULong(system.gameObject.GetEntityId()))
                        || s_EditorSelectedEntityIds.Contains(EntityId.ToULong(system.GetEntityId())));
#else
                return false;
#endif
            }

            private void EnsureRandom(VividParticleSystemFrameSnapshot snapshot)
            {
                m_Random ??= CreateRandom(snapshot);
            }

            private void EnsureAutomaticRandomState(VividParticleSystemFrameSnapshot snapshot)
            {
                if (m_AutomaticRandomState != 0u)
                    return;

                m_AutomaticRandomState = CreateAutomaticRandomState(snapshot);
            }

            private void ResetRandom(VividParticleSystemFrameSnapshot snapshot)
            {
                m_Random = CreateRandom(snapshot);
                m_AutomaticRandomState = CreateAutomaticRandomState(snapshot);
            }

            private static uint CreateAutomaticRandomState(VividParticleSystemFrameSnapshot snapshot)
            {
                uint seed = snapshot.UseAutoRandomSeed
                    ? unchecked((uint)Environment.TickCount ^ (uint)snapshot.EntityHash)
                    : snapshot.RandomSeed;
                seed ^= unchecked((uint)snapshot.EntityHash * 16777619u);
                return seed == 0u ? 1u : seed;
            }

            private static System.Random CreateRandom(VividParticleSystemFrameSnapshot snapshot)
            {
                uint seed = snapshot.UseAutoRandomSeed
                    ? unchecked((uint)Environment.TickCount ^ (uint)snapshot.EntityHash)
                    : snapshot.RandomSeed;
                return new System.Random(unchecked((int)seed));
            }

            private void AdvanceEmission(VividParticleSystemFrameSnapshot snapshot, bool allowEmission)
            {
                AdvanceEmission(snapshot, allowEmission, default);
            }

            private void AdvanceEmission(
                VividParticleSystemFrameSnapshot snapshot,
                bool allowEmission,
                NativeList<VividParticleEcsInitializeParticlesWork> initializeWorks)
            {
                float remaining = snapshot.DeltaTime;
                float duration = snapshot.Duration;

                while (remaining > MinimumSimulationStep)
                {
                    float segmentEnd = Mathf.Min(duration, m_Time + remaining);
                    float segmentDelta = Mathf.Max(0.0f, segmentEnd - m_Time);

                    if (allowEmission && snapshot.EmissionEnabled && segmentDelta > 0.0f)
                        EmitForTimeRange(snapshot, m_Time, segmentEnd, segmentDelta, initializeWorks);

                    remaining -= segmentDelta;
                    m_Time = segmentEnd;

                    if (m_Time < duration)
                        break;

                    if (!snapshot.Loop)
                    {
                        m_Time = duration;
                        break;
                    }

                    m_Time = 0.0f;
                    ResetBurstState(snapshot.Bursts);

                    if (segmentDelta <= 0.0f)
                        break;
                }
            }

            private void EmitForTimeRange(
                VividParticleSystemFrameSnapshot snapshot,
                float startTime,
                float endTime,
                float deltaTime,
                NativeList<VividParticleEcsInitializeParticlesWork> initializeWorks)
            {
                m_EmissionAccumulator += snapshot.RateOverTime * deltaTime;
                float nearestWholeCount = Mathf.Round(m_EmissionAccumulator);
                int continuousCount = Mathf.Abs(m_EmissionAccumulator - nearestWholeCount)
                    <= EmissionAccumulatorTolerance
                        ? Mathf.Max(0, Mathf.RoundToInt(nearestWholeCount))
                        : Mathf.FloorToInt(m_EmissionAccumulator);
                if (continuousCount > 0)
                {
                    m_EmissionAccumulator = Mathf.Max(0.0f, m_EmissionAccumulator - continuousCount);
                    Emit(continuousCount, snapshot, initializeWorks);
                }

                VividParticleBurst[] bursts = snapshot.Bursts;
                if (bursts == null || bursts.Length == 0)
                    return;

                EnsureBurstState(bursts);
                for (int index = 0; index < bursts.Length; index++)
                {
                    if (IsBurstTriggered(index))
                        continue;

                    VividParticleBurst burst = bursts[index];
                    if (burst.time < startTime || burst.time > endTime)
                        continue;

                    SetBurstTriggered(index);
                    Emit(burst.count, snapshot, initializeWorks);
                }
            }

            private bool IsBurstTriggered(int index)
            {
                return m_BurstStateCount <= 64
                    ? (m_BurstTriggeredMask & (1UL << index)) != 0UL
                    : m_BurstTriggered[index];
            }

            private void SetBurstTriggered(int index)
            {
                if (m_BurstStateCount <= 64)
                    m_BurstTriggeredMask |= 1UL << index;
                else
                    m_BurstTriggered[index] = true;
            }

            private uint NextRandomSeed(VividParticleSystemFrameSnapshot snapshot)
            {
                EnsureRandom(snapshot);
                uint value = unchecked((uint)m_Random.Next(1, int.MaxValue));
                value ^= unchecked((uint)snapshot.EntityHash * 16777619u);
                return value == 0u ? 1u : value;
            }

            private void SpawnParticle(VividParticleSystemFrameSnapshot snapshot)
            {
                SampleShape(snapshot, m_Random, out Vector3 localPosition, out Vector3 localDirection);
                localDirection = localDirection.sqrMagnitude > 0.000001f
                    ? localDirection.normalized
                    : Vector3.forward;

                Vector3 position = localPosition;
                Vector3 velocity = localDirection * snapshot.StartSpeed;
                if (snapshot.SimulationSpace == VividParticleSystemSimulationSpace.World)
                {
                    position = snapshot.LocalToWorldMatrix.MultiplyPoint3x4(localPosition);
                    velocity = (snapshot.WorldRotation * localDirection).normalized * snapshot.StartSpeed;
                }

                float startLifetime = snapshot.StartLifetime;
                VividParticleLifetimeByEmitterSpeedModule lifetimeByEmitterSpeed =
                    m_System?.lifetimeByEmitterSpeed;
                if (lifetimeByEmitterSpeed != null)
                {
                    startLifetime *= lifetimeByEmitterSpeed.EvaluateMultiplier(m_EmitterVelocity.magnitude);
                    startLifetime = Mathf.Max(0.0f, startLifetime);
                }

                uint particleSeed = NextRandomSeed(snapshot);
                m_Storage.Add(
                    position,
                    velocity,
                    startLifetime,
                    startLifetime,
                    snapshot.StartSize,
                    snapshot.StartColor,
                    ResolveParticleMeshIndex(snapshot, particleSeed),
                    m_EmitterVelocity);
            }

            internal bool QueueBirthRange(int startIndex, int count, int depth = 0)
            {
                if (count <= 0
                    || m_System == null
                    || !m_System.subEmitters.HasType(VividParticleSubEmitterType.Birth))
                {
                    return false;
                }

                m_PendingBirthRanges.Add(new VividParticleSubEmitterBirthRange(
                    startIndex,
                    count,
                    depth));
                m_SubEmitterEventsPending = true;
                return true;
            }

            internal void FlushPendingSubEmitterEvents()
            {
                AppendPendingSubEmitterProducerWorks();
                RunSubEmitterCommandProducer();
            }

            internal unsafe void AppendPendingSubEmitterProducerWorks()
            {
                if (!m_SubEmitterEventsPending)
                    return;

                m_SubEmitterEventsPending = false;
                if (!EnsureSubEmitterBindings())
                {
                    CompleteSubEmitterProducerRead();
                    return;
                }

                NativeArray<VividParticleSubEmitterBinding> bindings = m_SubEmitterBindings.AsArray();
                var bindingPointer = (VividParticleSubEmitterBinding*)bindings.GetUnsafeReadOnlyPtr();
                Matrix4x4 localToWorldMatrix = m_System.transform.localToWorldMatrix;
                float4x4 localToWorld = ToFloat4x4(localToWorldMatrix);
                int simulationSpace = (int)m_System.main.simulationSpace;
                bool hasWork = false;

                int2 birthBindingRange = GetSubEmitterBindingRange(VividParticleSubEmitterType.Birth);
                if (birthBindingRange.y > 0
                    && m_PendingBirthRanges.Count > 0
                    && m_Storage.TryGetColumnView(out VividParticleEcsColumnView columns))
                {
                    for (int rangeIndex = 0; rangeIndex < m_PendingBirthRanges.Count; rangeIndex++)
                    {
                        VividParticleSubEmitterBirthRange range = m_PendingBirthRanges[rangeIndex];
                        int start = math.clamp(range.StartIndex, 0, activeCount);
                        int count = math.clamp(range.Count, 0, activeCount - start);
                        if (count <= 0)
                            continue;

                        hasWork |= TryAppendSubEmitterEventWork(
                            this,
                            new VividParticleSubEmitterEventWork
                            {
                                Bindings = bindingPointer + birthBindingRange.x,
                                BindingCount = birthBindingRange.y,
                                Source = (int)VividParticleSubEmitterEventSource.ParticleColumns,
                                StartIndex = start,
                                EventCount = count,
                                Depth = range.Depth,
                                SimulationSpace = simulationSpace,
                                LocalToWorld = localToWorld,
                                Positions = columns.Positions,
                                Velocities = columns.Velocities,
                                AnimatedVelocities = columns.AnimatedVelocities,
                                Rotations = columns.AccumulatedRotations,
                                Colors = columns.Colors,
                                StartLifetimes = columns.StartLifetimes,
                                RemainingLifetimes = columns.RemainingLifetimes,
                                Sizes = columns.Sizes,
                                RandomSeeds = columns.RandomSeeds,
                            });
                    }
                }

                NativeArray<VividParticleSubEmitterParticleData> deathEvents = m_Storage.deathEvents;
                int2 deathBindingRange = GetSubEmitterBindingRange(VividParticleSubEmitterType.Death);
                if (deathBindingRange.y > 0
                    && deathEvents.IsCreated
                    && deathEvents.Length > 0)
                {
                    hasWork |= TryAppendSubEmitterEventWork(
                        this,
                        new VividParticleSubEmitterEventWork
                        {
                            Bindings = bindingPointer + deathBindingRange.x,
                            BindingCount = deathBindingRange.y,
                            Source = (int)VividParticleSubEmitterEventSource.ParticleData,
                            EventCount = deathEvents.Length,
                            SimulationSpace = simulationSpace,
                            LocalToWorld = localToWorld,
                            ParticleData = (VividParticleSubEmitterParticleData*)deathEvents.GetUnsafeReadOnlyPtr(),
                        });
                }

                int collisionCount = m_CollisionEvents.IsCreated && m_CollisionEventCount.IsCreated
                    ? math.clamp(m_CollisionEventCount[0], 0, m_CollisionEvents.Length)
                    : 0;
                int2 collisionBindingRange = GetSubEmitterBindingRange(VividParticleSubEmitterType.Collision);
                if (collisionBindingRange.y > 0
                    && collisionCount > 0)
                {
                    hasWork |= TryAppendSubEmitterEventWork(
                        this,
                        new VividParticleSubEmitterEventWork
                        {
                            Bindings = bindingPointer + collisionBindingRange.x,
                            BindingCount = collisionBindingRange.y,
                            Source = (int)VividParticleSubEmitterEventSource.CollisionEvents,
                            EventCount = collisionCount,
                            CollisionEvents = (VividParticleNativeCollisionEvent*)m_CollisionEvents.GetUnsafeReadOnlyPtr(),
                        });
                }

                int triggerCount = m_TriggerEvents.IsCreated && m_TriggerEventCount.IsCreated
                    ? math.clamp(m_TriggerEventCount[0], 0, m_TriggerEvents.Length)
                    : 0;
                int2 triggerBindingRange = GetSubEmitterBindingRange(VividParticleSubEmitterType.Trigger);
                if (triggerBindingRange.y > 0
                    && triggerCount > 0)
                {
                    hasWork |= TryAppendSubEmitterEventWork(
                        this,
                        new VividParticleSubEmitterEventWork
                        {
                            Bindings = bindingPointer + triggerBindingRange.x,
                            BindingCount = triggerBindingRange.y,
                            Source = (int)VividParticleSubEmitterEventSource.TriggerEvents,
                            EventCount = triggerCount,
                            TriggerEvents = (VividParticleNativeTriggerEvent*)m_TriggerEvents.GetUnsafeReadOnlyPtr(),
                        });
                }

                if (!hasWork)
                    CompleteSubEmitterProducerRead();
            }

            private bool EnsureSubEmitterBindings()
            {
                if (m_System == null || !m_System.subEmitters.enabled)
                    return false;

                if (!m_SubEmitterBindingsDirty && m_SubEmitterBindings.IsCreated)
                {
                    bool valid = true;
                    for (int index = 0; index < m_SubEmitterBindings.Length; index++)
                    {
                        if (!TryResolveParticleState(m_SubEmitterBindings[index].Target, out _))
                        {
                            valid = false;
                            break;
                        }
                    }
                    if (valid)
                    {
                        m_SubEmitterBindingCacheHitCount++;
                        return m_SubEmitterBindings.Length > 0;
                    }
                }

                if (!m_SubEmitterBindings.IsCreated)
                {
                    m_SubEmitterBindings = new NativeList<VividParticleSubEmitterBinding>(
                        4,
                        Allocator.Persistent);
                }
                m_SubEmitterBindings.Clear();
                ClearSubEmitterBindingRanges();
                VividParticleSubEmittersModule module = m_System.subEmitters;
                for (int typeIndex = (int)VividParticleSubEmitterType.Birth;
                     typeIndex <= (int)VividParticleSubEmitterType.Manual;
                     typeIndex++)
                {
                    int rangeStart = m_SubEmitterBindings.Length;
                    for (int entryIndex = 0; entryIndex < module.subEmittersCount; entryIndex++)
                    {
                        VividParticleSubEmitter entry = module.GetEntryUnchecked(entryIndex);
                        if ((int)entry.type != typeIndex
                            || entry.system == null
                            || !s_States.TryGetValue(
                                entry.system,
                                out ParticleSystemState targetState))
                        {
                            continue;
                        }

                        m_SubEmitterBindings.Add(new VividParticleSubEmitterBinding
                        {
                            Target = targetState.systemHandle,
                            Properties = entry.properties,
                            Probability = entry.emitProbability,
                            EntryIndex = entryIndex,
                        });
                    }

                    SetSubEmitterBindingRange(
                        (VividParticleSubEmitterType)typeIndex,
                        new int2(rangeStart, m_SubEmitterBindings.Length - rangeStart));
                }
                m_SubEmitterBindingsDirty = false;
                m_SubEmitterBindingRebuildCount++;
                return m_SubEmitterBindings.Length > 0;
            }

            private int2 GetSubEmitterBindingRange(VividParticleSubEmitterType type)
            {
                return type switch
                {
                    VividParticleSubEmitterType.Birth => m_BirthSubEmitterBindingRange,
                    VividParticleSubEmitterType.Collision => m_CollisionSubEmitterBindingRange,
                    VividParticleSubEmitterType.Death => m_DeathSubEmitterBindingRange,
                    VividParticleSubEmitterType.Trigger => m_TriggerSubEmitterBindingRange,
                    VividParticleSubEmitterType.Manual => m_ManualSubEmitterBindingRange,
                    _ => default,
                };
            }

            private void SetSubEmitterBindingRange(VividParticleSubEmitterType type, int2 range)
            {
                switch (type)
                {
                    case VividParticleSubEmitterType.Birth:
                        m_BirthSubEmitterBindingRange = range;
                        break;
                    case VividParticleSubEmitterType.Collision:
                        m_CollisionSubEmitterBindingRange = range;
                        break;
                    case VividParticleSubEmitterType.Death:
                        m_DeathSubEmitterBindingRange = range;
                        break;
                    case VividParticleSubEmitterType.Trigger:
                        m_TriggerSubEmitterBindingRange = range;
                        break;
                    case VividParticleSubEmitterType.Manual:
                        m_ManualSubEmitterBindingRange = range;
                        break;
                }
            }

            private void ClearSubEmitterBindingRanges()
            {
                m_BirthSubEmitterBindingRange = default;
                m_CollisionSubEmitterBindingRange = default;
                m_DeathSubEmitterBindingRange = default;
                m_TriggerSubEmitterBindingRange = default;
                m_ManualSubEmitterBindingRange = default;
            }

            internal void CompleteSubEmitterProducerRead()
            {
                m_PendingBirthRanges.Clear();
                m_Storage.ClearDeathEvents();
            }

            internal unsafe int ReserveSubEmitterBatch(
                NativeArray<VividParticleSubEmitterCommand> commands,
                int commandStart,
                int commandCount,
                NativeList<VividParticleSubEmitterInitializeWork> initializeWorks,
                out int firstIndex)
            {
                firstIndex = activeCount;
                if (m_System == null
                    || !m_System.isActiveAndEnabled
                    || !commands.IsCreated
                    || commandStart < 0
                    || commandCount <= 0
                    || commandStart + commandCount > commands.Length
                    || !initializeWorks.IsCreated)
                {
                    return 0;
                }

                VividParticleSystemFrameSnapshot snapshot = CaptureFrameSnapshot(0.0f);
                EnsureStorageCapacity(snapshot.MaxParticles);
                int requestedCount = math.min(
                    commandCount,
                    math.max(0, snapshot.MaxParticles - activeCount));
                if (requestedCount <= 0)
                    return 0;

                EnsureRandom(snapshot);
                if (!m_Storage.TryCreateInitializeParticlesTemplate(
                        snapshot,
                        NextRandomSeed(snapshot),
                        m_EmitterVelocity,
                        out VividParticleEcsInitializeParticlesWork initializeWork,
                        out _))
                {
                    return 0;
                }

                int reservedCount = m_Storage.ReserveParticleRange(requestedCount, out firstIndex);
                if (reservedCount <= 0)
                    return 0;

                initializeWork.StartIndex = firstIndex;
                initializeWork.Count = reservedCount;
                Quaternion rotation = m_System.transform.rotation;
                quaternion worldRotation = new(rotation.x, rotation.y, rotation.z, rotation.w);
                initializeWorks.Add(new VividParticleSubEmitterInitializeWork
                {
                    InitializeWork = initializeWork,
                    Commands = (VividParticleSubEmitterCommand*)commands.GetUnsafeReadOnlyPtr()
                        + commandStart,
                    WorldToLocalMatrix = ToFloat4x4(m_System.transform.worldToLocalMatrix),
                    WorldRotation = worldRotation,
                    InverseWorldRotation = math.inverse(worldRotation),
                });

                m_SubEmitterDriven = true;
                MarkInstanceRangeDirty(firstIndex, reservedCount);
                MarkBoundsDirty();
                return reservedCount;
            }

            private void ConfigureLifetimeByEmitterSpeed(
                ref VividParticleEcsInitializeParticlesWork initializeWork)
            {
                VividParticleLifetimeByEmitterSpeedModule module = m_System?.lifetimeByEmitterSpeed;
                bool enabled = module != null && module.enabled;
                initializeWork.LifetimeByEmitterSpeedEnabled = enabled ? 1 : 0;
                initializeWork.LifetimeByEmitterSpeedMultiplier = enabled
                    ? module.EvaluateMultiplier(m_EmitterVelocity.magnitude)
                    : 1.0f;
            }

            private static int ResolveParticleMeshIndex(
                VividParticleSystemFrameSnapshot snapshot,
                uint particleSeed)
            {
                int meshCount = Mathf.Max(0, snapshot.RendererMeshCount);
                if (meshCount <= 1)
                    return 0;

                uint selectionSeed = particleSeed
                    + VividParticleEcsInitializeParticlesWork.MeshSelectionRandomnessId;
                var random = new Unity.Mathematics.Random(selectionSeed == 0u ? 1u : selectionSeed);
                float sample = random.NextFloat();
                float[] weightings = snapshot.RendererMeshWeightings;
                float total = 0.0f;
                bool uniform = true;
                float firstWeighting = 0.0f;
                for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
                {
                    float weighting = meshIndex < (weightings?.Length ?? 0)
                        ? weightings[meshIndex]
                        : 1.0f;
                    if (float.IsNaN(weighting) || float.IsInfinity(weighting))
                        weighting = 0.0f;
                    weighting = Mathf.Max(0.0f, weighting);
                    total += weighting;
                    if (meshIndex == 0)
                        firstWeighting = weighting;
                    else if (Mathf.Abs(weighting - firstWeighting) > 0.000001f)
                        uniform = false;
                }

                if (uniform || total <= 0.000001f)
                    return Mathf.Min(Mathf.FloorToInt(sample * meshCount), meshCount - 1);

                float weightedSample = sample * total;
                for (int meshIndex = 0; meshIndex < meshCount - 1; meshIndex++)
                {
                    float weighting = meshIndex < (weightings?.Length ?? 0)
                        ? weightings[meshIndex]
                        : 1.0f;
                    if (float.IsNaN(weighting) || float.IsInfinity(weighting))
                        weighting = 0.0f;
                    weighting = Mathf.Max(0.0f, weighting);
                    if (weightedSample < weighting)
                        return meshIndex;

                    weightedSample -= weighting;
                }

                return meshCount - 1;
            }

            private void EnsureBurstState(VividParticleBurst[] bursts)
            {
                int burstCount = bursts?.Length ?? 0;
                if (m_BurstStateCount == burstCount)
                    return;

                m_BurstStateCount = burstCount;
                m_BurstTriggeredMask = 0UL;
                m_BurstTriggered = burstCount > 64
                    ? new bool[burstCount]
                    : Array.Empty<bool>();
            }

            private void ResetBurstState(VividParticleBurst[] bursts)
            {
                EnsureBurstState(bursts);
                m_BurstTriggeredMask = 0UL;
                if (m_BurstTriggered.Length > 0)
                    Array.Clear(m_BurstTriggered, 0, m_BurstTriggered.Length);
            }

            private Vector3 GetParticleWorldPosition(Vector3 position)
            {
                return m_System != null && m_System.main.simulationSpace == VividParticleSystemSimulationSpace.Local
                    ? m_System.transform.TransformPoint(position)
                    : position;
            }

            private float GetParticleRenderSize(int particleIndex)
            {
                float renderSize = Mathf.Max(
                    VividParticleMainModule.MinimumStartSize,
                    m_Storage.GetSize(particleIndex) * (m_System != null ? m_System.rendererModule.sizeScale : 1.0f));
                if (m_System == null
                    || (!m_System.sizeOverLifetime.enabled
                        && !m_System.sizeBySpeed.enabled
                        && !(m_System.noise.enabled && m_System.noise.hasSizeEffect)))
                    return renderSize;

                float multiplier = 1.0f;
                if (m_System.sizeOverLifetime.enabled)
                {
                    float startLifetime = m_Storage.GetStartLifetime(particleIndex);
                    float lifetimeRatio = startLifetime > 0.0f
                        ? Mathf.Clamp01(m_Storage.GetRemainingLifetime(particleIndex) / startLifetime)
                        : 0.0f;
                    multiplier *= m_System.sizeOverLifetime.Evaluate(1.0f - lifetimeRatio);
                }

                if (m_System.sizeBySpeed.enabled)
                    multiplier *= m_System.sizeBySpeed.Evaluate(GetParticleSpeed(particleIndex));

                if (m_System.noise.enabled && m_System.noise.hasSizeEffect)
                    multiplier *= Mathf.Max(0.0f, m_Storage.GetNoiseSizeMultiplier(particleIndex));

                return Mathf.Max(
                    VividParticleMainModule.MinimumStartSize,
                    renderSize * multiplier);
            }

            private float GetParticleSpeed(int particleIndex)
            {
                Vector3 velocity = m_Storage.GetVelocity(particleIndex);
                if (m_System != null
                    && (m_System.velocityOverLifetime.enabled
                        || m_System.inheritVelocity.enabled
                        || (m_System.noise.enabled && m_System.noise.hasPositionEffect)))
                    velocity += m_Storage.GetAnimatedVelocity(particleIndex);
                return velocity.magnitude;
            }

            private Quaternion GetParticleRenderRotation(int particleIndex)
            {
                if (m_System == null
                    || (!m_System.rotationOverLifetime.enabled
                        && !m_System.rotationBySpeed.enabled
                        && !(m_System.noise.enabled && m_System.noise.hasRotationEffect)))
                    return Quaternion.identity;

                Vector3 radians = m_System.rotationBySpeed.enabled
                    || (m_System.noise.enabled && m_System.noise.hasRotationEffect)
                    ? m_Storage.GetAccumulatedRotation(particleIndex)
                    : Vector3.zero;
                if (m_System.rotationOverLifetime.enabled)
                {
                    float startLifetime = m_Storage.GetStartLifetime(particleIndex);
                    float lifetimeRatio = startLifetime > 0.0f
                        ? Mathf.Clamp01(m_Storage.GetRemainingLifetime(particleIndex) / startLifetime)
                        : 0.0f;
                    radians.z += m_System.rotationOverLifetime.EvaluateIntegratedRadians(
                        1.0f - lifetimeRatio,
                        startLifetime);
                }

                return Quaternion.Euler(radians * Mathf.Rad2Deg);
            }

            private Matrix4x4 GetStretchParticleMatrix(int particleIndex, Vector3 position, float size)
            {
                Vector3 velocity = m_Storage.GetVelocity(particleIndex);
                if (m_System.velocityOverLifetime.enabled
                    || m_System.inheritVelocity.enabled
                    || (m_System.noise.enabled && m_System.noise.hasPositionEffect))
                    velocity += m_Storage.GetAnimatedVelocity(particleIndex);
                Vector3 up = velocity.sqrMagnitude > 0.000001f
                    ? velocity.normalized
                    : Vector3.up;
                Vector3 right = Vector3.Cross(Vector3.forward, up);
                if (right.sqrMagnitude <= 0.000001f)
                    right = Vector3.Cross(Vector3.right, up);

                right.Normalize();
                Vector3 forward = Vector3.Cross(right, up).normalized;
                float length = Mathf.Max(
                    VividParticleMainModule.MinimumStartSize,
                    size * m_System.rendererModule.stretchLengthScale
                    + velocity.magnitude * m_System.rendererModule.stretchSpeedScale);

                var matrix = Matrix4x4.identity;
                matrix.SetColumn(0, new Vector4(right.x * size, right.y * size, right.z * size, 0.0f));
                matrix.SetColumn(1, new Vector4(up.x * length, up.y * length, up.z * length, 0.0f));
                matrix.SetColumn(2, new Vector4(forward.x * size, forward.y * size, forward.z * size, 0.0f));
                matrix.SetColumn(3, new Vector4(position.x, position.y, position.z, 1.0f));
                return matrix;
            }

            private bool EnsureResources()
            {
                int capacity = Mathf.Max(1, m_System.maxParticles);
                VividParticleRenderMode renderMode = m_System.rendererModule.renderMode;
                Mesh renderMesh = ParticleSystemState.ResolveRenderMesh(m_System.rendererModule);
                Material sourceMaterial = m_System.rendererModule.material;
                int renderQueueOffset = m_System.rendererModule.renderQueueOffset;
                bool materialChanged = m_SourceMaterial != sourceMaterial
                    || m_SourceMesh != renderMesh
                    || m_RenderMode != renderMode
                    || m_RenderQueueOffset != renderQueueOffset
                    || m_RegisteredMaterial == null;

                if (IsInitialized && !m_ResourcesDirty && m_Capacity == capacity && !materialChanged)
                    return true;

                ReleaseResources();
                m_Capacity = capacity;

                Material material = sourceMaterial;
                if (material == null)
                {
                    material = s_RendererManager.GetOrCreateDefaultMaterial(renderMode, renderQueueOffset);
                    if (material == null)
                    {
                        if (!m_MissingShaderWarningLogged)
                        {
                            UnityEngine.Debug.LogWarning(
                                $"[VividRP] Could not find shader '{DefaultShaderName}' for {nameof(VividParticleSystem)}.");
                            m_MissingShaderWarningLogged = true;
                        }

                        return false;
                    }
                }
                else if (ParticleSystemState.ShouldOwnMaterialInstance(sourceMaterial, renderQueueOffset))
                {
                    material = s_RendererManager.GetOrCreateMaterialVariant(
                        sourceMaterial,
                        renderMode,
                        renderQueueOffset);
                }

                if (material == null)
                    return false;

                if (material == sourceMaterial)
                    ParticleSystemState.ConfigureParticleRenderMode(material, renderMode);

                m_MissingShaderWarningLogged = false;
                m_SourceMaterial = sourceMaterial;
                m_SourceMesh = renderMesh;
                m_RenderQueueOffset = renderQueueOffset;
                m_RenderMode = renderMode;
                m_RegisteredMaterial = material;
                m_QuadMesh = renderMesh != null
                    ? renderMesh
                    : s_RendererManager.GetOrCreateBillboardPageMesh();
                if (m_QuadMesh == null)
                    return false;

                m_BatchCreated = true;
                m_ResourcesDirty = false;
                m_RenderIdentityDirty = true;
                CullingCallCount = 0;
                VisibleCullingCallCount = 0;
                LastVisible = false;
                LastViewType = default;
                LastDrawCommandCount = 0;
                m_HasUploadedRenderStateSnapshot = false;
                MarkAllInstanceDataDirty();
                return true;
            }

            internal static void ConfigureDefaultParticleMaterial(Material material)
            {
                SetColor(material, s_UnlitColorId, Color.white);
                SetColor(material, s_BaseColorId, Color.white);
                SetFloat(material, s_SurfaceTypeId, 1.0f);
                SetFloat(material, s_BlendModeId, 0.0f);
                SetFloat(material, s_CullModeId, (float)CullMode.Off);
                SetFloat(material, s_TransparentZWriteId, 0.0f);
                SetFloat(material, s_QueueOffsetId, 0.0f);
                SetFloat(material, s_SrcBlendId, (float)BlendMode.SrcAlpha);
                SetFloat(material, s_DstBlendId, (float)BlendMode.OneMinusSrcAlpha);
                SetFloat(material, s_AlphaSrcBlendId, (float)BlendMode.One);
                SetFloat(material, s_AlphaDstBlendId, (float)BlendMode.OneMinusSrcAlpha);
                SetFloat(material, s_ZWriteId, 0.0f);
                material.SetOverrideTag("RenderType", "Transparent");
            }

            internal static void ConfigureParticleRenderMode(Material material, VividParticleRenderMode renderMode)
            {
                SetFloat(material, s_ParticleRenderModeId, (float)renderMode);
            }

            private static bool ShouldOwnMaterialInstance(Material sourceMaterial, int renderQueueOffset)
            {
                return sourceMaterial != null
                    && (renderQueueOffset != 0 || sourceMaterial.HasProperty(s_ParticleRenderModeId));
            }

            private static Mesh ResolveRenderMesh(VividParticleRendererModule rendererModule)
            {
                return rendererModule != null && rendererModule.renderMode == VividParticleRenderMode.Mesh
                    ? rendererModule.renderMesh
                    : null;
            }

            private static bool CanRender(VividParticleRendererModule rendererModule)
            {
                if (rendererModule == null || !rendererModule.enabled)
                    return false;

                return rendererModule.renderMode switch
                {
                    VividParticleRenderMode.None => false,
                    VividParticleRenderMode.Mesh => rendererModule.hasRenderMesh,
                    _ => true,
                };
            }

            internal static void ApplyRenderQueueOffset(
                Material material,
                Material sourceMaterial,
                int renderQueueOffset)
            {
                int baseQueue = sourceMaterial != null && sourceMaterial.renderQueue >= 0
                    ? sourceMaterial.renderQueue
                    : ResolveShaderRenderQueue(material?.shader);
                material.renderQueue = baseQueue + renderQueueOffset;
            }

            private static int ResolveShaderRenderQueue(Shader shader)
            {
                return shader != null && shader.renderQueue >= 0
                    ? shader.renderQueue
                    : (int)RenderQueue.Transparent;
            }

            private static void SetColor(Material material, int propertyId, Color value)
            {
                if (material != null && material.HasProperty(propertyId))
                    material.SetColor(propertyId, value);
            }

            private static void SetFloat(Material material, int propertyId, float value)
            {
                if (material != null && material.HasProperty(propertyId))
                    material.SetFloat(propertyId, value);
            }

            private void ReleaseResources()
            {
                m_BatchCreated = false;
                m_RendererInitialized = false;
                m_HasCachedRenderIdentity = false;
                m_RenderIdentityDirty = true;
                m_CachedRenderIdentity = default;

                m_InstanceDirtyRanges.Clear();

                m_QuadMesh = null;

                m_RegisteredMaterial = null;
                m_SourceMesh = null;
                m_LastUploadedCount = 0;
                m_LastCompletedUploadActiveCount = 0;
                m_LastUploadedFrame = -1;
                m_LastUploadOperationCount = 0;
                m_LastUploadByteCount = 0;
                m_LastUploadBufferIndex = -1;
                m_HasUploadedRenderStateSnapshot = false;
            }

            private void MarkAllInstanceDataDirty()
            {
                MarkAllInstanceDataDirty(m_InstanceDirtyRanges);
            }

            private void MarkInstanceRangeDirty(int startIndex, int count)
            {
                MarkInstanceRangeDirty(
                    startIndex,
                    count,
                    GetRenderGpuDataLayout().PerInstanceUploadColumnMask);
            }

            private void MarkInstanceRangeDirty(int startIndex, int count, int columnMask)
            {
                if (count <= 0)
                    return;

                startIndex = Mathf.Max(0, startIndex);
                count = Mathf.Min(count, Mathf.Max(0, m_Capacity - startIndex));
                if (count <= 0)
                    return;

                VividParticleGpuDataLayout layout = GetRenderGpuDataLayout();
                columnMask &= layout.PerInstanceUploadColumnMask;
                if (columnMask == 0)
                    return;

                m_InstanceDirtyRanges.AddInstanceRange(startIndex, count, layout, columnMask);
                QueueUploadDirtyIfNeeded();
                if (UploadColumnMaskAffectsBounds(columnMask))
                    MarkBoundsDirty();
            }

            private void MarkAllInstanceDataDirty(InstanceUploadDirtyRanges ranges)
            {
                ranges.Clear();
                ranges.AddZeroBlock();
                ranges.AddInstanceRange(0, m_Capacity, GetRenderGpuDataLayout());
                QueueUploadDirtyIfNeeded();
                MarkBoundsDirty();
            }

            private void QueueUploadDirtyIfNeeded()
            {
                if (!s_ApplyingPendingSimulations)
                    s_RendererManager.QueueUploadDirty(this);
            }

            private void MarkRenderStateDirtyIfNeeded(int count)
            {
                MarkRenderStateDirtyIfNeeded(count, GetRendererLocalToWorldMatrix());
            }

            private void MarkRenderStateDirtyIfNeeded(
                int count,
                Matrix4x4 localToWorld)
            {
                if (m_System == null)
                    return;

                ParticleRenderEntry renderIdentity = m_CachedRenderIdentity;
                Color rendererColor = renderIdentity.RendererColor;
                float sizeScale = renderIdentity.SizeScale;
                float stretchLengthScale = renderIdentity.StretchLengthScale;
                float stretchSpeedScale = renderIdentity.StretchSpeedScale;
                Vector3 pivot = renderIdentity.Pivot;
                float minParticleSize = renderIdentity.MinParticleSize;
                float maxParticleSize = renderIdentity.MaxParticleSize;
                Vector3 flip = renderIdentity.Flip;
                VividParticleRenderMode renderMode = renderIdentity.RenderMode;
                VividParticleSystemSimulationSpace simulationSpace = renderIdentity.SimulationSpace;
                int previousActiveCount = m_LastUploadedRenderStateActiveCount;
                bool activeCountChanged = !m_HasUploadedRenderStateSnapshot || previousActiveCount != count;
                bool localToWorldChanged = !m_HasUploadedRenderStateSnapshot || m_LastUploadedLocalToWorldMatrix != localToWorld;
                bool rendererColorChanged = !m_HasUploadedRenderStateSnapshot || m_LastUploadedRendererColor != rendererColor;
                bool sizeScaleChanged = !m_HasUploadedRenderStateSnapshot
                    || !Mathf.Approximately(m_LastUploadedSizeScale, sizeScale);
                bool stretchLengthScaleChanged = !m_HasUploadedRenderStateSnapshot
                    || !Mathf.Approximately(m_LastUploadedStretchLengthScale, stretchLengthScale);
                bool stretchSpeedScaleChanged = !m_HasUploadedRenderStateSnapshot
                    || !Mathf.Approximately(m_LastUploadedStretchSpeedScale, stretchSpeedScale);
                bool pivotChanged = !m_HasUploadedRenderStateSnapshot || m_LastUploadedPivot != pivot;
                bool minParticleSizeChanged = !m_HasUploadedRenderStateSnapshot
                    || !Mathf.Approximately(m_LastUploadedMinParticleSize, minParticleSize);
                bool maxParticleSizeChanged = !m_HasUploadedRenderStateSnapshot
                    || !Mathf.Approximately(m_LastUploadedMaxParticleSize, maxParticleSize);
                bool flipChanged = !m_HasUploadedRenderStateSnapshot || m_LastUploadedFlip != flip;
                bool renderModeChanged = !m_HasUploadedRenderStateSnapshot || m_LastUploadedRenderMode != renderMode;
                bool simulationSpaceChanged = !m_HasUploadedRenderStateSnapshot
                    || m_LastUploadedSimulationSpace != simulationSpace;
                bool renderStateChanged = !m_HasUploadedRenderStateSnapshot
                    || localToWorldChanged
                    || rendererColorChanged
                    || sizeScaleChanged
                    || stretchLengthScaleChanged
                    || stretchSpeedScaleChanged
                    || pivotChanged
                    || minParticleSizeChanged
                    || maxParticleSizeChanged
                    || flipChanged
                    || renderModeChanged
                    || simulationSpaceChanged;
                if (!renderStateChanged && !activeCountChanged)
                    return;

                VividParticleGpuDataLayout layout = renderIdentity.GpuLayout;
                if (renderStateChanged)
                {
                    bool hasPositionInfo =
                        layout.TryGetDataInfo(VividParticleGpuDataId.PositionSize, out VividParticleGpuDataInfo positionInfo);
                    bool hasColorInfo =
                        layout.TryGetDataInfo(VividParticleGpuDataId.BaseColor, out VividParticleGpuDataInfo colorInfo);
                    bool hasScaleInfo =
                        layout.TryGetDataInfo(VividParticleGpuDataId.Scale, out VividParticleGpuDataInfo scaleInfo);
                    bool hasVelocityInfo =
                        layout.TryGetDataInfo(VividParticleGpuDataId.VelocityStretch, out VividParticleGpuDataInfo velocityInfo);
                    bool rendererColorUsesPerInstanceData = hasColorInfo && colorInfo.IsPerInstance;
                    bool scaleUsesPerInstanceData = hasScaleInfo && scaleInfo.IsPerInstance;
                    bool velocityUsesPerInstanceData = hasVelocityInfo && velocityInfo.IsPerInstance;
                    int instanceColumnMask = 0;
                    if (!m_HasUploadedRenderStateSnapshot || renderModeChanged)
                    {
                        instanceColumnMask = layout.PerInstanceUploadColumnMask;
                    }
                    else
                    {
                        if (simulationSpaceChanged && hasPositionInfo)
                            instanceColumnMask |= positionInfo.UploadColumnMask;
                        if (simulationSpaceChanged && velocityUsesPerInstanceData)
                            instanceColumnMask |= velocityInfo.UploadColumnMask;
                        if (rendererColorChanged && rendererColorUsesPerInstanceData)
                            instanceColumnMask |= colorInfo.UploadColumnMask;
                        if (sizeScaleChanged && scaleUsesPerInstanceData)
                            instanceColumnMask |= scaleInfo.UploadColumnMask;
                    }

                    bool instanceRenderStateChanged = !m_HasUploadedRenderStateSnapshot
                        || simulationSpaceChanged
                        || (rendererColorChanged && rendererColorUsesPerInstanceData)
                        || (sizeScaleChanged && scaleUsesPerInstanceData)
                        || renderModeChanged;
                    uint sharedDataBits = 0u;
                    uint sharedDataFloat4Mask = 0u;
                    if (!m_HasUploadedRenderStateSnapshot || renderModeChanged)
                    {
                        sharedDataBits = layout.DataPerSharpBits;
                        sharedDataFloat4Mask = SharedDataAllFloat4Mask;
                    }
                    else
                    {
                        if (activeCountChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataActiveCountFloat4Mask;
                        }

                        if (localToWorldChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataTransformFloat4Mask;
                        }

                        if (simulationSpaceChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataRuntimeFlagsFloat4Mask;
                        }

                        if (stretchLengthScaleChanged || stretchSpeedScaleChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataRendererParametersFloat4Mask
                                | SharedDataRuntimeFlagsFloat4Mask;
                        }

                        if (minParticleSizeChanged || maxParticleSizeChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataSizeFloat4Mask;
                        }

                        if (pivotChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataPivotFloat4Mask;
                        }

                        if (flipChanged)
                        {
                            sharedDataBits |= layout.SharedDataBlockBits;
                            sharedDataFloat4Mask |= SharedDataFlipFloat4Mask;
                        }

                        if (rendererColorChanged && hasColorInfo && !rendererColorUsesPerInstanceData)
                            sharedDataBits |= colorInfo.DataBit;

                        if (sizeScaleChanged && hasScaleInfo && !scaleUsesPerInstanceData)
                            sharedDataBits |= scaleInfo.DataBit;

                        if ((stretchLengthScaleChanged || stretchSpeedScaleChanged)
                            && hasVelocityInfo
                            && !velocityUsesPerInstanceData)
                        {
                            sharedDataBits |= velocityInfo.DataBit;
                        }
                    }

                    if (instanceRenderStateChanged && count > 0)
                        MarkInstanceRangeDirty(0, count, instanceColumnMask);

                    MarkSharedDataDirty(sharedDataBits, sharedDataFloat4Mask);
                }
                else if (activeCountChanged)
                {
                    MarkSharedDataDirty(
                        layout.SharedDataBlockBits,
                        SharedDataActiveCountFloat4Mask);

                    if (count < previousActiveCount)
                    {
                        int dirtyStart = UsesPageBillboardRenderMode(renderMode)
                            ? Mathf.Max(0, count / BillboardPageSize * BillboardPageSize)
                            : Mathf.Max(0, count);
                        int dirtyEnd = Mathf.Max(previousActiveCount, count);
                        MarkInstanceRangeDirty(dirtyStart, dirtyEnd - dirtyStart);
                    }
                }

                m_LastUploadedLocalToWorldMatrix = localToWorld;
                m_LastUploadedRendererColor = rendererColor;
                m_LastUploadedSizeScale = sizeScale;
                m_LastUploadedStretchLengthScale = stretchLengthScale;
                m_LastUploadedStretchSpeedScale = stretchSpeedScale;
                m_LastUploadedPivot = pivot;
                m_LastUploadedMinParticleSize = minParticleSize;
                m_LastUploadedMaxParticleSize = maxParticleSize;
                m_LastUploadedFlip = flip;
                m_LastUploadedRenderStateActiveCount = count;
                m_LastUploadedRenderMode = renderMode;
                m_LastUploadedSimulationSpace = simulationSpace;
                m_HasUploadedRenderStateSnapshot = true;
            }

            private void MarkSharedDataDirty()
            {
                MarkSharedDataDirty(
                    GetRenderGpuDataLayout().DataPerSharpBits,
                    SharedDataAllFloat4Mask);
            }

            private void MarkSharedDataDirty(
                uint dataBits,
                uint sharedDataFloat4Mask = SharedDataAllFloat4Mask)
            {
                VividParticleGpuDataLayout layout = GetRenderGpuDataLayout();
                dataBits &= layout.DataPerSharpBits;
                if (dataBits == 0u)
                    return;

                m_SharedDataDirty = true;
                m_SharedDataDirtyBits |= dataBits;
                if ((dataBits & layout.SharedDataBlockBits) != 0u)
                    m_SharedDataDirtyFloat4Mask |= sharedDataFloat4Mask & SharedDataAllFloat4Mask;
                QueueUploadDirtyIfNeeded();
            }

            internal bool TryGetUploadRange(
                bool forceFullUpload,
                out int startIndex,
                out int count,
                out int columnMask,
                out bool spanDataDirty)
            {
                int active = GetRenderActiveCount();
                spanDataDirty = forceFullUpload || active != m_LastCompletedUploadActiveCount;
                if (forceFullUpload)
                {
                    startIndex = 0;
                    count = active;
                    columnMask = GetRenderGpuDataLayout().PerInstanceUploadColumnMask;
                    return count > 0;
                }

                return m_InstanceDirtyRanges.TryGetInstanceRange(active, out startIndex, out count, out columnMask);
            }

            internal unsafe bool TryCapturePendingUploadRequest(
                bool forceFullUpload,
                out ParticlePendingUploadRequest request)
            {
                return TryCapturePendingUploadRequest(
                    forceFullUpload,
                    default,
                    usePreparedColumnView: false,
                    out request);
            }

            internal unsafe bool TryCapturePendingUploadRequest(
                bool forceFullUpload,
                VividParticleEcsColumnView columnView,
                out ParticlePendingUploadRequest request)
            {
                return TryCapturePendingUploadRequest(
                    forceFullUpload,
                    columnView,
                    usePreparedColumnView: columnView.IsValid,
                    out request);
            }

            private unsafe bool TryCapturePendingUploadRequest(
                bool forceFullUpload,
                VividParticleEcsColumnView columnView,
                bool usePreparedColumnView,
                out ParticlePendingUploadRequest request)
            {
                request = default;
                bool hasInstanceRange = TryGetUploadRange(
                    forceFullUpload,
                    out int startIndex,
                    out int count,
                    out int columnMask,
                    out bool spanDataDirty);
                VividParticleGpuDataLayout layout = GetRenderGpuDataLayout();
                uint sharedDataBits = forceFullUpload
                    ? layout.DataPerSharpBits
                    : GetPendingSharedDataBits();
                uint sharedDataFloat4Mask = forceFullUpload
                    ? SharedDataAllFloat4Mask
                    : GetPendingSharedDataFloat4Mask();
                bool hasSharedData = sharedDataBits != 0u;
                bool hasSpanData = spanDataDirty && layout.SpanSharedDataBlockBits != 0u;
                if (!hasInstanceRange && !hasSharedData && !hasSpanData)
                    return true;

                ParticleRenderUploadSource uploadSource = default;
                bool hasUploadSource = !hasInstanceRange
                    || (usePreparedColumnView
                        ? TryCreateRenderUploadSource(
                            batchBaseIndex: 0,
                            batchDataOffset: 0,
                            bufferBase: null,
                            columnView,
                            out uploadSource)
                        : TryCreateRenderUploadSource(
                            batchBaseIndex: 0,
                            batchDataOffset: 0,
                            bufferBase: null,
                            out uploadSource));
                if (!hasUploadSource)
                {
                    return false;
                }

                request = new ParticlePendingUploadRequest
                {
                    StartIndex = startIndex,
                    Count = count,
                    ColumnMask = columnMask,
                    HasInstanceRange = hasInstanceRange ? 1 : 0,
                    HasUploadSource = hasInstanceRange ? 1 : 0,
                    HasSharedData = hasSharedData ? 1 : 0,
                    HasSpanData = hasSpanData ? 1 : 0,
                    SharedDataBits = sharedDataBits,
                    SharedDataFloat4Mask = sharedDataFloat4Mask,
                    UploadSource = uploadSource,
                };
                return true;
            }

            internal bool HasPendingUploadData()
            {
                return m_InstanceDirtyRanges.HasPendingData || m_SharedDataDirty || HasPendingSpanData();
            }

            internal void ClearUploadDirty()
            {
                m_InstanceDirtyRanges.Clear();
                m_SharedDataDirty = false;
                m_SharedDataDirtyBits = 0u;
                m_SharedDataDirtyFloat4Mask = 0u;
            }

            internal bool HasPendingSharedData()
            {
                return m_SharedDataDirty;
            }

            private bool HasPendingSpanData()
            {
                return GetRenderGpuDataLayout().SpanSharedDataBlockBits != 0u
                    && GetRenderActiveCount() != m_LastCompletedUploadActiveCount;
            }

            internal void MarkEditorSelectionSharedDataDirty()
            {
                MarkSharedDataDirty(
                    GetRenderGpuDataLayout().SharedDataBlockBits,
                    SharedDataPickingFloat4Mask);
            }

            internal uint GetPendingSharedDataBits()
            {
                return m_SharedDataDirty ? m_SharedDataDirtyBits : 0u;
            }

            internal uint GetPendingSharedDataFloat4Mask()
            {
                return m_SharedDataDirty ? m_SharedDataDirtyFloat4Mask : 0u;
            }

            internal unsafe bool TryCreateParticleLightSource(out VividParticleLightSource source)
            {
                source = default;
                if (m_System == null
                    || activeCount <= 0
                    || !m_Storage.isCreated
                    || !m_System.lights.isActive
                    || !m_Storage.TryGetColumnView(out VividParticleEcsColumnView columnView))
                {
                    return false;
                }

                VividParticleLightsModule lights = m_System.lights;
                Light template = lights.light;
                int outputCapacity = Mathf.Min(activeCount, lights.maxLights);
                if (template == null || outputCapacity <= 0)
                    return false;

                Color lightColor = template.useColorTemperature ? Color.white : template.color.linear;
                if (template.useColorTemperature)
                    lightColor *= Mathf.CorrelatedColorTemperatureToRGB(template.colorTemperature);
                Color rendererColor = m_System.rendererModule.color;
                Vector3 fallbackForward = m_System.transform.forward;
                source = new VividParticleLightSource
                {
                    SystemId = systemId.Value,
                    ConfigSlot = m_NativeSimulationConfigSlot,
                    ActiveCount = activeCount,
                    OutputCapacity = outputCapacity,
                    SimulationSpace = (int)m_System.main.simulationSpace,
                    LightType = (int)template.type,
                    BaseRange = Mathf.Max(0.0f, template.range),
                    BaseIntensity = Mathf.Max(0.0f, template.intensity),
                    SpotAngle = template.spotAngle,
                    InnerSpotAngle = template.innerSpotAngle,
                    LightColor = new float3(lightColor.r, lightColor.g, lightColor.b),
                    RendererColor = new float4(
                        rendererColor.r,
                        rendererColor.g,
                        rendererColor.b,
                        rendererColor.a),
                    LocalToWorld = ToFloat4x4(m_System.transform.localToWorldMatrix),
                    FallbackForward = new float3(
                        fallbackForward.x,
                        fallbackForward.y,
                        fallbackForward.z),
                    RenderingLayerMask = (uint)template.renderingLayerMask,
                    Flags = VividLightRenderDataFlags.UsePipelineSettings
                        | VividLightRenderDataFlags.Enabled
                        | VividLightRenderDataFlags.ActiveInHierarchy
                        | VividLightRenderDataFlags.AffectVolumetric,
                    Positions = columnView.Positions,
                    Velocities = columnView.Velocities,
                    AnimatedVelocities = columnView.AnimatedVelocities,
                    StartLifetimes = columnView.StartLifetimes,
                    RemainingLifetimes = columnView.RemainingLifetimes,
                    Colors = columnView.Colors,
                    Sizes = columnView.Sizes,
                    NoiseSizeMultipliers = columnView.NoiseSizeMultipliers,
                    RandomSeeds = columnView.RandomSeeds,
                };
                return true;
            }

            internal unsafe bool TryCreateParticleTrailSource(out VividParticleTrailSource source)
            {
                source = default;
                if (m_System == null
                    || activeCount <= 0
                    || !m_Storage.isCreated
                    || !m_System.trails.isActive
                    || m_System.trails.mode != VividParticleTrailMode.PerParticle
                    || !m_Storage.hasTrailLinkColumn
                    || !m_Storage.TryGetColumnView(out VividParticleEcsColumnView columnView))
                {
                    return false;
                }

                VividParticleTrailsModule trails = m_System.trails;
                source = new VividParticleTrailSource
                {
                    SystemId = systemId.Value,
                    ArchetypeLineId = m_Storage.archetypeLineId,
                    ConfigSlot = m_NativeSimulationConfigSlot,
                    ActiveCount = activeCount,
                    Capacity = m_Storage.capacity,
                    SimulationSpace = (int)m_System.main.simulationSpace,
                    WorldSpace = trails.worldSpace ? 1 : 0,
                    DieWithParticles = trails.dieWithParticles ? 1 : 0,
                    SizeAffectsLifetime = trails.sizeAffectsLifetime ? 1 : 0,
                    Ratio = trails.ratio,
                    MinimumVertexDistance = trails.minimumVertexDistance,
                    LocalToWorld = ToFloat4x4(m_System.transform.localToWorldMatrix),
                    WorldToLocal = ToFloat4x4(m_System.transform.worldToLocalMatrix),
                    Positions = columnView.Positions,
                    StartLifetimes = columnView.StartLifetimes,
                    RemainingLifetimes = columnView.RemainingLifetimes,
                    Sizes = columnView.Sizes,
                    RandomSeeds = columnView.RandomSeeds,
                    TrailHandleIndices = columnView.TrailHandleIndices,
                    TrailHandleGenerations = columnView.TrailHandleGenerations,
                };
                return true;
            }

            internal unsafe bool TryCreateParticleTrailRenderSource(out VividParticleTrailRenderSource source)
            {
                source = default;
                if (m_System == null
                    || !m_System.isActiveAndEnabled
                    || !m_System.rendererModule.enabled
                    || activeCount <= 0
                    || !m_Storage.isCreated
                    || !m_System.trails.isActive
                    || !m_Storage.TryGetColumnView(out VividParticleEcsColumnView columnView))
                {
                    return false;
                }

                if (m_System.trails.mode == VividParticleTrailMode.PerParticle && !m_Storage.hasTrailLinkColumn)
                    return false;

                Transform sysTransform = m_System.transform;
                Vector3 emitterPos = sysTransform.position;
                source = new VividParticleTrailRenderSource
                {
                    SystemId = systemId.Value,
                    ConfigSlot = m_NativeSimulationConfigSlot,
                    ActiveCount = activeCount,
                    SimulationSpace = (int)m_System.main.simulationSpace,
                    SizeScale = m_System.rendererModule.sizeScale,
                    RendererColor = ToFloat4(m_System.rendererModule.color),
                    LocalToWorld = ToFloat4x4(sysTransform.localToWorldMatrix),
                    EmitterPositionWS = new float3(emitterPos.x, emitterPos.y, emitterPos.z),
                    Positions = columnView.Positions,
                    StartLifetimes = columnView.StartLifetimes,
                    RemainingLifetimes = columnView.RemainingLifetimes,
                    Colors = columnView.Colors,
                    Sizes = columnView.Sizes,
                    TrailHandleIndices = columnView.TrailHandleIndices,
                    TrailHandleGenerations = columnView.TrailHandleGenerations,
                };
                return true;
            }

            internal unsafe bool SortParticles(
                VividParticleSortMode sortMode,
                Vector3 cameraPositionWS,
                VividParticleSortScratch scratch)
            {
                if (sortMode == VividParticleSortMode.None
                    || m_System == null
                    || scratch == null
                    || activeCount <= 1
                    || !m_Storage.isCreated
                    || !m_Storage.TryGetColumnView(out VividParticleEcsColumnView columnView))
                {
                    return false;
                }

                int count = activeCount;
                scratch.EnsureCapacity(count);
                var sortJob = new VividParticleEcsSortJob
                {
                    Columns = columnView,
                    ActiveCount = count,
                    SortMode = (int)sortMode,
                    SimulationSpace = (int)m_System.main.simulationSpace,
                    LocalToWorld = ToFloat4x4(m_System.transform.localToWorldMatrix),
                    CameraPositionWS = new float3(cameraPositionWS.x, cameraPositionWS.y, cameraPositionWS.z),
                    Entries = scratch.Entries,
                    Visited = scratch.Visited,
                    DidReorder = scratch.DidReorder,
                };
                sortJob.Run();
                if (scratch.DidReorder[0] == 0)
                    return false;

                MarkInstanceRangeDirty(0, count);
                return true;
            }

            internal unsafe bool TryCreateRenderUploadSource(
                int batchBaseIndex,
                int batchDataOffset,
                byte* bufferBase,
                out ParticleRenderUploadSource source)
            {
                source = default;
                if (m_System == null || !m_Storage.isCreated)
                    return false;

                if (!m_Storage.TryGetColumnView(out VividParticleEcsColumnView columnView))
                    return false;

                return TryCreateRenderUploadSource(
                    batchBaseIndex,
                    batchDataOffset,
                    bufferBase,
                    columnView,
                    out source);
            }

            private unsafe bool TryCreateRenderUploadSource(
                int batchBaseIndex,
                int batchDataOffset,
                byte* bufferBase,
                VividParticleEcsColumnView columnView,
                out ParticleRenderUploadSource source)
            {
                source = default;
                if (m_System == null || !columnView.IsValid)
                    return false;

                TryGetNativeRenderModuleConfig(
                    m_NativeSimulationConfigSlot,
                    out VividParticleNativeRenderModuleConfig* config);
                float4* colorOverLifetimeLut = config != null
                    ? (float4*)config->ColorOverLifetimeLut
                    : null;
                float* sizeOverLifetimeLut = config != null
                    ? config->SizeOverLifetimeLut
                    : null;
                float* rotationOverLifetimeLut = config != null
                    ? config->RotationOverLifetimeLut
                    : null;
                float* textureSheetFrameOverTimeLut = config != null
                    ? config->TextureSheetFrameOverTimeLut
                    : null;
                float4* colorBySpeedLut = config != null
                    ? (float4*)config->ColorBySpeedLut
                    : null;
                float* sizeBySpeedLut = config != null
                    ? config->SizeBySpeedLut
                    : null;
                float4* customData1Lut = config != null
                    ? (float4*)config->CustomData1Lut
                    : null;
                float4* customData2Lut = config != null
                    ? (float4*)config->CustomData2Lut
                    : null;
                bool hasCachedRenderIdentity = m_HasCachedRenderIdentity
                    && !m_RenderIdentityDirty
                    && !m_ResourcesDirty;
                ParticleRenderEntry renderIdentity = m_CachedRenderIdentity;
                VividParticleRendererModule rendererModule = m_System.rendererModule;

                source = new ParticleRenderUploadSource
                {
                    Positions = columnView.Positions,
                    Velocities = columnView.Velocities,
                    AnimatedVelocities = columnView.AnimatedVelocities,
                    StartLifetimes = columnView.StartLifetimes,
                    RemainingLifetimes = columnView.RemainingLifetimes,
                    Colors = columnView.Colors,
                    Sizes = columnView.Sizes,
                    MeshIndices = columnView.MeshIndices,
                    AccumulatedRotations = columnView.AccumulatedRotations,
                    NoiseSizeMultipliers = columnView.NoiseSizeMultipliers,
                    ActiveCount = GetRenderActiveCount(),
                    ArchetypeLineId = columnView.ArchetypeLineId,
                    BatchBaseIndex = batchBaseIndex,
                    BatchDataOffset = batchDataOffset,
                    SizeScale = hasCachedRenderIdentity
                        ? renderIdentity.SizeScale
                        : rendererModule.sizeScale,
                    MeshCount = hasCachedRenderIdentity
                        ? renderIdentity.MeshCount
                        : Mathf.Max(0, rendererModule.meshCount),
                    RendererColor = ToFloat4(hasCachedRenderIdentity
                        ? renderIdentity.RendererColor
                        : rendererModule.color),
                    ColorOverLifetimeLut = colorOverLifetimeLut,
                    ColorBySpeedLut = colorBySpeedLut,
                    SizeOverLifetimeLut = sizeOverLifetimeLut,
                    SizeBySpeedLut = sizeBySpeedLut,
                    RotationOverLifetimeLut = rotationOverLifetimeLut,
                    TextureSheetFrameOverTimeLut = textureSheetFrameOverTimeLut,
                    CustomData1Lut = customData1Lut,
                    CustomData2Lut = customData2Lut,
                    RenderKernelFlags = (uint)m_Storage.renderKernelSharedKey.EnabledFlags,
                    ColorBySpeedEnabled = config != null ? config->ColorBySpeedEnabled : 0,
                    SizeBySpeedEnabled = config != null ? config->SizeBySpeedEnabled : 0,
                    ColorBySpeedRange = config != null
                        ? config->ColorBySpeedRange
                        : new float2(0.0f, 1.0f),
                    SizeBySpeedRange = config != null
                        ? config->SizeBySpeedRange
                        : new float2(0.0f, 1.0f),
                    TextureSheetAnimationEnabled = config != null
                        ? config->TextureSheetAnimationEnabled
                        : 0,
                    TextureSheetTilesX = config != null ? math.max(1, config->TextureSheetTilesX) : 1,
                    TextureSheetTilesY = config != null ? math.max(1, config->TextureSheetTilesY) : 1,
                    TextureSheetAnimationType = config != null ? config->TextureSheetAnimationType : 0,
                    TextureSheetRowIndex = config != null
                        ? math.clamp(config->TextureSheetRowIndex, 0, math.max(1, config->TextureSheetTilesY) - 1)
                        : 0,
                    TextureSheetStartFrame = config != null ? config->TextureSheetStartFrame : 0.0f,
                    TextureSheetCycleCount = config != null
                        ? math.max(0.0f, config->TextureSheetCycleCount)
                        : 1.0f,
                    CustomData1Mode = config != null
                        ? config->CustomData1Mode
                        : (int)VividParticleCustomDataMode.Disabled,
                    CustomData2Mode = config != null
                        ? config->CustomData2Mode
                        : (int)VividParticleCustomDataMode.Disabled,
                    BufferBase = bufferBase,
                };
                return true;
            }

            internal VividEcsPageInfo GetEcsPageInfo(int pageIndex)
            {
                return m_Storage.GetPageInfo(pageIndex);
            }

            internal bool TryGetPerSharpGpuDataValue(
                VividParticleGpuDataId dataId,
                out float4 value)
            {
                value = default;
                if (m_System == null)
                    return false;

                switch (dataId)
                {
                    case VividParticleGpuDataId.BaseColor:
                        value = ToFloat4(m_System.main.startColor * m_System.rendererModule.color);
                        return true;
                    case VividParticleGpuDataId.Scale:
                        float size = Mathf.Max(
                            VividParticleMainModule.MinimumStartSize,
                            m_System.main.startSize * m_System.rendererModule.sizeScale);
                        value = new float4(size, size, size, 1.0f);
                        return true;
                    case VividParticleGpuDataId.Rotation:
                        value = new float4(0.0f, 0.0f, 0.0f, 1.0f);
                        return true;
                    case VividParticleGpuDataId.VelocityStretch:
                        value = ResolveSharedVelocityStretchData(
                            ToFloat4x4(GetRendererLocalToWorldMatrix()),
                            m_System.main.simulationSpace,
                            m_System.main.startSpeed,
                            m_System.main.startSize);
                        return true;
                    case VividParticleGpuDataId.UV:
                        value = new float4(0.0f, 0.0f, 1.0f, 1.0f);
                        return true;
                    case VividParticleGpuDataId.CustomData1:
                        value = ToFloat4(m_System.customData.GetConstantValue(
                            VividParticleCustomDataStream.Custom1));
                        return true;
                    case VividParticleGpuDataId.CustomData2:
                        value = ToFloat4(m_System.customData.GetConstantValue(
                            VividParticleCustomDataStream.Custom2));
                        return true;
                    case VividParticleGpuDataId.MeshIndex:
                        value = float4.zero;
                        return true;
                    default:
                        return false;
                }
            }

            internal void SetRendererUploadStats(
                bool initialized,
                int lastUploadedCount,
                int lastUploadOperationCount,
                int lastUploadByteCount,
                int lastUploadBufferIndex)
            {
                m_RendererInitialized = initialized;
                m_LastUploadedCount = lastUploadedCount;
                m_LastCompletedUploadActiveCount = initialized ? lastUploadedCount : 0;
                m_LastUploadOperationCount = lastUploadOperationCount;
                m_LastUploadByteCount = lastUploadByteCount;
                m_LastUploadBufferIndex = lastUploadBufferIndex;
            }

            internal void RecordCulling(
                BatchCullingViewType viewType,
                bool visible,
                int drawCommandCount,
                int visibleInstanceCount)
            {
                CullingCallCount++;
                LastViewType = viewType;
                LastVisible = visible;
                LastDrawCommandCount = drawCommandCount;
                LastVisibleInstanceCount = visibleInstanceCount;
                if (visible)
                    VisibleCullingCallCount++;
            }

            internal void ResetRendererCullingStats()
            {
                CullingCallCount = 0;
                VisibleCullingCallCount = 0;
                LastVisible = false;
                LastViewType = default;
                LastDrawCommandCount = 0;
                LastVisibleInstanceCount = 0;
            }

            internal static Mesh CreateBillboardPageMesh()
            {
                var mesh = new Mesh
                {
                    name = $"Vivid Particle Billboard Page ({BillboardPageSize})",
                    hideFlags = HideFlags.HideAndDontSave,
                };

                int vertexCount = BillboardPageSize * 4;
                int indexCount = BillboardPageSize * 6;
                var vertices = new Vector3[vertexCount];
                var normals = new Vector3[vertexCount];
                var tangents = new Vector4[vertexCount];
                var uvs = new Vector2[vertexCount];
                var slots = new Vector2[vertexCount];
                var indices = new int[indexCount];
                Vector3[] quadVertices =
                {
                    new(-0.5f, -0.5f, 0.0f),
                    new(-0.5f, 0.5f, 0.0f),
                    new(0.5f, 0.5f, 0.0f),
                    new(0.5f, -0.5f, 0.0f),
                };
                Vector2[] quadUvs =
                {
                    new(0.0f, 0.0f),
                    new(0.0f, 1.0f),
                    new(1.0f, 1.0f),
                    new(1.0f, 0.0f),
                };
                Vector3 quadNormal = new(0.0f, 0.0f, -1.0f);
                Vector4 quadTangent = new(1.0f, 0.0f, 0.0f, 1.0f);

                for (int slot = 0; slot < BillboardPageSize; slot++)
                {
                    int vertexOffset = slot * 4;
                    int indexOffset = slot * 6;
                    for (int vertex = 0; vertex < 4; vertex++)
                    {
                        vertices[vertexOffset + vertex] = quadVertices[vertex];
                        normals[vertexOffset + vertex] = quadNormal;
                        tangents[vertexOffset + vertex] = quadTangent;
                        uvs[vertexOffset + vertex] = quadUvs[vertex];
                        slots[vertexOffset + vertex] = new Vector2(slot, 0.0f);
                    }

                    indices[indexOffset] = vertexOffset;
                    indices[indexOffset + 1] = vertexOffset + 1;
                    indices[indexOffset + 2] = vertexOffset + 2;
                    indices[indexOffset + 3] = vertexOffset;
                    indices[indexOffset + 4] = vertexOffset + 2;
                    indices[indexOffset + 5] = vertexOffset + 3;
                }

                mesh.SetVertices(vertices);
                mesh.SetNormals(normals);
                mesh.SetTangents(tangents);
                mesh.SetUVs(0, uvs);
                mesh.SetUVs(1, slots);
                mesh.SetTriangles(indices, 0);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one);
                return mesh;
            }

            private static void SampleShape(
                VividParticleSystemFrameSnapshot snapshot,
                System.Random random,
                out Vector3 localPosition,
                out Vector3 localDirection)
            {
                random ??= new System.Random(1);
                if (!snapshot.ShapeEnabled)
                {
                    localPosition = Vector3.zero;
                    localDirection = Vector3.forward;
                    return;
                }

                switch (snapshot.ShapeType)
                {
                    case VividParticleShapeType.Sphere:
                        localPosition = SampleInsideUnitSphere(random) * snapshot.ShapeRadius;
                        localDirection = localPosition.sqrMagnitude > 0.000001f
                            ? localPosition.normalized
                            : SampleUnitVector(random);
                        break;
                    case VividParticleShapeType.Box:
                        localPosition = new Vector3(
                            RandomRange(random, -snapshot.ShapeBoxSize.x * 0.5f, snapshot.ShapeBoxSize.x * 0.5f),
                            RandomRange(random, -snapshot.ShapeBoxSize.y * 0.5f, snapshot.ShapeBoxSize.y * 0.5f),
                            RandomRange(random, -snapshot.ShapeBoxSize.z * 0.5f, snapshot.ShapeBoxSize.z * 0.5f));
                        localDirection = Vector3.forward;
                        break;
                    case VividParticleShapeType.Cone:
                        float diskRadius = Mathf.Max(0.0f, snapshot.ShapeRadius);
                        Vector2 disk = SampleInsideUnitCircle(random) * diskRadius;
                        localPosition = new Vector3(disk.x, disk.y, 0.0f);
                        localDirection = SampleConeDirection(random, snapshot.ShapeAngle);
                        break;
                    case VividParticleShapeType.Hemisphere:
                    {
                        Vector3 hemiDir = SampleUnitVector(random);
                        hemiDir.z = Mathf.Abs(hemiDir.z);
                        float hemiR = Mathf.Max(0.0f, snapshot.ShapeRadius)
                            * Mathf.Lerp(1.0f, Mathf.Pow((float)random.NextDouble(), 1.0f / 3.0f), Mathf.Clamp01(snapshot.ShapeRadiusThickness));
                        localPosition = hemiDir * hemiR;
                        localDirection = hemiDir.sqrMagnitude > 0.000001f ? hemiDir.normalized : Vector3.forward;
                        break;
                    }
                    case VividParticleShapeType.Circle:
                    {
                        float arcRad = Mathf.Clamp(snapshot.ShapeArc, 0.0f, 360.0f) * Mathf.Deg2Rad;
                        float theta = RandomRange(random, 0.0f, Mathf.Max(0.0001f, arcRad));
                        float circR = Mathf.Max(0.0f, snapshot.ShapeRadius)
                            * Mathf.Lerp(1.0f, Mathf.Sqrt((float)random.NextDouble()), Mathf.Clamp01(snapshot.ShapeRadiusThickness));
                        localPosition = new Vector3(Mathf.Cos(theta) * circR, Mathf.Sin(theta) * circR, 0.0f);
                        localDirection = localPosition.sqrMagnitude > 0.000001f ? localPosition.normalized : Vector3.right;
                        break;
                    }
                    case VividParticleShapeType.Edge:
                        float edgeHalf = Mathf.Max(0.0f, snapshot.ShapeRadius);
                        localPosition = new Vector3(RandomRange(random, -edgeHalf, edgeHalf), 0.0f, 0.0f);
                        localDirection = Vector3.up;
                        break;
                    case VividParticleShapeType.Donut:
                    {
                        float arcRad = Mathf.Clamp(snapshot.ShapeArc, 0.0f, 360.0f) * Mathf.Deg2Rad;
                        float theta = RandomRange(random, 0.0f, Mathf.Max(0.0001f, arcRad));
                        Vector3 radial = new(Mathf.Cos(theta), Mathf.Sin(theta), 0.0f);
                        Vector2 tube = SampleInsideUnitCircle(random) * Mathf.Max(0.0f, snapshot.ShapeDonutRadius);
                        Vector3 offset = radial * tube.x + new Vector3(0.0f, 0.0f, tube.y);
                        localPosition = radial * Mathf.Max(0.0f, snapshot.ShapeRadius) + offset;
                        localDirection = offset.sqrMagnitude > 0.000001f ? offset.normalized : radial;
                        break;
                    }
                    case VividParticleShapeType.Mesh:
                    {
                        VividParticleNativeShapeMeshView view = VividParticleShapeMeshCache.GetView(snapshot.ShapeMesh);
                        if (view.IsValid)
                        {
                            unsafe
                            {
                                int idx = random.Next(0, view.VertexCount);
                                float3 p = view.Vertices[idx];
                                float3 n = view.Normals != null ? view.Normals[idx] : new float3(0.0f, 1.0f, 0.0f);
                                localPosition = new Vector3(p.x, p.y, p.z);
                                localDirection = new Vector3(n.x, n.y, n.z).normalized;
                            }
                        }
                        else
                        {
                            localPosition = Vector3.zero;
                            localDirection = Vector3.forward;
                        }
                        break;
                    }
                    default:
                        localPosition = Vector3.zero;
                        localDirection = Vector3.forward;
                        break;
                }
            }

            private static Vector3 SampleInsideUnitSphere(System.Random random)
            {
                Vector3 value;
                do
                {
                    value = new Vector3(
                        RandomRange(random, -1.0f, 1.0f),
                        RandomRange(random, -1.0f, 1.0f),
                        RandomRange(random, -1.0f, 1.0f));
                }
                while (value.sqrMagnitude > 1.0f);

                return value;
            }

            private static Vector2 SampleInsideUnitCircle(System.Random random)
            {
                Vector2 value;
                do
                {
                    value = new Vector2(
                        RandomRange(random, -1.0f, 1.0f),
                        RandomRange(random, -1.0f, 1.0f));
                }
                while (value.sqrMagnitude > 1.0f);

                return value;
            }

            private static Vector3 SampleUnitVector(System.Random random)
            {
                Vector3 value = SampleInsideUnitSphere(random);
                return value.sqrMagnitude > 0.000001f ? value.normalized : Vector3.forward;
            }

            private static Vector3 SampleConeDirection(System.Random random, float angle)
            {
                float clampedAngle = Mathf.Clamp(angle, 0.0f, 89.0f) * Mathf.Deg2Rad;
                float cosMin = Mathf.Cos(clampedAngle);
                float cosTheta = RandomRange(random, cosMin, 1.0f);
                float sinTheta = Mathf.Sqrt(Mathf.Max(0.0f, 1.0f - cosTheta * cosTheta));
                float phi = RandomRange(random, 0.0f, Mathf.PI * 2.0f);
                return new Vector3(
                    Mathf.Cos(phi) * sinTheta,
                    Mathf.Sin(phi) * sinTheta,
                    cosTheta).normalized;
            }

            private static float RandomRange(System.Random random, float minInclusive, float maxInclusive)
            {
                return minInclusive + (float)random.NextDouble() * (maxInclusive - minInclusive);
            }
        }
    }
}
