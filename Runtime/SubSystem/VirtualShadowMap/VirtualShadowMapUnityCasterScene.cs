using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.PrimitiveScene;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 2: Zero-GC incremental scene manager for traditional Unity shadow casters
    // (MeshRenderer / SkinnedMeshRenderer). Separates stationary rigid MeshRenderers
    // into Static layer (Slice 1, 0 draw calls in steady state) and moving / deformable
    // renderers into Dynamic layer (Slice 0), emitting exact per-object invalidation bounds
    // for both Directional Clipmaps and Local VSM pools.
    internal sealed class VirtualShadowMapUnityCasterScene : IDisposable
    {
        internal const uint LocalInvalidationStaticBit = 1u << 0;
        internal const uint LocalInvalidationDynamicBit = 1u << 1;
        internal const int StationarySettleFrames = 2;
        internal const int ColdStaticWarmupFrames = 2;

        private struct TrackedCaster
        {
            public ulong EntityId;
            public Renderer Renderer;
            public Bounds PreviousBounds;
            public Bounds CurrentBounds;
            public bool IsRigidConservative;
            public bool IsDeformable;
            public bool IsStaticLayer;
            public bool MovedThisFrame;
            public bool SeenInSync;
            public int FramesSinceMove;
            public int EntryStart;
            public int EntryCount;
        }

        private struct CameraSteadyState
        {
            public ulong CameraId;
            public Vector3 Position;
            public Quaternion Rotation;
            public float FieldOfView;
            public uint LastStaticSceneRevision;
            public int WarmupFramesRemaining;
            public bool Initialized;
        }

        private sealed class MeshRendererTransformTracker : TransformTracker<MeshRenderer>
        {
            private readonly VirtualShadowMapUnityCasterScene m_Owner;
            public MeshRendererTransformTracker(VirtualShadowMapUnityCasterScene owner) => m_Owner = owner;
            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
                => m_Owner.OnTransformsChanged(transformedIds);
        }

        private sealed class SkinnedMeshTransformTracker : TransformTracker<SkinnedMeshRenderer>
        {
            private readonly VirtualShadowMapUnityCasterScene m_Owner;
            public SkinnedMeshTransformTracker(VirtualShadowMapUnityCasterScene owner) => m_Owner = owner;
            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
                => m_Owner.OnTransformsChanged(transformedIds);
        }

        private TrackedCaster[] m_Casters = new TrackedCaster[64];
        private int m_CasterCount;
        private readonly Dictionary<ulong, int> m_EntityToSlot = new(64);
        private readonly List<ulong> m_PendingMovedIds = new(32);

        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_AllEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[64];
        private int m_AllEntryCount;
        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_StaticEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[64];
        private int m_StaticEntryCount;
        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_DynamicEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[32];
        private int m_DynamicEntryCount;

        private NativeList<VividStaticShadowInvalidationBounds> m_StaticInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_DynamicInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_LocalInvalidationBounds;

        private CameraSteadyState[] m_CameraStates = new CameraSteadyState[4];
        private int m_CameraStateCount;

        private MeshRendererTransformTracker m_MeshTransformTracker;
        private SkinnedMeshTransformTracker m_SkinnedTransformTracker;
        private bool m_TrackingRegistered;
        private uint m_LastSyncedValidationRevision = uint.MaxValue;
        private uint m_StaticSceneRevision = 1u;
        private bool m_EntryListsDirty = true;
        private bool m_HasTrulyUnboundedCasters;
        private bool m_HasTerrainCasters;

        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] StaticEntries => m_StaticEntries;
        internal int StaticEntryCount => m_StaticEntryCount;
        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] DynamicEntries => m_DynamicEntries;
        internal int DynamicEntryCount => m_DynamicEntryCount;
        internal int TrackedCasterCount => m_CasterCount;
        internal uint StaticSceneRevision => m_StaticSceneRevision;
        internal bool HasTrulyUnboundedCasters => m_HasTrulyUnboundedCasters;
        internal bool HasTerrainCasters => m_HasTerrainCasters;
        internal NativeArray<VividStaticShadowInvalidationBounds> StaticInvalidationBounds =>
            m_StaticInvalidationBounds.IsCreated ? m_StaticInvalidationBounds.AsArray() : default;
        internal NativeArray<VividStaticShadowInvalidationBounds> DynamicInvalidationBounds =>
            m_DynamicInvalidationBounds.IsCreated ? m_DynamicInvalidationBounds.AsArray() : default;
        internal NativeArray<VividStaticShadowInvalidationBounds> LocalInvalidationBounds =>
            m_LocalInvalidationBounds.IsCreated ? m_LocalInvalidationBounds.AsArray() : default;
        internal int StaticInvalidationCount => m_StaticInvalidationBounds.IsCreated ? m_StaticInvalidationBounds.Length : 0;
        internal int DynamicInvalidationCount => m_DynamicInvalidationBounds.IsCreated ? m_DynamicInvalidationBounds.Length : 0;
        internal int LocalInvalidationCount => m_LocalInvalidationBounds.IsCreated ? m_LocalInvalidationBounds.Length : 0;

        internal void EnsureTracking()
        {
            if (m_TrackingRegistered)
                return;
            m_TrackingRegistered = true;
            m_MeshTransformTracker = new MeshRendererTransformTracker(this);
            m_SkinnedTransformTracker = new SkinnedMeshTransformTracker(this);
            ObjectDispatcherService.RegisterTransformTracker(m_MeshTransformTracker);
            ObjectDispatcherService.RegisterTransformTracker(m_SkinnedTransformTracker);
        }

        private void EnsureInvalidationLists()
        {
            if (!m_StaticInvalidationBounds.IsCreated)
                m_StaticInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(16, Allocator.Persistent);
            if (!m_DynamicInvalidationBounds.IsCreated)
                m_DynamicInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_LocalInvalidationBounds.IsCreated)
                m_LocalInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
        }

        private void OnTransformsChanged(NativeArray<EntityId> transformedIds)
        {
            for (int i = 0; i < transformedIds.Length; i++)
            {
                ulong id = EntityId.ToULong(transformedIds[i]);
                if (m_EntityToSlot.ContainsKey(id))
                    m_PendingMovedIds.Add(id);
            }
        }

        internal void NotifyTransformMovedForTests(ulong rendererEntityId)
        {
            if (m_EntityToSlot.ContainsKey(rendererEntityId))
                m_PendingMovedIds.Add(rendererEntityId);
        }

        // Advances scene state by one render step (zero GC in steady state).
        internal void BeginFrameUpdate()
        {
            EnsureTracking();
            EnsureInvalidationLists();
            m_StaticInvalidationBounds.Clear();
            m_DynamicInvalidationBounds.Clear();
            m_LocalInvalidationBounds.Clear();

            // Drains both type trackers (VirtualShadowMapUnityCasterCompatibility) and transform trackers.
            VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();

            uint compatRevision = VirtualShadowMapUnityCasterCompatibility.ValidationRevision;
            if (compatRevision != m_LastSyncedValidationRevision)
            {
                SyncFromCompatibilityCache();
                m_LastSyncedValidationRevision = compatRevision;
            }

            // Apply incremental transform changes detected since last render.
            for (int i = 0; i < m_PendingMovedIds.Count; i++)
            {
                if (m_EntityToSlot.TryGetValue(m_PendingMovedIds[i], out int slot) && slot < m_CasterCount)
                    m_Casters[slot].MovedThisFrame = true;
            }
            m_PendingMovedIds.Clear();

            // Update bounds, static/dynamic state machine, and emit exact per-object invalidations.
            for (int i = 0; i < m_CasterCount; i++)
            {
                ref TrackedCaster caster = ref m_Casters[i];
                Renderer renderer = caster.Renderer;
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff)
                    continue;

                if (caster.MovedThisFrame)
                {
                    caster.MovedThisFrame = false;
                    caster.FramesSinceMove = 0;
                    Bounds newBounds = renderer.bounds;

                    if (caster.IsStaticLayer)
                    {
                        // Transition Static -> Dynamic: erase old static footprint and mark dynamic dirty.
                        caster.IsStaticLayer = false;
                        m_EntryListsDirty = true;
                        EmitInvalidation(caster.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                        if (!newBounds.Equals(caster.PreviousBounds))
                            EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                    }
                    else
                    {
                        EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                        if (!newBounds.Equals(caster.PreviousBounds))
                            EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                    }

                    caster.PreviousBounds = newBounds;
                    caster.CurrentBounds = newBounds;
                    continue;
                }

                if (caster.IsDeformable)
                {
                    // SkinnedMeshRenderer: always Dynamic with exact per-object previous+current bounds invalidation.
                    Bounds newBounds = renderer.bounds;
                    EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                    if (!newBounds.Equals(caster.PreviousBounds))
                        EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                    caster.PreviousBounds = newBounds;
                    caster.CurrentBounds = newBounds;
                    continue;
                }

                if (!caster.IsStaticLayer)
                {
                    if (caster.IsRigidConservative)
                    {
                        caster.FramesSinceMove++;
                        Bounds newBounds = renderer.bounds;
                        if (caster.FramesSinceMove >= StationarySettleFrames)
                        {
                            // Transition Dynamic -> Static: bake into Static Slice 1 and erase from Dynamic Slice 0.
                            caster.IsStaticLayer = true;
                            m_EntryListsDirty = true;
                            EmitInvalidation(caster.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                            if (!newBounds.Equals(caster.PreviousBounds))
                                EmitInvalidation(newBounds, invalidateStatic: true, invalidateDynamic: true);
                            caster.PreviousBounds = newBounds;
                            caster.CurrentBounds = newBounds;
                        }
                        else
                        {
                            EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                            if (!newBounds.Equals(caster.PreviousBounds))
                                EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                            caster.PreviousBounds = newBounds;
                            caster.CurrentBounds = newBounds;
                        }
                    }
                    else
                    {
                        Bounds newBounds = renderer.bounds;
                        EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                        if (!newBounds.Equals(caster.PreviousBounds))
                            EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                        caster.PreviousBounds = newBounds;
                        caster.CurrentBounds = newBounds;
                    }
                }
            }

            if (m_EntryListsDirty)
            {
                RebuildLayerEntryArrays();
                m_EntryListsDirty = false;
            }

            if (m_StaticInvalidationBounds.Length > 0)
                m_StaticSceneRevision++;
        }

        // Evaluates whether Static Unity casters need to be rasterized for this camera this frame.
        // Returns true on cold warmup, camera motion, static scene invalidation, or forced dirty;
        // returns false in steady state (0 static draw calls).
        internal bool EvaluateStaticRasterNeeded(
            ulong cameraId,
            Vector3 cameraPosition,
            Quaternion cameraRotation,
            float cameraFov,
            bool forceDirty)
        {
            int idx = -1;
            for (int i = 0; i < m_CameraStateCount; i++)
            {
                if (m_CameraStates[i].CameraId == cameraId)
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0)
            {
                if (m_CameraStateCount >= m_CameraStates.Length)
                    Array.Resize(ref m_CameraStates, m_CameraStates.Length * 2);
                idx = m_CameraStateCount++;
                m_CameraStates[idx] = new CameraSteadyState
                {
                    CameraId = cameraId,
                    Position = cameraPosition,
                    Rotation = cameraRotation,
                    FieldOfView = cameraFov,
                    LastStaticSceneRevision = m_StaticSceneRevision,
                    WarmupFramesRemaining = ColdStaticWarmupFrames,
                    Initialized = true,
                };
                return true;
            }

            ref CameraSteadyState state = ref m_CameraStates[idx];
            bool cameraMoved = (state.Position - cameraPosition).sqrMagnitude > 1e-8f
                || !state.Rotation.Equals(cameraRotation)
                || Mathf.Abs(state.FieldOfView - cameraFov) > 1e-4f;
            bool staticSceneChanged = state.LastStaticSceneRevision != m_StaticSceneRevision;

            state.Position = cameraPosition;
            state.Rotation = cameraRotation;
            state.FieldOfView = cameraFov;
            state.LastStaticSceneRevision = m_StaticSceneRevision;

            if (cameraMoved)
            {
                state.WarmupFramesRemaining = Mathf.Max(state.WarmupFramesRemaining, ColdStaticWarmupFrames - 1);
                return true;
            }

            if (forceDirty || staticSceneChanged)
                return true;

            if (state.WarmupFramesRemaining > 0)
            {
                state.WarmupFramesRemaining--;
                return true;
            }

            return false;
        }

        internal void ResetCameraSteadyStates()
        {
            m_CameraStateCount = 0;
        }

        private void SyncFromCompatibilityCache()
        {
            for (int i = 0; i < m_CasterCount; i++)
                m_Casters[i].SeenInSync = false;

            int srcCount = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleLocalCasterCount;
            var srcEntries = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleLocalCasters;
            m_HasTerrainCasters = VirtualShadowMapUnityCasterCompatibility.HasActiveTerrainCasters;
            m_HasTrulyUnboundedCasters = m_HasTerrainCasters;

            if (m_AllEntries.Length < srcCount)
                Array.Resize(ref m_AllEntries, Mathf.NextPowerOfTwo(Mathf.Max(srcCount, 64)));
            m_AllEntryCount = srcCount;
            if (srcCount > 0)
                Array.Copy(srcEntries, m_AllEntries, srcCount);

            // Entries from CompatibilityCache are contiguous per Renderer.
            int cursor = 0;
            while (cursor < srcCount)
            {
                Renderer renderer = m_AllEntries[cursor].Renderer;
                int start = cursor;
                while (cursor < srcCount && ReferenceEquals(m_AllEntries[cursor].Renderer, renderer))
                    cursor++;
                int count = cursor - start;
                if (renderer == null)
                    continue;

                ulong entityId = EntityId.ToULong(renderer.GetEntityId());
                bool isDeformable = renderer is SkinnedMeshRenderer;
                bool isRigidConservative = !isDeformable && VirtualShadowMapUnityCasterCompatibility.HasConservativeBounds(renderer);
                if (!isRigidConservative && !isDeformable)
                    m_HasTrulyUnboundedCasters = true;

                Bounds bounds = renderer.bounds;
                if (m_EntityToSlot.TryGetValue(entityId, out int existingSlot))
                {
                    ref TrackedCaster existing = ref m_Casters[existingSlot];
                    existing.Renderer = renderer;
                    existing.SeenInSync = true;
                    existing.IsRigidConservative = isRigidConservative;
                    existing.IsDeformable = isDeformable;
                    existing.EntryStart = start;
                    existing.EntryCount = count;
                    if (!bounds.Equals(existing.CurrentBounds))
                    {
                        EmitInvalidation(existing.PreviousBounds, existing.IsStaticLayer, true);
                        EmitInvalidation(bounds, existing.IsStaticLayer, true);
                        existing.PreviousBounds = bounds;
                        existing.CurrentBounds = bounds;
                    }
                    else
                    {
                        // Material/renderer property may have changed; conservatively invalidate current footprint.
                        EmitInvalidation(bounds, existing.IsStaticLayer, true);
                    }
                }
                else
                {
                    if (m_CasterCount >= m_Casters.Length)
                        Array.Resize(ref m_Casters, Mathf.NextPowerOfTwo(m_CasterCount + 1));

                    int slot = m_CasterCount++;
                    bool startStatic = isRigidConservative;
                    m_Casters[slot] = new TrackedCaster
                    {
                        EntityId = entityId,
                        Renderer = renderer,
                        PreviousBounds = bounds,
                        CurrentBounds = bounds,
                        IsRigidConservative = isRigidConservative,
                        IsDeformable = isDeformable,
                        IsStaticLayer = startStatic,
                        MovedThisFrame = false,
                        SeenInSync = true,
                        FramesSinceMove = startStatic ? StationarySettleFrames : 0,
                        EntryStart = start,
                        EntryCount = count,
                    };
                    m_EntityToSlot[entityId] = slot;
                    EmitInvalidation(bounds, invalidateStatic: startStatic, invalidateDynamic: true);
                }
            }

            // Compact out removed or disabled casters and invalidate their last known footprints.
            int writeIdx = 0;
            for (int readIdx = 0; readIdx < m_CasterCount; readIdx++)
            {
                ref TrackedCaster c = ref m_Casters[readIdx];
                if (!c.SeenInSync)
                {
                    EmitInvalidation(c.PreviousBounds, invalidateStatic: c.IsStaticLayer, invalidateDynamic: true);
                    m_EntityToSlot.Remove(c.EntityId);
                    continue;
                }
                if (writeIdx != readIdx)
                {
                    m_Casters[writeIdx] = c;
                    m_EntityToSlot[c.EntityId] = writeIdx;
                }
                writeIdx++;
            }
            if (writeIdx < m_CasterCount)
                Array.Clear(m_Casters, writeIdx, m_CasterCount - writeIdx);
            m_CasterCount = writeIdx;
            m_EntryListsDirty = true;
        }

        private void RebuildLayerEntryArrays()
        {
            m_StaticEntryCount = 0;
            m_DynamicEntryCount = 0;

            for (int i = 0; i < m_CasterCount; i++)
            {
                ref readonly TrackedCaster c = ref m_Casters[i];
                if (c.EntryCount <= 0)
                    continue;

                if (c.IsStaticLayer)
                {
                    int needed = m_StaticEntryCount + c.EntryCount;
                    if (m_StaticEntries.Length < needed)
                        Array.Resize(ref m_StaticEntries, Mathf.NextPowerOfTwo(needed));
                    Array.Copy(m_AllEntries, c.EntryStart, m_StaticEntries, m_StaticEntryCount, c.EntryCount);
                    m_StaticEntryCount = needed;
                }
                else
                {
                    int needed = m_DynamicEntryCount + c.EntryCount;
                    if (m_DynamicEntries.Length < needed)
                        Array.Resize(ref m_DynamicEntries, Mathf.NextPowerOfTwo(needed));
                    Array.Copy(m_AllEntries, c.EntryStart, m_DynamicEntries, m_DynamicEntryCount, c.EntryCount);
                    m_DynamicEntryCount = needed;
                }
            }
        }

        private void EmitInvalidation(Bounds bounds, bool invalidateStatic, bool invalidateDynamic)
        {
            if (bounds.extents.sqrMagnitude <= 1e-10f)
                return;

            var item = new VividStaticShadowInvalidationBounds
            {
                BoundsMin = new float4(bounds.min, 0.0f),
                BoundsMax = new float4(bounds.max, 0.0f),
            };
            if (invalidateStatic)
                m_StaticInvalidationBounds.Add(item);
            if (invalidateDynamic)
                m_DynamicInvalidationBounds.Add(item);

            uint flags = (invalidateStatic ? LocalInvalidationStaticBit : 0u)
                | (invalidateDynamic ? LocalInvalidationDynamicBit : 0u);
            if (flags != 0u)
            {
                item.BoundsMin.w = math.asfloat(flags);
                m_LocalInvalidationBounds.Add(item);
            }
        }

        public void Dispose()
        {
            if (m_TrackingRegistered)
            {
                ObjectDispatcherService.UnregisterTransformTracker(m_MeshTransformTracker);
                ObjectDispatcherService.UnregisterTransformTracker(m_SkinnedTransformTracker);
                m_MeshTransformTracker = null;
                m_SkinnedTransformTracker = null;
                m_TrackingRegistered = false;
            }
            if (m_StaticInvalidationBounds.IsCreated) m_StaticInvalidationBounds.Dispose();
            if (m_DynamicInvalidationBounds.IsCreated) m_DynamicInvalidationBounds.Dispose();
            if (m_LocalInvalidationBounds.IsCreated) m_LocalInvalidationBounds.Dispose();
            m_EntityToSlot.Clear();
            m_PendingMovedIds.Clear();
            m_CasterCount = 0;
            m_AllEntryCount = 0;
            m_StaticEntryCount = 0;
            m_DynamicEntryCount = 0;
            m_CameraStateCount = 0;
            m_LastSyncedValidationRevision = uint.MaxValue;
        }
    }
}
