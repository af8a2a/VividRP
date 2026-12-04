using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using VividRP.Runtime.SubSystem.Decal;

namespace VividRP.Tests.Editor.SubSystem.Decal
{
    public sealed class VividDecalSceneAbiTests
    {
        [Test]
        public void GpuStructs_HaveExplicitSequentialLayoutAndExactHlslByteOffsets()
        {
            Assert.IsTrue(typeof(VividDecalMaterialGpuData).IsLayoutSequential);
            Assert.IsTrue(typeof(VividDecalInstanceGpuData).IsLayoutSequential);
            Assert.IsTrue(typeof(VividDecalLifetimeGpuData).IsLayoutSequential);
            Assert.IsTrue(typeof(VividVisibleDecalCullBounds).IsLayoutSequential);

            Assert.AreEqual(VividDecalMaterialGpuData.Stride, UnsafeUtility.SizeOf<VividDecalMaterialGpuData>());
            Assert.AreEqual(112, UnsafeUtility.SizeOf<VividDecalMaterialGpuData>());
            Assert.AreEqual(0, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.baseColor)).ToInt32());
            Assert.AreEqual(16, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.emissiveAndAo)).ToInt32());
            Assert.AreEqual(32, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.materialParams)).ToInt32());
            Assert.AreEqual(48, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.fadeAndCoatParams)).ToInt32());
            Assert.AreEqual(64, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.textureIndices)).ToInt32());
            Assert.AreEqual(80, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.uvScaleBias)).ToInt32());
            Assert.AreEqual(96, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.flagsAndWriteMask)).ToInt32());
            Assert.AreEqual(100, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.edgeBlendDistance)).ToInt32());
            Assert.AreEqual(104, Marshal.OffsetOf<VividDecalMaterialGpuData>(nameof(VividDecalMaterialGpuData.fadeDistanceParams)).ToInt32());

            Assert.AreEqual(VividDecalInstanceGpuData.Stride, UnsafeUtility.SizeOf<VividDecalInstanceGpuData>());
            Assert.AreEqual(128, UnsafeUtility.SizeOf<VividDecalInstanceGpuData>());
            Assert.AreEqual(0, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldToDecalRow0)).ToInt32());
            Assert.AreEqual(16, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldToDecalRow1)).ToInt32());
            Assert.AreEqual(32, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldToDecalRow2)).ToInt32());
            Assert.AreEqual(48, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldRightAndHalfExtentX)).ToInt32());
            Assert.AreEqual(64, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldUpAndHalfExtentY)).ToInt32());
            Assert.AreEqual(80, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldForwardAndHalfExtentZ)).ToInt32());
            Assert.AreEqual(96, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.worldCenterAndRadius)).ToInt32());
            Assert.AreEqual(112, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.materialIndex)).ToInt32());
            Assert.AreEqual(116, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.sortKey)).ToInt32());
            Assert.AreEqual(120, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.flagsAndLayerMask)).ToInt32());
            Assert.AreEqual(124, Marshal.OffsetOf<VividDecalInstanceGpuData>(nameof(VividDecalInstanceGpuData.packedTintColor)).ToInt32());

            Assert.AreEqual(VividDecalLifetimeGpuData.Stride, UnsafeUtility.SizeOf<VividDecalLifetimeGpuData>());
            Assert.AreEqual(8, UnsafeUtility.SizeOf<VividDecalLifetimeGpuData>());

            Assert.AreEqual(VividVisibleDecalCullBounds.Stride, UnsafeUtility.SizeOf<VividVisibleDecalCullBounds>());
            Assert.AreEqual(96, UnsafeUtility.SizeOf<VividVisibleDecalCullBounds>());
            Assert.AreEqual(80, Marshal.OffsetOf<VividVisibleDecalCullBounds>(nameof(VividVisibleDecalCullBounds.meta)).ToInt32());
        }

        [Test]
        public void InstanceBuild_WorldToDecalTransform_MatchesOrthonormalBasisWithoutInverse()
        {
            float3 center = new(3.5f, -1.25f, 8.0f);
            quaternion rot = quaternion.Euler(math.radians(25.0f), math.radians(60.0f), math.radians(-15.0f));
            float3 boxSize = new(4.0f, 2.0f, 1.5f);

            VividDecalInstanceGpuData inst = VividDecalInstanceGpuData.Build(
                center,
                rot,
                boxSize,
                materialIndex: 7u,
                drawOrder: 12,
                stableSequence: 99u,
                tintColor: Color.white,
                opacity: 0.75f,
                layerMask: 0x0F,
                overrideLayerMask: true,
                isRuntimeRing: false);

            float3 centerDS = TransformWorldToDecal(in inst, center);
            Assert.Less(math.length(centerDS), 1e-5f);

            // Stepping along each world half-axis must land on +/-0.5 along the corresponding decal axis.
            float3 cornerPosWS = center
                + inst.worldRightAndHalfExtentX.xyz * inst.worldRightAndHalfExtentX.w
                + inst.worldUpAndHalfExtentY.xyz * inst.worldUpAndHalfExtentY.w
                + inst.worldForwardAndHalfExtentZ.xyz * inst.worldForwardAndHalfExtentZ.w;
            float3 cornerPosDS = TransformWorldToDecal(in inst, cornerPosWS);
            Assert.Less(math.length(cornerPosDS - new float3(0.5f, 0.5f, 0.5f)), 1e-4f);

            // Basis vectors must be mutually orthonormal.
            Assert.AreEqual(1.0f, math.length(inst.worldRightAndHalfExtentX.xyz), 1e-4f);
            Assert.AreEqual(1.0f, math.length(inst.worldUpAndHalfExtentY.xyz), 1e-4f);
            Assert.AreEqual(1.0f, math.length(inst.worldForwardAndHalfExtentZ.xyz), 1e-4f);
            Assert.AreEqual(0.0f, math.dot(inst.worldRightAndHalfExtentX.xyz, inst.worldUpAndHalfExtentY.xyz), 1e-4f);
            Assert.AreEqual(0.0f, math.dot(inst.worldUpAndHalfExtentY.xyz, inst.worldForwardAndHalfExtentZ.xyz), 1e-4f);
            Assert.AreEqual(0.0f, math.dot(inst.worldRightAndHalfExtentX.xyz, inst.worldForwardAndHalfExtentZ.xyz), 1e-4f);
        }

        [Test]
        public void DecalScene_RingBufferEvictionAndZeroAllocSteadyStateSync()
        {
            using var scene = new VividDecalScene(staticCapacity: 64, runtimeRingCapacity: 64, initialMaterialCapacity: 16);
            VividDecalMaterial mat = ScriptableObject.CreateInstance<VividDecalMaterial>();
            try
            {
                // Spawn more decals than ring capacity to verify deterministic ring wrap-around.
                for (int i = 0; i < 80; ++i)
                {
                    var desc = VividRuntimeDecalDesc.CreateDefault(
                        new Vector3(i, 0.0f, 0.0f),
                        Quaternion.identity,
                        Vector3.one,
                        mat);
                    desc.DrawOrder = i;
                    VividDecalHandle handle = scene.SpawnRuntimeDecal(in desc, currentTime: 10.0f);
                    Assert.IsTrue(handle.IsValid);
                }

                Assert.AreEqual(64, scene.RuntimeRingActiveCount);
                Assert.AreEqual(128, scene.ActiveScanSlotCount);

                // Slot 64 (ring index 0) must now hold decal #64 (overwriting #0).
                Assert.IsTrue(scene.TryGetMirrorInstance(64, out VividDecalInstanceGpuData wrapped));
                Assert.AreEqual(64.0f, wrapped.worldCenterAndRadius.x, 1e-4f);

                // Warmup GPU sync.
                scene.SyncToGpu(bindlessContainer: null);

                // Steady-state SyncToGpu must allocate 0 managed bytes.
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int frame = 0; frame < 16; ++frame)
                    scene.SyncToGpu(bindlessContainer: null);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.AreEqual(0L, allocated, "VividDecalScene.SyncToGpu must allocate 0 bytes on steady-state frames.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        private static float3 TransformWorldToDecal(in VividDecalInstanceGpuData inst, float3 posWS)
        {
            return new float3(
                math.dot(inst.worldToDecalRow0.xyz, posWS) + inst.worldToDecalRow0.w,
                math.dot(inst.worldToDecalRow1.xyz, posWS) + inst.worldToDecalRow1.w,
                math.dot(inst.worldToDecalRow2.xyz, posWS) + inst.worldToDecalRow2.w);
        }
    }
}
