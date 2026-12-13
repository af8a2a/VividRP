using System;
using NUnit.Framework;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Editor.Tests.Toon
{
    public sealed class ToonCharacterPerObjectLayoutTests
    {
        [Test]
        public void Layout_MatchesExpectedGpuByteOffsetsAnd16ByteAlignedStride()
        {
            ToonCharacterPerObjectLayout layout = ToonCharacterPerObjectLayout.Instance;

            Assert.AreEqual("ToonCharacter", layout.ShaderIdentifier);
            Assert.AreNotEqual(0u, layout.Signature);
            // 4B signature + 5 * 16B vectors/colors = 84B -> aligned to 96B (multiple of 16B).
            Assert.AreEqual(96, layout.RecordStride);

            Assert.AreEqual(4, layout.GetProperty(ToonCharacterPerObjectLayout.HeadForwardAndIdId).Offset);
            Assert.AreEqual(20, layout.GetProperty(ToonCharacterPerObjectLayout.HeadRightAndShadowSlotId).Offset);
            Assert.AreEqual(36, layout.GetProperty(ToonCharacterPerObjectLayout.HeadUpAndBangScaleId).Offset);
            Assert.AreEqual(52, layout.GetProperty(ToonCharacterPerObjectLayout.DynamicParamsId).Offset);
            Assert.AreEqual(68, layout.GetProperty(ToonCharacterPerObjectLayout.OverrideTintId).Offset);
        }

        [Test]
        public void Controller_PushPerObjectData_AllocatesZeroBytesAfterWarmup()
        {
            var root = new GameObject("ToonCharacterZeroAllocTest");
            var head = new GameObject("HeadBone");
            head.transform.SetParent(root.transform, false);
            var child = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            child.transform.SetParent(root.transform, false);

            try
            {
                var controller = root.AddComponent<VividToonCharacterController>();
                controller.HeadBone = head.transform;
                controller.RebuildBindings();
                Assert.AreEqual(1, controller.BoundRendererCount);

                // Warm up paths before measurement.
                for (int i = 0; i < 8; i++)
                {
                    head.transform.localRotation = Quaternion.Euler(0.0f, i * 15.0f, 0.0f);
                    controller.PushPerObjectData();
                }

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++)
                {
                    head.transform.localRotation = Quaternion.Euler(5.0f, i * 1.5f, 0.0f);
                    controller.PushPerObjectData();
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

                Assert.AreEqual(0L, allocated, "VividToonCharacterController.PushPerObjectData must allocate 0 B in steady state.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
