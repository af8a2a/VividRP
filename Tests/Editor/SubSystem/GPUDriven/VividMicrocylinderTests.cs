using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Editor.Tests
{
    public sealed class VividMicrocylinderTests
    {
        private static ComputeShader LoadShader()
        {
            if (!SystemInfo.supportsComputeShaders)
                Assert.Ignore("Compute shaders require a graphics device.");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(VividPackagePathUtility.GetPreferredAssetPath(
                "Tests/Editor/SubSystem/GPUDriven/VividMicrocylinderTests.compute"));
            Assert.That(shader, Is.Not.Null);
            return shader;
        }

        [Test]
        public void ProjectedScattering_MatchesDoublePrecisionCurveIntegral()
        {
            // Each triple is (L, coverage), (V, U share), (U/V bends in degrees, eta, sigma in degrees).
            var cases = new Vector4[]
            {
                new(0, 0, 1, .28f), new(0, 0, 1, .9f), new(0, 25, 1.539f, 20),
                new(.82f, .42f, .31f, .28f), new(-.82f, -.42f, .31f, .9f), new(0, 25, 1.539f, 20),
                new(.17f, -.2f, .93f, .73f), new(-.07f, .52f, .89f, .37f), new(0, 25, 1.539f, 20),
                new(-.4f, .5f, .7f, 1), new(.61f, .52f, .23f, .44f), new(32, 18, 1.43f, 17),
                new(.98f, .1f, .06f, .81f), new(-.87f, -.15f, .16f, .27f), new(53, 8, 1.6f, 25),
                new(1, .1f, .3f, .9f), new(.6f, -.1f, .53f, 0), new(0, 0, 1.333f, 15),
                new(0, 0, 1, 0), new(0, 0, 1, .9f), new(0, 25, 1.539f, 20),       // only gaps
                new(1, 0, 0, 1), new(-1, 0, 0, .5f), new(0, 0, 1.539f, 20),       // cylinder axis
                new(1, 0, .001f, 1), new(-1, 0, .001f, 1), new(45, 0, 1.539f, 20) // all tangents masked, Q = 0
            };
            // Independently computed in float64 using asin(t.w), explicit rotated frames,
            // sine/tangent Fresnel ratios, and four midpoints per yarn for Eqs. 1-15.
            var expected = new Vector4[]
            {
                new(.116119203f, .164104182f, .307564428f, 1),
                new(.086947218f, .105889327f, .162520374f, 1),
                new(.073773171f, .132253650f, .307092194f, 1),
                new(.019503181f, .056825981f, .168409608f, 1),
                new(.000482178f, .000567964f, .000824434f, 1),
                new(.004870592f, .012536322f, .035454484f, 1),
                new(0, 0, 0, 1), new(0, 0, 0, 1), new(0, 0, 0, 1)
            };
            // Same directions with the 09 extension, including a V-only sample at index 5.
            var expectedDual = new Vector4[]
            {
                new(.163749775f, .211734753f, .355194999f, 1),
                new(.124651911f, .143594020f, .200225067f, 1),
                new(.054173675f, .112654153f, .287492698f, 1),
                new(.014996589f, .052319388f, .163903015f, 1),
                new(.000482178f, .000567964f, .000824434f, 1),
                new(.004870592f, .012536322f, .035454484f, 1),
                new(0, 0, 0, 1), new(0, 0, 0, 1), new(0, 0, 0, 1)
            };
            var shader = LoadShader();
            using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cases.Length, 16);
            using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, expected.Length, 16);
            input.SetData(cases);
            var actual = new Vector4[expected.Length];
            CheckDirections("EvaluateDirections", expected);
            CheckDirections("EvaluateDoubleGaussian", expectedDual);

            void CheckDirections(string kernelName, Vector4[] reference)
            {
                int kernel = shader.FindKernel(kernelName);
                shader.SetBuffer(kernel, "_Directions", input);
                shader.SetBuffer(kernel, "_Output", output);
                shader.Dispatch(kernel, reference.Length, 1, 1);
                output.GetData(actual);
                for (int i = 0; i < reference.Length; i++)
                    AssertVector(actual[i], reference[i], 8e-6f, $"{kernelName} incident direction {i}");
            }
        }

        [Test]
        public void DoubleGaussian_PreservesAngularAreaAndSoftensTheCore()
        {
            // Integrate the actual surface profiles over ±22.5 degrees in 1/16 degree steps.
            const int count = 721;
            var shader = LoadShader();
            int kernel = shader.FindKernel("EvaluateProfile");
            using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, 16);
            shader.SetBuffer(kernel, "_Output", output);
            shader.Dispatch(kernel, count, 1, 1);
            var profile = new Vector4[count];
            output.GetData(profile);
            var area = Vector4.zero;
            for (int i = 0; i < count; i++)
            {
                Assert.That(profile[i].w, Is.EqualTo(profile[i].x), $"disabled halo at {i}");
                area += profile[i] * (Mathf.Deg2Rad / 16);
            }
            AssertVector(area, Vector4.one, 1e-5f, "base, dual, curved dual and disabled area");
            var peak = profile[count / 2];
            Assert.That(peak.y / peak.x, Is.EqualTo(.875f).Within(1e-6f));
            Assert.That(peak.z, Is.LessThan(peak.y));
            var shoulder = profile[count / 2 + 4 * 16];
            Assert.That(shoulder.y, Is.GreaterThan(shoulder.x));
        }

        [Test]
        public void LongitudinalCurvature_MatchesCircularSectionsAndIgnoresWinding()
        {
            // The offsets (-.6,.2) and (.8,.4) lie on a unit circle centred at (0,1).
            // Scale them to known radii, including unequal arc lengths and a concavity.
            var arc = new Vector4(-.6f, .2f, .8f, .4f);
            var data = new Vector4[]
            {
                new(-.008f, 0, .008f, 0), arc / 4, arc / 10, arc / 40,
                new(-.06f, -.02f, .08f, -.04f), new(0, 0, .008f, 0), Vector4.zero
            };
            var expected = new float[] { 0, 4, 10, 40, 10, 0, 0 };
            var widths = new float[] { 1.5f, 1.5f, Mathf.Sqrt(4.25f), 2.5f, Mathf.Sqrt(4.25f), 1.5f, 1.5f };
            var shader = LoadShader();
            int kernel = shader.FindKernel("EvaluateCurvature");
            using var input = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Length, 16);
            using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.Length, 16);
            input.SetData(data);
            shader.SetBuffer(kernel, "_Directions", input);
            shader.SetBuffer(kernel, "_Output", output);
            shader.Dispatch(kernel, data.Length, 1, 1);
            var result = new Vector4[data.Length];
            output.GetData(result);
            for (int i = 0; i < data.Length; i++)
                AssertVector(result[i], new Vector4(expected[i], expected[i], widths[i], 1.75f),
                    2e-5f, $"arc {i}");

            int bend = shader.FindKernel("EvaluateBend");
            shader.SetBuffer(bend, "_Output", output);
            shader.Dispatch(bend, 1, 1, 1);
            output.GetData(result, 0, 0, 1);
            AssertVector(result[0], new Vector4(10, Mathf.Sqrt(50), 5, 0), 2e-5f,
                "circle, inflection, one valid side, no valid neighbours");
        }

        [Test]
        public void PackedCloth_RoundTripsThroughTierThreeWithIndependentSkinDiffusion()
        {
            var shader = LoadShader();
            Assert.That(VividSubstrateContract.MicrocylinderSingleTotalSlices,
                Is.LessThanOrEqualTo(VividSubstrateContract.DefaultSliceCount));
            var texture = new RenderTexture(3, 1, 0, GraphicsFormat.R32_UInt)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = VividSubstrateContract.MicrocylinderSingleTotalSlices,
                enableRandomWrite = true
            };
            try
            {
                Assert.That(texture.Create(), Is.True);
                int write = shader.FindKernel("WriteCloth");
                int read = shader.FindKernel("ReadCloth");
                using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 11, 16);
                shader.SetTexture(write, "_ClothRW", texture);
                shader.Dispatch(write, 3, 1, 1);
                shader.SetTexture(read, "_Cloth", texture);
                shader.SetBuffer(read, "_Output", output);
                shader.Dispatch(read, 3, 1, 1);
                var data = new Vector4[11];
                output.GetData(data);
                AssertVector(data[0], new Vector4((float)VividSubstratePixelMode.Microcylinder,
                    VividSubstrateContract.MicrocylinderPayloadUintCount,
                    (float)VividSubstrateClosureType.Microcylinder, 8), 0, "header and tile");
                AssertVector(data[1], new Vector4(1, .43f, .61f, 0), .005f, "skin diffuse only");
                AssertVector(data[2], new Vector4(.28f, .9f, 1.539f, 20 * Mathf.Deg2Rad), .00002f, "area and optics");
                AssertVector(data[3], new Vector4(2.5f * Mathf.Deg2Rad, 5 * Mathf.Deg2Rad, .1f, 0), .00013f, "yarn U");
                AssertVector(data[4], new Vector4(30 * Mathf.Deg2Rad, 60 * Mathf.Deg2Rad, .7f, 25 * Mathf.Deg2Rad), .00013f, "yarn V");
                AssertVector(data[5], new Vector4(.023f, .12f, .41f, 1), .003f, "dye and tangent");
                AssertVector(data[6], new Vector4(.1161192f, .1641042f, .3075644f, .004f), .002f, "decoded response");
                Assert.That(data[6].w, Is.EqualTo(.004f).Within(.0001f));
                AssertVector(data[7], new Vector4(0, 0, 0, 1), 0, "truncated payload rejected");
                AssertVector(data[8], new Vector4(3.25f, 3, 12, 1), .00001f, "adaptive width and limits");
                AssertVector(data[9], new Vector4(0, 255, 1, 2.5f), .0014f, "legacy words and base width");
                AssertVector(data[10], new Vector4(3, .25f, 1, 1), .00001f, "halo and identical skin and yarn words");
            }
            finally
            {
                texture.Release();
                Object.DestroyImmediate(texture);
            }
        }

        private static void AssertVector(Vector4 actual, Vector4 expected, float tolerance, string label)
        {
            for (int channel = 0; channel < 4; channel++)
                Assert.That(actual[channel], Is.EqualTo(expected[channel]).Within(tolerance), $"{label}[{channel}]");
        }
    }
}
