using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace VividRP.Runtime.GPUDriven.ObjectDispatching
{
    /// <summary>
    /// Concrete Unity asset categories tracked by AssetRevisionBus via ObjectDispatcher
    /// with noScriptingArray = true. Unity 7 ObjectDispatcher type tracking matches exact
    /// runtime types (no subclass inheritance), so Texture subtypes are tracked concretely.
    /// </summary>
    internal enum VividTrackedAssetKind : byte
    {
        Mesh = 0,
        Material = 1,
        Shader = 2,
        Texture2D = 3,
        Texture3D = 4,
        Cubemap = 5,
        Texture2DArray = 6,
        Count = 7,
    }

    internal interface IAssetRevisionListener
    {
        void OnAssetChanges(
            VividTrackedAssetKind kind,
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds);
    }

    /// <summary>
    /// Unified zero-managed-marshaling asset change and revision bus backed by ObjectDispatcherService.
    /// Eliminates duplicate asset trackers across GPUDriven, Bindless, MeshSDF, and VSM while sharing
    /// a single noScriptingArray=true native drain per concrete asset type per frame.
    /// </summary>
    internal static class AssetRevisionBus
    {
        private sealed class CategoryTracker : EntityIdObjectTracker
        {
            private readonly VividTrackedAssetKind m_Kind;

            public CategoryTracker(VividTrackedAssetKind kind, Type trackedType)
                : base(trackedType, ObjectDispatcherService.TypeTrackingFlags.All)
            {
                m_Kind = kind;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId)
            {
                OnCategoryChanges(m_Kind, changedId, destroyedId);
            }
        }

        private sealed class CategoryState
        {
            public readonly VividTrackedAssetKind Kind;
            public readonly Type TrackedType;
            public readonly CategoryTracker Tracker;
            public readonly List<IAssetRevisionListener> Listeners = new(4);
            public int CategoryRefCount;
            public bool IsRegistered;
            public uint ChangeRevision = 1u;
            public uint DestructionRevision = 1u;
            public uint AnyRevision = 1u;
            public uint LastPopulatedSyncEpoch;
            public NativeList<EntityId> LastChangedIds;
            public NativeList<EntityId> LastDestroyedIds;

            public CategoryState(VividTrackedAssetKind kind, Type trackedType)
            {
                Kind = kind;
                TrackedType = trackedType;
                Tracker = new CategoryTracker(kind, trackedType);
            }

            public int TotalDemandCount => CategoryRefCount + Listeners.Count;

            public void EnsureBuffersCreated()
            {
                if (!LastChangedIds.IsCreated)
                    LastChangedIds = new NativeList<EntityId>(16, Allocator.Persistent);
                if (!LastDestroyedIds.IsCreated)
                    LastDestroyedIds = new NativeList<EntityId>(16, Allocator.Persistent);
            }

            public void ClearLastFrameBuffers()
            {
                if (LastChangedIds.IsCreated)
                    LastChangedIds.Clear();
                if (LastDestroyedIds.IsCreated)
                    LastDestroyedIds.Clear();
            }

            public void DisposeBuffers()
            {
                if (LastChangedIds.IsCreated)
                {
                    LastChangedIds.Dispose();
                    LastChangedIds = default;
                }

                if (LastDestroyedIds.IsCreated)
                {
                    LastDestroyedIds.Dispose();
                    LastDestroyedIds = default;
                }
            }
        }

        private static readonly CategoryState[] s_Categories = CreateCategories();
        private static NativeHashMap<ulong, uint> s_PerAssetRevisions;

        private static CategoryState[] CreateCategories()
        {
            var categories = new CategoryState[(int)VividTrackedAssetKind.Count];
            categories[(int)VividTrackedAssetKind.Mesh] =
                new CategoryState(VividTrackedAssetKind.Mesh, typeof(Mesh));
            categories[(int)VividTrackedAssetKind.Material] =
                new CategoryState(VividTrackedAssetKind.Material, typeof(Material));
            categories[(int)VividTrackedAssetKind.Shader] =
                new CategoryState(VividTrackedAssetKind.Shader, typeof(Shader));
            categories[(int)VividTrackedAssetKind.Texture2D] =
                new CategoryState(VividTrackedAssetKind.Texture2D, typeof(Texture2D));
            categories[(int)VividTrackedAssetKind.Texture3D] =
                new CategoryState(VividTrackedAssetKind.Texture3D, typeof(Texture3D));
            categories[(int)VividTrackedAssetKind.Cubemap] =
                new CategoryState(VividTrackedAssetKind.Cubemap, typeof(Cubemap));
            categories[(int)VividTrackedAssetKind.Texture2DArray] =
                new CategoryState(VividTrackedAssetKind.Texture2DArray, typeof(Texture2DArray));
            return categories;
        }

        internal static Type GetTrackedType(VividTrackedAssetKind kind)
        {
            return GetCategory(kind).TrackedType;
        }

        internal static bool IsCategoryActive(VividTrackedAssetKind kind)
        {
            return GetCategory(kind).IsRegistered;
        }

        /// <summary>
        /// Ref-counted demand for polling-only consumers (e.g. revision gates) that do not need
        /// per-change listener callbacks. Pair with <see cref="ReleaseCategory"/>.
        /// </summary>
        internal static void AcquireCategory(VividTrackedAssetKind kind)
        {
            CategoryState category = GetCategory(kind);
            category.CategoryRefCount++;
            EnsureCategoryRegistration(category);
        }

        internal static void ReleaseCategory(VividTrackedAssetKind kind)
        {
            CategoryState category = GetCategory(kind);
            if (category.CategoryRefCount > 0)
                category.CategoryRefCount--;

            UpdateCategoryUnregistration(category);
        }

        internal static void Subscribe(VividTrackedAssetKind kind, IAssetRevisionListener listener)
        {
            if (listener == null)
                throw new ArgumentNullException(nameof(listener));

            CategoryState category = GetCategory(kind);
            if (!category.Listeners.Contains(listener))
                category.Listeners.Add(listener);

            EnsureCategoryRegistration(category);
        }

        internal static void Unsubscribe(VividTrackedAssetKind kind, IAssetRevisionListener listener)
        {
            if (listener == null)
                return;

            CategoryState category = GetCategory(kind);
            if (!category.Listeners.Remove(listener))
                return;

            UpdateCategoryUnregistration(category);
        }

        internal static uint GetChangeRevision(VividTrackedAssetKind kind) => GetCategory(kind).ChangeRevision;

        internal static uint GetDestructionRevision(VividTrackedAssetKind kind) => GetCategory(kind).DestructionRevision;

        internal static uint GetAnyRevision(VividTrackedAssetKind kind) => GetCategory(kind).AnyRevision;

        internal static NativeArray<EntityId> GetLastChangedIds(VividTrackedAssetKind kind)
        {
            CategoryState category = GetCategory(kind);
            return category.LastChangedIds.IsCreated ? category.LastChangedIds.AsArray() : default;
        }

        internal static NativeArray<EntityId> GetLastDestroyedIds(VividTrackedAssetKind kind)
        {
            CategoryState category = GetCategory(kind);
            return category.LastDestroyedIds.IsCreated ? category.LastDestroyedIds.AsArray() : default;
        }

        internal static bool TryGetAssetRevision(EntityId assetEntityId, out uint revision)
        {
            if (!s_PerAssetRevisions.IsCreated || assetEntityId.Equals(EntityId.None))
            {
                revision = 0u;
                return false;
            }

            return s_PerAssetRevisions.TryGetValue(EntityId.ToULong(assetEntityId), out revision);
        }

        /// <summary>
        /// Inside a synced pipeline frame, this is an O(1) no-op. Outside a pipeline frame
        /// (e.g. unit tests), drains only the specified concrete asset type channel.
        /// </summary>
        internal static void EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind kind)
        {
            CategoryState category = GetCategory(kind);
            if (!category.IsRegistered)
                return;

            if (!ObjectDispatcherService.IsInsideSyncedPipelineFrame)
                category.ClearLastFrameBuffers();

            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(category.TrackedType);
        }

        internal static void BeginFrameDispatch(uint syncEpoch)
        {
            for (int i = 0; i < s_Categories.Length; i++)
                s_Categories[i].ClearLastFrameBuffers();
        }

        internal static void ResetOnServiceDispose()
        {
            for (int i = 0; i < s_Categories.Length; i++)
            {
                CategoryState category = s_Categories[i];
                category.Listeners.Clear();
                category.CategoryRefCount = 0;
                category.IsRegistered = false;
                category.LastPopulatedSyncEpoch = 0u;
                category.DisposeBuffers();
            }

            if (s_PerAssetRevisions.IsCreated)
            {
                s_PerAssetRevisions.Dispose();
                s_PerAssetRevisions = default;
            }
        }

        private static CategoryState GetCategory(VividTrackedAssetKind kind)
        {
            int index = (int)kind;
            if ((uint)index >= (uint)s_Categories.Length)
                throw new ArgumentOutOfRangeException(nameof(kind));
            return s_Categories[index];
        }

        private static void EnsureCategoryRegistration(CategoryState category)
        {
            if (category.IsRegistered || category.TotalDemandCount <= 0)
                return;

            category.EnsureBuffersCreated();
            EnsurePerAssetRevisionsCreated();
            ObjectDispatcherService.RegisterObjectTracker(category.Tracker);
            category.IsRegistered = true;
        }

        private static void UpdateCategoryUnregistration(CategoryState category)
        {
            if (!category.IsRegistered || category.TotalDemandCount > 0)
                return;

            ObjectDispatcherService.UnregisterObjectTracker(category.Tracker);
            category.IsRegistered = false;
            category.ClearLastFrameBuffers();
        }

        private static void EnsurePerAssetRevisionsCreated()
        {
            if (!s_PerAssetRevisions.IsCreated)
                s_PerAssetRevisions = new NativeHashMap<ulong, uint>(256, Allocator.Persistent);
        }

        private static void OnCategoryChanges(
            VividTrackedAssetKind kind,
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (changedIds.Length == 0 && destroyedIds.Length == 0)
                return;

            CategoryState category = GetCategory(kind);
            category.EnsureBuffersCreated();
            EnsurePerAssetRevisionsCreated();

            uint currentEpoch = ObjectDispatcherService.SyncEpoch;
            if (category.LastPopulatedSyncEpoch != currentEpoch)
            {
                category.ClearLastFrameBuffers();
                category.LastPopulatedSyncEpoch = currentEpoch;
            }

            if (changedIds.Length > 0)
            {
                category.LastChangedIds.AddRange(changedIds);
                for (int i = 0; i < changedIds.Length; i++)
                {
                    ulong key = EntityId.ToULong(changedIds[i]);
                    if (key == 0ul)
                        continue;

                    if (s_PerAssetRevisions.TryGetValue(key, out uint rev))
                        s_PerAssetRevisions[key] = NextRevision(rev);
                    else
                        s_PerAssetRevisions.TryAdd(key, 1u);
                }

                category.ChangeRevision = NextRevision(category.ChangeRevision);
                category.AnyRevision = NextRevision(category.AnyRevision);
            }

            if (destroyedIds.Length > 0)
            {
                category.LastDestroyedIds.AddRange(destroyedIds);
                for (int i = 0; i < destroyedIds.Length; i++)
                {
                    ulong key = EntityId.ToULong(destroyedIds[i]);
                    if (key != 0ul)
                        s_PerAssetRevisions.Remove(key);
                }

                category.DestructionRevision = NextRevision(category.DestructionRevision);
                category.AnyRevision = NextRevision(category.AnyRevision);
            }

            for (int i = 0; i < category.Listeners.Count; i++)
            {
                category.Listeners[i].OnAssetChanges(kind, changedIds, destroyedIds);
            }
        }

        private static uint NextRevision(uint revision)
        {
            unchecked
            {
                revision++;
                return revision == 0u ? 1u : revision;
            }
        }
    }
}
