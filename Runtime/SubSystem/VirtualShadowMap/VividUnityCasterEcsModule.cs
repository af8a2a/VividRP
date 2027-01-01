using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.VirtualShadowMap
{
    /// <summary>
    /// VSM UnityCaster domain ingestion module for SceneWorld (Phase 2C).
    /// - Owns MeshRenderer / SkinnedMeshRenderer / Terrain EntityId-only ObjectDispatcher channels
    ///   (noScriptingArray: true) and GlobalTRS channels for the two concrete renderer types.
    /// - Bootstraps existing scene casters once via native ObjectDispatcher EntityId snapshots
    ///   (eliminating Object.FindObjectsByType&lt;Renderer/Terrain&gt; calls and scene load/unload rescans).
    /// - Drives rigid Renderer transforms through Burst SceneTransformFastPath, updating
    ///   SceneWorldTransform / ScenePreviousWorldTransform / SceneWorldBounds / ScenePreviousWorldBounds
    ///   with 0 managed Renderer access and 0 B GC.
    /// - Separates settled rigid casters (UnityCasterStaticArchetype, 0 per-frame polling),
    ///   active/settling dynamic rigid casters (UnityCasterDynamicArchetype, shared StationaryFrames
    ///   settle state machine), WPO MeshRenderer casters (UnityCasterWpoDeformableArchetype,
    ///   0 per-frame managed polling; Burst Transform Fast Path updates WPO-expanded bounds on move),
    ///   SkinnedMeshRenderer casters (UnityCasterSkinnedDeformableArchetype, isolated managed bounds
    ///   polling emitting delta-only journal entries when world AABB changes), and bounded heightmap
    ///   Terrains (UnityCasterTerrainArchetype).
    /// - Subscribes to AssetRevisionBus (Material &amp; Shader) via pooled reverse indices for
    ///   targeted incremental revalidation with 0 B GC after warmup.
    /// </summary>
    internal interface IUnityRendererChangeObserver
    {
        void OnRendererEntityChanges(NativeArray<EntityId> changedIds, NativeArray<EntityId> destroyedIds);
    }

    internal sealed class VividUnityCasterEcsModule : ISceneEcsDomainModule, IAssetRevisionListener
    {
        private static readonly ProfilerMarker s_BootstrapMarker =
            new("VividRP.UnityCasterECS.Bootstrap");
        private static readonly ProfilerMarker s_ValidateSyncMarker =
            new("VividRP.UnityCasterECS.ValidateAndSync");
        private static readonly ProfilerMarker s_BurstTransformMarker =
            new("VividRP.UnityCasterECS.BurstTransformFastPath");
        private static readonly ProfilerMarker s_AdvanceDynamicMarker =
            new("VividRP.UnityCasterECS.AdvanceDynamicStationary");
        private static readonly ProfilerMarker s_PollDeformableMarker =
            new("VividRP.UnityCasterECS.PollDeformableBounds");
        private static readonly ProfilerMarker s_AssetChangesMarker =
            new("VividRP.UnityCasterECS.AssetRevisionChanges");

        private static VividUnityCasterEcsModule s_Instance;
        private static readonly List<IUnityRendererChangeObserver> s_RendererChangeObservers = new(2);

        internal static void RegisterRendererChangeObserver(IUnityRendererChangeObserver observer)
        {
            if (observer != null && !s_RendererChangeObservers.Contains(observer))
                s_RendererChangeObservers.Add(observer);
        }

        internal static void UnregisterRendererChangeObserver(IUnityRendererChangeObserver observer)
        {
            if (observer != null)
                s_RendererChangeObservers.Remove(observer);
        }

        private sealed class MeshRendererTracker : EntityIdObjectTracker<MeshRenderer>
        {
            private readonly VividUnityCasterEcsModule m_Owner;

            public MeshRendererTracker(VividUnityCasterEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ProcessRendererChanges(changedId, destroyedId);
            }
        }

        private sealed class SkinnedMeshRendererTracker : EntityIdObjectTracker<SkinnedMeshRenderer>
        {
            private readonly VividUnityCasterEcsModule m_Owner;

            public SkinnedMeshRendererTracker(VividUnityCasterEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ProcessRendererChanges(changedId, destroyedId);
            }
        }

        private sealed class TerrainTracker : EntityIdObjectTracker<Terrain>
        {
            private readonly VividUnityCasterEcsModule m_Owner;

            public TerrainTracker(VividUnityCasterEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ProcessTerrainChanges(changedId, destroyedId);
            }
        }

        // GlobalTRS tracks the exact component type. Registering Renderer misses changes
        // to MeshRenderer children when a prop is moved through its parent transform.
        private sealed class RendererTransformTracker<T> : TransformTracker<T> where T : Renderer
        {
            private readonly VividUnityCasterEcsModule m_Owner;

            public RendererTransformTracker(VividUnityCasterEcsModule owner)
            {
                m_Owner = owner;
            }

            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
            {
                m_Owner.ApplyRendererTransformChanges(transformedIds, default);
            }

            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
            {
                m_Owner.ApplyRendererTransformChanges(transformedIds, localToWorldMatrices);
            }
        }

        private struct TrackedActiveRenderer
        {
            public EntityId EntityId;
            public Renderer Renderer;
            public Mesh SharedMesh;
            public int SceneHandle;
            public int Layer;
            public ShadowCastingMode ShadowCastingMode;
            public bool HasPropertyBlock;
            public int MaterialCount;
            public ulong MaterialsSignature;
        }

        private struct TrackedActiveTerrain
        {
            public EntityId EntityId;
            public Terrain Terrain;
            public Material MaterialTemplate;
            public TerrainData TerrainData;
            public int SceneHandle;
            public ShadowCastingMode ShadowCastingMode;
            public int Layer;
            public bool DrawTreesAndFoliage;
        }

        private sealed class CasterAssetBindings
        {
            public readonly List<EntityId> MaterialIds = new(4);
            public readonly List<EntityId> ShaderIds = new(4);
        }

        private readonly MeshRendererTracker m_MeshRendererTracker;
        private readonly SkinnedMeshRendererTracker m_SkinnedMeshRendererTracker;
        private readonly TerrainTracker m_TerrainTracker;
        private readonly RendererTransformTracker<MeshRenderer> m_MeshTransforms;
        private readonly RendererTransformTracker<SkinnedMeshRenderer> m_SkinnedTransforms;

        private readonly Dictionary<EntityId, int> m_TrackedRendererSlotById = new(64);
        private readonly Dictionary<EntityId, int> m_TrackedTerrainSlotById = new(4);
        private readonly Dictionary<EntityId, Renderer> m_ManagedRenderersById = new(64);
        private readonly Dictionary<EntityId, Terrain> m_ManagedTerrainsById = new(4);

        private TrackedActiveRenderer[] m_TrackedRenderers = new TrackedActiveRenderer[64];
        private int m_TrackedRendererCount;
        private TrackedActiveTerrain[] m_TrackedTerrains = new TrackedActiveTerrain[4];
        private int m_TrackedTerrainCount;

        // Pooled zero-GC reverse indices: Material / Shader EntityId -> referencing Caster EntityIds.
        private readonly Dictionary<EntityId, List<EntityId>> m_MaterialToCasters = new(64);
        private readonly Dictionary<EntityId, List<EntityId>> m_ShaderToCasters = new(32);
        private readonly Dictionary<EntityId, CasterAssetBindings> m_CasterAssetBindings = new(64);
        private readonly Stack<List<EntityId>> m_IdListPool = new(32);
        private readonly Stack<CasterAssetBindings> m_BindingPool = new(32);

        private readonly HashSet<EntityId> m_DirtyCompatibilityIds = new();
        private readonly List<Material> m_SharedMaterialsScratch = new(8);
        private readonly List<EntityId> m_TempMaterialIds = new(8);
        private readonly List<EntityId> m_TempShaderIds = new(8);
        private readonly List<SceneEntity> m_PromoteToDynamicScratch = new(32);
        private readonly List<SceneEntity> m_SettleToStaticScratch = new(32);
        private readonly List<EntityId> m_PendingForcedTransformIds = new(16);

        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_ActiveCompatibleLocalCasters =
            new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[32];
        private int m_ActiveCompatibleLocalCasterCount;
        private Terrain[] m_ActiveCompatibleTerrains = new Terrain[4];
        private int m_ActiveCompatibleTerrainCount;

        private SceneWorld m_World;
        private SceneArchetype m_StaticArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_DynamicArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_WpoDeformableArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_SkinnedDeformableArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_TerrainArchetype = SceneArchetype.Invalid;

        private uint m_CurrentIngestionFrameNumber;
        private uint m_ValidationRevision;
        private uint m_MaterialAssetEventRevision = 1u;
        private uint m_ShaderAssetEventRevision = 1u;
        private long m_TotalBurstTransformUpdates;
        private int m_LastFrameDynamicStepCount;
        private int m_LastFrameDeformablePollCount;
        private bool m_ValidationDirty = true;
        private bool m_IsCompatible = true;
        private bool m_HasUnboundedCasters = true;
        private bool m_HasActiveTerrainCasters;
        private bool m_HasUnboundedTerrainCasters;
        private bool m_HasReportedFailure;
        private VirtualShadowMapUnityCasterFailure m_LastFailure;
        private VirtualShadowMapUnityCasterFailure m_ReportedFailure;

        private bool m_TrackersRegistered;
        private bool m_AssetBusSubscribed;
        private bool m_TerrainCallbackSubscribed;
        private bool m_IsDisposed;

        private VividUnityCasterEcsModule()
        {
            m_MeshRendererTracker = new MeshRendererTracker(this);
            m_SkinnedMeshRendererTracker = new SkinnedMeshRendererTracker(this);
            m_TerrainTracker = new TerrainTracker(this);
            m_MeshTransforms = new RendererTransformTracker<MeshRenderer>(this);
            m_SkinnedTransforms = new RendererTransformTracker<SkinnedMeshRenderer>(this);
        }

        public SceneDomainMask DomainMask => SceneDomainMask.UnityCaster;

        internal static bool IsRegistered =>
            s_Instance != null && !s_Instance.m_IsDisposed && s_Instance.m_TrackersRegistered;

        internal static VividUnityCasterEcsModule ActiveInstance =>
            s_Instance != null && !s_Instance.m_IsDisposed ? s_Instance : null;

        internal static bool ActiveIsCompatible => s_Instance == null || s_Instance.m_IsCompatible;
        internal static bool ActiveHasUnboundedCasters => s_Instance == null || s_Instance.m_HasUnboundedCasters;
        internal static bool ActiveHasActiveTerrainCasters => s_Instance != null && s_Instance.m_HasActiveTerrainCasters;
        internal static bool ActiveHasUnboundedTerrainCasters => s_Instance != null && s_Instance.m_HasUnboundedTerrainCasters;
        internal static uint ActiveValidationRevision => s_Instance != null ? s_Instance.m_ValidationRevision : 0u;
        internal static VirtualShadowMapUnityCasterFailure ActiveLastFailure =>
            s_Instance != null ? s_Instance.m_LastFailure : default;
        internal static int ActiveCompatibleLocalCasterCount =>
            s_Instance != null ? s_Instance.m_ActiveCompatibleLocalCasterCount : 0;
        internal static VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] ActiveCompatibleLocalCasters =>
            s_Instance != null
                ? s_Instance.m_ActiveCompatibleLocalCasters
                : Array.Empty<VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry>();
        internal static int ActiveCompatibleTerrainCount =>
            s_Instance != null ? s_Instance.m_ActiveCompatibleTerrainCount : 0;
        internal static Terrain[] ActiveCompatibleTerrains =>
            s_Instance != null ? s_Instance.m_ActiveCompatibleTerrains : Array.Empty<Terrain>();

        internal SceneWorld BoundWorld => m_World;
        internal SceneArchetype StaticArchetype => m_StaticArchetype;
        internal SceneArchetype DynamicArchetype => m_DynamicArchetype;
        internal SceneArchetype WpoDeformableArchetype => m_WpoDeformableArchetype;
        internal SceneArchetype SkinnedDeformableArchetype => m_SkinnedDeformableArchetype;
        internal SceneArchetype DeformableArchetype => m_SkinnedDeformableArchetype;
        internal SceneArchetype TerrainArchetype => m_TerrainArchetype;
        internal uint ValidationRevision => m_ValidationRevision;
        internal uint MaterialAssetEventRevision => m_MaterialAssetEventRevision;
        internal uint ShaderAssetEventRevision => m_ShaderAssetEventRevision;
        internal long TotalBurstTransformUpdates => m_TotalBurstTransformUpdates;
        internal int LastFrameDynamicStepCount => m_LastFrameDynamicStepCount;
        internal int LastFrameDeformablePollCount => m_LastFrameDeformablePollCount;
        internal bool HasActiveTerrainCasters => m_HasActiveTerrainCasters;
        internal bool HasUnboundedTerrainCasters => m_HasUnboundedTerrainCasters;
        internal int CompatibleLocalCasterCount => m_ActiveCompatibleLocalCasterCount;
        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] CompatibleLocalCasters =>
            m_ActiveCompatibleLocalCasters;
        internal int CompatibleTerrainCount => m_ActiveCompatibleTerrainCount;
        internal Terrain[] CompatibleTerrains => m_ActiveCompatibleTerrains;

        internal int StaticArchetypeEntityCount => GetArchetypeEntityCount(m_StaticArchetype);
        internal int DynamicArchetypeEntityCount => GetArchetypeEntityCount(m_DynamicArchetype);
        internal int WpoDeformableArchetypeEntityCount => GetArchetypeEntityCount(m_WpoDeformableArchetype);
        internal int SkinnedDeformableArchetypeEntityCount => GetArchetypeEntityCount(m_SkinnedDeformableArchetype);
        internal int DeformableArchetypeEntityCount =>
            WpoDeformableArchetypeEntityCount + SkinnedDeformableArchetypeEntityCount;
        internal int TerrainArchetypeEntityCount => GetArchetypeEntityCount(m_TerrainArchetype);

        internal static VividUnityCasterEcsModule EnsureRegistered()
        {
            VividSceneEcsManager.EnsureInitialized();
            SceneWorld currentWorld = VividSceneEcsManager.World;
            if (s_Instance != null && !s_Instance.m_IsDisposed && ReferenceEquals(s_Instance.m_World, currentWorld))
                return s_Instance;

            if (s_Instance != null)
            {
                VividSceneEcsManager.Instance.UnregisterModule(s_Instance);
                s_Instance.Dispose();
                s_Instance = null;
            }

            s_Instance = new VividUnityCasterEcsModule();
            VividSceneEcsManager.Instance.RegisterModule(s_Instance);
            return s_Instance;
        }

        /// <summary>
        /// Ensures compatibility state (MeshRenderer/SkinnedMeshRenderer/Terrain/Material/Shader) is up
        /// to date without advancing StationaryFrames or wiping an unconsumed frame journal when called
        /// standalone outside a VividRenderPipeline frame.
        /// </summary>
        internal static void EnsureCompatibilityUpdated()
        {
            VividUnityCasterEcsModule module = EnsureRegistered();
            module.SyncCompatibilityOutsidePipelineFrame();
        }

        /// <summary>
        /// Advances one full VSM UnityCaster ingestion step (Type + Asset + Transform + Burst Fast Path +
        /// StationaryFrames settle + Deformable bounds) when called standalone outside a pipeline frame.
        /// Inside a synced VividRenderPipeline frame, returns immediately in O(1) (already synced at gate).
        /// </summary>
        internal static VividUnityCasterEcsModule EnsureFrameStepSynced()
        {
            VividUnityCasterEcsModule module = EnsureRegistered();
            if (!VividSceneEcsManager.Instance.SyncDomainIfOutsidePipelineFrame(module))
            {
                // Already inside a synced pipeline frame: still flush any synthetic test transform
                // notifications or late validation dirtiness without re-draining ObjectDispatcher.
                module.FlushLateStateInsidePipelineFrame();
            }
            return module;
        }

        internal static void ResetForDomainReload()
        {
            VividUnityCasterEcsModule instance = s_Instance;
            s_Instance = null;
            if (instance == null)
                return;

            if (VividSceneEcsManager.IsInitialized)
                VividSceneEcsManager.Instance.UnregisterModule(instance);
            instance.Dispose();
        }

        internal bool TryGetManagedRenderer(EntityId entityId, out Renderer renderer)
        {
            return m_ManagedRenderersById.TryGetValue(entityId, out renderer);
        }

        internal bool TryGetManagedTerrain(EntityId entityId, out Terrain terrain)
        {
            return m_ManagedTerrainsById.TryGetValue(entityId, out terrain);
        }

        internal void NotifyTransformMovedForTests(EntityId rendererEntityId)
        {
            if (m_IsDisposed || rendererEntityId.Equals(EntityId.None))
                return;

            if (m_ManagedRenderersById.ContainsKey(rendererEntityId))
                m_PendingForcedTransformIds.Add(rendererEntityId);
        }

        public void Register(SceneWorld world)
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividUnityCasterEcsModule));
            if (world == null)
                throw new ArgumentNullException(nameof(world));

            m_World = world;
            InitializeArchetypes(world);

            if (!m_TrackersRegistered)
            {
                // Register before bootstrapping so changes occurring during/after bootstrap are never missed.
                ObjectDispatcherService.RegisterObjectTracker(m_MeshRendererTracker);
                ObjectDispatcherService.RegisterObjectTracker(m_SkinnedMeshRendererTracker);
                ObjectDispatcherService.RegisterObjectTracker(m_TerrainTracker);
                ObjectDispatcherService.RegisterTransformTracker(m_MeshTransforms);
                ObjectDispatcherService.RegisterTransformTracker(m_SkinnedTransforms);
                m_TrackersRegistered = true;
            }

            if (!m_AssetBusSubscribed)
            {
                AssetRevisionBus.Subscribe(VividTrackedAssetKind.Material, this);
                AssetRevisionBus.Subscribe(VividTrackedAssetKind.Shader, this);
                m_AssetBusSubscribed = true;
            }

            if (!m_TerrainCallbackSubscribed)
            {
                TerrainCallbacks.heightmapChanged += OnTerrainHeightmapChanged;
                m_TerrainCallbackSubscribed = true;
            }

            BootstrapExistingSceneCasters(world);
        }

        public void OnBeforeIngestion(SceneWorld world, uint frameNumber)
        {
            m_World = world;
            m_CurrentIngestionFrameNumber = frameNumber;
            m_LastFrameDynamicStepCount = 0;
            m_LastFrameDeformablePollCount = 0;
        }

        public void OnAfterIngestion(SceneWorld world, uint frameNumber)
        {
            m_World = world;
            m_CurrentIngestionFrameNumber = frameNumber;

            if (m_ValidationDirty)
                ValidateAndSyncEcs(world, frameNumber);

            if (m_PendingForcedTransformIds.Count > 0)
                FlushPendingForcedTransforms(world, frameNumber);

            AdvanceDynamicRigidStationaryFrames(world, frameNumber);
            UpdateDeformableCasterBounds(world, frameNumber);
        }

        public void SyncTrackedChannelsOutsidePipelineFrame()
        {
            if (m_IsDisposed || !m_TrackersRegistered)
                return;

            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(MeshRenderer));
            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(SkinnedMeshRenderer));
            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(Terrain));
            AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Material);
            AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Shader);
            ObjectDispatcherService.EnsureTransformSyncedIfOutsidePipelineFrame(typeof(MeshRenderer));
            ObjectDispatcherService.EnsureTransformSyncedIfOutsidePipelineFrame(typeof(SkinnedMeshRenderer));
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || sceneHandle == 0)
                return;

            bool removedAny = false;

            int writeRenderer = 0;
            for (int readIdx = 0; readIdx < m_TrackedRendererCount; readIdx++)
            {
                TrackedActiveRenderer tracked = m_TrackedRenderers[readIdx];
                if (tracked.SceneHandle == sceneHandle)
                {
                    m_TrackedRendererSlotById.Remove(tracked.EntityId);
                    m_ManagedRenderersById.Remove(tracked.EntityId);
                    RemoveAssetBindingsForCaster(tracked.EntityId);
                    removedAny = true;
                    continue;
                }

                if (writeRenderer != readIdx)
                {
                    m_TrackedRenderers[writeRenderer] = tracked;
                    m_TrackedRendererSlotById[tracked.EntityId] = writeRenderer;
                }
                writeRenderer++;
            }
            if (writeRenderer < m_TrackedRendererCount)
            {
                Array.Clear(m_TrackedRenderers, writeRenderer, m_TrackedRendererCount - writeRenderer);
                m_TrackedRendererCount = writeRenderer;
            }

            int writeTerrain = 0;
            for (int readIdx = 0; readIdx < m_TrackedTerrainCount; readIdx++)
            {
                TrackedActiveTerrain tracked = m_TrackedTerrains[readIdx];
                if (tracked.SceneHandle == sceneHandle)
                {
                    m_TrackedTerrainSlotById.Remove(tracked.EntityId);
                    m_ManagedTerrainsById.Remove(tracked.EntityId);
                    RemoveAssetBindingsForCaster(tracked.EntityId);
                    removedAny = true;
                    continue;
                }

                if (writeTerrain != readIdx)
                {
                    m_TrackedTerrains[writeTerrain] = tracked;
                    m_TrackedTerrainSlotById[tracked.EntityId] = writeTerrain;
                }
                writeTerrain++;
            }
            if (writeTerrain < m_TrackedTerrainCount)
            {
                Array.Clear(m_TrackedTerrains, writeTerrain, m_TrackedTerrainCount - writeTerrain);
                m_TrackedTerrainCount = writeTerrain;
            }

            if (removedAny)
                m_ValidationDirty = true;
        }

        void IAssetRevisionListener.OnAssetChanges(
            VividTrackedAssetKind kind,
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed)
                return;

            if (changedIds.Length == 0 && destroyedIds.Length == 0)
                return;

            using (s_AssetChangesMarker.Auto())
            {
                if (kind == VividTrackedAssetKind.Shader)
                {
                    VirtualShadowMapUnityCasterCompatibility.InvalidateShaderCaches(changedIds, destroyedIds);
                    m_ShaderAssetEventRevision = SceneVersionUtility.Next(m_ShaderAssetEventRevision);
                }
                else if (kind == VividTrackedAssetKind.Material)
                {
                    VirtualShadowMapUnityCasterCompatibility.InvalidateMaterialCaches(changedIds, destroyedIds);
                    m_MaterialAssetEventRevision = SceneVersionUtility.Next(m_MaterialAssetEventRevision);
                }
                else
                {
                    return;
                }

                Dictionary<EntityId, List<EntityId>> reverseMap = kind == VividTrackedAssetKind.Material
                    ? m_MaterialToCasters
                    : m_ShaderToCasters;
                if (reverseMap.Count == 0)
                    return;

                MarkAffectedCastersDirty(reverseMap, destroyedIds);
                MarkAffectedCastersDirty(reverseMap, changedIds);
            }
        }

        private void SyncCompatibilityOutsidePipelineFrame()
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (!ObjectDispatcherService.IsInsideSyncedPipelineFrame && !ObjectDispatcherService.IsDraining)
            {
                ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(MeshRenderer));
                ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(SkinnedMeshRenderer));
                ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(Terrain));
                AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Material);
                AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Shader);
            }

            if (m_ValidationDirty)
                ValidateAndSyncEcs(m_World, m_CurrentIngestionFrameNumber);
        }

        private void FlushLateStateInsidePipelineFrame()
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (!m_ValidationDirty && m_PendingForcedTransformIds.Count == 0)
                return;

            bool openedScope = false;
            if (!m_World.IsInIngestionScope)
            {
                m_World.BeginAdditiveIngestionScope();
                openedScope = true;
            }

            try
            {
                if (m_ValidationDirty)
                    ValidateAndSyncEcs(m_World, m_CurrentIngestionFrameNumber);

                if (m_PendingForcedTransformIds.Count > 0)
                    FlushPendingForcedTransforms(m_World, m_CurrentIngestionFrameNumber);
            }
            finally
            {
                if (openedScope)
                    m_World.EndIngestionScope();
            }
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            Span<SceneComponentType> staticTypes = stackalloc SceneComponentType[9];
            staticTypes[0] = SceneComponentType.Of<SceneObjectMeta>();
            staticTypes[1] = SceneComponentType.Of<SceneWorldTransform>();
            staticTypes[2] = SceneComponentType.Of<ScenePreviousWorldTransform>();
            staticTypes[3] = SceneComponentType.Of<SceneLocalBounds>();
            staticTypes[4] = SceneComponentType.Of<SceneWorldBounds>();
            staticTypes[5] = SceneComponentType.Of<ScenePreviousWorldBounds>();
            staticTypes[6] = SceneComponentType.Of<SceneUnityCasterHeader>();
            staticTypes[7] = SceneComponentType.Of<SceneActiveTag>();
            staticTypes[8] = SceneComponentType.Of<SceneStaticTag>();
            m_StaticArchetype = world.GetOrCreateArchetype(staticTypes, SceneChunkAllocationPolicy.Adaptive);

            Span<SceneComponentType> dynamicTypes = stackalloc SceneComponentType[9];
            dynamicTypes[0] = SceneComponentType.Of<SceneObjectMeta>();
            dynamicTypes[1] = SceneComponentType.Of<SceneWorldTransform>();
            dynamicTypes[2] = SceneComponentType.Of<ScenePreviousWorldTransform>();
            dynamicTypes[3] = SceneComponentType.Of<SceneLocalBounds>();
            dynamicTypes[4] = SceneComponentType.Of<SceneWorldBounds>();
            dynamicTypes[5] = SceneComponentType.Of<ScenePreviousWorldBounds>();
            dynamicTypes[6] = SceneComponentType.Of<SceneUnityCasterHeader>();
            dynamicTypes[7] = SceneComponentType.Of<SceneActiveTag>();
            dynamicTypes[8] = SceneComponentType.Of<SceneDynamicTag>();
            m_DynamicArchetype = world.GetOrCreateArchetype(dynamicTypes, SceneChunkAllocationPolicy.Adaptive);

            Span<SceneComponentType> wpoDeformableTypes = stackalloc SceneComponentType[10];
            wpoDeformableTypes[0] = SceneComponentType.Of<SceneObjectMeta>();
            wpoDeformableTypes[1] = SceneComponentType.Of<SceneWorldTransform>();
            wpoDeformableTypes[2] = SceneComponentType.Of<ScenePreviousWorldTransform>();
            wpoDeformableTypes[3] = SceneComponentType.Of<SceneLocalBounds>();
            wpoDeformableTypes[4] = SceneComponentType.Of<SceneWorldBounds>();
            wpoDeformableTypes[5] = SceneComponentType.Of<ScenePreviousWorldBounds>();
            wpoDeformableTypes[6] = SceneComponentType.Of<SceneUnityCasterHeader>();
            wpoDeformableTypes[7] = SceneComponentType.Of<SceneActiveTag>();
            wpoDeformableTypes[8] = SceneComponentType.Of<SceneDynamicTag>();
            wpoDeformableTypes[9] = SceneComponentType.Of<SceneDeformableTag>();
            m_WpoDeformableArchetype = world.GetOrCreateArchetype(wpoDeformableTypes, SceneChunkAllocationPolicy.Adaptive);

            Span<SceneComponentType> skinnedDeformableTypes = stackalloc SceneComponentType[11];
            skinnedDeformableTypes[0] = SceneComponentType.Of<SceneObjectMeta>();
            skinnedDeformableTypes[1] = SceneComponentType.Of<SceneWorldTransform>();
            skinnedDeformableTypes[2] = SceneComponentType.Of<ScenePreviousWorldTransform>();
            skinnedDeformableTypes[3] = SceneComponentType.Of<SceneLocalBounds>();
            skinnedDeformableTypes[4] = SceneComponentType.Of<SceneWorldBounds>();
            skinnedDeformableTypes[5] = SceneComponentType.Of<ScenePreviousWorldBounds>();
            skinnedDeformableTypes[6] = SceneComponentType.Of<SceneUnityCasterHeader>();
            skinnedDeformableTypes[7] = SceneComponentType.Of<SceneActiveTag>();
            skinnedDeformableTypes[8] = SceneComponentType.Of<SceneDynamicTag>();
            skinnedDeformableTypes[9] = SceneComponentType.Of<SceneDeformableTag>();
            skinnedDeformableTypes[10] = SceneComponentType.Of<SceneSkinnedTag>();
            m_SkinnedDeformableArchetype = world.GetOrCreateArchetype(skinnedDeformableTypes, SceneChunkAllocationPolicy.Adaptive);

            Span<SceneComponentType> terrainTypes = stackalloc SceneComponentType[7];
            terrainTypes[0] = SceneComponentType.Of<SceneObjectMeta>();
            terrainTypes[1] = SceneComponentType.Of<SceneWorldTransform>();
            terrainTypes[2] = SceneComponentType.Of<SceneWorldBounds>();
            terrainTypes[3] = SceneComponentType.Of<ScenePreviousWorldBounds>();
            terrainTypes[4] = SceneComponentType.Of<SceneUnityCasterTerrainHeader>();
            terrainTypes[5] = SceneComponentType.Of<SceneActiveTag>();
            terrainTypes[6] = SceneComponentType.Of<SceneStaticTag>();
            m_TerrainArchetype = world.GetOrCreateArchetype(terrainTypes, SceneChunkAllocationPolicy.Adaptive);
        }

        private void EnsureArchetypesBound(SceneWorld world)
        {
            if (!m_StaticArchetype.IsValid || m_StaticArchetype.WorldId != world.WorldId)
                InitializeArchetypes(world);
        }

        private void BootstrapExistingSceneCasters(SceneWorld world)
        {
            using (s_BootstrapMarker.Auto())
            {
                var seedIds = new NativeList<EntityId>(256, Allocator.Temp);
                try
                {
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(MeshRenderer), seedIds);
                    if (seedIds.Length > 0)
                        IngestChangedRendererIds(seedIds.AsArray());

                    seedIds.Clear();
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(SkinnedMeshRenderer), seedIds);
                    if (seedIds.Length > 0)
                        IngestChangedRendererIds(seedIds.AsArray());

                    seedIds.Clear();
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(Terrain), seedIds);
                    if (seedIds.Length > 0)
                        IngestChangedTerrainIds(seedIds.AsArray());
                }
                finally
                {
                    seedIds.Dispose();
                }

                m_ValidationDirty = true;
                ValidateAndSyncEcs(world, m_CurrentIngestionFrameNumber);
            }
        }

        private void ProcessRendererChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed)
                return;

            for (int i = 0; i < s_RendererChangeObservers.Count; i++)
                s_RendererChangeObservers[i].OnRendererEntityChanges(changedIds, destroyedIds);

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                EntityId id = destroyedIds[i];
                if (RemoveTrackedRenderer(id))
                {
                    m_World?.DestroyEntityByUnityId(id, SceneDomainMask.UnityCaster);
                    m_ValidationDirty = true;
                }
            }

            if (changedIds.Length > 0)
                IngestChangedRendererIds(changedIds);
        }

        private void IngestChangedRendererIds(NativeArray<EntityId> changedIds)
        {
            for (int i = 0; i < changedIds.Length; i++)
            {
                EntityId entityId = changedIds[i];
                if (entityId.Equals(EntityId.None))
                    continue;

                Renderer renderer = Resources.EntityIdToObject(entityId) as Renderer;
                if (!VirtualShadowMapUnityCasterCompatibility.IsActiveSceneRendererCaster(renderer))
                {
                    if (RemoveTrackedRenderer(entityId))
                    {
                        m_World?.DestroyEntityByUnityId(entityId, SceneDomainMask.UnityCaster);
                        m_ValidationDirty = true;
                    }
                    continue;
                }

                TrackedActiveRenderer snapshot = BuildRendererSnapshot(entityId, renderer);
                if (m_TrackedRendererSlotById.TryGetValue(entityId, out int slot))
                {
                    if (HasRendererSnapshotChanged(in m_TrackedRenderers[slot], in snapshot))
                    {
                        m_TrackedRenderers[slot] = snapshot;
                        m_ManagedRenderersById[entityId] = renderer;
                        m_DirtyCompatibilityIds.Add(entityId);
                        m_ValidationDirty = true;
                    }
                }
                else
                {
                    AddTrackedRenderer(in snapshot);
                    m_DirtyCompatibilityIds.Add(entityId);
                    m_ValidationDirty = true;
                }
            }
        }

        private void ProcessTerrainChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed)
                return;

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                EntityId id = destroyedIds[i];
                if (RemoveTrackedTerrain(id))
                {
                    m_World?.DestroyEntityByUnityId(id, SceneDomainMask.UnityCaster);
                    m_ValidationDirty = true;
                }
            }

            if (changedIds.Length > 0)
                IngestChangedTerrainIds(changedIds);
        }

        private void IngestChangedTerrainIds(NativeArray<EntityId> changedIds)
        {
            for (int i = 0; i < changedIds.Length; i++)
            {
                EntityId entityId = changedIds[i];
                if (entityId.Equals(EntityId.None))
                    continue;

                Terrain terrain = Resources.EntityIdToObject(entityId) as Terrain;
                if (!VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain))
                {
                    if (RemoveTrackedTerrain(entityId))
                    {
                        m_World?.DestroyEntityByUnityId(entityId, SceneDomainMask.UnityCaster);
                        m_ValidationDirty = true;
                    }
                    continue;
                }

                if (UpsertTrackedTerrain(entityId, terrain))
                {
                    m_DirtyCompatibilityIds.Add(entityId);
                    m_ValidationDirty = true;
                }
            }
        }

        internal static void NotifyTerrainCasterStateChanged(Terrain terrain)
        {
            VividUnityCasterEcsModule instance = s_Instance;
            if (instance == null || instance.m_IsDisposed || terrain == null)
                return;

            instance.RefreshSingleTerrainCaster(terrain);
        }

        private void RefreshSingleTerrainCaster(Terrain terrain)
        {
            EntityId entityId = terrain.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            if (!VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain))
            {
                if (RemoveTrackedTerrain(entityId))
                {
                    m_World?.DestroyEntityByUnityId(entityId, SceneDomainMask.UnityCaster);
                    m_ValidationDirty = true;
                }
                return;
            }

            if (UpsertTrackedTerrain(entityId, terrain))
            {
                m_DirtyCompatibilityIds.Add(entityId);
                m_ValidationDirty = true;
            }
        }

        private void OnTerrainHeightmapChanged(Terrain terrain, RectInt heightRegion, bool synched)
        {
            if (m_IsDisposed || !VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain))
                return;

            EntityId entityId = terrain.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            UpsertTrackedTerrain(entityId, terrain);
            m_DirtyCompatibilityIds.Add(entityId);
            m_ValidationDirty = true;
        }

        private void ApplyRendererTransformChanges(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            if (m_IsDisposed || m_World == null || !transformedIds.IsCreated || transformedIds.Length == 0)
                return;

            using (s_BurstTransformMarker.Auto())
            {
                EnsureArchetypesBound(m_World);

                if (localToWorldMatrices.IsCreated && localToWorldMatrices.Length >= transformedIds.Length)
                {
                    int updated = SceneTransformFastPath.ApplyTransforms(
                        m_World,
                        transformedIds,
                        localToWorldMatrices,
                        SceneDomainMask.UnityCaster,
                        m_CurrentIngestionFrameNumber);

                    if (updated > 0)
                    {
                        m_TotalBurstTransformUpdates += updated;
                        PromoteMovedStaticEntitiesToDynamic(m_World, transformedIds, m_CurrentIngestionFrameNumber);
                    }
                    return;
                }

                // Fallback path if matrices were omitted: resolve only tracked managed renderers.
                int count = transformedIds.Length;
                var resolvedIds = new NativeArray<EntityId>(count, Allocator.TempJob);
                var resolvedMatrices = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
                int writeCount = 0;
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        EntityId id = transformedIds[i];
                        if (m_ManagedRenderersById.TryGetValue(id, out Renderer r) && r != null)
                        {
                            resolvedIds[writeCount] = id;
                            resolvedMatrices[writeCount] = r.localToWorldMatrix;
                            writeCount++;
                        }
                    }

                    if (writeCount > 0)
                    {
                        NativeArray<EntityId> idSlice = resolvedIds.GetSubArray(0, writeCount);
                        NativeArray<Matrix4x4> matSlice = resolvedMatrices.GetSubArray(0, writeCount);
                        int updated = SceneTransformFastPath.ApplyTransforms(
                            m_World,
                            idSlice,
                            matSlice,
                            SceneDomainMask.UnityCaster,
                            m_CurrentIngestionFrameNumber);

                        if (updated > 0)
                        {
                            m_TotalBurstTransformUpdates += updated;
                            PromoteMovedStaticEntitiesToDynamic(m_World, idSlice, m_CurrentIngestionFrameNumber);
                        }
                    }
                }
                finally
                {
                    resolvedIds.Dispose();
                    resolvedMatrices.Dispose();
                }
            }
        }

        private void FlushPendingForcedTransforms(SceneWorld world, uint frameNumber)
        {
            int count = m_PendingForcedTransformIds.Count;
            if (count == 0)
                return;

            EnsureArchetypesBound(world);
            var ids = new NativeArray<EntityId>(count, Allocator.TempJob);
            var mats = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
            int writeCount = 0;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    EntityId id = m_PendingForcedTransformIds[i];
                    if (!world.TryGetEntityByUnityId(id, out SceneEntity entity))
                        continue;

                    // If Burst transform fast path already processed this entity on this frame, skip.
                    if (world.TryGetComponent(entity, out ScenePreviousWorldTransform prevWt)
                        && prevWt.LastMovedFrame == frameNumber)
                    {
                        continue;
                    }

                    if (!m_ManagedRenderersById.TryGetValue(id, out Renderer renderer) || renderer == null)
                        continue;

                    ids[writeCount] = id;
                    mats[writeCount] = renderer.localToWorldMatrix;
                    writeCount++;
                }

                if (writeCount > 0)
                {
                    NativeArray<EntityId> idSlice = ids.GetSubArray(0, writeCount);
                    NativeArray<Matrix4x4> matSlice = mats.GetSubArray(0, writeCount);
                    int updated = SceneTransformFastPath.ApplyTransforms(
                        world,
                        idSlice,
                        matSlice,
                        SceneDomainMask.UnityCaster,
                        frameNumber);

                    if (updated > 0)
                    {
                        m_TotalBurstTransformUpdates += updated;
                        PromoteMovedStaticEntitiesToDynamic(world, idSlice, frameNumber);
                    }
                    else
                    {
                        // Synthetic test notified a move without changing matrix: still force dynamic promotion
                        // and journal TransformChanged | BoundsChanged so transition semantics remain testable.
                        for (int i = 0; i < writeCount; i++)
                        {
                            if (!world.TryGetEntityByUnityId(idSlice[i], out SceneEntity entity))
                                continue;

                            if (world.TryGetComponent(entity, out ScenePreviousWorldTransform prevWt))
                            {
                                prevWt.LastMovedFrame = frameNumber;
                                prevWt.StationaryFrames = 0u;
                                world.SetComponent(
                                    entity,
                                    in prevWt,
                                    SceneEntityChangeFlags.TransformChanged | SceneEntityChangeFlags.BoundsChanged,
                                    SceneDomainMask.UnityCaster);
                            }

                            if (world.TryGetArchetype(entity, out SceneArchetype arch)
                                && arch.Equals(m_StaticArchetype))
                            {
                                PromoteStaticEntityToDynamic(world, entity);
                            }
                        }
                    }
                }
            }
            finally
            {
                ids.Dispose();
                mats.Dispose();
                m_PendingForcedTransformIds.Clear();
            }
        }

        private void PromoteMovedStaticEntitiesToDynamic(
            SceneWorld world,
            NativeArray<EntityId> transformedIds,
            uint frameNumber)
        {
            m_PromoteToDynamicScratch.Clear();
            for (int i = 0; i < transformedIds.Length; i++)
            {
                if (!world.TryGetEntityByUnityId(transformedIds[i], out SceneEntity entity))
                    continue;
                if (!world.TryGetArchetype(entity, out SceneArchetype arch) || !arch.Equals(m_StaticArchetype))
                    continue;
                if (world.GetComponent<ScenePreviousWorldTransform>(entity).LastMovedFrame == frameNumber)
                    m_PromoteToDynamicScratch.Add(entity);
            }

            for (int i = 0; i < m_PromoteToDynamicScratch.Count; i++)
                PromoteStaticEntityToDynamic(world, m_PromoteToDynamicScratch[i]);
            m_PromoteToDynamicScratch.Clear();
        }

        private void PromoteStaticEntityToDynamic(SceneWorld world, SceneEntity entity)
        {
            if (!world.Exists(entity))
                return;
            if (!world.TryGetArchetype(entity, out SceneArchetype arch) || !arch.Equals(m_StaticArchetype))
                return;

            SceneUnityCasterHeader header = world.GetComponent<SceneUnityCasterHeader>(entity);
            header.Flags &= ~(uint)SceneUnityCasterFlags.IsStaticLayer;
            world.SetComponent(entity, in header);

            SceneObjectMeta meta = world.GetComponent<SceneObjectMeta>(entity);
            meta.Flags &= ~(uint)SceneObjectFlags.StaticAuthoring;
            world.SetComponent(entity, in meta);

            world.SetEntityArchetype(entity, m_DynamicArchetype, SceneDomainMask.UnityCaster);
        }

        private void SettleDynamicEntityToStatic(SceneWorld world, SceneEntity entity)
        {
            if (!world.Exists(entity))
                return;
            if (!world.TryGetArchetype(entity, out SceneArchetype arch) || !arch.Equals(m_DynamicArchetype))
                return;

            SceneUnityCasterHeader header = world.GetComponent<SceneUnityCasterHeader>(entity);
            header.Flags |= (uint)SceneUnityCasterFlags.IsStaticLayer;
            world.SetComponent(entity, in header);

            SceneObjectMeta meta = world.GetComponent<SceneObjectMeta>(entity);
            meta.Flags |= (uint)SceneObjectFlags.StaticAuthoring;
            world.SetComponent(entity, in meta);

            world.SetEntityArchetype(entity, m_StaticArchetype, SceneDomainMask.UnityCaster);
        }

        /// <summary>
        /// Visits ONLY UnityCasterDynamicArchetype (moving/settling rigid casters + non-conservative
        /// rigid casters). Settled static casters in UnityCasterStaticArchetype are NEVER touched.
        /// </summary>
        private void AdvanceDynamicRigidStationaryFrames(SceneWorld world, uint frameNumber)
        {
            if (!m_DynamicArchetype.IsValid || m_DynamicArchetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(m_DynamicArchetype);
            if (storage.Chunks.Count == 0)
                return;

            using (s_AdvanceDynamicMarker.Auto())
            {
                int wtTypeIndex = SceneComponentType.Of<SceneWorldTransform>().TypeIndex;
                int prevWtTypeIndex = SceneComponentType.Of<ScenePreviousWorldTransform>().TypeIndex;
                int wbTypeIndex = SceneComponentType.Of<SceneWorldBounds>().TypeIndex;
                int prevWbTypeIndex = SceneComponentType.Of<ScenePreviousWorldBounds>().TypeIndex;
                int headerTypeIndex = SceneComponentType.Of<SceneUnityCasterHeader>().TypeIndex;
                int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;

                m_SettleToStaticScratch.Clear();
                SceneFrameChangeJournal journal = world.ChangeJournal;
                uint writeVersion = world.ReserveWriteVersion();

                for (int c = 0; c < storage.Chunks.Count; c++)
                {
                    SceneChunkStorage chunk = storage.Chunks[c];
                    int count = chunk.Count;
                    for (int row = 0; row < count; row++)
                    {
                        m_LastFrameDynamicStepCount++;
                        SceneEntity entity = chunk.GetEntity(row);
                        ScenePreviousWorldTransform prevWt = chunk.Get<ScenePreviousWorldTransform>(row, prevWtTypeIndex);
                        if (prevWt.LastMovedFrame == frameNumber)
                            continue;

                        SceneUnityCasterHeader header = chunk.Get<SceneUnityCasterHeader>(row, headerTypeIndex);
                        SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                        SceneWorldBounds wb = chunk.Get<SceneWorldBounds>(row, wbTypeIndex);

                        if (header.IsRigidConservative)
                        {
                            if (prevWt.StationaryFrames < uint.MaxValue)
                                prevWt.StationaryFrames++;

                            if (prevWt.StationaryFrames == 1u)
                            {
                                SceneWorldTransform wt = chunk.Get<SceneWorldTransform>(row, wtTypeIndex);
                                prevWt.PrevLocalToWorld = wt.LocalToWorld;
                                var syncedPrevBounds = new ScenePreviousWorldBounds
                                {
                                    Min = wb.Min,
                                    Padding0 = 0.0f,
                                    Max = wb.Max,
                                    BoundsFlags = wb.BoundsFlags,
                                };
                                chunk.Set(row, prevWbTypeIndex, in syncedPrevBounds);
                                chunk.MarkChanged(prevWbTypeIndex, writeVersion);
                            }

                            chunk.Set(row, prevWtTypeIndex, in prevWt);
                            chunk.MarkChanged(prevWtTypeIndex, writeVersion);

                            if (prevWt.StationaryFrames >= VirtualShadowMapUnityCasterScene.StationarySettleFrames)
                            {
                                m_SettleToStaticScratch.Add(entity);
                            }
                            else
                            {
                                journal.Record(
                                    entity,
                                    meta.UnityEntityId,
                                    SceneEntityChangeFlags.BoundsChanged,
                                    SceneDomainMask.UnityCaster);
                            }
                        }
                        else
                        {
                            // Non-conservative rigid caster remains always Dynamic; emit bounds invalidation.
                            var syncedPrevBounds = new ScenePreviousWorldBounds
                            {
                                Min = wb.Min,
                                Padding0 = 0.0f,
                                Max = wb.Max,
                                BoundsFlags = wb.BoundsFlags,
                            };
                            chunk.Set(row, prevWbTypeIndex, in syncedPrevBounds);
                            chunk.MarkChanged(prevWbTypeIndex, writeVersion);
                            journal.Record(
                                entity,
                                meta.UnityEntityId,
                                SceneEntityChangeFlags.BoundsChanged,
                                SceneDomainMask.UnityCaster);
                        }
                    }
                }

                for (int i = 0; i < m_SettleToStaticScratch.Count; i++)
                    SettleDynamicEntityToStatic(world, m_SettleToStaticScratch[i]);
                m_SettleToStaticScratch.Clear();
            }
        }

        /// <summary>
        /// Isolates per-frame managed bounds polling STRICTLY to SkinnedDeformableArchetype
        /// (SkinnedMeshRenderer / degenerate mesh-less deformable casters). WPO-only MeshRenderers
        /// (WpoDeformableArchetype) and rigid Static casters are NEVER polled on the main thread:
        /// WPO bounds are updated via Burst SceneTransformFastPath on transform moves and retained
        /// in VirtualShadowMapUnityCasterScene's persistent deformable invalidation cache.
        /// Journal entries are emitted ONLY when the world AABB actually changed (delta-only).
        /// </summary>
        private void UpdateDeformableCasterBounds(SceneWorld world, uint frameNumber)
        {
            if (!m_SkinnedDeformableArchetype.IsValid || m_SkinnedDeformableArchetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(m_SkinnedDeformableArchetype);
            if (storage.Chunks.Count == 0)
                return;

            using (s_PollDeformableMarker.Auto())
            {
                int prevWtTypeIndex = SceneComponentType.Of<ScenePreviousWorldTransform>().TypeIndex;
                int wbTypeIndex = SceneComponentType.Of<SceneWorldBounds>().TypeIndex;
                int prevWbTypeIndex = SceneComponentType.Of<ScenePreviousWorldBounds>().TypeIndex;
                int headerTypeIndex = SceneComponentType.Of<SceneUnityCasterHeader>().TypeIndex;
                int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;

                SceneFrameChangeJournal journal = world.ChangeJournal;
                uint writeVersion = 0u;

                for (int c = 0; c < storage.Chunks.Count; c++)
                {
                    SceneChunkStorage chunk = storage.Chunks[c];
                    int count = chunk.Count;
                    for (int row = 0; row < count; row++)
                    {
                        m_LastFrameDeformablePollCount++;
                        SceneEntity entity = chunk.GetEntity(row);
                        SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                        if (!m_ManagedRenderersById.TryGetValue(meta.UnityEntityId, out Renderer renderer)
                            || renderer == null
                            || !renderer.enabled
                            || renderer.forceRenderingOff)
                        {
                            continue;
                        }

                        SceneUnityCasterHeader header = chunk.Get<SceneUnityCasterHeader>(row, headerTypeIndex);
                        SceneWorldBounds oldWb = chunk.Get<SceneWorldBounds>(row, wbTypeIndex);

                        Bounds newBounds = renderer.bounds;
                        if (header.WpoPadding > 0.0f)
                            newBounds.Expand(header.WpoPadding * 2.0f);
                        SceneWorldBounds newWb = SceneUnityCasterBoundsUtility.FromUnityBounds(in newBounds, oldWb.BoundsFlags);

                        if (SceneUnityCasterBoundsUtility.AreBoundsBitEqual(in oldWb, in newWb))
                            continue;

                        if (writeVersion == 0u)
                            writeVersion = world.ReserveWriteVersion();

                        ScenePreviousWorldTransform prevWt = chunk.Get<ScenePreviousWorldTransform>(row, prevWtTypeIndex);
                        bool movedThisFrame = prevWt.LastMovedFrame == frameNumber;
                        if (!movedThisFrame)
                        {
                            var prevWb = new ScenePreviousWorldBounds
                            {
                                Min = oldWb.Min,
                                Padding0 = 0.0f,
                                Max = oldWb.Max,
                                BoundsFlags = oldWb.BoundsFlags,
                            };
                            chunk.Set(row, prevWbTypeIndex, in prevWb);
                            chunk.MarkChanged(prevWbTypeIndex, writeVersion);
                        }

                        chunk.Set(row, wbTypeIndex, in newWb);
                        chunk.MarkChanged(wbTypeIndex, writeVersion);

                        // If SceneTransformFastPath already recorded this entity on the current frame,
                        // skip appending a duplicate journal record.
                        if (!movedThisFrame)
                            journal.Record(entity, meta.UnityEntityId, SceneEntityChangeFlags.BoundsChanged, SceneDomainMask.UnityCaster);
                    }
                }
            }
        }

        private void ValidateAndSyncEcs(SceneWorld world, uint frameNumber)
        {
            using (s_ValidateSyncMarker.Auto())
            {
                EnsureArchetypesBound(world);

                VirtualShadowMapUnityCasterFailure failure = default;
                bool compatible = true;
                m_HasUnboundedCasters = false;
                m_HasActiveTerrainCasters = false;
                m_HasUnboundedTerrainCasters = false;

                Array.Clear(m_ActiveCompatibleLocalCasters, 0, m_ActiveCompatibleLocalCasterCount);
                m_ActiveCompatibleLocalCasterCount = 0;
                Array.Clear(m_ActiveCompatibleTerrains, 0, m_ActiveCompatibleTerrainCount);
                m_ActiveCompatibleTerrainCount = 0;

                try
                {
                    int rendererWrite = 0;
                    for (int readIdx = 0; readIdx < m_TrackedRendererCount; readIdx++)
                    {
                        TrackedActiveRenderer tracked = m_TrackedRenderers[readIdx];
                        Renderer renderer = tracked.Renderer;
                        if (!VirtualShadowMapUnityCasterCompatibility.IsActiveSceneRendererCaster(renderer))
                        {
                            m_TrackedRendererSlotById.Remove(tracked.EntityId);
                            m_ManagedRenderersById.Remove(tracked.EntityId);
                            RemoveAssetBindingsForCaster(tracked.EntityId);
                            world.DestroyEntityByUnityId(tracked.EntityId, SceneDomainMask.UnityCaster);
                            continue;
                        }

                        if (rendererWrite != readIdx)
                        {
                            m_TrackedRenderers[rendererWrite] = tracked;
                            m_TrackedRendererSlotById[tracked.EntityId] = rendererWrite;
                        }
                        rendererWrite++;

                        bool isMeshRenderer = renderer is MeshRenderer;
                        if (!isMeshRenderer)
                            m_HasUnboundedCasters = true;

                        Mesh sharedMesh = isMeshRenderer ? tracked.SharedMesh : null;
                        int layer = renderer.gameObject.layer;

                        m_SharedMaterialsScratch.Clear();
                        m_TempMaterialIds.Clear();
                        m_TempShaderIds.Clear();
                        renderer.GetSharedMaterials(m_SharedMaterialsScratch);

                        int entryStart = m_ActiveCompatibleLocalCasterCount;
                        float maxWpoPadding = 0.0f;
                        bool allConservative = isMeshRenderer;

                        for (int submeshIndex = 0; submeshIndex < m_SharedMaterialsScratch.Count; submeshIndex++)
                        {
                            Material material = m_SharedMaterialsScratch[submeshIndex];
                            CollectMaterialAndShaderIds(material, m_TempMaterialIds, m_TempShaderIds);

                            bool evaluated = VirtualShadowMapUnityCasterCompatibility.EvaluateMaterialForCaster(
                                material,
                                checkCompatibility: compatible,
                                out bool matConservative,
                                out bool matCompatible,
                                out Shader unsupportedShader,
                                out string unsupportedPassName,
                                out int passIndex,
                                out int pageCasterPassIndex,
                                out bool supportsInstancing,
                                out bool materialDoubleSided,
                                out float wpoPadding);

                            if (!evaluated)
                                continue;

                            if (isMeshRenderer && !matConservative)
                            {
                                allConservative = false;
                                m_HasUnboundedCasters = true;
                            }

                            if (compatible && !matCompatible)
                            {
                                failure = new VirtualShadowMapUnityCasterFailure(
                                    renderer,
                                    material,
                                    unsupportedShader,
                                    submeshIndex,
                                    unsupportedPassName,
                                    VirtualShadowMapUnityCasterFailureReason.UnsupportedShadowCasterPass);
                                compatible = false;
                            }

                            if (passIndex < 0)
                                continue;

                            if (wpoPadding > maxWpoPadding)
                                maxWpoPadding = wpoPadding;

                            if (m_ActiveCompatibleLocalCasterCount >= m_ActiveCompatibleLocalCasters.Length)
                            {
                                Array.Resize(
                                    ref m_ActiveCompatibleLocalCasters,
                                    Mathf.NextPowerOfTwo(m_ActiveCompatibleLocalCasterCount + 1));
                            }

                            m_ActiveCompatibleLocalCasters[m_ActiveCompatibleLocalCasterCount++] =
                                new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry
                                {
                                    Renderer = renderer,
                                    Material = material,
                                    SharedMesh = sharedMesh,
                                    SubmeshIndex = submeshIndex,
                                    ShadowCasterPassIndex = passIndex,
                                    PageCasterPassIndex = pageCasterPassIndex,
                                    Layer = layer,
                                    WpoPadding = wpoPadding,
                                    SupportsInstancing = supportsInstancing,
                                    MaterialDoubleSided = materialDoubleSided,
                                };
                        }

                        UpdateAssetBindingsForCaster(tracked.EntityId, m_TempMaterialIds, m_TempShaderIds);
                        m_SharedMaterialsScratch.Clear();

                        int entryCount = m_ActiveCompatibleLocalCasterCount - entryStart;
                        SyncRendererEntityToWorld(
                            world,
                            in tracked,
                            isMeshRenderer,
                            allConservative,
                            maxWpoPadding,
                            entryStart,
                            entryCount,
                            frameNumber);
                    }

                    if (rendererWrite < m_TrackedRendererCount)
                    {
                        Array.Clear(m_TrackedRenderers, rendererWrite, m_TrackedRendererCount - rendererWrite);
                        m_TrackedRendererCount = rendererWrite;
                    }

                    int terrainWrite = 0;
                    for (int readIdx = 0; readIdx < m_TrackedTerrainCount; readIdx++)
                    {
                        TrackedActiveTerrain trackedTerrain = m_TrackedTerrains[readIdx];
                        Terrain terrain = trackedTerrain.Terrain;
                        if (!VirtualShadowMapUnityCasterCompatibility.IsActiveSceneTerrainCaster(terrain))
                        {
                            m_TrackedTerrainSlotById.Remove(trackedTerrain.EntityId);
                            m_ManagedTerrainsById.Remove(trackedTerrain.EntityId);
                            RemoveAssetBindingsForCaster(trackedTerrain.EntityId);
                            world.DestroyEntityByUnityId(trackedTerrain.EntityId, SceneDomainMask.UnityCaster);
                            continue;
                        }

                        if (terrainWrite != readIdx)
                        {
                            m_TrackedTerrains[terrainWrite] = trackedTerrain;
                            m_TrackedTerrainSlotById[trackedTerrain.EntityId] = terrainWrite;
                        }
                        terrainWrite++;

                        m_TempMaterialIds.Clear();
                        m_TempShaderIds.Clear();
                        CollectMaterialAndShaderIds(terrain.materialTemplate, m_TempMaterialIds, m_TempShaderIds);
                        UpdateAssetBindingsForCaster(trackedTerrain.EntityId, m_TempMaterialIds, m_TempShaderIds);

                        if (!compatible)
                        {
                            world.DestroyEntityByUnityId(trackedTerrain.EntityId, SceneDomainMask.UnityCaster);
                            continue;
                        }

                        m_HasActiveTerrainCasters = true;
                        TerrainData td = terrain.terrainData;
                        bool hasTreesOrDetails = td != null
                            && VirtualShadowMapUnityCasterCompatibility.HasTerrainTreesOrDetails(td);
                        bool canChunkIndirect = td != null
                            && terrain.drawHeightmap
                            && td.heightmapTexture != null
                            && td.heightmapResolution >= 2
                            && !(terrain.drawTreesAndFoliage && hasTreesOrDetails);

                        if (canChunkIndirect)
                        {
                            if (m_ActiveCompatibleTerrainCount >= m_ActiveCompatibleTerrains.Length)
                            {
                                Array.Resize(
                                    ref m_ActiveCompatibleTerrains,
                                    Mathf.NextPowerOfTwo(m_ActiveCompatibleTerrainCount + 1));
                            }
                            m_ActiveCompatibleTerrains[m_ActiveCompatibleTerrainCount++] = terrain;
                            SyncTerrainEntityToWorld(world, in trackedTerrain, hasTreesOrDetails, canChunkIndirect: true);
                        }
                        else
                        {
                            m_HasUnboundedTerrainCasters = true;
                            m_HasUnboundedCasters = true;
                            world.DestroyEntityByUnityId(trackedTerrain.EntityId, SceneDomainMask.UnityCaster);
                        }

                        if (!VirtualShadowMapUnityCasterCompatibility.TryValidateTerrain(
                                terrain,
                                activeOnly: true,
                                out failure))
                        {
                            compatible = false;
                        }
                    }

                    if (terrainWrite < m_TrackedTerrainCount)
                    {
                        Array.Clear(m_TrackedTerrains, terrainWrite, m_TrackedTerrainCount - terrainWrite);
                        m_TrackedTerrainCount = terrainWrite;
                    }
                }
                finally
                {
                    m_SharedMaterialsScratch.Clear();
                    m_TempMaterialIds.Clear();
                    m_TempShaderIds.Clear();
                    m_DirtyCompatibilityIds.Clear();
                }

                m_ValidationDirty = false;
                m_IsCompatible = compatible;
                m_LastFailure = compatible ? default : failure;
                m_ValidationRevision++;

                if (compatible)
                {
                    m_HasReportedFailure = false;
                    m_ReportedFailure = default;
                    return;
                }

                if (m_HasReportedFailure && m_ReportedFailure.Equals(failure))
                    return;

                m_HasReportedFailure = true;
                m_ReportedFailure = failure;
                Debug.LogError(
                    $"[VividRP] Virtual Shadow Map disabled for this frame. {VirtualShadowMapUnityCasterCompatibility.FormatFailure(failure)} Conventional CSM remains active.",
                    failure.Caster);
            }
        }

        private void SyncRendererEntityToWorld(
            SceneWorld world,
            in TrackedActiveRenderer tracked,
            bool isMeshRenderer,
            bool allConservativeBounds,
            float maxWpoPadding,
            int entryStart,
            int entryCount,
            uint frameNumber)
        {
            EntityId entityId = tracked.EntityId;
            if (entryCount <= 0)
            {
                world.DestroyEntityByUnityId(entityId, SceneDomainMask.UnityCaster);
                return;
            }

            Renderer renderer = tracked.Renderer;
            bool isSkinned = renderer is SkinnedMeshRenderer;
            bool isDeformable = isSkinned || maxWpoPadding > 0.0f;
            bool needsPerFrameBoundsPoll = isSkinned || (isDeformable && (!isMeshRenderer || tracked.SharedMesh == null));
            bool isRigidConservative = !isDeformable && isMeshRenderer && allConservativeBounds;
            bool isUnbounded = !isRigidConservative && !isDeformable;

            EntityId sharedMeshId = tracked.SharedMesh != null ? tracked.SharedMesh.GetEntityId() : EntityId.None;

            uint baseFlags = 0u;
            if (isRigidConservative) baseFlags |= (uint)SceneUnityCasterFlags.IsRigidConservative;
            if (isDeformable) baseFlags |= (uint)SceneUnityCasterFlags.IsDeformable;
            if (isSkinned) baseFlags |= (uint)SceneUnityCasterFlags.IsSkinned;
            if (tracked.HasPropertyBlock) baseFlags |= (uint)SceneUnityCasterFlags.HasPropertyBlock;
            if (isUnbounded) baseFlags |= (uint)SceneUnityCasterFlags.IsUnbounded;

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
            {
                bool startStatic = isRigidConservative;
                if (startStatic)
                    baseFlags |= (uint)SceneUnityCasterFlags.IsStaticLayer;

                SceneArchetype targetArchetype = isDeformable
                    ? (needsPerFrameBoundsPoll ? m_SkinnedDeformableArchetype : m_WpoDeformableArchetype)
                    : (startStatic ? m_StaticArchetype : m_DynamicArchetype);

                entity = world.CreateEntity(targetArchetype, entityId, SceneDomainMask.UnityCaster);

                float4x4 ltw = ToFloat4x4(renderer.localToWorldMatrix);
                SceneLocalBounds localBounds = BuildLocalBounds(tracked.SharedMesh, maxWpoPadding, isDeformable);
                SceneWorldBounds worldBounds = ComputeInitialWorldBounds(
                    renderer,
                    tracked.SharedMesh,
                    in localBounds,
                    in ltw,
                    isMeshRenderer,
                    maxWpoPadding);

                var prevWorldBounds = new ScenePreviousWorldBounds
                {
                    Min = worldBounds.Min,
                    Padding0 = 0.0f,
                    Max = worldBounds.Max,
                    BoundsFlags = worldBounds.BoundsFlags,
                };

                var meta = BuildObjectMeta(renderer, entityId, tracked.SceneHandle, tracked.Layer, startStatic, isDeformable);
                var wt = new SceneWorldTransform { LocalToWorld = ltw };
                var prevWt = new ScenePreviousWorldTransform
                {
                    PrevLocalToWorld = ltw,
                    LastMovedFrame = 0u,
                    StationaryFrames = startStatic ? uint.MaxValue : 0u,
                };
                var header = new SceneUnityCasterHeader
                {
                    SharedMeshId = sharedMeshId,
                    MaterialsSignature = tracked.MaterialsSignature,
                    WpoPadding = maxWpoPadding,
                    Layer = tracked.Layer,
                    Flags = baseFlags,
                    MaterialCount = tracked.MaterialCount,
                    EntryStart = entryStart,
                    EntryCount = entryCount,
                    ShadowCastingMode = (byte)tracked.ShadowCastingMode,
                    HasConservativeBounds = allConservativeBounds ? (byte)1 : (byte)0,
                };

                world.SetComponent(entity, in meta);
                world.SetComponent(entity, in wt);
                world.SetComponent(entity, in prevWt);
                world.SetComponent(entity, in localBounds);
                world.SetComponent(entity, in worldBounds);
                world.SetComponent(entity, in prevWorldBounds);
                world.SetComponent(entity, in header);
                return;
            }

            // Existing entity: preserve Static/Dynamic motion state unless classification changed.
            SceneUnityCasterHeader existingHeader = world.GetComponent<SceneUnityCasterHeader>(entity);
            bool wasStatic = existingHeader.IsStaticLayer;
            bool isStaticNow = isRigidConservative && wasStatic;
            if (isStaticNow)
                baseFlags |= (uint)SceneUnityCasterFlags.IsStaticLayer;

            var updatedHeader = new SceneUnityCasterHeader
            {
                SharedMeshId = sharedMeshId,
                MaterialsSignature = tracked.MaterialsSignature,
                WpoPadding = maxWpoPadding,
                Layer = tracked.Layer,
                Flags = baseFlags,
                MaterialCount = tracked.MaterialCount,
                EntryStart = entryStart,
                EntryCount = entryCount,
                ShadowCastingMode = (byte)tracked.ShadowCastingMode,
                HasConservativeBounds = allConservativeBounds ? (byte)1 : (byte)0,
            };

            bool dirtyByEvent = m_DirtyCompatibilityIds.Contains(entityId);
            bool contentChanged = dirtyByEvent || HasHeaderContentChanged(in existingHeader, in updatedHeader);

            if (!contentChanged)
            {
                // Only EntryStart index shifted due to another caster being added/removed:
                // update EntryStart silently without emitting spurious shadow invalidations.
                if (existingHeader.EntryStart != entryStart)
                    world.SetComponent(entity, in updatedHeader);
                return;
            }

            SceneArchetype desiredArchetype = isDeformable
                ? (needsPerFrameBoundsPoll ? m_SkinnedDeformableArchetype : m_WpoDeformableArchetype)
                : (isStaticNow ? m_StaticArchetype : m_DynamicArchetype);

            if (world.TryGetArchetype(entity, out SceneArchetype currentArch)
                && !currentArch.Equals(desiredArchetype))
            {
                world.SetEntityArchetype(entity, desiredArchetype, SceneDomainMask.UnityCaster);
            }

            var updatedMeta = BuildObjectMeta(renderer, entityId, tracked.SceneHandle, tracked.Layer, isStaticNow, isDeformable);
            SceneLocalBounds updatedLocalBounds = BuildLocalBounds(tracked.SharedMesh, maxWpoPadding, isDeformable);
            SceneWorldTransform currentWt = world.GetComponent<SceneWorldTransform>(entity);
            SceneWorldBounds oldWb = world.GetComponent<SceneWorldBounds>(entity);
            ScenePreviousWorldTransform curPrevWt = world.GetComponent<ScenePreviousWorldTransform>(entity);

            SceneWorldBounds updatedWorldBounds = ComputeInitialWorldBounds(
                renderer,
                tracked.SharedMesh,
                in updatedLocalBounds,
                in currentWt.LocalToWorld,
                isMeshRenderer,
                maxWpoPadding);

            if (curPrevWt.LastMovedFrame != frameNumber)
            {
                var updatedPrevWb = new ScenePreviousWorldBounds
                {
                    Min = oldWb.Min,
                    Padding0 = 0.0f,
                    Max = oldWb.Max,
                    BoundsFlags = oldWb.BoundsFlags,
                };
                world.SetComponent(entity, in updatedPrevWb);
            }

            world.SetComponent(entity, in updatedMeta);
            world.SetComponent(entity, in updatedLocalBounds);
            world.SetComponent(entity, in updatedWorldBounds);
            world.SetComponent(
                entity,
                in updatedHeader,
                SceneEntityChangeFlags.ResourcesChanged,
                SceneDomainMask.UnityCaster);
        }

        private void SyncTerrainEntityToWorld(
            SceneWorld world,
            in TrackedActiveTerrain tracked,
            bool hasTreesOrDetails,
            bool canChunkIndirect)
        {
            Terrain terrain = tracked.Terrain;
            TerrainData td = terrain.terrainData;
            if (td == null)
                return;

            EntityId entityId = tracked.EntityId;
            Vector3 tPos = terrain.GetPosition();
            Vector3 tSize = td.size;
            var tBounds = new Bounds(tPos + tSize * 0.5f, tSize);
            SceneWorldBounds wb = SceneUnityCasterBoundsUtility.FromUnityBounds(in tBounds);
            float4x4 ltw = float4x4.Translate(new float3(tPos.x, tPos.y, tPos.z));

            uint flags = (uint)SceneUnityCasterFlags.IsTerrain | (uint)SceneUnityCasterFlags.IsStaticLayer;
            if (hasTreesOrDetails) flags |= (uint)SceneUnityCasterFlags.HasTreesOrDetails;
            if (canChunkIndirect) flags |= (uint)SceneUnityCasterFlags.CanChunkIndirect;

            var header = new SceneUnityCasterTerrainHeader
            {
                TerrainDataId = td.GetEntityId(),
                MaterialTemplateId = tracked.MaterialTemplate != null ? tracked.MaterialTemplate.GetEntityId() : EntityId.None,
                Layer = tracked.Layer,
                Flags = flags,
                ShadowCastingMode = (byte)tracked.ShadowCastingMode,
                DrawTreesAndFoliage = tracked.DrawTreesAndFoliage ? (byte)1 : (byte)0,
                CanChunkIndirect = canChunkIndirect ? (byte)1 : (byte)0,
            };

            var meta = BuildObjectMeta(terrain, entityId, tracked.SceneHandle, tracked.Layer, isStatic: true, isDeformable: false);
            var wt = new SceneWorldTransform { LocalToWorld = ltw };

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
            {
                entity = world.CreateEntity(m_TerrainArchetype, entityId, SceneDomainMask.UnityCaster);
                var prevWb = new ScenePreviousWorldBounds
                {
                    Min = wb.Min,
                    Padding0 = 0.0f,
                    Max = wb.Max,
                    BoundsFlags = wb.BoundsFlags,
                };
                world.SetComponent(entity, in meta);
                world.SetComponent(entity, in wt);
                world.SetComponent(entity, in wb);
                world.SetComponent(entity, in prevWb);
                world.SetComponent(entity, in header);
                return;
            }

            SceneUnityCasterTerrainHeader existingHeader = world.GetComponent<SceneUnityCasterTerrainHeader>(entity);
            SceneWorldBounds existingWb = world.GetComponent<SceneWorldBounds>(entity);
            bool dirty = m_DirtyCompatibilityIds.Contains(entityId)
                || !SceneUnityCasterBoundsUtility.AreBoundsBitEqual(in existingWb, in wb)
                || existingHeader.TerrainDataId != header.TerrainDataId
                || existingHeader.MaterialTemplateId != header.MaterialTemplateId
                || existingHeader.Layer != header.Layer
                || existingHeader.Flags != header.Flags
                || existingHeader.ShadowCastingMode != header.ShadowCastingMode
                || existingHeader.DrawTreesAndFoliage != header.DrawTreesAndFoliage;

            if (!dirty)
                return;

            var updatedPrevWb = new ScenePreviousWorldBounds
            {
                Min = existingWb.Min,
                Padding0 = 0.0f,
                Max = existingWb.Max,
                BoundsFlags = existingWb.BoundsFlags,
            };
            world.SetComponent(entity, in meta);
            world.SetComponent(entity, in wt);
            world.SetComponent(entity, in updatedPrevWb);
            world.SetComponent(entity, in wb);
            world.SetComponent(
                entity,
                in header,
                SceneEntityChangeFlags.ResourcesChanged | SceneEntityChangeFlags.BoundsChanged,
                SceneDomainMask.UnityCaster);
        }

        private static bool HasHeaderContentChanged(
            in SceneUnityCasterHeader previous,
            in SceneUnityCasterHeader current)
        {
            return previous.SharedMeshId != current.SharedMeshId
                || previous.MaterialsSignature != current.MaterialsSignature
                || math.asuint(previous.WpoPadding) != math.asuint(current.WpoPadding)
                || previous.Layer != current.Layer
                || previous.Flags != current.Flags
                || previous.MaterialCount != current.MaterialCount
                || previous.EntryCount != current.EntryCount
                || previous.ShadowCastingMode != current.ShadowCastingMode
                || previous.HasConservativeBounds != current.HasConservativeBounds;
        }

        private static SceneObjectMeta BuildObjectMeta(
            Component component,
            EntityId entityId,
            int sceneHandle,
            int layer,
            bool isStatic,
            bool isDeformable)
        {
            uint flags = (uint)SceneObjectFlags.Active;
            if (isStatic) flags |= (uint)SceneObjectFlags.StaticAuthoring;
            if (isDeformable) flags |= (uint)SceneObjectFlags.Deformable;
            if (component != null && component.gameObject != null && VividSceneEcsManager.IsScenePreview(component.gameObject.scene))
                flags |= (uint)SceneObjectFlags.PreviewScene;

            uint layerBit = (uint)layer < 32u ? (1u << layer) : 0u;
            uint renderingLayerMask = component is Renderer r ? r.renderingLayerMask : 1u;

            return new SceneObjectMeta
            {
                UnityEntityId = entityId,
                SceneHandle = sceneHandle,
                LayerBit = layerBit,
                RenderingLayerMask = renderingLayerMask,
                Flags = flags,
            };
        }

        private static SceneLocalBounds BuildLocalBounds(Mesh sharedMesh, float wpoPadding, bool isDeformable)
        {
            float clampedWpo = math.max(wpoPadding, 0.0f);
            if (sharedMesh == null)
            {
                return new SceneLocalBounds
                {
                    Center = float3.zero,
                    WpoPadding = clampedWpo,
                    Extents = float3.zero,
                    BoundsFlags = isDeformable ? 1u : 0u,
                };
            }

            Bounds lb = sharedMesh.bounds;
            return new SceneLocalBounds
            {
                Center = new float3(lb.center.x, lb.center.y, lb.center.z),
                WpoPadding = clampedWpo,
                Extents = new float3(lb.extents.x, lb.extents.y, lb.extents.z),
                BoundsFlags = isDeformable ? 1u : 0u,
            };
        }

        private static SceneWorldBounds ComputeInitialWorldBounds(
            Renderer renderer,
            Mesh sharedMesh,
            in SceneLocalBounds localBounds,
            in float4x4 localToWorld,
            bool isMeshRenderer,
            float wpoPadding)
        {
            if (isMeshRenderer && sharedMesh != null)
            {
                SceneTransformFastPath.TransformConservativeBounds(
                    in localBounds,
                    in localToWorld,
                    out float3 min,
                    out float3 max);
                return new SceneWorldBounds
                {
                    Min = min,
                    Padding0 = 0.0f,
                    Max = max,
                    BoundsFlags = localBounds.BoundsFlags,
                };
            }

            Bounds b = renderer.bounds;
            if (wpoPadding > 0.0f)
                b.Expand(wpoPadding * 2.0f);
            return SceneUnityCasterBoundsUtility.FromUnityBounds(in b, localBounds.BoundsFlags);
        }

        private TrackedActiveRenderer BuildRendererSnapshot(EntityId entityId, Renderer renderer)
        {
            Mesh sharedMesh = ResolveSharedMeshForSnapshot(renderer);
            m_SharedMaterialsScratch.Clear();
            renderer.GetSharedMaterials(m_SharedMaterialsScratch);
            int materialCount = m_SharedMaterialsScratch.Count;
            ulong materialsSignature = (ulong)materialCount * 0xBF58476D1CE4E5B9ul;
            for (int i = 0; i < materialCount; i++)
            {
                Material mat = m_SharedMaterialsScratch[i];
                ulong matId = mat != null ? EntityId.ToULong(mat.GetEntityId()) : 0ul;
                Shader shader = mat != null ? mat.shader : null;
                ulong shaderId = shader != null ? EntityId.ToULong(shader.GetEntityId()) : 0ul;
                materialsSignature = MixHash(materialsSignature, matId);
                materialsSignature = MixHash(materialsSignature, shaderId);
            }
            m_SharedMaterialsScratch.Clear();

            Scene scene = renderer.gameObject.scene;
            return new TrackedActiveRenderer
            {
                EntityId = entityId,
                Renderer = renderer,
                SharedMesh = sharedMesh,
                SceneHandle = VividSceneEcsManager.GetSceneHandleKey(scene),
                Layer = renderer.gameObject.layer,
                ShadowCastingMode = renderer.shadowCastingMode,
                HasPropertyBlock = renderer.HasPropertyBlock(),
                MaterialCount = materialCount,
                MaterialsSignature = materialsSignature,
            };
        }

        private static bool HasRendererSnapshotChanged(
            in TrackedActiveRenderer previous,
            in TrackedActiveRenderer current)
        {
            return !ReferenceEquals(previous.Renderer, current.Renderer)
                || !ReferenceEquals(previous.SharedMesh, current.SharedMesh)
                || previous.SceneHandle != current.SceneHandle
                || previous.Layer != current.Layer
                || previous.ShadowCastingMode != current.ShadowCastingMode
                || previous.HasPropertyBlock != current.HasPropertyBlock
                || previous.MaterialCount != current.MaterialCount
                || previous.MaterialsSignature != current.MaterialsSignature;
        }

        private static TrackedActiveTerrain BuildTerrainSnapshot(EntityId entityId, Terrain terrain)
        {
            return new TrackedActiveTerrain
            {
                EntityId = entityId,
                Terrain = terrain,
                MaterialTemplate = terrain.materialTemplate,
                TerrainData = terrain.terrainData,
                SceneHandle = VividSceneEcsManager.GetSceneHandleKey(terrain.gameObject.scene),
                ShadowCastingMode = terrain.shadowCastingMode,
                Layer = terrain.gameObject.layer,
                DrawTreesAndFoliage = terrain.drawTreesAndFoliage,
            };
        }

        private static bool HasTerrainSnapshotChanged(
            in TrackedActiveTerrain previous,
            in TrackedActiveTerrain current)
        {
            return !ReferenceEquals(previous.Terrain, current.Terrain)
                || !ReferenceEquals(previous.MaterialTemplate, current.MaterialTemplate)
                || !ReferenceEquals(previous.TerrainData, current.TerrainData)
                || previous.SceneHandle != current.SceneHandle
                || previous.ShadowCastingMode != current.ShadowCastingMode
                || previous.Layer != current.Layer
                || previous.DrawTreesAndFoliage != current.DrawTreesAndFoliage;
        }

        private void AddTrackedRenderer(in TrackedActiveRenderer snapshot)
        {
            if (snapshot.EntityId.Equals(EntityId.None))
                return;

            m_ManagedRenderersById[snapshot.EntityId] = snapshot.Renderer;
            if (m_TrackedRendererSlotById.TryGetValue(snapshot.EntityId, out int existingSlot))
            {
                m_TrackedRenderers[existingSlot] = snapshot;
                return;
            }

            if (m_TrackedRendererCount >= m_TrackedRenderers.Length)
                Array.Resize(ref m_TrackedRenderers, Mathf.NextPowerOfTwo(m_TrackedRendererCount + 1));

            int slot = m_TrackedRendererCount++;
            m_TrackedRenderers[slot] = snapshot;
            m_TrackedRendererSlotById[snapshot.EntityId] = slot;
        }

        private bool RemoveTrackedRenderer(EntityId entityId)
        {
            if (entityId.Equals(EntityId.None) || !m_TrackedRendererSlotById.TryGetValue(entityId, out int slot))
                return false;

            m_TrackedRendererSlotById.Remove(entityId);
            m_ManagedRenderersById.Remove(entityId);
            RemoveAssetBindingsForCaster(entityId);

            int last = --m_TrackedRendererCount;
            if (slot != last)
            {
                TrackedActiveRenderer moved = m_TrackedRenderers[last];
                m_TrackedRenderers[slot] = moved;
                m_TrackedRendererSlotById[moved.EntityId] = slot;
            }

            m_TrackedRenderers[last] = default;
            return true;
        }

        private bool UpsertTrackedTerrain(EntityId entityId, Terrain terrain)
        {
            if (entityId.Equals(EntityId.None) || terrain == null)
                return false;

            TrackedActiveTerrain snapshot = BuildTerrainSnapshot(entityId, terrain);
            m_ManagedTerrainsById[entityId] = terrain;
            if (m_TrackedTerrainSlotById.TryGetValue(entityId, out int existingSlot))
            {
                if (!HasTerrainSnapshotChanged(in m_TrackedTerrains[existingSlot], in snapshot))
                    return false;

                m_TrackedTerrains[existingSlot] = snapshot;
                return true;
            }

            if (m_TrackedTerrainCount >= m_TrackedTerrains.Length)
                Array.Resize(ref m_TrackedTerrains, Mathf.NextPowerOfTwo(m_TrackedTerrainCount + 1));

            int slot = m_TrackedTerrainCount++;
            m_TrackedTerrains[slot] = snapshot;
            m_TrackedTerrainSlotById[entityId] = slot;
            return true;
        }

        private bool RemoveTrackedTerrain(EntityId entityId)
        {
            if (entityId.Equals(EntityId.None) || !m_TrackedTerrainSlotById.TryGetValue(entityId, out int slot))
                return false;

            m_TrackedTerrainSlotById.Remove(entityId);
            m_ManagedTerrainsById.Remove(entityId);
            RemoveAssetBindingsForCaster(entityId);

            int last = --m_TrackedTerrainCount;
            if (slot != last)
            {
                TrackedActiveTerrain moved = m_TrackedTerrains[last];
                m_TrackedTerrains[slot] = moved;
                m_TrackedTerrainSlotById[moved.EntityId] = slot;
            }

            m_TrackedTerrains[last] = default;
            return true;
        }

        private static void CollectMaterialAndShaderIds(
            Material material,
            List<EntityId> materialIds,
            List<EntityId> shaderIds)
        {
            if (material == null)
                return;

            EntityId matId = material.GetEntityId();
            if (!matId.Equals(EntityId.None) && !ContainsId(materialIds, matId))
                materialIds.Add(matId);

            Shader shader = material.shader;
            if (shader != null)
            {
                EntityId shaderId = shader.GetEntityId();
                if (!shaderId.Equals(EntityId.None) && !ContainsId(shaderIds, shaderId))
                    shaderIds.Add(shaderId);
            }
        }

        private void UpdateAssetBindingsForCaster(
            EntityId casterId,
            List<EntityId> newMaterialIds,
            List<EntityId> newShaderIds)
        {
            if (m_CasterAssetBindings.TryGetValue(casterId, out CasterAssetBindings existing))
            {
                if (AreIdListsEqual(existing.MaterialIds, newMaterialIds)
                    && AreIdListsEqual(existing.ShaderIds, newShaderIds))
                {
                    return;
                }

                UnlinkBindings(casterId, existing);
                existing.MaterialIds.Clear();
                existing.ShaderIds.Clear();
                CopyIds(newMaterialIds, existing.MaterialIds);
                CopyIds(newShaderIds, existing.ShaderIds);
                LinkBindings(casterId, existing);
                return;
            }

            if (newMaterialIds.Count == 0 && newShaderIds.Count == 0)
                return;

            CasterAssetBindings binding = m_BindingPool.Count > 0 ? m_BindingPool.Pop() : new CasterAssetBindings();
            binding.MaterialIds.Clear();
            binding.ShaderIds.Clear();
            CopyIds(newMaterialIds, binding.MaterialIds);
            CopyIds(newShaderIds, binding.ShaderIds);
            m_CasterAssetBindings[casterId] = binding;
            LinkBindings(casterId, binding);
        }

        private void RemoveAssetBindingsForCaster(EntityId casterId)
        {
            if (!m_CasterAssetBindings.TryGetValue(casterId, out CasterAssetBindings binding))
                return;

            m_CasterAssetBindings.Remove(casterId);
            UnlinkBindings(casterId, binding);
            binding.MaterialIds.Clear();
            binding.ShaderIds.Clear();
            m_BindingPool.Push(binding);
        }

        private void LinkBindings(EntityId casterId, CasterAssetBindings binding)
        {
            for (int i = 0; i < binding.MaterialIds.Count; i++)
                AddReverseEntry(m_MaterialToCasters, binding.MaterialIds[i], casterId);
            for (int i = 0; i < binding.ShaderIds.Count; i++)
                AddReverseEntry(m_ShaderToCasters, binding.ShaderIds[i], casterId);
        }

        private void UnlinkBindings(EntityId casterId, CasterAssetBindings binding)
        {
            for (int i = 0; i < binding.MaterialIds.Count; i++)
                RemoveReverseEntry(m_MaterialToCasters, binding.MaterialIds[i], casterId);
            for (int i = 0; i < binding.ShaderIds.Count; i++)
                RemoveReverseEntry(m_ShaderToCasters, binding.ShaderIds[i], casterId);
        }

        private void AddReverseEntry(Dictionary<EntityId, List<EntityId>> map, EntityId assetId, EntityId casterId)
        {
            if (!map.TryGetValue(assetId, out List<EntityId> list))
            {
                list = m_IdListPool.Count > 0 ? m_IdListPool.Pop() : new List<EntityId>(4);
                list.Clear();
                map[assetId] = list;
            }

            if (!ContainsId(list, casterId))
                list.Add(casterId);
        }

        private void RemoveReverseEntry(Dictionary<EntityId, List<EntityId>> map, EntityId assetId, EntityId casterId)
        {
            if (!map.TryGetValue(assetId, out List<EntityId> list))
                return;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].Equals(casterId))
                {
                    int last = list.Count - 1;
                    list[i] = list[last];
                    list.RemoveAt(last);
                    break;
                }
            }

            if (list.Count == 0)
            {
                map.Remove(assetId);
                m_IdListPool.Push(list);
            }
        }

        private void MarkAffectedCastersDirty(
            Dictionary<EntityId, List<EntityId>> reverseMap,
            NativeArray<EntityId> assetIds)
        {
            for (int i = 0; i < assetIds.Length; i++)
            {
                if (!reverseMap.TryGetValue(assetIds[i], out List<EntityId> casters))
                    continue;

                for (int c = 0; c < casters.Count; c++)
                    m_DirtyCompatibilityIds.Add(casters[c]);
                m_ValidationDirty = true;
            }
        }

        private int GetArchetypeEntityCount(SceneArchetype archetype)
        {
            if (m_IsDisposed || m_World == null || !archetype.IsValid || archetype.WorldId != m_World.WorldId)
                return 0;

            SceneArchetypeStorage storage = m_World.GetStorage(archetype);
            int total = 0;
            for (int c = 0; c < storage.Chunks.Count; c++)
                total += storage.Chunks[c].Count;
            return total;
        }

        private static Mesh ResolveSharedMeshForSnapshot(Renderer renderer)
        {
            if (renderer is MeshRenderer meshRenderer && meshRenderer.TryGetComponent(out MeshFilter meshFilter))
                return meshFilter.sharedMesh;
            if (renderer is SkinnedMeshRenderer skinnedMeshRenderer)
                return skinnedMeshRenderer.sharedMesh;
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong MixHash(ulong hash, ulong value)
        {
            hash ^= value + 0x9E3779B97F4A7C15ul + (hash << 6) + (hash >> 2);
            return hash;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float4x4 ToFloat4x4(in Matrix4x4 m)
        {
            return new float4x4(
                m.m00, m.m01, m.m02, m.m03,
                m.m10, m.m11, m.m12, m.m13,
                m.m20, m.m21, m.m22, m.m23,
                m.m30, m.m31, m.m32, m.m33);
        }

        private static bool ContainsId(List<EntityId> list, EntityId id)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Equals(id))
                    return true;
            }
            return false;
        }

        private static bool AreIdListsEqual(List<EntityId> a, List<EntityId> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                    return false;
            }
            return true;
        }

        private static void CopyIds(List<EntityId> src, List<EntityId> dst)
        {
            for (int i = 0; i < src.Count; i++)
                dst.Add(src[i]);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;

            if (m_TerrainCallbackSubscribed)
            {
                TerrainCallbacks.heightmapChanged -= OnTerrainHeightmapChanged;
                m_TerrainCallbackSubscribed = false;
            }

            if (m_AssetBusSubscribed)
            {
                AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Material, this);
                AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Shader, this);
                m_AssetBusSubscribed = false;
            }

            if (m_TrackersRegistered)
            {
                ObjectDispatcherService.UnregisterObjectTracker(m_MeshRendererTracker);
                ObjectDispatcherService.UnregisterObjectTracker(m_SkinnedMeshRendererTracker);
                ObjectDispatcherService.UnregisterObjectTracker(m_TerrainTracker);
                ObjectDispatcherService.UnregisterTransformTracker(m_MeshTransforms);
                ObjectDispatcherService.UnregisterTransformTracker(m_SkinnedTransforms);
                m_TrackersRegistered = false;
            }

            m_TrackedRendererSlotById.Clear();
            if (m_TrackedRendererCount > 0)
                Array.Clear(m_TrackedRenderers, 0, m_TrackedRendererCount);
            m_TrackedRendererCount = 0;

            m_TrackedTerrainSlotById.Clear();
            if (m_TrackedTerrainCount > 0)
                Array.Clear(m_TrackedTerrains, 0, m_TrackedTerrainCount);
            m_TrackedTerrainCount = 0;

            m_ManagedRenderersById.Clear();
            m_ManagedTerrainsById.Clear();

            m_MaterialToCasters.Clear();
            m_ShaderToCasters.Clear();
            m_CasterAssetBindings.Clear();
            m_IdListPool.Clear();
            m_BindingPool.Clear();
            m_DirtyCompatibilityIds.Clear();
            m_SharedMaterialsScratch.Clear();
            m_TempMaterialIds.Clear();
            m_TempShaderIds.Clear();
            m_PromoteToDynamicScratch.Clear();
            m_SettleToStaticScratch.Clear();
            m_PendingForcedTransformIds.Clear();

            if (m_ActiveCompatibleLocalCasterCount > 0)
                Array.Clear(m_ActiveCompatibleLocalCasters, 0, m_ActiveCompatibleLocalCasterCount);
            m_ActiveCompatibleLocalCasterCount = 0;

            if (m_ActiveCompatibleTerrainCount > 0)
                Array.Clear(m_ActiveCompatibleTerrains, 0, m_ActiveCompatibleTerrainCount);
            m_ActiveCompatibleTerrainCount = 0;

            m_World = null;
            m_StaticArchetype = SceneArchetype.Invalid;
            m_DynamicArchetype = SceneArchetype.Invalid;
            m_WpoDeformableArchetype = SceneArchetype.Invalid;
            m_SkinnedDeformableArchetype = SceneArchetype.Invalid;
            m_TerrainArchetype = SceneArchetype.Invalid;
            m_ValidationDirty = true;
            m_IsCompatible = true;
            m_HasUnboundedCasters = true;
            m_HasActiveTerrainCasters = false;
            m_HasUnboundedTerrainCasters = false;
            m_HasReportedFailure = false;
            m_LastFailure = default;
            m_ReportedFailure = default;

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }
    }
}
