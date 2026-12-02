using System;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests
{
    public sealed class VividSubstrateBufferContractTests
    {

        [Test]
        public void PixelHeader_PackUnpack_RoundTripsAllFieldsBitExactly()
        {
            var expected = new VividSubstratePixelHeader
            {
                Mode = VividSubstratePixelMode.MultiClosure,
                ClosureCount = 4u,
                TopologyOp = VividSubstrateTopologyOp.VerticalLayer,
                FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque
                    | VividSubstrateFeatureMask.Coat
                    | VividSubstrateFeatureMask.Anisotropy
                    | VividSubstrateFeatureMask.DualNormal,
                PayloadUintCount = 15u,
                Flags = VividSubstrateHeaderFlags.ReceiveDecals | VividSubstrateHeaderFlags.HasEmission,
                AbiVersion = VividSubstrateContract.AbiVersion,
            };

            uint packed = VividSubstrateContract.PackPixelHeader(expected);
            Assert.That(VividSubstrateContract.IsHeaderValid(packed), Is.True);

            VividSubstratePixelHeader unpacked = VividSubstrateContract.UnpackPixelHeader(packed);
            Assert.That(unpacked.Mode, Is.EqualTo(expected.Mode));
            Assert.That(unpacked.ClosureCount, Is.EqualTo(expected.ClosureCount));
            Assert.That(unpacked.TopologyOp, Is.EqualTo(expected.TopologyOp));
            Assert.That(unpacked.FeatureMask, Is.EqualTo(expected.FeatureMask));
            Assert.That(unpacked.PayloadUintCount, Is.EqualTo(expected.PayloadUintCount));
            Assert.That(unpacked.Flags, Is.EqualTo(expected.Flags));
            Assert.That(unpacked.AbiVersion, Is.EqualTo(expected.AbiVersion));
        }

        [Test]
        public void PixelHeader_Validation_RejectsEmptyErrorWrongAbiAndBudgetOverflow()
        {
            Assert.That(VividSubstrateContract.IsHeaderValid(0u), Is.False);

            var baseValid = new VividSubstratePixelHeader
            {
                Mode = VividSubstratePixelMode.SingleSimple,
                ClosureCount = 1u,
                TopologyOp = VividSubstrateTopologyOp.None,
                FeatureMask = VividSubstrateFeatureMask.OpenPBROpaque,
                PayloadUintCount = VividSubstrateContract.OpenPBRCoreUintCount,
                Flags = VividSubstrateHeaderFlags.None,
                AbiVersion = VividSubstrateContract.AbiVersion,
            };
            Assert.That(VividSubstrateContract.IsHeaderValid(VividSubstrateContract.PackPixelHeader(baseValid)), Is.True);

            var wrongAbi = baseValid;
            wrongAbi.AbiVersion = 2u;
            Assert.That(VividSubstrateContract.IsHeaderValid(VividSubstrateContract.PackPixelHeader(wrongAbi)), Is.False);

            var errorMode = baseValid;
            errorMode.Mode = VividSubstratePixelMode.Error;
            Assert.That(VividSubstrateContract.IsHeaderValid(VividSubstrateContract.PackPixelHeader(errorMode)), Is.False);

            var tooManyClosures = baseValid;
            tooManyClosures.ClosureCount = VividSubstrateContract.MaxClosuresPerPixel + 1u;
            Assert.That(VividSubstrateContract.IsHeaderValid(VividSubstrateContract.PackPixelHeader(tooManyClosures)), Is.False);

            var overflowBudget = baseValid;
            overflowBudget.PayloadUintCount = VividSubstrateContract.MaxSliceCount;
            Assert.That(VividSubstrateContract.IsHeaderValid(VividSubstrateContract.PackPixelHeader(overflowBudget)), Is.False);
        }

        [Test]
        public void SpecularIor_12BitQuantization_MeetsSubMilliErrorAcrossFullRange()
        {
            float[] testIors = { 1.0f, 1.33f, 1.45f, 1.5f, 1.77f, 2.0f, 2.417f, 2.5f, 3.0f };
            foreach (float ior in testIors)
            {
                uint packed = VividSubstrateContract.PackSpecularIor(ior);
                float unpacked = VividSubstrateContract.UnpackSpecularIor(packed);
                Assert.That(Mathf.Abs(unpacked - ior), Is.LessThan(0.0005f), $"IOR {ior}");
            }
        }

        [Test]
        public void SingleComplexV2_ExtensionBudgets_FitWithinDefault64ByteBudget()
        {
            Assert.That(
                VividSubstrateContract.ComputeSingleClosureTotalSlices(VividSubstrateFeatureMask.OpenPBROpaque),
                Is.EqualTo(6));
            Assert.That(
                VividSubstrateContract.ComputeSingleClosureTotalSlices(
                    VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Coat),
                Is.EqualTo(8));
            Assert.That(
                VividSubstrateContract.ComputeSingleClosureTotalSlices(
                    VividSubstrateFeatureMask.OpenPBROpaque
                    | VividSubstrateFeatureMask.Coat
                    | VividSubstrateFeatureMask.DualNormal),
                Is.EqualTo(9));
            Assert.That(
                VividSubstrateContract.ComputeSingleClosureTotalSlices(
                    VividSubstrateFeatureMask.OpenPBROpaque
                    | VividSubstrateFeatureMask.Coat
                    | VividSubstrateFeatureMask.DualNormal
                    | VividSubstrateFeatureMask.Fuzz
                    | VividSubstrateFeatureMask.Anisotropy),
                Is.EqualTo(VividSubstrateContract.SingleComplexMaxTotalSlices));
            Assert.That(
                VividSubstrateContract.SingleComplexMaxTotalSlices,
                Is.LessThanOrEqualTo(VividSubstrateContract.DefaultSliceCount),
                "All Phase 2.1 single-closure features combined must fit inside the default 64 B/px budget.");

            foreach (float ior in new[] { 1.0f, 1.33f, 1.5f, 1.6f, 2.0f, 3.0f })
            {
                uint q = VividSubstrateContract.PackCoatIor8(ior);
                float u = VividSubstrateContract.UnpackCoatIor8(q);
                Assert.That(Mathf.Abs(u - ior), Is.LessThan(0.005f), $"Coat IOR {ior}");
            }
        }

        [Test]
        public void MultiClosure_OperatorWord_PackUnpack_RoundTripsBitLayout()
        {
            var expected = new VividSubstrateOperatorDesc
            {
                OpKind = VividSubstrateTopologyOp.VerticalLayer,
                Weight = 0.75f,
                OpticalThickness = 1.85f,
                TransmittanceColorSrgb = new float3(0.9f, 0.45f, 0.2f),
            };

            uint packed = VividSubstrateContract.PackOperatorWord(in expected);
            VividSubstrateOperatorDesc unpacked = VividSubstrateContract.UnpackOperatorWord(packed);

            Assert.That(unpacked.OpKind, Is.EqualTo(VividSubstrateTopologyOp.VerticalLayer));
            Assert.That(Mathf.Abs(unpacked.Weight - expected.Weight), Is.LessThanOrEqualTo(1.0f / 255.0f + 1e-4f));
            Assert.That(
                Mathf.Abs(unpacked.OpticalThickness - expected.OpticalThickness),
                Is.LessThanOrEqualTo(VividSubstrateContract.MaxOpticalThickness / 127.0f + 1e-4f));
            Assert.That(Mathf.Abs(unpacked.TransmittanceColorSrgb.x - expected.TransmittanceColorSrgb.x), Is.LessThanOrEqualTo(1.0f / 31.0f + 1e-4f));
            Assert.That(Mathf.Abs(unpacked.TransmittanceColorSrgb.y - expected.TransmittanceColorSrgb.y), Is.LessThanOrEqualTo(1.0f / 31.0f + 1e-4f));
            Assert.That(Mathf.Abs(unpacked.TransmittanceColorSrgb.z - expected.TransmittanceColorSrgb.z), Is.LessThanOrEqualTo(1.0f / 31.0f + 1e-4f));

            var hMix = new VividSubstrateOperatorDesc
            {
                OpKind = VividSubstrateTopologyOp.HorizontalMix,
                Weight = 0.5f,
                OpticalThickness = 0.0f,
                TransmittanceColorSrgb = new float3(1.0f, 1.0f, 1.0f),
            };
            VividSubstrateOperatorDesc unpackedHMix = VividSubstrateContract.UnpackOperatorWord(
                VividSubstrateContract.PackOperatorWord(in hMix));
            Assert.That(unpackedHMix.OpKind, Is.EqualTo(VividSubstrateTopologyOp.HorizontalMix));
            Assert.That(unpackedHMix.OpticalThickness, Is.EqualTo(0.0f));
            Assert.That(unpackedHMix.TransmittanceColorSrgb.x, Is.EqualTo(1.0f));
        }

        [Test]
        public void MultiClosure_SliceBudgets_AndTopologyBudget_FitDefault64BAndMax96B()
        {
            // 2 core closures + 1 op = 1 + 1 + 10 = 12 uints = 48 B/px <= 64 B/px default
            int twoCoreSlices = VividSubstrateContract.ComputeMultiClosureTotalSlices(2);
            Assert.That(twoCoreSlices, Is.EqualTo(12));
            Assert.That(VividSubstrateContract.FitsSliceBudget(twoCoreSlices, VividSubstrateContract.DefaultSliceCount), Is.True);

            // 3 core closures + 2 ops = 1 + 2 + 15 = 18 uints = 72 B/px <= 96 B/px max
            int threeCoreSlices = VividSubstrateContract.ComputeMultiClosureTotalSlices(3);
            Assert.That(threeCoreSlices, Is.EqualTo(18));
            Assert.That(VividSubstrateContract.FitsSliceBudget(threeCoreSlices, VividSubstrateContract.MaxSliceCount), Is.True);

            // 4 core closures + 3 ops = 1 + 3 + 20 = 24 uints = 96 B/px == 96 B/px max
            int fourCoreSlices = VividSubstrateContract.ComputeMultiClosureTotalSlices(4);
            Assert.That(fourCoreSlices, Is.EqualTo(24));
            Assert.That(VividSubstrateContract.FitsSliceBudget(fourCoreSlices, VividSubstrateContract.MaxSliceCount), Is.True);

            // 2 closures with Coat + Anisotropy = 12 + 2 + 2 = 16 uints = 64 B/px == default budget
            ReadOnlySpan<VividSubstrateFeatureMask> twoExtended = stackalloc VividSubstrateFeatureMask[]
            {
                VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Anisotropy,
                VividSubstrateFeatureMask.OpenPBROpaque | VividSubstrateFeatureMask.Coat,
            };
            Assert.That(VividSubstrateContract.ComputeMultiClosureTotalSlices(twoExtended), Is.EqualTo(16));
            Assert.That(VividSubstrateContract.FitsSliceBudget(16, VividSubstrateContract.DefaultSliceCount), Is.True);

            // ClosureTopologyBudget.SubstrateMultiClosure = (4 closures, 3 operators)
            ClosureTopologyBudget budget = ClosureTopologyBudget.SubstrateMultiClosure;
            Assert.That(budget.MaxClosureCount, Is.EqualTo(4));
            Assert.That(budget.MaxOperatorCount, Is.EqualTo(3));
            Assert.That(budget.Allows(4, 3), Is.True);
            Assert.That(budget.Allows(5, 3), Is.False);
            Assert.That(budget.Allows(4, 4), Is.False);
        }

        [Test]
        public void StageM1_SharedSubstrateLifecycle_ContractAndFrameDataReset()
        {
            Assert.That(VividSubstrateContract.RasterClosureBufferUavSlot, Is.EqualTo(5));
            Assert.That(VividSubstrateContract.RasterClosureBufferVtCoexistUavSlot, Is.EqualTo(8));
            Assert.That(VividSubstrateContract.ClearClosureHeadersKernelName, Is.EqualTo("ClearSubstrateClosureHeaders"));

            var frameData = new VividSubstrateMaterialFrameData
            {
                Width = 1280,
                Height = 720,
                SliceCount = 16,
                HasSubstrateContent = true,
                HeadersClearedThisFrame = true,
                WriterCount = 2,
            };
            frameData.Reset();
            Assert.That(frameData.HasSubstrateContent, Is.False);
            Assert.That(frameData.HeadersClearedThisFrame, Is.False);
            Assert.That(frameData.WriterCount, Is.EqualTo(0));
            Assert.That(frameData.IsValid, Is.False);
        }

        [Test]
        public void StageM3_GPUDrivenStandardLit_RequiresSubstrateBuffer_ZeroAllocation()
        {
            var scene = new VividGPUDrivenSceneData();
            scene.MutableMaterialPrograms.Clear();
            scene.MutableMaterialPrograms.Add(new VividMaterialProgramData
            {
                Version = GPUDrivenMaterialCompiler.ProgramVersion,
                SurfaceProgramID = VividMaterialSurfaceProgramID.StandardSingleSlab,
            });
            scene.MutableMaterialRuntimeHeaders.Add(new VividMaterialRuntimeHeader
            {
                ProgramID = (VividMaterialProgramID) 0u,
                Flags = VividMaterialRuntimeFlags.None,
            });

            // Warmup
            for (int i = 0; i < 32; ++i)
                scene.RequiresSubstrateBuffer(0u);

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool requires = true;
            for (int i = 0; i < 128; ++i)
                requires &= scene.RequiresSubstrateBuffer(0u);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.That(requires, Is.True);
            Assert.That(allocated, Is.Zero);
            Assert.That(scene.HasSubstrateMaterial(), Is.True);

            var unlitHeader = scene.MutableMaterialRuntimeHeaders[0];
            unlitHeader.Flags = VividMaterialRuntimeFlags.Unlit;
            scene.MutableMaterialRuntimeHeaders[0] = unlitHeader;
            Assert.That(scene.RequiresSubstrateBuffer(0u), Is.False);
            Assert.That(scene.HasSubstrateMaterial(), Is.False);
        }

        [Test]
        public void Prepare_ResolveClassificationDeferred_ZeroManagedAllocation_WithSubstrateFrameData()
        {
            var resolvePass = new VisibilityBufferGBufferResolvePass();
            var gbufferPass = new GBufferPass();
            var classifyPass = new MaterialClassificationPass();
            var deferredPass = new DeferredLightingPass();
            try
            {
                var frameData = new ContextContainer();
                var cameraData = frameData.GetOrCreate<VividCameraData>();
                cameraData.actualWidth = 1280;
                cameraData.actualHeight = 720;
                var gpuDrivenData = frameData.GetOrCreate<VividGPUDrivenFrameData>();
                gpuDrivenData.requiresSubstrateBuffer = true;
                frameData.GetOrCreate<VividSubstrateMaterialFrameData>();

                // Warmup
                resolvePass.Prepare(frameData);
                gbufferPass.Prepare(frameData);
                classifyPass.Prepare(frameData);
                deferredPass.Prepare(frameData);

                long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 32; ++i)
                {
                    resolvePass.Prepare(frameData);
                    gbufferPass.Prepare(frameData);
                    classifyPass.Prepare(frameData);
                    deferredPass.Prepare(frameData);
                }
                long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
                Assert.That(allocatedBytes, Is.Zero, "Hot-path Prepare with VividSubstrateMaterialFrameData must allocate zero managed memory.");
            }
            finally
            {
                resolvePass.Dispose();
                gbufferPass.Dispose();
                classifyPass.Dispose();
                deferredPass.Dispose();
            }
        }

        [Test]
        public void HairClosure_PackUnpack_RoundTrips6SliceLayoutAndTier3Routing()
        {
            Assert.That((uint)VividSubstratePixelMode.Hair, Is.EqualTo(4u));
            Assert.That(VividSubstrateContract.HairCoreUintCount, Is.EqualTo(5));
            Assert.That(VividSubstrateContract.HairSingleTotalSlices, Is.EqualTo(6));
            Assert.That(
                VividSubstrateContract.FitsSliceBudget(
                    VividSubstrateContract.HairSingleTotalSlices,
                    VividSubstrateContract.DefaultSliceCount),
                Is.True,
                "6-slice (24 B/px) Hair closure must fit well within the default 16-slice (64 B/px) budget.");

            var header = new VividSubstratePixelHeader
            {
                Mode = VividSubstratePixelMode.Hair,
                ClosureCount = 1u,
                TopologyOp = VividSubstrateTopologyOp.None,
                FeatureMask = VividSubstrateFeatureMask.None,
                PayloadUintCount = VividSubstrateContract.HairCoreUintCount,
                Flags = VividSubstrateHeaderFlags.ReceiveDecals,
                AbiVersion = VividSubstrateContract.AbiVersion,
            };
            uint packedHeader = VividSubstrateContract.PackPixelHeader(in header);
            Assert.That(VividSubstrateContract.IsHeaderValid(packedHeader), Is.True);
            VividSubstratePixelHeader unpackedHeader = VividSubstrateContract.UnpackPixelHeader(packedHeader);
            Assert.That(unpackedHeader.Mode, Is.EqualTo(VividSubstratePixelMode.Hair));
            Assert.That(unpackedHeader.ClosureCount, Is.EqualTo(1u));
            Assert.That(unpackedHeader.PayloadUintCount, Is.EqualTo(5u));

            var expectedColorSrgb = new float3(0.86f, 0.69f, 0.49f);
            const float expectedAo = 0.82f;
            const float expectedRough = 0.32f;
            const float expectedRadialRough = 0.48f;
            const float expectedCuticleRad = 0.06f;
            const float expectedSpecular = 0.60f;
            const float expectedScatter = 0.85f;
            const float expectedBacklit = 0.75f;
            const float expectedMedullaWeight = 0.60f;
            const float expectedMedullaRough = 0.55f;
            const float expectedShellDepth = 0.65f;

            VividSubstrateContract.PackHairWords(
                expectedColorSrgb,
                expectedAo,
                expectedRough,
                expectedRadialRough,
                expectedCuticleRad,
                expectedSpecular,
                expectedScatter,
                expectedBacklit,
                expectedMedullaWeight,
                expectedMedullaRough,
                expectedShellDepth,
                out uint word0,
                out uint word1,
                out uint word3,
                out uint word4);

            VividSubstrateContract.UnpackHairWords(
                word0,
                word1,
                word3,
                word4,
                out VividSubstrateClosureType closureType,
                out uint hairFlags,
                out float3 colorSrgb,
                out float ao,
                out float rough,
                out float radialRough,
                out float cuticleRad,
                out float specular,
                out float scatter,
                out float backlit,
                out float medullaWeight,
                out float medullaRough,
                out float shellDepth);

            const float tol8 = 1.0f / 255.0f + 1e-4f;
            Assert.That(closureType, Is.EqualTo(VividSubstrateClosureType.Hair));
            Assert.That(hairFlags, Is.EqualTo(VividSubstrateContract.HairFlagDualScatter | VividSubstrateContract.HairFlagMedulla));
            Assert.That(Mathf.Abs(colorSrgb.x - expectedColorSrgb.x), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(colorSrgb.y - expectedColorSrgb.y), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(colorSrgb.z - expectedColorSrgb.z), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(ao - expectedAo), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(rough - expectedRough), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(radialRough - expectedRadialRough), Is.LessThanOrEqualTo(tol8));
            Assert.That(
                Mathf.Abs(cuticleRad - expectedCuticleRad),
                Is.LessThanOrEqualTo(VividSubstrateContract.HairMaxCuticleAngleRad / 255.0f + 1e-4f));
            Assert.That(Mathf.Abs(specular - expectedSpecular), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(scatter - expectedScatter), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(backlit - expectedBacklit), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(medullaWeight - expectedMedullaWeight), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(medullaRough - expectedMedullaRough), Is.LessThanOrEqualTo(tol8));
            Assert.That(Mathf.Abs(shellDepth - expectedShellDepth), Is.LessThanOrEqualTo(tol8));
        }
    }
}
