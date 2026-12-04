using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests
{
    public class SdfRadiosityBudgetTests
    {
        [TestCase(37, 0, 16, 128, 37)]
        [TestCase(37, 16, 16, 128, 21)]
        [TestCase(37, 32, 16, 0, 5)]
        [TestCase(37, 37, 16, 128, 0)]
        [TestCase(37, 40, 16, 0, 0)]
        [TestCase(128, 0, 16, 128, 128)]
        [TestCase(129, 0, 16, 128, 16)]
        [TestCase(4096, 4090, 64, 128, 6)]
        [TestCase(4096, 0, 0, 0, 1)]
        [TestCase(0, 0, 16, 128, 0)]
        public void UpdateBudget_RespectsSceneLimitAndRemainingCards(
            int cards, int cursor, int budget, int fullUpdateLimit, int expected)
        {
            Assert.That(LumenIndirectDiffusePass.GetRadiosityUpdateCount(cards, cursor, budget, fullUpdateLimit),
                Is.EqualTo(expected));
        }

        [Test]
        public void UpdateBudget_ChangingBudgetContinuesAnUnfinishedSweep()
        {
            int cursor = LumenIndirectDiffusePass.GetRadiosityUpdateCount(37, 0, 16, 0);
            cursor += LumenIndirectDiffusePass.GetRadiosityUpdateCount(37, cursor, 8, 0);
            cursor += LumenIndirectDiffusePass.GetRadiosityUpdateCount(37, cursor, 8, 128);
            Assert.That(cursor, Is.EqualTo(37));
        }

        [TestCase(4096, 0, 16, 128, 4, 64)]
        [TestCase(4096, 4090, 16, 128, 4, 6)]
        [TestCase(37, 0, 16, 128, 4, 37)]
        [TestCase(37, 16, 16, 0, 2, 21)]
        [TestCase(4096, 0, int.MaxValue, 0, int.MaxValue, 4096)]
        public void UpdateBudget_BoostIsBoundedAndKeepsTheCursor(
            int cards, int cursor, int budget, int fullUpdateLimit, int boost, int expected)
        {
            Assert.That(LumenIndirectDiffusePass.GetRadiosityUpdateCount(cards, cursor, budget, fullUpdateLimit, boost),
                Is.EqualTo(expected));
        }

        [TestCase(1.004f, true)]
        [TestCase(0.996f, true)]
        [TestCase(1.006f, false)]
        [TestCase(0.994f, false)]
        [TestCase(0f, false)]
        public void LightingTolerance_UsesRelativeEnergy(float scale, bool expected)
        {
            var direction = new UnityEngine.Vector4(0, 1, 0, -1);
            var original = new UnityEngine.Vector4(3600, 1800, 900, 1);
            var changed = new UnityEngine.Vector4(original.x * scale, original.y * scale, original.z * scale, 1);
            Assert.That(LumenIndirectDiffusePass.LightingWithinTolerance(direction, original, direction, changed, .005f),
                Is.EqualTo(expected));
        }

        [Test]
        public void LightingTolerance_RejectsShadowChangesAndInvalidEnergy()
        {
            var direction = new UnityEngine.Vector4(0, 1, 0, -1);
            var color = new UnityEngine.Vector4(3600, 1800, 900, 1);
            var changed = color;
            changed.w = 0;
            Assert.That(LumenIndirectDiffusePass.LightingWithinTolerance(direction, color, direction, changed, .005f), Is.False);
            changed = color;
            changed.x = float.NaN;
            Assert.That(LumenIndirectDiffusePass.LightingWithinTolerance(direction, color, direction, changed, .005f), Is.False);
        }

        [Test]
        public void LightingTolerance_AccumulatedDriftExitsTheAcceptedBaseline()
        {
            var direction = new UnityEngine.Vector4(0, 1, 0, -1);
            var accepted = new UnityEngine.Vector4(1000, 1000, 1000, 1);
            for (int step = 1; step <= 8; step++)
            {
                var current = new UnityEngine.Vector4(1000 + step, 1000 + step, 1000 + step, 1);
                bool matches = LumenIndirectDiffusePass.LightingWithinTolerance(direction, accepted, direction, current, .005f);
                if (step >= 6)
                    Assert.That(matches, Is.False, "The comparison baseline must not advance for tolerated changes.");
            }
        }

        [Test]
        public void SmallTransforms_KeepTheBasisAndBoundTranslation()
        {
            var identity = UnityEngine.Matrix4x4.identity;
            Assert.That(VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.IsSmallRadiosityTransformChange(
                identity, UnityEngine.Matrix4x4.Translate(new UnityEngine.Vector3(.02f, 0, 0))), Is.True);
            Assert.That(VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.IsSmallRadiosityTransformChange(
                identity, UnityEngine.Matrix4x4.Translate(new UnityEngine.Vector3(.1f, 0, 0))), Is.False);
            Assert.That(VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.IsSmallRadiosityTransformChange(
                identity, UnityEngine.Matrix4x4.Rotate(UnityEngine.Quaternion.Euler(0, .1f, 0))), Is.False);
        }

        [TestCase(1800f, 3600f, true, 2f)]
        [TestCase(3600f, 1800f, true, .5f)]
        [TestCase(3600f, 0f, true, 0f)]
        [TestCase(0f, 3600f, false, 0f)]
        [TestCase(100f, 1000f, false, 0f)]
        [TestCase(10000f, 20000f, false, 0f)]
        public void LinearRelight_RequiresRecoverableUnsaturatedEnergy(float before, float after, bool expected, float ratio)
        {
            var a = new UnityEngine.Vector4(before, before, before, 1);
            var b = new UnityEngine.Vector4(after, after, after, 1);
            bool valid = LumenIndirectDiffusePass.TryGetRadiosityLightScale(a, b, 8, out var scale);
            Assert.That(valid, Is.EqualTo(expected));
            if (valid)
                Assert.That(scale.x, Is.EqualTo(ratio));
        }

        [Test]
        public void LinearRelight_RejectsShadowChangesAndMissingSpectralChannels()
        {
            var a = new UnityEngine.Vector4(1000, 0, 500, 1);
            var b = new UnityEngine.Vector4(2000, 0, 1000, 1);
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightScale(a, b, 8, out var scale), Is.True);
            Assert.That(scale.y, Is.EqualTo(1f));
            b.y = 1;
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightScale(a, b, 8, out _), Is.False);
            b.y = 0;
            b.w = 0;
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightScale(a, b, 8, out _), Is.False);
            b.w = 1;
            b.x = float.NaN;
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightScale(a, b, 8, out _), Is.False);
        }

        [Test]
        public void LinearRelight_StableCallsDoNotAllocate()
        {
            var previous = new UnityEngine.Vector4(1800, 1800, 1800, 1);
            var current = new UnityEngine.Vector4(3600, 3600, 3600, 1);
            bool valid = true;
            for (int i = 0; i < 256; i++)
                valid &= LumenIndirectDiffusePass.TryGetRadiosityLightScale(previous, current, 8, out _);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4096; i++)
                valid &= LumenIndirectDiffusePass.TryGetRadiosityLightScale(previous, current, 8, out _);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(valid, Is.True);
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void MixedRelight_RequiresTheSameScaleForEveryContributingSource()
        {
            var black = new UnityEngine.Vector4(0, 0, 0, 1);
            var sun = new UnityEngine.Vector4(1000, 1000, 1000, 1);
            var brightSun = new UnityEngine.Vector4(2000, 2000, 2000, 1);
            var emission = new UnityEngine.Vector4(120, 40, 12, 0);
            var brightEmission = emission * 2;
            Assert.That(LumenIndirectDiffusePass.TryGetRadiositySourceScale(black, black,
                emission, brightEmission, 8, out var scale), Is.True);
            Assert.That(scale.x, Is.EqualTo(2f));
            Assert.That(LumenIndirectDiffusePass.TryGetRadiositySourceScale(sun, brightSun,
                emission, brightEmission, 8, out _), Is.True);
            Assert.That(LumenIndirectDiffusePass.TryGetRadiositySourceScale(sun, sun,
                emission, brightEmission, 8, out _), Is.False, "A constant sun must not scale with a changing emitter.");
        }

        [Test]
        public void EmissionRelight_IndependentEmitterChangesCannotScaleTheWholeScene()
        {
            var scale = UnityEngine.Vector4.one;
            int channels = 0;
            var emitter = new UnityEngine.Vector4(10, 5, 0, 0);
            Assert.That(VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.TryMergeEmissionScale(
                emitter, emitter * 2, ref scale, ref channels), Is.True);
            Assert.That(VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.TryMergeEmissionScale(
                emitter, emitter, ref scale, ref channels), Is.False);
        }

        [Test]
        public void EmissionRelight_ToleranceMustNotDriftAcrossManyEmitters()
        {
            var scale = UnityEngine.Vector4.one;
            int channels = 0;
            var emitter = new UnityEngine.Vector4(1, 0, 0, 0);
            bool allAccepted = true;
            for (int i = 0; i < 100; i++)
                allAccepted &= VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.TryMergeEmissionScale(
                    emitter, emitter * (2f + .00001f * i), ref scale, ref channels);
            Assert.That(allAccepted, Is.False);
            Assert.That(scale.x, Is.EqualTo(2f));
        }

        [Test]
        public void EmissionRelight_PreservesOnlyTheRepresentedTransportInputs()
        {
            var original = new VividRP.Runtime.GPUDriven.Meshlets.VividMeshSdfGpuScene.DiffuseSurface
            {
                AlbedoAndValid = UnityEngine.Vector4.one,
                CardMinAndFirst = new UnityEngine.Vector4(0, 0, 0, 1),
                CardExtent = UnityEngine.Vector4.one,
            };
            var changed = original;
            changed.Emission = new UnityEngine.Vector4(1, 1, 1, original.Emission.w);
            Assert.That(original.HasSameTransport(changed), Is.True);
            changed.Emission.w = (float)UnityEngine.Rendering.CullMode.Back;
            Assert.That(original.HasSameTransport(changed), Is.False, "Material sidedness changes invalidate cached transport.");
            changed = original;
            changed.AlbedoAndValid.x = .5f;
            Assert.That(original.HasSameTransport(changed), Is.False);
            changed = original;
            changed.CardExtent.x = 2f;
            Assert.That(original.HasSameTransport(changed), Is.False);
        }

        [Test]
        public void SkyRelight_RequiresACommonScaleAndAnUnsaturatedPeakBound()
        {
            var black = new UnityEngine.Vector4(0, 0, 0, 1);
            var sky = UnityEngine.Vector4.one;
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightingScale(black, black, black, black,
                sky, sky * 2, 120f, 8, out var scale), Is.True);
            Assert.That(scale.x, Is.EqualTo(2f));
            var sun = new UnityEngine.Vector4(900, 900, 900, 1);
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightingScale(sun, sun, black, black,
                sky, sky * 2, 120f, 8, out _), Is.False);
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightingScale(black, black, black, black,
                sky, sky * 2, 10000f, 8, out _), Is.False);
            Assert.That(LumenIndirectDiffusePass.TryGetRadiosityLightingScale(black, black, black, black,
                sky, sky * 2, float.NaN, 8, out _), Is.False);
        }

        [TestCase(37, 128, 64, 8, 8, 8)]
        [TestCase(129, 128, 64, 8, 8, 1)]
        [TestCase(37, 0, 64, 8, 8, 1)]
        [TestCase(37, 128, 4096, 8, 8, 1)]
        [TestCase(37, 128, 64, 3, 8, 3)]
        [TestCase(37, 128, 64, 8, 2, 2)]
        [TestCase(int.MaxValue, int.MaxValue, int.MaxValue, 8, 8, 1)]
        public void RelightSweeps_BoundSmallSceneWork(int cards, int limit, int samples, int remaining, int requested, int expected)
        {
            Assert.That(LumenIndirectDiffusePass.GetRadiosityRelightSweepCount(cards, limit, samples, remaining, requested), Is.EqualTo(expected));
        }

        [Test]
        public void UpdateBudget_StableCallsDoNotAllocate()
        {
            int total = 0;
            for (int i = 0; i < 256; i++)
                total += LumenIndirectDiffusePass.GetRadiosityUpdateCount(4096, i, 16, 128, 4);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4096; i++)
                total += LumenIndirectDiffusePass.GetRadiosityUpdateCount(4096, i, 16, 128, 4);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(total, Is.GreaterThan(0));
            Assert.That(allocated, Is.Zero);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TestMeshSdfField
        {
            public Vector4 originAndVoxelSize;
            public uint dimX, dimY, dimZ, wordOffset;
            public uint signMode, pageOffset;
            public float shellThickness;
            public uint mostlyTwoSided;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TestMeshSdfInstance
        {
            public Vector4 worldToLocal0, worldToLocal1, worldToLocal2;
            public uint fieldIndex, layerMask, entityId0, entityId1;
            public float distanceScale;
            public uint motionFrame, pad0, pad1;
            public Vector4 previousLocalToWorld0, previousLocalToWorld1, previousLocalToWorld2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TestDiffuseSurface
        {
            public Vector4 albedoAndValid;
            public Vector4 emission;
            public Vector4 cardMinAndFirst;
            public Vector4 cardExtent;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TestRadiosityFeedbackProbe
        {
            public Vector4 positionAndDepth;
            public Vector4 normal;
        }

        [Test]
        public void RadiosityFeedbackProbeSetup_LiftsThinShellCardsToOuterSurface()
        {
            const float shellThickness = 0.6f;
            const float voxelSize = 0.3f;
            const float depth = 0.25f;
            const float scale = 0.5f;
            var translation = new Vector3(1.0f, 2.0f, 3.0f);

            var probes = DispatchPrepareRadiosityFeedbackProbes(
                cardSize: 32, shellThickness, voxelSize, depth, scale, translation, clearCellCenters: false);

            float expectedSolidY = translation.y + scale * (depth * 2.0f);
            float expectedLiftWS = scale * (0.5f * shellThickness + 0.25f * voxelSize);
            float expectedThinShellY = expectedSolidY + expectedLiftWS;
            float expectedEncodedDepth = 1.0f + depth;

            for (int i = 0; i < 64; i++)
            {
                var thin = probes[i];
                var solid = probes[64 + i];

                Assert.That(solid.positionAndDepth.y, Is.EqualTo(expectedSolidY).Within(1e-3f), $"Solid probe {i} Y");
                Assert.That(thin.positionAndDepth.y, Is.EqualTo(expectedThinShellY).Within(1e-3f), $"ThinShell probe {i} Y");
                Assert.That(thin.positionAndDepth.x, Is.EqualTo(solid.positionAndDepth.x).Within(1e-3f), $"Probe {i} X");
                Assert.That(thin.positionAndDepth.z, Is.EqualTo(solid.positionAndDepth.z).Within(1e-3f), $"Probe {i} Z");
                Assert.That(solid.positionAndDepth.w, Is.EqualTo(expectedEncodedDepth).Within(1e-3f), $"Solid probe {i} encoded depth");
                Assert.That(thin.positionAndDepth.w, Is.EqualTo(expectedEncodedDepth).Within(1e-3f), $"ThinShell probe {i} encoded depth");
                Assert.That(Vector3.Dot(new Vector3(thin.normal.x, thin.normal.y, thin.normal.z), Vector3.up), Is.GreaterThan(0.999f));
            }
        }

        [Test]
        public void RadiosityFeedbackProbeSetup_FallsBackToCoveredTexelWithinCell()
        {
            const float shellThickness = 0.6f;
            const float voxelSize = 0.3f;
            const float depth = 0.25f;
            const float scale = 0.5f;
            var translation = new Vector3(1.0f, 2.0f, 3.0f);

            // Clear every 8x8 cell center pixel so only surrounding texels inside each cell are covered.
            var probes = DispatchPrepareRadiosityFeedbackProbes(
                cardSize: 32, shellThickness, voxelSize, depth, scale, translation, clearCellCenters: true);

            float expectedSolidY = translation.y + scale * (depth * 2.0f);
            float expectedThinShellY = expectedSolidY + scale * (0.5f * shellThickness + 0.25f * voxelSize);
            float expectedEncodedDepth = 1.0f + depth;

            for (int i = 0; i < 64; i++)
            {
                var thin = probes[i];
                var solid = probes[64 + i];

                Assert.That(thin.positionAndDepth.w, Is.EqualTo(expectedEncodedDepth).Within(1e-3f), $"ThinShell fallback probe {i} depth");
                Assert.That(solid.positionAndDepth.w, Is.EqualTo(expectedEncodedDepth).Within(1e-3f), $"Solid fallback probe {i} depth");
                Assert.That(thin.positionAndDepth.y, Is.EqualTo(expectedThinShellY).Within(1e-3f), $"ThinShell fallback probe {i} Y");
                Assert.That(solid.positionAndDepth.y, Is.EqualTo(expectedSolidY).Within(1e-3f), $"Solid fallback probe {i} Y");
            }
        }

        private static TestRadiosityFeedbackProbe[] DispatchPrepareRadiosityFeedbackProbes(
            int cardSize,
            float shellThickness,
            float voxelSize,
            float depth,
            float scale,
            Vector3 translation,
            bool clearCellCenters)
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders are required.");

            const string shaderPath =
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/GlobalIllumination/SdfRadiosity.compute";
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(shaderPath);
            Assert.That(shader, Is.Not.Null, $"Missing compute shader at {shaderPath}");

            int kernel = shader.FindKernel("PrepareRadiosityFeedbackProbesCS");
            const int probesPerCard = 64;
            var localToWorld = Matrix4x4.TRS(translation, Quaternion.identity, new Vector3(scale, scale, scale));
            var worldToLocal = localToWorld.inverse;

            var fields = new[]
            {
                new TestMeshSdfField
                {
                    originAndVoxelSize = new Vector4(-2.0f, -1.0f, -2.0f, voxelSize),
                    dimX = 4u, dimY = 4u, dimZ = 4u, wordOffset = 0u,
                    signMode = 2u, pageOffset = 0xffffffffu, shellThickness = shellThickness, mostlyTwoSided = 1u,
                },
                new TestMeshSdfField
                {
                    originAndVoxelSize = new Vector4(-2.0f, -1.0f, -2.0f, voxelSize),
                    dimX = 4u, dimY = 4u, dimZ = 4u, wordOffset = 0u,
                    signMode = 1u, pageOffset = 0xffffffffu, shellThickness = shellThickness, mostlyTwoSided = 0u,
                },
            };

            var instances = new[]
            {
                new TestMeshSdfInstance
                {
                    worldToLocal0 = worldToLocal.GetRow(0),
                    worldToLocal1 = worldToLocal.GetRow(1),
                    worldToLocal2 = worldToLocal.GetRow(2),
                    fieldIndex = 0u,
                    layerMask = 1u,
                    distanceScale = scale,
                    previousLocalToWorld0 = localToWorld.GetRow(0),
                    previousLocalToWorld1 = localToWorld.GetRow(1),
                    previousLocalToWorld2 = localToWorld.GetRow(2),
                },
                new TestMeshSdfInstance
                {
                    worldToLocal0 = worldToLocal.GetRow(0),
                    worldToLocal1 = worldToLocal.GetRow(1),
                    worldToLocal2 = worldToLocal.GetRow(2),
                    fieldIndex = 1u,
                    layerMask = 1u,
                    distanceScale = scale,
                    previousLocalToWorld0 = localToWorld.GetRow(0),
                    previousLocalToWorld1 = localToWorld.GetRow(1),
                    previousLocalToWorld2 = localToWorld.GetRow(2),
                },
            };

            var surfaces = new[]
            {
                new TestDiffuseSurface
                {
                    albedoAndValid = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                    emission = Vector4.zero,
                    cardMinAndFirst = new Vector4(-2.0f, 0.0f, -2.0f, 1.0f),
                    cardExtent = new Vector4(4.0f, 2.0f, 4.0f, 1.0f),
                },
                new TestDiffuseSurface
                {
                    albedoAndValid = new Vector4(0.8f, 0.8f, 0.8f, 1.0f),
                    emission = Vector4.zero,
                    cardMinAndFirst = new Vector4(-2.0f, 0.0f, -2.0f, 1.0f),
                    cardExtent = new Vector4(4.0f, 2.0f, 4.0f, 1.0f),
                },
            };

            using var fieldsBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, fields.Length, Marshal.SizeOf<TestMeshSdfField>());
            using var instancesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, instances.Length, Marshal.SizeOf<TestMeshSdfInstance>());
            using var surfacesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, surfaces.Length, Marshal.SizeOf<TestDiffuseSurface>());
            using var localCardTable = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float) * 4);
            using var radiosityWork = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 6, sizeof(uint));
            using var finalOrder = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, sizeof(uint));
            using var probesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, probesPerCard * 2, Marshal.SizeOf<TestRadiosityFeedbackProbe>());

            fieldsBuffer.SetData(fields);
            instancesBuffer.SetData(instances);
            surfacesBuffer.SetData(surfaces);
            localCardTable.SetData(new[] { Vector4.zero });
            radiosityWork.SetData(new uint[] { 2u, 2u, 0u, 2u, 1u, 2u });
            finalOrder.SetData(new uint[] { 0u, 1u });

            Texture2DArray albedoDepth = null;
            Texture2DArray normalCoverage = null;
            try
            {
                albedoDepth = new Texture2DArray(cardSize, cardSize, 6, TextureFormat.RGBAHalf, false, true);
                normalCoverage = new Texture2DArray(cardSize, cardSize, 6, TextureFormat.RGBAHalf, false, true);
                var albedoPixels = new Color[cardSize * cardSize];
                var normalPixels = new Color[cardSize * cardSize];
                for (int i = 0; i < albedoPixels.Length; i++)
                {
                    albedoPixels[i] = new Color(0.8f, 0.8f, 0.8f, depth);
                    normalPixels[i] = new Color(0.5f, 1.0f, 0.5f, 1.0f);
                }
                if (clearCellCenters)
                {
                    for (int cy = 0; cy < 8; cy++)
                    for (int cx = 0; cx < 8; cx++)
                    {
                        int px = Math.Min((2 * cx + 1) * cardSize / 16, cardSize - 1);
                        int py = Math.Min((2 * cy + 1) * cardSize / 16, cardSize - 1);
                        normalPixels[py * cardSize + px] = new Color(0.0f, 0.0f, 0.0f, 0.0f);
                    }
                }
                for (int slice = 0; slice < 6; slice++)
                {
                    albedoDepth.SetPixels(albedoPixels, slice);
                    normalCoverage.SetPixels(normalPixels, slice);
                }
                albedoDepth.Apply(false, false);
                normalCoverage.Apply(false, false);

                var cmd = new CommandBuffer { name = "PrepareRadiosityFeedbackProbesThinShellTest" };
                try
                {
                    cmd.SetComputeBufferParam(shader, kernel, "_MeshSdfFields", fieldsBuffer);
                    cmd.SetComputeBufferParam(shader, kernel, "_MeshSdfInstances", instancesBuffer);
                    cmd.SetComputeBufferParam(shader, kernel, "_SdfDiffuseSurfaces", surfacesBuffer);
                    cmd.SetComputeBufferParam(shader, kernel, "_SdfLocalCardTable", localCardTable);
                    cmd.SetComputeBufferParam(shader, kernel, "_SdfRadiosityWork", radiosityWork);
                    cmd.SetComputeBufferParam(shader, kernel, "_SdfFinalLightingOrder", finalOrder);
                    cmd.SetComputeTextureParam(shader, kernel, "_SdfSurfaceAlbedoDepth", albedoDepth);
                    cmd.SetComputeTextureParam(shader, kernel, "_SdfSurfaceNormalCoverage", normalCoverage);
                    cmd.SetComputeBufferParam(shader, kernel, "_SdfRadiosityFeedbackProbesWrite", probesBuffer);
                    cmd.SetComputeIntParam(shader, "_SdfRadiosityFirstCard", 0);
                    cmd.SetComputeIntParam(shader, "_SdfDiffuseLayerMask", 1);
                    cmd.DispatchCompute(shader, kernel, 1, 1, 2);
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                finally
                {
                    cmd.Release();
                }

                var probes = new TestRadiosityFeedbackProbe[probesPerCard * 2];
                probesBuffer.GetData(probes);
                return probes;
            }
            finally
            {
                if (albedoDepth != null) UnityEngine.Object.DestroyImmediate(albedoDepth);
                if (normalCoverage != null) UnityEngine.Object.DestroyImmediate(normalCoverage);
            }
        }
    }
}
