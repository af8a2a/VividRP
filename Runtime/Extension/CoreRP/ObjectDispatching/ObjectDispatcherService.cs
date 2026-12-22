#if UNITY_EDITOR
using UnityEditor;
#endif
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using Object = UnityEngine.Object;

namespace VividRP.Runtime.GPUDriven.ObjectDispatching
{
    internal interface IObjectDispatcherFrameHook
    {
        void OnBeforeFrameDrain(uint syncEpoch, int frameIndex);
        void OnAfterFrameDrain(uint syncEpoch, int frameIndex);
    }

    internal readonly struct ObjectDispatcherServiceStats
    {
        public readonly int RegisteredTypeChannelCount;
        public readonly int RegisteredTransformChannelCount;
        public readonly int ScriptingArrayTypeChannelCount;
        public readonly int EntityIdOnlyTypeChannelCount;
        public readonly int LastFrameDrainPassCount;
        public readonly int LastFrameNativeCallCount;
        public readonly long TotalDrainPasses;
        public readonly long TotalNativeDrainCalls;
        public readonly uint SyncEpoch;
        public readonly bool IsInsidePipelineFrame;
        public readonly bool IsPipelineFrameSynced;

        internal ObjectDispatcherServiceStats(
            int registeredTypeChannelCount,
            int registeredTransformChannelCount,
            int scriptingArrayTypeChannelCount,
            int entityIdOnlyTypeChannelCount,
            int lastFrameDrainPassCount,
            int lastFrameNativeCallCount,
            long totalDrainPasses,
            long totalNativeDrainCalls,
            uint syncEpoch,
            bool isInsidePipelineFrame,
            bool isPipelineFrameSynced)
        {
            RegisteredTypeChannelCount = registeredTypeChannelCount;
            RegisteredTransformChannelCount = registeredTransformChannelCount;
            ScriptingArrayTypeChannelCount = scriptingArrayTypeChannelCount;
            EntityIdOnlyTypeChannelCount = entityIdOnlyTypeChannelCount;
            LastFrameDrainPassCount = lastFrameDrainPassCount;
            LastFrameNativeCallCount = lastFrameNativeCallCount;
            TotalDrainPasses = totalDrainPasses;
            TotalNativeDrainCalls = totalNativeDrainCalls;
            SyncEpoch = syncEpoch;
            IsInsidePipelineFrame = isInsidePipelineFrame;
            IsPipelineFrameSynced = isPipelineFrameSynced;
        }
    }

    public sealed class ObjectDispatcherService : IDisposable
    {
        [Flags]
        public enum TypeTrackingFlags
        {
            None = 0,
            SceneObjects = 1,
            Assets = 2,
            EditorOnlyObjects = 4,
            Default = SceneObjects | Assets,
            All = SceneObjects | Assets | EditorOnlyObjects,
        }

        private sealed class TypeChannel
        {
            public readonly Type TrackedType;
            public readonly List<ObjectTracker> Trackers = new(4);
            public int SceneObjectsRefCount;
            public int AssetsRefCount;
            public int EditorOnlyRefCount;
            public int ScriptingArrayRefCount;
            public TypeTrackingFlags ActiveFlags;

            public TypeChannel(Type trackedType)
            {
                TrackedType = trackedType;
            }

            public bool NeedsScriptingArray => ScriptingArrayRefCount > 0;

            public TypeTrackingFlags ComputeEffectiveFlags()
            {
                TypeTrackingFlags flags = TypeTrackingFlags.None;
                if (SceneObjectsRefCount > 0)
                    flags |= TypeTrackingFlags.SceneObjects;
                if (AssetsRefCount > 0)
                    flags |= TypeTrackingFlags.Assets;
                if (EditorOnlyRefCount > 0)
                    flags |= TypeTrackingFlags.EditorOnlyObjects;
                return flags;
            }
        }

        private sealed class TransformChannel
        {
            public readonly Type TrackedType;
            public readonly List<TransformTracker> Trackers = new(4);

            public TransformChannel(Type trackedType)
            {
                TrackedType = trackedType;
            }
        }

        // In Edit Mode (where Time.frameCount does not advance on repaints), only drain from
        // PostLateUpdate if no pipeline render has synced for this many Unity frames (e.g., minimized
        // window or headless scene with no cameras), keeping internal queues bounded.
        private const int IdlePlayerLoopDrainThresholdFrames = 8;

        private static readonly ProfilerMarker s_SyncPlayerLoopFrameMarker =
            new("VividRP.ObjectDispatcher.SyncPlayerLoopFrame");
        private static readonly ProfilerMarker s_SyncPipelineFrameMarker =
            new("VividRP.ObjectDispatcher.SyncPipelineFrame");
        private static readonly ProfilerMarker s_DrainAllChannelsMarker =
            new("VividRP.ObjectDispatcher.DrainAllChannels");
        private static readonly Type[] s_SingleTrackedType = new Type[1];
        private static readonly List<Object> s_EmptyChangedObjects = new(0);
        private static ObjectDispatcherService s_Instance;

        private readonly List<Object> m_ChangedObjects = new(64);
        private readonly List<TypeChannel> m_TypeChannels = new(16);
        private readonly Dictionary<Type, int> m_TypeChannelIndices = new(16);
        private readonly List<TransformChannel> m_TransformChannels = new(8);
        private readonly Dictionary<Type, int> m_TransformChannelIndices = new(8);
        private readonly List<IObjectDispatcherFrameHook> m_FrameHooks = new(4);
        private readonly ObjectDispatcher m_Dispatcher;

        private int m_PipelineFrameDepth;
        private int m_ActivePipelineFrameIndex = int.MinValue;
        private bool m_ActivePipelineFrameSynced;
        private int m_PreRenderSyncedFrameIndex = int.MinValue;
        private bool m_HasPreRenderSyncedFrame;
        private int m_LastSyncedUnityFrameCount = -1;
        private uint m_SyncEpoch;
        private int m_DrainPassCountThisFrame;
        private int m_DrainNativeCallCountThisFrame;
        private int m_LastFrameDrainPassCount;
        private int m_LastFrameNativeCallCount;
        private long m_TotalDrainPasses;
        private long m_TotalNativeDrainCalls;
        private bool m_IsDraining;
        private bool m_IsDisposed;

        private ObjectDispatcherService()
        {
            m_Dispatcher = new ObjectDispatcher();

#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload += OnAssemblyReload;
#else
            Application.quitting += OnApplicationQuitting;
#endif
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            RemoveFromPlayerLoop();

#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= OnAssemblyReload;
#else
            Application.quitting -= OnApplicationQuitting;
#endif

            AssetRevisionBus.ResetOnServiceDispose();

            m_Dispatcher.Dispose();

            for (int i = 0; i < m_TypeChannels.Count; i++)
                m_TypeChannels[i].Trackers.Clear();
            for (int i = 0; i < m_TransformChannels.Count; i++)
                m_TransformChannels[i].Trackers.Clear();

            m_TypeChannels.Clear();
            m_TypeChannelIndices.Clear();
            m_TransformChannels.Clear();
            m_TransformChannelIndices.Clear();
            m_FrameHooks.Clear();
            m_ChangedObjects.Clear();
            m_PipelineFrameDepth = 0;
            m_ActivePipelineFrameSynced = false;
            m_PreRenderSyncedFrameIndex = int.MinValue;
            m_HasPreRenderSyncedFrame = false;
            m_IsDraining = false;
            m_IsDisposed = true;

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }

        internal static uint SyncEpoch => s_Instance != null ? s_Instance.m_SyncEpoch : 0u;

        internal static bool IsInsideSyncedPipelineFrame =>
            s_Instance != null && s_Instance.m_PipelineFrameDepth > 0 && s_Instance.m_ActivePipelineFrameSynced;

        internal static bool IsPreRenderSyncedForFrame(int frameIndex) =>
            s_Instance != null
            && !s_Instance.m_IsDisposed
            && s_Instance.m_HasPreRenderSyncedFrame
            && s_Instance.m_PreRenderSyncedFrameIndex == frameIndex;

        internal static bool IsDraining => s_Instance != null && s_Instance.m_IsDraining;

        internal static void RegisterFrameHook(IObjectDispatcherFrameHook hook)
        {
            if (hook == null)
                throw new ArgumentNullException(nameof(hook));

            EnsureInitialized();
            if (!s_Instance.m_FrameHooks.Contains(hook))
                s_Instance.m_FrameHooks.Add(hook);
        }

        internal static void UnregisterFrameHook(IObjectDispatcherFrameHook hook)
        {
            if (hook == null || s_Instance == null || s_Instance.m_IsDisposed)
                return;

            s_Instance.m_FrameHooks.Remove(hook);
        }

        internal static ObjectDispatcherServiceStats GetStats()
        {
            ObjectDispatcherService instance = s_Instance;
            if (instance == null || instance.m_IsDisposed)
                return default;

            int scriptingCount = 0;
            int idOnlyCount = 0;
            for (int i = 0; i < instance.m_TypeChannels.Count; i++)
            {
                if (instance.m_TypeChannels[i].NeedsScriptingArray)
                    scriptingCount++;
                else
                    idOnlyCount++;
            }

            return new ObjectDispatcherServiceStats(
                instance.m_TypeChannels.Count,
                instance.m_TransformChannels.Count,
                scriptingCount,
                idOnlyCount,
                instance.m_LastFrameDrainPassCount,
                instance.m_LastFrameNativeCallCount,
                instance.m_TotalDrainPasses,
                instance.m_TotalNativeDrainCalls,
                instance.m_SyncEpoch,
                instance.m_PipelineFrameDepth > 0,
                instance.m_ActivePipelineFrameSynced);
        }

        internal static bool TryGetTypeChannelInfo(
            Type trackedType,
            out TypeTrackingFlags activeFlags,
            out bool needsScriptingArray,
            out int subscriberCount)
        {
            ObjectDispatcherService instance = s_Instance;
            if (trackedType != null
                && instance != null
                && !instance.m_IsDisposed
                && instance.m_TypeChannelIndices.TryGetValue(trackedType, out int index))
            {
                TypeChannel channel = instance.m_TypeChannels[index];
                activeFlags = channel.ActiveFlags;
                needsScriptingArray = channel.NeedsScriptingArray;
                subscriberCount = channel.Trackers.Count;
                return true;
            }

            activeFlags = TypeTrackingFlags.None;
            needsScriptingArray = false;
            subscriberCount = 0;
            return false;
        }

        /// <summary>
        /// Executes the canonical main-thread pre-render drain once per Play Mode Unity frame
        /// (PostLateUpdate after UpdateAllRenderers / UpdateAllSkinnedMeshes /
        /// PhysicsSkinnedClothFinishUpdate and before FinishFrameRendering). Subsequent
        /// VividRenderPipeline.Render calls for the same <paramref name="frameIndex"/> (multi-camera
        /// stacks, Game+Scene View, or extra Camera.Render calls) share this snapshot with O(1) cost.
        /// </summary>
        internal static void SyncPlayerLoopFrame(int frameIndex)
        {
            EnsureInitialized();
            s_Instance.SyncPlayerLoopFrameInternal(frameIndex);
        }

        internal static void ClearPreRenderSyncStamp()
        {
            if (s_Instance == null || s_Instance.m_IsDisposed)
                return;

            s_Instance.m_HasPreRenderSyncedFrame = false;
            s_Instance.m_PreRenderSyncedFrameIndex = int.MinValue;
        }

        internal static void BeginPipelineFrame(int frameIndex)
        {
            EnsureInitialized();
            s_Instance.BeginPipelineFrameInternal(frameIndex);
        }

        /// <summary>
        /// Executes the single unified ObjectDispatcher drain for the active VividRenderPipeline frame
        /// when not already synced by the Play Mode PostLateUpdate pre-render pass (Edit Mode, or an
        /// early manual Camera.Render call prior to PostLateUpdate). Subsequent calls within the same
        /// pipeline frame or same pre-render synced frame are O(1) no-ops with 0 native calls and 0 B GC.
        /// </summary>
        internal static void SyncPipelineFrame(int frameIndex)
        {
            EnsureInitialized();
            s_Instance.SyncPipelineFrameInternal(frameIndex);
        }

        internal static void EndPipelineFrame()
        {
            s_Instance?.EndPipelineFrameInternal();
        }

        /// <summary>
        /// Inside an active synced pipeline frame, returns immediately in O(1) without touching Unity's
        /// native ObjectDispatcher (protecting overlapping Burst culling jobs from mid-frame barriers).
        /// Outside a pipeline frame (standalone unit tests / editor tools), drains all tracked channels.
        /// </summary>
        internal static void EnsureSyncedIfOutsidePipelineFrame()
        {
            EnsureInitialized();
            s_Instance.EnsureSyncedIfOutsidePipelineFrameInternal();
        }

        internal static void EnsureTypeSyncedIfOutsidePipelineFrame(Type trackedType)
        {
            if (trackedType == null)
                return;

            EnsureInitialized();
            s_Instance.EnsureTypeSyncedIfOutsidePipelineFrameInternal(trackedType, includeTransforms: false);
        }

        internal static void EnsureTransformSyncedIfOutsidePipelineFrame(Type trackedType)
        {
            if (trackedType == null)
                return;

            EnsureInitialized();
            s_Instance.EnsureTransformSyncedIfOutsidePipelineFrameInternal(trackedType);
        }

        internal static void EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(Type trackedType)
        {
            if (trackedType == null)
                return;

            EnsureInitialized();
            s_Instance.EnsureTypeSyncedIfOutsidePipelineFrameInternal(trackedType, includeTransforms: true);
        }

        /// <summary>
        /// Performs a one-shot native EntityId-only snapshot of all currently loaded scene objects
        /// of exact concrete <paramref name="trackedType"/> using a temporary ObjectDispatcher
        /// (<c>noScriptingArray: true</c>), eliminating managed <c>Object.FindObjectsByType</c> scans
        /// during one-time domain ECS bootstrap.
        /// </summary>
        internal static void CollectExistingSceneEntityIds(Type trackedType, NativeList<EntityId> output)
        {
            if (trackedType == null || !output.IsCreated)
                return;

            EnsureInitialized();
            using var snapshotDispatcher = new ObjectDispatcher();
            snapshotDispatcher.EnableTypeTracking(
                ObjectDispatcher.TypeTrackingFlags.SceneObjects,
                SingleTrackedTypeArray(trackedType));
            using TypeDispatchData data = snapshotDispatcher.GetTypeChangesAndClear(
                trackedType,
                Allocator.Temp,
                noScriptingArray: true);
            if (data.changedID.IsCreated && data.changedID.Length > 0)
                output.AddRange(data.changedID);
        }

        /// <summary>
        /// Forces an immediate full drain of all registered type and transform channels regardless of
        /// frame gate state. Intended for explicit unit tests and diagnostics.
        /// </summary>
        internal static void ForceSyncNow()
        {
            EnsureInitialized();
            s_Instance.DrainAllChannels(beginAssetFrameDispatch: true, frameIndex: Time.frameCount);
        }

        internal static void RegisterObjectTracker(ObjectTracker tracker)
        {
            if (tracker == null)
                throw new ArgumentNullException(nameof(tracker));

            EnsureInitialized();
            s_Instance.RegisterTrackerInternal(tracker);
        }

        internal static void UnregisterObjectTracker(ObjectTracker tracker)
        {
            if (tracker == null || s_Instance == null)
                return;

            s_Instance.UnregisterTrackerInternal(tracker);
        }

        internal static void RegisterTransformTracker(TransformTracker tracker)
        {
            if (tracker == null)
                throw new ArgumentNullException(nameof(tracker));

            EnsureInitialized();
            s_Instance.RegisterTransformTrackerInternal(tracker);
        }

        internal static void UnregisterTransformTracker(TransformTracker tracker)
        {
            if (tracker == null || s_Instance == null)
                return;

            s_Instance.UnregisterTransformTrackerInternal(tracker);
        }

        /// <summary>
        /// Legacy entry point retained for external/test compatibility. Respects the active pipeline
        /// frame gate so stray mid-frame calls cannot trigger duplicate native drains.
        /// </summary>
        public static void ProcessUpdates()
        {
            EnsureSyncedIfOutsidePipelineFrame();
        }

        internal static void ProcessTypeUpdates(Type trackedType)
        {
            EnsureTypeSyncedIfOutsidePipelineFrame(trackedType);
        }

        internal static void ProcessTransformUpdates(Type trackedType)
        {
            EnsureTransformSyncedIfOutsidePipelineFrame(trackedType);
        }

        internal static void ProcessTypeAndTransformUpdates(Type trackedType)
        {
            EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(trackedType);
        }

#if UNITY_EDITOR
        [InitializeOnLoadMethod]
#else
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
#endif
        private static void Init()
        {
            EnsureInitialized();
        }

        private static void EnsureInitialized()
        {
            if (s_Instance != null)
                return;

            s_Instance = new ObjectDispatcherService();
            s_Instance.InsertIntoPlayerLoop();
        }

        private void SyncPlayerLoopFrameInternal(int frameIndex)
        {
            if (m_IsDisposed || !m_Dispatcher.valid || m_PipelineFrameDepth > 0 || m_IsDraining)
                return;

            if (m_HasPreRenderSyncedFrame && m_PreRenderSyncedFrameIndex == frameIndex)
                return;

            using (s_SyncPlayerLoopFrameMarker.Auto())
            {
                m_DrainPassCountThisFrame = 0;
                m_DrainNativeCallCountThisFrame = 0;
                DrainAllChannels(beginAssetFrameDispatch: true, frameIndex: frameIndex);
                m_PreRenderSyncedFrameIndex = frameIndex;
                m_HasPreRenderSyncedFrame = true;
                m_LastSyncedUnityFrameCount = Time.frameCount;
                m_LastFrameDrainPassCount = m_DrainPassCountThisFrame;
                m_LastFrameNativeCallCount = m_DrainNativeCallCountThisFrame;
            }
        }

        private void BeginPipelineFrameInternal(int frameIndex)
        {
            if (m_PipelineFrameDepth == 0)
            {
                m_ActivePipelineFrameIndex = frameIndex;
                bool alreadySyncedByPlayerLoop = m_HasPreRenderSyncedFrame && m_PreRenderSyncedFrameIndex == frameIndex;
                if (m_HasPreRenderSyncedFrame && !alreadySyncedByPlayerLoop)
                {
                    m_HasPreRenderSyncedFrame = false;
                    m_PreRenderSyncedFrameIndex = int.MinValue;
                }

                m_ActivePipelineFrameSynced = alreadySyncedByPlayerLoop;
                if (!alreadySyncedByPlayerLoop)
                {
                    m_DrainPassCountThisFrame = 0;
                    m_DrainNativeCallCountThisFrame = 0;
                }
            }

            m_PipelineFrameDepth++;
        }

        private void SyncPipelineFrameInternal(int frameIndex)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            if (m_PipelineFrameDepth > 0 && m_ActivePipelineFrameSynced)
                return;

            if (m_HasPreRenderSyncedFrame && m_PreRenderSyncedFrameIndex == frameIndex)
            {
                if (m_PipelineFrameDepth > 0)
                {
                    m_ActivePipelineFrameIndex = frameIndex;
                    m_ActivePipelineFrameSynced = true;
                }
                return;
            }

            using (s_SyncPipelineFrameMarker.Auto())
            {
                if (m_PipelineFrameDepth == 0)
                {
                    m_DrainPassCountThisFrame = 0;
                    m_DrainNativeCallCountThisFrame = 0;
                }

                DrainAllChannels(beginAssetFrameDispatch: true, frameIndex: frameIndex);
                if (m_PipelineFrameDepth > 0)
                {
                    m_ActivePipelineFrameIndex = frameIndex;
                    m_ActivePipelineFrameSynced = true;
                }
                else
                {
                    m_LastFrameDrainPassCount = m_DrainPassCountThisFrame;
                    m_LastFrameNativeCallCount = m_DrainNativeCallCountThisFrame;
                }

                m_LastSyncedUnityFrameCount = Time.frameCount;
            }
        }

        private void EndPipelineFrameInternal()
        {
            if (m_PipelineFrameDepth <= 0)
                return;

            m_PipelineFrameDepth--;
            if (m_PipelineFrameDepth == 0)
            {
                m_LastFrameDrainPassCount = m_DrainPassCountThisFrame;
                m_LastFrameNativeCallCount = m_DrainNativeCallCountThisFrame;
                m_ActivePipelineFrameSynced = false;
            }
        }

        private void EnsureSyncedIfOutsidePipelineFrameInternal()
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            if (m_PipelineFrameDepth > 0)
            {
                if (!m_ActivePipelineFrameSynced)
                    SyncPipelineFrameInternal(m_ActivePipelineFrameIndex);
                return;
            }

            DrainAllChannels(beginAssetFrameDispatch: true, frameIndex: Time.frameCount);
        }

        private void EnsureTypeSyncedIfOutsidePipelineFrameInternal(Type trackedType, bool includeTransforms)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            if (m_PipelineFrameDepth > 0)
            {
                if (!m_ActivePipelineFrameSynced)
                    SyncPipelineFrameInternal(m_ActivePipelineFrameIndex);
                return;
            }

            if (m_IsDraining)
                return;

            m_IsDraining = true;
            try
            {
                AdvanceSyncEpoch();
                if (m_TypeChannelIndices.TryGetValue(trackedType, out int typeIndex))
                    DrainTypeChannel(m_TypeChannels[typeIndex]);
                if (includeTransforms && m_TransformChannelIndices.TryGetValue(trackedType, out int transformIndex))
                    DrainTransformChannel(m_TransformChannels[transformIndex]);
            }
            finally
            {
                m_IsDraining = false;
            }
        }

        private void EnsureTransformSyncedIfOutsidePipelineFrameInternal(Type trackedType)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            if (m_PipelineFrameDepth > 0)
            {
                if (!m_ActivePipelineFrameSynced)
                    SyncPipelineFrameInternal(m_ActivePipelineFrameIndex);
                return;
            }

            if (m_IsDraining)
                return;

            m_IsDraining = true;
            try
            {
                AdvanceSyncEpoch();
                if (m_TransformChannelIndices.TryGetValue(trackedType, out int transformIndex))
                    DrainTransformChannel(m_TransformChannels[transformIndex]);
            }
            finally
            {
                m_IsDraining = false;
            }
        }

        private void RegisterTrackerInternal(ObjectTracker tracker)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            Type trackedType = tracker.TrackedType;
            bool isNewChannel = false;
            if (!m_TypeChannelIndices.TryGetValue(trackedType, out int channelIndex))
            {
                channelIndex = m_TypeChannels.Count;
                m_TypeChannels.Add(new TypeChannel(trackedType));
                m_TypeChannelIndices.Add(trackedType, channelIndex);
                isNewChannel = true;
            }

            TypeChannel channel = m_TypeChannels[channelIndex];
            if (channel.Trackers.Contains(tracker))
                return;

            channel.Trackers.Add(tracker);
            AdjustFlagRefCounts(channel, tracker.TrackingFlags, +1);
            if (tracker.RequiresManagedObjects)
                channel.ScriptingArrayRefCount++;

            TypeTrackingFlags effectiveFlags = channel.ComputeEffectiveFlags();
            if (effectiveFlags != channel.ActiveFlags)
            {
                bool wasInactive = channel.ActiveFlags == TypeTrackingFlags.None;
                m_Dispatcher.EnableTypeTracking(
                    (ObjectDispatcher.TypeTrackingFlags)effectiveFlags,
                    SingleTrackedTypeArray(trackedType));
                channel.ActiveFlags = effectiveFlags;

                if (wasInactive && isNewChannel && tracker.DiscardInitialSeedOnFirstActivation)
                    m_Dispatcher.ClearTypeChanges(trackedType);
            }
        }

        private void UnregisterTrackerInternal(ObjectTracker tracker)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            Type trackedType = tracker.TrackedType;
            if (!m_TypeChannelIndices.TryGetValue(trackedType, out int channelIndex))
                return;

            TypeChannel channel = m_TypeChannels[channelIndex];
            if (!channel.Trackers.Remove(tracker))
                return;

            AdjustFlagRefCounts(channel, tracker.TrackingFlags, -1);
            if (tracker.RequiresManagedObjects && channel.ScriptingArrayRefCount > 0)
                channel.ScriptingArrayRefCount--;

            TypeTrackingFlags effectiveFlags = channel.ComputeEffectiveFlags();
            if (channel.Trackers.Count == 0 || effectiveFlags == TypeTrackingFlags.None)
            {
                if (channel.ActiveFlags != TypeTrackingFlags.None)
                {
                    m_Dispatcher.DisableTypeTracking(SingleTrackedTypeArray(trackedType));
                    channel.ActiveFlags = TypeTrackingFlags.None;
                }

                RemoveTypeChannelAtSwapBack(channelIndex);
                return;
            }

            if (effectiveFlags != channel.ActiveFlags)
            {
                m_Dispatcher.EnableTypeTracking(
                    (ObjectDispatcher.TypeTrackingFlags)effectiveFlags,
                    SingleTrackedTypeArray(trackedType));
                channel.ActiveFlags = effectiveFlags;
            }
        }

        private void RegisterTransformTrackerInternal(TransformTracker tracker)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            Type trackedType = tracker.TrackedType;
            bool isNewChannel = false;
            if (!m_TransformChannelIndices.TryGetValue(trackedType, out int channelIndex))
            {
                channelIndex = m_TransformChannels.Count;
                m_TransformChannels.Add(new TransformChannel(trackedType));
                m_TransformChannelIndices.Add(trackedType, channelIndex);
                isNewChannel = true;
            }

            TransformChannel channel = m_TransformChannels[channelIndex];
            if (channel.Trackers.Contains(tracker))
                return;

            channel.Trackers.Add(tracker);
            if (isNewChannel)
            {
                m_Dispatcher.EnableTransformTracking(
                    ObjectDispatcher.TransformTrackingType.GlobalTRS,
                    SingleTrackedTypeArray(trackedType));
            }
        }

        private void UnregisterTransformTrackerInternal(TransformTracker tracker)
        {
            if (m_IsDisposed || !m_Dispatcher.valid)
                return;

            Type trackedType = tracker.TrackedType;
            if (!m_TransformChannelIndices.TryGetValue(trackedType, out int channelIndex))
                return;

            TransformChannel channel = m_TransformChannels[channelIndex];
            if (!channel.Trackers.Remove(tracker) || channel.Trackers.Count > 0)
                return;

            m_Dispatcher.DisableTransformTracking(
                ObjectDispatcher.TransformTrackingType.GlobalTRS,
                SingleTrackedTypeArray(trackedType));
            RemoveTransformChannelAtSwapBack(channelIndex);
        }

        private void RemoveTypeChannelAtSwapBack(int index)
        {
            Type removedType = m_TypeChannels[index].TrackedType;
            int lastIndex = m_TypeChannels.Count - 1;
            if (index != lastIndex)
            {
                TypeChannel moved = m_TypeChannels[lastIndex];
                m_TypeChannels[index] = moved;
                m_TypeChannelIndices[moved.TrackedType] = index;
            }

            m_TypeChannels.RemoveAt(lastIndex);
            m_TypeChannelIndices.Remove(removedType);
        }

        private void RemoveTransformChannelAtSwapBack(int index)
        {
            Type removedType = m_TransformChannels[index].TrackedType;
            int lastIndex = m_TransformChannels.Count - 1;
            if (index != lastIndex)
            {
                TransformChannel moved = m_TransformChannels[lastIndex];
                m_TransformChannels[index] = moved;
                m_TransformChannelIndices[moved.TrackedType] = index;
            }

            m_TransformChannels.RemoveAt(lastIndex);
            m_TransformChannelIndices.Remove(removedType);
        }

        private static void AdjustFlagRefCounts(TypeChannel channel, TypeTrackingFlags flags, int delta)
        {
            if ((flags & TypeTrackingFlags.SceneObjects) != 0)
                channel.SceneObjectsRefCount = Math.Max(0, channel.SceneObjectsRefCount + delta);
            if ((flags & TypeTrackingFlags.Assets) != 0)
                channel.AssetsRefCount = Math.Max(0, channel.AssetsRefCount + delta);
            if ((flags & TypeTrackingFlags.EditorOnlyObjects) != 0)
                channel.EditorOnlyRefCount = Math.Max(0, channel.EditorOnlyRefCount + delta);
        }

        private static Type[] SingleTrackedTypeArray(Type trackedType)
        {
            s_SingleTrackedType[0] = trackedType;
            return s_SingleTrackedType;
        }

        private void AdvanceSyncEpoch()
        {
            unchecked
            {
                m_SyncEpoch++;
                if (m_SyncEpoch == 0u)
                    m_SyncEpoch = 1u;
            }
        }

        private void DrainAllChannels(bool beginAssetFrameDispatch, int frameIndex)
        {
            if (m_IsDisposed || !m_Dispatcher.valid || m_IsDraining)
                return;

            m_IsDraining = true;
            try
            {
                using (s_DrainAllChannelsMarker.Auto())
                {
                    AdvanceSyncEpoch();
                    m_DrainPassCountThisFrame++;
                    m_TotalDrainPasses++;

                    if (beginAssetFrameDispatch)
                        AssetRevisionBus.BeginFrameDispatch(m_SyncEpoch);

                    int notifiedHookCount = 0;
                    try
                    {
                        for (int i = 0; i < m_FrameHooks.Count; i++)
                        {
                            m_FrameHooks[i].OnBeforeFrameDrain(m_SyncEpoch, frameIndex);
                            notifiedHookCount = i + 1;
                        }

                        for (int i = 0; i < m_TypeChannels.Count; i++)
                            DrainTypeChannel(m_TypeChannels[i]);

                        for (int i = 0; i < m_TransformChannels.Count; i++)
                            DrainTransformChannel(m_TransformChannels[i]);
                    }
                    finally
                    {
                        for (int i = 0; i < notifiedHookCount && i < m_FrameHooks.Count; i++)
                            m_FrameHooks[i].OnAfterFrameDrain(m_SyncEpoch, frameIndex);
                    }
                }
            }
            finally
            {
                m_IsDraining = false;
            }
        }

        private void DrainTypeChannel(TypeChannel channel)
        {
            if (channel.Trackers.Count == 0)
                return;

            m_DrainNativeCallCountThisFrame++;
            m_TotalNativeDrainCalls++;

            if (!channel.NeedsScriptingArray)
            {
                TypeDispatchData dispatchData = m_Dispatcher.GetTypeChangesAndClear(
                    channel.TrackedType,
                    Allocator.Temp,
                    sortByInstanceID: false,
                    noScriptingArray: true);
                try
                {
                    if (dispatchData.changedID.Length > 0 || dispatchData.destroyedID.Length > 0)
                    {
                        for (int i = 0; i < channel.Trackers.Count; i++)
                        {
                            channel.Trackers[i].ProcessData(
                                s_EmptyChangedObjects,
                                dispatchData.changedID,
                                dispatchData.destroyedID);
                        }
                    }
                }
                finally
                {
                    dispatchData.Dispose();
                }

                return;
            }

            m_ChangedObjects.Clear();
            m_Dispatcher.GetTypeChangesAndClear(
                channel.TrackedType,
                m_ChangedObjects,
                out NativeArray<EntityId> changedId,
                out NativeArray<EntityId> destroyedId,
                Allocator.Temp,
                false);
            try
            {
                if (m_ChangedObjects.Count > 0 || changedId.Length > 0 || destroyedId.Length > 0)
                {
                    for (int i = 0; i < channel.Trackers.Count; i++)
                    {
                        channel.Trackers[i].ProcessData(m_ChangedObjects, changedId, destroyedId);
                    }
                }
            }
            finally
            {
                changedId.Dispose();
                destroyedId.Dispose();
                m_ChangedObjects.Clear();
            }
        }

        private void DrainTransformChannel(TransformChannel channel)
        {
            if (channel.Trackers.Count == 0)
                return;

            m_DrainNativeCallCountThisFrame++;
            m_TotalNativeDrainCalls++;

            TransformDispatchData dispatchData = m_Dispatcher.GetTransformChangesAndClear(
                channel.TrackedType,
                ObjectDispatcher.TransformTrackingType.GlobalTRS,
                Allocator.TempJob);
            try
            {
                if (dispatchData.transformedID.Length > 0)
                {
                    for (int i = 0; i < channel.Trackers.Count; i++)
                    {
                        channel.Trackers[i].ProcessTransformData(
                            dispatchData.transformedID,
                            dispatchData.localToWorldMatrices);
                    }
                }
            }
            finally
            {
                dispatchData.Dispose();
            }
        }

        private void OnPlayerLoopPreRenderTick()
        {
            if (m_IsDisposed || !m_Dispatcher.valid || m_PipelineFrameDepth > 0)
                return;

            int currentUnityFrame = Time.frameCount;
            if (Application.isPlaying)
            {
                // Play Mode canonical single-frame ingestion point on the Main Thread:
                // executes after Update/LateUpdate/UpdateAllRenderers/UpdateAllSkinnedMeshes/
                // PhysicsSkinnedClothFinishUpdate and before FinishFrameRendering so all cameras
                // and Render() calls in this frame share one consistent SceneWorld snapshot.
                SyncPlayerLoopFrameInternal(currentUnityFrame);
                return;
            }

            // Edit Mode: Time.frameCount does not advance on inspector/SceneView repaints, so
            // VividRenderPipeline.Render owns per-render ingestion. Clear any prior Play Mode stamp
            // and keep only the idle safety valve to keep Unity's internal change buffers bounded.
            m_HasPreRenderSyncedFrame = false;
            m_PreRenderSyncedFrameIndex = int.MinValue;

            if (m_LastSyncedUnityFrameCount >= 0
                && unchecked(currentUnityFrame - m_LastSyncedUnityFrameCount) < IdlePlayerLoopDrainThresholdFrames)
            {
                return;
            }

            m_DrainPassCountThisFrame = 0;
            m_DrainNativeCallCountThisFrame = 0;
            DrainAllChannels(beginAssetFrameDispatch: true, frameIndex: currentUnityFrame);
            m_LastSyncedUnityFrameCount = currentUnityFrame;
            m_LastFrameDrainPassCount = m_DrainPassCountThisFrame;
            m_LastFrameNativeCallCount = m_DrainNativeCallCountThisFrame;
        }

        private void InsertIntoPlayerLoop()
        {
            PlayerLoopSystem rootLoop = PlayerLoop.GetCurrentPlayerLoop();
            bool isAdded = false;

            for (int index = 0; index < rootLoop.subSystemList.Length; index++)
            {
                PlayerLoopSystem subSystem = rootLoop.subSystemList[index];
                if (subSystem.type != typeof(PostLateUpdate))
                    continue;

                var updatedSubSystems = new List<PlayerLoopSystem>();
                foreach (PlayerLoopSystem nestedSystem in subSystem.subSystemList)
                {
                    if (!isAdded && nestedSystem.type == typeof(PostLateUpdate.FinishFrameRendering))
                    {
                        updatedSubSystems.Add(CreatePlayerLoopSystem());
                        isAdded = true;
                    }

                    updatedSubSystems.Add(nestedSystem);
                }

                if (!isAdded)
                {
                    updatedSubSystems.Add(CreatePlayerLoopSystem());
                    isAdded = true;
                }

                subSystem.subSystemList = updatedSubSystems.ToArray();
                rootLoop.subSystemList[index] = subSystem;
                break;
            }

            PlayerLoop.SetPlayerLoop(rootLoop);
        }

        private void RemoveFromPlayerLoop()
        {
            PlayerLoopSystem rootLoop = PlayerLoop.GetCurrentPlayerLoop();

            for (int index = 0; index < rootLoop.subSystemList.Length; index++)
            {
                PlayerLoopSystem subSystem = rootLoop.subSystemList[index];
                if (subSystem.type != typeof(PostLateUpdate))
                    continue;

                var updatedSubSystems = new List<PlayerLoopSystem>();
                foreach (PlayerLoopSystem nestedSystem in subSystem.subSystemList)
                {
                    if (nestedSystem.type != typeof(ObjectDispatcherService))
                        updatedSubSystems.Add(nestedSystem);
                }

                subSystem.subSystemList = updatedSubSystems.ToArray();
                rootLoop.subSystemList[index] = subSystem;
                break;
            }

            PlayerLoop.SetPlayerLoop(rootLoop);
        }

        private void OnAssemblyReload()
        {
            Dispose();
        }

        private void OnApplicationQuitting()
        {
            Dispose();
        }

        private PlayerLoopSystem CreatePlayerLoopSystem()
        {
            return new PlayerLoopSystem
            {
                type = typeof(ObjectDispatcherService),
                updateDelegate = OnPlayerLoopPreRenderTick,
            };
        }
    }
}
