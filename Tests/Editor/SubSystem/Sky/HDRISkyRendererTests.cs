using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tests
{
    public class HDRISkyRendererTests
    {

        [Test]
        public void GetSkyHash_DoesNotAllocate_ForDefaultHdriPath()
        {
            var renderer = new HDRISkyRenderer();
            var context = new SkyRendererContext(new VividCameraData(), new VividLightData());

            renderer.GetSkyHash(context);
            GC.Collect();
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 64; i++)
                renderer.GetSkyHash(context);

            var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

            Assert.That(allocatedBytes, Is.Zero);
        }

        [Test]
        public void Update_WhenAmbientProbeBakeSkipped_FlagsPendingBakeUntilBakedWithCommandBuffer()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            using var renderer = new HDRISkyRenderer();
            renderer.Build(resources);

            var context = new SkyRendererContext(new VividCameraData(), new VividLightData());
            var skyData = new VividSkyData();
            var skyHash = renderer.GetSkyHash(context);

            // Simulate a skipped bake frame (e.g. cmd == null or async shader pass not yet compiled).
            renderer.Update(context, skyData, cmd: null, skyHash, forceRebuild: false);
            Assert.That(renderer.HasPendingBake, Is.True);
            Assert.That(skyData.ambientProbeCubemap, Is.Not.Null);

            // Once a valid CommandBuffer is available and the baking pass is ready, the bake completes
            // and clears HasPendingBake so SkyManager does not remain stuck on the unbaked fallback.
            using var cmd = new CommandBuffer();
            renderer.Update(context, skyData, cmd, skyHash, forceRebuild: false);
            Assert.That(renderer.HasPendingBake, Is.False);
            Assert.That(skyData.ambientProbeExposure, Is.EqualTo(1.0f));
            Assert.That(skyData.ambientProbeCubemap, Is.InstanceOf<RenderTexture>());
        }
    }
}
