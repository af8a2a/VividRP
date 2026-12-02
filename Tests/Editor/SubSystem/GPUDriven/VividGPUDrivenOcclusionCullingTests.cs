using NUnit.Framework;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.Tests
{
    public sealed class VividGPUDrivenOcclusionCullingTests
    {
        [TestCase(1, 1)]
        [TestCase(2, 2)]
        [TestCase(3, 2)]
        [TestCase(1080, 11)]
        [TestCase(1920, 11)]
        public void CalculateMipCount_MatchesHardwareMipChain(int dimension, int expectedMipCount)
        {
            Assert.That(
                VividGPUDrivenOcclusionHistorySystem.CalculateMipCount(dimension, dimension),
                Is.EqualTo(expectedMipCount));
        }

        [TestCase(1)]
        [TestCase(1080)]
        [TestCase(1920)]
        public void CalculateTextureDimension_DoesNotPowerOfTwoPadHistory(int dimension)
        {
            Assert.That(
                VividGPUDrivenOcclusionHistorySystem.CalculateTextureDimension(dimension),
                Is.EqualTo(dimension));
        }

        [Test]
        public void CalculateMipCount_CapsAtSpdMipLimit()
        {
            Assert.That(
                VividGPUDrivenOcclusionHistorySystem.CalculateMipCount(8192, 8192),
                Is.EqualTo(13));
        }

        [Test]
        public void GPUDrivenFrameData_ResetClearsOcclusionObservationState()
        {
            var frameData = new VividGPUDrivenFrameData
            {
                occlusionCullingEnabled = true,
                occlusionHistoryValid = true,
                occlusionObservationMode = true,
            };

            frameData.Reset();

            Assert.That(frameData.occlusionCullingEnabled, Is.False);
            Assert.That(frameData.occlusionHistoryValid, Is.False);
            Assert.That(frameData.occlusionObservationMode, Is.False);
            Assert.That(frameData.occludedInstanceTasksBuffer, Is.Null);
            Assert.That(frameData.occludedInstanceArgsBuffer, Is.Null);
            Assert.That(frameData.occludedHierarchyNodeTasksBuffer, Is.Null);
            Assert.That(frameData.occludedHierarchyNodeArgsBuffer, Is.Null);
            Assert.That(frameData.softwareRasterizationEnabled, Is.False);
            Assert.That(frameData.softwareRasterMaxClusterPixels, Is.Zero);
            Assert.That(frameData.swVisibleMeshletRenderRequestsBuffer, Is.Null);
            Assert.That(frameData.swRecoveredMeshletRenderRequestsBuffer, Is.Null);
        }

        [Test]
        public void GPUDrivenSettingsVolume_ResolvesSoftwareRasterDefaultsAndOverrides()
        {
            var defaults = GPUDrivenSettingsVolume.ResolveSettings(null);
            Assert.That(defaults.enableSoftwareRasterization, Is.EqualTo(VividGPUDrivenDefaults.EnableSoftwareRasterization));
            Assert.That(defaults.softwareRasterMaxClusterPixels, Is.EqualTo(VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels));

            var volume = ScriptableObject.CreateInstance<GPUDrivenSettingsVolume>();
            try
            {
                volume.active = true;
                volume.enableSoftwareRasterization.Override(false);
                volume.softwareRasterMaxClusterPixels.Override(48.0f);

                var resolved = GPUDrivenSettingsVolume.ResolveSettings(volume);
                Assert.That(resolved.enableSoftwareRasterization, Is.False);
                Assert.That(resolved.softwareRasterMaxClusterPixels, Is.EqualTo(48.0f));
                Assert.That(volume.IsActive(), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(volume);
            }
        }
    }
}
