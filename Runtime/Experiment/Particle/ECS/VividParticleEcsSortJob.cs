using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace VividRP.Runtime.Particle.ECS
{
    internal struct VividParticleSortEntry : IComparable<VividParticleSortEntry>
    {
        public float Key;
        public int SourceIndex;

        public int CompareTo(VividParticleSortEntry other)
        {
            int keyCompare = Key.CompareTo(other.Key);
            return keyCompare != 0 ? keyCompare : SourceIndex.CompareTo(other.SourceIndex);
        }
    }

    internal sealed class VividParticleSortScratch : IDisposable
    {
        public NativeList<VividParticleSortEntry> Entries;
        public NativeList<byte> Visited;
        public NativeArray<int> DidReorder;

        public void EnsureCapacity(int count)
        {
            if (!Entries.IsCreated)
                Entries = new NativeList<VividParticleSortEntry>(math.max(64, count), Allocator.Persistent);
            if (!Visited.IsCreated)
                Visited = new NativeList<byte>(math.max(64, count), Allocator.Persistent);
            if (!DidReorder.IsCreated)
                DidReorder = new NativeArray<int>(1, Allocator.Persistent);

            if (Entries.Capacity < count)
                Entries.Capacity = math.ceilpow2(math.max(64, count));
            if (Visited.Capacity < count)
                Visited.Capacity = math.ceilpow2(math.max(64, count));
        }

        public void Dispose()
        {
            if (Entries.IsCreated)
                Entries.Dispose();
            if (Visited.IsCreated)
                Visited.Dispose();
            if (DidReorder.IsCreated)
                DidReorder.Dispose();
            Entries = default;
            Visited = default;
            DidReorder = default;
        }
    }

    [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
    internal unsafe struct VividParticleEcsSortJob : IJob
    {
        public VividParticleEcsColumnView Columns;
        public int ActiveCount;
        public int SortMode;
        public int SimulationSpace;
        public float4x4 LocalToWorld;
        public float3 CameraPositionWS;
        public NativeList<VividParticleSortEntry> Entries;
        public NativeList<byte> Visited;
        public NativeArray<int> DidReorder;

        public void Execute()
        {
            DidReorder[0] = 0;
            int count = math.min(ActiveCount, Columns.Capacity);
            if (count <= 1 || !Columns.IsValid)
                return;

            Entries.ResizeUninitialized(count);
            bool isLocal = SimulationSpace == (int)VividParticleSystemSimulationSpace.Local;
            bool alreadySorted = true;
            float previousKey = float.NegativeInfinity;

            for (int i = 0; i < count; i++)
            {
                float key;
                if (SortMode == (int)VividParticleSortMode.ByDistance)
                {
                    float3 posWS = isLocal ? math.transform(LocalToWorld, Columns.Positions[i]) : Columns.Positions[i];
                    // Negative distance squared: farthest particles draw first, nearest draw last (in front).
                    key = -math.lengthsq(posWS - CameraPositionWS);
                }
                else
                {
                    float age = Columns.StartLifetimes[i] - Columns.RemainingLifetimes[i];
                    // OldestInFront: younger draw first (smaller age), oldest draw last (in front).
                    // YoungestInFront: oldest draw first (larger age -> negative key), youngest draw last.
                    key = SortMode == (int)VividParticleSortMode.OldestInFront ? age : -age;
                }

                if (key < previousKey)
                    alreadySorted = false;
                previousKey = key;

                Entries[i] = new VividParticleSortEntry
                {
                    Key = key,
                    SourceIndex = i,
                };
            }

            if (alreadySorted)
                return;

            Entries.AsArray().Sort();

            Visited.ResizeUninitialized(count);
            for (int i = 0; i < count; i++)
                Visited[i] = 0;
            for (int i = 0; i < count; i++)
            {
                if (Visited[i] != 0)
                    continue;

                int src = Entries[i].SourceIndex;
                if (src == i)
                {
                    Visited[i] = 1;
                    continue;
                }

                // Cycle decomposition in-place permutation across all active SoA columns.
                float3 savedPosition = Columns.Positions[i];
                float3 savedVelocity = Columns.Velocities[i];
                float3 savedAnimatedVelocity = Columns.AnimatedVelocities != null ? Columns.AnimatedVelocities[i] : default;
                float3 savedInitialEmitterVelocity = Columns.InitialEmitterVelocities != null ? Columns.InitialEmitterVelocities[i] : default;
                float savedStartLifetime = Columns.StartLifetimes[i];
                float savedRemainingLifetime = Columns.RemainingLifetimes[i];
                float4 savedColor = Columns.Colors[i];
                float savedSize = Columns.Sizes[i];
                int savedMeshIndex = Columns.MeshIndices[i];
                float3 savedAccumulatedRotation = Columns.AccumulatedRotations != null ? Columns.AccumulatedRotations[i] : default;
                uint savedRandomSeed = Columns.RandomSeeds != null ? Columns.RandomSeeds[i] : 0u;
                int savedTrailIndex = Columns.TrailHandleIndices != null ? Columns.TrailHandleIndices[i] : -1;
                int savedTrailGen = Columns.TrailHandleGenerations != null ? Columns.TrailHandleGenerations[i] : 0;
                float3 savedNoisePhase = Columns.NoisePhases != null ? Columns.NoisePhases[i] : default;
                float savedNoiseSize = Columns.NoiseSizeMultipliers != null ? Columns.NoiseSizeMultipliers[i] : 1.0f;
                byte savedTriggerPrev = Columns.TriggerPreviousInside != null ? Columns.TriggerPreviousInside[i] : (byte)0;
                byte savedTriggerCur = Columns.TriggerCurrentInside != null ? Columns.TriggerCurrentInside[i] : (byte)0;
                ulong savedTriggerId = Columns.TriggerColliderEntityIds != null ? Columns.TriggerColliderEntityIds[i] : 0UL;
                byte savedKeep = Columns.KeepMask != null ? Columns.KeepMask[i] : (byte)1;

                int dst = i;
                while (true)
                {
                    Visited[dst] = 1;
                    int nextSrc = Entries[dst].SourceIndex;
                    if (nextSrc == i)
                        break;

                    CopySlot(nextSrc, dst);
                    dst = nextSrc;
                }

                Columns.Positions[dst] = savedPosition;
                Columns.Velocities[dst] = savedVelocity;
                if (Columns.AnimatedVelocities != null)
                    Columns.AnimatedVelocities[dst] = savedAnimatedVelocity;
                if (Columns.InitialEmitterVelocities != null)
                    Columns.InitialEmitterVelocities[dst] = savedInitialEmitterVelocity;
                Columns.StartLifetimes[dst] = savedStartLifetime;
                Columns.RemainingLifetimes[dst] = savedRemainingLifetime;
                Columns.Colors[dst] = savedColor;
                Columns.Sizes[dst] = savedSize;
                Columns.MeshIndices[dst] = savedMeshIndex;
                if (Columns.AccumulatedRotations != null)
                    Columns.AccumulatedRotations[dst] = savedAccumulatedRotation;
                if (Columns.RandomSeeds != null)
                    Columns.RandomSeeds[dst] = savedRandomSeed;
                if (Columns.TrailHandleIndices != null)
                    Columns.TrailHandleIndices[dst] = savedTrailIndex;
                if (Columns.TrailHandleGenerations != null)
                    Columns.TrailHandleGenerations[dst] = savedTrailGen;
                if (Columns.NoisePhases != null)
                    Columns.NoisePhases[dst] = savedNoisePhase;
                if (Columns.NoiseSizeMultipliers != null)
                    Columns.NoiseSizeMultipliers[dst] = savedNoiseSize;
                if (Columns.TriggerPreviousInside != null)
                    Columns.TriggerPreviousInside[dst] = savedTriggerPrev;
                if (Columns.TriggerCurrentInside != null)
                    Columns.TriggerCurrentInside[dst] = savedTriggerCur;
                if (Columns.TriggerColliderEntityIds != null)
                    Columns.TriggerColliderEntityIds[dst] = savedTriggerId;
                if (Columns.KeepMask != null)
                    Columns.KeepMask[dst] = savedKeep;
            }

            DidReorder[0] = 1;
        }

        private void CopySlot(int src, int dst)
        {
            Columns.Positions[dst] = Columns.Positions[src];
            Columns.Velocities[dst] = Columns.Velocities[src];
            if (Columns.AnimatedVelocities != null)
                Columns.AnimatedVelocities[dst] = Columns.AnimatedVelocities[src];
            if (Columns.InitialEmitterVelocities != null)
                Columns.InitialEmitterVelocities[dst] = Columns.InitialEmitterVelocities[src];
            Columns.StartLifetimes[dst] = Columns.StartLifetimes[src];
            Columns.RemainingLifetimes[dst] = Columns.RemainingLifetimes[src];
            Columns.Colors[dst] = Columns.Colors[src];
            Columns.Sizes[dst] = Columns.Sizes[src];
            Columns.MeshIndices[dst] = Columns.MeshIndices[src];
            if (Columns.AccumulatedRotations != null)
                Columns.AccumulatedRotations[dst] = Columns.AccumulatedRotations[src];
            if (Columns.RandomSeeds != null)
                Columns.RandomSeeds[dst] = Columns.RandomSeeds[src];
            if (Columns.TrailHandleIndices != null)
                Columns.TrailHandleIndices[dst] = Columns.TrailHandleIndices[src];
            if (Columns.TrailHandleGenerations != null)
                Columns.TrailHandleGenerations[dst] = Columns.TrailHandleGenerations[src];
            if (Columns.NoisePhases != null)
                Columns.NoisePhases[dst] = Columns.NoisePhases[src];
            if (Columns.NoiseSizeMultipliers != null)
                Columns.NoiseSizeMultipliers[dst] = Columns.NoiseSizeMultipliers[src];
            if (Columns.TriggerPreviousInside != null)
                Columns.TriggerPreviousInside[dst] = Columns.TriggerPreviousInside[src];
            if (Columns.TriggerCurrentInside != null)
                Columns.TriggerCurrentInside[dst] = Columns.TriggerCurrentInside[src];
            if (Columns.TriggerColliderEntityIds != null)
                Columns.TriggerColliderEntityIds[dst] = Columns.TriggerColliderEntityIds[src];
            if (Columns.KeepMask != null)
                Columns.KeepMask[dst] = Columns.KeepMask[src];
        }
    }
}
