using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using Object = UnityEngine.Object;

namespace VividRP.Runtime.GPUDriven.ObjectDispatching
{
    internal abstract class ObjectTracker
    {
        protected ObjectTracker(Type trackedType, ObjectDispatcherService.TypeTrackingFlags trackingFlags)
        {
            TrackedType = trackedType ?? throw new ArgumentNullException(nameof(trackedType));
            TrackingFlags = trackingFlags;
        }

        public Type TrackedType { get; }

        public ObjectDispatcherService.TypeTrackingFlags TrackingFlags { get; }

        /// <summary>
        /// When false and every subscriber on the same TrackedType also returns false,
        /// ObjectDispatcherService drains native changes with noScriptingArray = true,
        /// avoiding managed object marshaling completely.
        /// </summary>
        public virtual bool RequiresManagedObjects => true;

        /// <summary>
        /// When true and this tracker is the first subscriber activating a TrackedType channel,
        /// ObjectDispatcherService clears Unity's initial existing-object seed right after
        /// EnableTypeTracking so Frame 1 only receives changes occurring after registration.
        /// </summary>
        public virtual bool DiscardInitialSeedOnFirstActivation => false;

        public abstract void ProcessData(List<Object> changed, NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId);
    }

    internal abstract class ObjectTracker<T> : ObjectTracker
    {
        protected ObjectTracker(ObjectDispatcherService.TypeTrackingFlags trackingFlags)
            : base(typeof(T), trackingFlags)
        {
        }
    }

    /// <summary>
    /// Zero-managed-marshaling ObjectTracker that consumes only native EntityId arrays
    /// (changedId / destroyedId) and opts into ObjectDispatcher noScriptingArray = true.
    /// </summary>
    internal abstract class EntityIdObjectTracker : ObjectTracker
    {
        protected EntityIdObjectTracker(
            Type trackedType,
            ObjectDispatcherService.TypeTrackingFlags trackingFlags)
            : base(trackedType, trackingFlags)
        {
        }

        public sealed override bool RequiresManagedObjects => false;

        public sealed override void ProcessData(
            List<Object> changed,
            NativeArray<EntityId> changedId,
            NativeArray<EntityId> destroyedId)
        {
            ProcessIds(changedId, destroyedId);
        }

        protected abstract void ProcessIds(NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId);
    }

    internal abstract class EntityIdObjectTracker<T> : EntityIdObjectTracker
    {
        protected EntityIdObjectTracker(ObjectDispatcherService.TypeTrackingFlags trackingFlags)
            : base(typeof(T), trackingFlags)
        {
        }
    }

    internal abstract class TransformTracker
    {
        protected TransformTracker(Type trackedType)
        {
            TrackedType = trackedType ?? throw new ArgumentNullException(nameof(trackedType));
        }

        public Type TrackedType { get; }

        public abstract void ProcessTransformData(NativeArray<EntityId> transformedIds);

        public virtual void ProcessTransformData(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            ProcessTransformData(transformedIds);
        }
    }

    internal abstract class TransformTracker<T> : TransformTracker where T : Component
    {
        protected TransformTracker()
            : base(typeof(T))
        {
        }
    }
}
