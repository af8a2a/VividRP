using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor.Tests
{
    public class AtmosphericScatteringPassTests
    {
        [Test]
        public void Initialize_RegistersColorDepthInputsAndOutput()
        {
            IRenderPass renderPass = new AtmosphericScatteringPass();

            var resources = renderPass.Initialize();
            var textureEntries = resources.Textures.OrderBy(entry => entry.Name).ToArray();

            Assert.That(textureEntries.Select(entry => entry.Name), Is.EqualTo(new[]
            {
                "CameraDepth",
                "Color",
                "OutputColor",
                "SkyTexture",
                "VBufferLighting"
            }));
            Assert.That(textureEntries.Single(entry => entry.Name == "OutputColor").Access, Is.EqualTo(AccessFlags.Write));
            Assert.That(
                textureEntries.Where(entry => entry.Name != "OutputColor").Select(entry => entry.Access).Distinct(),
                Is.EqualTo(new[] { AccessFlags.Read }));
        }

        [Test]
        public void Prepare_ConfiguresOutputToCameraDimensions_WhenSourceUsesPlaceholderSize()
        {
            var pass = new AtmosphericScatteringPass();
            var frameData = new ContextContainer();
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            cameraData.actualWidth = 800;
            cameraData.actualHeight = 450;

            pass.Prepare(frameData);

            var outputTexture = GetFieldValue<RenderGraphTexture>(pass, "m_OutputTexture");
            Assert.That(outputTexture.desc.Width, Is.EqualTo(800));
            Assert.That(outputTexture.desc.Height, Is.EqualTo(450));
            Assert.That(outputTexture.desc.ColorFormat, Is.EqualTo(GraphicsFormat.R16G16B16A16_SFloat));
        }

        [Test]
        public void Prepare_DoesNotAllocate_WhenSkyDataIsStable()
        {
            var pass = new AtmosphericScatteringPass();
            var frameData = new ContextContainer();
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var skyData = frameData.GetOrCreate<VividSkyData>();
            cameraData.actualWidth = 800;
            cameraData.actualHeight = 450;
            skyData.activeSkyType = SkyType.None;

            pass.Prepare(frameData);

            var allocatedBefore = global::System.GC.GetAllocatedBytesForCurrentThread();
            for (var index = 0; index < 32; index++)
                pass.Prepare(frameData);

            var allocatedBytes = global::System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            Assert.That(allocatedBytes, Is.Zero);
        }

        [Test]
        public void Initialize_ConfiguresCameraDepthInputForPointSampling()
        {
            var pass = new AtmosphericScatteringPass();
            var depthTexture = GetFieldValue<RenderGraphTexture>(pass, "m_DepthTexture");

            Assert.That(depthTexture.desc.FilterMode, Is.EqualTo(FilterMode.Point));
        }

        [Test]
        public void AtmosphericScatteringPass_InheritsFromRasterPass()
        {
            Assert.That(typeof(RasterPass).IsAssignableFrom(typeof(AtmosphericScatteringPass)), Is.True);
            Assert.That(typeof(IAllowGlobalStateModificationPass).IsAssignableFrom(typeof(AtmosphericScatteringPass)), Is.True);
        }

        [Test]
        public void OpaqueAtmosphericScatteringShader_SkipsSkyPixelsAndDoesNotBlendSkyCubemapIntoPhysicalAerialPerspective()
        {
            var shaderPath = global::System.IO.Path.GetFullPath("Packages/com.vivid.render-pipelines/Shaders/Core/Private/AtmosphericScattering/AtmosphericScattering.hlsl");
            if (!global::System.IO.File.Exists(shaderPath))
                shaderPath = global::System.IO.Path.GetFullPath("Packages/VividRP/Shaders/Core/Private/AtmosphericScattering/AtmosphericScattering.hlsl");

            Assert.That(global::System.IO.File.Exists(shaderPath), Is.True, $"Missing shader file: {shaderPath}");
            var source = global::System.IO.File.ReadAllText(shaderPath);

            var start = source.IndexOf("FragOpaqueAtmosphericScattering(", global::System.StringComparison.Ordinal);
            var end = source.IndexOf("FragOpaqueAtmosphericScatteringForHDRISky(", global::System.StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            Assert.That(end, Is.GreaterThan(start));

            var body = source.Substring(start, end - start);
            Assert.That(body, Does.Contain("!isSky"));
            Assert.That(body, Does.Not.Contain("GetFogColor("));
        }

        [Test]
        public void EvaluateCameraAtmosphericScattering_IntersectsAtmosphereUsingRadialDistance()
        {
            var shaderPath = global::System.IO.Path.GetFullPath("Packages/com.vivid.render-pipelines/Shaders/Core/Private/Sky/PhysicallyBasedSkyEvaluation.hlsl");
            if (!global::System.IO.File.Exists(shaderPath))
                shaderPath = global::System.IO.Path.GetFullPath("Packages/VividRP/Shaders/Core/Private/Sky/PhysicallyBasedSkyEvaluation.hlsl");

            Assert.That(global::System.IO.File.Exists(shaderPath), Is.True, $"Missing shader file: {shaderPath}");
            var source = global::System.IO.File.ReadAllText(shaderPath);

            var start = source.IndexOf("EvaluateCameraAtmosphericScattering(", global::System.StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));

            var body = source.Substring(start);
            Assert.That(body, Does.Contain("IntersectSphere(_AtmosphericRadius, cosChi, r)"));
            Assert.That(body, Does.Not.Contain("IntersectSphere(_AtmosphericRadius, cosChi, tFrag)"));
        }

        private static T GetFieldValue<T>(AtmosphericScatteringPass pass, string fieldName)
        {
            var field = typeof(AtmosphericScatteringPass).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);

            Assert.That(field, Is.Not.Null);
            return (T)field.GetValue(pass);
        }
    }
}
