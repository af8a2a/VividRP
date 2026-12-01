using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests
{
    public sealed class CSMShadowResolvePassTests
    {
        private const string ResolveShaderPath =
            "Packages/com.vivid.render-pipelines/Shaders/Core/Private/CSMShadowResolve.compute";

        [Test]
        public void ResolveCSMFilteringQuality_MapsLegacyAndCurrentTiers()
        {
            Assert.That(
                CSMShadowResolvePass.ResolveCSMFilteringQuality((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Low),
                Is.EqualTo((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Low));
            Assert.That(
                CSMShadowResolvePass.ResolveCSMFilteringQuality((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Medium),
                Is.EqualTo((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Medium));
            Assert.That(
                CSMShadowResolvePass.ResolveCSMFilteringQuality((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.High),
                Is.EqualTo((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.High));
            Assert.That(
                CSMShadowResolvePass.ResolveCSMFilteringQuality((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.VeryHigh),
                Is.EqualTo((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.VeryHigh));
            Assert.That(
                CSMShadowResolvePass.ResolveCSMFilteringQuality((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Unreal),
                Is.EqualTo((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.High));
            Assert.That(
                CSMShadowResolvePass.ResolveCSMFilteringQuality(-1),
                Is.EqualTo((int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Medium));
        }

        [Test]
        public void CSMShadowResolveCompute_RemovesLegacyBendAndTiledKernels()
        {
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(ResolveShaderPath);
            Assert.That(shader, Is.Not.Null);

            string[] removedKernels =
            {
                "CSMShadowClearTiles",
                "CSMShadowClassifyTiles",
                "CSMShadowResolveTiles",
                "CSMShadowCopyFilterSource",
                "CSMShadowBilateralFilterH",
                "CSMShadowBilateralFilterV",
                "CSMShadowBendCompositeLow",
                "CSMShadowBendCompositeMedium",
                "CSMShadowBendCompositeHigh",
                "CSMShadowBendCompositeVeryHigh",
            };

            foreach (var kernelName in removedKernels)
                Assert.That(shader.HasKernel(kernelName), Is.False, $"Removed legacy kernel '{kernelName}' should not exist.");

            string[] retainedKernels =
            {
                "CSMShadowResolve",
                "VSMShadowResolve",
                "VSMShadowBilateralFilterH",
                "VSMShadowBilateralFilterV",
                "VSMShadowTemporalV",
            };

            foreach (var kernelName in retainedKernels)
                Assert.That(shader.HasKernel(kernelName), Is.True, $"Required kernel '{kernelName}' must remain available.");
        }
    }
}
