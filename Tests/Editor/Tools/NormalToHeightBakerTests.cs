using System;
using NUnit.Framework;
using UnityEngine;

namespace VividRP.Editor.Tests
{
    public sealed class NormalToHeightBakerTests
    {
        [TestCase(true, Description = "DirectX -Y normal convention")]
        [TestCase(false, Description = "OpenGL +Y normal convention")]
        public void IntegrateSeamlessHeight_ReconstructsAnalyticPeriodicSurfaceWithZeroWrapSeam(bool flipGreen)
        {
            const int size = 64;
            const float amplitude = 0.35f;
            float freq = 2f * Mathf.PI / size;

            var normals = new Color[size * size];
            var expected = new float[size * size];

            // Analytic doubly-periodic heightfield: h(x,y) = A * cos(2*pi*x/N) * cos(2*pi*y/N)
            for (int y = 0; y < size; y++)
            {
                float wy = freq * y;
                float cy = Mathf.Cos(wy);
                float sy = Mathf.Sin(wy);
                for (int x = 0; x < size; x++)
                {
                    float wx = freq * x;
                    float cx = Mathf.Cos(wx);
                    float sx = Mathf.Sin(wx);

                    expected[y * size + x] = amplitude * cx * cy;

                    // Analytic gradients dh/dx and dh/dy in grid-texel coordinates
                    float dhdx = -amplitude * sx * cy * 2.0f;
                    float dhdy = -amplitude * cx * sy * 2.0f;

                    // Surface normal n = normalize(-dhdx, -dhdy, 1) in OpenGL (+Y up)
                    Vector3 n = new Vector3(-dhdx, -dhdy, 1.0f).normalized;
                    float encodedG = flipGreen ? (-n.y * 0.5f + 0.5f) : (n.y * 0.5f + 0.5f);
                    float encodedR = n.x * 0.5f + 0.5f;
                    float encodedB = n.z * 0.5f + 0.5f;
                    normals[y * size + x] = new Color(encodedR, encodedG, encodedB, 1.0f);
                }
            }

            var settings = new NormalToHeightBaker.BakeSettings(
                resolution: size,
                lowFrequencyCutoff: 0.0f,
                baseColorCreviceWeight: 0.0f,
                flipGreen: flipGreen,
                lowerPercentile: 0.0f,
                upperPercentile: 1.0f,
                smoothingSigma: 0.0f);

            float[] reconstructed = NormalToHeightBaker.IntegrateSeamlessHeight(normals, null, size, settings);
            Assert.That(reconstructed, Has.Length.EqualTo(size * size));

            // Peak at (0,0) and (N/2, N/2); troughs at (N/2, 0) and (0, N/2)
            float peak00 = reconstructed[0];
            float peakMid = reconstructed[(size / 2) * size + (size / 2)];
            float troughX = reconstructed[size / 2];
            float troughY = reconstructed[(size / 2) * size];

            Assert.That(peak00, Is.GreaterThan(0.95f), "Expected cosine peak at (0,0).");
            Assert.That(peakMid, Is.GreaterThan(0.95f), "Expected cosine peak at (N/2, N/2).");
            Assert.That(troughX, Is.LessThan(0.05f), "Expected cosine trough at (N/2, 0).");
            Assert.That(troughY, Is.LessThan(0.05f), "Expected cosine trough at (0, N/2).");

            // Pearson correlation against analytic ground truth should be > 0.99
            double meanE = 0, meanR = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                meanE += expected[i];
                meanR += reconstructed[i];
            }
            meanE /= expected.Length;
            meanR /= reconstructed.Length;

            double cov = 0, varE = 0, varR = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                double de = expected[i] - meanE;
                double dr = reconstructed[i] - meanR;
                cov += de * dr;
                varE += de * de;
                varR += dr * dr;
            }
            double corr = cov / Math.Sqrt(varE * varR);
            Assert.That(corr, Is.GreaterThan(0.99), $"Expected >0.99 correlation with analytic heightfield, got {corr:F4}.");

            // Seamless toroidal wrap continuity: opposite borders differ by at most one grid step
            float maxWrapDelta = 0f;
            for (int i = 0; i < size; i++)
            {
                maxWrapDelta = Mathf.Max(maxWrapDelta, Mathf.Abs(reconstructed[i * size] - reconstructed[i * size + (size - 1)]));
                maxWrapDelta = Mathf.Max(maxWrapDelta, Mathf.Abs(reconstructed[i] - reconstructed[(size - 1) * size + i]));
            }
            Assert.That(maxWrapDelta, Is.LessThan(0.05f), "Expected seamless periodic wrap across tile borders.");
        }
    }
}
