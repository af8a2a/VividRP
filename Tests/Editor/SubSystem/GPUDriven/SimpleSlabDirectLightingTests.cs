using System.IO;
using System.Linq;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.Tests
{
    public sealed class SimpleSlabDirectLightingTests
    {
        private const string ComputeRelativePath =
            "Tests/Editor/SubSystem/GPUDriven/"
            + "SimpleSlabDirectLightingTests.compute";

        [Test]
        public void DirectLightingGpu_MatchesFrozenLightScaling()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore(
                    "The active graphics device does not support compute shaders.");
            }

            string assetPath = VividPackagePathUtility.GetPreferredAssetPath(
                ComputeRelativePath);
            ComputeShader compute =
                AssetDatabase.LoadAssetAtPath<ComputeShader>(assetPath);
            Assert.That(compute, Is.Not.Null, assetPath);
            ShaderMessage[] errors = ShaderUtil
                .GetComputeShaderMessages(compute)
                .Where(message => message.severity.ToString() == "Error")
                .ToArray();
            Assert.That(
                errors,
                Is.Empty,
                string.Join("\n", errors.Select(error => error.message)));
            int kernel = compute.FindKernel("EvaluateDirectLights");
            using var output = new ComputeBuffer(
                2,
                sizeof(float) * 4,
                ComputeBufferType.Structured);
            compute.SetBuffer(kernel, "_Output", output);
            // Synthetic unit single-scatter LUT isolates light scaling from the bake.
            var lut = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            lut.SetPixel(0, 0, Color.clear);
            lut.Apply();
            compute.SetTexture(kernel, "_VividSlabLut", lut);
            try
            {
                compute.Dispatch(kernel, 1, 1, 1);

                var actual = new Vector4[2];
                output.GetData(actual);
                SimpleSlabBSDFResponse response =
                    SimpleSlabBSDFReferenceKernel.EvaluateAnalyticDirect(
                        new float3(0.18f),
                        new float3(0.04f),
                        0.5f,
                        new float3(0.0f, 0.0f, 1.0f),
                        new float3(0.0f, 0.0f, 1.0f),
                        new float3(0.0f, 0.0f, 1.0f));
                float3 expectedScale = new float3(0.5f, 0.125f, 0.25f);
                response = new SimpleSlabBSDFResponse(response.Diffuse * 0.96f, response.Specular);

                AssertLighting(actual[0], response, expectedScale);
                AssertLighting(actual[1], response, expectedScale);
            }
            finally
            {
                Object.DestroyImmediate(lut);
            }
        }

        private static void AssertLighting(
            Vector4 actual,
            SimpleSlabBSDFResponse response,
            float3 scale)
        {
            Assert.That(
                actual.x,
                Is.EqualTo(response.Diffuse.x * scale.x).Within(1e-5f));
            Assert.That(
                actual.y,
                Is.EqualTo(response.Specular.x * scale.x).Within(1e-5f));
            Assert.That(
                actual.z,
                Is.EqualTo(response.Diffuse.y * scale.y).Within(1e-5f));
            Assert.That(
                actual.w,
                Is.EqualTo(response.Specular.y * scale.y).Within(1e-5f));
        }
    }
}
