using VividRP.Runtime.VirtualShadowMap;
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.RenderPass.Core;
using Object = UnityEngine.Object;

namespace VividRP.Editor.Tests
{
    public sealed class VirtualShadowMapSamplingTests
    {
        // Tiny pages make every edge/corner testable; production uses the same
        // functions with 128-texel pages. Physical slots are deliberately shuffled.
        private const int LegacyDepthLayerCount = 16; // Historical trace oracle only.

        [TestCase(.4f, 1f, 1f, 1f)]
        [TestCase(.2f, 1f, 1f, 1f)]
        [TestCase(.6f, .25f, .125f, .25f)]
        public void UEReceiverScreenRay_SkipsSameDepthAndBacksUpBeforeOccluder(
            float otherDepth, float expected0, float expectedHalf, float expected1)
        {
            Assume.That(SystemInfo.usesReversedZBuffer, Is.True);
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Tests/Editor/RenderPass/Shadows/VirtualShadowMapSamplingTests.compute"));
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            using var directions = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 8);
            var depth = new Texture2D(8, 1, TextureFormat.RFloat, false, true);
            try
            {
                var depths = new float[8];
                for (int i = 0; i < 8; i++) depths[i] = i < 3 ? .4f : otherDepth;
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                inputs.SetData(new[] { new float4(-.75f, 0, .4f, 1), new float4(-.75f, 0, .4f, 1), new float4(-.75f, 0, .4f, 1) });
                directions.SetData(new[] { new float4(1, 0, 0, 0), new float4(1, 0, 0, .5f), new float4(1, 0, 0, 1) });
                int kernel = shader.FindKernel("InspectUEScreenRay");
                shader.SetBuffer(kernel, "_SamplingInputs", inputs);
                shader.SetBuffer(kernel, "_SamplingNormals", directions);
                shader.SetBuffer(kernel, "_SamplingResults", results);
                shader.SetTexture(kernel, "_DepthTexture", depth);
                shader.SetInt("_SamplingCount", 3);
                shader.SetInt("_CSMOutputWidth", 8); shader.SetInt("_CSMOutputHeight", 1);
                shader.SetMatrix("_VSMReceiverViewProjection", Matrix4x4.identity);
                shader.Dispatch(kernel, 1, 1, 1);
                var actual = new float2[3]; results.GetData(actual);
                Assert.That(actual[0].x, Is.EqualTo(expected0).Within(1e-6));
                Assert.That(actual[1].x, Is.EqualTo(expectedHalf).Within(1e-6));
                Assert.That(actual[2].x, Is.EqualTo(expected1).Within(1e-6));
            }
            finally { Object.DestroyImmediate(depth); Object.DestroyImmediate(shader); }
        }

        [TestCase(0f, .502f)]
        [TestCase(.002f, .502f)]
        [TestCase(.01f, .51f)]
        public void UEReceiverRayOrigin_SubtractsSlopeBiasAlreadyCoveredByStartOffset(float distance, float expectedDepth)
        {
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Tests/Editor/RenderPass/Shadows/VirtualShadowMapSamplingTests.compute"));
            using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            using var direction = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            try
            {
                input.SetData(new[] { new float4(distance, 1, -.5f, .01f) });
                direction.SetData(new[] { new float4(.1f, .2f, 1, 1) });
                int kernel = shader.FindKernel("InspectUERayOrigin");
                shader.SetBuffer(kernel, "_SamplingInputs", input);
                shader.SetBuffer(kernel, "_SamplingNormals", direction);
                shader.SetBuffer(kernel, "_DiagnosticResults", output);
                shader.SetInt("_SamplingCount", 1);
                shader.Dispatch(kernel, 1, 1, 1);
                var result = new float4[1]; output.GetData(result);
                Assert.That(result[0].x, Is.EqualTo(.31f + .1f * distance).Within(1e-6));
                Assert.That(result[0].y, Is.EqualTo(.39f + .2f * distance).Within(1e-6));
                Assert.That(result[0].z, Is.EqualTo(expectedDepth).Within(1e-6));
            }
            finally { Object.DestroyImmediate(shader); }
        }

        [Test]
        public void UEAllocation_ProtectsRequestedPagesAndPreservesEveryLRUSlotOnOverflow()
        {
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"));
            using var table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            using var metadata = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 16);
            using var owners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 4);
            using var requests = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            using var lists = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 12, 4);
            using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            using var counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            using var masks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 8);
            try
            {
                // Both slots already belong to current demand, even though the
                // new requests have a higher legacy priority. Neither may evict.
                VirtualShadowMapPageTableTestData.UploadSlots(shader, table, new uint[] { 1, 2, 0, 0 });
                metadata.SetData(new[] { new uint4(2, 1, 1, 0), new uint4(2, 2, 1, 0), default, default });
                owners.SetData(new uint[] { 1, 2 });
                requests.SetData(new uint[] { 1, 1, 513, 513 });
                lists.SetData(new uint[] { 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                pressure.SetData(new uint4[3]);
                shader.SetInt("_VSMPrototypePhysicalPageCapacity", 2);
                shader.SetInt("_VSMPrototypePageTableEntryCount", 4);
                shader.SetInt("_VSMPrototypeFeedbackFrameIndex", 2);
                shader.SetInt("_VSMReceiverMaskEnabled", 0);
                foreach (string name in new[] { "VSMResetPhysicalPageListsUE", "VSMUpdatePhysicalPagesUE",
                    "VSMPackAvailablePagesUE", "VSMAppendEmptyPhysicalPagesUE",
                    "VSMAllocateNewPageMappingsUE", "VSMAppendPhysicalPageListsUE" })
                {
                    int kernel = shader.FindKernel(name);
                    shader.SetBuffer(kernel, "_VSMPrototypeWritablePageTable", table);
                    shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", metadata);
                    shader.SetBuffer(kernel, "_VSMPrototypePhysicalPageOwners", owners);
                    shader.SetBuffer(kernel, "_VSMPageRequestFlags", requests);
                    shader.SetBuffer(kernel, "_VSMPhysicalPageLists", lists);
                    shader.SetBuffer(kernel, "_VSMPagePressureRW", pressure);
                    shader.SetBuffer(kernel, "_VSMPrototypeAllocatorCounters", counters);
                    shader.SetBuffer(kernel, "_VSMPhysicalReceiverMasks", masks);
                    shader.Dispatch(kernel, 1, 1, 1);
                }
                var mapping = new uint[4]; VirtualShadowMapPageTableTestData.ReadSlots(table, mapping);
                CollectionAssert.AreEqual(new uint[] { 1, 2, 0, 0 }, mapping);
                var list = new uint[12]; lists.GetData(list);
                Assert.That((int)list[8], Is.EqualTo(-2)); // Signed underflow remains observable.
                Assert.That(list[9], Is.EqualTo(2));
                CollectionAssert.AreEquivalent(new uint[] { 0, 1 }, new[] { list[0], list[1] });
                var count = new uint[4]; counters.GetData(count);
                CollectionAssert.AreEqual(new uint[] { 2, 4, 0, 2 }, count);
            }
            finally { Object.DestroyImmediate(shader); }
        }

        [TestCase(1)]
        [TestCase(63)]
        [TestCase(1023)]
        [TestCase(1024)]
        [TestCase(1025)]
        [TestCase(2049)]
        [TestCase(8192)]
        public void UEAllocation_MultipleChunksPreserveLRUCacheLifetimeAndWorkLists(int capacity)
        {
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"));
            int pages = capacity * 2 + 17;
            using var table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pages, 4);
            using var metadata = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pages, 16);
            using var owners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, 4);
            using var requests = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pages, 4);
            using var lists = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity * 4 + 4 + 16, 4);
            using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            using var counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            using var masks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, 8);
            using var work = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity * 2 + 16, 4);
            using var args = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.IndirectArguments, VirtualShadowMapPrototypeRuntime.PageWorkArgsWordCount, 4);
            try
            {
                var t = new uint[pages]; var m = new uint4[pages]; var o = new uint[capacity];
                var r = new uint[pages]; var ls = new uint[capacity * 4 + 20];
                var w = new uint[capacity * 2 + 16]; var a = new uint[VirtualShadowMapPrototypeRuntime.PageWorkArgsWordCount]; var c = new uint[4];
                const uint guard = 0xdeadbeefu;
                for (int i = 0; i < capacity; i++) ls[i] = (uint)i;
                Array.Fill(ls, guard, capacity * 4 + 4, 16);
                Array.Fill(w, guard, capacity * 2, 16);
                VirtualShadowMapPageTableTestData.UploadSlots(shader, table, t, 128); metadata.SetData(m); owners.SetData(o); lists.SetData(ls); work.SetData(w);
                pressure.SetData(new uint4[3]);
                string[] names = { "VSMResetPhysicalPageListsUE", "VSMUpdatePhysicalPagesUE",
                    "VSMPackAvailablePagesUE", "VSMAppendEmptyPhysicalPagesUE", "VSMAllocateNewPageMappingsUE",
                    "VSMAppendPhysicalPageListsUE", "VSMResetPageWorkListsUE", "VSMBuildPageWorkListsUE" };
                int[] kernels = names.Select(shader.FindKernel).ToArray();
                foreach (int kernel in kernels)
                {
                    shader.SetBuffer(kernel, "_VSMPrototypeWritablePageTable", table);
                    shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", metadata);
                    shader.SetBuffer(kernel, "_VSMPrototypePhysicalPageOwners", owners);
                    shader.SetBuffer(kernel, "_VSMPageRequestFlags", requests);
                    shader.SetBuffer(kernel, "_VSMPhysicalPageLists", lists);
                    shader.SetBuffer(kernel, "_VSMPagePressureRW", pressure);
                    shader.SetBuffer(kernel, "_VSMPrototypeAllocatorCounters", counters);
                    shader.SetBuffer(kernel, "_VSMPhysicalReceiverMasks", masks);
                    shader.SetBuffer(kernel, "_VSMPageWorkListRW", work);
                    shader.SetBuffer(kernel, "_VSMPageWorkDispatchArgsRW", args);
                }
                shader.SetInt("_VSMPrototypePhysicalPageCapacity", capacity);
                shader.SetInt("_VSMPrototypePageTableEntryCount", pages);
                shader.SetInt("_VSMPrototypePageSize", 128);
                shader.SetInt("_VSMPageUpdateBudget", 1); // Not a production quota.
                shader.SetInt("_VSMPageOccupancySkipDisabled", 0);
                var random = new System.Random(412 + capacity);
                for (int frame = 0; frame < 27; frame++)
                {
                    // Cross uint wrap, then verify the exact 1000/1001-frame expiry boundary.
                    uint clock = unchecked(0xfffffff0u + (uint)Math.Min(frame, 24));
                    if (frame >= 25) clock += (uint)(1000 + frame - 25);
                    Array.Clear(r, 0, r.Length);
                    if (frame < 25)
                        for (int page = 0; page < pages; page++)
                            if (frame == 0 ? page < capacity / 2 + 1 : frame % 8 == 0 || random.Next(100) < 35)
                                r[page] = 1u | (page % 2 == 0 ? 512u : 0u);
                    // Introduce invalidations even for pages absent from this render's demand.
                    for (int page = 0; page < pages; page++)
                        if (t[page] != 0 && page % 5 == frame % 5) m[page].x |= 4u;
                    metadata.SetData(m);
                    var oldT = (uint[])t.Clone(); var oldM = (uint4[])m.Clone(); var oldO = (uint[])o.Clone();
                    var retained = new List<uint>(); var empty = new List<uint>();
                    int protectedCount = 0;
                    foreach (uint slot in ls.Take(capacity))
                    {
                        uint owner = o[slot];
                        if (owner != 0 && r[owner - 1] == 0 && unchecked(clock - m[owner - 1].z) > 1000u) owner = 0;
                        if (owner == 0) empty.Add(slot);
                        else if (r[owner - 1] != 0) protectedCount++;
                        else retained.Add(slot);
                    }
                    requests.SetData(r);
                    shader.SetInt("_VSMPrototypeFeedbackFrameIndex", unchecked((int)clock));
                    bool receiverMask = frame % 2 == 0;
                    shader.SetInt("_VSMReceiverMaskEnabled", receiverMask ? 1 : 0);
                    for (int stage = 0; stage < 4; stage++)
                        shader.Dispatch(kernels[stage], stage == 0 || stage == 2 ? 1 : (capacity + 63) / 64, 1, 1);
                    lists.GetData(ls);
                    string label = $"capacity={capacity}, frame={frame}";
                    Assert.That(retained.SequenceEqual(ls.Skip(capacity).Take(retained.Count)), Is.True, label + " retained LRU order");
                    Assert.That(empty.OrderBy(x => x).SequenceEqual(ls.Skip(capacity + retained.Count).Take(empty.Count).OrderBy(x => x)), Is.True, label + " empty tail including duplicates");
                    int missing = Enumerable.Range(0, pages).Count(p => r[p] != 0 && oldT[p] == 0);
                    int available = retained.Count + empty.Count, acquired = Math.Min(missing, available);
                    var victims = ls.Skip(capacity + available - acquired).Take(acquired).ToHashSet();
                    shader.Dispatch(kernels[4], (pages + 63) / 64, 1, 1);
                    shader.Dispatch(kernels[5], (capacity + 63) / 64, 1, 1);
                    shader.Dispatch(kernels[6], 1, 1, 1);
                    shader.Dispatch(kernels[7], (capacity + 63) / 64, 1, 1);
                    VirtualShadowMapPageTableTestData.ReadSlots(table, t, 128); metadata.GetData(m); owners.GetData(o); lists.GetData(ls);
                    for (int page = 0; page < pages; page++)
                    {
                        bool deferred = (m[page].x & 131072u) != 0;
                        Assert.That(t[page], Is.EqualTo(deferred ? 0u : m[page].y), "Deferred cache ownership is not a sampling mapping");
                        // This state machine oracle tracks resident ownership, not aliases.
                        t[page] = (m[page].x & 2u) != 0 ? m[page].y : 0u;
                    }
                    work.GetData(w); args.GetData(a); counters.GetData(c);
                    Assert.That(Enumerable.Range(0, capacity).Select(x => (uint)x).SequenceEqual(ls.Take(capacity).OrderBy(x => x)), Is.True, label + " LRU permutation including duplicates");
                    Assert.That((int)ls[4 * capacity], Is.EqualTo(available - missing), label + " signed overflow");
                    Assert.That(ls[4 * capacity + 1], Is.EqualTo(protectedCount + acquired), label + " requested count");
                    CollectionAssert.AreEqual(new uint[] { (uint)o.Count(x => x != 0), (uint)r.Count(x => x != 0),
                        (uint)acquired, (uint)(missing - acquired) }, c, label + " counters");
                    var clear = new HashSet<uint>(); var occupancy = new HashSet<uint>();
                    for (int page = 0; page < pages; page++)
                    {
                        if (r[page] != 0 && oldT[page] != 0)
                            Assert.That(t[page], Is.EqualTo(oldT[page]), label + " requested page evicted");
                        Assert.That((m[page].x & 2u) != 0, Is.EqualTo(t[page] != 0), label + " mapping/metadata");
                        if (t[page] == 0) continue;
                        uint slot = t[page] - 1;
                        Assert.That(o[slot], Is.EqualTo(page + 1), label + " owner");
                        Assert.That(m[page].y, Is.EqualTo(t[page]), label + " encoded slot");
                        bool requested = r[page] != 0, reused = oldO[slot] == page + 1;
                        uint flags = reused ? oldM[page].x : 2u | 4u | 32768u;
                        if (requested && receiverMask) flags |= 32768u;
                        if ((flags & 4u) != 0) flags |= 32768u;
                        bool dirty = (flags & (4u | 32768u)) != 0;
                        Assert.That(m[page].x & (4u | 32768u), Is.EqualTo(flags & (4u | 32768u)), label + " dirty retention");
                        Assert.That((m[page].x & 131072u) != 0, Is.EqualTo(dirty && !requested), label + " deferred");
                        Assert.That(m[page].z, Is.EqualTo(requested ? clock : oldM[page].z), label + " cache age");
                        if (requested && dirty) clear.Add(slot);
                        const uint known = (1u << 14) | (1u << 16);
                        if (requested && (dirty || (flags & known) != known)) occupancy.Add(slot);
                        if (!reused) Assert.That(victims.Contains(slot), Is.True, label + " wrong LRU victim");
                        // Simulate successful rendering; leave unreferenced invalidations untouched.
                        if (requested) m[page].x = (m[page].x & ~(4u | 32768u | 131072u)) | 8u | known;
                    }
                    Assert.That(a[2], Is.EqualTo(clear.Count), label + " clear count");
                    Assert.That(a[6], Is.EqualTo((clear.Count + 63) / 64), label + " finalize groups");
                    Assert.That(a[7], Is.EqualTo(1u)); Assert.That(a[8], Is.EqualTo(1u));
                    Assert.That(a[3], Is.EqualTo(occupancy.Count), label + " occupancy count");
                    Assert.That(clear.OrderBy(x => x).SequenceEqual(w.Take(clear.Count).OrderBy(x => x)), Is.True, label + " clear list including duplicates");
                    Assert.That(occupancy.OrderBy(x => x).SequenceEqual(w.Skip(capacity).Take(occupancy.Count).OrderBy(x => x)), Is.True, label + " occupancy list including duplicates");
                    Assert.That(ls.Skip(capacity * 4 + 4).All(x => x == guard), Is.True, label + " list bounds");
                    Assert.That(w.Skip(capacity * 2).All(x => x == guard), Is.True, label + " work bounds");
                }
                Assert.That(o.All(x => x == 0u), Is.True, "1001-frame unrequested cache must expire");
            }
            finally { Object.DestroyImmediate(shader); }
        }

        [Test]
        public void UEPoolPressure_UsesFastReductionTenFrameDelayAndSlowRecovery()
        {
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"));
            using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            using var requests = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            using var masks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 8);
            var state = new uint4[3];
            pressure.SetData(state);
            try
            {
                int kernel = shader.FindKernel("VSMClearReceiverRequestsUE");
                shader.SetBuffer(kernel, "_VSMPagePressureRW", pressure);
                shader.SetBuffer(kernel, "_VSMPageRequestFlags", requests);
                shader.SetBuffer(kernel, "_VSMPageReceiverMasks", masks);
                shader.SetInt("_VSMPrototypePageTableEntryCount", 1);
                shader.SetInt("_VSMPrototypePhysicalPageCapacity", 1000);
                shader.SetInt("_VSMReceiverMaskEnabled", 0);
                shader.SetVector("_VSMReceiverQuality", new Vector4(2, 0, 0, 0));
                for (int frame = 1; frame <= 13; frame++)
                {
                    state[0].z = frame == 1 ? 1700u : 425u;
                    pressure.SetData(state);
                    shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
                    shader.Dispatch(kernel, 1, 1, 1);
                    pressure.GetData(state);
                    float expected = frame <= 11 ? .5f : frame == 12 ? .45f : .405f;
                    Assert.That(math.asfloat(state[0].x), Is.EqualTo(expected).Within(1e-5));
                    Assert.That(state[0].y, Is.EqualTo(1));
                }
            }
            finally { Object.DestroyImmediate(shader); }
        }

        [TestCase(2, false)]
        [TestCase(4, false)]
        [TestCase(2, true)]
        [TestCase(4, true)]
        public void UETrace_StaticStepsMatchDynamic(int steps, bool extrapolateSlope)
        {
            using var fixture = new Fixture();
            var inputs = new float4[64];
            for (int i = 0; i < inputs.Length; i++) inputs[i] = new float4(i % 8, steps, (i / 8 + .5f) / 8, 0);
            int baseIndex = extrapolateSlope ? 3 : 0;
            var dynamicResult = fixture.Run("InspectUETrace" + baseIndex, inputs);
            var staticResult = fixture.Run("InspectUETrace" + (baseIndex + (steps == 2 ? 1 : 2)), inputs);
            for (int i = 0; i < inputs.Length; i++)
            {
                Assert.That(staticResult[i].x, Is.EqualTo(dynamicResult[i].x).Within(1e-6));
                Assert.That(staticResult[i].y, Is.EqualTo(dynamicResult[i].y));
            }
        }

        [TestCase(0f)]
        [TestCase(.2f)]
        [TestCase(.8f)]
        public void UECoarseSampling_ConvertsDepthAndDoesNotUseReceiverMaskAsResidency(float depth)
        {
            using var f = new Fixture();
            f.ProjectionData[0].WorldToShadow.m22 = .1f;
            f.ProjectionData[0].WorldToShadow.m23 = .3f;
            f.ProjectionData[1].WorldToShadow.m22 = .25f;
            f.ProjectionData[1].WorldToShadow.m23 = .5f;
            f.Map(4, 5, depth);
            f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
            f.ReceiverMasks.Completed.SetData(new uint2[16]);
            f.Upload();
            var result = f.Run("InspectSMRTClipmapSample", new[] { new float4(.25f, .25f, .7f, 0) });
            Assert.That(result[0].x, Is.EqualTo(1));
            Assert.That(result[0].y, Is.EqualTo((depth - .5f) / 2.5f + .3f).Within(1e-6));
        }

        [Test]
        public void UEReceiverMask_UncoveredFinePagePromotesToCoveredCoarserPage_WhileCoveredFineStaysNative()
        {
            using var f = new Fixture();
            f.ProjectionData[0].WorldToShadow.m22 = .1f;
            f.ProjectionData[0].WorldToShadow.m23 = .3f;
            f.ProjectionData[1].WorldToShadow.m22 = .25f;
            f.ProjectionData[1].WorldToShadow.m23 = .5f;
            // Native L0 page 0 at slot 1 has empty dynamic depth (0.0); native L1 page 4 at slot 5 has occluder (0.75).
            f.Map(0, 1, 0f);
            f.Map(4, 5, .75f);
            f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
            var completed = new uint2[16];
            completed[1] = uint2.zero;                 // L0 page 0: dilation-only / uncovered cell
            completed[5] = new uint2(uint.MaxValue);   // L1 page 4: marked and rendered for this receiver
            f.ReceiverMasks.Completed.SetData(completed);
            f.Upload();

            var sampleInput = new[] { new float4(.25f, .25f, .7f, 0) };
            var promoted = f.Run("InspectSMRTClipmapSample", sampleInput);
            Assert.That(promoted[0].x, Is.EqualTo(1f));
            Assert.That(promoted[0].y, Is.EqualTo((.75f - .5f) / 2.5f + .3f).Within(1e-6),
                "Uncovered native fine page must promote to the covered coarser native page instead of reading empty dynamic depth.");

            // Once L0 page 0 itself covers the cell, keep native L0 directly.
            completed[1] = new uint2(uint.MaxValue);
            f.ReceiverMasks.Completed.SetData(completed);
            var native = f.Run("InspectSMRTClipmapSample", sampleInput);
            Assert.That(native[0].x, Is.EqualTo(1f));
            Assert.That(native[0].y, Is.EqualTo(0f).Within(1e-6),
                "Covered native fine page must remain on L0 without promoting.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UEPointFilter_UsesMappedDepthSlopeAndIgnoresLegacyPCF(bool coarse)
        {
            using var f = new Fixture();
            f.ProjectionData[0].WorldToShadow.m22 = .1f;
            f.ProjectionData[0].WorldToShadow.m23 = .3f;
            f.ProjectionData[1].WorldToShadow.m22 = .25f;
            f.ProjectionData[1].WorldToShadow.m23 = .5f;
            int first = coarse ? 4 : 0;
            for (int i = first; i < first + 4; i++) f.Map(i, i, coarse ? .6f : .34f);
            f.Upload();
            var p = new[] { new float4(0, 0, 0, 0) };
            f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
            f.ReceiverMasks.Completed.SetData(new uint2[16]);
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 100, 100, 1));
            var flat = f.Run("InspectUEPointSample", p, normals: new[] { new float4(0, 0, 1, 0) });
            Assert.That(flat[0], Is.EqualTo(new float2(0, 0)));
            var sloped = f.Run("InspectUEPointSample", p, normals: new[] { new float4(-1, 0, 1, 0) });
            Assert.That(sloped[0], Is.EqualTo(new float2(1, 0)));
            Array.Clear(f.TableData, 0, f.TableData.Length);
            f.Upload();
            Assert.That(f.Run("InspectUEPointSample", p)[0], Is.EqualTo(new float2(1, 1)));
        }

        [Test]
        public void UEPCF_GrazingOverhangDoesNotLeakLight_WhileFlatEdgeRemainsFiltered()
        {
            using var f = new Fixture();
            var depth = new Texture2D(4, 4, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                f.ProjectionData[0].WorldToShadow.m00 = f.ProjectionData[0].WorldToShadow.m11 = 0.5f;
                f.ProjectionData[0].WorldToShadow.m03 = f.ProjectionData[0].WorldToShadow.m13 = 0.5f;
                f.ProjectionData[0].WorldToShadow.m22 = 0.1f;
                f.ProjectionData[0].WorldToShadow.m23 = 0.5f;
                for (int page = 0; page < 4; page++) f.Map(page, page, 0.70f);
                f.Upload();

                var receiver = new[] { new float4(0, 0, 0, 0) };
                var grazingNormal = new[] { new float4(math.normalize(new float3(-1f, 0f, 0.16f)), 0f) };
                f.Shader.SetVector("_VSMSMRTParameters", Vector4.zero);
                f.Shader.SetVector("_VSMReceiverParameters", new Vector4(0, 0, 0, 0));
                float hardGrazing = f.Run("ResolveOnlyReceivers", receiver, normals: grazingNormal, depth: depth)[0].x;
                f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
                float pcfGrazing = f.Run("ResolveOnlyReceivers", receiver, normals: grazingNormal, depth: depth)[0].x;
                Assert.That(hardGrazing, Is.Zero, "Single-tap UE lookup should stay shadowed under the overhang.");
                Assert.That(pcfGrazing, Is.Zero, "3x3 PCF must not leak light through a nearby overhang on grazing surfaces.");

                // Half-plane shadow edge on a flat sun-facing receiver should still be smoothly filtered by 3x3 PCF.
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                {
                    int slot = (y / 4) * 2 + (x / 4);
                    int pixel = (slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4;
                    f.StaticData[pixel] = math.asuint(x < 4 ? 0.70f : 0.30f);
                }
                f.Upload();

                var flatNormal = new[] { new float4(0f, 0f, 1f, 0f) };
                f.Shader.SetVector("_VSMReceiverParameters", new Vector4(0, 0, 0, 0));
                float hardFlat = f.Run("ResolveOnlyReceivers", receiver, normals: flatNormal, depth: depth)[0].x;
                f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
                float pcfFlat = f.Run("ResolveOnlyReceivers", receiver, normals: flatNormal, depth: depth)[0].x;
                Assert.That(hardFlat, Is.EqualTo(0f).Or.EqualTo(1f));
                Assert.That(pcfFlat, Is.GreaterThan(0.05f).And.LessThan(0.95f),
                    "Non-grazing shadow edge must remain antialiased when 3x3 PCF is enabled.");
            }
            finally { Object.DestroyImmediate(depth); }
        }

        private sealed class Fixture : IDisposable
        {
            internal readonly ComputeShader Shader;
            internal readonly VirtualShadowMapReceiverMaskTestBuffers ReceiverMasks;
            internal readonly uint[] TableData = new uint[12];
            internal readonly uint4[] MetadataData = new uint4[12];
            internal readonly uint[] RequestData = new uint[12];
            internal readonly uint[] OwnerData = new uint[16];
            internal readonly uint[] StaticData = new uint[256 * LegacyDepthLayerCount], DynamicData = new uint[256 * LegacyDepthLayerCount];
            internal readonly VirtualShadowMapProjection[] ProjectionData = new VirtualShadowMapProjection[3];
            internal readonly GraphicsBuffer Table = new(GraphicsBuffer.Target.Structured, 12, 4);
            internal readonly GraphicsBuffer Metadata = new(GraphicsBuffer.Target.Structured, 12, 16);
            internal readonly GraphicsBuffer RequestFlags = new(GraphicsBuffer.Target.Structured, 12, 4);
            internal readonly GraphicsBuffer Owners = new(GraphicsBuffer.Target.Structured, 16, 4);
            internal readonly GraphicsBuffer Counters = new(GraphicsBuffer.Target.Structured, 4, 4);
            internal readonly GraphicsBuffer Pressure = new(GraphicsBuffer.Target.Structured, 3, 16);
            private readonly GraphicsBuffer m_PageOffsets = new(GraphicsBuffer.Target.Structured, 9, 8);
            private readonly GraphicsBuffer m_Projections = new(GraphicsBuffer.Target.Structured, 3, VirtualShadowMapProjection.Stride);
            // Integer pools support Load/Store, not filtered Sample. Texture2D's
            // constructor validates Sample usage on Unity 6.7; use the same UAV
            // resource type as production and upload through a tiny test kernel.
            private readonly RenderTexture m_PhysicalPool = CreatePool(2);
            private readonly RenderTexture m_Static = CreatePool();
            private readonly RenderTexture m_Dynamic = CreatePool();
            private readonly GraphicsBuffer m_StaticUpload = new(GraphicsBuffer.Target.Structured, 256 * LegacyDepthLayerCount, 4);
            private readonly GraphicsBuffer m_DynamicUpload = new(GraphicsBuffer.Target.Structured, 256 * LegacyDepthLayerCount, 4);
            private readonly ComputeShader m_UploadShader;
            private readonly BlueNoiseResources m_BlueNoise = PipelineResourceManager.Get<BlueNoiseResources>();

            private void BindBlueNoise(int kernel)
            {
                var offsets = new int2[9];
                for (int source = 0; source < 3; source++)
                for (int target = source; target < 3; target++)
                {
                    float scale = 1 << (target - source);
                    var a = ProjectionData[source].WorldToShadow;
                    var b = ProjectionData[target].WorldToShadow;
                    offsets[source * 3 + target] = new int2(
                        Mathf.RoundToInt((b.m03 * scale - a.m03) * 2),
                        Mathf.RoundToInt((b.m13 * scale - a.m13) * 2));
                }
                m_PageOffsets.SetData(offsets);
                int build = Shader.FindKernel("VSMPropagateMappedClipmaps");
                Shader.SetBuffer(build, "_VSMClipmapPageOffsets", m_PageOffsets);
                // These manually seeded fixtures have not rastered their dirty
                // pages. Publish only completed mappings, as production finalize
                // does after its work/deferred selection.
                var entries = new uint[12];
                for (int i = 0; i < entries.Length; i++)
                    if (MetadataData[i].y == TableData[i] && (MetadataData[i].x & (2u | 4u | 32768u)) == 2u)
                        entries[i] = VirtualShadowMapPageTableTestData.EncodeSlot(TableData[i], renderable: false);
                Table.SetData(entries);
                Shader.SetBuffer(build, "_VSMPrototypeWritablePageTable", Table);
                Shader.Dispatch(build, 1, 1, 1);
                Shader.SetBuffer(kernel, "_VSMPrototypePageTable", Table);
                Shader.SetBuffer(kernel, "_VSMClipmapPageOffsets", m_PageOffsets);
                Shader.SetTexture(kernel, "_VSMSTBNScalar", m_BlueNoise.VSMSTBNScalar);
                Shader.SetTexture(kernel, "_VSMSTBNVec2", m_BlueNoise.VSMSTBNVec2);
                Shader.SetTexture(kernel, "_SobolScramblingTile1SPP", m_BlueNoise.ScramblingTile1SPP);
                Shader.SetTexture(kernel, "_SobolRankingTile1SPP", m_BlueNoise.RankingTile1SPP);
                Shader.SetTexture(kernel, "_SobolOwenScrambledSequence", m_BlueNoise.OwenScrambledSequence);
            }

            private static RenderTexture CreatePool(int slices = LegacyDepthLayerCount)
            {
                var texture = new RenderTexture(new RenderTextureDescriptor(16, 16)
                {
                    graphicsFormat = GraphicsFormat.R32_UInt,
                    depthStencilFormat = GraphicsFormat.None,
                    enableRandomWrite = true,
                    msaaSamples = 1,
                    dimension = TextureDimension.Tex2DArray,
                    volumeDepth = slices,
                });
                Assert.That(texture.Create(), Is.True);
                return texture;
            }

            internal Fixture(bool allocator = false)
            {
                string path = allocator ? "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"
                    : "Packages/com.vivid.render-pipelines/Tests/Editor/RenderPass/Shadows/VirtualShadowMapSamplingTests.compute";
                var source = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                Assert.That(source, Is.Not.Null, path);
                Shader = Object.Instantiate(source);
                ReceiverMasks = new VirtualShadowMapReceiverMaskTestBuffers(Shader, 12, 16);
                Pressure.SetData(new uint4[3]);
                m_UploadShader = allocator ? Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.vivid.render-pipelines/Tests/Editor/RenderPass/Shadows/VirtualShadowMapSamplingTests.compute")) : Shader;
                Shader.SetInt("_VSMPrototypeEnabled", 1);
                Shader.SetVector("_VSMReceiverParameters", Vector4.zero);
                Shader.SetVector("_VSMReceiverOffsetParameters", Vector4.zero);
                Shader.SetVector("_VSMReceiverQuality", Vector4.zero);
                Shader.SetVector("_VSMSMRTParameters", Vector4.zero);
                Shader.SetVector("_VSMSMRTSettings", new Vector4(0, 2, 1, 0));
                Shader.SetMatrix("_VSMReceiverViewProjection", Matrix4x4.identity);
                Shader.SetInt("_CSMOutputWidth", 8); Shader.SetInt("_CSMOutputHeight", 8);
                Shader.SetInt("_VSMPrototypeRequestEnabled", 1);
                Shader.SetInt("_VSMProjectionCount", 3);
                Shader.SetInt("_VSMPrototypeVirtualResolution", 8);
                Shader.SetInt("_VSMPrototypePageSize", 4);
                Shader.SetInt("_VSMPrototypePagesPerAxis", 2);
                Shader.SetInt("_VSMPrototypePhysicalPagesPerRow", 4);
                Shader.SetInt("_VSMPrototypePageTableEntryCount", 12);
                Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 16);
                Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", 7);
                Shader.SetInt("_CSMFrameIndex", 7);
                Shader.SetInts("_SamplingPixel", 0, 0);
                for (int i = 0; i < 3; i++)
                {
                    Matrix4x4 matrix = Matrix4x4.identity;
                    matrix.m00 = matrix.m11 = 0.1f / (1 << i);
                    matrix.m03 = matrix.m13 = matrix.m23 = 0.5f;
                    ProjectionData[i] = new VirtualShadowMapProjection
                    {
                        WorldToShadow = matrix,
                        SelectionSphere = new Vector4(0, 0, 0, -5 * (1 << i)),
                        Parameters = new Vector4(1 << i, 0, 0.1f, 100),
                    };
                }
            }

            internal void Map(int page, int slot, float staticDepth = 0, float dynamicDepth = 0)
            {
                TableData[page] = (uint)slot + 1;
                MetadataData[page] = new uint4(10, (uint)slot + 1, 7, 8);
                OwnerData[slot] = (uint)page + 1;
                for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)
                {
                    int pixel = (slot / 4 * 4 + y) * 16 + slot % 4 * 4 + x;
                    StaticData[pixel] = math.asuint(staticDepth);
                    DynamicData[pixel] = math.asuint(dynamicDepth);
                }
            }

            internal void Upload()
            {
                VirtualShadowMapPageTableTestData.UploadSlots(Shader, Table, TableData); Metadata.SetData(MetadataData); Owners.SetData(OwnerData);
                RequestFlags.SetData(RequestData);
                Counters.SetData(new uint[4]); m_Projections.SetData(ProjectionData);
                m_StaticUpload.SetData(StaticData); m_DynamicUpload.SetData(DynamicData);
                int upload = m_UploadShader.FindKernel("UploadTestPools");
                m_UploadShader.SetBuffer(upload, "_TestStaticData", m_StaticUpload);
                m_UploadShader.SetBuffer(upload, "_TestDynamicData", m_DynamicUpload);
                m_UploadShader.SetTexture(upload, "_TestStaticPool", m_Static);
                m_UploadShader.SetTexture(upload, "_TestDynamicPool", m_Dynamic);
                m_UploadShader.Dispatch(upload, 2, 2, LegacyDepthLayerCount);
                int finalUpload = m_UploadShader.FindKernel("UploadTestFinalPool");
                m_UploadShader.SetBuffer(finalUpload, "_TestStaticData", m_StaticUpload);
                m_UploadShader.SetBuffer(finalUpload, "_TestDynamicData", m_DynamicUpload);
                m_UploadShader.SetTexture(finalUpload, "_TestPhysicalPool", m_PhysicalPool);
                m_UploadShader.Dispatch(finalUpload, 2, 2, 1);
            }

            internal float2[] Run(string kernelName, float4[] inputs, int2[] offsets = null, float4[] normals = null,
                Texture2D depth = null)
            {
                int kernel = Shader.FindKernel(kernelName);
                BindBlueNoise(kernel);
                using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, inputs.Length, 16);
                using var offset = new GraphicsBuffer(GraphicsBuffer.Target.Structured, inputs.Length, 8);
                using var normal = new GraphicsBuffer(GraphicsBuffer.Target.Structured, inputs.Length, 16);
                using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, inputs.Length, 8);
                input.SetData(inputs); offset.SetData(offsets ?? new int2[inputs.Length]);
                normal.SetData(normals ?? new float4[inputs.Length]);
                Shader.SetInt("_SamplingCount", inputs.Length);
                Shader.SetBuffer(kernel, "_SamplingInputs", input);
                bool inspectOnly = kernelName == "InspectBias" || kernelName == "InspectTransition"
                    || kernelName == "InspectScreenNormal" || kernelName == "InspectVSMStochasticSample"
                    || kernelName == "InspectVSMStochasticTexelOffset" || kernelName == "InspectSMRTSamples"
                    || kernelName == "InspectVSMStableDepth" || kernelName == "InspectVSMStableRasterGrid";
                if (depth != null)
                {
                    Shader.SetTexture(kernel, "_DepthTexture", depth);
                    Shader.SetInt("_CSMOutputWidth", depth.width);
                    Shader.SetInt("_CSMOutputHeight", depth.height);
                }
                if (!inspectOnly)
                {
                    Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", Metadata);
                    Shader.SetBuffer(kernel, "_VSMPageRequestFlags", RequestFlags);
                }
                if (kernelName != "MarkFootprints")
                {
                    Shader.SetBuffer(kernel, "_SamplingResults", output);
                    if (!inspectOnly)
                    {
                        Shader.SetBuffer(kernel, "_VSMPrototypePageTable", Table);
                        Shader.SetTexture(kernel, "_VSMPhysicalPagePool", m_PhysicalPool);
                        Shader.SetTexture(kernel, "_VSMPrototypeStaticPhysicalPage", m_Static);
                        Shader.SetTexture(kernel, "_VSMPrototypeDynamicPhysicalPage", m_Dynamic);
                    }
                    if (kernelName == "SampleTaps") Shader.SetBuffer(kernel, "_SamplingOffsets", offset);
                    else if (kernelName != "InspectTransition" && kernelName != "InspectVSMStochasticSample"
                        && kernelName != "InspectVSMStochasticTexelOffset")
                    {
                        Shader.SetBuffer(kernel, "_SamplingNormals", normal);
                        if (kernelName != "FilterFootprints" && kernelName != "InspectScreenNormal")
                            Shader.SetBuffer(kernel, "_VSMProjections", m_Projections);
                    }
                }
                Shader.Dispatch(kernel, (inputs.Length + 63) / 64, 1, 1);
                var result = new float2[inputs.Length];
                if (kernelName != "MarkFootprints") output.GetData(result);
                Metadata.GetData(MetadataData); RequestFlags.GetData(RequestData);
                return result;
            }

            internal void MarkScreen(Texture depth, Texture normal, int frame, bool resetAge, bool ue = false,
                Texture substrateClosureBuffer = null)
            {
                int clear = Shader.FindKernel(resetAge ? "VSMPrototypeResetReceiverFeedback" : "VSMPrototypeClearReceiverRequests");
                if (resetAge) Shader.SetBuffer(clear, "_VSMPrototypePageMetadata", Metadata);
                Shader.SetBuffer(clear, "_VSMPageRequestFlags", RequestFlags);
                Shader.SetBuffer(clear, "_VSMPagePressureRW", Pressure);
                Shader.Dispatch(clear, 1, 1, 1);
                int mark = Shader.FindKernel(ue ? "VSMMarkReceiverPagesUE" : "VSMMarkReceiverPages");
                if (ue)
                {
                    Shader.SetInt("_CSMOutputWidth", depth.width);
                    Shader.SetInt("_CSMOutputHeight", depth.height);
                    Shader.SetInt("_SubstrateClosureBufferEnabled", substrateClosureBuffer != null ? 1 : 0);
                    Shader.SetTexture(mark, "_SubstrateClosureBuffer",
                        substrateClosureBuffer ?? VividSubstrateMaterialFrameData.GetOrCreateDummyClosureBuffer());
                }
                Shader.SetBuffer(mark, "_VSMPagePressure", Pressure);
                Shader.SetInt("_CSMFrameIndex", frame);
                Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
                Shader.SetMatrix("_CSMInvViewProjMatrix", Matrix4x4.identity);
                Shader.SetBuffer(mark, "_VSMProjections", m_Projections);
                Shader.SetBuffer(mark, "_VSMPageRequestFlags", RequestFlags);
                Shader.SetTexture(mark, "_DepthTexture", depth);
                Shader.SetTexture(mark, "_GBuffer1", normal);
                // No physical pool or page-table binding: cold start must work.
                Shader.Dispatch(mark, ue ? (depth.width + 15) / 16 : 1, ue ? (depth.height + 15) / 16 : 1, 1);
                Metadata.GetData(MetadataData); RequestFlags.GetData(RequestData);
            }

            internal uint[] BuildAvailableLevelHints()
            {
                using var hints = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 12, sizeof(uint));
                int kernel = Shader.FindKernel("VSMBuildAvailableLevelHints");
                Shader.SetBuffer(kernel, "_VSMPossibleMappedLevelsRW", hints);
                Shader.SetBuffer(kernel, "_VSMPrototypePageTable", Table);
                Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", Metadata);
                Shader.SetBuffer(kernel, "_VSMProjections", m_Projections);
                Shader.Dispatch(kernel, 1, 1, 1);
                var result = new uint[12];
                hints.GetData(result);
                return result;
            }

            internal void Allocate()
            {
                int kernel = Shader.FindKernel("VSMPrototypeAllocatePages");
                Shader.SetBuffer(kernel, "_VSMPrototypeWritablePageTable", Table);
                Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", Metadata);
                Shader.SetBuffer(kernel, "_VSMPrototypePhysicalPageOwners", Owners);
                Shader.SetBuffer(kernel, "_VSMPrototypeAllocatorCounters", Counters);
                DispatchAllocation(Shader, kernel, Metadata, Pressure, RequestFlags);
                VirtualShadowMapPageTableTestData.ReadSlots(Table, TableData); Metadata.GetData(MetadataData); RequestFlags.GetData(RequestData); Owners.GetData(OwnerData);
            }

            internal float4 RunDiagnostic(float4 receiver, int mode, bool footprint = false,
                Matrix4x4? viewProjection = null, Vector3? receiverNormal = null, int screenSize = 8)
            {
                int kernel = Shader.FindKernel(footprint ? "InspectReceiverFootprint" : "InspectReceiverDiagnostics");
                BindBlueNoise(kernel);
                using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
                using var normal = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
                using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
                Vector3 n = receiverNormal ?? Vector3.forward;
                input.SetData(new[] { receiver }); normal.SetData(new[] { new float4(n.x, n.y, n.z, 0) });
                Shader.SetInt("_SamplingCount", 1);
                Shader.SetInt("_VSMReceiverDebugMode", mode);
                Shader.SetInt("_CSMOutputWidth", screenSize); Shader.SetInt("_CSMOutputHeight", screenSize);
                Shader.SetMatrix("_VSMReceiverViewProjection", viewProjection ?? Matrix4x4.identity);
                Shader.SetBuffer(kernel, "_SamplingInputs", input);
                Shader.SetBuffer(kernel, "_SamplingNormals", normal);
                Shader.SetBuffer(kernel, "_DiagnosticResults", output);
                Shader.SetBuffer(kernel, "_VSMProjections", m_Projections);
                if (!footprint)
                {
                    Shader.SetBuffer(kernel, "_VSMPrototypePageTable", Table);
                    Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", Metadata);
                    Shader.SetTexture(kernel, "_VSMPhysicalPagePool", m_PhysicalPool);
                        Shader.SetTexture(kernel, "_VSMPrototypeStaticPhysicalPage", m_Static);
                    Shader.SetTexture(kernel, "_VSMPrototypeDynamicPhysicalPage", m_Dynamic);
                }
                Shader.Dispatch(kernel, 1, 1, 1);
                var result = new float4[1]; output.GetData(result);
                Metadata.GetData(MetadataData); RequestFlags.GetData(RequestData);
                return result[0];
            }

            internal void RunScreenDiagnostic(Texture depth, Texture normal, Texture shadow,
                RenderTexture output, RenderTexture data, int mode)
            {
                int kernel = Shader.FindKernel("VSMReceiverDebug");
                Shader.SetBuffer(kernel, "_VSMPagePressure", Pressure);
                BindBlueNoise(kernel);
                Shader.SetInt("_VSMReceiverDebugMode", mode);
                Shader.SetInt("_CSMOutputWidth", depth.width); Shader.SetInt("_CSMOutputHeight", depth.height);
                Shader.SetMatrix("_CSMInvViewProjMatrix", ScreenInverse());
                Shader.SetMatrix("_VSMReceiverViewProjection", ScreenInverse().inverse);
                Shader.SetBuffer(kernel, "_VSMProjections", m_Projections);
                Shader.SetBuffer(kernel, "_VSMPrototypePageTable", Table);
                Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", Metadata);
                Shader.SetBuffer(kernel, "_VSMPageRequestFlags", RequestFlags);
                Shader.SetTexture(kernel, "_VSMPhysicalPagePool", m_PhysicalPool);
                        Shader.SetTexture(kernel, "_VSMPrototypeStaticPhysicalPage", m_Static);
                Shader.SetTexture(kernel, "_VSMPrototypeDynamicPhysicalPage", m_Dynamic);
                Shader.SetTexture(kernel, "_DepthTexture", depth);
                Shader.SetTexture(kernel, "_GBuffer1", normal);
                Shader.SetInt("_SubstrateClosureBufferEnabled", 0);
                Shader.SetTexture(kernel, "_SubstrateClosureBuffer",
                    VividSubstrateMaterialFrameData.GetOrCreateDummyClosureBuffer());
                Shader.SetTexture(kernel, "_VSMReceiverDebugShadow", shadow);
                Shader.SetTexture(kernel, "_VSMReceiverDebugOutput", output);
                Shader.SetTexture(kernel, "_VSMReceiverDebugData", data);
                Shader.Dispatch(kernel, (depth.width + 7) / 8, (depth.height + 7) / 8, 1);
            }

            internal float[] ResolveScreen(Texture depth, Texture normal, Texture substrateClosureBuffer, RenderTexture output)
            {
                int kernel = Shader.FindKernel("VSMShadowResolve");
                BindBlueNoise(kernel);
                Shader.SetInt("_CSMOutputWidth", depth.width);
                Shader.SetInt("_CSMOutputHeight", depth.height);
                Shader.SetInt("_SubstrateClosureBufferEnabled", substrateClosureBuffer != null ? 1 : 0);
                Shader.SetTexture(kernel, "_DepthTexture", depth);
                Shader.SetTexture(kernel, "_GBuffer1", normal);
                Shader.SetTexture(kernel, "_SubstrateClosureBuffer",
                    substrateClosureBuffer ?? VividSubstrateMaterialFrameData.GetOrCreateDummyClosureBuffer());
                Shader.SetTexture(kernel, "_VSMPhysicalPagePool", m_PhysicalPool);
                Shader.SetTexture(kernel, "_DirectionalShadowTexture", output);
                Shader.SetBuffer(kernel, "_VSMProjections", m_Projections);
                Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", Metadata);
                Shader.SetBuffer(kernel, "_VSMPagePressure", Pressure);
                Shader.SetBuffer(kernel, "_VSMPhysicalReceiverMasks", ReceiverMasks.Completed);
                Shader.SetBuffer(kernel, "_VSMPossibleMappedLevels", Table);
                Shader.Dispatch(kernel, (depth.width + 7) / 8, (depth.height + 7) / 8, 1);
                var req = AsyncGPUReadback.Request(output, 0, TextureFormat.RFloat);
                req.WaitForCompletion();
                Assert.That(req.hasError, Is.False);
                return req.GetData<float>().ToArray();
            }

            internal RenderTexture CreateSubstrateHeaderTexture(int width, int height, uint[] headers)
            {
                var rt = new RenderTexture(new RenderTextureDescriptor(width, height)
                {
                    graphicsFormat = GraphicsFormat.R32_UInt,
                    depthStencilFormat = GraphicsFormat.None,
                    enableRandomWrite = true,
                    msaaSamples = 1,
                    dimension = TextureDimension.Tex2DArray,
                    volumeDepth = 1,
                });
                Assert.That(rt.Create(), Is.True);
                using var uploadBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, headers.Length, sizeof(uint));
                uploadBuf.SetData(headers);
                int k = m_UploadShader.FindKernel("UploadTestSubstrateHeaders");
                m_UploadShader.SetInts("_TestSubstrateHeaderSize", width, height);
                m_UploadShader.SetBuffer(k, "_TestSubstrateHeaderData", uploadBuf);
                m_UploadShader.SetTexture(k, "_TestSubstrateHeaderTex", rt);
                m_UploadShader.Dispatch(k, (width + 7) / 8, (height + 7) / 8, 1);
                return rt;
            }

            public void Dispose()
            {
                ReceiverMasks.Dispose();
                Table.Dispose(); Metadata.Dispose(); Owners.Dispose(); Counters.Dispose(); m_Projections.Dispose();
                Pressure.Dispose(); RequestFlags.Dispose(); m_PageOffsets.Dispose();
                m_StaticUpload.Dispose(); m_DynamicUpload.Dispose();
                m_PhysicalPool.Release(); Object.DestroyImmediate(m_PhysicalPool);
                m_Static.Release(); m_Dynamic.Release();
                if (m_UploadShader != Shader) Object.DestroyImmediate(m_UploadShader);
                Object.DestroyImmediate(m_Static); Object.DestroyImmediate(m_Dynamic); Object.DestroyImmediate(Shader);
            }
        }

        [TestCase(2u, true)] // Completed empty pages remain usable.
        [TestCase(10u, true)]
        [TestCase(6u, false)] // Static dirty.
        [TestCase(32770u, false)] // Dynamic dirty.
        [TestCase(0u, false)]
        public void AvailableLevelHintsUseFinalizedMappingState(uint flags, bool possible)
        {
            using var fixture = new Fixture(allocator: true);
            for (int page = 4; page < 8; page++)
            {
                fixture.Map(page, page);
                fixture.MetadataData[page].x = flags;
            }
            fixture.Upload();
            Assert.That((fixture.BuildAvailableLevelHints()[0] & 2u) != 0, Is.EqualTo(possible));
            for (int page = 4; page < 8; page++) fixture.MetadataData[page].y = 0;
            fixture.Upload();
            Assert.That(fixture.BuildAvailableLevelHints()[0] & 2u, Is.Zero, "Stale slot ownership");
        }

        [Test]
        public void AvailableLevelHintsIncludeLevelSpecificNormalBiasAcrossPageBoundary()
        {
            using var fixture = new Fixture(allocator: true);
            for (int level = 0; level < 2; level++)
            {
                var projection = fixture.ProjectionData[level];
                projection.WorldToShadow.m03 = level == 0 ? 0 : 0.05f;
                fixture.ProjectionData[level] = projection;
            }
            fixture.Map(5, 1);
            fixture.Upload();
            Assert.That(fixture.BuildAvailableLevelHints()[0] & 2u, Is.Zero);
            fixture.ProjectionData[1].Parameters.y = 5;
            fixture.Upload();
            Assert.That(fixture.BuildAvailableLevelHints()[0] & 2u, Is.EqualTo(2u));
        }

        [Test]
        public void AvailableLevelHintsKeepUnknownProjection()
        {
            using var fixture = new Fixture(allocator: true);
            fixture.ProjectionData[1].WorldToShadow.m00 *= 1.1f;
            fixture.Upload();
            Assert.That(fixture.BuildAvailableLevelHints()[0] & 2u, Is.EqualTo(2u));
        }

        [Test]
        public void ReceiverMask_UncoveredTexelInCompletedEmptyPageIsUnavailable()
        {
            using var f = new Fixture();
            f.Map(0, 5);
            f.MetadataData[0].x |= 4096u | 8192u | 16384u | 65536u;
            f.Upload();
            f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
            var coverage = new uint2[16]; coverage[5] = new uint2(1, 0);
            f.ReceiverMasks.Completed.SetData(coverage);
            var result = f.Run("SampleTaps", new[]
            {
                new float4(.5f / 8, .5f / 8, .5f, 0),
                new float4(1.5f / 8, .5f / 8, .5f, 0),
            });
            Assert.That(result[0], Is.EqualTo(new float2(1, 1)));
            Assert.That(result[1].x, Is.Zero);
        }

        private static void DispatchAllocation(ComputeShader shader, int kernel, GraphicsBuffer metadata, GraphicsBuffer pressure, GraphicsBuffer requestFlags)
        {
            using var requests = new GraphicsBuffer(GraphicsBuffer.Target.Structured, (metadata.count + 31) / 32, 4);
            int prepare = shader.FindKernel("VSMPrototypePrepareAllocation");
            shader.SetBuffer(prepare, "_VSMPrototypePageMetadata", metadata);
            shader.SetBuffer(prepare, "_VSMPageRequestFlags", requestFlags);
            shader.SetBuffer(kernel, "_VSMPageRequestFlags", requestFlags);
            shader.SetBuffer(prepare, "_VSMAllocationRequests", requests);
            shader.Dispatch(prepare, (requests.count + 63) / 64, 1, 1);
            shader.SetBuffer(kernel, "_VSMAllocationRequests", requests);
            shader.SetBuffer(kernel, "_VSMPagePressureRW", pressure);
            shader.Dispatch(kernel, 1, 1, 1);
        }

        [TestCase(false, 11)]
        [TestCase(true, 0)]
        public void RequestFlags_ClearAndConsumePreserveResidentState(bool resetAge, int frame)
        {
            using var f = new Fixture(allocator: true);
            const uint known = (1u << 14) | (1u << 16);
            const uint dirtyDeferred = 4u | (1u << 15) | (1u << 17);
            f.Map(0, 0); f.Map(11, 1);
            f.MetadataData[0].x |= known | dirtyDeferred;
            f.MetadataData[0].w = 128u;
            f.MetadataData[11].z = 31;
            f.RequestData[0] = 3841u;
            var before = (uint4[])f.MetadataData.Clone();
            f.Upload();
            int clear = f.Shader.FindKernel(resetAge ? "VSMPrototypeResetReceiverFeedback" : "VSMPrototypeClearReceiverRequests");
            f.Shader.SetBuffer(clear, "_VSMPageRequestFlags", f.RequestFlags);
            f.Shader.SetBuffer(clear, "_VSMPagePressureRW", f.Pressure);
            if (resetAge) f.Shader.SetBuffer(clear, "_VSMPrototypePageMetadata", f.Metadata);
            f.Shader.Dispatch(clear, 1, 1, 1);
            f.RequestFlags.GetData(f.RequestData); f.Metadata.GetData(f.MetadataData);
            Assert.That(f.RequestData, Is.EqualTo(new uint[12]));
            for (int page = 0; page < before.Length; page++)
            {
                if (resetAge) before[page].z = 0u;
                Assert.That(f.MetadataData[page], Is.EqualTo(before[page]));
            }

            f.RequestData[0] = 513u;
            f.RequestData[5] = 1025u; // Nonresident demand still receives an age.
            f.RequestFlags.SetData(f.RequestData);
            f.Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
            using var bits = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            int prepare = f.Shader.FindKernel("VSMPrototypePrepareAllocation");
            f.Shader.SetBuffer(prepare, "_VSMPageRequestFlags", f.RequestFlags);
            f.Shader.SetBuffer(prepare, "_VSMPrototypePageMetadata", f.Metadata);
            f.Shader.SetBuffer(prepare, "_VSMAllocationRequests", bits);
            f.Shader.Dispatch(prepare, 1, 1, 1);
            f.Metadata.GetData(f.MetadataData);
            for (int page = 0; page < before.Length; page++)
            {
                before[page].w = before[page].x;
                if (page == 0 || page == 5) before[page].z = (uint)frame;
                Assert.That(f.MetadataData[page], Is.EqualTo(before[page]));
                Assert.That((f.MetadataData[page].x | f.MetadataData[page].w) & 3841u, Is.Zero);
            }
            var actualBits = new uint[1]; bits.GetData(actualBits);
            Assert.That(actualBits[0], Is.EqualTo((1u << 8) | (1u << 5)));
            var demand = (uint[])f.RequestData.Clone(); f.RequestFlags.GetData(f.RequestData);
            Assert.That(f.RequestData, Is.EqualTo(demand));
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void CurrentReceiverMarking_ColdStartAllocatesSameFrameAndClearsDepartedDemand(bool density, bool smrt)
        {
            using var f = new Fixture(allocator: true);
            var depth = new Texture2D(8, 8, TextureFormat.RFloat, false, true);
            var normal = new Texture2D(8, 8, TextureFormat.RGBAFloat, false, true);
            try
            {
                var depths = new float[64]; var normals = new Color[64];
                for (int i = 0; i < 64; i++) { depths[i] = .5f; normals[i] = new Color(.5f, .5f, 0, 0); }
                depth.SetPixelData(depths, 0); depth.Apply(); normal.SetPixels(normals); normal.Apply();
                f.Shader.SetVector("_VSMReceiverQuality", new Vector4(density ? 1 : 0, 1, .025f, 1));
                f.Shader.SetVector("_VSMSMRTParameters", smrt ? new Vector4(4, 8, 10, .05f) : Vector4.zero);
                f.Upload();
                f.MarkScreen(depth, normal, 0, true);
                int requested = 0;
                var roles = new uint[f.MetadataData.Length];
                for (int i = 0; i < roles.Length; i++) roles[i] = f.RequestData[i] & 3841u;
                for (int i = 0; i < f.MetadataData.Length; i++)
                    if ((f.RequestData[i] & 1) != 0) { requested++; Assert.That(f.MetadataData[i].z, Is.Zero); }
                Assert.That(requested, Is.GreaterThan(0));
                f.Allocate();
                var counters = new uint[4]; f.Counters.GetData(counters);
                Assert.That(counters[1], Is.EqualTo(requested));
                Assert.That(counters[2], Is.EqualTo(requested));
                Assert.That(counters[3], Is.Zero);
                // Allocation preserves demand for work/debug; the next marker starts from clear.
                f.MarkScreen(depth, normal, 1, false);
                for (int i = 0; i < roles.Length; i++) Assert.That(f.RequestData[i] & 3841u, Is.EqualTo(roles[i]));
                f.Allocate();
                f.Counters.GetData(counters);
                Assert.That(counters[1], Is.EqualTo(requested));
                Assert.That(counters[2], Is.Zero);
                for (int i = 0; i < depths.Length; i++) depths[i] = SystemInfo.usesReversedZBuffer ? 0 : 1;
                depth.SetPixelData(depths, 0); depth.Apply();
                f.MarkScreen(depth, normal, 2, false); f.Allocate();
                f.Counters.GetData(counters);
                Assert.That(counters[1], Is.Zero, "Sky must not retain last frame's demand.");
                for (int i = 0; i < f.MetadataData.Length; i++)
                    if (f.TableData[i] != 0) Assert.That(f.MetadataData[i].z, Is.EqualTo(1), "LRU age survives ordinary request clearing.");
            }
            finally { Object.DestroyImmediate(depth); Object.DestroyImmediate(normal); }
        }

        [Test]
        public void SMRT_BND1PhasesAdvanceAcross256FramesAndKeepProgressiveSupport()
        {
            using var f = new Fixture();
            var inputs = new float4[256 * 4];
            var rays = new float4[inputs.Length];
            foreach (int count in new[] { 2, 4, 5, 6, 7, 8 })
            {
                for (int frame = 0; frame < 256; frame++) for (int mode = 0; mode < 4; mode++)
                {
                    int i = frame * 4 + mode;
                    inputs[i] = new float4(19, 37, frame, mode);
                    rays[i] = new float4(frame % count, count, 0, 0);
                }
                var samples = f.Run("InspectSMRTSamples", inputs, normals: rays);
                var visited = new bool[4, 256];
                for (int frame = 0; frame < 256; frame++)
                {
                    int i = frame * 4;
                    for (int dim = 0; dim < 4; dim++)
                    {
                        float phase = samples[i + dim / 2][dim % 2];
                        Assert.That(phase, Is.InRange(0f, .99999994f));
                        int bin = Mathf.FloorToInt(phase * 256);
                        Assert.That(visited[dim, bin], Is.False, "Temporal sequence must not use the static 1SPP mask");
                        visited[dim, bin] = true;
                    }
                    float radiusSquared = math.lengthsq(samples[i + 2]);
                    Assert.That(radiusSquared, Is.InRange(0f, 1.000001f));
                    Assert.That(samples[i + 3].x, Is.InRange(-1f, 1f));
                    Assert.That(samples[i + 3].y, Is.InRange(-1f, 1f));
                }
                for (int i = 0; i < inputs.Length; i++) inputs[i].z += 256;
                var repeated = f.Run("InspectSMRTSamples", inputs, normals: rays);
                CollectionAssert.AreEqual(samples, repeated, "Full temporal sequence repeats at 256 frames");
            }
        }

        [Test]
        public void SMRT_OrderedDepthIntervalsMatchLinearScanAcrossPoolsAndBoundaries()
        {
            using var f = new Fixture();
            const int casesPerTexel = 128;
            var inputs = new float4[256 * casesPerTexel];
            var rays = new float4[inputs.Length];
            for (int pixel = 0; pixel < 256; pixel++)
            {
                int staticCount = pixel % 17, dynamicCount = pixel / 17;
                if (pixel == 255) staticCount = dynamicCount = 16;
                for (int layer = 0; layer < 16; layer++)
                {
                    if (layer < staticCount) f.StaticData[layer * 256 + pixel] = math.asuint(.99f - .041f * layer);
                    if (layer < dynamicCount) f.DynamicData[layer * 256 + pixel] = math.asuint(.973f - .043f * layer);
                }
                for (int c = 0; c < casesPerTexel; c++)
                {
                    int index = pixel * casesPerTexel + c;
                    uint raw = ((c & 1) == 0 ? f.StaticData : f.DynamicData)[(c / 8) * 256 + pixel];
                    float center = (math.asfloat(raw) - .07f) / .05f;
                    float enter = Mathf.Max(0, center + (c % 4 - 2) * .00001f);
                    inputs[index] = new float4(pixel % 16, pixel / 16, enter, enter + (c % 7) * .1f);
                    rays[index] = new float4(.07f, .05f, (c % 5) * .01f, 0);
                }
            }
            f.Upload();
            var results = f.Run("InspectSMRTDepthIntervals", inputs, normals: rays);
            int hits = 0;
            for (int i = 0; i < results.Length; i++)
            {
                Assert.That(results[i].y, Is.EqualTo(results[i].x), "Ordered interval " + i);
                if (results[i].x > 0) hits++;
            }
            Assert.That(hits, Is.GreaterThan(0).And.LessThan(results.Length));
        }

        [Test]
        public void SMRT_TraversesThinCellsWithoutBridgingEmptyDepthOrLockingCentralShadow()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 10, .5f));
            // A one-texel rod at x=4, t=2. It is an independent geometric slab:
            // a ray hits exactly when its x at t=2 lies in [4,5), at any y.
            for (int y = 0; y < 8; y++) SetSMRTDepth(f, 4, y, .3f);
            f.Upload();
            var inputs = new float4[400]; var rays = new float4[400]; var expected = new bool[400];
            for (int i = 0; i < inputs.Length; i++)
            {
                float x = 2.051f + (i % 20) * .18f, slope = -.6f + (i / 20) * .06f;
                inputs[i] = new float4(x / 8, .45f, .2f, 0);
                rays[i] = new float4(slope, 0, 3, 0);
                float hitX = x + slope * 2;
                expected[i] = hitX >= 4 && hitX < 5;
            }
            float2[] result = f.Run("TraceSMRTRays", inputs, normals: rays);
            for (int i = 0; i < result.Length; i++)
            {
                Assert.That(result[i].x, Is.EqualTo(1), "Complete ray " + i);
                Assert.That(result[i].y, Is.EqualTo(expected[i] ? 0 : 1), "Analytic rod " + i);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SMRT_HiddenSurfacesRemainIndependentAcrossEveryLayerAndCasterPool(bool dynamic)
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 4, .5f));
            var origins = new[] { new float4(3.5f / 8, 3.5f / 8, .2f, 0) };
            var rays = new[] { new float4(.5f, 0, 4, 0) };
            // The ray crosses texel x=4 during t=[1,3]. A hidden surface at
            // t=2 intersects; the foreground t>=6 surfaces do not. Empty x=5
            // at the parallel tail prevents a central hard-shadow shortcut.
            int slot = (int)f.TableData[1] - 1;
            int pixel = (slot / 4 * 4 + 3) * 16 + slot % 4 * 4;
            for (int hiddenLayer = 0; hiddenLayer < LegacyDepthLayerCount; hiddenLayer++)
            {
                Array.Clear(f.StaticData, 0, f.StaticData.Length);
                Array.Clear(f.DynamicData, 0, f.DynamicData.Length);
                uint[] pool = dynamic ? f.DynamicData : f.StaticData;
                for (int layer = 0; layer < hiddenLayer; layer++)
                    pool[layer * 256 + pixel] = math.asuint(.9f - .02f * layer);
                if (dynamic) f.StaticData[pixel] = math.asuint(.95f);
                pool[hiddenLayer * 256 + pixel] = math.asuint(.3f);
                f.Upload();
                Assert.That(f.Run("TraceSMRTRays", origins, normals: rays)[0], Is.EqualTo(new float2(1, 0)));
                // Move the hidden surface behind the receiver. The interval
                // between it and the foreground must remain empty, not solid.
                pool[hiddenLayer * 256 + pixel] = math.asuint(.1f);
                f.Upload();
                Assert.That(f.Run("TraceSMRTRays", origins, normals: rays)[0], Is.EqualTo(new float2(1, 1)));
            }
        }

        [Test]
        public void SMRT_DenseForegroundStackDoesNotDiscardTheArchOccluder()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 4, .5f));
            int slot = (int)f.TableData[1] - 1;
            int pixel = (slot / 4 * 4 + 3) * 16 + slot % 4 * 4;
            // A ray crosses this texel during t=[1,3]. The fifteen foreground
            // surfaces are farther along the light axis (t=8.4..14); only the
            // sixteenth, hidden surface at t=2 intersects the oblique ray.
            for (int layer = 0; layer < 15; layer++)
                f.StaticData[layer * 256 + pixel] = math.asuint(.9f - .02f * layer);
            f.StaticData[15 * 256 + pixel] = math.asuint(.3f);
            f.Upload();
            var origin = new[] { new float4(3.5f / 8, 3.5f / 8, .2f, 0) };
            var ray = new[] { new float4(.5f, 0, 4, 0) };
            Assert.That(f.Run("TraceSMRTRays", origin, normals: ray)[0], Is.EqualTo(new float2(1, 0)));
        }

        private static void SetSMRTDepth(Fixture f, int x, int y, float depth)
        {
            int slot = (int)f.TableData[y / 4 * 2 + x / 4] - 1;
            f.StaticData[(slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4] = math.asuint(depth);
        }

        [Test]
        public void SMRT_PageReuseTraversesShuffledPhysicalPagesInBothDirections()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            SetSMRTDepth(f, 2, 1, .4f); SetSMRTDepth(f, 5, 1, .4f); f.Upload();
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 5, 1));
            var origins = new[] { new float4(1.5f / 8, 1.5f / 8, .2f, 0), new float4(6.5f / 8, 1.5f / 8, .2f, 0) };
            var rays = new[] { new float4(1, 0, 5, .5f), new float4(-1, 0, 5, .5f) };
            var result = f.Run("TraceSMRTRays", origins, normals: rays);
            Assert.That(result[0], Is.EqualTo(new float2(1, 0)));
            Assert.That(result[1], Is.EqualTo(new float2(1, 0)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SMRT_PageReuseRejectsInvalidNextPage(bool reverse)
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 5, 1));
            int nextPage = reverse ? 0 : 1;
            var origin = new[] { new float4((reverse ? 6.5f : 1.5f) / 8, 1.5f / 8, .2f, 0) };
            var ray = new[] { new float4(reverse ? -1 : 1, 0, 5, .5f) };
            for (int fault = 0; fault < 3; fault++)
            {
                f.Map(nextPage, 11 - nextPage);
                if (fault == 0) f.TableData[nextPage] = 0;
                else if (fault == 1) f.MetadataData[nextPage].x |= 4;
                else f.MetadataData[nextPage].y++;
                f.Upload();
                Assert.That(f.Run("TraceSMRTRays", origin, normals: ray)[0].x, Is.Zero);
            }
        }

        [Test]
        public void SMRT_ParallelTailPreservesFarOccludersAndExhaustionIsUnavailable()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 4, 1, .5f));
            SetSMRTDepth(f, 4, 3, .8f); f.Upload(); // t=12, well beyond the bend at t=1.
            var inputs = new[] { new float4(3.75f / 8, 3.5f / 8, .2f, 0) };
            Assert.That(f.Run("TraceSMRTRays", inputs, normals: new[] { new float4(.5f, 0, 1, 0) })[0],
                Is.EqualTo(new float2(1, 0)));
            Assert.That(f.Run("TraceSMRTRays", inputs, normals: new[] { new float4(-10, 0, 10, 0) })[0].x,
                Is.Zero, "Out-of-map/budget failure cannot become a clear ray");
        }

        [TestCase(4, 0f)]
        [TestCase(8, 0.5f)]
        [TestCase(8, 1f)]
        public void SMRT_UEHistoryHonorsInvalidSamplesStrictBoundariesAndReceiverEndpoint(int steps, float offset)
        {
            using var f = new Fixture();
            var inputs = new float4[6];
            for (int mode = 0; mode < inputs.Length; mode++) inputs[mode] = new float4(mode, steps, offset, 0);
            float2[] values = f.Run("InspectSMRTTraceHistory", inputs);
            Assert.That(values[0], Is.EqualTo(new float2(-1, steps + 1)), "All invalid samples miss");
            Assert.That(values[1], Is.EqualTo(new float2(2, 1)), "First valid sample blocks immediately");
            Assert.That(values[2], Is.EqualTo(new float2(-1, steps + 1)), "Unoccluded ray visits endpoint");
            Assert.That(values[3], Is.EqualTo(new float2(2, 5)), "Invalid samples do not seed history");
            Assert.That(values[4], Is.EqualTo(new float2(-1, steps + 1)), "Depth equality is not a strict hit");
            Assert.That(values[5], Is.EqualTo(new float2(.3f, steps + 1)), "Receiver endpoint is explicitly sampled");
        }

        [Test]
        public void SMRT_UEPointFallbackConvertsIndependentDepthRangesAndRejectsDirtyPages()
        {
            using var f = new Fixture();
            var fine = f.ProjectionData[0];
            fine.WorldToShadow.m22 = .05f; fine.WorldToShadow.m23 = .2f;
            f.ProjectionData[0] = fine;
            var parent = f.ProjectionData[1];
            parent.WorldToShadow.m03 = .375f;
            parent.WorldToShadow.m22 = .1f; parent.WorldToShadow.m23 = .6f;
            f.ProjectionData[1] = parent;
            for (int page = 4; page < 8; page++) f.Map(page, 11 - page, .8f);
            var input = new[] { new float4(.5f, .5f, .2f, 0) };
            for (int dirty = 0; dirty < 2; dirty++)
            {
                if (dirty != 0) { f.Map(3, 8, .95f); f.MetadataData[3].x |= 4; }
                f.Upload();
                float2 value = f.Run("InspectSMRTClipmapSample", input)[0];
                Assert.That(value.x, Is.EqualTo(1));
                Assert.That(value.y, Is.EqualTo(.3f).Within(1e-6));
            }
            for (int page = 4; page < 8; page++) f.Map(page, 11 - page);
            f.Upload();
            Assert.That(f.Run("InspectSMRTClipmapSample", input)[0].y, Is.EqualTo(-.1f).Within(1e-6),
                "Valid empty coarse depth also needs inverse affine conversion");
        }

        [Test]
        public void SMRT_UEPointReadsOnlyMergedFrontAndAllInvalidRayMisses()
        {
            using var f = new Fixture();
            var input = new[] { new float4(.5f, .5f, .2f, 0) };
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 1, .5f));
            f.Upload();
            Assert.That(f.Run("TraceSMRTClipmaps", input)[0], Is.EqualTo(new float2(1, 1)));
            f.Map(3, 8, .8f, .6f);
            int pixel = (8 / 4 * 4) * 16 + 8 % 4 * 4;
            f.StaticData[pixel + 256] = math.asuint(.4f);
            f.DynamicData[pixel + 256] = math.asuint(.3f);
            f.Upload();
            float2 value = f.Run("InspectSMRTClipmapSample", input)[0];
            Assert.That(value.x, Is.EqualTo(1));
            Assert.That(value.y, Is.EqualTo(.8f).Within(1e-6));
        }

        [Test]
        public void SMRT_LegacyContinuationPreservesWorldRayAcrossScrolledAndRescaledClipmaps()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            for (int level = 0; level < 3; level++)
            {
                var p = f.ProjectionData[level];
                p.WorldToShadow = Matrix4x4.identity;
                p.WorldToShadow.m00 = p.WorldToShadow.m11 = 1f / (8 << level);
                p.WorldToShadow.m03 = level == 1 ? .375f : .5f;
                p.WorldToShadow.m13 = .5f;
                p.WorldToShadow.m22 = level == 1 ? .1f : .05f;
                p.WorldToShadow.m23 = level == 1 ? .4f : .2f;
                f.ProjectionData[level] = p;
            }
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 4, 6, .5f));
            // Receiver x=-2, dx/dt=.5. The true ray reaches x=.5 at t=5;
            // the former fine-level tail stopped diverging at t=2.827, x<0.
            for (int y = 0; y < 8; y++) for (int x = 3; x < 8; x++)
            {
                int slot = (int)f.TableData[4 + y / 4 * 2 + x / 4] - 1;
                f.StaticData[(slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4] = math.asuint(.9f);
            }
            f.Upload();
            var receiver = new[] { new float4(.25f, .5f, .2f, 0) };
            var ray = new[] { new float4(.5f, 0, 0, 0) };
            Assert.That(f.Run("TraceSMRTClipmapsLegacy", receiver, normals: ray)[0], Is.EqualTo(new float2(1, 0)));
        }

        [Test]
        public void SMRT_LegacyContinuationDoesNotRestartBehindItsSegmentAndRequestsPrimaryDependencies()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page, page >= 4 ? .55f : 0);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 4, 6, .5f));
            f.Upload();
            // Parent surface t=1 lies behind the first segment end (t=2.827).
            var receiver = new[] { new float4(.5f, .5f, .5f, 0) };
            Assert.That(f.Run("TraceSMRTClipmapsLegacy", receiver, normals: new[] { new float4(.2f, 0, 0, 0) })[0],
                Is.EqualTo(new float2(1, 1)));
            f.Run("ResolveReceivers", new[] { new float4(0, 0, 0, 0) });
            for (int page = 4; page < 12; page++)
                Assert.That(f.RequestData[page] & 512u, Is.Not.Zero, "Continuation depth is a primary dependency");
        }

        [TestCase(1, false)]
        [TestCase(67, false)]
        [TestCase(67, true)]
        public void SMRT_GroupProjectionPreparationMatchesDirectWithPartialGroups(int count, bool receiverMasks)
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page, .28f, .23f);
            f.Shader.SetInt("_VSMReceiverMaskEnabled", receiverMasks ? 1 : 0);
            var coverage = new uint2[16];
            for (int slot = 0; slot < coverage.Length; slot++) coverage[slot] = uint.MaxValue;
            f.ReceiverMasks.Completed.SetData(coverage);
            for (int level = 0; level < 3; level++)
            {
                var p = f.ProjectionData[level];
                p.WorldToShadow.m03 += .017f * level;
                p.WorldToShadow.m13 -= .013f * level;
                p.WorldToShadow.m22 = .75f / (1 << level);
                f.ProjectionData[level] = p;
            }
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 6, .5f));
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            var inputs = new float4[count];
            for (int i = 0; i < count; i++)
                inputs[i] = new float4(.48f + .01f * (i % 5), .49f, .2f, i % 3);
            for (int state = 0; state < 3; state++)
            {
                f.MetadataData[3].x = state == 1 ? 14u : 10u;
                f.TableData[3] = state == 2 ? 0u : 9u;
                f.Upload();
                CollectionAssert.AreEqual(f.Run("FilterSMRTFootprints", inputs),
                    f.Run("FilterSMRTFootprintsCached", inputs));
            }
        }

        [Test]
        public void SMRT_UETraceSkipsDirtySamplesWithoutRejectingTheWholeFootprint()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 4, 1, .5f));
            var input = new[] { new float4(.48f, .48f, .2f, 0) };
            for (int frame = 0; frame < 16; frame++)
            {
                f.Shader.SetInt("_CSMFrameIndex", frame);
                f.MetadataData[3].x = 10; f.Upload();
                Assert.That(f.Run("FilterSMRTFootprints", input)[0], Is.EqualTo(new float2(1, 1)), "Empty resident pages");
                f.MetadataData[3].x |= 4; f.Upload();
                Assert.That(f.Run("FilterSMRTFootprints", input)[0], Is.EqualTo(new float2(1, 1)), "Dirty points fall back to empty parent pages");
            }
        }

        [Test]
        public void SMRT_ResolveEntryUsesSoftOutputWithoutPCFOverwritingItsOutParameter()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            for (int y = 0; y < 8; y++) for (int x = 4; x < 8; x++) SetSMRTDepth(f, x, y, .205f);
            f.Upload();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            var receiver = new[] { new float4(.1f, .1f, -.3f, 0) };
            float point = f.Run("ResolveReceivers", receiver)[0].x;
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 4, 1, .5f));
            Assert.That(point, Is.Zero);
            float soft = f.Run("FilterSMRTFootprints", new[] { new float4(.51f, .51f, .2f, 0) })[0].y;
            Assert.That(soft, Is.Not.EqualTo(point));
            Assert.That(f.Run("ResolveReceivers", receiver)[0].x, Is.EqualTo(soft));
        }

        [Test]
        public void SMRT_MissingOriginPromotesToMappedParentAndPreservesRequests()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page, page >= 4 && page < 8 ? .8f : 0);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 4, 1, .5f));
            var receiver = new[] { new float4(0, 0, 0, 0) };
            f.MetadataData[3].x |= 4; f.Upload();
            Assert.That(f.Run("ResolveReceivers", receiver)[0].x, Is.Zero);
            var requested = new uint[12];
            for (int page = 0; page < 12; page++) requested[page] = f.RequestData[page] & 3841u;
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page, page >= 4 && page < 8 ? .8f : 0);
            Array.Clear(f.RequestData, 0, f.RequestData.Length);
            f.Upload(); f.Run("ResolveReceivers", receiver);
            for (int page = 0; page < 12; page++)
                Assert.That(f.RequestData[page] & 3841u, Is.EqualTo(requested[page]));
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page, .8f);
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 100, .5f)); f.Upload();
            Assert.That(f.Run("ResolveReceivers", receiver)[0].x, Is.Zero);
        }

        [Test]
        public void SMRT_BoundedGapFillDoesNotExtendAcrossEmptyDepth()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(4, 8, 10, .5f));
            SetSMRTDepth(f, 3, 3, .3f); SetSMRTDepth(f, 4, 3, .45f); f.Upload();
            var receiver = new[] { new float4(3.5f / 8, 3.5f / 8, .2f, 0) };
            var ray = new[] { new float4(.5f, 0, 4, 0) };
            Assert.That(f.Run("TraceSMRTRays", receiver, normals: ray)[0].y, Is.Zero);
            SetSMRTDepth(f, 4, 3, 0); f.Upload();
            Assert.That(f.Run("TraceSMRTRays", receiver, normals: ray)[0], Is.EqualTo(new float2(1, 1)));
        }

        [Test]
        public void SMRT_SlopedUnoccludedReceiverStaysLitWithOriginIntegrationAndOddRayCounts()
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            var projection = f.ProjectionData[0];
            projection.Parameters.x = .01f; projection.WorldToShadow.m22 = .05f;
            f.ProjectionData[0] = projection;
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            var input = new float4[128]; var bias = new float4[128];
            foreach (float gx in new[] { -.002f, 0, .002f }) foreach (float gy in new[] { -.002f, .002f })
            {
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                    SetSMRTDepth(f, x, y, .2f + (x - 3.5f) * gx + (y - 3.5f) * gy);
                for (int i = 0; i < input.Length; i++)
                {
                    float x = 3.6f + i % 16 * .05f, y = 3.6f + i / 16 * .1f;
                    input[i] = new float4(x / 8, y / 8, .2f + (x - 4) * gx + (y - 4) * gy, 0);
                    bias[i] = new float4(gx, gy, .0005f, 0);
                }
                f.Upload();
                for (int rays = 4; rays <= 8; rays++)
                {
                    f.Shader.SetVector("_VSMSMRTParameters", new Vector4(rays, 8, 2, Mathf.Tan(.25f * Mathf.Deg2Rad)));
                    var output = f.Run("FilterSMRTFootprints", input, normals: bias);
                    foreach (float2 sample in output) Assert.That(sample, Is.EqualTo(new float2(1, 1)));
                }
            }
        }

        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        [TestCase(7)]
        [TestCase(8)]
        public void SMRT_WaveUniformRegionsStopAtOneOrTwoRaysWithoutHistory(int maximum)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(maximum, 8, 1, .02f));
            f.Shader.SetVector("_VSMHistoryParameters", Vector4.zero);
            var inputs = new float4[77]; // Full and partial waves.
            for (int i = 0; i < inputs.Length; i++) inputs[i] = new float4(.5f, .5f, .2f, 0);
            for (int shadowed = 0; shadowed <= 1; shadowed++)
            {
                for (int page = 0; page < 12; page++) f.Map(page, 11 - page, shadowed == 1 ? .8f : 0);
                f.Upload();
                float expected = 1 - shadowed;
                f.Shader.SetVector("_SamplingAdaptive", new Vector4(1, 0, 0, 0));
                foreach (float2 sample in f.Run("FilterSMRTAdaptive", inputs))
                    Assert.That(sample, Is.EqualTo(new float2(expected, shadowed == 1 ? 2 : 1)));
                f.Shader.SetVector("_SamplingAdaptive", Vector4.zero);
                foreach (float2 sample in f.Run("FilterSMRTAdaptive", inputs))
                    Assert.That(sample, Is.EqualTo(new float2(expected, maximum)));
            }
        }

        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        [TestCase(7)]
        [TestCase(8)]
        public void SMRT_WaveMixedReceiversMatchFullBudgetAndMissingSamplesUseParents(int maximum)
        {
            using var f = new Fixture();
            for (int page = 0; page < 12; page++) f.Map(page, 11 - page);
            for (int y = 0; y < 8; y++) for (int x = 4; x < 8; x++) SetSMRTDepth(f, x, y, .8f);
            f.Upload();
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(maximum, 8, 1, .02f));
            var inputs = new float4[77];
            // Every wave starts mixed, independently of the noise phase.
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = new float4((i % 2 == 0 ? 3.5f : 4.5f) / 8, .5f, .2f, 0);
            f.Shader.SetVector("_SamplingAdaptive", Vector4.zero);
            float2[] reference = f.Run("FilterSMRTAdaptive", inputs);
            f.Shader.SetVector("_SamplingAdaptive", new Vector4(1, 0, 0, 0));
            CollectionAssert.AreEqual(reference, f.Run("FilterSMRTAdaptive", inputs));
            foreach (float2 sample in reference) Assert.That(sample.y, Is.EqualTo(maximum));
            // Missing samples may use the empty parents; both lanes remain valid.
            for (int i = 0; i < inputs.Length; i++)
                inputs[i] = new float4(i % 2 == 0 ? .25f : .5f, .5f, .2f, 0);
            f.TableData[3] = 0; f.Upload();
            float2[] missing = f.Run("FilterSMRTAdaptive", inputs);
            for (int i = 0; i < inputs.Length; i++)
                Assert.That(missing[i], Is.EqualTo(new float2(1, 1)));
        }

        [TestCase(4)]
        [TestCase(8)]
        public void SMRT_ProductionAdaptiveSettingControlsExitIndependentlyOfHistory(int maximum)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(maximum, 8, 1, .02f));
            f.Shader.SetVector("_SamplingAdaptive", new Vector4(0, 1, 0, 0));
            var inputs = new float4[77];
            for (int i = 0; i < inputs.Length; i++) inputs[i] = new float4(.5f, .5f, .2f, 0);
            for (int shadowed = 0; shadowed <= 1; shadowed++)
            {
                for (int page = 0; page < 12; page++) f.Map(page, 11 - page, shadowed == 1 ? .8f : 0);
                f.Upload();
                for (int adaptive = 0; adaptive <= 1; adaptive++)
                for (int history = 0; history <= 1; history++)
                {
                    f.Shader.SetVector("_VSMHistoryParameters", new Vector4(history, adaptive, 4, 0));
                    foreach (float2 sample in f.Run("FilterSMRTAdaptive", inputs))
                        Assert.That(sample, Is.EqualTo(new float2(1 - shadowed,
                            adaptive == 0 ? maximum : shadowed == 1 ? 2 : 1)));
                }
            }
        }

        [TestCase(4)]
        [TestCase(8)]
        public void SMRT_WavePolicyLatchesUnavailableLanesAndDoesNotExitOnLaterAllMiss(int maximum)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMSMRTParameters", new Vector4(maximum, 8, 1, .02f));
            var inputs = new float4[77];
            // Odd lanes miss first, fail on the second ray, then leave. The
            // remaining all-hit lanes must not incorrectly declare umbra.
            for (int i = 0; i < inputs.Length; i++) inputs[i] = new float4(i % 2, i % 2 == 0 ? -1 : 1, 0, 0);
            float2[] result = f.Run("InspectSMRTWavePolicy", inputs);
            for (int i = 0; i < inputs.Length; i++)
                Assert.That(result[i], Is.EqualTo(i % 2 == 0 ? new float2(0, maximum) : new float2(-1, 2)));
            for (int i = 0; i < inputs.Length; i++) inputs[i] = new float4(254 + i % 2, -1, 0, 0);
            result = f.Run("InspectSMRTWavePolicy", inputs);
            for (int i = 0; i < inputs.Length; i++)
                Assert.That(result[i], Is.EqualTo(new float2(i % 2 == 0 ? (float)(maximum - 1) / maximum : 1, maximum)));
        }

        [Test]
        public void SMRT_ProgressiveFirstRayCoversWholeDiskAndPowerOfTwoPrefixesStratify()
        {
            using var f = new Fixture();
            var inputs = new float4[256 * 8]; var rays = new float4[inputs.Length];
            for (int frame = 0; frame < 256; frame++) for (int ray = 0; ray < 8; ray++)
            {
                int i = frame * 8 + ray;
                inputs[i] = new float4(19, 37, frame, 2); rays[i] = new float4(ray, 8, 0, 0);
            }
            float2[] samples = f.Run("InspectSMRTSamples", inputs, normals: rays);
            var firstRayBins = new int[8];
            for (int frame = 0; frame < 256; frame++)
            {
                firstRayBins[Mathf.Min(7, Mathf.FloorToInt(math.lengthsq(samples[frame * 8]) * 8 + 1e-5f))]++;
                foreach (int count in new[] { 2, 4, 8 })
                {
                    var bins = new bool[count];
                    for (int ray = 0; ray < count; ray++)
                    {
                        int bin = Mathf.Min(count - 1, Mathf.FloorToInt(math.lengthsq(samples[frame * 8 + ray]) * count + 1e-5f));
                        Assert.That(bins[bin], Is.False); bins[bin] = true;
                    }
                }
            }
            foreach (int count in firstRayBins) Assert.That(count, Is.EqualTo(32));
        }

        [SetUp]
        public void RequireSupportedDevice()
            => Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        [TestCase(5)]
        [TestCase(6)]
        public void ReceiverDebugKernel_WritesRawDataAndSkyWithoutFeedback(int mode)
        {
            using var f = new Fixture(allocator: true);
            var depth = new Texture2D(8, 8, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            var normal = new Texture2D(8, 8, GraphicsFormat.R32G32B32A32_SFloat, TextureCreationFlags.None);
            var output = new RenderTexture(new RenderTextureDescriptor(8, 8)
            {
                graphicsFormat = GraphicsFormat.R8G8B8A8_UNorm, depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true, msaaSamples = 1,
            });
            var data = new RenderTexture(new RenderTextureDescriptor(8, 8)
            {
                graphicsFormat = GraphicsFormat.R32G32B32A32_SFloat, depthStencilFormat = GraphicsFormat.None,
                enableRandomWrite = true, msaaSamples = 1,
            });
            try
            {
                Assert.That(output.Create() && data.Create(), Is.True);
                var depths = new float[64]; var normals = new float4[64];
                for (int i = 0; i < 64; i++) { depths[i] = 0.25f; normals[i] = new float4(0.5f, 0.5f, 0, 0); }
                depths[0] = SystemInfo.usesReversedZBuffer ? 0 : 1;
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                normal.SetPixelData(normals, 0); normal.Apply(false, false);
                for (int i = 0; i < 12; i++) f.Map(i, i, 0.8f);
                f.Upload();
                var before = (uint4[])f.MetadataData.Clone();
                // Reuse the known 0.25 depth as the source-shadow value to test
                // comparison packing independently of the recomputed hard shadow.
                f.RunScreenDiagnostic(depth, normal, depth, output, data, mode);
                var rawReadback = AsyncGPUReadback.Request(data);
                rawReadback.WaitForCompletion();
                Assert.That(rawReadback.hasError, Is.False);
                var raw = rawReadback.GetData<float4>();
                Assert.That(raw[0], Is.EqualTo(new float4(-2)));
                float4 expected = mode switch
                {
                    3 => new float4(4, 4, 1, 1),
                    4 => new float4(1, 1, 1, 0),
                    5 => new float4(0, 0, 0.25f, 0.25f),
                    6 => new float4(-1),
                    _ => new float4(0, 0, -1, 0),
                };
                Assert.That(math.distance(raw[36], expected), Is.LessThan(1e-5f));
                var colorReadback = AsyncGPUReadback.Request(output);
                colorReadback.WaitForCompletion();
                Assert.That(colorReadback.hasError, Is.False);
                Assert.That(colorReadback.GetData<Color32>()[0], Is.EqualTo(new Color32(0, 0, 0, 255)));
                f.Metadata.GetData(f.MetadataData);
                Assert.That(f.MetadataData, Is.EqualTo(before));
            }
            finally
            {
                output.Release(); data.Release();
                Object.DestroyImmediate(output); Object.DestroyImmediate(data);
                Object.DestroyImmediate(depth); Object.DestroyImmediate(normal);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReceiverDiagnostics_MatchResolveAndDoNotWriteFeedback(bool pcf)
        {
            using var f = new Fixture();
            for (int i = 0; i < 12; i++) f.Map(i, i, 0.8f);
            f.Upload();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0, 0, 0));
            var receiver = new float4(0.625f, 0.625f, 0, 0);
            var before = (uint4[])f.MetadataData.Clone();
            float4 levels = f.RunDiagnostic(receiver, 0);
            Assert.That(levels.xyz, Is.EqualTo(new float3(0, 0, -1)));
            float4 work = f.RunDiagnostic(receiver, 4);
            Assert.That(work, Is.EqualTo(new float4(1, 1, 1, 0)));
            float4 status = f.RunDiagnostic(receiver, 5);
            Assert.That(status.x, Is.Zero);
            Assert.That(f.MetadataData, Is.EqualTo(before), "Diagnostic replay must not request pages or update timestamps.");
            float2[] reference = f.Run("ResolveReceivers", new[] { receiver }, normals: new[] { new float4(0, 0, 1, 0) });
            Assert.That(status.y, Is.EqualTo(reference[0].x));
        }

        [Test]
        public void ReceiverDiagnostics_ReportFallbackWithoutTransitionWork()
        {
            using var f = new Fixture();
            for (int i = 0; i < 12; i++) f.Map(i, i, 0.8f);
            for (int i = 0; i < 4; i++) f.MetadataData[i].x |= 4u;
            f.Upload();
            var receiver = new float4(0.625f, 0.625f, 0, 0);
            Assert.That(f.RunDiagnostic(receiver, 0).xyz, Is.EqualTo(new float3(0, 1, -1)));
            Assert.That(f.RunDiagnostic(receiver, 4), Is.EqualTo(new float4(1, 1, 1, 0)));
            Assert.That(f.RunDiagnostic(receiver, 5).x, Is.Zero);
            for (int i = 0; i < 4; i++) f.MetadataData[i].x &= ~4u;
            f.Upload();
            receiver.x = 1.75f;
            float4 levels = f.RunDiagnostic(receiver, 0);
            Assert.That(levels.xyz, Is.EqualTo(new float3(0, 0, -1)));
            Assert.That(levels.w, Is.Zero);
            Assert.That(f.RunDiagnostic(receiver, 4), Is.EqualTo(new float4(1, 1, 1, 0)));
        }

        [Test]
        public void ReceiverDiagnostics_DistinguishEmptyResidentAndAllMissing()
        {
            using var f = new Fixture();
            f.Upload();
            var receiver = new float4(0.625f, 0.625f, 0, 0);
            Assert.That(f.RunDiagnostic(receiver, 0).xyz, Is.EqualTo(new float3(0, -1, -1)));
            Assert.That(f.RunDiagnostic(receiver, 5).xy, Is.EqualTo(new float2(1, 1)));
            for (int i = 0; i < 4; i++) f.Map(i, i);
            f.Upload();
            Assert.That(f.RunDiagnostic(receiver, 0).xyz, Is.EqualTo(new float3(0, 0, -1)));
            Assert.That(f.RunDiagnostic(receiver, 5).xy, Is.EqualTo(new float2(0, 1)));
        }

        [Test]
        public void ReceiverFootprint_ScalesWithVirtualTexels()
        {
            using var f = new Fixture();
            f.Upload();
            Assert.That(f.RunDiagnostic(new float4(0, 0, 0, 0), 0, true).xy, Is.EqualTo(new float2(4, 4)));
            Assert.That(f.RunDiagnostic(new float4(0, 0, 0, 1), 0, true).xy, Is.EqualTo(new float2(8, 8)));
            Assert.That(f.RunDiagnostic(new float4(0, 0, 0, -1), 0, true).xy, Is.EqualTo(new float2(-1, -1)));
        }

        [TestCase(0, 0)]
        [TestCase(1.999f, 0)]
        [TestCase(2, 1)]
        [TestCase(3.999f, 1)]
        [TestCase(4, 2)]
        [TestCase(8, -1)]
        public void UEClipmapSelection_UsesDistanceFloorAndDoesNotClampToLast(float distance, int expected)
        {
            using var f = new Fixture();
            f.ProjectionData[0].SelectionSphere.w = -4; // UE absolute first level 0.
            f.Upload();
            var receiver = new float4(distance, 0, 0, 0);
            Assert.That(f.RunDiagnostic(receiver, 0).x, Is.EqualTo(expected));
            Assert.That(f.RunDiagnostic(receiver, 0, receiverNormal: Vector3.right).x, Is.EqualTo(expected));
        }

        [Test]
        public void UEClipmapSelection_DoesNotBlendOrFadeValidDepth()
        {
            using var f = new Fixture();
            for (int i = 0; i < 12; i++) f.Map(i, i, i < 4 ? .8f : 0);
            // The former distance fade and both transition controls are ignored.
            for (int i = 0; i < 3; i++) f.ProjectionData[i].Parameters.w = 1.8f;
            f.Upload();
            var receiver = new float4(1.75f, 0, 0, 0);
            var levels = f.RunDiagnostic(receiver, 0);
            Assert.That(levels, Is.EqualTo(new float4(0, 0, -1, 0)));
            Assert.That(f.RunDiagnostic(receiver, 5).y, Is.Zero);
            for (int i = 0; i < 4; i++) f.MetadataData[i].x |= 4;
            f.Upload();
            Assert.That(f.RunDiagnostic(receiver, 0), Is.EqualTo(new float4(0, 1, -1, 0)));
            Assert.That(f.RunDiagnostic(receiver, 5).y, Is.EqualTo(1));
        }

        [Test]
        public void UEClipmapDither_ParentChangePreservesWorldSpaceSupport()
        {
            using var f = new Fixture();
            f.Upload();
            f.Shader.SetVector("_VSMReceiverQuality", new Vector4(1, 1, 0, 0));
            var inputs = new[] { new float4(1.999f, 1, 0, 0), new float4(2, 1, 0, 0), new float4(2.001f, 1, 0, 0) };
            var result = f.Run("InspectUEClipmapDither", inputs);
            for (int i = 0; i < inputs.Length; i++)
            {
                // UE (0.5/resolution)*2*distance / exp2(level-bias).
                float expected = inputs[i].x * 2 / 8;
                Assert.That(result[i].x, Is.EqualTo(expected).Within(1e-6));
                Assert.That(result[i].y * 2, Is.EqualTo(result[i].x).Within(1e-6));
            }
        }

        [TestCase(0, 0)]
        public void DensityPolicy_CoverageTransitionDoesNotChangePreferredLevel(float coverage, float blend)
        {
            using var f = new Fixture();
            for (int i = 0; i < 12; i++) f.Map(i, i, i < 4 ? .8f : 0);
            f.Upload();
            f.Shader.SetVector("_VSMReceiverQuality", VirtualShadowMapReceiverQuality.BuildParameters(true, 4, 0, coverage));
            float4 levels = f.RunDiagnostic(new float4(4.5f, 0, 0, 0), 0);
            Assert.That(levels.xy, Is.EqualTo(new float2(0, 0)));
            Assert.That(levels.w, Is.EqualTo(blend).Within(1e-5));
            Assert.That(f.RunDiagnostic(new float4(4.5f, 0, 0, 0), 5).y, Is.EqualTo(blend).Within(1e-5));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DensityPolicy_FeedbackAndSamplingStartAtSameLevelAndKeepCoarseCoverage(bool pcf)
        {
            using var f = new Fixture();
            for (int i = 0; i < 12; i++) f.Map(i, i, 0.8f);
            for (int i = 4; i < 8; i++) f.MetadataData[i].x |= 4;
            f.Upload();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0, 0, 0));
            f.Shader.SetVector("_VSMReceiverQuality", VirtualShadowMapReceiverQuality.BuildParameters(true, 8, 0));
            Assert.That(f.RunDiagnostic(float4.zero, 0).xyz, Is.EqualTo(new float3(1, 2, -1)));
            float2[] result = f.Run("ResolveReceivers", new[] { float4.zero }, normals: new[] { new float4(0, 0, 1, 0) });
            Assert.That(result[0].x, Is.Zero);
            for (int i = 0; i < 4; i++) Assert.That(f.RequestData[i] & 1u, Is.Zero);
            Assert.That(Array.Exists(f.RequestData, x => (x & 256u) != 0), Is.True);
            bool requestedPreferred = false;
            for (int i = 4; i < 8; i++) requestedPreferred |= (f.RequestData[i] & 1u) != 0;
            Assert.That(requestedPreferred, Is.True);
        }

        [TestCase(1f, 0f, true)]
        [TestCase(-1f, 0f, false)]
        [TestCase(0f, 0f, true)]
        [TestCase(-.08f, 0f, true)]
        [TestCase(-.12f, 0f, false)]
        [TestCase(-.4f, 60f, true)]
        [TestCase(-.6f, 60f, false)]
        [TestCase(-1f, 180f, true)]
        public void UEReceiverMarking_BackfaceUsesSourceAngleAndNormalTolerance(
            float ndotl, float angularDiameter, bool expected)
        {
            using var f = new Fixture(allocator: true);
            var depth = new Texture2D(17, 3, TextureFormat.RFloat, false, true);
            var normal = new Texture2D(17, 3, TextureFormat.RGBAFloat, false, true);
            try
            {
                var depths = new float[51]; var normals = new Color[51];
                // N = +Z, L dot N is the supplied value; independently vary L.
                Vector3 lightDirection = new Vector3(Mathf.Sqrt(1 - ndotl * ndotl), 0, ndotl);
                for (int i = 0; i < depths.Length; i++) { depths[i] = .5f; normals[i] = new Color(.5f, .5f, 0, 0); }
                depth.SetPixelData(depths, 0); depth.Apply(); normal.SetPixels(normals); normal.Apply();
                f.Shader.SetVector("_VSMMarkingLight", VirtualShadowMapReceiverQuality.BuildMarkingLightParameters(
                    Quaternion.LookRotation(-lightDirection), angularDiameter));
                f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
                // Fixture leaves SMRT disabled: a large source still needs its correct angular tolerance.
                f.Upload();
                f.Shader.SetInt("_VSMCullBackfacingPixels", 0);
                f.MarkScreen(depth, normal, 0, true, ue: true);
                var baseline = (uint[])f.RequestData.Clone();
                var baselineMasks = new uint2[12]; f.ReceiverMasks.Requests.GetData(baselineMasks);
                Assert.That(Array.Exists(baseline, x => x != 0u), Is.True);
                Assert.That(Array.Exists(baselineMasks, x => math.any(x != 0u)), Is.True);
                f.Shader.SetInt("_VSMCullBackfacingPixels", 1);
                f.MarkScreen(depth, normal, 1, false, ue: true);
                var actualMasks = new uint2[12]; f.ReceiverMasks.Requests.GetData(actualMasks);
                Assert.That(f.RequestData, Is.EqualTo(expected ? baseline : new uint[12]));
                Assert.That(actualMasks, Is.EqualTo(expected ? baselineMasks : new uint2[12]));
                for (int i = 0; i < depths.Length; i++) depths[i] = SystemInfo.usesReversedZBuffer ? 0 : 1;
                depth.SetPixelData(depths, 0); depth.Apply();
                f.MarkScreen(depth, normal, 2, false, ue: true);
                f.ReceiverMasks.Requests.GetData(actualMasks);
                Assert.That(f.RequestData, Is.EqualTo(new uint[12]), "Sky clears previous demand.");
                Assert.That(actualMasks, Is.EqualTo(new uint2[12]));
            }
            finally { Object.DestroyImmediate(depth); Object.DestroyImmediate(normal); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UEReceiverMarking_MixedNormalsMatchDepthRemovalAcrossWaveAndViewportEdges(bool edgeOnly)
        {
            using var f = new Fixture(allocator: true);
            var depth = new Texture2D(17, 17, TextureFormat.RFloat, false, true);
            // Packed GBuffer format is renderable, but Unity cannot create it as
            // a CPU-writable Texture2D. Blit a float upload into the real format.
            var upload = new Texture2D(17, 17, TextureFormat.RGBAFloat, false, true);
            var normal = new RenderTexture(new RenderTextureDescriptor(17, 17)
            {
                graphicsFormat = GraphicsFormat.A2B10G10R10_UNormPack32,
                depthStencilFormat = GraphicsFormat.None, msaaSamples = 1,
            });
            try
            {
                Assert.That(normal.Create(), Is.True);
                var depths = new float[289]; var normals = new Color[289];
                var keep = new bool[289];
                for (int y = 0; y < 17; y++) for (int x = 0; x < 17; x++)
                {
                    int i = y * 17 + x;
                    keep[i] = edgeOnly ? (x == 16 && y == 16) : ((x / 2 + y / 2) % 3 != 0);
                    depths[i] = .5f;
                    // +Z and -Z. Both oct encodings are valid, including (0,0).
                    normals[i] = keep[i] ? new Color(.5f, .5f, 0, 0) : new Color(0, 0, 0, 0);
                }
                depth.SetPixelData(depths, 0); depth.Apply(); upload.SetPixels(normals); upload.Apply();
                Graphics.Blit(upload, normal);
                f.Shader.SetVector("_VSMMarkingLight", new Vector4(0, 0, 1, 0));
                f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
                f.Shader.SetInt("_VSMCullBackfacingPixels", 1);
                f.Upload();
                f.MarkScreen(depth, normal, 0, true, ue: true);
                var actual = (uint[])f.RequestData.Clone();
                var actualMasks = new uint2[12]; f.ReceiverMasks.Requests.GetData(actualMasks);
                Assert.That(Array.Exists(actual, x => x != 0u), Is.True, "Final strided pixel must be included.");
                for (int i = 0; i < depths.Length; i++)
                    if (!keep[i]) depths[i] = SystemInfo.usesReversedZBuffer ? 0 : 1;
                depth.SetPixelData(depths, 0); depth.Apply();
                f.Shader.SetInt("_VSMCullBackfacingPixels", 0);
                f.MarkScreen(depth, normal, 1, false, ue: true);
                var expectedMasks = new uint2[12]; f.ReceiverMasks.Requests.GetData(expectedMasks);
                Assert.That(actual, Is.EqualTo(f.RequestData));
                Assert.That(actualMasks, Is.EqualTo(expectedMasks));
            }
            finally
            {
                normal.Release(); Object.DestroyImmediate(normal);
                Object.DestroyImmediate(depth); Object.DestroyImmediate(upload);
            }
        }

        [TestCase(0, false, TestName = "EmptyHeader_BackfaceCulled")]
        [TestCase(1, false, TestName = "OpaqueSimpleHeader_BackfaceCulled")]
        [TestCase(2, true, TestName = "TwoSidedFoliageThinWalledSSS_BypassesBackfaceCull")]
        [TestCase(3, true, TestName = "BurleySubsurface_BypassesBackfaceCull")]
        [TestCase(4, true, TestName = "HairMode_BypassesBackfaceCull")]
        [TestCase(5, true, TestName = "DualNormalCoat_BypassesBackfaceCull")]
        public void UEReceiverMarking_BackfacingSubsurfaceFoliageAndHairBypassCullingWhileOpaqueStaysCulled(
            int materialCase, bool expectedMarked)
        {
            using var f = new Fixture(allocator: true);
            const int w = 17, h = 3;
            var depth = new Texture2D(w, h, TextureFormat.RFloat, false, true);
            var normal = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            RenderTexture substrate = null;
            try
            {
                var depths = new float[w * h];
                var normals = new Color[w * h];
                var headers = new uint[w * h];
                uint headerWord = materialCase switch
                {
                    1 => VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                    {
                        Mode = VividSubstratePixelMode.SingleSimple,
                        ClosureCount = 1u,
                        TopologyOp = VividSubstrateTopologyOp.None,
                        FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque,
                        PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount,
                        Flags = VividSubstrateHeaderFlags.None,
                        AbiVersion = VividSubstrateContract.AbiVersion,
                    }),
                    2 => VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                    {
                        Mode = VividSubstratePixelMode.SingleComplex,
                        ClosureCount = 1u,
                        TopologyOp = VividSubstrateTopologyOp.None,
                        FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Subsurface,
                        PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount + VividSubstrateContract.SubsurfaceExtUintCount,
                        Flags = VividSubstrateHeaderFlags.ThinWalled,
                        AbiVersion = VividSubstrateContract.AbiVersion,
                    }),
                    3 => VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                    {
                        Mode = VividSubstratePixelMode.SingleComplex,
                        ClosureCount = 1u,
                        TopologyOp = VividSubstrateTopologyOp.None,
                        FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Subsurface,
                        PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount + VividSubstrateContract.SubsurfaceExtUintCount,
                        Flags = VividSubstrateHeaderFlags.None,
                        AbiVersion = VividSubstrateContract.AbiVersion,
                    }),
                    4 => VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                    {
                        Mode = VividSubstratePixelMode.Hair,
                        ClosureCount = 1u,
                        TopologyOp = VividSubstrateTopologyOp.None,
                        FeatureMask = VividSubstrateFeatureMask.None,
                        PayloadUintCount = VividSubstrateContract.HairCoreUintCount,
                        Flags = VividSubstrateHeaderFlags.None,
                        AbiVersion = VividSubstrateContract.AbiVersion,
                    }),
                    5 => VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                    {
                        Mode = VividSubstratePixelMode.SingleComplex,
                        ClosureCount = 1u,
                        TopologyOp = VividSubstrateTopologyOp.None,
                        FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Coat | VividSubstrateFeatureMask.DualNormal,
                        PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount + VividSubstrateContract.CoatDualNormalExtUintCount,
                        Flags = VividSubstrateHeaderFlags.None,
                        AbiVersion = VividSubstrateContract.AbiVersion,
                    }),
                    _ => 0u,
                };
                for (int i = 0; i < depths.Length; i++)
                {
                    depths[i] = 0.5f;
                    normals[i] = new Color(0.5f, 0.5f, 0f, 0f); // +Z normal
                    headers[i] = headerWord;
                }
                depth.SetPixelData(depths, 0); depth.Apply();
                normal.SetPixels(normals); normal.Apply();
                substrate = f.CreateSubstrateHeaderTexture(w, h, headers);

                // Strictly backfacing: N = +Z, lightDir = -Z => N dot L = -1.
                f.Shader.SetVector("_VSMMarkingLight", new Vector4(0f, 0f, -1f, 0f));
                f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
                f.Upload();

                f.Shader.SetInt("_VSMCullBackfacingPixels", 0);
                f.MarkScreen(depth, normal, 0, true, ue: true, substrateClosureBuffer: substrate);
                var baseline = (uint[])f.RequestData.Clone();
                var baselineMasks = new uint2[12];
                f.ReceiverMasks.Requests.GetData(baselineMasks);
                Assert.That(Array.Exists(baseline, x => x != 0u), Is.True);
                Assert.That(Array.Exists(baselineMasks, x => math.any(x != 0u)), Is.True);

                f.Shader.SetInt("_VSMCullBackfacingPixels", 1);
                f.MarkScreen(depth, normal, 1, false, ue: true, substrateClosureBuffer: substrate);
                var actualMasks = new uint2[12];
                f.ReceiverMasks.Requests.GetData(actualMasks);
                Assert.That(f.RequestData, Is.EqualTo(expectedMarked ? baseline : new uint[12]));
                Assert.That(actualMasks, Is.EqualTo(expectedMarked ? baselineMasks : new uint2[12]));
            }
            finally
            {
                Object.DestroyImmediate(depth);
                Object.DestroyImmediate(normal);
                if (substrate != null) { substrate.Release(); Object.DestroyImmediate(substrate); }
            }
        }

        [Test]
        public void VSMShadowResolve_BacklitTwoSidedFoliageAvoidsSelfShadowingWhileKeepingUpperOccluderShadow()
        {
            if (!SystemInfo.usesReversedZBuffer)
                Assert.Ignore("Requires Reversed-Z directional VSM depth comparison.");

            using var f = new Fixture(allocator: true);
            const int size = 8;
            var depth = new Texture2D(size, size, TextureFormat.RFloat, false, true);
            var normal = new Texture2D(size, size, TextureFormat.RGBAFloat, false, true);
            RenderTexture substrate = null;
            var shadowOut = new RenderTexture(size, size, 0, GraphicsFormat.R16_SFloat)
            {
                enableRandomWrite = true,
                filterMode = FilterMode.Point,
            };
            try
            {
                Assert.That(shadowOut.Create(), Is.True);
                // World position from identity InvVP at depth=0.5 => (x, y, 0.5).
                // Projection worldToShadow has row2 = (0, 0, +1, 0.0), so light points +Z and receiver shadow z = 0.5.
                for (int i = 0; i < 3; i++)
                {
                    Matrix4x4 m = Matrix4x4.identity;
                    m.m00 = m.m11 = 0.1f / (1 << i);
                    m.m03 = m.m13 = 0.5f;
                    m.m23 = 0.0f;
                    f.ProjectionData[i] = new VirtualShadowMapProjection
                    {
                        WorldToShadow = m,
                        SelectionSphere = new Vector4(0f, 0f, 0f, -5f * (1 << i)),
                        Parameters = new Vector4(1 << i, 0f, 0.1f, 100f),
                    };
                }

                uint opaqueHeader = VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                {
                    Mode = VividSubstratePixelMode.SingleSimple,
                    ClosureCount = 1u,
                    TopologyOp = VividSubstrateTopologyOp.None,
                    FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque,
                    PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount,
                    Flags = VividSubstrateHeaderFlags.None,
                    AbiVersion = VividSubstrateContract.AbiVersion,
                });
                uint foliageHeader = VividSubstrateContract.PackPixelHeader(new VividSubstratePixelHeader
                {
                    Mode = VividSubstratePixelMode.SingleComplex,
                    ClosureCount = 1u,
                    TopologyOp = VividSubstrateTopologyOp.None,
                    FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Subsurface,
                    PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount + VividSubstrateContract.SubsurfaceExtUintCount,
                    Flags = VividSubstrateHeaderFlags.ThinWalled,
                    AbiVersion = VividSubstrateContract.AbiVersion,
                });

                var depths = new float[size * size];
                var normals = new Color[size * size];
                var headers = new uint[size * size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        int i = y * size + x;
                        depths[i] = 0.5f;
                        // Backlit normal = -Z (oct encoded as (0, 0)), while light is +Z => dot(N, L) = -1.
                        normals[i] = new Color(0f, 0f, 0f, 0f);
                        // Left half = opaque, right half = two-sided foliage.
                        headers[i] = x < size / 2 ? opaqueHeader : foliageHeader;
                    }
                depth.SetPixelData(depths, 0); depth.Apply();
                normal.SetPixels(normals); normal.Apply();
                substrate = f.CreateSubstrateHeaderTexture(size, size, headers);

                float[] DispatchResolve(float casterDepth)
                {
                    for (int page = 0; page < 12; page++)
                        f.Map(page, page, staticDepth: casterDepth, dynamicDepth: 0f);
                    f.Upload();

                    f.Shader.SetInt("_VSMPrototypeEnabled", 1);
                    f.Shader.SetInt("_VSMReceiverMaskEnabled", 0);
                    f.Shader.SetInt("_VSMAvailableLevelHintsEnabled", 0);
                    f.Shader.SetMatrix("_CSMInvViewProjMatrix", Matrix4x4.identity);
                    f.Shader.SetMatrix("_VSMReceiverViewProjection", Matrix4x4.identity);
                    f.Shader.SetVector("_VSMReceiverViewForward", new Vector4(0f, 0f, 1f, 0f));
                    // NormalBias scale = 0.05 (pushes backlit opaque -Z behind z=0.5 by ~0.032),
                    // ScreenRayLength = 0.08 (advances foliage +Z by 0.08 toward light without normal push-back).
                    f.Shader.SetVector("_VSMReceiverOffsetParameters", new Vector4(0.05f, 0f, 0.08f, 0f));
                    f.Shader.SetVector("_VSMReceiverParameters", Vector4.zero);
                    f.Shader.SetVector("_VSMSMRTParameters", Vector4.zero);
                    return f.ResolveScreen(depth, normal, substrate, shadowOut);
                }

                // Case 1: Caster at 0.56 (0.06m toward light from z=0.50).
                // Backlit opaque pushes -Z by ~0.032 (to ~0.468; +0.08 ray = 0.548 < 0.56) -> self-shadows (0.0).
                // Backlit two-sided foliage skips normal bias (stays at 0.50; +0.08 ray = 0.58 > 0.56) -> lit (1.0).
                float[] selfDepth = DispatchResolve(0.56f);
                Assert.That(selfDepth[4 * size + 2], Is.EqualTo(0f).Within(1e-3f), "Backlit opaque self-shadows when pushed behind its caster.");
                Assert.That(selfDepth[4 * size + 6], Is.EqualTo(1f).Within(1e-3f), "Backlit two-sided foliage clears thin-leaf self-shadowing.");

                // Case 2: Upper canopy occluder at depth 0.70 (0.20m > rayStartOffset 0.08 toward light).
                // Both opaque and backlit two-sided foliage must still receive the real upper-canopy shadow (0.0).
                float[] upperCanopy = DispatchResolve(0.70f);
                Assert.That(upperCanopy[4 * size + 2], Is.EqualTo(0f).Within(1e-3f));
                Assert.That(upperCanopy[4 * size + 6], Is.EqualTo(0f).Within(1e-3f), "Backlit two-sided foliage must still receive real upper-canopy shadows.");
            }
            finally
            {
                shadowOut.Release(); Object.DestroyImmediate(shadowOut);
                Object.DestroyImmediate(depth);
                Object.DestroyImmediate(normal);
                if (substrate != null) { substrate.Release(); Object.DestroyImmediate(substrate); }
            }
        }

        [TestCase(0, 0)]
        [TestCase(1, 0)]
        [TestCase(2, 2)]
        [TestCase(3, 2)]
        public void UEReceiverMarking_DilationRequestsPagesButOnlyPrimaryMarksOneCell(int phase, int level)
        {
            using var f = new Fixture();
            f.Shader.SetInt("_VSMReceiverMaskEnabled", 1);
            f.Upload();
            f.Run("MarkUEPageInputs", new[] { new float4(.5f, .5f, level, phase) });
            var masks = new uint2[12];
            f.ReceiverMasks.Requests.GetData(masks);
            for (int page = 0; page < 12; page++)
            {
                int local = page % 4;
                bool diagonal = (phase == 0 || phase == 3) ? local == 0 : local == 1 || local == 2;
                bool expected = page / 4 == level && (local == 3 || diagonal);
                uint flags = expected ? 513u : 0u;
                Assert.That(f.RequestData[page], Is.EqualTo(flags));
                Assert.That(masks[page], Is.EqualTo(page == level * 4 + 3 ? new uint2(1u, 0u) : uint2.zero));
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UEReceiverMarking_DoesNotExpandWorldRayOrRequestParentChain(bool smrt)
        {
            using var f = new Fixture();
            var input = new[] { new float4(.625f, .625f, 0, 0) };
            f.Shader.SetVector("_VSMSMRTParameters", smrt ? new Vector4(4, 8, 100, .5f) : Vector4.zero);
            f.Shader.SetBuffer(f.Shader.FindKernel("MarkUEReceiverInputs"), "_VSMPagePressure", f.Pressure);
            f.Upload();
            f.Run("MarkUEReceiverInputs", input);
            for (int page = 0; page < 12; page++)
                Assert.That(f.RequestData[page], Is.EqualTo(page == 3 ? 513u : 0u));
        }

        [TestCase(3)]
        [TestCase(4)]
        public void Taps_CrossAllEdgesAndCornersWithoutPhysicalAtlasAdjacency(int center)
        {
            using var f = new Fixture();
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page], page % 2 == 0 ? 0.8f : 0.2f,
                page >= 2 ? 0.9f : 0);
            f.Upload();
            var inputs = new float4[9]; var offsets = new int2[9];
            for (int y = -1, i = 0; y <= 1; y++) for (int x = -1; x <= 1; x++, i++)
            { inputs[i] = new float4((center + 0.5f) / 8, (center + 0.5f) / 8, 0.5f, 0); offsets[i] = new int2(x, y); }
            float2[] result = f.Run("SampleTaps", inputs, offsets);
            for (int i = 0; i < 9; i++)
            {
                int page = (center + offsets[i].y) / 4 * 2 + (center + offsets[i].x) / 4;
                Assert.That(result[i].x, Is.EqualTo(1));
                Assert.That(result[i].y, Is.EqualTo(page == 1 ? 1 : 0));
            }
        }

        [Test]
        public void Taps_RejectOutOfMapAndDirtyPagesButAcceptCompletedEmptyPages()
        {
            using var f = new Fixture();
            f.Map(0, 9); f.Map(1, 2); f.MetadataData[1].x |= 4;
            f.Upload();
            var input = new[] { new float4(0, 0.1f, 0.5f, 0), new float4(1, 0.1f, 0.5f, 0),
                new float4(0.1f, 0.1f, 0.5f, 0), new float4(0.6f, 0.1f, 0.5f, 0),
                new float4(0.1f, 0.6f, 0.5f, 0) };
            var offsets = new[] { new int2(-1, 0), int2.zero, int2.zero, int2.zero, int2.zero };
            float2[] result = f.Run("SampleTaps", input, offsets);
            for (int i = 0; i < result.Length; i++)
                Assert.That(result[i], Is.EqualTo(new float2(i == 2 ? 1 : 0, 1)));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void CurrentFrame_CoalescedRequestsPreservePerPageRolesAndAge(int pattern)
        {
            using var f = new Fixture();
            const int count = 193;
            int frame = pattern == 0 ? 0 : 17;
            var inputs = new float4[count]; var halos = new float4[count];
            var expected = new uint4[12];
            var expectedRequests = new uint[12];
            for (int page = 0; page < 12; page++)
            {
                expected[page] = new uint4(10u, (uint)(page + 1), (uint)(page % 2 == 0 ? 0 : 19), 64u);
                f.MetadataData[page] = expected[page];
            }
            for (int i = 0; i < count; i++)
            {
                int lane = i % 64;
                int level = pattern == 2 ? (i / 7) % 3 : (i / 64) % 3;
                uint role = lane % 3 == 0 ? 512u : lane % 3 == 1 ? 1024u : 2048u;
                float x = lane < 32 ? .125f : .625f, y = i % 5 == 0 ? .625f : .125f;
                int halo = pattern == 1 && lane == 0 ? 7 : pattern == 2 ? lane % 5 : 0;
                // Inactive first lanes, partial waves, mixed LODs, map boundaries,
                // and long halos must preserve each page's exact role union.
                bool active = lane % 11 != 0 || pattern == 1;
                if (pattern == 2 && lane % 13 == 0) x = lane % 2 == 0 ? 1f : -.01f;
                inputs[i] = new float4(x, y, level, role); halos[i] = new float4(halo, active ? 1 : 0, 0, 0);
                if (!active || x < 0 || x >= 1) continue;
                int tx = Mathf.FloorToInt(x * 8), ty = Mathf.FloorToInt(y * 8);
                for (int py = Mathf.Max(0, ty - halo) / 4; py <= Mathf.Min(7, ty + halo) / 4; py++)
                for (int px = Mathf.Max(0, tx - halo) / 4; px <= Mathf.Min(7, tx + halo) / 4; px++)
                {
                    int page = level * 4 + py * 2 + px;
                    expectedRequests[page] |= 1u | role | (level == 2 ? 256u : 0u);
                }
            }
            f.Upload();
            using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
            using var haloInput = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
            input.SetData(inputs); haloInput.SetData(halos);
            int kernel = f.Shader.FindKernel("MarkCoalescedFootprints");
            f.Shader.SetInt("_SamplingCount", count); f.Shader.SetInt("_CSMFrameIndex", frame);
            f.Shader.SetBuffer(kernel, "_SamplingInputs", input);
            f.Shader.SetBuffer(kernel, "_SamplingNormals", haloInput);
            f.Shader.SetBuffer(kernel, "_VSMPageRequestFlags", f.RequestFlags);
            f.Shader.Dispatch(kernel, (count + 63) / 64, 1, 1);
            f.Metadata.GetData(f.MetadataData);
            Assert.That(f.MetadataData, Is.EqualTo(expected));
            f.RequestFlags.GetData(f.RequestData);
            Assert.That(f.RequestData, Is.EqualTo(expectedRequests));
        }

        [TestCase(0)] // Disjoint pages: roles must not leak across the union.
        [TestCase(1)] // Coincident footprints.
        [TestCase(2)] // A contains B.
        [TestCase(3)] // B contains A.
        [TestCase(4)] // Invalid A still permits B.
        [TestCase(5)] // Invalid B still permits A.
        [TestCase(6)] // Clipped halos at opposite edges.
        [TestCase(7)] // Divergent levels, roles and partial waves.
        public void MarkingFootprintUnion_PreservesExactPagesAndRoles(int pattern)
        {
            using var f = new Fixture();
            int count = pattern == 7 ? 193 : 1;
            var pairs = new float4[count * 2]; var levels = new float4[count];
            var expected = new uint[12];
            for (int i = 0; i < count; i++)
            {
                int level = pattern == 7 ? i % 3 : 2;
                float4 a = new(.125f, .125f, 512, pattern == 2 ? 7 : 0);
                float4 b = new(pattern == 1 ? .125f : .625f, .125f, 1024, pattern == 3 ? 7 : 0);
                if (pattern == 4) a.x = -0.01f;
                if (pattern == 5) b.x = 1f;
                if (pattern == 6) { a.xy = 0; a.w = 1; b.xy = .999f; b.w = 1; }
                if (pattern == 7) { a.w = i % 5; b.x = i % 11 == 0 ? 1 : .625f; b.w = i % 3; }
                pairs[i * 2] = a; pairs[i * 2 + 1] = b; levels[i].z = level;
                // Independent CPU union of the two clipped rectangles.
                for (int j = 0; j < 2; j++)
                {
                    float4 p = pairs[i * 2 + j];
                    if (p.x < 0 || p.x >= 1 || p.y < 0 || p.y >= 1) continue;
                    int tx = Mathf.FloorToInt(p.x * 8), ty = Mathf.FloorToInt(p.y * 8), halo = (int)p.w;
                    for (int y = Mathf.Max(0, ty - halo) / 4; y <= Mathf.Min(7, ty + halo) / 4; y++)
                    for (int x = Mathf.Max(0, tx - halo) / 4; x <= Mathf.Min(7, tx + halo) / 4; x++)
                        expected[level * 4 + y * 2 + x] |= 1u | (uint)p.z | (level == 2 ? 256u : 0u);
                }
            }
            using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pairs.Length, 16);
            using var normal = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
            input.SetData(pairs); normal.SetData(levels);
            int kernel = f.Shader.FindKernel("MarkFootprintPairs");
            f.Shader.SetInt("_SamplingCount", count);
            f.Shader.SetBuffer(kernel, "_SamplingInputs", input);
            f.Shader.SetBuffer(kernel, "_SamplingNormals", normal);
            f.Shader.SetBuffer(kernel, "_VSMPageRequestFlags", f.RequestFlags);
            f.RequestFlags.SetData(new uint[12]);
            f.Shader.Dispatch(kernel, (count + 63) / 64, 1, 1);
            f.RequestFlags.GetData(f.RequestData);
            Assert.That(f.RequestData, Is.EqualTo(expected));
        }

        [Test]
        public void ResolveOnly_DoesNotChangeRequestFlags()
        {
            using var f = new Fixture();
            f.Map(3, 0, .8f);
            for (int i = 0; i < 12; i++) f.RequestData[i] = i % 2 == 0 ? 513u : 3073u;
            var before = (uint[])f.RequestData.Clone();
            f.Upload();
            Assert.That(f.Run("ResolveOnlyReceivers", new[] { float4.zero })[0].x, Is.Zero);
            Assert.That(f.RequestData, Is.EqualTo(before));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MissingFine_ReprojectsWorldPositionDepthAndLevelBias(bool normalBias)
        {
            using var f = new Fixture();
            var projection = f.ProjectionData[2];
            projection.WorldToShadow.m03 = normalBias ? 0.45f : 0.25f;
            projection.WorldToShadow.m13 = 0.25f;
            projection.WorldToShadow.m23 = 0.25f;
            projection.Parameters.y = normalBias ? 1 : 0;
            f.ProjectionData[2] = projection;
            f.Map(normalBias ? 9 : 8, 7, 0.4f);
            f.Upload();
            float2[] result = f.Run("ResolveReceivers", new[] { float4.zero },
                normals: new[] { normalBias ? new float4(1, 0, 0, 0) : float4.zero });
            Assert.That(result[0].x, Is.Zero);
            // Fine demand survives fallback, and the coarsest footprint is prioritized.
            Assert.That(f.RequestData[3] & 1, Is.EqualTo(1));
            Assert.That(f.RequestData[normalBias ? 9 : 8] & 257, Is.EqualTo(257));
        }

        [TestCase(false, 0f)]
        [TestCase(true, 0f)]
        public void UESelection_DoesNotBlendAvailableCoarseSamples(bool coarseAvailable, float expected)
        {
            using var f = new Fixture();
            f.Map(3, 9, 0.8f);
            if (coarseAvailable) f.Map(7, 2); // A completed empty coarse page is legitimately lit.
            f.Upload();
            float2[] result = f.Run("ResolveReceivers", new[] { new float4(1.75f, 0, 0, 0) });
            Assert.That(result[0].x, Is.EqualTo(expected).Within(0.0001));
        }

        [TestCase(false, 1f)]
        [TestCase(true, 0f)]
        public void EmptyFine_IsValidButDirtyFineMustFallBack(bool dirty, float expected)
        {
            using var f = new Fixture();
            f.Map(3, 9); f.Map(7, 2, 0.8f);
            if (dirty) f.MetadataData[3].x |= 4;
            f.Upload();
            Assert.That(f.Run("ResolveReceivers", new[] { float4.zero })[0].x, Is.EqualTo(expected));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void MissingAll_UsesLitTerminalAndRequestsWholeChainEvenDuringBootstrap(int enabled)
        {
            using var f = new Fixture();
            f.Shader.SetInt("_VSMPrototypeEnabled", enabled);
            f.Upload();
            Assert.That(f.Run("ResolveReceivers", new[] { float4.zero })[0].x, Is.EqualTo(1));
            for (int page = 0; page < 12; page++)
            {
                Assert.That(f.RequestData[page], Is.EqualTo(page >= 8 ? 257u : page < 4 ? 513u : 2049u));
                Assert.That(f.MetadataData[page].z, Is.Zero, "Marking must not update age.");
            }
        }

        [Test]
        public void Footprint_ClipsAtMapBoundaryInsteadOfWrappingRequests()
        {
            using var f = new Fixture();
            f.Upload();
            f.Run("MarkFootprints", new[] { new float4(0, 0, 0, 2), new float4(1, 0, 0, 0) });
            for (int page = 0; page < 12; page++)
                Assert.That(f.RequestData[page], Is.EqualTo(page == 8 ? 257u : 0u));
        }

        [Test]
        public void Feedback_SharedPageRetainsPrimaryAndTransitionDemand()
        {
            using var f = new Fixture();
            f.Upload();
            f.Run("MarkFootprints", new[] { new float4(.5f, .5f, 512, 0), new float4(.5f, .5f, 1024, 0) });
            for (int page = 0; page < 4; page++)
                Assert.That(f.RequestData[page], Is.EqualTo(1537u));
        }

        [Test]
        public void Allocator_CoarseDemandDisplacesRequestedDetailWithoutLosingOverflowAccounting()
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 2);
            f.Map(0, 0); f.Map(1, 1);
            for (int frame = 7; frame < 10; frame++)
            {
                f.RequestData[0] |= 1; f.MetadataData[0].z = (uint)frame;
                f.RequestData[1] |= 1; f.MetadataData[1].z = (uint)frame;
                f.RequestData[11] |= 257; f.MetadataData[11].z = (uint)frame;
                f.Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
                f.Upload(); f.Allocate();
                Assert.That(f.TableData[11], Is.EqualTo(1));
                Assert.That(f.TableData[0], Is.Zero);
                Assert.That(f.TableData[1], Is.EqualTo(2));
                var counters = new uint[4]; f.Counters.GetData(counters);
                Assert.That(counters, Is.EqualTo(new uint[] { 2, 3, frame == 7 ? 1u : 0u, 1 }));
                Assert.That((f.MetadataData[0].w | f.RequestData[0]) & 129, Is.EqualTo(129));
                Assert.That(f.MetadataData[11].x & 257, Is.Zero);
            }
        }

        [Test]
        public void Allocator_IntermediateCoverageRecoversFromFineSaturationAndStaysResident()
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 4);
            for (int page = 0; page < 4; page++) f.Map(page, page);
            for (int frame = 7; frame < 10; frame++)
            {
                for (int page = 0; page < 12; page++)
                {
                    if (page >= 6 && page != 11) continue;
                    f.RequestData[page] |= page == 11 ? 257u : 1u;
                    f.MetadataData[page].z = (uint)frame;
                }
                f.Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
                f.Upload(); f.Allocate();
                Assert.That(f.TableData[11], Is.Not.Zero);
                Assert.That(f.TableData[4], Is.Not.Zero);
                Assert.That(f.TableData[5], Is.Not.Zero);
                Assert.That(f.TableData[3], Is.EqualTo(4));
                for (int page = 0; page < 3; page++)
                {
                    Assert.That(f.TableData[page], Is.Zero);
                    Assert.That((f.MetadataData[page].w | f.RequestData[page]) & 129u, Is.EqualTo(129u));
                }
                var counters = new uint[4]; f.Counters.GetData(counters);
                Assert.That(counters, Is.EqualTo(new uint[] { 4, 7, frame == 7 ? 3u : 0u, 3 }));
            }
        }

        [Test]
        public void Allocator_ColdPoolFillsIntermediateCoverageBeforeFineDetail()
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 4);
            for (int page = 0; page < 6; page++) f.RequestData[page] = 1;
            f.RequestData[11] = 257;
            f.Upload(); f.Allocate();
            Assert.That(f.TableData[11], Is.EqualTo(1));
            Assert.That(f.TableData[4], Is.EqualTo(2));
            Assert.That(f.TableData[5], Is.EqualTo(3));
            Assert.That(f.TableData[0], Is.EqualTo(4));
            var counters = new uint[4]; f.Counters.GetData(counters);
            Assert.That(counters, Is.EqualTo(new uint[] { 4, 7, 4, 3 }));
        }

        [Test]
        public void Allocator_CoarseOversubscriptionRemainsBoundedAndReportsEveryMiss()
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 2);
            f.RequestData[0] = 1;
            for (int page = 8; page < 12; page++) f.RequestData[page] = 257;
            f.Upload(); f.Allocate();
            Assert.That(f.TableData[8], Is.EqualTo(1));
            Assert.That(f.TableData[9], Is.EqualTo(2));
            Assert.That(f.TableData[0] | f.TableData[10] | f.TableData[11], Is.Zero);
            var counters = new uint[4]; f.Counters.GetData(counters);
            Assert.That(counters, Is.EqualTo(new uint[] { 2, 5, 2, 3 }));
        }

        [Test]
        public void FeedbackReset_DropsOldPriorityWithoutDiscardingCompletedDepth()
        {
            using var f = new Fixture(allocator: true);
            f.Map(11, 3); f.RequestData[11] |= 3841;
            f.Upload();
            int kernel = f.Shader.FindKernel("VSMPrototypeResetReceiverFeedback");
            f.Shader.SetBuffer(kernel, "_VSMPagePressureRW", f.Pressure);
            f.Shader.SetBuffer(kernel, "_VSMPageRequestFlags", f.RequestFlags);
            f.Shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", f.Metadata);
            f.Shader.Dispatch(kernel, 1, 1, 1);
            f.Metadata.GetData(f.MetadataData);
            Assert.That(f.MetadataData[11].x, Is.EqualTo(10));
            Assert.That(f.MetadataData[11].y, Is.EqualTo(4));
            Assert.That(f.MetadataData[11].z, Is.Zero);
            f.RequestFlags.GetData(f.RequestData);
            Assert.That(f.RequestData, Is.EqualTo(new uint[12]));
        }

        [TestCase(0)]
        [TestCase(7)]
        public void Allocator_ColdPoolPrioritizesRolesAboveClipmapLevel(int frame)
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 4);
            f.Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
            f.RequestData[0] = 513;
            f.RequestData[1] = 1025;
            f.RequestData[2] = 1537; // Shared primary/transition: primary wins.
            f.RequestData[4] = 1;
            f.RequestData[5] = 3073;
            f.RequestData[11] = 3841; // Terminal always wins.
            f.Upload(); f.Allocate();
            Assert.That(f.TableData[11], Is.EqualTo(1));
            Assert.That(f.TableData[0], Is.EqualTo(3));
            Assert.That(f.TableData[2], Is.EqualTo(4));
            Assert.That(f.TableData[5], Is.EqualTo(2));
            Assert.That(f.TableData[1] | f.TableData[4], Is.Zero);
            var counters = new uint[4]; f.Counters.GetData(counters);
            Assert.That(counters, Is.EqualTo(new uint[] { 4, 6, 4, 2 }));
            foreach (uint4 metadata in f.MetadataData) Assert.That(metadata.x & 3841u, Is.Zero);
            Assert.That((f.MetadataData[2].w | f.RequestData[2]) & 1537u, Is.EqualTo(1537u));
        }

        [Test]
        public void Allocator_PrimaryReclaimsFallbackBeforeTransitionAndRemainsStable()
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 4);
            f.Map(4, 0); f.Map(5, 1); f.Map(6, 2); f.Map(11, 3);
            int[] pages = { 0, 4, 5, 6, 11 };
            uint[] roles = { 513, 513, 1025, 1, 257 };
            for (int frame = 7; frame < 10; frame++)
            {
                for (int i = 0; i < pages.Length; i++)
                {
                    f.RequestData[pages[i]] |= roles[i];
                    f.MetadataData[pages[i]].z = (uint)frame;
                }
                f.Shader.SetInt("_VSMPrototypeFeedbackFrameIndex", frame);
                f.Upload(); f.Allocate();
                Assert.That(f.TableData[0], Is.EqualTo(3));
                Assert.That(f.TableData[4], Is.EqualTo(1));
                Assert.That(f.TableData[5], Is.EqualTo(2));
                Assert.That(f.TableData[11], Is.EqualTo(4));
                Assert.That(f.TableData[6], Is.Zero);
                var counters = new uint[4]; f.Counters.GetData(counters);
                Assert.That(counters, Is.EqualTo(new uint[] { 4, 5, frame == 7 ? 1u : 0u, 1 }));
                Assert.That((f.MetadataData[6].w | f.RequestData[6]) & 129u, Is.EqualTo(129u));
                for (int slot = 0; slot < 4; slot++)
                    Assert.That(f.TableData[f.OwnerData[slot] - 1], Is.EqualTo(slot + 1));
            }
        }

        [Test]
        public void Allocator_ClearedDemandDoesNotProtectAResident()
        {
            using var f = new Fixture(allocator: true);
            f.Shader.SetInt("_VSMPrototypePhysicalPageCapacity", 1);
            f.Map(0, 0); f.MetadataData[0].z = 6;
            f.RequestData[0] = 3841;
            f.Upload();
            int clear = f.Shader.FindKernel("VSMPrototypeClearReceiverRequests");
            f.Shader.SetBuffer(clear, "_VSMPagePressureRW", f.Pressure);
            f.Shader.SetBuffer(clear, "_VSMPageRequestFlags", f.RequestFlags);
            f.Shader.Dispatch(clear, 1, 1, 1);
            f.RequestFlags.GetData(f.RequestData);
            f.RequestData[1] = 513;
            f.RequestFlags.SetData(f.RequestData);
            f.Allocate();
            Assert.That(f.TableData[0], Is.Zero);
            Assert.That(f.TableData[1], Is.EqualTo(1));
            Assert.That(f.MetadataData[0].x & 3841u, Is.Zero);
            Assert.That(f.MetadataData[0].w & 3841u, Is.Zero);
        }

        [TestCase(64)]
        [TestCase(8192)]
        [TestCase(262144)]
        public void Allocator_RequestBitsetPreservesOrderAcrossWordsAndMaximumLayout(int count)
        {
            var shader = Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"));
            using var receiverMasks = new VirtualShadowMapReceiverMaskTestBuffers(shader);
            using var table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 4);
            using var metadata = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
            using var owners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            using var counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, 4);
            try
            {
                int levels = count == 64 ? 2 : 16, perLevel = count / levels;
                int[] indices = { 0, 31, 32, count == 64 ? 33 : 2047, count == 64 ? 34 : 2048, count - 1 };
                var pages = new int[indices.Length];
                var data = new uint4[count]; var mappings = new uint[count];
                var demands = new uint[count];
                using var requestFlags = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 4);
                for (int i = 0; i < indices.Length; i++)
                {
                    pages[i] = (levels - 1 - indices[i] / perLevel) * perLevel + indices[i] % perLevel;
                    demands[pages[i]] = i == 0 ? 257u : 513u;
                }
                VirtualShadowMapPageTableTestData.UploadSlots(shader, table, mappings); metadata.SetData(data); owners.SetData(new uint[4]); counters.SetData(new uint[4]);
                int kernel = shader.FindKernel("VSMPrototypeAllocatePages");
                shader.SetInt("_VSMProjectionCount", levels);
                shader.SetInt("_VSMPrototypePageTableEntryCount", count);
                shader.SetInt("_VSMPrototypePhysicalPageCapacity", 4);
                shader.SetInt("_VSMPrototypeFeedbackFrameIndex", 7);
                shader.SetBuffer(kernel, "_VSMPrototypeWritablePageTable", table);
                shader.SetBuffer(kernel, "_VSMPrototypePageMetadata", metadata);
                shader.SetBuffer(kernel, "_VSMPrototypePhysicalPageOwners", owners);
                shader.SetBuffer(kernel, "_VSMPrototypeAllocatorCounters", counters);
                using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
                pressure.SetData(new uint4[3]);
                requestFlags.SetData(demands);
                DispatchAllocation(shader, kernel, metadata, pressure, requestFlags);
                VirtualShadowMapPageTableTestData.ReadSlots(table, mappings); metadata.GetData(data);
                var counts = new uint[4]; counters.GetData(counts);
                Assert.That(counts, Is.EqualTo(new uint[] { 4, 6, 4, 2 }));
                for (int i = 0; i < pages.Length; i++)
                {
                    Assert.That(mappings[pages[i]], Is.EqualTo(i < 4 ? (uint)i + 1 : 0u));
                    Assert.That(data[pages[i]].x & 3841u, Is.Zero);
                    Assert.That(data[pages[i]].w & 128u, Is.EqualTo(i < 4 ? 0u : 128u));
                }
            }
            finally { Object.DestroyImmediate(shader); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReceiverRoles_FollowIntendedBlendIndependentlyOfResidency(bool transition)
        {
            using var f = new Fixture();
            var receiver = new float4(transition ? 2.25f : 0.625f, 0.625f, 0, 0);
            var expected = new uint[12];
            for (int resident = 0; resident < 2; resident++)
            {
                Array.Clear(f.MetadataData, 0, f.MetadataData.Length);
                Array.Clear(f.RequestData, 0, f.RequestData.Length);
                if (resident != 0) for (int page = 0; page < 12; page++) f.Map(page, page);
                f.Upload(); f.Run("ResolveReceivers", new[] { receiver });
                bool primary = false, blend = false;
                for (int page = 0; page < 12; page++)
                {
                    uint request = f.RequestData[page] & 3841u;
                    if (resident == 0) expected[page] = request;
                    else Assert.That(request, Is.EqualTo(expected[page]));
                    if ((request & 1u) == 0) continue;
                    Assert.That(request, Is.EqualTo(page < 4 ? 513u : page < 8 ? (transition ? 3073u : 2049u) : 257u));
                    primary |= (request & 512u) != 0;
                    blend |= (request & 1024u) != 0;
                }
                Assert.That(primary, Is.True);
                Assert.That(blend, Is.EqualTo(transition));
            }
        }

        [Test]
        public void StochasticSamples_RoundingCannotEscapeTheOneTexelFeedbackHalo()
        {
            using var f = new Fixture();
            var inputs = new[]
            {
                new float4(0.49999994f, 0.49999994f, 1, 0),
                new float4(0.49999994f, 0.49999994f, 0, 1),
                new float4(-0.5f, -0.5f, -1, 0),
                new float4(-0.5f, -0.5f, 0, -1),
                new float4(-0.2f, 0.2f, 0.6f, -0.8f),
            };
            Assert.That(f.Run("InspectVSMStochasticTexelOffset", inputs), Is.EqualTo(new[]
            {
                new float2(1, 0), new float2(0, 1), new float2(-1, 0), new float2(0, -1), new float2(0, -1),
            }));
        }

        [Test]
        public void StochasticSamples_CoverNineEqualAreaStrataAndVaryDeterministicallyByFrameAndPixel()
        {
            using var f = new Fixture();
            const int frameCount = 128;
            var inputs = new float4[frameCount * 9];
            for (int frame = 0; frame < frameCount; frame++) for (int sample = 0; sample < 9; sample++)
                inputs[frame * 9 + sample] = new float4(17, 29, sample, frame);
            float2[] samples = f.Run("InspectVSMStochasticSample", inputs);
            Assert.That(f.Run("InspectVSMStochasticSample", inputs), Is.EqualTo(samples));
            float2 mean = 0;
            float meanSquareRadius = 0;
            bool frameChanged = false;
            for (int i = 0; i < samples.Length; i++)
            {
                int sample = i % 9;
                float squareRadius = math.lengthsq(samples[i]);
                float angle = math.atan2(samples[i].y, samples[i].x);
                if (angle < 0) angle += 2 * math.PI;
                Assert.That(squareRadius, Is.InRange(sample / 3 / 3f - 1e-6f, (sample / 3 + 1) / 3f + 1e-6f));
                Assert.That(angle, Is.InRange(sample % 3 * 2 * math.PI / 3 - 1e-6f,
                    (sample % 3 + 1) * 2 * math.PI / 3 + 1e-6f));
                mean += samples[i]; meanSquareRadius += squareRadius;
                if (i >= 9 && math.lengthsq(samples[i] - samples[i - 9]) > 1e-6f) frameChanged = true;
            }
            Assert.That(frameChanged, Is.True);
            Assert.That(math.length(mean / samples.Length), Is.LessThan(0.04f));
            Assert.That(meanSquareRadius / samples.Length, Is.EqualTo(0.5f).Within(0.02f));
            inputs[0].x += 1;
            Assert.That(math.lengthsq(f.Run("InspectVSMStochasticSample", new[] { inputs[0] })[0] - samples[0]),
                Is.GreaterThan(1e-6f));
        }

        [Test]
        public void StochasticFilter_NineComparisonMeanConvergesToAnalyticUnitDiskCoverage()
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 1));
            f.Shader.SetInts("_SamplingPixel", 17, 29);
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page], page % 2 == 0 ? 0.8f : 0.2f);
            f.Upload();
            // The page boundary is a straight occluder edge 0.25 texels from
            // the receiver. Its disk coverage has an independent exact integral.
            const float distance = 0.25f;
            double expected = (Math.Acos(distance) - distance * Math.Sqrt(1 - distance * distance)) / Math.PI;
            var inputs = new[] { new float4((4 - distance) / 8, 4.2f / 8, 0.5f, 0) };
            double sum = 0, individualError = 0, blockSum = 0, blockError = 0;
            const int frameCount = 512, blockSize = 64;
            for (int frame = 0; frame < frameCount; frame++)
            {
                f.Shader.SetInt("_CSMFrameIndex", frame);
                float2 value = f.Run("FilterFootprints", inputs)[0];
                Assert.That(value.x, Is.EqualTo(1));
                Assert.That(value.y * 9, Is.EqualTo(Mathf.Round(value.y * 9)).Within(1e-5f));
                sum += value.y; blockSum += value.y;
                individualError += (value.y - expected) * (value.y - expected);
                if ((frame + 1) % blockSize == 0)
                {
                    double error = blockSum / blockSize - expected;
                    blockError += error * error; blockSum = 0;
                }
            }
            Assert.That(sum / frameCount, Is.EqualTo(expected).Within(0.025));
            Assert.That(blockError / (frameCount / blockSize), Is.LessThan(individualError / frameCount * 0.15));
        }

        [TestCase(false)]
        [TestCase(true)]
        [TestCase(true, true)]
        public void StochasticFilter_IncompletePotentialFootprintUsesTheSameFallbackAcrossFrames(bool dirty, bool deferred = false)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 1));
            for (int page = 0; page < 3; page++) f.Map(page, 8 + page, 0.8f);
            if (dirty) { f.Map(3, 11, 0.8f); f.MetadataData[3].x |= 4; }
            if (deferred) f.MetadataData[3].x |= (1u << 15) | (1u << 17);
            for (int page = 4; page < 8; page++) f.Map(page, page - 4);
            f.Upload();
            // Only a small disk corner can reach fine page 3. Residency must
            // be checked even in frames whose nine samples miss that corner.
            var receiver = new float4(-0.8125f, -0.8125f, 0, 0);
            for (int frame = 0; frame < 64; frame++)
            {
                f.Shader.SetInt("_CSMFrameIndex", frame);
                Assert.That(f.Run("ResolveReceivers", new[] { receiver })[0].x, Is.EqualTo(1));
                float4 diagnostic = f.RunDiagnostic(receiver, 0);
                Assert.That(diagnostic.x, Is.Zero);
                Assert.That(diagnostic.y, Is.EqualTo(1));
            }
            for (int page = 0; page < 4; page++) Assert.That(f.RequestData[page] & 1, Is.EqualTo(1));
            // The experimental option does not enable PCF by itself.
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(0, 0, 0, 1));
            Assert.That(f.Run("ResolveReceivers", new[] { receiver })[0].x, Is.Zero);
        }

        [TestCase(3.5f, 0.1875f)]
        [TestCase(3.25f, 0.109375f)]
        public void PCF_NormalizesAreaWeightsAcrossShuffledPages(float center, float expected)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++)
                f.Map(page, slots[page], page % 2 == 0 ? 0.8f : 0.2f, page >= 2 ? 0.9f : 0);
            f.Upload();
            float2 value = f.Run("FilterFootprints", new[] { new float4(center / 8, center / 8, 0.5f, 0) })[0];
            Assert.That(value.x, Is.EqualTo(1));
            Assert.That(value.y, Is.EqualTo(expected).Within(0.00001));
        }

        private static float4[] AreaPhaseInputs(bool insidePageCorner = false)
        {
            var inputs = new float4[17 * 17];
            for (int y = 0; y < 17; y++) for (int x = 0; x < 17; x++)
            {
                float2 texel = insidePageCorner ? 3.125f + new float2(x, y) * (0.75f / 16)
                    : 3 + new float2(x, y) * (1f / 16);
                inputs[y * 17 + x] = new float4(texel / 8, 0.5f, 0);
            }
            return inputs;
        }

        private static void SetAreaTestDepth(Fixture fixture, int x, int y, float depth)
        {
            int slot = (int)fixture.TableData[y / 4 * 2 + x / 4] - 1;
            int pixel = (slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4;
            fixture.StaticData[pixel] = math.asuint(depth);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        [TestCase(4)]
        public void PCF_AreaWeightsPreserveConstantsAndRejectNyquistAcrossSubTexelPhases(int pattern)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
            {
                bool lit = pattern == 1 || (pattern >= 2 && ((pattern == 2 ? x : pattern == 3 ? y : x + y) & 1) != 0);
                SetAreaTestDepth(f, x, y, lit ? 0.2f : 0.8f);
            }
            f.Upload();
            // A two-texel-wide box integrates one full period of an alternating
            // signal at every phase. This reference does not reproduce tap weights.
            float expected = pattern < 2 ? pattern : 0.5f;
            foreach (float2 value in f.Run("FilterFootprints", AreaPhaseInputs()))
            {
                Assert.That(value.x, Is.EqualTo(1));
                Assert.That(value.y, Is.EqualTo(expected).Within(1e-6f));
            }
        }

        [Test]
        public void HardSampling_RemainsPointSampledWhenStochasticOptionIsSelected()
        {
            using var f = new Fixture();
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                SetAreaTestDepth(f, x, y, (x & 1) != 0 ? 0.2f : 0.8f);
            f.Upload();
            float4[] inputs = AreaPhaseInputs();
            f.Shader.SetVector("_VSMReceiverParameters", Vector4.zero);
            float2[] hard = f.Run("FilterFootprints", inputs);
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(0, 0, 0, 1));
            Assert.That(f.Run("FilterFootprints", inputs), Is.EqualTo(hard));
            for (int i = 0; i < inputs.Length; i++)
                Assert.That(hard[i], Is.EqualTo(new float2(1, ((int)math.floor(inputs[i].x * 8) & 1) != 0 ? 1 : 0)));
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        [TestCase(2, true)]
        public void Sampling_AcrossSubTexelPhasesSeparatesCoplanarReceiversAndBlockers(int mode, bool blocker)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(mode == 0 ? 0 : 1, 0, 0, mode == 2 ? 1 : 0));
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                SetAreaTestDepth(f, x, y, 0.5f + 0.05f * (x - 2.75f) + 0.03f * (y - 2.75f) + (blocker ? 0.04f : 0));
            f.Upload();
            float4[] inputs = AreaPhaseInputs();
            var corrections = new float4[inputs.Length];
            for (int i = 0; i < inputs.Length; i++)
            {
                float2 texel = inputs[i].xy * 8;
                inputs[i].z = 0.5f + 0.05f * (texel.x - 3.25f) + 0.03f * (texel.y - 3.25f);
                corrections[i] = new float4(0.05f, 0.03f, 1e-5f, 0);
            }
            foreach (float2 value in f.Run("FilterFootprints", inputs, normals: corrections))
                Assert.That(value, Is.EqualTo(new float2(1, blocker ? 0 : 1)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PCF_AreaFilteringDoesNotRenormalizeAroundMissingPagesAcrossPhases(bool dirty)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 3; page++) f.Map(page, slots[page], 0.8f);
            if (dirty) { f.Map(3, slots[3], 0.8f); f.MetadataData[3].x |= 4; }
            for (int page = 4; page < 8; page++) f.Map(page, page - 4);
            f.Upload();
            float4[] inputs = AreaPhaseInputs(true);
            foreach (float2 value in f.Run("FilterFootprints", inputs)) Assert.That(value.x, Is.Zero);
            for (int i = 0; i < inputs.Length; i++) inputs[i] = new float4((inputs[i].xy * 8 - 4) / 0.8f, 0, 0);
            foreach (float2 value in f.Run("ResolveReceivers", inputs)) Assert.That(value.x, Is.EqualTo(1));
        }

        [Test]
        public void PCF_IsContinuousAcrossTheVirtualPageBoundary()
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page], page % 2 == 0 ? 0.8f : 0.2f);
            f.Upload();
            var inputs = new[] { new float4(0.5f - 1e-5f, 0.3f, 0.5f, 0),
                new float4(0.5f, 0.3f, 0.5f, 0), new float4(0.5f + 1e-5f, 0.3f, 0.5f, 0) };
            float2[] result = f.Run("FilterFootprints", inputs);
            foreach (float2 value in result)
            {
                Assert.That(value.x, Is.EqualTo(1));
                Assert.That(value.y, Is.EqualTo(0.5f).Within(0.0002));
            }
        }

        [TestCase(false, 0f)]
        [TestCase(true, 1f)]
        public void PCF_MissingNeighborDegradesTheWholeKernel(bool pcf, float expected)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0, 0, 0));
            f.Map(3, 9, 0.8f); // Fine center exists, neighboring fine pages do not.
            for (int page = 4; page < 8; page++) f.Map(page, page - 4);
            f.Upload();
            Assert.That(f.Run("ResolveReceivers", new[] { float4.zero })[0].x, Is.EqualTo(expected));
            for (int page = 0; page < 4; page++) Assert.That(f.RequestData[page] & 1, Is.EqualTo(1));
        }

        [Test]
        public void PCF_CoarseFootprintDoesNotBrightenValidPrimary()
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
            for (int page = 0; page < 4; page++) f.Map(page, 8 + page, 0.8f);
            f.Map(7, 4);
            f.Upload();
            Assert.That(f.Run("ResolveReceivers", new[] { new float4(1.75f, 0, 0, 0) })[0].x, Is.Zero);
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void Sampling_ReceiverPlaneCorrectionRemovesCoplanarTapSelfShadow(bool pcf, bool stochastic)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0, 0, stochastic ? 1 : 0));
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
            {
                int slot = slots[y / 4 * 2 + x / 4];
                int pixel = (slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4;
                f.StaticData[pixel] = math.asuint(0.5f + 0.05f * (x - 2.75f) + 0.03f * (y - 2.75f));
            }
            f.Upload();
            var input = new[] { new float4(3.25f / 8, 3.25f / 8, 0.5f, 0) };
            float2 uncorrected = f.Run("FilterFootprints", input)[0];
            float2 corrected = f.Run("FilterFootprints", input,
                normals: new[] { new float4(0.05f, 0.03f, 1e-5f, 0) })[0];
            Assert.That(uncorrected.x, Is.EqualTo(1));
            Assert.That(uncorrected.y, Is.LessThan(1));
            Assert.That(corrected, Is.EqualTo(new float2(1, 1)));
        }

        private static Matrix4x4 ScreenInverse(float extent = 1)
        {
            Matrix4x4 matrix = Matrix4x4.identity;
            matrix.m00 = extent;
            matrix.m11 = SystemInfo.graphicsUVStartsAtTop ? -extent : extent;
            return matrix;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReceiverNormal_UsesDepthPlaneAtScreenEdgesAndRejectsDiscontinuousNeighbors(bool discontinuity)
        {
            using var f = new Fixture();
            var depth = new Texture2D(9, 9, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                var depths = new float[81];
                for (int y = 0; y < 9; y++) for (int x = 0; x < 9; x++)
                    depths[y * 9 + x] = 0.5f + 0.2f * ((x + 0.5f) / 9 * 2 - 1)
                        + 0.1f * ((y + 0.5f) / 9 * 2 - 1);
                if (discontinuity) { depths[4 * 9 + 5] = 0.95f; depths[5 * 9 + 4] = 0; }
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", ScreenInverse());
                f.Upload();
                int2[] pixels = { new(0, 0), new(8, 0), new(0, 8), new(8, 8), new(4, 4) };
                var inputs = new float4[10]; var normals = new float4[10];
                for (int i = 0; i < 10; i++)
                {
                    inputs[i] = new float4(pixels[i / 2].x, pixels[i / 2].y, i % 2, 0);
                    normals[i] = new float4(i % 3 == 0 ? 0.8f : -0.8f, 0, 0.6f, 0);
                }
                float3 expected = math.normalize(new float3(-0.2f, -0.1f, 1));
                float2[] results = f.Run("InspectScreenNormal", inputs, normals: normals, depth: depth);
                for (int i = 0; i < 10; i++)
                {
                    float2 value = i % 2 == 0 ? expected.xy : new float2(expected.z, 0);
                    Assert.That(results[i].x, Is.EqualTo(value.x).Within(1e-5));
                    Assert.That(results[i].y, Is.EqualTo(value.y).Within(1e-5));
                }
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(-1, 0)]
        [TestCase(1, 0)]
        [TestCase(0, -1)]
        [TestCase(0, 1)]
        public void ReceiverNormal_RejectsCloserDepthAcrossAPlaneBoundary(int directionX, int directionY)
        {
            using var f = new Fixture();
            var depth = new Texture2D(9, 9, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                var depths = new float[81];
                for (int y = 0; y < 9; y++) for (int x = 0; x < 9; x++)
                    depths[y * 9 + x] = 0.5f + 0.2f * ((x + 0.5f) / 9 * 2 - 1)
                        + 0.1f * ((y + 0.5f) / 9 * 2 - 1);
                // The other face is closer to the center depth than either
                // correct derivative, but does not extrapolate onto its plane.
                depths[(4 + directionY) * 9 + 4 + directionX] = 0.49f;
                depths[(4 + 2 * directionY) * 9 + 4 + 2 * directionX] = 0.49f;
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", ScreenInverse()); f.Upload();
                var inputs = new[] { new float4(4, 4, 0, 0), new float4(4, 4, 1, 0) };
                var normals = new[] { new float4(0, 0, 1, 0), new float4(0, 0, 1, 0) };
                float2[] result = f.Run("InspectScreenNormal", inputs, normals: normals, depth: depth);
                float3 expected = math.normalize(new float3(-0.2f, -0.1f, 1));
                Assert.That(result[0].x, Is.EqualTo(expected.x).Within(1e-5));
                Assert.That(result[0].y, Is.EqualTo(expected.y).Within(1e-5));
                Assert.That(result[1].x, Is.EqualTo(expected.z).Within(1e-5));
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(-1, 0)]
        [TestCase(1, 0)]
        [TestCase(0, -1)]
        [TestCase(0, 1)]
        public void ReceiverNormal_IncompleteEdgeStencilDoesNotForceADifferentFace(int directionX, int directionY)
        {
            using var f = new Fixture();
            var depth = new Texture2D(9, 9, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                var depths = new float[81];
                for (int y = 0; y < 9; y++) for (int x = 0; x < 9; x++)
                    depths[y * 9 + x] = 0.5f + 0.2f * ((x + 0.5f) / 9 * 2 - 1)
                        + 0.1f * ((y + 0.5f) / 9 * 2 - 1);
                int pixelX = 4 + 3 * directionX;
                int pixelY = 4 + 3 * directionY;
                // The correct face has only one neighbor before the image edge;
                // the opposite pair is complete but belongs to another face.
                depths[(pixelY - directionY) * 9 + pixelX - directionX] = 0.9f;
                depths[(pixelY - 2 * directionY) * 9 + pixelX - 2 * directionX] = 0.9f;
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", ScreenInverse()); f.Upload();
                var inputs = new[] { new float4(pixelX, pixelY, 0, 0), new float4(pixelX, pixelY, 1, 0) };
                var normals = new[] { new float4(0, 0, 1, 0), new float4(0, 0, 1, 0) };
                float2[] result = f.Run("InspectScreenNormal", inputs, normals: normals, depth: depth);
                float3 expected = math.normalize(new float3(-0.2f, -0.1f, 1));
                Assert.That(result[0].x, Is.EqualTo(expected.x).Within(1e-5));
                Assert.That(result[0].y, Is.EqualTo(expected.y).Within(1e-5));
                Assert.That(result[1].x, Is.EqualTo(expected.z).Within(1e-5));
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(2)]
        [TestCase(3)]
        public void ReceiverNormal_UsesFirstNeighborsWhenSecondNeighborsAreUnavailable(int size)
        {
            using var f = new Fixture();
            var depth = new Texture2D(size, size, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                var depths = new float[size * size];
                for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                    depths[y * size + x] = 0.5f + 0.2f * ((x + 0.5f) / size * 2 - 1)
                        + 0.1f * ((y + 0.5f) / size * 2 - 1);
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", ScreenInverse()); f.Upload();
                float2 result = f.Run("InspectScreenNormal", new[] { new float4(size / 2, size / 2, 0, 0) },
                    normals: new[] { new float4(0, 0, 1, 0) }, depth: depth)[0];
                float3 expected = math.normalize(new float3(-0.2f, -0.1f, 1));
                Assert.That(result.x, Is.EqualTo(expected.x).Within(1e-5));
                Assert.That(result.y, Is.EqualTo(expected.y).Within(1e-5));
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(1)]
        [TestCase(3)]
        public void ReceiverNormal_UsesFallbackWhenNoDepthPlaneCanBeReconstructed(int size)
        {
            using var f = new Fixture();
            var depth = new Texture2D(size, size, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                var depths = new float[size * size]; depths[size * size / 2] = 0.5f;
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", ScreenInverse()); f.Upload();
                float2 value = f.Run("InspectScreenNormal", new[] { new float4(size / 2, size / 2, 0, 0) },
                    normals: new[] { new float4(0.6f, 0, 0.8f, 0) }, depth: depth)[0];
                Assert.That(value, Is.EqualTo(new float2(0.6f, 0)));
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Sampling_NormalMappedSlopeIsLitButASeparateOccluderStillShadows(bool pcf)
        {
            using var f = new Fixture();
            var depth = new Texture2D(5, 5, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                // True surface z = 3*x + 0.5*y, but the normal map points down
                // the light depth axis: the old shading-normal bias sees no slope.
                var position = new Vector3(-0.225f, -0.225f, -0.7875f);
                Matrix4x4 inverse = ScreenInverse(0.02f);
                inverse.m03 = position.x; inverse.m13 = position.y; inverse.m23 = position.z - 0.5f;
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", inverse);
                f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0.1f, 0, 0));
                var projection = f.ProjectionData[0];
                projection.WorldToShadow.m00 = projection.WorldToShadow.m11 = 0.5f;
                projection.WorldToShadow.m22 = 0.1f;
                projection.Parameters = new Vector4(0.25f, 0, 0, 100);
                f.ProjectionData[0] = projection;
                var depths = new float[25];
                for (int y = 0; y < 5; y++) for (int x = 0; x < 5; x++)
                    depths[y * 5 + x] = 0.5f + 0.02f * (3 * ((x + 0.5f) / 5 * 2 - 1)
                        + 0.5f * ((y + 0.5f) / 5 * 2 - 1));
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                int[] slots = { 9, 2, 14, 6 };
                for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                {
                    int slot = slots[y / 4 * 2 + x / 4];
                    int pixel = (slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4;
                    f.StaticData[pixel] = math.asuint(0.5f + 0.1f * (3 * ((x + 0.5f) / 4 - 1)
                        + 0.5f * ((y + 0.5f) / 4 - 1)));
                }
                f.Upload();
                var normals = new[] { new float4(0, 0, 1, 0) };
                float oldShadow = f.Run("ResolveReceivers", new[] { new float4(position.x, position.y, position.z, 0) },
                    normals: normals)[0].x;
                Assert.That(oldShadow, Is.LessThan(1), "The shading-normal path must reproduce self-shadowing.");
                var input = new[] { new float4(2, 2, 0, 0) };
                Assert.That(f.Run("ResolveScreenReceivers", input, normals: normals, depth: depth)[0].x,
                    Is.EqualTo(1).Within(1e-5));
                for (int i = 0; i < f.StaticData.Length; i++)
                    if (f.StaticData[i] != 0) f.StaticData[i] = math.asuint(math.asfloat(f.StaticData[i]) + 0.15f);
                f.Upload();
                Assert.That(f.Run("ResolveScreenReceivers", input, normals: normals, depth: depth)[0].x, Is.Zero);
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Sampling_PlaneBoundaryNormalPreservesNearbyOccluder(bool pcf)
        {
            using var f = new Fixture();
            var depth = new Texture2D(5, 5, GraphicsFormat.R32_SFloat, TextureCreationFlags.None);
            try
            {
                var position = new Vector3(-0.025f, -0.025f, -0.0875f);
                Matrix4x4 inverse = ScreenInverse(0.02f);
                inverse.m03 = position.x; inverse.m13 = position.y; inverse.m23 = position.z - 0.5f;
                f.Shader.SetMatrix("_CSMInvViewProjMatrix", inverse);
                f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0.1f, 0, 0));
                var projection = f.ProjectionData[0];
                projection.WorldToShadow.m00 = projection.WorldToShadow.m11 = 0.5f;
                projection.WorldToShadow.m22 = 0.1f;
                projection.Parameters = new Vector4(0.25f, 0, 0, 100);
                f.ProjectionData[0] = projection;
                var depths = new float[25];
                for (int y = 0; y < 5; y++) for (int x = 0; x < 5; x++)
                    depths[y * 5 + x] = x > 2
                        ? 0.494f + 0.01f * ((y + 0.5f) / 5 * 2 - 1)
                        : 0.5f + 0.02f * (3 * ((x + 0.5f) / 5 * 2 - 1)
                            + 0.5f * ((y + 0.5f) / 5 * 2 - 1));
                depth.SetPixelData(depths, 0); depth.Apply(false, false);
                int[] slots = { 9, 2, 14, 6 };
                for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
                for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
                {
                    int slot = slots[y / 4 * 2 + x / 4];
                    int pixel = (slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4;
                    // A parallel blocker is only 0.1 world units in front.
                    f.StaticData[pixel] = math.asuint(0.51f + 0.1f * (3 * ((x + 0.5f) / 4 - 1)
                        + 0.5f * ((y + 0.5f) / 4 - 1)));
                }
                f.Upload();
                var normals = new[] { new float4(0, 0, 1, 0) };
                Assert.That(f.Run("ResolveScreenReceivers", new[] { new float4(2, 2, 0, 0) },
                    normals: normals, depth: depth)[0].x, Is.Zero);
            }
            finally { Object.DestroyImmediate(depth); }
        }

        [TestCase(false, 0.0078125f, false)]
        [TestCase(true, 0.0078125f, false)]
        [TestCase(true, 0.0078125f, true)]
        [TestCase(false, 0.015625f, false)]
        [TestCase(true, 0.015625f, false)]
        [TestCase(true, 0.015625f, true)]
        [TestCase(false, 0.03125f, false)]
        [TestCase(true, 0.03125f, false)]
        [TestCase(true, 0.03125f, true)]
        public void Sampling_DefaultBiasKeepsCoplanarReceiverLitAndNearbyBlockerShadowed(bool pcf, float texelSize, bool stochastic)
        {
            using var f = new Fixture();
            f.Shader.SetInt("_VSMProjectionCount", 1);
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0,
                VividAdditionalLightData.DefaultShadowDepthBias, VividAdditionalLightData.DefaultShadowSlopeBias, stochastic ? 1 : 0));
            var projection = f.ProjectionData[0];
            projection.WorldToShadow.m00 = projection.WorldToShadow.m11 = 1 / (8 * texelSize);
            projection.WorldToShadow.m22 = 0.1f;
            projection.Parameters = new Vector4(texelSize, VividAdditionalLightData.DefaultShadowNormalBias, 0, 100);
            f.ProjectionData[0] = projection;
            int[] slots = { 9, 2, 14, 6 };
            for (int page = 0; page < 4; page++) f.Map(page, slots[page]);
            for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++)
            {
                int slot = slots[y / 4 * 2 + x / 4];
                int pixel = (slot / 4 * 4 + y % 4) * 16 + slot % 4 * 4 + x % 4;
                // The receiver lies on z = x, sampled at virtual texel centers.
                f.StaticData[pixel] = math.asuint(0.5f + 0.1f * (x - 3.5f) * texelSize);
            }
            f.Upload();
            var inputs = new[] { float4.zero };
            var normals = new[] { new float4(-1, 0, 1, 0) };
            Assert.That(f.Run("ResolveReceivers", inputs, normals: normals)[0].x, Is.EqualTo(1).Within(1e-5));

            // Default depth and normal biases already advance by two texels.
            // Adding a full slope bias again advances by 4.5 texels in total,
            // incorrectly passing this blocker three texels toward the light.
            for (int i = 0; i < f.StaticData.Length; i++)
                if (f.StaticData[i] != 0)
                    f.StaticData[i] = math.asuint(math.asfloat(f.StaticData[i]) + 0.1f * 3 * texelSize);
            f.Upload();
            Assert.That(f.Run("ResolveReceivers", inputs, normals: normals)[0].x, Is.Zero);
        }

        [TestCase(3f, 0f)]
        [TestCase(4f, 0f)]
        [TestCase(4.5f, 1.25f)]
        [TestCase(6f, 4f)]
        [TestCase(1000f, 4f)]
        public void Bias_OnlyUncorrectedGrazingSlopeAddsComparisonBias(float slope, float residualBias)
        {
            using var f = new Fixture();
            const float texelSize = 0.015625f, depthScale = 0.1f;
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1,
                VividAdditionalLightData.DefaultShadowDepthBias, VividAdditionalLightData.DefaultShadowSlopeBias, 0));
            f.ProjectionData[0].WorldToShadow.m22 = depthScale;
            f.ProjectionData[0].Parameters.x = texelSize;
            f.ProjectionData[0].Parameters.y = VividAdditionalLightData.DefaultShadowNormalBias;
            f.Upload();
            var inputs = new[] { float4.zero, new float4(0, 0, 1, 0) };
            var normals = new[] { new float4(-slope, 0, 1, 0), new float4(-slope, 0, 1, 0) };
            float2[] result = f.Run("InspectBias", inputs, normals: normals);
            Assert.That(result[0].x, Is.EqualTo((VividAdditionalLightData.DefaultShadowDepthBias + residualBias)
                * depthScale * texelSize).Within(1e-6));
            Assert.That(result[1].x, Is.EqualTo(Mathf.Min(slope, 4) * depthScale * texelSize).Within(1e-6));
            Assert.That(result[1].y, Is.Zero);
        }

        [Test]
        public void StableRasterDepth_PreservesAdjacentFloatSurfacesAndRejectsInvalidPlanes()
        {
            using var f = new Fixture();
            var inputs = new float4[34];
            for (int i = 0; i < 32; i++)
                inputs[i] = new float4(i * 127, 4095 - i, math.asfloat(0x3f000000u + (uint)i), 0);
            inputs[32] = new float4(128, 511, 0.5f, 1); // degenerate triangle
            inputs[33] = new float4(128, 511, 0.5f, 2); // non-finite triangle
            float2[] results = f.Run("InspectVSMStableDepth", inputs);
            for (int i = 0; i < 32; i++)
            {
                Assert.That(results[i].y, Is.EqualTo(1));
                Assert.That(math.asuint(results[i].x), Is.EqualTo(0x3f000000u + (uint)i));
            }
            Assert.That(results[32], Is.EqualTo(float2.zero));
            Assert.That(results[33], Is.EqualTo(float2.zero));
        }

        [Test]
        public void StableRasterDepth_EvaluatesSlopedPlaneAtVirtualTexelCenters()
        {
            using var f = new Fixture();
            var inputs = new[] { new float4(0, 0, 0.25f, 0), new float4(127, 128, 0.25f, 0),
                new float4(511, 512, 0.25f, 0), new float4(4095, 4095, 0.25f, 0) };
            var slope = new float4(1f / 16384f, 1f / 32768f, 0, 0);
            var normals = new[] { slope, slope, slope, slope };
            float2[] results = f.Run("InspectVSMStableDepth", inputs, normals: normals);
            for (int i = 0; i < results.Length; i++)
            {
                float expected = 0.25f + (inputs[i].x + 0.5f) * slope.x + (inputs[i].y + 0.5f) * slope.y;
                Assert.That(results[i].y, Is.EqualTo(1));
                Assert.That(math.asuint(results[i].x), Is.EqualTo(math.asuint(expected)));
            }
        }

        [Test]
        public void StableRasterGrid_PageAndWindowShareSubpixelEdges()
        {
            using var f = new Fixture();
            var points = new[] { new float2(127.998046875f, 128.001953125f),
                new float2(511.998046875f, 512.001953125f), new float2(1023.25f, 2048.75f) };
            var inputs = new float4[points.Length * 2];
            var config = new float4[inputs.Length];
            for (int i = 0; i < points.Length; i++)
            {
                inputs[i * 2] = inputs[i * 2 + 1] = new float4(points[i], 0, 0);
                config[i * 2] = new float4(math.floor(points[i] / 128f) * 128f, 128, 0);
                config[i * 2 + 1] = new float4(math.floor(points[i] / 512f) * 512f, 512, 0);
            }
            float2[] results = f.Run("InspectVSMStableRasterGrid", inputs, normals: config);
            for (int i = 0; i < points.Length; i++)
            {
                float2 expected = math.floor(points[i] * 256f + 0.5f) / 256f;
                Assert.That(results[i * 2], Is.EqualTo(expected));
                Assert.That(results[i * 2 + 1], Is.EqualTo(expected));
            }
        }

        [TestCase(0.01f, 1f)]
        [TestCase(0.1f, 1f)]
        [TestCase(0.01f, 0.5f)]
        public void Bias_ScalesWithTexelsAndDepthRangeAndBoundsGrazingSlopes(float depthScale, float texelSize)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(1, 2, 3, 0));
            f.ProjectionData[0].WorldToShadow.m22 = depthScale;
            f.ProjectionData[0].Parameters.x = texelSize;
            f.ProjectionData[0].Parameters.y = 2;
            f.Upload();
            var inputs = new[] { float4.zero, float4.zero, float4.zero, new float4(0, 0, 1, 0) };
            var normals = new[] { new float4(0.6f, 0, 0.8f, 0), new float4(1, 0, 0, 0),
                new float4(0, 0, 1, 0), new float4(0.6f, 0, 0.8f, 0) };
            float2[] result = f.Run("InspectBias", inputs, normals: normals);
            Assert.That(result[0].x, Is.EqualTo(2 * depthScale * texelSize).Within(1e-6));
            Assert.That(result[0].y, Is.EqualTo(1.2f * texelSize).Within(1e-6));
            Assert.That(result[1].x, Is.EqualTo(6 * depthScale * texelSize).Within(1e-6));
            Assert.That(result[1].y, Is.EqualTo(2 * texelSize).Within(1e-6));
            Assert.That(result[2].y, Is.Zero);
            Assert.That(result[3].x, Is.EqualTo(-0.75f * depthScale * texelSize).Within(1e-6));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void UESelection_SwitchesAtIntegerDistanceLodWithoutCrossFade(bool pcf)
        {
            using var f = new Fixture();
            f.Shader.SetVector("_VSMReceiverParameters", new Vector4(pcf ? 1 : 0, 0, 0, 0));
            for (int page = 0; page < 4; page++) f.Map(page, 8 + page, 0.8f);
            for (int page = 4; page < 8; page++) f.Map(page, page - 4);
            f.Upload();
            var inputs = new[] { new float4(2f - 1e-4f, 0, 0, 0),
                new float4(2f, 0, 0, 0), new float4(2f + 1e-4f, 0, 0, 0) };
            var result = f.Run("ResolveReceivers", inputs);
            Assert.That(result[0].x, Is.Zero);
            Assert.That(result[1].x, Is.EqualTo(1));
            Assert.That(result[2].x, Is.EqualTo(1));
        }
    }
}
