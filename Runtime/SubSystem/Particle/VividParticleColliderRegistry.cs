using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.Particle
{
    internal enum VividParticleNativeColliderShape
    {
        Sphere,
        Box,
        Capsule,
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VividParticleNativeCollider
    {
        public ulong EntityId;
        public int Layer;
        public int Shape;
        public int IsTrigger;
        public int IsDynamic;
        public int Active;
        public float3 Center;
        public float3 AxisX;
        public float3 AxisY;
        public float3 AxisZ;
        public float3 HalfExtents;
        public float3 SegmentA;
        public float3 SegmentB;
        public float Radius;
    }

    /// <summary>
    /// Lazy-activated unmanaged particle collider view backed by VividParticleColliderEcsModule + SceneWorld.
    /// Zero ObjectTracker&lt;Collider&gt; scripting arrays, zero FindObjectsByType scans, and zero steady-state
    /// managed polling (consumes SceneFrameChangeJournal.EvaluateDomainSync in O(1)).
    /// </summary>
    internal static unsafe class VividParticleColliderRegistry
    {
        private static readonly Dictionary<EntityId, int> s_NativeColliderIndices = new();
        private static NativeList<VividParticleNativeCollider> s_NativeColliders;
        private static int s_SyncedWorldId;
        private static uint s_LastConsumedEpoch;
        private static uint s_LastConsumedRevision;
        private static bool s_Dirty = true;
        private static int s_Version;
        private static int s_UnsupportedColliderCount;

        public static int count => s_NativeColliders.IsCreated ? s_NativeColliders.Length : 0;
        public static int version => s_Version;
        public static int discoveryCount => VividParticleColliderEcsModule.ActiveInstance?.DiscoveryCount ?? 0;
        public static int unsupportedColliderCount => s_UnsupportedColliderCount;
        public static VividParticleNativeCollider* colliders => s_NativeColliders.IsCreated
            ? (VividParticleNativeCollider*)s_NativeColliders.GetUnsafeReadOnlyPtr()
            : null;

        public static bool Prepare()
        {
            VividParticleColliderEcsModule module = VividParticleColliderEcsModule.EnsureRegistered();
            module.EnsureSyncedForFrame();
            SceneWorld world = module.BoundWorld;
            if (world == null)
                return false;

            SceneFrameChangeJournal journal = world.ChangeJournal;
            bool worldChanged = world.WorldId != s_SyncedWorldId;
            SceneDomainSyncDecision decision = worldChanged
                ? SceneDomainSyncDecision.FullReconcile
                : journal.EvaluateDomainSync(
                    SceneDomainMask.ParticleCollider,
                    s_LastConsumedEpoch,
                    s_LastConsumedRevision);

            if (!s_Dirty && decision == SceneDomainSyncDecision.UpToDate)
                return false;

            SceneArchetype archetype = module.ColliderArchetype;
            if (!s_NativeColliders.IsCreated)
                s_NativeColliders = new NativeList<VividParticleNativeCollider>(16, Allocator.Persistent);

            s_NativeColliders.Clear();
            s_NativeColliderIndices.Clear();
            s_UnsupportedColliderCount = 0;

            if (archetype.IsValid && archetype.WorldId == world.WorldId)
            {
                SceneArchetypeStorage storage = world.GetStorage(archetype);
                int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
                int dataTypeIndex = SceneComponentType.Of<SceneParticleColliderData>().TypeIndex;

                for (int c = 0; c < storage.Chunks.Count; c++)
                {
                    SceneChunkStorage chunk = storage.Chunks[c];
                    for (int row = 0; row < chunk.Count; row++)
                    {
                        SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                        SceneParticleColliderData data = chunk.Get<SceneParticleColliderData>(row, dataTypeIndex);
                        s_NativeColliderIndices[meta.UnityEntityId] = s_NativeColliders.Length;
                        s_NativeColliders.Add(data.WorldCollider);
                    }
                }
            }

            s_SyncedWorldId = world.WorldId;
            s_LastConsumedEpoch = journal.GetDomainEpoch(SceneDomainMask.ParticleCollider);
            s_LastConsumedRevision = journal.GetDomainRevision(SceneDomainMask.ParticleCollider);
            s_Dirty = false;
            s_Version++;
            return true;
        }

        public static void MarkDirty() => s_Dirty = true;

        public static bool TryGetCollider(ulong entityId, out Collider collider)
        {
            VividParticleColliderEcsModule module = VividParticleColliderEcsModule.ActiveInstance;
            if (module != null && module.TryGetManagedCollider(EntityId.FromULong(entityId), out collider))
                return true;

            collider = null;
            return false;
        }

        public static void ResolveTriggerColliders(
            VividParticleTriggerModule module,
            NativeList<int> destination)
        {
            destination.Clear();
            if (module == null)
                return;
            for (int index = 0; index < module.colliderCount; index++)
            {
                if (module.GetCollider(index) is not Collider collider)
                    continue;
                if (s_NativeColliderIndices.TryGetValue(collider.GetEntityId(), out int nativeIndex))
                    destination.Add(nativeIndex);
            }
        }

        public static void ClearForTests()
        {
            VividParticleColliderEcsModule.ResetAndUnregister();
            s_NativeColliderIndices.Clear();
            if (s_NativeColliders.IsCreated)
                s_NativeColliders.Dispose();
            s_NativeColliders = default;
            s_SyncedWorldId = 0;
            s_LastConsumedEpoch = 0u;
            s_LastConsumedRevision = 0u;
            s_Dirty = true;
            s_Version = 0;
            s_UnsupportedColliderCount = 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => ClearForTests();
    }
}
