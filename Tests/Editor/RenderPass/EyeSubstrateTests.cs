using System.IO;
using System.Reflection;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.Tests
{
    public sealed class EyeSubstrateTests
    {
        [Test]
        public void SubstrateContract_EyeClosureWords_RoundTripWithinQuantizationTolerance()
        {
            Assert.That(VividSubstrateContract.EyeSingleTotalSlices, Is.EqualTo(9));
            Assert.That(VividSubstrateContract.EyeSingleTotalSlices, Is.LessThanOrEqualTo(VividSubstrateContract.DefaultSliceCount));

            var header = new VividSubstratePixelHeader
            {
                Mode = VividSubstratePixelMode.Eye,
                ClosureCount = 1u,
                TopologyOp = VividSubstrateTopologyOp.None,
                FeatureMask = VividSubstrateFeatureMask.Subsurface,
                PayloadUintCount = (uint)VividSubstrateContract.EyePayloadUintCount,
                Flags = VividSubstrateHeaderFlags.None,
                AbiVersion = VividSubstrateContract.AbiVersion,
            };

            uint packedHeader = VividSubstrateContract.PackPixelHeader(header);
            Assert.That(VividSubstrateContract.IsHeaderValid(packedHeader), Is.True);
            var unpackedHeader = VividSubstrateContract.UnpackPixelHeader(packedHeader);
            Assert.That(unpackedHeader.Mode, Is.EqualTo(VividSubstratePixelMode.Eye));
            Assert.That(unpackedHeader.PayloadUintCount, Is.EqualTo((uint)VividSubstrateContract.EyePayloadUintCount));

            float3 srcDiffuse = new float3(0.24f, 0.52f, 0.71f);
            VividSubstrateContract.PackEyeWords(
                srcDiffuse,
                ambientOcclusion: 0.88f,
                irisMask: 0.92f,
                causticStrength: 2.15f,
                scleraRoughness: 0.14f,
                corneaRoughness: 0.03f,
                corneaIor: 1.376f,
                irisShadow: 0.82f,
                scleraSubsurfaceWeight: 0.85f,
                out uint word0,
                out uint word1,
                out uint word5);

            VividSubstrateContract.UnpackEyeWords(
                word0,
                word1,
                word5,
                out var closureType,
                out float irisMask,
                out float causticStrength,
                out float scleraRoughness,
                out uint extUintCount,
                out float3 diffuseColorSrgb,
                out float ambientOcclusion,
                out float corneaRoughness,
                out float corneaIor,
                out float irisShadow,
                out float scleraSubsurfaceWeight);

            Assert.That(closureType, Is.EqualTo(VividSubstrateClosureType.Eye));
            Assert.That(extUintCount, Is.EqualTo((uint)VividSubstrateContract.SubsurfaceExtUintCount));
            Assert.That(irisMask, Is.EqualTo(0.92f).Within(0.01f));
            Assert.That(causticStrength, Is.EqualTo(2.15f).Within(0.02f));
            Assert.That(scleraRoughness, Is.EqualTo(0.14f).Within(0.01f));
            Assert.That(diffuseColorSrgb.x, Is.EqualTo(srcDiffuse.x).Within(0.01f));
            Assert.That(diffuseColorSrgb.y, Is.EqualTo(srcDiffuse.y).Within(0.01f));
            Assert.That(diffuseColorSrgb.z, Is.EqualTo(srcDiffuse.z).Within(0.01f));
            Assert.That(ambientOcclusion, Is.EqualTo(0.88f).Within(0.01f));
            Assert.That(corneaRoughness, Is.EqualTo(0.03f).Within(0.01f));
            Assert.That(corneaIor, Is.EqualTo(1.376f).Within(0.015f));
            Assert.That(irisShadow, Is.EqualTo(0.82f).Within(0.01f));
            Assert.That(scleraSubsurfaceWeight, Is.EqualTo(0.85f).Within(0.01f));
        }

        [Test]
        public void EyeShaderAndBsdf_ContainAllSubstrateEyeContracts()
        {
            string packageRoot = Path.GetFullPath("Packages/com.vivid.render-pipelines");
            string eyeShaderPath = Path.Combine(packageRoot, "Shaders/Material/Eye/Eye.shader");
            string eyeBsdfPath = Path.Combine(packageRoot, "Shaders/Core/Public/VividEyeBSDF.hlsl");
            string deferredLitPath = Path.Combine(packageRoot, "Shaders/Core/Public/VividDeferredLighting.hlsl");
            string subBufferPath = Path.Combine(packageRoot, "Shaders/Core/Public/VividSubstrateBuffer.hlsl");

            Assert.That(File.Exists(eyeShaderPath), Is.True, eyeShaderPath);
            Assert.That(File.Exists(eyeBsdfPath), Is.True, eyeBsdfPath);

            string shaderSrc = File.ReadAllText(eyeShaderPath);
            Assert.That(shaderSrc, Does.Contain("VividRP/Material/Eye/SubstrateEye"));
            Assert.That(shaderSrc, Does.Contain("VividPreDepth"));
            Assert.That(shaderSrc, Does.Contain("ShadowCaster"));
            Assert.That(shaderSrc, Does.Contain("VividGBuffer"));
            Assert.That(shaderSrc, Does.Contain("MotionVectors"));
            Assert.That(shaderSrc, Does.Contain("ReferencedPathtracingDXR"));
            Assert.That(shaderSrc, Does.Contain("VividWriteSubstrateEye"));
            Assert.That(shaderSrc, Does.Contain("VIVIDRP_STANDARD_LIT_UNITY_PER_MATERIAL_EXTENSION"));

            string bsdfSrc = File.ReadAllText(eyeBsdfPath);
            Assert.That(bsdfSrc, Does.Contain("VividEvaluateEyeDirect"));
            Assert.That(bsdfSrc, Does.Contain("VividEyeDielectricF0"));

            string deferredSrc = File.ReadAllText(deferredLitPath);
            Assert.That(deferredSrc, Does.Contain("VIVID_DEFERRED_ENABLE_SUBSTRATE_EYE"));
            Assert.That(deferredSrc, Does.Contain("TryEvaluateDeferredEyeLighting"));
            Assert.That(deferredSrc, Does.Contain("VIVID_SUBSTRATE_MODE_EYE"));

            string bufferSrc = File.ReadAllText(subBufferPath);
            Assert.That(bufferSrc, Does.Contain("VIVID_SUBSTRATE_MODE_EYE"));
            Assert.That(bufferSrc, Does.Contain("VividWriteSubstrateEye"));
            Assert.That(bufferSrc, Does.Contain("VividTryLoadSubstrateEye"));
        }

        [Test]
        public void EyeShader_IsSrpBatcherCompatible()
        {
            var shader = Shader.Find("VividRP/Material/Eye/SubstrateEye");
            Assert.That(shader, Is.Not.Null, "VividRP/Material/Eye/SubstrateEye shader not found.");

            var getCompatCode = typeof(ShaderUtil).GetMethod(
                "GetSRPBatcherCompatibilityCode",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(getCompatCode, Is.Not.Null, "ShaderUtil.GetSRPBatcherCompatibilityCode not found.");

            int compatCode = (int)getCompatCode.Invoke(null, new object[] { shader, 0 });
            Assert.That(compatCode, Is.EqualTo(0), "Eye.shader must be SRP Batcher compatible (code 0).");
        }
    }
}
