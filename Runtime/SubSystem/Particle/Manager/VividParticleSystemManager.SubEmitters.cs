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
        private struct VividParticleSubEmitterCommand : IComparable<VividParticleSubEmitterCommand>
        {
            public VividParticleSystemHandle Target;
            public VividParticleSubEmitterParticleData Particle;
            public VividParticleSubEmitterProperties Properties;
            public int Depth;

            public int CompareTo(VividParticleSubEmitterCommand other)
            {
                int slotCompare = Target.Slot.CompareTo(other.Target.Slot);
                if (slotCompare != 0)
                    return slotCompare;

                int versionCompare = Target.Version.CompareTo(other.Target.Version);
                return versionCompare != 0 ? versionCompare : Depth.CompareTo(other.Depth);
            }
        }

        private struct VividParticleSubEmitterBinding
        {
            public VividParticleSystemHandle Target;
            public VividParticleSubEmitterProperties Properties;
            public float Probability;
            public int EntryIndex;
        }

        private enum VividParticleSubEmitterEventSource
        {
            ParticleColumns,
            ParticleData,
            CollisionEvents,
            TriggerEvents,
        }

        private unsafe struct VividParticleSubEmitterEventWork
        {
            [NativeDisableUnsafePtrRestriction]
            public VividParticleSubEmitterBinding* Bindings;
            public int BindingCount;
            public int Source;
            public int StartIndex;
            public int EventCount;
            public int Depth;
            public int SimulationSpace;
            public float4x4 LocalToWorld;

            [NativeDisableUnsafePtrRestriction]
            public float3* Positions;
            [NativeDisableUnsafePtrRestriction]
            public float3* Velocities;
            [NativeDisableUnsafePtrRestriction]
            public float3* AnimatedVelocities;
            [NativeDisableUnsafePtrRestriction]
            public float3* Rotations;
            [NativeDisableUnsafePtrRestriction]
            public float4* Colors;
            [NativeDisableUnsafePtrRestriction]
            public float* StartLifetimes;
            [NativeDisableUnsafePtrRestriction]
            public float* RemainingLifetimes;
            [NativeDisableUnsafePtrRestriction]
            public float* Sizes;
            [NativeDisableUnsafePtrRestriction]
            public uint* RandomSeeds;
            [NativeDisableUnsafePtrRestriction]
            public VividParticleSubEmitterParticleData* ParticleData;
            [NativeDisableUnsafePtrRestriction]
            public VividParticleNativeCollisionEvent* CollisionEvents;
            [NativeDisableUnsafePtrRestriction]
            public VividParticleNativeTriggerEvent* TriggerEvents;
        }

        private unsafe struct VividParticleSubEmitterInitializeWork
        {
            public VividParticleEcsInitializeParticlesWork InitializeWork;
            [NativeDisableUnsafePtrRestriction]
            public VividParticleSubEmitterCommand* Commands;
            public float4x4 WorldToLocalMatrix;
            public quaternion WorldRotation;
            public quaternion InverseWorldRotation;
        }

        private readonly struct VividParticleSubEmitterInitializedRange
        {
            public VividParticleSubEmitterInitializedRange(
                ParticleSystemState state,
                int startIndex,
                int count,
                int depth)
            {
                State = state;
                StartIndex = startIndex;
                Count = count;
                Depth = depth;
            }

            public ParticleSystemState State { get; }
            public int StartIndex { get; }
            public int Count { get; }
            public int Depth { get; }
        }

        private readonly struct VividParticleSubEmitterBirthRange
        {
            public VividParticleSubEmitterBirthRange(int startIndex, int count, int depth)
            {
                StartIndex = startIndex;
                Count = count;
                Depth = depth;
            }

            public int StartIndex { get; }
            public int Count { get; }
            public int Depth { get; }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct VividParticleSubEmitterCommandProducerJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<VividParticleSubEmitterEventWork> Works;
            public NativeList<VividParticleSubEmitterCommand>.ParallelWriter Commands;

            public void Execute(int workIndex)
            {
                VividParticleSubEmitterEventWork work = Works[workIndex];
                for (int eventOffset = 0; eventOffset < work.EventCount; eventOffset++)
                {
                    if (!TryReadParticle(work, eventOffset, out VividParticleSubEmitterParticleData particle))
                        continue;

                    for (int bindingIndex = 0; bindingIndex < work.BindingCount; bindingIndex++)
                    {
                        VividParticleSubEmitterBinding binding = work.Bindings[bindingIndex];
                        if (!PassesProbability(
                                particle.RandomSeed,
                                binding.EntryIndex,
                                binding.Probability))
                        {
                            continue;
                        }

                        Commands.AddNoResize(new VividParticleSubEmitterCommand
                        {
                            Target = binding.Target,
                            Particle = particle,
                            Properties = binding.Properties,
                            Depth = work.Depth,
                        });
                    }
                }
            }

            private static bool TryReadParticle(
                VividParticleSubEmitterEventWork work,
                int eventOffset,
                out VividParticleSubEmitterParticleData particle)
            {
                int sourceIndex = work.StartIndex + eventOffset;
                switch ((VividParticleSubEmitterEventSource)work.Source)
                {
                    case VividParticleSubEmitterEventSource.ParticleColumns:
                        if (work.Positions == null || work.Velocities == null)
                        {
                            particle = default;
                            return false;
                        }
                        particle = new VividParticleSubEmitterParticleData
                        {
                            Position = work.Positions[sourceIndex],
                            Velocity = work.Velocities[sourceIndex]
                                + (work.AnimatedVelocities != null
                                    ? work.AnimatedVelocities[sourceIndex]
                                    : float3.zero),
                            Rotation = work.Rotations != null
                                ? work.Rotations[sourceIndex]
                                : float3.zero,
                            Color = work.Colors != null
                                ? work.Colors[sourceIndex]
                                : new float4(1.0f),
                            StartLifetime = work.StartLifetimes != null
                                ? work.StartLifetimes[sourceIndex]
                                : 0.0f,
                            RemainingLifetime = work.RemainingLifetimes != null
                                ? work.RemainingLifetimes[sourceIndex]
                                : 0.0f,
                            Size = work.Sizes != null ? work.Sizes[sourceIndex] : 1.0f,
                            RandomSeed = work.RandomSeeds != null
                                ? work.RandomSeeds[sourceIndex]
                                : (uint)(sourceIndex + 1),
                        };
                        TransformToWorld(ref particle, work);
                        return true;

                    case VividParticleSubEmitterEventSource.ParticleData:
                        if (work.ParticleData == null)
                        {
                            particle = default;
                            return false;
                        }
                        particle = work.ParticleData[sourceIndex];
                        TransformToWorld(ref particle, work);
                        return true;

                    case VividParticleSubEmitterEventSource.CollisionEvents:
                        if (work.CollisionEvents == null)
                        {
                            particle = default;
                            return false;
                        }
                        particle = work.CollisionEvents[sourceIndex].Particle;
                        return true;

                    case VividParticleSubEmitterEventSource.TriggerEvents:
                        if (work.TriggerEvents == null
                            || work.TriggerEvents[sourceIndex].EventType
                                != (int)VividParticleTriggerEventType.Enter)
                        {
                            particle = default;
                            return false;
                        }
                        particle = work.TriggerEvents[sourceIndex].Particle;
                        return true;

                    default:
                        particle = default;
                        return false;
                }
            }

            private static void TransformToWorld(
                ref VividParticleSubEmitterParticleData particle,
                VividParticleSubEmitterEventWork work)
            {
                if (work.SimulationSpace != (int)VividParticleSystemSimulationSpace.Local)
                    return;

                particle.Position = math.transform(work.LocalToWorld, particle.Position);
                particle.Velocity = math.mul((float3x3)work.LocalToWorld, particle.Velocity);
                quaternion worldRotation = math.mul(
                    new quaternion((float3x3)work.LocalToWorld),
                    quaternion.EulerXYZ(particle.Rotation));
                particle.Rotation = QuaternionToEulerXYZ(worldRotation.value);
            }

            private static float3 QuaternionToEulerXYZ(float4 quaternionValue)
            {
                float x = quaternionValue.x;
                float y = quaternionValue.y;
                float z = quaternionValue.z;
                float w = quaternionValue.w;
                float roll = math.atan2(
                    2.0f * (w * x + y * z),
                    1.0f - 2.0f * (x * x + y * y));
                float pitch = math.asin(math.clamp(2.0f * (w * y - z * x), -1.0f, 1.0f));
                float yaw = math.atan2(
                    2.0f * (w * z + x * y),
                    1.0f - 2.0f * (y * y + z * z));
                return new float3(roll, pitch, yaw);
            }

            private static bool PassesProbability(uint seed, int entryIndex, float probability)
            {
                probability = math.saturate(probability);
                if (probability <= 0.0f)
                    return false;
                if (probability >= 1.0f)
                    return true;

                uint value = seed ^ (uint)(entryIndex + 1) * 747796405u;
                value ^= value >> 16;
                value *= 2246822519u;
                value ^= value >> 13;
                return (value & 0x00ffffffu) * (1.0f / 16777216.0f) < probability;
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct VividParticleSubEmitterInitializeJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<VividParticleSubEmitterInitializeWork> Works;

            public void Execute(int workIndex)
            {
                VividParticleSubEmitterInitializeWork work = Works[workIndex];
                VividParticleEcsInitializeParticlesJob.ExecuteWork(work.InitializeWork);
                int count = math.max(0, work.InitializeWork.Count);
                for (int localIndex = 0; localIndex < count; localIndex++)
                {
                    int particleIndex = work.InitializeWork.StartIndex + localIndex;
                    if ((uint)particleIndex >= (uint)work.InitializeWork.Capacity)
                        break;

                    ApplyParentParticle(
                        work,
                        work.Commands[localIndex],
                        particleIndex);
                }
            }

            private static void ApplyParentParticle(
                VividParticleSubEmitterInitializeWork work,
                VividParticleSubEmitterCommand command,
                int particleIndex)
            {
                VividParticleEcsInitializeParticlesWork initialize = work.InitializeWork;
                VividParticleSubEmitterParticleData parent = command.Particle;
                bool localSimulation = initialize.SimulationSpace
                    == (int)VividParticleSystemSimulationSpace.Local;
                float3 emitterWorldPosition = initialize.LocalToWorldMatrix.c3.xyz;
                float3 initializedPosition = initialize.Positions[particleIndex];
                float3 worldOffset = localSimulation
                    ? math.mul((float3x3)initialize.LocalToWorldMatrix, initializedPosition)
                    : initializedPosition - emitterWorldPosition;
                float3 initializedVelocity = initialize.Velocities[particleIndex];
                float3 worldVelocity = localSimulation
                    ? math.mul(work.WorldRotation, initializedVelocity)
                    : initializedVelocity;
                if ((command.Properties & VividParticleSubEmitterProperties.InheritVelocity) != 0)
                    worldVelocity += parent.Velocity;

                float3 worldPosition = parent.Position + worldOffset;
                initialize.Positions[particleIndex] = localSimulation
                    ? math.transform(work.WorldToLocalMatrix, worldPosition)
                    : worldPosition;
                initialize.Velocities[particleIndex] = localSimulation
                    ? math.mul((float3x3)work.WorldToLocalMatrix, worldVelocity)
                    : worldVelocity;

                float4 color = initialize.StartColor;
                if ((command.Properties & VividParticleSubEmitterProperties.InheritColor) != 0)
                    color *= parent.Color;
                initialize.Colors[particleIndex] = color;

                float size = initialize.StartSize;
                if ((command.Properties & VividParticleSubEmitterProperties.InheritSize) != 0)
                    size *= math.max(0.0f, parent.Size);
                initialize.Sizes[particleIndex] = size;

                float lifetime = initialize.StartLifetime;
                if ((command.Properties & VividParticleSubEmitterProperties.InheritLifetime) != 0)
                {
                    lifetime = math.max(
                        VividParticleMainModule.MinimumStartLifetime,
                        parent.StartLifetime);
                }
                initialize.StartLifetimes[particleIndex] = lifetime;
                initialize.RemainingLifetimes[particleIndex] = lifetime;

                if (initialize.AccumulatedRotations != null)
                {
                    float3 rotation = float3.zero;
                    if ((command.Properties & VividParticleSubEmitterProperties.InheritRotation) != 0)
                    {
                        quaternion worldRotation = quaternion.EulerXYZ(parent.Rotation);
                        quaternion particleRotation = localSimulation
                            ? math.mul(work.InverseWorldRotation, worldRotation)
                            : worldRotation;
                        rotation = QuaternionToEulerXYZ(particleRotation.value);
                    }
                    initialize.AccumulatedRotations[particleIndex] = rotation;
                }

                if (initialize.RandomSeeds != null)
                {
                    uint randomSeed = initialize.RandomSeeds[particleIndex] ^ parent.RandomSeed;
                    initialize.RandomSeeds[particleIndex] = randomSeed == 0u ? 1u : randomSeed;
                }
            }

            private static float3 QuaternionToEulerXYZ(float4 quaternionValue)
            {
                float x = quaternionValue.x;
                float y = quaternionValue.y;
                float z = quaternionValue.z;
                float w = quaternionValue.w;
                return new float3(
                    math.atan2(2.0f * (w * x + y * z), 1.0f - 2.0f * (x * x + y * y)),
                    math.asin(math.clamp(2.0f * (w * y - z * x), -1.0f, 1.0f)),
                    math.atan2(2.0f * (w * z + x * y), 1.0f - 2.0f * (y * y + z * z)));
            }
        }

        private static void QueueSubEmitterEvent(
            ParticleSystemState sourceState,
            VividParticleSubEmitterType type,
            VividParticleSubEmitterParticleData particle,
            int depth = 0)
        {
            VividParticleSubEmittersModule module = sourceState?.system?.subEmitters;
            if (module == null || !module.enabled)
                return;

            int count = module.subEmittersCount;
            for (int index = 0; index < count; index++)
            {
                VividParticleSubEmitter entry = module.GetEntryUnchecked(index);
                if (entry.type == type)
                    QueueSubEmitterEntry(sourceState, entry, index, particle, depth);
            }
        }

        private static void QueueSubEmitterEntry(
            ParticleSystemState sourceState,
            VividParticleSubEmitter entry,
            int entryIndex,
            VividParticleSubEmitterParticleData particle,
            int depth)
        {
            if (sourceState == null
                || entry.system == null
                || depth >= MaximumSubEmitterCommandDepth
                || !PassesSubEmitterProbability(particle.RandomSeed, entryIndex, entry.emitProbability))
            {
                if (depth >= MaximumSubEmitterCommandDepth)
                    AddDroppedSubEmitterCommands(1);
                return;
            }

            if (!s_States.TryGetValue(entry.system, out ParticleSystemState targetState)
                || targetState == null)
            {
                AddDroppedSubEmitterCommands(1);
                return;
            }

            EnsureSubEmitterCommandList();
            if (s_SubEmitterCommands.Length >= MaximumSubEmitterCommandsPerFlush)
            {
                AddDroppedSubEmitterCommands(1);
                return;
            }

            var command = new VividParticleSubEmitterCommand
            {
                Target = targetState.systemHandle,
                Particle = particle,
                Properties = entry.properties,
                Depth = depth,
            };
            if (s_SubEmitterCommands.Length > 0
                && s_SubEmitterCommands[s_SubEmitterCommands.Length - 1].CompareTo(command) > 0)
            {
                s_SubEmitterCommandsRequireSort = true;
            }
            s_SubEmitterCommands.Add(command);
        }

        private static void EnsureSubEmitterCommandList()
        {
            if (!s_SubEmitterCommands.IsCreated)
            {
                s_SubEmitterCommands = new NativeList<VividParticleSubEmitterCommand>(
                    32,
                    Allocator.Persistent);
            }
        }

        private static void EnsureSubEmitterProducerLists()
        {
            EnsureSubEmitterCommandList();
            if (!s_SubEmitterEventWorks.IsCreated)
            {
                s_SubEmitterEventWorks = new NativeList<VividParticleSubEmitterEventWork>(
                    32,
                    Allocator.Persistent);
            }
        }

        private static void EnsureSubEmitterConsumeLists()
        {
            EnsureSubEmitterCommandList();
            if (!s_SubEmitterConsumeCommands.IsCreated)
            {
                s_SubEmitterConsumeCommands = new NativeList<VividParticleSubEmitterCommand>(
                    32,
                    Allocator.Persistent);
            }
            if (!s_SubEmitterInitializeWorks.IsCreated)
            {
                s_SubEmitterInitializeWorks = new NativeList<VividParticleSubEmitterInitializeWork>(
                    16,
                    Allocator.Persistent);
            }
            if (!s_SubEmitterInitializeCommands.IsCreated)
            {
                s_SubEmitterInitializeCommands = new NativeList<VividParticleSubEmitterCommand>(
                    32,
                    Allocator.Persistent);
            }
            if (!s_PendingSubEmitterInitializeWorks.IsCreated)
            {
                s_PendingSubEmitterInitializeWorks = new NativeList<VividParticleSubEmitterInitializeWork>(
                    16,
                    Allocator.Persistent);
            }
            if (!s_PendingSubEmitterInitializeCommands.IsCreated)
            {
                s_PendingSubEmitterInitializeCommands = new NativeList<VividParticleSubEmitterCommand>(
                    32,
                    Allocator.Persistent);
            }
        }

        private static void RegisterSubEmitterProducerSource(ParticleSystemState state)
        {
            if (state != null && s_SubEmitterProducerSourceSet.Add(state))
                s_SubEmitterProducerSources.Add(state);
        }

        private static bool TryAppendSubEmitterEventWork(
            ParticleSystemState source,
            VividParticleSubEmitterEventWork work)
        {
            if (source == null || work.EventCount <= 0 || work.BindingCount <= 0)
                return false;

            if (work.Depth >= MaximumSubEmitterCommandDepth)
            {
                AddDroppedSubEmitterCommands((long)work.EventCount * work.BindingCount);
                return false;
            }

            EnsureSubEmitterProducerLists();
            int remainingCommandCapacity = math.max(
                0,
                MaximumSubEmitterCommandsPerFlush
                    - s_SubEmitterCommands.Length
                    - s_SubEmitterProducerReservedCommandCount);
            int allowedEventCount = remainingCommandCapacity / work.BindingCount;
            if (allowedEventCount <= 0)
            {
                AddDroppedSubEmitterCommands((long)work.EventCount * work.BindingCount);
                return false;
            }

            if (work.EventCount > allowedEventCount)
            {
                AddDroppedSubEmitterCommands(
                    (long)(work.EventCount - allowedEventCount) * work.BindingCount);
                work.EventCount = allowedEventCount;
            }

            s_SubEmitterProducerReservedCommandCount += work.EventCount * work.BindingCount;
            s_SubEmitterEventWorks.Add(work);
            RegisterSubEmitterProducerSource(source);
            return true;
        }

        private static void AddDroppedSubEmitterCommands(long count)
        {
            if (count <= 0 || s_PendingSubEmitterDroppedCommandCount == int.MaxValue)
                return;

            long next = (long)s_PendingSubEmitterDroppedCommandCount + count;
            s_PendingSubEmitterDroppedCommandCount = next >= int.MaxValue
                ? int.MaxValue
                : (int)next;
        }

        private static void RunSubEmitterCommandProducer()
        {
            using var producerScope = s_SubEmitterProduceMarker.Auto();
            int workCount = s_SubEmitterEventWorks.IsCreated ? s_SubEmitterEventWorks.Length : 0;
            s_LastSubEmitterProducerWorkCount = workCount;
            s_LastSubEmitterProducerInlineWorkCount = 0;
            s_LastSubEmitterProducerScheduledWorkCount = 0;
            s_LastSubEmitterProducerCandidateCount = 0;
            if (workCount <= 0)
                return;

            int commandCapacity = s_SubEmitterCommands.Length;
            int initialCommandCount = commandCapacity;
            bool producerRequiresSort = workCount > 1;
            NativeArray<VividParticleSubEmitterEventWork> works = s_SubEmitterEventWorks.AsArray();
            for (int workIndex = 0; workIndex < works.Length; workIndex++)
            {
                VividParticleSubEmitterEventWork work = works[workIndex];
                producerRequiresSort |= work.BindingCount > 1;
                long additionalCapacity = (long)work.EventCount * work.BindingCount;
                s_LastSubEmitterProducerCandidateCount = additionalCapacity
                    >= int.MaxValue - s_LastSubEmitterProducerCandidateCount
                        ? int.MaxValue
                        : s_LastSubEmitterProducerCandidateCount + (int)additionalCapacity;
                commandCapacity = additionalCapacity >= int.MaxValue - commandCapacity
                    ? int.MaxValue
                    : commandCapacity + (int)additionalCapacity;
            }
            commandCapacity = math.min(commandCapacity, MaximumSubEmitterCommandsPerFlush);
            if (s_SubEmitterCommands.Capacity < commandCapacity)
                s_SubEmitterCommands.Capacity = commandCapacity;

            var producer = new VividParticleSubEmitterCommandProducerJob
            {
                Works = works,
                Commands = s_SubEmitterCommands.AsParallelWriter(),
            };
            if (workCount == 1)
            {
                producer.Execute(0);
                s_LastSubEmitterProducerInlineWorkCount = 1;
            }
            else
            {
                producer.Schedule(workCount, innerloopBatchCount: 1).Complete();
                s_LastSubEmitterProducerScheduledWorkCount = workCount;
            }

            if (s_LastSubEmitterProducerCandidateCount > 0
                && (initialCommandCount > 0 || producerRequiresSort))
            {
                s_SubEmitterCommandsRequireSort = true;
            }

            s_SubEmitterEventWorks.Clear();
            s_SubEmitterProducerReservedCommandCount = 0;
            for (int index = 0; index < s_SubEmitterProducerSources.Count; index++)
                s_SubEmitterProducerSources[index]?.CompleteSubEmitterProducerRead();
            s_SubEmitterProducerSources.Clear();
            s_SubEmitterProducerSourceSet.Clear();
        }

        private static bool PassesSubEmitterProbability(uint seed, int entryIndex, float probability)
        {
            probability = Mathf.Clamp01(probability);
            if (probability <= 0.0f)
                return false;
            if (probability >= 1.0f)
                return true;

            uint value = seed ^ (uint)(entryIndex + 1) * 747796405u;
            value ^= value >> 16;
            value *= 2246822519u;
            value ^= value >> 13;
            float sample = (value & 0x00ffffffu) * (1.0f / 16777216.0f);
            return sample < probability;
        }

        private static void CompletePendingParticleDataInitialization()
        {
            if (!s_HasPendingSubEmitterInitialization
                && !s_HasPendingEmissionInitialization)
            {
                return;
            }

            using (s_PostSimulationInitializeCompleteMarker.Auto())
            {
                JobHandle combinedHandle = default;
                bool hasHandle = false;
                if (s_HasPendingSubEmitterInitialization)
                {
                    combinedHandle = s_PendingSubEmitterInitializeHandle;
                    hasHandle = true;
                }

                if (s_HasPendingEmissionInitialization)
                {
                    combinedHandle = hasHandle
                        ? JobHandle.CombineDependencies(
                            combinedHandle,
                            s_PendingEmissionInitializeHandle)
                        : s_PendingEmissionInitializeHandle;
                    hasHandle = true;
                }

                if (hasHandle)
                    combinedHandle.Complete();

                if (s_HasPendingSubEmitterInitialization)
                {
                    s_PendingSubEmitterInitializeHandle = default;
                    s_HasPendingSubEmitterInitialization = false;
                    if (s_PendingSubEmitterInitializeWorks.IsCreated)
                        s_PendingSubEmitterInitializeWorks.Clear();
                    if (s_PendingSubEmitterInitializeCommands.IsCreated)
                        s_PendingSubEmitterInitializeCommands.Clear();
                    s_SubEmitterDeferredCompleteCount++;
                }

                if (s_HasPendingEmissionInitialization)
                {
                    s_PendingEmissionInitializeHandle = default;
                    s_HasPendingEmissionInitialization = false;
                    if (s_PendingEmissionInitializeWorks.IsCreated)
                        s_PendingEmissionInitializeWorks.Clear();
                    s_EmissionManagedDeferredCompleteCount++;
                }
            }
        }

        private static JobHandle GetPendingParticleDataInitializationDependency(
            out bool hasDependency)
        {
            hasDependency = s_HasPendingSubEmitterInitialization
                || s_HasPendingEmissionInitialization;
            if (!hasDependency)
                return default;

            if (!s_HasPendingSubEmitterInitialization)
                return s_PendingEmissionInitializeHandle;
            if (!s_HasPendingEmissionInitialization)
                return s_PendingSubEmitterInitializeHandle;
            return JobHandle.CombineDependencies(
                s_PendingSubEmitterInitializeHandle,
                s_PendingEmissionInitializeHandle);
        }

        private static void DeferSubEmitterInitialization(JobHandle handle, int workCount)
        {
            NativeList<VividParticleSubEmitterInitializeWork> workSwap =
                s_PendingSubEmitterInitializeWorks;
            s_PendingSubEmitterInitializeWorks = s_SubEmitterInitializeWorks;
            s_SubEmitterInitializeWorks = workSwap;
            s_SubEmitterInitializeWorks.Clear();

            NativeList<VividParticleSubEmitterCommand> commandSwap =
                s_PendingSubEmitterInitializeCommands;
            s_PendingSubEmitterInitializeCommands = s_SubEmitterInitializeCommands;
            s_SubEmitterInitializeCommands = commandSwap;
            s_SubEmitterInitializeCommands.Clear();

            s_PendingSubEmitterInitializeHandle = handle;
            s_HasPendingSubEmitterInitialization = true;
            s_LastSubEmitterConsumeDeferredWorkCount += workCount;
            s_SubEmitterDeferredScheduleCount++;
            JobHandle.ScheduleBatchedJobs();
        }

        private static void DeferEmissionInitialization(
            JobHandle dependency,
            bool hasDependency,
            int workCount)
        {
            var initializeJob = new VividParticleEcsInitializeParticlesJob
            {
                Works = s_EmissionInitializeWorks.AsArray(),
            };
            JobHandle handle = hasDependency
                ? initializeJob.Schedule(workCount, innerloopBatchCount: 1, dependency)
                : initializeJob.Schedule(workCount, innerloopBatchCount: 1);

            NativeList<VividParticleEcsInitializeParticlesWork> workSwap =
                s_PendingEmissionInitializeWorks;
            s_PendingEmissionInitializeWorks = s_EmissionInitializeWorks;
            s_EmissionInitializeWorks = workSwap;
            s_EmissionInitializeWorks.Clear();

            s_PendingEmissionInitializeHandle = handle;
            s_HasPendingEmissionInitialization = true;
            s_LastEmissionManagedInitializeDeferredWorkCount += workCount;
            s_EmissionManagedDeferredScheduleCount++;
            JobHandle.ScheduleBatchedJobs();
        }

        private static void FlushSubEmitterCommands(bool allowDeferredInitialization = false)
        {
            CompletePendingParticleDataInitialization();
            s_LastSubEmitterConsumeGroupCount = 0;
            s_LastSubEmitterConsumeTargetResolveCount = 0;
            s_LastSubEmitterConsumeInitializeWorkCount = 0;
            s_LastSubEmitterConsumeSortCount = 0;
            s_LastSubEmitterConsumePassCount = 0;
            s_LastSubEmitterConsumeImmediateWorkCount = 0;
            s_LastSubEmitterConsumeDeferredWorkCount = 0;
            if (!s_SubEmitterCommands.IsCreated || s_SubEmitterCommands.Length == 0)
            {
                s_SubEmitterCommandsRequireSort = false;
                s_LastSubEmitterCommandCount = 0;
                s_LastSubEmitterDroppedCommandCount = s_PendingSubEmitterDroppedCommandCount;
                s_PendingSubEmitterDroppedCommandCount = 0;
                return;
            }

            EnsureSubEmitterConsumeLists();
            s_SubEmitterTouchedStates.Clear();
            int processedCount = 0;
            while (s_SubEmitterCommands.Length > 0
                && processedCount < MaximumSubEmitterCommandsPerFlush)
            {
                NativeList<VividParticleSubEmitterCommand> swap = s_SubEmitterConsumeCommands;
                bool consumeRequiresSort = s_SubEmitterCommandsRequireSort;
                s_SubEmitterConsumeCommands = s_SubEmitterCommands;
                s_SubEmitterCommands = swap;
                s_SubEmitterCommands.Clear();
                s_SubEmitterCommandsRequireSort = false;
                s_LastSubEmitterConsumePassCount++;

                if (consumeRequiresSort && s_SubEmitterConsumeCommands.Length > 1)
                {
                    using (s_SubEmitterConsumeSortMarker.Auto())
                        s_SubEmitterConsumeCommands.Sort();
                    s_LastSubEmitterConsumeSortCount++;
                }

                int remainingBudget = MaximumSubEmitterCommandsPerFlush - processedCount;
                int consumeCount = math.min(s_SubEmitterConsumeCommands.Length, remainingBudget);
                if (consumeCount < s_SubEmitterConsumeCommands.Length)
                {
                    AddDroppedSubEmitterCommands(
                        s_SubEmitterConsumeCommands.Length - consumeCount);
                }

                s_SubEmitterInitializeWorks.Clear();
                s_SubEmitterInitializeCommands.Clear();
                s_SubEmitterInitializedRanges.Clear();
                NativeArray<VividParticleSubEmitterCommand> commands =
                    s_SubEmitterConsumeCommands.AsArray();
                s_SubEmitterInitializeCommands.ResizeUninitialized(consumeCount);
                NativeArray<VividParticleSubEmitterCommand>.Copy(
                    commands,
                    0,
                    s_SubEmitterInitializeCommands.AsArray(),
                    0,
                    consumeCount);
                NativeArray<VividParticleSubEmitterCommand> initializeCommands =
                    s_SubEmitterInitializeCommands.AsArray();
                using (s_SubEmitterConsumeReserveMarker.Auto())
                {
                    int commandIndex = 0;
                    while (commandIndex < consumeCount)
                    {
                        VividParticleSubEmitterCommand firstCommand = commands[commandIndex];
                        int groupEnd = commandIndex + 1;
                        while (groupEnd < consumeCount
                            && commands[groupEnd].Target.Equals(firstCommand.Target)
                            && commands[groupEnd].Depth == firstCommand.Depth)
                        {
                            groupEnd++;
                        }

                        int groupCount = groupEnd - commandIndex;
                        s_LastSubEmitterConsumeGroupCount++;
                        s_LastSubEmitterConsumeTargetResolveCount++;
                        if (!TryResolveParticleState(firstCommand.Target, out ParticleSystemState targetState))
                        {
                            AddDroppedSubEmitterCommands(groupCount);
                            processedCount += groupCount;
                            commandIndex = groupEnd;
                            continue;
                        }

                        int initializedCount = targetState.ReserveSubEmitterBatch(
                            initializeCommands,
                            commandIndex,
                            groupCount,
                            s_SubEmitterInitializeWorks,
                            out int firstIndex);
                        if (initializedCount > 0)
                        {
                            s_SubEmitterInitializedRanges.Add(
                                new VividParticleSubEmitterInitializedRange(
                                    targetState,
                                    firstIndex,
                                    initializedCount,
                                    firstCommand.Depth + 1));
                            s_SubEmitterTouchedStates.Add(targetState);
                        }

                        processedCount += groupCount;
                        commandIndex = groupEnd;
                    }
                }

                int initializeWorkCount = s_SubEmitterInitializeWorks.Length;
                s_LastSubEmitterConsumeInitializeWorkCount += initializeWorkCount;
                bool requiresRecursiveRead = false;
                for (int rangeIndex = 0; rangeIndex < s_SubEmitterInitializedRanges.Count; rangeIndex++)
                {
                    VividParticleSubEmitterInitializedRange range =
                        s_SubEmitterInitializedRanges[rangeIndex];
                    requiresRecursiveRead |= range.State != null
                        && range.State.QueueBirthRange(range.StartIndex, range.Count, range.Depth);
                }

                bool deferredInitialization = false;
                if (initializeWorkCount > 0)
                {
                    using (s_SubEmitterConsumeInitializeMarker.Auto())
                    {
                        var initializeJob = new VividParticleSubEmitterInitializeJob
                        {
                            Works = s_SubEmitterInitializeWorks.AsArray(),
                        };
                        if (allowDeferredInitialization && !requiresRecursiveRead)
                        {
                            JobHandle initializeHandle = initializeJob.Schedule(
                                initializeWorkCount,
                                innerloopBatchCount: 1);
                            DeferSubEmitterInitialization(initializeHandle, initializeWorkCount);
                            deferredInitialization = true;
                        }
                        else if (initializeWorkCount == 1)
                        {
                            initializeJob.Execute(0);
                            s_LastSubEmitterConsumeImmediateWorkCount++;
                        }
                        else
                        {
                            initializeJob.Schedule(initializeWorkCount, 1).Complete();
                            s_LastSubEmitterConsumeImmediateWorkCount += initializeWorkCount;
                        }
                    }
                }

                if (!deferredInitialization)
                {
                    s_SubEmitterInitializeWorks.Clear();
                    s_SubEmitterInitializeCommands.Clear();
                    foreach (ParticleSystemState state in s_SubEmitterTouchedStates)
                        state?.AppendPendingSubEmitterProducerWorks();
                    if (s_SubEmitterEventWorks.IsCreated && s_SubEmitterEventWorks.Length > 0)
                        RunSubEmitterCommandProducer();
                }

                s_SubEmitterConsumeCommands.Clear();
            }

            if (s_SubEmitterCommands.Length > 0)
            {
                AddDroppedSubEmitterCommands(s_SubEmitterCommands.Length);
                s_SubEmitterCommands.Clear();
                s_SubEmitterCommandsRequireSort = false;
            }
            s_LastSubEmitterCommandCount = processedCount;
            s_LastSubEmitterDroppedCommandCount = s_PendingSubEmitterDroppedCommandCount;
            s_PendingSubEmitterDroppedCommandCount = 0;

            foreach (ParticleSystemState state in s_SubEmitterTouchedStates)
            {
                RefreshActiveSimulationState(state);
                RefreshActiveRendererState(state);
            }
            s_SubEmitterTouchedStates.Clear();
        }
    }
}
