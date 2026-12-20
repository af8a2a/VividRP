using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Bindless;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.SubSystem.Decal
{
    /// <summary>
    /// Persistent GPU-resident Decal Scene managing:
    /// 1) Shared Decal Material pool (VividDecalMaterial assets + slot 0 safe fallback)
    /// 2) Static DecalProjector sparse handle table with dirty-only incremental GPU upload
    /// 3) Zero-GC runtime RingBuffer pool for gameplay decals (bullet holes, footsteps, scorch marks)
    ///    whose lifetime fade-out and expiration execute entirely on the GPU.
    /// </summary>
    public sealed class VividDecalScene : IDisposable
    {
        public const int DefaultStaticCapacity = 4096;
        public const int DefaultRuntimeRingCapacity = 4096;
        public const int DefaultMaterialCapacity = 512;
        public const int MaxSupportedTotalDecals = 65536;

        private struct StaticSlotRecord
        {
            public EntityId UnityEntityId;
            public DecalProjector Projector;
            public uint Generation;
            public uint StableSequence;
            public bool Occupied;
            public bool SeenInReconcile;
            public ulong LastTransformHash;
            public uint LastMaterialVersion;
            public ulong LastPropertyHash;
        }

        private struct MaterialSlotRecord
        {
            public VividDecalMaterial Asset;
            public uint LastContentVersion;
            public uint RefCount;
            public bool Occupied;
        }

        private readonly int m_StaticCapacity;
        private readonly int m_RuntimeRingCapacity;
        private readonly int m_TotalCapacity;

        private readonly StaticSlotRecord[] m_StaticSlots;
        private readonly Stack<int> m_FreeStaticSlots;
        private readonly List<int> m_ActiveStaticSlotIndices;
        private readonly Dictionary<DecalProjector, int> m_ProjectorToSlot;
        private readonly Dictionary<EntityId, int> m_EntityIdToSlot;
        private VividDecalEcsModule m_EcsModule;
        private int m_SyncedEcsWorldId;
        private uint m_LastConsumedDecalEpoch;
        private uint m_LastConsumedDecalRevision;

        private readonly List<MaterialSlotRecord> m_MaterialSlots;
        private readonly Dictionary<VividDecalMaterial, uint> m_AssetToMaterialSlot;
        private readonly Stack<uint> m_FreeMaterialSlots;

        private NativeArray<VividDecalInstanceGpuData> m_InstanceMirror;
        private NativeArray<VividDecalLifetimeGpuData> m_LifetimeMirror;
        private NativeArray<VividDecalMaterialGpuData> m_MaterialMirror;
        private NativeArray<VividDecalInstanceGpuData> m_SingleInstanceScratch;
        private NativeArray<VividDecalLifetimeGpuData> m_SingleLifetimeScratch;
        private NativeArray<VividDecalMaterialGpuData> m_SingleMaterialScratch;

        private readonly List<int> m_DirtyInstanceSlots = new(64);
        private readonly List<uint> m_DirtyMaterialSlots = new(32);
        private readonly bool[] m_InstanceDirtyFlags;
        private bool[] m_MaterialDirtyFlags;

        private GraphicsBuffer m_InstanceBuffer;
        private GraphicsBuffer m_LifetimeBuffer;
        private GraphicsBuffer m_MaterialBuffer;
        private VividDecalTextureArrayPool m_TextureArrayPool;

        private int m_HighestActiveStaticSlot = -1;
        private int m_RuntimeRingCursor;
        private int m_RuntimeRingActiveCount;
        private uint m_NextStableSequence = 1u;
        private uint m_LastBindlessRevision;
        private bool m_LastUseBindless;
        private bool m_ForceFullMaterialUpload = true;
        private bool m_ForceFullInstanceUpload = true;
        private bool m_IsDisposed;

        public VividDecalScene(
            int staticCapacity = DefaultStaticCapacity,
            int runtimeRingCapacity = DefaultRuntimeRingCapacity,
            int initialMaterialCapacity = DefaultMaterialCapacity)
        {
            m_StaticCapacity = Mathf.Clamp(staticCapacity, 64, MaxSupportedTotalDecals / 2);
            m_RuntimeRingCapacity = Mathf.Clamp(runtimeRingCapacity, 64, MaxSupportedTotalDecals - m_StaticCapacity);
            m_TotalCapacity = m_StaticCapacity + m_RuntimeRingCapacity;
            int matCap = Mathf.Max(16, initialMaterialCapacity);

            m_StaticSlots = new StaticSlotRecord[m_StaticCapacity];
            m_FreeStaticSlots = new Stack<int>(m_StaticCapacity);
            for (int i = m_StaticCapacity - 1; i >= 0; --i)
                m_FreeStaticSlots.Push(i);

            m_ActiveStaticSlotIndices = new List<int>(64);
            m_ProjectorToSlot = new Dictionary<DecalProjector, int>(64);
            m_EntityIdToSlot = new Dictionary<EntityId, int>(64);

            m_MaterialSlots = new List<MaterialSlotRecord>(matCap);
            m_AssetToMaterialSlot = new Dictionary<VividDecalMaterial, uint>(64);
            m_FreeMaterialSlots = new Stack<uint>(32);

            m_InstanceMirror = new NativeArray<VividDecalInstanceGpuData>(
                m_TotalCapacity,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_LifetimeMirror = new NativeArray<VividDecalLifetimeGpuData>(
                m_TotalCapacity,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_MaterialMirror = new NativeArray<VividDecalMaterialGpuData>(
                matCap,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);

            m_SingleInstanceScratch = new NativeArray<VividDecalInstanceGpuData>(1, Allocator.Persistent);
            m_SingleLifetimeScratch = new NativeArray<VividDecalLifetimeGpuData>(1, Allocator.Persistent);
            m_SingleMaterialScratch = new NativeArray<VividDecalMaterialGpuData>(1, Allocator.Persistent);

            m_InstanceDirtyFlags = new bool[m_TotalCapacity];
            m_MaterialDirtyFlags = new bool[matCap];

            // Slot 0 is always reserved as the safe default fallback material.
            m_MaterialSlots.Add(new MaterialSlotRecord
            {
                Asset = null,
                LastContentVersion = 0u,
                RefCount = 1u,
                Occupied = true,
            });
            m_MaterialMirror[0] = VividDecalMaterialGpuData.CreateDefault();
        }

        public int StaticCapacity => m_StaticCapacity;

        public int RuntimeRingCapacity => m_RuntimeRingCapacity;

        public int TotalCapacity => m_TotalCapacity;

        public int ActiveStaticCount => m_ActiveStaticSlotIndices.Count;

        public int RuntimeRingActiveCount => m_RuntimeRingActiveCount;

        public int MaterialCount => m_MaterialSlots.Count;

        /// <summary>
        /// Tight upper bound on active slots that GPU culling needs to scan.
        /// Static projectors occupy [0 .. HighestActiveStaticSlot], runtime ring decals occupy
        /// [StaticCapacity .. StaticCapacity + RuntimeRingActiveCount).
        /// </summary>
        public int ActiveScanSlotCount
        {
            get
            {
                if (m_RuntimeRingActiveCount > 0)
                    return m_StaticCapacity + m_RuntimeRingActiveCount;

                return m_HighestActiveStaticSlot + 1;
            }
        }

        public GraphicsBuffer InstanceBuffer => m_InstanceBuffer;

        public GraphicsBuffer LifetimeBuffer => m_LifetimeBuffer;

        public GraphicsBuffer MaterialBuffer => m_MaterialBuffer;

        public RenderTexture ColorTextureArray
        {
            get
            {
                m_TextureArrayPool ??= new VividDecalTextureArrayPool();
                return m_TextureArrayPool.ColorTextureArray;
            }
        }

        public RenderTexture LinearTextureArray
        {
            get
            {
                m_TextureArrayPool ??= new VividDecalTextureArrayPool();
                return m_TextureArrayPool.LinearTextureArray;
            }
        }

        public bool IsUsingBindless => m_LastUseBindless;

        internal bool IsBoundToSceneEcs => m_EcsModule != null;

        internal void BindSceneEcs(VividDecalEcsModule module)
        {
            if (m_IsDisposed || ReferenceEquals(m_EcsModule, module))
                return;

            m_EcsModule = module;
            m_SyncedEcsWorldId = 0;
            m_LastConsumedDecalEpoch = 0u;
            m_LastConsumedDecalRevision = 0u;
        }

        public VividDecalHandle RegisterProjector(DecalProjector projector)
        {
            if (m_IsDisposed || projector == null)
                return VividDecalHandle.Invalid;

            if (m_ProjectorToSlot.TryGetValue(projector, out int existingSlot))
                return new VividDecalHandle(existingSlot, m_StaticSlots[existingSlot].Generation);

            if (m_FreeStaticSlots.Count == 0)
            {
                Debug.LogWarning($"[VividRP] VividDecalScene static capacity ({m_StaticCapacity}) reached; decal projector '{projector.name}' was skipped.");
                return VividDecalHandle.Invalid;
            }

            int slot = m_FreeStaticSlots.Pop();
            uint generation = m_StaticSlots[slot].Generation + 1u;
            if (generation == 0u)
                generation = 1u;

            uint seq = AllocateStableSequence();
            m_StaticSlots[slot] = new StaticSlotRecord
            {
                Projector = projector,
                Generation = generation,
                StableSequence = seq,
                Occupied = true,
                LastTransformHash = 0ul,
                LastMaterialVersion = 0u,
                LastPropertyHash = 0ul,
            };

            m_ProjectorToSlot[projector] = slot;
            m_ActiveStaticSlotIndices.Add(slot);
            if (slot > m_HighestActiveStaticSlot)
                m_HighestActiveStaticSlot = slot;

            m_LifetimeMirror[slot] = VividDecalLifetimeGpuData.Infinite;
            MarkInstanceDirty(slot);
            return new VividDecalHandle(slot, generation);
        }

        public void UnregisterProjector(DecalProjector projector)
        {
            if (m_IsDisposed || projector == null)
                return;

            if (!m_ProjectorToSlot.TryGetValue(projector, out int slot))
                return;

            m_ProjectorToSlot.Remove(projector);
            RemoveActiveStaticSlotIndex(slot);

            ref StaticSlotRecord record = ref m_StaticSlots[slot];
            record.Projector = null;
            record.Occupied = false;
            m_FreeStaticSlots.Push(slot);

            // Clear active bit on GPU mirror so CullDecalsGPU skips this slot.
            m_InstanceMirror[slot] = default;
            m_LifetimeMirror[slot] = default;
            MarkInstanceDirty(slot);

            if (slot == m_HighestActiveStaticSlot)
                RecomputeHighestActiveStaticSlot();
        }

        /// <summary>
        /// Zero-GC runtime decal spawn into the GPU ring buffer.
        /// </summary>
        public VividDecalHandle SpawnRuntimeDecal(in VividRuntimeDecalDesc desc, float currentTime)
        {
            if (m_IsDisposed)
                return VividDecalHandle.Invalid;

            int ringIndex = m_RuntimeRingCursor;
            m_RuntimeRingCursor = (m_RuntimeRingCursor + 1) % m_RuntimeRingCapacity;
            if (m_RuntimeRingActiveCount < m_RuntimeRingCapacity)
                m_RuntimeRingActiveCount++;

            int slot = m_StaticCapacity + ringIndex;
            uint matSlot = desc.Material != null
                ? GetOrAllocateMaterialSlot(desc.Material)
                : 0u;

            uint seq = AllocateStableSequence();
            m_InstanceMirror[slot] = VividDecalInstanceGpuData.Build(
                desc.WorldPosition,
                desc.WorldRotation,
                desc.BoxSize,
                matSlot,
                desc.DrawOrder,
                seq,
                desc.TintColor,
                desc.Opacity,
                desc.DecalLayerMask,
                desc.OverrideLayerMask,
                isRuntimeRing: true);

            float expireTime = desc.LifetimeSeconds > 0.0f ? currentTime + desc.LifetimeSeconds : 0.0f;
            float invFade = desc.FadeOutSeconds > 1e-4f ? 1.0f / desc.FadeOutSeconds : 0.0f;
            m_LifetimeMirror[slot] = new VividDecalLifetimeGpuData
            {
                expireTime = expireTime,
                invFadeOutDuration = invFade,
            };

            MarkInstanceDirty(slot);
            return new VividDecalHandle(slot, seq);
        }

        public void ClearRuntimeDecals()
        {
            if (m_IsDisposed || m_RuntimeRingActiveCount == 0)
                return;

            for (int i = 0; i < m_RuntimeRingActiveCount; ++i)
            {
                int slot = m_StaticCapacity + i;
                m_InstanceMirror[slot] = default;
                m_LifetimeMirror[slot] = default;
                MarkInstanceDirty(slot);
            }

            m_RuntimeRingCursor = 0;
            m_RuntimeRingActiveCount = 0;
        }

        /// <summary>
        /// Synchronizes dirty projectors, materials, and texture indices to persistent GPU buffers.
        /// Defaults to the zero-DLL Texture2DArray pool (VirtualTexture mode); only uses Bindless
        /// ResourceDescriptorHeap indices when useBindless is true and bindlessContainer is available.
        /// Zero managed heap allocation on steady-state frames.
        /// </summary>
        public void SyncToGpu(BindlessTextureContainer bindlessContainer, bool useBindless = false)
        {
            if (m_IsDisposed)
                return;

            bool effectiveBindless = useBindless && bindlessContainer != null && bindlessContainer.IsAvailable;
            uint bindlessRev = effectiveBindless ? bindlessContainer.TextureBindingRevision : 0u;
            bool backendChanged = effectiveBindless != m_LastUseBindless || bindlessRev != m_LastBindlessRevision;
            if (backendChanged)
            {
                m_LastUseBindless = effectiveBindless;
                m_LastBindlessRevision = bindlessRev;
                m_ForceFullMaterialUpload = true;
            }

            if (!effectiveBindless)
                m_TextureArrayPool ??= new VividDecalTextureArrayPool();

            // 1. Sync static DecalProjectors via SceneECS journal (0 managed polling in steady state)
            //    or legacy direct scan when VividDecalScene is used standalone without SceneECS.
            if (m_EcsModule != null)
            {
                SyncStaticProjectorsFromSceneEcs();
            }
            else
            {
                for (int i = m_ActiveStaticSlotIndices.Count - 1; i >= 0; --i)
                {
                    int slot = m_ActiveStaticSlotIndices[i];
                    ref StaticSlotRecord rec = ref m_StaticSlots[slot];
                    DecalProjector projector = rec.Projector;
                    if (projector == null)
                    {
                        UnregisterProjectorBySlotIndex(slot, i);
                        continue;
                    }

                    if (!projector.isActiveAndEnabled || !projector.TryCreateBoundProxyWorldData(out BoundProxyWorldData wd))
                    {
                        if ((m_InstanceMirror[slot].flagsAndLayerMask & VividDecalInstanceGpuData.InstanceFlagActive) != 0u)
                        {
                            m_InstanceMirror[slot] = default;
                            MarkInstanceDirty(slot);
                        }
                        continue;
                    }

                    uint materialSlot;
                    uint materialVersion;
                    VividDecalMaterial asset = projector.Material;
                    if (asset != null)
                    {
                        materialSlot = GetOrAllocateMaterialSlot(asset);
                        materialVersion = asset.ContentVersion;
                    }
                    else
                    {
                        materialSlot = 0u;
                        materialVersion = 0u;
                    }

                    ulong transformHash = ComputeTransformHash(in wd);
                    ulong propertyHash = ComputeProjectorPropertyHash(projector, materialSlot);

                    if (transformHash != rec.LastTransformHash
                        || propertyHash != rec.LastPropertyHash
                        || materialVersion != rec.LastMaterialVersion
                        || m_ForceFullInstanceUpload)
                    {
                        rec.LastTransformHash = transformHash;
                        rec.LastPropertyHash = propertyHash;
                        rec.LastMaterialVersion = materialVersion;

                        m_InstanceMirror[slot] = VividDecalInstanceGpuData.Build(
                            wd.worldCenter,
                            wd.worldRotation,
                            wd.boxSize,
                            materialSlot,
                            projector.DrawOrder,
                            rec.StableSequence,
                            projector.TintColor,
                            projector.Opacity,
                            projector.DecalLayerMask,
                            projector.OverrideLayerMask,
                            isRuntimeRing: false);
                        m_LifetimeMirror[slot] = VividDecalLifetimeGpuData.Infinite;
                        MarkInstanceDirty(slot);
                    }
                }
            }

            // 2. Refresh dirty VividDecalMaterial assets (or all on texture backend change).
            for (int m = 1; m < m_MaterialSlots.Count; ++m)
            {
                MaterialSlotRecord matRec = m_MaterialSlots[m];
                if (!matRec.Occupied || matRec.Asset == null)
                    continue;

                if (matRec.Asset.ContentVersion != matRec.LastContentVersion
                    || backendChanged
                    || m_ForceFullMaterialUpload)
                {
                    matRec.LastContentVersion = matRec.Asset.ContentVersion;
                    m_MaterialSlots[m] = matRec;

                    m_MaterialMirror[m] = matRec.Asset.BuildGpuData(
                        ResolveTextureIndex(matRec.Asset.BaseColorMap, isColor: true, isNormal: false, bindlessContainer, effectiveBindless),
                        ResolveTextureIndex(matRec.Asset.NormalMap, isColor: false, isNormal: true, bindlessContainer, effectiveBindless),
                        ResolveTextureIndex(matRec.Asset.ORMMap, isColor: false, isNormal: false, bindlessContainer, effectiveBindless),
                        ResolveTextureIndex(matRec.Asset.EmissiveMap, isColor: true, isNormal: false, bindlessContainer, effectiveBindless));
                    MarkMaterialDirty((uint)m);
                }
            }

            if (!effectiveBindless)
                m_TextureArrayPool?.SyncAndFlushUploads();

            EnsureGpuBuffersAllocated();
            FlushDirtyUploads();
        }

        internal bool TryGetMirrorInstance(int slot, out VividDecalInstanceGpuData instanceData)
        {
            if ((uint)slot < (uint)m_TotalCapacity && m_InstanceMirror.IsCreated)
            {
                instanceData = m_InstanceMirror[slot];
                return true;
            }

            instanceData = default;
            return false;
        }

        internal bool TryGetMirrorMaterial(uint materialSlot, out VividDecalMaterialGpuData materialData)
        {
            if (materialSlot < (uint)m_MaterialSlots.Count && m_MaterialMirror.IsCreated)
            {
                materialData = m_MaterialMirror[(int)materialSlot];
                return true;
            }

            materialData = default;
            return false;
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            m_InstanceBuffer?.Dispose();
            m_InstanceBuffer = null;
            m_LifetimeBuffer?.Dispose();
            m_LifetimeBuffer = null;
            m_MaterialBuffer?.Dispose();
            m_MaterialBuffer = null;
            m_TextureArrayPool?.Dispose();
            m_TextureArrayPool = null;

            if (m_InstanceMirror.IsCreated) m_InstanceMirror.Dispose();
            if (m_LifetimeMirror.IsCreated) m_LifetimeMirror.Dispose();
            if (m_MaterialMirror.IsCreated) m_MaterialMirror.Dispose();
            if (m_SingleInstanceScratch.IsCreated) m_SingleInstanceScratch.Dispose();
            if (m_SingleLifetimeScratch.IsCreated) m_SingleLifetimeScratch.Dispose();
            if (m_SingleMaterialScratch.IsCreated) m_SingleMaterialScratch.Dispose();

            m_ActiveStaticSlotIndices.Clear();
            m_ProjectorToSlot.Clear();
            m_EntityIdToSlot.Clear();
            m_EcsModule = null;
            m_MaterialSlots.Clear();
            m_AssetToMaterialSlot.Clear();
            m_FreeMaterialSlots.Clear();
            m_DirtyInstanceSlots.Clear();
            m_DirtyMaterialSlots.Clear();
        }

        private void EnsureGpuBuffersAllocated()
        {
            if (m_InstanceBuffer == null || m_InstanceBuffer.count < m_TotalCapacity)
            {
                m_InstanceBuffer?.Dispose();
                m_InstanceBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    m_TotalCapacity,
                    VividDecalInstanceGpuData.Stride);
                m_ForceFullInstanceUpload = true;
            }

            if (m_LifetimeBuffer == null || m_LifetimeBuffer.count < m_TotalCapacity)
            {
                m_LifetimeBuffer?.Dispose();
                m_LifetimeBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    m_TotalCapacity,
                    VividDecalLifetimeGpuData.Stride);
                m_ForceFullInstanceUpload = true;
            }

            int requiredMatCapacity = Mathf.Max(16, m_MaterialMirror.Length);
            if (m_MaterialBuffer == null || m_MaterialBuffer.count < requiredMatCapacity)
            {
                m_MaterialBuffer?.Dispose();
                m_MaterialBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    requiredMatCapacity,
                    VividDecalMaterialGpuData.Stride);
                m_ForceFullMaterialUpload = true;
            }
        }

        private void FlushDirtyUploads()
        {
            if (m_ForceFullInstanceUpload)
            {
                m_InstanceBuffer.SetData(m_InstanceMirror, 0, 0, m_TotalCapacity);
                m_LifetimeBuffer.SetData(m_LifetimeMirror, 0, 0, m_TotalCapacity);
                for (int i = 0; i < m_DirtyInstanceSlots.Count; ++i)
                    m_InstanceDirtyFlags[m_DirtyInstanceSlots[i]] = false;
                m_DirtyInstanceSlots.Clear();
                m_ForceFullInstanceUpload = false;
            }
            else if (m_DirtyInstanceSlots.Count > 0)
            {
                if (m_DirtyInstanceSlots.Count > m_TotalCapacity / 4)
                {
                    int uploadCount = Mathf.Max(1, ActiveScanSlotCount);
                    m_InstanceBuffer.SetData(m_InstanceMirror, 0, 0, uploadCount);
                    m_LifetimeBuffer.SetData(m_LifetimeMirror, 0, 0, uploadCount);
                    for (int i = 0; i < m_DirtyInstanceSlots.Count; ++i)
                        m_InstanceDirtyFlags[m_DirtyInstanceSlots[i]] = false;
                    m_DirtyInstanceSlots.Clear();
                }
                else
                {
                    for (int i = 0; i < m_DirtyInstanceSlots.Count; ++i)
                    {
                        int slot = m_DirtyInstanceSlots[i];
                        m_InstanceDirtyFlags[slot] = false;
                        m_SingleInstanceScratch[0] = m_InstanceMirror[slot];
                        m_SingleLifetimeScratch[0] = m_LifetimeMirror[slot];
                        m_InstanceBuffer.SetData(m_SingleInstanceScratch, 0, slot, 1);
                        m_LifetimeBuffer.SetData(m_SingleLifetimeScratch, 0, slot, 1);
                    }
                    m_DirtyInstanceSlots.Clear();
                }
            }

            if (m_ForceFullMaterialUpload)
            {
                int matCount = Mathf.Max(1, m_MaterialSlots.Count);
                m_MaterialBuffer.SetData(m_MaterialMirror, 0, 0, matCount);
                for (int i = 0; i < m_DirtyMaterialSlots.Count; ++i)
                    m_MaterialDirtyFlags[m_DirtyMaterialSlots[i]] = false;
                m_DirtyMaterialSlots.Clear();
                m_ForceFullMaterialUpload = false;
            }
            else if (m_DirtyMaterialSlots.Count > 0)
            {
                for (int i = 0; i < m_DirtyMaterialSlots.Count; ++i)
                {
                    uint slot = m_DirtyMaterialSlots[i];
                    m_MaterialDirtyFlags[slot] = false;
                    m_SingleMaterialScratch[0] = m_MaterialMirror[(int)slot];
                    m_MaterialBuffer.SetData(m_SingleMaterialScratch, 0, (int)slot, 1);
                }
                m_DirtyMaterialSlots.Clear();
            }
        }

        private uint GetOrAllocateMaterialSlot(VividDecalMaterial asset)
        {
            if (asset == null)
                return 0u;

            if (m_AssetToMaterialSlot.TryGetValue(asset, out uint existing))
                return existing;

            uint slot = AllocateMaterialSlotIndex();
            m_MaterialSlots[(int)slot] = new MaterialSlotRecord
            {
                Asset = asset,
                LastContentVersion = 0u, // Force initial upload on SyncToGpu
                RefCount = 1u,
                Occupied = true,
            };
            m_AssetToMaterialSlot[asset] = slot;
            return slot;
        }

        private uint AllocateMaterialSlotIndex()
        {
            if (m_FreeMaterialSlots.Count > 0)
                return m_FreeMaterialSlots.Pop();

            uint newSlot = (uint)m_MaterialSlots.Count;
            EnsureMaterialCapacity((int)newSlot + 1);
            m_MaterialSlots.Add(default);
            return newSlot;
        }

        private void ReleaseMaterialSlot(uint slot)
        {
            if (slot == 0u || slot >= (uint)m_MaterialSlots.Count)
                return;

            MaterialSlotRecord rec = m_MaterialSlots[(int)slot];
            if (!rec.Occupied)
                return;

            if (rec.Asset != null)
                m_AssetToMaterialSlot.Remove(rec.Asset);

            rec.Asset = null;
            rec.Occupied = false;
            rec.RefCount = 0u;
            m_MaterialSlots[(int)slot] = rec;
            m_FreeMaterialSlots.Push(slot);
        }

        private void EnsureMaterialCapacity(int required)
        {
            if (required <= m_MaterialMirror.Length)
                return;

            int newCap = math.max(16, math.ceilpow2(required));
            var grownMirror = new NativeArray<VividDecalMaterialGpuData>(
                newCap,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            NativeArray<VividDecalMaterialGpuData>.Copy(m_MaterialMirror, grownMirror, m_MaterialMirror.Length);
            m_MaterialMirror.Dispose();
            m_MaterialMirror = grownMirror;

            var grownFlags = new bool[newCap];
            Array.Copy(m_MaterialDirtyFlags, grownFlags, m_MaterialDirtyFlags.Length);
            m_MaterialDirtyFlags = grownFlags;
            m_ForceFullMaterialUpload = true;
        }

        private void MarkInstanceDirty(int slot)
        {
            if ((uint)slot >= (uint)m_TotalCapacity || m_InstanceDirtyFlags[slot])
                return;

            m_InstanceDirtyFlags[slot] = true;
            m_DirtyInstanceSlots.Add(slot);
        }

        private void MarkMaterialDirty(uint slot)
        {
            if (slot >= (uint)m_MaterialDirtyFlags.Length || m_MaterialDirtyFlags[slot])
                return;

            m_MaterialDirtyFlags[slot] = true;
            m_DirtyMaterialSlots.Add(slot);
        }

        private void SyncStaticProjectorsFromSceneEcs()
        {
            m_EcsModule.EnsureSyncedForFrame();
            SceneWorld world = m_EcsModule.BoundWorld;
            if (world == null)
                return;

            SceneFrameChangeJournal journal = world.ChangeJournal;
            bool worldChanged = world.WorldId != m_SyncedEcsWorldId;
            SceneDomainSyncDecision decision = worldChanged
                ? SceneDomainSyncDecision.FullReconcile
                : journal.EvaluateDomainSync(
                    SceneDomainMask.Decal,
                    m_LastConsumedDecalEpoch,
                    m_LastConsumedDecalRevision);

            if (decision == SceneDomainSyncDecision.UpToDate)
                return;

            if (decision == SceneDomainSyncDecision.FullReconcile)
            {
                for (int i = 0; i < m_ActiveStaticSlotIndices.Count; ++i)
                    m_StaticSlots[m_ActiveStaticSlotIndices[i]].SeenInReconcile = false;

                SceneArchetype arch = m_EcsModule.ActiveArchetype;
                if (arch.IsValid && arch.WorldId == world.WorldId)
                {
                    SceneArchetypeStorage storage = world.GetStorage(arch);
                    int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
                    int wtTypeIndex = SceneComponentType.Of<SceneWorldTransform>().TypeIndex;
                    int decalTypeIndex = SceneComponentType.Of<SceneDecalData>().TypeIndex;

                    for (int c = 0; c < storage.Chunks.Count; ++c)
                    {
                        SceneChunkStorage chunk = storage.Chunks[c];
                        for (int row = 0; row < chunk.Count; ++row)
                        {
                            SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                            SceneWorldTransform wt = chunk.Get<SceneWorldTransform>(row, wtTypeIndex);
                            SceneDecalData data = chunk.Get<SceneDecalData>(row, decalTypeIndex);
                            UpsertStaticSlotFromEcs(meta.UnityEntityId, in wt, in data, markSeen: true);
                        }
                    }
                }

                for (int i = m_ActiveStaticSlotIndices.Count - 1; i >= 0; --i)
                {
                    int slot = m_ActiveStaticSlotIndices[i];
                    if (!m_StaticSlots[slot].SeenInReconcile)
                        RemoveStaticSlotByEntityId(m_StaticSlots[slot].UnityEntityId, slot, i);
                }
            }
            else
            {
                NativeArray<SceneEntityChange> changes = journal.Changes;
                if (changes.IsCreated)
                {
                    for (int i = 0; i < changes.Length; ++i)
                    {
                        SceneEntityChange change = changes[i];
                        if ((change.DomainMask & SceneDomainMask.Decal) == 0)
                            continue;

                        EntityId entityId = change.UnityEntityId;
                        if (entityId.Equals(EntityId.None))
                            continue;

                        SceneEntity liveEntity = SceneEntity.Invalid;
                        bool alive = world.TryGetEntityByUnityId(entityId, out liveEntity) && world.Exists(liveEntity);
                        if ((change.Flags & SceneEntityChangeFlags.Destroyed) != 0 || !alive)
                        {
                            if (m_EntityIdToSlot.TryGetValue(entityId, out int removedSlot))
                                RemoveStaticSlotByEntityId(entityId, removedSlot, activeListIndex: -1);
                            continue;
                        }

                        if (world.TryGetComponent(liveEntity, out SceneWorldTransform wt)
                            && world.TryGetComponent(liveEntity, out SceneDecalData data))
                        {
                            UpsertStaticSlotFromEcs(entityId, in wt, in data, markSeen: false);
                        }
                    }
                }
            }

            m_SyncedEcsWorldId = world.WorldId;
            m_LastConsumedDecalEpoch = journal.GetDomainEpoch(SceneDomainMask.Decal);
            m_LastConsumedDecalRevision = journal.GetDomainRevision(SceneDomainMask.Decal);
        }

        private void UpsertStaticSlotFromEcs(
            EntityId entityId,
            in SceneWorldTransform wt,
            in SceneDecalData data,
            bool markSeen)
        {
            if (entityId.Equals(EntityId.None))
                return;

            if (!m_EntityIdToSlot.TryGetValue(entityId, out int slot))
            {
                if (m_FreeStaticSlots.Count == 0)
                    return;

                slot = m_FreeStaticSlots.Pop();
                uint generation = m_StaticSlots[slot].Generation + 1u;
                if (generation == 0u)
                    generation = 1u;

                m_EcsModule.TryGetManagedProjector(entityId, out DecalProjector projector);
                uint seq = AllocateStableSequence();
                m_StaticSlots[slot] = new StaticSlotRecord
                {
                    UnityEntityId = entityId,
                    Projector = projector,
                    Generation = generation,
                    StableSequence = seq,
                    Occupied = true,
                    SeenInReconcile = markSeen,
                };
                m_EntityIdToSlot[entityId] = slot;
                if (projector != null)
                    m_ProjectorToSlot[projector] = slot;
                m_ActiveStaticSlotIndices.Add(slot);
                if (slot > m_HighestActiveStaticSlot)
                    m_HighestActiveStaticSlot = slot;
            }
            else if (markSeen)
            {
                m_StaticSlots[slot].SeenInReconcile = true;
            }

            ref StaticSlotRecord rec = ref m_StaticSlots[slot];
            uint materialSlot = 0u;
            if (!data.MaterialAssetId.Equals(EntityId.None)
                && m_EcsModule.TryGetMaterialAsset(data.MaterialAssetId, out VividDecalMaterial asset)
                && asset != null)
            {
                materialSlot = GetOrAllocateMaterialSlot(asset);
            }

            SceneDecalData.ExtractWorldPositionAndRotation(
                in wt.LocalToWorld,
                out float3 worldCenter,
                out quaternion worldRotation);

            m_InstanceMirror[slot] = VividDecalInstanceGpuData.Build(
                worldCenter,
                worldRotation,
                data.BoxSize,
                materialSlot,
                data.DrawOrder,
                rec.StableSequence,
                new Color(data.TintColor.x, data.TintColor.y, data.TintColor.z, data.TintColor.w),
                data.Opacity,
                data.DecalLayerMask,
                data.OverrideLayerMask != 0,
                isRuntimeRing: false);
            m_LifetimeMirror[slot] = VividDecalLifetimeGpuData.Infinite;
            MarkInstanceDirty(slot);
        }

        private void RemoveStaticSlotByEntityId(EntityId entityId, int slot, int activeListIndex)
        {
            if (!entityId.Equals(EntityId.None))
                m_EntityIdToSlot.Remove(entityId);

            ref StaticSlotRecord rec = ref m_StaticSlots[slot];
            if (rec.Projector != null)
                m_ProjectorToSlot.Remove(rec.Projector);

            if (activeListIndex >= 0 && activeListIndex < m_ActiveStaticSlotIndices.Count)
                m_ActiveStaticSlotIndices.RemoveAt(activeListIndex);
            else
                RemoveActiveStaticSlotIndex(slot);

            rec.UnityEntityId = EntityId.None;
            rec.Projector = null;
            rec.Occupied = false;
            rec.SeenInReconcile = false;
            m_FreeStaticSlots.Push(slot);
            m_InstanceMirror[slot] = default;
            m_LifetimeMirror[slot] = default;
            MarkInstanceDirty(slot);
            if (slot == m_HighestActiveStaticSlot)
                RecomputeHighestActiveStaticSlot();
        }

        private void UnregisterProjectorBySlotIndex(int slot, int activeListIndex)
        {
            m_ActiveStaticSlotIndices.RemoveAt(activeListIndex);
            ref StaticSlotRecord rec = ref m_StaticSlots[slot];
            rec.Projector = null;
            rec.Occupied = false;
            m_FreeStaticSlots.Push(slot);
            m_InstanceMirror[slot] = default;
            m_LifetimeMirror[slot] = default;
            MarkInstanceDirty(slot);
            if (slot == m_HighestActiveStaticSlot)
                RecomputeHighestActiveStaticSlot();
        }

        private void RemoveActiveStaticSlotIndex(int slot)
        {
            int lastIdx = m_ActiveStaticSlotIndices.Count - 1;
            for (int i = 0; i <= lastIdx; ++i)
            {
                if (m_ActiveStaticSlotIndices[i] == slot)
                {
                    m_ActiveStaticSlotIndices[i] = m_ActiveStaticSlotIndices[lastIdx];
                    m_ActiveStaticSlotIndices.RemoveAt(lastIdx);
                    return;
                }
            }
        }

        private void RecomputeHighestActiveStaticSlot()
        {
            int highest = -1;
            for (int i = 0; i < m_ActiveStaticSlotIndices.Count; ++i)
            {
                int slot = m_ActiveStaticSlotIndices[i];
                if (slot > highest)
                    highest = slot;
            }
            m_HighestActiveStaticSlot = highest;
        }

        private uint AllocateStableSequence()
        {
            uint seq = m_NextStableSequence++;
            if (m_NextStableSequence == 0u)
                m_NextStableSequence = 1u;
            return seq;
        }

        private uint ResolveTextureIndex(
            Texture2D texture,
            bool isColor,
            bool isNormal,
            BindlessTextureContainer container,
            bool useBindless)
        {
            if (texture == null)
                return VividDecalMaterialGpuData.InvalidTextureIndex;

            if (useBindless)
            {
                return container != null && container.TryGetOrCreateIndex(texture, out uint index)
                    ? index
                    : VividDecalMaterialGpuData.InvalidTextureIndex;
            }

            if (m_TextureArrayPool == null)
                return VividDecalMaterialGpuData.InvalidTextureIndex;

            return isColor
                ? m_TextureArrayPool.GetOrRegisterColorTexture(texture)
                : m_TextureArrayPool.GetOrRegisterLinearTexture(texture, isNormal);
        }

        private static ulong ComputeTransformHash(in BoundProxyWorldData wd)
        {
            ulong h = 14695981039346656037ul;
            h = HashFloat(h, wd.worldCenter.x);
            h = HashFloat(h, wd.worldCenter.y);
            h = HashFloat(h, wd.worldCenter.z);
            h = HashFloat(h, wd.worldRotation.x);
            h = HashFloat(h, wd.worldRotation.y);
            h = HashFloat(h, wd.worldRotation.z);
            h = HashFloat(h, wd.worldRotation.w);
            h = HashFloat(h, wd.boxSize.x);
            h = HashFloat(h, wd.boxSize.y);
            h = HashFloat(h, wd.boxSize.z);
            return h;
        }

        private static ulong ComputeProjectorPropertyHash(DecalProjector p, uint materialSlot)
        {
            ulong h = 14695981039346656037ul;
            h = HashUInt(h, materialSlot);
            h = HashUInt(h, (uint)p.DrawOrder);
            h = HashFloat(h, p.Opacity);
            h = HashUInt(h, p.DecalLayerMask | (p.OverrideLayerMask ? 0x100u : 0u));
            h = HashFloat(h, p.TintColor.r);
            h = HashFloat(h, p.TintColor.g);
            h = HashFloat(h, p.TintColor.b);
            return h;
        }

        private static ulong HashFloat(ulong h, float value)
        {
            return (h ^ math.asuint(value)) * 1099511628211ul;
        }

        private static ulong HashUInt(ulong h, uint value)
        {
            return (h ^ value) * 1099511628211ul;
        }
    }
}
