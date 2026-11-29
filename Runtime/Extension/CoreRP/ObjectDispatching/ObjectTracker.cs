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

        public abstract void ProcessData(List<Object> changed, NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId);
    }

    internal abstract class ObjectTracker<T> : ObjectTracker
    {
        protected ObjectTracker(ObjectDispatcherService.TypeTrackingFlags trackingFlags)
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
