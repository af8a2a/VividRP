using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.GPUDriven
{
    /// <summary>
    /// World-to-object inverse transform matrix (64 bytes, 1 cache line) computed directly
    /// inside Burst by VividMeshletEcsModule's transform fast path, eliminating main-thread
    /// Matrix4x4.Inverse overhead for moving MeshletRenderers.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneMeshletInverseTransform : ISceneComponentData
    {
        public float4x4 WorldToObject;
    }

    /// <summary>
    /// Unmanaged per-primitive render metadata stored in SceneWorld alongside shared
    /// SceneObjectMeta / SceneWorldTransform / ScenePreviousWorldTransform / SceneWorldBounds.
    /// Consumed by VividPrimitiveSceneAdapter without touching managed MeshletRenderer properties.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SceneMeshletRenderHeader : ISceneComponentData
    {
        public EntityId SourceRendererEntityId;
        public EntityId SourceMeshEntityId;
        public uint ShaderUserValue;
        public float WorldPositionOffsetDisableDistance;
        public VividMeshletRendererFlags Flags;
        public int SubMeshCount;
        public int MaterialCount;
        public uint AssetDependencyRevision;
        public byte ShadowCastingMode;
        public byte MotionVectorGenerationMode;
        public byte IsTerrain;
        private byte m_Pad0;
        public uint Reserved0;
    }

    /// <summary>
    /// Lightweight versioned binding from a SceneWorld MeshletPrimitive entity to its
    /// VividPrimitiveScene persistent GPU slot (16 bytes).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScenePrimitiveSlotBinding : ISceneComponentData
    {
        public int SlotIndex;
        public uint Generation;
        public uint SceneToken;
        public uint Flags;

        public VividPrimitiveHandle ToHandle() =>
            SlotIndex >= 0 && Generation != 0u && SceneToken != 0u
                ? new VividPrimitiveHandle(SlotIndex, Generation, SceneToken)
                : VividPrimitiveHandle.Invalid;

        public static ScenePrimitiveSlotBinding FromHandle(VividPrimitiveHandle handle) =>
            handle.IsValid
                ? new ScenePrimitiveSlotBinding
                {
                    SlotIndex = handle.Index,
                    Generation = handle.Generation,
                    SceneToken = handle.SceneToken,
                    Flags = 1u,
                }
                : new ScenePrimitiveSlotBinding
                {
                    SlotIndex = -1,
                    Generation = 0u,
                    SceneToken = 0u,
                    Flags = 0u,
                };
    }
}
