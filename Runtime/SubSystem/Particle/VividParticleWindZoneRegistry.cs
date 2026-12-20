using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.Particle
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct VividParticleNativeWindZone
    {
        public float3 Position;
        public float3 Forward;
        public float Radius;
        public float WindMain;
        public float PulseMagnitude;
        public float PulseFrequency;
        public int Mode;
        public int Active;
    }

    /// <summary>
    /// Lazy-activated unmanaged particle WindZone view backed by VividParticleWindZoneEcsModule + SceneWorld.
    /// Zero ObjectTracker&lt;WindZone&gt; scripting arrays, zero FindObjectsByType scans, and zero steady-state
    /// managed polling (consumes SceneFrameChangeJournal.EvaluateDomainSync in O(1)).
    /// </summary>
    internal static unsafe class VividParticleWindZoneRegistry
    {
        private static NativeList<VividParticleNativeWindZone> s_NativeZones;
        private static int s_SyncedWorldId;
        private static uint s_LastConsumedEpoch;
        private static uint s_LastConsumedRevision;
        private static bool s_Dirty = true;
        private static int s_Version;

        public static int count => s_NativeZones.IsCreated ? s_NativeZones.Length : 0;
        public static int version => s_Version;
        public static int discoveryCount => VividParticleWindZoneEcsModule.ActiveInstance?.DiscoveryCount ?? 0;
        public static VividParticleNativeWindZone* zones => s_NativeZones.IsCreated
            ? (VividParticleNativeWindZone*)s_NativeZones.GetUnsafeReadOnlyPtr()
            : null;

        public static bool Prepare()
        {
            VividParticleWindZoneEcsModule module = VividParticleWindZoneEcsModule.EnsureRegistered();
            module.EnsureSyncedForFrame();
            SceneWorld world = module.BoundWorld;
            if (world == null)
                return false;

            SceneFrameChangeJournal journal = world.ChangeJournal;
            bool worldChanged = world.WorldId != s_SyncedWorldId;
            SceneDomainSyncDecision decision = worldChanged
                ? SceneDomainSyncDecision.FullReconcile
                : journal.EvaluateDomainSync(
                    SceneDomainMask.ParticleWindZone,
                    s_LastConsumedEpoch,
                    s_LastConsumedRevision);

            if (!s_Dirty && decision == SceneDomainSyncDecision.UpToDate)
                return false;

            SceneArchetype archetype = module.WindZoneArchetype;
            if (!s_NativeZones.IsCreated)
                s_NativeZones = new NativeList<VividParticleNativeWindZone>(4, Allocator.Persistent);

            s_NativeZones.Clear();
            if (archetype.IsValid && archetype.WorldId == world.WorldId)
            {
                SceneArchetypeStorage storage = world.GetStorage(archetype);
                int dataTypeIndex = SceneComponentType.Of<SceneParticleWindZoneData>().TypeIndex;

                for (int c = 0; c < storage.Chunks.Count; c++)
                {
                    SceneChunkStorage chunk = storage.Chunks[c];
                    for (int row = 0; row < chunk.Count; row++)
                    {
                        SceneParticleWindZoneData data = chunk.Get<SceneParticleWindZoneData>(row, dataTypeIndex);
                        s_NativeZones.Add(data.WindZone);
                    }
                }
            }

            s_SyncedWorldId = world.WorldId;
            s_LastConsumedEpoch = journal.GetDomainEpoch(SceneDomainMask.ParticleWindZone);
            s_LastConsumedRevision = journal.GetDomainRevision(SceneDomainMask.ParticleWindZone);
            s_Dirty = false;
            s_Version++;
            return true;
        }

        public static void MarkDirty() => s_Dirty = true;

        public static void ClearForTests()
        {
            VividParticleWindZoneEcsModule.ResetAndUnregister();
            if (s_NativeZones.IsCreated)
                s_NativeZones.Dispose();
            s_NativeZones = default;
            s_SyncedWorldId = 0;
            s_LastConsumedEpoch = 0u;
            s_LastConsumedRevision = 0u;
            s_Dirty = true;
            s_Version = 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => ClearForTests();
    }
}
