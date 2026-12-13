using NUnit.Framework;
using UnityEngine;
using VividRP.Editor.Toon;

namespace VividRP.Editor.Tests.Toon
{
    [TestFixture]
    public sealed class ToonFaceSdfBakerTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void DetectLandmarks_Synthetic3DFace_LocatesNosePeakAndMirrorOrientation(bool mirrorUvX)
        {
            const float expectedNoseU = 0.50f;
            const float expectedNoseV = 0.52f;
            Mesh mesh = CreateSyntheticFaceMesh(mirrorUvX, expectedNoseU, expectedNoseV);
            try
            {
                ToonFaceSdfBakeOptions options = ToonFaceSdfBakeOptions.Default;
                bool ok = ToonFaceSdfBaker.DetectLandmarks(mesh, faceAlbedoMap: null, in options, out ToonFaceSdfLandmarks lm, out string diag);

                Assert.IsTrue(ok, diag);
                Assert.IsTrue(lm.UsedUv1, "Expected Face SDF baker to prioritize UV1 when present.");
                Assert.IsFalse(lm.UsedAlbedoForLipDetection, "Without Albedo, lip detection should use geometric fallback.");
                Assert.AreEqual(mirrorUvX, lm.SuggestedFlipHorizontal,
                    $"Expected SuggestedFlipHorizontal={mirrorUvX} for mirrorUvX={mirrorUvX}.");

                Assert.AreEqual(expectedNoseU, lm.NosePeakUV.x, 0.015f, "Detected 3D nose peak U drifted.");
                Assert.AreEqual(expectedNoseV, lm.NosePeakUV.y, 0.015f, "Detected 3D nose peak V drifted.");

                // Recommended _NoseLineCenterUV must sit centered under the nose highlight
                Assert.AreEqual(lm.NoseHighlightCenterUV.x, lm.RecommendedNoseLineCenterUV.x, 1e-4f);
                Assert.Less(lm.RecommendedNoseLineCenterUV.y, lm.NoseHighlightCenterUV.y - 0.04f,
                    "_NoseLineCenterUV.y should sit below the nose bridge highlight so slit and highlight never overlap.");
                Assert.Greater(lm.RecommendedNoseLineCenterUV.z, 0.0005f);
                Assert.Greater(lm.RecommendedNoseLineCenterUV.w, 0.005f);

                // Orthonormal face basis check
                Assert.AreEqual(1.0f, lm.DetectedFaceForwardOS.magnitude, 1e-3f);
                Assert.AreEqual(0.0f, Vector3.Dot(lm.DetectedFaceForwardOS, lm.DetectedFaceRightOS), 1e-3f);
                Assert.AreEqual(0.0f, Vector3.Dot(lm.DetectedFaceForwardOS, lm.DetectedFaceUpOS), 1e-3f);
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Bake_FourChannelRgbaInvariants_MirrorSpecSdfDirectionalSlideAndCanonicalShadow(bool mirrorUvX)
        {
            Mesh mesh = CreateSyntheticFaceMesh(mirrorUvX, 0.50f, 0.50f);
            try
            {
                ToonFaceSdfBakeOptions options = ToonFaceSdfBakeOptions.Default;
                options.Resolution = 256;

                ToonFaceSdfBakeResult res = ToonFaceSdfBaker.Bake(mesh, faceAlbedoMap: null, optionalBaseShadowSdfMap: null, in options);
                Assert.IsNotNull(res.Pixels, res.Diagnostic);
                Assert.AreEqual(256 * 256, res.Pixels.Length);

                // 1. Canonical R channel (0 dark left u -> 1 lit right u) regardless of UV mirror flag
                Color32 leftCheek = SampleNearest(res, 0.24f, 0.50f);
                Color32 rightCheek = SampleNearest(res, 0.76f, 0.50f);
                Assert.Greater(rightCheek.r - leftCheek.r, 60,
                    $"Canonical R channel must increase from u=0 to u=1 (left={leftCheek.r}, right={rightCheek.r}).");

                // 2. Strict zero exterior leakage in G & B (cheeks, forehead, corners must be 0)
                Assert.AreEqual(0, SampleNearest(res, 0.20f, 0.50f).g, "Cheek G must be strictly zero.");
                Assert.AreEqual(0, SampleNearest(res, 0.20f, 0.50f).b, "Cheek B must be strictly zero.");
                Assert.AreEqual(0, SampleNearest(res, 0.50f, 0.85f).g, "Forehead G must be strictly zero.");
                Assert.AreEqual(0, SampleNearest(res, 0.50f, 0.85f).b, "Forehead B must be strictly zero.");
                Assert.AreEqual(0, SampleNearest(res, 0.02f, 0.02f).g, "Corner G must be strictly zero.");
                Assert.AreEqual(0, SampleNearest(res, 0.02f, 0.02f).b, "Corner B must be strictly zero.");

                // 3. A channel Face Shadow Mask: 1 inside face footprint, 0 far outside
                Assert.GreaterOrEqual(SampleNearest(res, 0.50f, 0.50f).a, 250, "Face center Alpha mask should be ~1.");
                Assert.LessOrEqual(SampleNearest(res, 0.01f, 0.01f).a, 5, "Far exterior corner Alpha mask should be ~0.");

                // 4. Mirror symmetry between G and B around nose center U
                float u0 = res.Landmarks.NoseHighlightCenterUV.x;
                float v0 = res.Landmarks.NoseHighlightCenterUV.y;
                float maxMirrorDiff = 0.0f;
                for (int step = 1; step <= 8; step++)
                {
                    float du = step * 0.005f;
                    float gLeft = SampleNearest(res, u0 - du, v0).g / 255.0f;
                    float bRight = SampleNearest(res, u0 + du, v0).b / 255.0f;
                    float diff = Mathf.Abs(gLeft - bRight);
                    if (diff > maxMirrorDiff)
                        maxMirrorDiff = diff;
                }
                Assert.LessOrEqual(maxMirrorDiff, 0.025f, "G and B directional SDFs should mirror symmetrically around nose U.");

                // 5. Directional highlight CSG intersection slides smoothly across -30 / 0 / +30 deg and fades out behind head
                float centroidNeg = ComputeNoseSpecCentroidU(res, -30.0f, out float energyNeg);
                float centroidZero = ComputeNoseSpecCentroidU(res, 0.0f, out float energyZero);
                float centroidPos = ComputeNoseSpecCentroidU(res, +30.0f, out float energyPos);
                ComputeNoseSpecCentroidU(res, 130.0f, out float energyBack);

                Assert.Greater(energyNeg, 1.0f, "Expected visible highlight at -30 deg.");
                Assert.Greater(energyZero, 1.0f, "Expected visible highlight at 0 deg.");
                Assert.Greater(energyPos, 1.0f, "Expected visible highlight at +30 deg.");
                Assert.AreEqual(0.0f, energyBack, 1e-4f, "Back-lit azimuth must produce zero nose highlight.");

                Assert.Less(centroidNeg, centroidZero - 0.008f,
                    $"Highlight should shift left at -30 deg (neg={centroidNeg:F4}, zero={centroidZero:F4}).");
                Assert.Greater(centroidPos, centroidZero + 0.008f,
                    $"Highlight should shift right at +30 deg (pos={centroidPos:F4}, zero={centroidZero:F4}).");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void DetectLandmarks_WithRosyAlbedoLipStripe_TracksMouthAndLowerLipUV()
        {
            const float expectedMouthV = 0.24f;
            Mesh mesh = CreateSyntheticFaceMesh(mirrorUvX: false, noseU: 0.50f, noseV: 0.50f);
            Texture2D albedo = CreateSyntheticFaceAlbedoWithMouthStripe(128, expectedMouthV);
            try
            {
                ToonFaceSdfBakeOptions options = ToonFaceSdfBakeOptions.Default;
                bool ok = ToonFaceSdfBaker.DetectLandmarks(mesh, albedo, in options, out ToonFaceSdfLandmarks lm, out string diag);

                Assert.IsTrue(ok, diag);
                Assert.IsTrue(lm.UsedAlbedoForLipDetection, "Expected Albedo rosy-lip detector to activate.");
                Assert.AreEqual(expectedMouthV, lm.MouthLineUV.y, 0.025f,
                    $"Mouth line V should match rosy stripe V={expectedMouthV:F3} (actual={lm.MouthLineUV.y:F3}).");
                Assert.Less(lm.LowerLipCenterUV.y, lm.MouthLineUV.y,
                    "Lower lip specular center must sit below the mouth closure line.");
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(albedo);
            }
        }

        private static Mesh CreateSyntheticFaceMesh(bool mirrorUvX, float noseU, float noseV)
        {
            const int grid = 33;
            int vertCount = grid * grid;
            var verts = new Vector3[vertCount];
            var uv0 = new Vector2[vertCount];
            var uv1 = new Vector2[vertCount];

            for (int y = 0; y < grid; y++)
            {
                float fy = (float)y / (grid - 1);
                float v = Mathf.Lerp(0.14f, 0.86f, fy);
                for (int x = 0; x < grid; x++)
                {
                    float fx = (float)x / (grid - 1);
                    // World/local right (+X) is character's right / viewer's left when facing +Z
                    float localX = Mathf.Lerp(0.10f, -0.10f, fx);
                    float localY = Mathf.Lerp(-0.12f, 0.12f, fy);

                    // Standard UV1: u=0 viewer-left (+X), u=1 viewer-right (-X); mirrored swaps U
                    float uRaw = Mathf.Lerp(0.16f, 0.84f, fx);
                    float u = mirrorUvX ? (1.0f - uRaw) : uRaw;

                    // Base curved face dome facing +Z + prominent smooth nose cone at (noseU, noseV)
                    float baseZ = 0.06f * Mathf.Cos(localX * 8.0f) * Mathf.Cos(localY * 5.0f);
                    float du = u - noseU;
                    float dv = v - noseV;
                    float noseBump = 0.045f * Mathf.Exp(-(du * du + dv * dv) / (2.0f * 0.045f * 0.045f));

                    int idx = y * grid + x;
                    verts[idx] = new Vector3(localX, localY, baseZ + noseBump);
                    uv0[idx] = new Vector2(u, v);
                    uv1[idx] = new Vector2(u, v);
                }
            }

            var tris = new int[(grid - 1) * (grid - 1) * 6];
            int t = 0;
            for (int y = 0; y < grid - 1; y++)
            {
                for (int x = 0; x < grid - 1; x++)
                {
                    int i00 = y * grid + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + grid;
                    int i11 = i01 + 1;
                    // Winding so RecalculateNormals faces +Z
                    tris[t++] = i00;
                    tris[t++] = i01;
                    tris[t++] = i10;
                    tris[t++] = i10;
                    tris[t++] = i01;
                    tris[t++] = i11;
                }
            }

            var mesh = new Mesh { name = mirrorUvX ? "SyntheticFace_MirrorUV" : "SyntheticFace_StdUV" };
            mesh.vertices = verts;
            mesh.uv = uv0;
            mesh.uv2 = uv1;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Texture2D CreateSyntheticFaceAlbedoWithMouthStripe(int res, float mouthV)
        {
            var tex = new Texture2D(res, res, TextureFormat.RGBA32, mipChain: false, linear: false);
            var pixels = new Color32[res * res];
            for (int y = 0; y < res; y++)
            {
                float v = (float)y / (res - 1);
                for (int x = 0; x < res; x++)
                {
                    float u = (float)x / (res - 1);
                    bool inLip = Mathf.Abs(u - 0.50f) < 0.055f && Mathf.Abs(v - mouthV) < 0.012f;
                    pixels[y * res + x] = inLip
                        ? new Color32(235, 115, 125, 255) // Rosy lip stripe
                        : new Color32(246, 224, 210, 255); // Neutral peach skin
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        private static Color32 SampleNearest(ToonFaceSdfBakeResult result, float u, float v)
        {
            int px = Mathf.Clamp(Mathf.RoundToInt(u * (result.Resolution - 1)), 0, result.Resolution - 1);
            int py = Mathf.Clamp(Mathf.RoundToInt(v * (result.Resolution - 1)), 0, result.Resolution - 1);
            return result.Pixels[py * result.Resolution + px];
        }

        private static float ComputeNoseSpecCentroidU(ToonFaceSdfBakeResult result, float azimuthDeg, out float totalEnergy)
        {
            int res = result.Resolution;
            float u0 = result.Landmarks.NoseHighlightCenterUV.x;
            float v0 = result.Landmarks.NoseHighlightCenterUV.y;
            int xMin = Mathf.Clamp(Mathf.FloorToInt((u0 - 0.10f) * (res - 1)), 0, res - 1);
            int xMax = Mathf.Clamp(Mathf.CeilToInt((u0 + 0.10f) * (res - 1)), 0, res - 1);
            int yMin = Mathf.Clamp(Mathf.FloorToInt((v0 - 0.07f) * (res - 1)), 0, res - 1);
            int yMax = Mathf.Clamp(Mathf.CeilToInt((v0 + 0.07f) * (res - 1)), 0, res - 1);

            double sumU = 0.0;
            double sumW = 0.0;
            for (int y = yMin; y <= yMax; y++)
            {
                int row = y * res;
                for (int x = xMin; x <= xMax; x++)
                {
                    Color32 px = result.Pixels[row + x];
                    float m = ToonFaceSdfBaker.EvaluateSpecSdfCpu(px.g / 255.0f, px.b / 255.0f, azimuthDeg);
                    if (m > 0.01f)
                    {
                        sumU += ((double)x / (res - 1)) * m;
                        sumW += m;
                    }
                }
            }

            totalEnergy = (float)sumW;
            return sumW > 1e-6 ? (float)(sumU / sumW) : u0;
        }
    }
}
