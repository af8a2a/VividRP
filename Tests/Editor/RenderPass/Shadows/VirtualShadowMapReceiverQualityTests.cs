using VividRP.Runtime.VirtualShadowMap;
using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests
{
    public sealed class VirtualShadowMapReceiverQualityTests
    {
        [Test]
        public void SMRTHistory_StableDescriptorAndCameraLookupAllocateNoManagedMemory()
        {
            var cameraObject = new GameObject("VSM history allocation test");
            var camera = cameraObject.AddComponent<Camera>();
            using var states = new CameraRelativeSystem<ScreenSpaceShadowPass.ShadowHistoryState>();
            var descriptor = RenderGraphTextureDesc.CreateColorTarget(33, 25,
                UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat);
            try
            {
                for (int i = 0; i < 64; i++)
                {
                    states.GetOrCreateBase(camera);
                    ScreenSpaceShadowPass.ConfigureHistoryDescriptor(descriptor, 33, 25);
                    CameraHistoryRenderGraphBridge.CreateDescriptor(descriptor);
                }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++)
                {
                    states.PurgeDestroyedCameras();
                    states.GetOrCreateBase(camera);
                    ScreenSpaceShadowPass.ConfigureHistoryDescriptor(descriptor, 33, 25);
                    CameraHistoryRenderGraphBridge.CreateDescriptor(descriptor);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(cameraObject); }
        }

        [Test]
        public void Volume_AlwaysUsesUESelectionAndClampsQualityInputs()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                Assert.That(settings.virtualShadowMapScreenDensity.value, Is.False);
                Assert.That(settings.virtualShadowMapTargetTexelPixels.value, Is.EqualTo(1));
                Assert.That(settings.virtualShadowMapResolutionLodBias.value, Is.EqualTo(-2f));
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(settings), Is.EqualTo(new Vector4(2, -2f, 0, 0)));
                settings.virtualShadowMapTargetTexelPixels.value = 0;
                settings.virtualShadowMapResolutionLodBias.value = -100;
                Assert.That(settings.virtualShadowMapTargetTexelPixels.value, Is.EqualTo(0.25f));
                Assert.That(settings.virtualShadowMapResolutionLodBias.value, Is.EqualTo(-4));
                settings.virtualShadowMapTargetTexelPixels.value = 100;
                settings.virtualShadowMapResolutionLodBias.value = 100;
                Assert.That(settings.virtualShadowMapTargetTexelPixels.value, Is.EqualTo(8));
                Assert.That(settings.virtualShadowMapResolutionLodBias.value, Is.EqualTo(4));
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(true, 1, -1).y, Is.EqualTo(-1f));
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(true, 1, -4).y, Is.EqualTo(-2f));
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(true, 1, 1).y, Is.EqualTo(1));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void PagePressure_IsIndependentOfLegacyDensityToggle()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                Assert.That(settings.virtualShadowMapPagePressure.value, Is.True);
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(settings).x, Is.EqualTo(2));
                settings.virtualShadowMapScreenDensity.value = true;
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(settings).x, Is.EqualTo(2));
                settings.virtualShadowMapPagePressure.value = false;
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(settings).x, Is.EqualTo(1));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void PagePressure_RespondsToDemandAndWaitsBeforeRecovering()
        {
            Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);
            var shader = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"));
            using var receiverMasks = new VirtualShadowMapReceiverMaskTestBuffers(shader);
            using var metadata = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16);
            using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            var state = new[] { new uint4(math.asuint(1f), 0, 800, 0), new uint4(0, 0, 0, math.asuint(1f)), uint4.zero };
            try
            {
                using var requestFlags = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
                requestFlags.SetData(new uint[1]);
                int clear = shader.FindKernel("VSMPrototypeClearReceiverRequests");
                shader.SetBuffer(clear, "_VSMPageRequestFlags", requestFlags);
                int reset = shader.FindKernel("VSMPrototypeResetReceiverFeedback");
                shader.SetBuffer(reset, "_VSMPageRequestFlags", requestFlags);
                metadata.SetData(new uint4[1]);
                pressure.SetData(state);
                shader.SetInt("_VSMPrototypePageTableEntryCount", 1);
                shader.SetInt("_VSMPrototypePhysicalPageCapacity", 1024);
                shader.SetInt("_VSMProjectionCount", 4);
                shader.SetVector("_VSMReceiverQuality", new Vector4(2, 1, .1f, 1));
                shader.SetBuffer(clear, "_VSMPrototypePageMetadata", metadata);
                shader.SetBuffer(clear, "_VSMPagePressureRW", pressure);
                shader.SetBuffer(reset, "_VSMPrototypePageMetadata", metadata);
                shader.SetBuffer(reset, "_VSMPagePressureRW", pressure);
                for (int frame = 0; frame < 59; frame++) shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(1f));
                Assert.That(state[0].y, Is.EqualTo(59u));
                shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(1f - 1f / 64));
                Assert.That(state[1].z, Is.EqualTo(math.asuint(1f)));

                // No receivers must not continuously improve quality based on silence.
                state[0] = new uint4(math.asuint(1f), 59, 0, 0);
                pressure.SetData(state);
                shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(1f));
                Assert.That(state[0].y, Is.Zero);

                state[0] = new uint4(math.asuint(1f), 60, 2048, 1024);
                pressure.SetData(state);
                shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(1.125f));
                Assert.That(state[0].y, Is.Zero);
                for (int frame = 0; frame < 64; frame++) shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(3f));

                state[0] = new uint4(math.asuint(.984375f), 60, 1400, 376);
                state[1] = new uint4(0, 0, math.asuint(1f), math.asuint(1f));
                state[2] = new uint4(0, 0, 0, 700);
                pressure.SetData(state);
                shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(1f));
                state[0].z = 700;
                state[0].w = 0;
                pressure.SetData(state);
                for (int frame = 0; frame < 180; frame++) shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.EqualTo(1f));
                shader.SetInt("_VSMPrototypePhysicalPageCapacity", 2048);
                for (int frame = 0; frame < 60; frame++) shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(math.asfloat(state[0].x), Is.LessThan(1f));

                shader.Dispatch(reset, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(state[0], Is.EqualTo(uint4.zero));
                Assert.That(math.asfloat(state[1].z), Is.LessThan(1f));
                state[0].x = math.asuint(2f);
                pressure.SetData(state);
                shader.SetVector("_VSMReceiverQuality", new Vector4(1, 1, .1f, 1));
                shader.Dispatch(clear, 1, 1, 1);
                pressure.GetData(state);
                Assert.That(state[0], Is.EqualTo(uint4.zero));
            }
            finally { UnityEngine.Object.DestroyImmediate(shader); }
        }

        [TestCase(4)]
        [TestCase(17)]
        public void PagePressure_CoarsensRequestsButNotSampling(int levelCount)
        {
            Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);
            var shader = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Tests/Editor/RenderPass/Shadows/VirtualShadowMapSamplingTests.compute"));
            using var receiverMasks = new VirtualShadowMapReceiverMaskTestBuffers(shader);
            using var projections = new GraphicsBuffer(GraphicsBuffer.Target.Structured, levelCount, VirtualShadowMapProjection.Stride);
            using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);
            using var inputs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 16);
            using var normals = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 16);
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2, 8);
            try
            {
                var data = new VirtualShadowMapProjection[levelCount];
                for (int i = 0; i < data.Length; i++)
                {
                    float size = 2 << i;
                    Matrix4x4 matrix = Matrix4x4.Scale(Vector3.one / size);
                    matrix.m03 = matrix.m13 = matrix.m23 = .5f;
                    data[i].WorldToShadow = matrix;
                    data[i].SelectionSphere = new Vector4(0, 0, 0, -2.56f * (1 << i));
                    data[i].Parameters = new Vector4(size / 512, 0, 0, 100);
                }
                projections.SetData(data);
                pressure.SetData(new[] { new uint4(math.asuint(2f), 0, 0, 0), uint4.zero, uint4.zero });
                inputs.SetData(new[] { new Vector4(1, 0, 0, 0), new Vector4(levelCount == 17 ? 43000 : 1, 0, 0, 0) });
                normals.SetData(new[] { new Vector4(1, 0, 0, 0), new Vector4(1, 0, .001f, 0) });
                int kernel = shader.FindKernel("InspectUEClipmapSelection");
                shader.SetBuffer(kernel, "_VSMProjections", projections);
                shader.SetBuffer(kernel, "_VSMPagePressure", pressure);
                shader.SetBuffer(kernel, "_SamplingInputs", inputs);
                shader.SetBuffer(kernel, "_SamplingNormals", normals);
                shader.SetBuffer(kernel, "_SamplingResults", results);
                shader.SetInt("_SamplingCount", 2);
                shader.SetInt("_VSMProjectionCount", levelCount);
                shader.SetInt("_VSMPrototypeVirtualResolution", 512);
                shader.SetInt("_CSMOutputWidth", 128);
                shader.SetInt("_CSMOutputHeight", 128);
                shader.SetVector("_VSMReceiverParameters", Vector4.zero);
                shader.SetMatrix("_VSMReceiverViewProjection", Matrix4x4.Rotate(Quaternion.Euler(0, 45, 0)));
                var output = new Vector2[2];
                shader.SetVector("_VSMReceiverQuality", new Vector4(1, 0, 0, 0));
                shader.Dispatch(kernel, 1, 1, 1);
                results.GetData(output);
                Assert.That(output[0].x, Is.EqualTo(0));
                Assert.That(output[1].x, Is.EqualTo(levelCount == 17 ? 16 : 0));
                shader.SetVector("_VSMReceiverQuality", new Vector4(2, 0, 0, 0));
                shader.Dispatch(kernel, 1, 1, 1);
                results.GetData(output);
                Assert.That(output[0], Is.EqualTo(new Vector2(0, 2)));
                Assert.That(output[1], Is.EqualTo(levelCount == 17 ? new Vector2(16, -1) : new Vector2(0, 2)));
            }
            finally { UnityEngine.Object.DestroyImmediate(shader); }
        }

        [Test]
        public void QualityUniformChanges_KeepProjectionBuffersPageOriginsAndGeneration()
        {
            var layout = new VirtualShadowMapClipmapLayout();
            using var projections = new VirtualShadowMapProjectionSet();
            using var cmd = new CommandBuffer();
            var bounds = new Bounds(Vector3.zero, Vector3.one * 100);
            layout.Update(Vector3.zero, Quaternion.identity, bounds, 150, 2048, 1, 1, 1, 2);
            projections.PrepareClipmaps(layout);
            projections.CommitRecordedLayout();
            var buffer = projections.Buffer;
            var generation = projections.Generation;
            var matrix = layout.Projections[0] * layout.Views[0];
            var origin = layout.OriginX[0];
            for (int i = -4; i <= 4; i++)
            {
                // The only quality input to rendering is a receiver uniform;
                // camera FOV/output-size matrices never enter the layout producer.
                var quality = VirtualShadowMapReceiverQuality.BuildParameters(true, 1, i);
                cmd.SetGlobalVector(VirtualShadowMapReceiverQuality.ParametersId, quality);
                layout.Update(Vector3.zero, Quaternion.identity, bounds, 150, 2048, 1, 1, 1, 2);
                projections.PrepareClipmaps(layout);
                Assert.That(projections.Buffer, Is.SameAs(buffer));
                Assert.That(projections.Generation, Is.EqualTo(generation));
                Assert.That(projections.RequiresRemap || projections.RequiresFeedbackReset, Is.False);
                Assert.That(layout.Projections[0] * layout.Views[0], Is.EqualTo(matrix));
                Assert.That(layout.OriginX[0], Is.EqualTo(origin));
            }
        }

        [Test]
        public void StableQualityParameterPreparation_AllocatesZeroBytes()
        {
            using var cmd = new CommandBuffer();
            for (int i = 0; i < 32; i++) RecordQuality(cmd);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 256; i++) RecordQuality(cmd);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void SMRT_ZeroAnglePreservesReferenceAndStableBindingDoesNotAllocate()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            using var cmd = new CommandBuffer();
            try
            {
                Assert.That(settings.virtualShadowMapSMRT.value, Is.True);
                settings.virtualShadowMapSMRT.value = false;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, .5f), Is.EqualTo(Vector4.zero));
                settings.virtualShadowMapSMRT.value = true;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, 0), Is.EqualTo(Vector4.zero));
                Vector4 parameters = VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, .5f);
                Assert.That(parameters.x, Is.EqualTo(7)); Assert.That(parameters.y, Is.EqualTo(8));
                Assert.That(parameters.w, Is.EqualTo(Mathf.Sin(.25f * Mathf.Deg2Rad)).Within(1e-7));
                var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute");
                Assert.That(shader, Is.Not.Null);
                for (int i = 0; i < 32; i++) RecordSMRT(cmd, settings, shader);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++) RecordSMRT(cmd, settings, shader);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(bytes, Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void UECoarsePageOffsets_KeepIntegerPrecisionAndStablePreparationAllocatesZeroBytes()
        {
            var layout = new VirtualShadowMapClipmapLayout();
            layout.Update(Vector3.zero, Quaternion.identity, new Bounds(Vector3.zero, Vector3.one * 100),
                150, 4096, 0, 1, 1, 2);
            // Relative offsets remain small even when absolute page origins exceed float precision.
            for (int i = 0; i < layout.Count; i++)
            {
                layout.OriginX[i] = (1L << (42 - i)) - 16 + i;
                layout.OriginY[i] = -(1L << (42 - i)) - 16 - i;
            }
            using var projections = new VirtualShadowMapProjectionSet();
            using var cmd = new CommandBuffer();
            for (int i = 0; i < 32; i++) { projections.PrepareClipmaps(layout); cmd.Clear(); projections.Upload(cmd); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 256; i++) { projections.PrepareClipmaps(layout); cmd.Clear(); projections.Upload(cmd); }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
            Graphics.ExecuteCommandBuffer(cmd);
            var offsets = new Unity.Mathematics.int2[layout.Count * layout.Count];
            projections.PageOffsetsBuffer.GetData(offsets);
            for (int a = 0; a < layout.Count; a++)
            for (int b = a; b < layout.Count; b++)
            {
                long scale = 1L << (b - a);
                Assert.That(offsets[a * layout.Count + b].x, Is.EqualTo(layout.OriginX[a] - layout.OriginX[b] * scale));
                Assert.That(offsets[a * layout.Count + b].y, Is.EqualTo(layout.OriginY[a] - layout.OriginY[b] * scale));
            }
        }

        [Test]
        public void SMRT_UEParametersAndPermutationAxes()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                settings.virtualShadowMapSMRT.value = true;
                var parameters = VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, 90);
                Assert.That(parameters, Is.EqualTo(new Vector4(7, 8, 1.5f, Mathf.Sin(45 * Mathf.Deg2Rad))));
                var smrtSettings = VirtualShadowMapReceiverQuality.BuildSMRTSettings(settings);
                Assert.That(smrtSettings.x, Is.EqualTo(.05f).Within(1e-7f));
                Assert.That(new Vector3(smrtSettings.y, smrtSettings.z, smrtSettings.w), Is.EqualTo(new Vector3(2, 1, 0)));
                foreach (bool slope in new[] { false, true })
                foreach (bool adaptive in new[] { false, true })
                foreach (int samples in new[] { 1, 2, 4, 8, 32 })
                    Assert.That(VirtualShadowMapReceiverQuality.SMRTPermutationIndex(samples, adaptive, slope),
                        Is.EqualTo((slope ? 6 : 0) + (adaptive ? 3 : 0) + (samples == 2 ? 1 : samples == 4 ? 2 : 0)));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void SMRT_SettingsBindingAllocatesNoManagedMemory()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSettings(null), Is.EqualTo(Vector4.zero));
                for (int i = 0; i < 32; i++) VirtualShadowMapReceiverQuality.BuildSMRTSettings(settings);
                Vector4 bound = default;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++) bound = VirtualShadowMapReceiverQuality.BuildSMRTSettings(settings);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(bytes, Is.Zero);
                Assert.That(bound.x, Is.EqualTo(.05f).Within(1e-7f));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [TestCase(0, 100)]
        [TestCase(5, 1)]
        [TestCase(5, 100)]
        [TestCase(5, 10000)]
        [TestCase(12.5f, 25)]
        public void SMRT_ExtrapolationMatchesUEForEquivalentDepthRanges(float ueSlope, float depthRangeMetres)
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                settings.virtualShadowMapSMRTExtrapolateMaxSlope.value = ueSlope;
                float boundSlope = VirtualShadowMapReceiverQuality.BuildSMRTSettings(settings).x;
                // Compare the shader's normalized-depth limit for the same physical range.
                float ueLimit = ueSlope / (depthRangeMetres * 100);
                float vividLimit = boundSlope / depthRangeMetres;
                Assert.That(vividLimit, Is.EqualTo(ueLimit).Within(Mathf.Max(1e-8f, ueLimit * 1e-6f)));
                Assert.That(boundSlope > 0, Is.EqualTo(ueSlope > 0));
                Assert.That(settings.virtualShadowMapSMRTExtrapolateMaxSlope.value, Is.EqualTo(ueSlope));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void SMRT_AdaptiveBindingRequiresActiveRaysAndAllocatesNoManagedMemory()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(null, Vector4.one), Is.False);
                settings.virtualShadowMapSMRT.value = false;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings,
                    VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, .5f)), Is.False);
                settings.virtualShadowMapSMRT.value = true;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings,
                    VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, 0)), Is.False);
                Vector4 parameters = VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, .5f);
                settings.virtualShadowMapSMRTAdaptiveRays.value = false;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings, parameters), Is.False);
                settings.virtualShadowMapSMRTAdaptiveRays.value = true;
                settings.virtualShadowMapSMRTTemporalDenoise.value = false;
                settings.screenSpaceShadowDenoise.value = false;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings, parameters), Is.True);
                for (int i = 0; i < 32; i++) VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings, parameters);
                int enabled = 0;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++)
                    if (VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings, parameters)) enabled++;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(bytes, Is.Zero);
                Assert.That(enabled, Is.EqualTo(256));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [TestCase("ScreenSpaceShadow")]
        [TestCase("VSMShadowResolve")]
        [TestCase("VSMShadowResolveAdaptive")]
        [TestCase("VSMShadowResolveHints")]
        [TestCase("VSMShadowResolveAdaptiveHints")]
        public void SMRT_StableExplicitBlueNoiseBindingDoesNotAllocate(string kernelName)
        {
            bool ownsBlueNoise = BlueNoise.Instance == null;
            BlueNoise.Initialize();
            using var cmd = new CommandBuffer();
            try
            {
                var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(
                    "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute");
                int kernel = shader.FindKernel(kernelName);
                var noise = BlueNoise.Instance;
                for (int i = 0; i < 32; i++) { cmd.Clear(); noise.Bind(cmd, shader, kernel); }
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++) { cmd.Clear(); noise.Bind(cmd, shader, kernel); }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(bytes, Is.Zero);
            }
            finally { if (ownsBlueNoise) BlueNoise.Cleanup(); }
        }

        [TestCase(8)]
        [TestCase(18)]
        [TestCase(24)]
        [TestCase(32)]
        [TestCase(72)]
        [TestCase(17)]
        [TestCase(31)]
        public void SMRTJoint_VisitsEveryBNDIndexAtEachJitterPhase(int phases)
        {
            for (int phase = 0; phase < phases; phase++)
            {
                var counts = new int[256];
                for (int cycle = 0; cycle < 256; cycle++)
                {
                    int frame = cycle * phases + phase;
                    int offset = VirtualShadowMapReceiverQuality.CalculateSMRTSampleIndexOffset(frame, phases);
                    counts[(frame + offset) & 255]++;
                    if ((phases & 1) != 0) Assert.That(offset, Is.Zero);
                }
                Assert.That(counts, Is.All.EqualTo(1), "Every index must occur once at a fixed jitter phase.");
            }
        }

        [Test]
        public void SMRTJoint_RequiresEnabledSMRTAndActiveTSRJitter()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            var go = new GameObject("SMRT joint sampling test", typeof(Camera), typeof(VividAdditionalCameraData));
            var camera = go.GetComponent<VividAdditionalCameraData>();
            try
            {
                camera.enableTSR = true;
                camera.SetTsrJitterData(Vector2.zero, 8);
                settings.virtualShadowMapSMRT.value = true;
                Assert.That(settings.virtualShadowMapSMRTJointSampling.value, Is.False);
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(settings, camera, 8), Is.Zero);
                settings.virtualShadowMapSMRTJointSampling.value = true;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(settings, camera, 8), Is.Zero);
                camera.ResetTsrJitterData();
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(settings, camera, 8), Is.Zero);
                camera.SetTsrJitterData(Vector2.zero, 8);
                camera.antialiasing = VividAntialiasingMode.TemporalAntiAliasing;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(settings, camera, 8), Is.Zero);
                camera.enableTSR = true;
                settings.virtualShadowMapSMRT.value = false;
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(settings, camera, 8), Is.Zero);
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(null, camera, 8), Is.Zero);
                Assert.That(VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(settings, null, 8), Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(settings); }
        }

        [TestCase(-1)]
        [TestCase(0)]
        [TestCase(1)]
        public void SMRTJoint_InactivePhaseCountsKeepTheOriginalIndex(int phases)
        {
            Assert.That(VirtualShadowMapReceiverQuality.CalculateSMRTSampleIndexOffset(int.MaxValue, phases), Is.Zero);
            Assert.That(VirtualShadowMapReceiverQuality.CalculateSMRTSampleIndexOffset(-1, 8), Is.Zero);
        }

        [Test]
        public void SMRTJoint_IndexRepeatsAfterACompleteJointPeriodNearFrameLimit()
        {
            const int period = 8 * 256;
            for (int frame = int.MaxValue - 8; frame < int.MaxValue; frame++)
            {
                uint index = ((uint)frame + (uint)VirtualShadowMapReceiverQuality.CalculateSMRTSampleIndexOffset(frame, 8)) & 255u;
                int earlier = frame - period;
                uint repeated = ((uint)earlier + (uint)VirtualShadowMapReceiverQuality.CalculateSMRTSampleIndexOffset(earlier, 8)) & 255u;
                Assert.That(index, Is.EqualTo(repeated));
            }
        }

        [Test]
        public void LegacyTransitionValues_DoNotEnableBlending()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                settings.virtualShadowMapTransition.value = .4f;
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(settings).z, Is.Zero);
                settings.virtualShadowMapCoverageTransition.Override(.05f);
                Assert.That(VirtualShadowMapReceiverQuality.BuildParameters(settings).z, Is.Zero);
                settings.virtualShadowMapCoverageTransition.value = 0;
                var parameters = VirtualShadowMapReceiverQuality.BuildParameters(settings);
                Assert.That(parameters.z, Is.Zero);
                Assert.That(parameters.w, Is.Zero);
                Assert.That(settings.virtualShadowMapTransition.value, Is.EqualTo(.4f));
                Assert.That(settings.virtualShadowMapViewCoverage.value, Is.False);
                Assert.That(settings.virtualShadowMapResolution.value, Is.EqualTo(16384));
                Assert.That(settings.virtualShadowMapSMRT.value, Is.True);
                Assert.That(settings.virtualShadowMapPhysicalPageBudget.value,
                    Is.EqualTo(VirtualShadowMapPrototypeRuntime.DefaultPhysicalPageCount));
                settings.virtualShadowMapPhysicalPageBudget.value = 10000;
                Assert.That(settings.virtualShadowMapPhysicalPageBudget.value, Is.EqualTo(VirtualShadowMapPrototypeRuntime.MaxPhysicalPageCount));
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); }
        }

        [TestCase(0, 4096, 1024, 1, 0)]
        [TestCase(-1, 4096, 1024, 1, -1)]
        [TestCase(-4, 4096, 1024, 1, -2)]
        [TestCase(0, 4096, 2048, 1, -1)]
        [TestCase(0, 8192, 1024, 2, 0)]
        [TestCase(0, 16384, 1024, 2, 1)]
        public void UEClipmapBias_NormalizesViewportAndProjectionBeforeClamp(float bias,
            int resolution, int width, float scale, float expected)
        {
            Assert.That(VirtualShadowMapReceiverQuality.BuildClipmapParameters(bias, true,
                resolution, width, scale), Is.EqualTo(new Vector4(2, expected, 0, 0)));
        }

        [Test]
        public void UEClipmapBias_StableCameraPreparationAllocatesZeroBytes()
        {
            var go = new GameObject("VSM clipmap bias allocation test");
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                var camera = new VividCameraData { camera = go.AddComponent<Camera>(), actualWidth = 1920 };
                for (int i = 0; i < 64; i++) VirtualShadowMapReceiverQuality.BuildParameters(settings, camera, 4096);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 1024; i++) VirtualShadowMapReceiverQuality.BuildParameters(settings, camera, 4096);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void UEClipmapBias_UsesDisplayWidthUnderTemporalUpscalingAndAllocatesZeroBytes()
        {
            var go = new GameObject("VSM upscaling width test", typeof(Camera), typeof(VividAdditionalCameraData));
            var cam = go.GetComponent<Camera>();
            cam.fieldOfView = 45f;
            cam.aspect = 16f / 9f;
            var acd = go.GetComponent<VividAdditionalCameraData>();
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            try
            {
                var cameraData = new VividCameraData
                {
                    camera = cam,
                    additionalData = acd,
                    actualWidth = 1130,
                    pixelWidth = 1920,
                };

                acd.antialiasing = VividAntialiasingMode.None;
                Assert.That(VirtualShadowMapReceiverQuality.ResolveClipmapViewportWidth(cameraData), Is.EqualTo(1130));
                Vector4 nonTemporalBias = VirtualShadowMapReceiverQuality.BuildParameters(settings, cameraData, 16384);

                acd.antialiasing = VividAntialiasingMode.TemporalSuperResolution;
                Assert.That(VirtualShadowMapReceiverQuality.ResolveClipmapViewportWidth(cameraData), Is.EqualTo(1920));
                Vector4 upscaledBias = VirtualShadowMapReceiverQuality.BuildParameters(settings, cameraData, 16384);

                cameraData.actualWidth = 1920;
                Vector4 nativeBias = VirtualShadowMapReceiverQuality.BuildParameters(settings, cameraData, 16384);

                Assert.That(upscaledBias.y, Is.EqualTo(nativeBias.y).Within(1e-6f),
                    "TSR upscaling must select the same clipmap LOD bias as native display width.");
                Assert.That(upscaledBias.y, Is.LessThan(nonTemporalBias.y - 0.7f),
                    "TSR Balanced (1130px) must not incur the +0.765 coarser render-scale penalty.");

                cameraData.actualWidth = 1130;
                cameraData.pixelWidth = 0;
                Assert.That(VirtualShadowMapReceiverQuality.ResolveClipmapViewportWidth(cameraData), Is.EqualTo(1130));

                cameraData.pixelWidth = 1920;
                for (int i = 0; i < 32; i++) VirtualShadowMapReceiverQuality.BuildParameters(settings, cameraData, 16384);
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 256; i++) VirtualShadowMapReceiverQuality.BuildParameters(settings, cameraData, 16384);
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(settings); UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void VSMDenoiseGating_SkipsTemporalAAAndActivatesWithoutTemporalAAZeroAlloc()
        {
            var settings = ScriptableObject.CreateInstance<VirtualShadowMapVolume>();
            var go = new GameObject("VSM denoise gating test", typeof(Camera), typeof(VividAdditionalCameraData));
            var camera = go.GetComponent<VividAdditionalCameraData>();
            var activeSmrt = new Vector4(7, 8, 1.5f, 0.00436f);
            try
            {
                camera.antialiasing = VividAntialiasingMode.None;
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMDenoise(settings, camera), Is.False);
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, activeSmrt), Is.False);

                settings.screenSpaceShadowDenoise.value = true;
                settings.virtualShadowMapSMRTTemporalDenoise.value = true;
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMDenoise(settings, camera), Is.True);
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, activeSmrt), Is.True);
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, Vector4.zero), Is.False);

                camera.antialiasing = VividAntialiasingMode.CMAA2;
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMDenoise(settings, camera), Is.True);
                Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, activeSmrt), Is.True);

                foreach (var temporalMode in new[]
                {
                    VividAntialiasingMode.TemporalAntiAliasing,
                    VividAntialiasingMode.TemporalSuperResolution,
                    VividAntialiasingMode.SpatialTemporalPostProcessing,
                    VividAntialiasingMode.FidelityFXSuperResolution3,
                })
                {
                    camera.antialiasing = temporalMode;
                    Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMDenoise(settings, camera), Is.False);
                    Assert.That(ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, activeSmrt), Is.False);
                }

                camera.antialiasing = VividAntialiasingMode.None;
                for (int i = 0; i < 32; i++)
                    ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, activeSmrt);
                long before = GC.GetAllocatedBytesForCurrentThread();
                int enabled = 0;
                for (int i = 0; i < 256; i++)
                    if (ScreenSpaceShadowPass.ShouldEnableVSMTemporalDenoise(settings, camera, activeSmrt)) enabled++;
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                Assert.That(allocated, Is.Zero);
                Assert.That(enabled, Is.EqualTo(256));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); UnityEngine.Object.DestroyImmediate(settings); }
        }

        [Test]
        public void VSMNonTAAFilterAndHardPCF_ExecuteCleanlyOnGPU()
        {
            Assume.That(VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform(), Is.True);
            var shader = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/ScreenSpaceShadow.compute"));
            var upload = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<ComputeShader>(
                "Packages/com.vivid.render-pipelines/Tests/Editor/RenderPass/Shadows/VirtualShadowMapSamplingTests.compute"));
            Assert.That(shader, Is.Not.Null);
            Assert.That(upload, Is.Not.Null);

            const int width = 32;
            const int height = 16;
            const int res = 64;
            const int pageSize = 16;
            const int pagesPerAxis = res / pageSize;
            const uint kValid = 0x80000000u;

            var depthTex = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R32_SFloat) { enableRandomWrite = true };
            var gb1Tex = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat) { enableRandomWrite = true };
            var shadowTex = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R16_SFloat) { enableRandomWrite = true };
            var filterTex = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R16_SFloat) { enableRandomWrite = true };
            var histPrev = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat) { enableRandomWrite = true };
            var histCurr = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat) { enableRandomWrite = true };
            var depthHistPrev = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R32_SFloat) { enableRandomWrite = true };
            var depthHistCurr = new RenderTexture(width, height, 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R32_SFloat) { enableRandomWrite = true };
            var pool = new RenderTexture(new RenderTextureDescriptor(pageSize, pageSize)
            {
                graphicsFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R32_UInt,
                depthStencilFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.None,
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = 2,
                enableRandomWrite = true,
                msaaSamples = 1,
            });
            depthTex.Create(); gb1Tex.Create(); shadowTex.Create(); filterTex.Create();
            histPrev.Create(); histCurr.Create(); depthHistPrev.Create(); depthHistCurr.Create();
            pool.Create();

            using var poolUploadBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pageSize * pageSize * 2, sizeof(uint));
            using var pageTable = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pagesPerAxis * pagesPerAxis, sizeof(uint));
            using var pageMeta = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pagesPerAxis * pagesPerAxis, sizeof(uint) * 4);
            using var possibleLevels = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pagesPerAxis * pagesPerAxis, sizeof(uint));
            using var physMasks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint) * 2);
            using var pageOffsets = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(int) * 2);
            using var pressure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, sizeof(uint) * 4);
            using var projSet = new VirtualShadowMapProjectionSet();
            using var cmd = new CommandBuffer();

            bool ownsBlueNoise = BlueNoise.Instance == null;
            BlueNoise.Initialize();
            Vector4 prevZBufferParams = Shader.GetGlobalVector("_ZBufferParams");

            try
            {
                // Populate uniform flat receiver plane (deviceDepth = 0.5, normal = +Y encoded in Oct = (0.5, 0.5))
                var depthSrc = new Texture2D(width, height, UnityEngine.Experimental.Rendering.GraphicsFormat.R32_SFloat, UnityEngine.Experimental.Rendering.TextureCreationFlags.None);
                var gb1Src = new Texture2D(width, height, UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat, UnityEngine.Experimental.Rendering.TextureCreationFlags.None);
                var depthPixels = new float[width * height];
                var gb1Pixels = new Color[width * height];
                Array.Fill(depthPixels, 0.5f);
                Array.Fill(gb1Pixels, new Color(0.5f, 0.5f, 0f, 1f));
                depthSrc.SetPixelData(depthPixels, 0); depthSrc.Apply(false, false);
                gb1Src.SetPixels(gb1Pixels); gb1Src.Apply(false, false);
                Graphics.CopyTexture(depthSrc, depthTex);
                Graphics.CopyTexture(gb1Src, gb1Tex);
                UnityEngine.Object.DestroyImmediate(depthSrc);
                UnityEngine.Object.DestroyImmediate(gb1Src);

                // Populate physical page 0 (16x16x2) with a sharp vertical shadow edge at x = 8
                // In reversed-Z, 0.99 is near the light (occluder -> shadowed) and 0.01 is far (clear -> lit).
                var poolPixels = new uint[pageSize * pageSize * 2];
                uint occluderDepth = math.asuint(0.99f);
                uint clearDepth = math.asuint(0.01f);
                for (int slice = 0; slice < 2; slice++)
                    for (int y = 0; y < pageSize; y++)
                        for (int x = 0; x < pageSize; x++)
                            poolPixels[slice * pageSize * pageSize + y * pageSize + x] = x < pageSize / 2 ? occluderDepth : clearDepth;
                poolUploadBuf.SetData(poolPixels);
                int uploadK = upload.FindKernel("UploadUnifiedPool");
                upload.SetBuffer(uploadK, "_TestStaticData", poolUploadBuf);
                upload.SetTexture(uploadK, "_TestPhysicalPool", pool);
                upload.Dispatch(uploadK, pageSize / 8, pageSize / 8, 2);

                // Map all 16 virtual pages natively to physical page (0,0)
                var pt = new uint[pagesPerAxis * pagesPerAxis];
                Array.Fill(pt, kValid);
                pageTable.SetData(pt);
                pageMeta.SetData(new uint4[pagesPerAxis * pagesPerAxis]);
                possibleLevels.SetData(new uint[pagesPerAxis * pagesPerAxis]);
                physMasks.SetData(new[] { new uint2(uint.MaxValue, uint.MaxValue) });
                pageOffsets.SetData(new[] { int2.zero });
                pressure.SetData(new uint4[3]);

                // Build a 1-level directional clipmap looking straight down (-Y) centered at origin
                var layout = new VirtualShadowMapClipmapLayout();
                layout.Update(Vector3.zero, Quaternion.Euler(90f, 0f, 0f), new Bounds(Vector3.zero, Vector3.one * 20f),
                    50f, res, 6, 0f, 1ul, 2ul, 0f, null, 6, 100f);
                projSet.PrepareClipmaps(layout);
                projSet.Upload(cmd);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                // Use a real Unity ortho camera looking down (-Y) so worldToCameraMatrix uses Unity's exact -Z handedness.
                // Camera spans X in [0.14, 1.14] across page 2's midpoint X = 0.64 (texel 8); deviceDepth = 0.5 lands at y = 0.
                var camGo = new GameObject("VSM GPU test camera", typeof(Camera));
                Matrix4x4 camView, gpuProj;
                try
                {
                    camGo.transform.SetPositionAndRotation(new Vector3(0.64f, 5.05f, 0f), Quaternion.Euler(90f, 0f, 0f));
                    var testCam = camGo.GetComponent<Camera>();
                    testCam.orthographic = true;
                    testCam.orthographicSize = 0.25f;
                    testCam.aspect = (float)width / height;
                    testCam.nearClipPlane = 0.1f;
                    testCam.farClipPlane = 10f;
                    camView = testCam.worldToCameraMatrix;
                    gpuProj = GL.GetGPUProjectionMatrix(testCam.projectionMatrix, true);
                }
                finally { UnityEngine.Object.DestroyImmediate(camGo); }
                Matrix4x4 vp = gpuProj * camView;
                Matrix4x4 invVP = vp.inverse;

                int resolveK = shader.FindKernel("VSMShadowResolve");
                int bilatHK = shader.FindKernel("VSMShadowBilateralFilterH");
                int bilatVK = shader.FindKernel("VSMShadowBilateralFilterV");
                int tempVK = shader.FindKernel("VSMShadowTemporalV");

                shader.SetInt("_CSMOutputWidth", width);
                shader.SetInt("_CSMOutputHeight", height);
                shader.SetInt("_VSMPrototypeEnabled", 1);
                shader.SetInt("_VSMPrototypeRequestEnabled", 0);
                shader.SetInt("_VSMPrototypePageSize", pageSize);
                shader.SetInt("_VSMPrototypeVirtualResolution", res);
                shader.SetInt("_VSMPrototypePagesPerAxis", pagesPerAxis);
                shader.SetInt("_VSMPrototypePhysicalPagesPerRow", 1);
                shader.SetInt("_VSMProjectionCount", 1);
                shader.SetInt("_VSMReceiverMaskEnabled", 0);
                shader.SetInt("_VSMAvailableLevelHintsEnabled", 0);
                shader.SetInt("_CSMFrameIndex", 1);
                shader.SetMatrix("_CSMInvViewProjMatrix", invVP);
                shader.SetMatrix("_VSMReceiverViewProjection", vp);
                shader.SetMatrix("_VSMPreviousViewProjection", vp);
                shader.SetMatrix("_VSMPreviousView", camView);
                shader.SetMatrix("_VSMCurrentView", camView);
                Shader.SetGlobalVector("_ZBufferParams", new Vector4(99f, 1f, 9.9f, 0.1f));
                shader.SetVector("_VSMReceiverOffsetParameters", Vector4.zero);
                shader.SetVector("_VSMReceiverViewForward", -camView.GetRow(2));
                shader.SetVector("_VSMReceiverQuality", new Vector4(1, 0, 0, 0));
                shader.SetVector("_VSMSMRTParameters", Vector4.zero);
                shader.SetVector("_VSMSMRTSettings", Vector4.zero);
                shader.SetVector("_VSMHistoryParameters", new Vector4(0, 0, 4, 0));

                BlueNoise.Instance.Bind(cmd, shader, resolveK);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Clear();

                shader.SetTexture(resolveK, "_DepthTexture", depthTex);
                shader.SetTexture(resolveK, "_GBuffer1", gb1Tex);
                shader.SetInt("_SubstrateClosureBufferEnabled", 0);
                shader.SetTexture(resolveK, "_SubstrateClosureBuffer",
                    VividSubstrateMaterialFrameData.GetOrCreateDummyClosureBuffer());
                shader.SetTexture(resolveK, "_VSMPhysicalPagePool", pool);
                shader.SetTexture(resolveK, "_DirectionalShadowTexture", shadowTex);
                shader.SetBuffer(resolveK, "_VSMProjections", projSet.Buffer);
                shader.SetBuffer(resolveK, "_VSMClipmapPageOffsets", pageOffsets);
                shader.SetBuffer(resolveK, "_VSMPrototypePageTable", pageTable);
                shader.SetBuffer(resolveK, "_VSMPrototypePageMetadata", pageMeta);
                shader.SetBuffer(resolveK, "_VSMPossibleMappedLevels", possibleLevels);
                shader.SetBuffer(resolveK, "_VSMPhysicalReceiverMasks", physMasks);
                shader.SetBuffer(resolveK, "_VSMPagePressure", pressure);

                float[] ReadShadow(RenderTexture rt)
                {
                    var req = AsyncGPUReadback.Request(rt, 0, TextureFormat.RFloat);
                    req.WaitForCompletion();
                    Assert.That(req.hasError, Is.False);
                    return req.GetData<float>().ToArray();
                }

                // 1) Hard 1-tap mode (PCF = 0): strictly binary 0 or 1
                shader.SetVector("_VSMReceiverParameters", new Vector4(0, 0, 0, 0));
                shader.Dispatch(resolveK, width / 8, height / 8, 1);
                float[] hard = ReadShadow(shadowTex);
                int hardFrac = 0, hardZero = 0, hardOne = 0;
                foreach (float v in hard)
                {
                    Assert.That(float.IsFinite(v), Is.True);
                    if (v <= 0.001f) hardZero++;
                    else if (v >= 0.999f) hardOne++;
                    else hardFrac++;
                }
                Assert.That(hardZero, Is.GreaterThan(0));
                Assert.That(hardOne, Is.GreaterThan(0));
                Assert.That(hardFrac, Is.Zero, "Hard 1-tap mode must produce binary visibility.");

                // 2) Hard 3x3 receiver-plane PCF mode (PCF = 1): smooth fractional transition at edge
                shader.SetVector("_VSMReceiverParameters", new Vector4(1, 0, 0, 0));
                shader.Dispatch(resolveK, width / 8, height / 8, 1);
                float[] pcf = ReadShadow(shadowTex);
                int pcfFrac = 0;
                foreach (float v in pcf)
                {
                    Assert.That(v, Is.InRange(0f, 1f));
                    if (v > 0.05f && v < 0.95f) pcfFrac++;
                }
                Assert.That(pcfFrac, Is.GreaterThan(0), "3x3 area-weighted PCF must produce fractional anti-aliased edge values.");

                // 3) Bilateral H + V and Temporal V passes execute cleanly and produce bounded finite outputs
                shader.SetTexture(bilatHK, "_DepthTexture", depthTex);
                shader.SetTexture(bilatHK, "_GBuffer1", gb1Tex);
                shader.SetTexture(bilatHK, "_CSMShadowFilterSource", shadowTex);
                shader.SetTexture(bilatHK, "_CSMShadowFilterTexture", filterTex);
                shader.Dispatch(bilatHK, width / 8, height / 8, 1);

                shader.SetTexture(bilatVK, "_DepthTexture", depthTex);
                shader.SetTexture(bilatVK, "_GBuffer1", gb1Tex);
                shader.SetTexture(bilatVK, "_CSMShadowFilterSource", filterTex);
                shader.SetTexture(bilatVK, "_CSMShadowFilterTexture", shadowTex);
                shader.Dispatch(bilatVK, width / 8, height / 8, 1);
                float[] bilat = ReadShadow(shadowTex);
                int bilatFrac = 0;
                foreach (float v in bilat)
                {
                    Assert.That(v, Is.InRange(0f, 1f));
                    if (v > 0.05f && v < 0.95f) bilatFrac++;
                }
                Assert.That(bilatFrac, Is.GreaterThanOrEqualTo(pcfFrac), "Bilateral filter must preserve/smooth shadow edge without corruption.");

                // Temporal V (2 frames: frame 1 seeds history, frame 2 reprojects and accumulates)
                shader.SetTexture(tempVK, "_DepthTexture", depthTex);
                shader.SetTexture(tempVK, "_GBuffer1", gb1Tex);
                shader.SetTexture(tempVK, "_CSMShadowFilterSource", filterTex);
                shader.SetTexture(tempVK, "_CSMShadowFilterTexture", shadowTex);
                shader.SetBuffer(tempVK, "_VSMPagePressure", pressure);
                shader.SetTexture(tempVK, "_VSMHistoryPrevious", histPrev);
                shader.SetTexture(tempVK, "_VSMDepthPrevious", depthHistPrev);
                shader.SetTexture(tempVK, "_VSMHistoryCurrent", histCurr);
                shader.SetTexture(tempVK, "_VSMDepthCurrent", depthHistCurr);
                shader.SetVector("_VSMHistoryParameters", new Vector4(0, 0, 4, 0));
                shader.Dispatch(tempVK, width / 8, height / 8, 1);

                shader.SetTexture(tempVK, "_VSMHistoryPrevious", histCurr);
                shader.SetTexture(tempVK, "_VSMDepthPrevious", depthHistCurr);
                shader.SetTexture(tempVK, "_VSMHistoryCurrent", histPrev);
                shader.SetTexture(tempVK, "_VSMDepthCurrent", depthHistPrev);
                shader.SetVector("_VSMHistoryParameters", new Vector4(1, 0, 4, 0));
                shader.Dispatch(tempVK, width / 8, height / 8, 1);

                float[] temporal = ReadShadow(shadowTex);
                foreach (float v in temporal)
                    Assert.That(v, Is.InRange(0f, 1f));
            }
            finally
            {
                Shader.SetGlobalVector("_ZBufferParams", prevZBufferParams);
                if (ownsBlueNoise) BlueNoise.Cleanup();
                UnityEngine.Object.DestroyImmediate(depthTex);
                UnityEngine.Object.DestroyImmediate(gb1Tex);
                UnityEngine.Object.DestroyImmediate(shadowTex);
                UnityEngine.Object.DestroyImmediate(filterTex);
                UnityEngine.Object.DestroyImmediate(histPrev);
                UnityEngine.Object.DestroyImmediate(histCurr);
                UnityEngine.Object.DestroyImmediate(depthHistPrev);
                UnityEngine.Object.DestroyImmediate(depthHistCurr);
                UnityEngine.Object.DestroyImmediate(pool);
                UnityEngine.Object.DestroyImmediate(upload);
                UnityEngine.Object.DestroyImmediate(shader);
            }
        }

        private static void RecordSMRT(CommandBuffer cmd, VirtualShadowMapVolume settings, ComputeShader shader)
        {
            cmd.Clear();
            cmd.SetComputeVectorParam(shader, VirtualShadowMapReceiverQuality.SMRTParametersId,
                VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, .5f));
            cmd.SetComputeVectorParam(shader, VirtualShadowMapReceiverQuality.SMRTSettingsId,
                VirtualShadowMapReceiverQuality.BuildSMRTSettings(settings));
        }

        private static void RecordQuality(CommandBuffer cmd)
        {
            cmd.Clear();
            cmd.SetGlobalVector(VirtualShadowMapReceiverQuality.ParametersId,
                VirtualShadowMapReceiverQuality.BuildParameters(true, 1, -1));
            cmd.SetGlobalMatrix(VirtualShadowMapReceiverQuality.ViewProjectionId, Matrix4x4.identity);
        }
    }
}
