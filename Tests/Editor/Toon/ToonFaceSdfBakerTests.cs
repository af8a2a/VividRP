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

        [Test]
        public void OctahedralEncodeDecode_FullSphere8BitUNorm_WithinErrorBudget()
        {
            // Neutral (0.5, 0.5) must decode to exact +headForward = (0, 0, +1)
            Vector3 neutral = ToonFaceSdfBaker.OctDecodeNormal(new Vector2(0.5f, 0.5f));
            Assert.LessOrEqual((neutral - Vector3.forward).magnitude, 1e-6f,
                $"Neutral (0.5, 0.5) must decode to (0, 0, +1), got {neutral}.");

            const int sampleCount = 512;
            const float goldenAngle = 2.39996322972865332f;
            float maxVecErr = 0.0f;
            float maxAngErr = 0.0f;

            Vector3[] cardinals =
            {
                Vector3.right, Vector3.left,
                Vector3.up, Vector3.down,
                Vector3.forward, Vector3.back,
                new Vector3(1f, 1f, 0f).normalized,
                new Vector3(-1f, 1f, 0f).normalized,
                new Vector3(1f, -1f, 0f).normalized,
                new Vector3(-1f, -1f, 0f).normalized,
                new Vector3(1f, 1f, -1f).normalized,
                new Vector3(-1f, -1f, -1f).normalized,
            };

            for (int i = 0; i < sampleCount + cardinals.Length; i++)
            {
                Vector3 n;
                if (i < cardinals.Length)
                {
                    n = cardinals[i];
                }
                else
                {
                    int k = i - cardinals.Length;
                    float y = 1.0f - 2.0f * (k + 0.5f) / sampleCount;
                    float r = Mathf.Sqrt(Mathf.Max(1.0f - y * y, 0.0f));
                    float theta = goldenAngle * k;
                    n = new Vector3(Mathf.Cos(theta) * r, y, Mathf.Sin(theta) * r).normalized;
                }

                Vector2 enc = ToonFaceSdfBaker.OctEncodeNormal(n);
                Assert.GreaterOrEqual(enc.x, 0.0f);
                Assert.LessOrEqual(enc.x, 1.0f);
                Assert.GreaterOrEqual(enc.y, 0.0f);
                Assert.LessOrEqual(enc.y, 1.0f);

                // Quantize to 8-bit UNorm exactly as stored in _FaceSDFOmniMap.BA
                byte qx = (byte)Mathf.Clamp(Mathf.RoundToInt(enc.x * 255.0f), 0, 255);
                byte qy = (byte)Mathf.Clamp(Mathf.RoundToInt(enc.y * 255.0f), 0, 255);
                Vector3 dec = ToonFaceSdfBaker.OctDecodeNormal(new Vector2(qx / 255.0f, qy / 255.0f));

                Assert.AreEqual(1.0f, dec.magnitude, 1e-4f, "Decoded octahedral normal must be unit length.");
                float vecErr = (n - dec).magnitude;
                float angErr = Mathf.Acos(Mathf.Clamp(Vector3.Dot(n, dec), -1.0f, 1.0f));
                if (vecErr > maxVecErr) maxVecErr = vecErr;
                if (angErr > maxAngErr) maxAngErr = angErr;
            }

            Assert.LessOrEqual(maxVecErr, 0.025f, $"Max 8-bit UNorm octahedral vector error exceeded budget: {maxVecErr:F5}.");
            Assert.LessOrEqual(maxAngErr, 0.025f, $"Max 8-bit UNorm octahedral angular error exceeded budget: {maxAngErr:F5} rad.");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BakeOmni_SyntheticFaceWithEyeHoles_InvariantsIsolationPoleContinuityAndInpainting(bool mirrorUvX)
        {
            const float eyeOffsetU = 0.14f;
            const float eyeCenterV = 0.60f;
            const float eyeRadiusUv = 0.055f;
            Mesh mesh = CreateSyntheticFaceMeshWithEyeHoles(mirrorUvX, 0.50f, 0.50f, eyeOffsetU, eyeCenterV, eyeRadiusUv);
            Texture2D omniTex = null;
            try
            {
                ToonFaceSdfBakeOptions options = ToonFaceSdfBakeOptions.Default;
                options.Resolution = 128;
                options.OmniResolution = 128;
                options.BakeOmniMap = true;

                ToonFaceSdfBakeResult res = ToonFaceSdfBaker.Bake(mesh, faceAlbedoMap: null, optionalBaseShadowSdfMap: null, in options);
                Assert.IsNotNull(res.Pixels, res.Diagnostic);
                Assert.IsNotNull(res.OmniPixels, "Expected Phase 2 OmniPixels to be baked when BakeOmniMap=true.");
                Assert.AreEqual(128, res.OmniResolution);
                Assert.AreEqual(128 * 128, res.OmniPixels.Length);

                omniTex = res.CreateOmniTexture("T_Test_FaceSDFOmni");
                Assert.IsNotNull(omniTex);
                Assert.AreEqual(128, omniTex.width);
                Assert.AreEqual(128, omniTex.height);

                // 1. Directional sweep polarity & canonical head-space bent normal handedness
                Color32 forehead = SampleOmniNearest(res, 0.50f, 0.78f);
                Color32 chin = SampleOmniNearest(res, 0.50f, 0.22f);
                float foreheadSt = forehead.r / 255.0f;
                float foreheadSb = forehead.g / 255.0f;
                float chinSt = chin.r / 255.0f;
                float chinSb = chin.g / 255.0f;
                Assert.Greater(foreheadSt, ToonFaceSdfBaker.OmniPoleThreshold,
                    $"Forehead must be zenith-lit (St > 0.78), got {foreheadSt:F3}.");
                Assert.Less(foreheadSb, foreheadSt - 0.10f,
                    $"Forehead must be darker under nadir uplight than zenith (St={foreheadSt:F3}, Sb={foreheadSb:F3}).");
                Assert.Greater(chinSb, ToonFaceSdfBaker.OmniPoleThreshold,
                    $"Chin must be nadir-lit (Sb > 0.78), got {chinSb:F3}.");
                Assert.Less(chinSt, chinSb - 0.10f,
                    $"Chin must be darker under overhead zenith than nadir (St={chinSt:F3}, Sb={chinSb:F3}).");

                // Canonical N_bentHS (+x = +headRightOS = viewer-left) independent of mirrorUvX
                float viewerLeftU = mirrorUvX ? 0.74f : 0.26f;
                float viewerRightU = mirrorUvX ? 0.26f : 0.74f;
                Color32 leftCheekOmni = SampleOmniNearest(res, viewerLeftU, 0.50f);
                Color32 rightCheekOmni = SampleOmniNearest(res, viewerRightU, 0.50f);
                Vector3 nLeft = ToonFaceSdfBaker.OctDecodeNormal(new Vector2(leftCheekOmni.b / 255.0f, leftCheekOmni.a / 255.0f));
                Vector3 nRight = ToonFaceSdfBaker.OctDecodeNormal(new Vector2(rightCheekOmni.b / 255.0f, rightCheekOmni.a / 255.0f));
                Assert.Greater(nLeft.x, 0.15f, $"Viewer-left cheek bent normal must point toward +headRightOS, got {nLeft}.");
                Assert.Less(nRight.x, -0.15f, $"Viewer-right cheek bent normal must point toward -headRightOS, got {nRight}.");

                // 2. Bilateral symmetry of S_top_sw (R) and S_bot_sw (G) around uNose
                float uNose = res.Landmarks.NoseHighlightCenterUV.x;
                float maxStSymDiff = 0.0f;
                float maxSbSymDiff = 0.0f;
                for (int vi = 0; vi < 6; vi++)
                {
                    float v = Mathf.Lerp(0.24f, 0.76f, vi / 5.0f);
                    for (int ui = 1; ui <= 6; ui++)
                    {
                        float du = ui * 0.045f;
                        Color32 pL = SampleOmniNearest(res, uNose - du, v);
                        Color32 pR = SampleOmniNearest(res, uNose + du, v);
                        maxStSymDiff = Mathf.Max(maxStSymDiff, Mathf.Abs(pL.r - pR.r) / 255.0f);
                        maxSbSymDiff = Mathf.Max(maxSbSymDiff, Mathf.Abs(pL.g - pR.g) / 255.0f);
                    }
                }
                Assert.LessOrEqual(maxStSymDiff, 0.025f, $"S_top_sw bilateral symmetry drifted: {maxStSymDiff:F4}.");
                Assert.LessOrEqual(maxSbSymDiff, 0.025f, $"S_bot_sw bilateral symmetry drifted: {maxSbSymDiff:F4}.");

                // 3. Exact 0.000000 cross-hemisphere isolation (zeroing bottom map leaves all lu >= 0 bit-identical)
                var zeroBotPixels = new Color32[res.OmniPixels.Length];
                var zeroTopPixels = new Color32[res.OmniPixels.Length];
                for (int i = 0; i < res.OmniPixels.Length; i++)
                {
                    Color32 p = res.OmniPixels[i];
                    zeroBotPixels[i] = new Color32(p.r, 0, p.b, p.a);
                    zeroTopPixels[i] = new Color32(0, p.g, p.b, p.a);
                }

                var zeroBotRes = new ToonFaceSdfBakeResult
                {
                    Resolution = res.Resolution,
                    Pixels = res.Pixels,
                    OmniResolution = res.OmniResolution,
                    OmniPixels = zeroBotPixels,
                    Landmarks = res.Landmarks,
                };
                var zeroTopRes = new ToonFaceSdfBakeResult
                {
                    Resolution = res.Resolution,
                    Pixels = res.Pixels,
                    OmniResolution = res.OmniResolution,
                    OmniPixels = zeroTopPixels,
                    Landmarks = res.Landmarks,
                };

                Vector2[] probeUvs =
                {
                    new Vector2(0.50f, 0.78f),
                    new Vector2(0.30f, 0.50f),
                    new Vector2(0.50f, 0.50f),
                    new Vector2(0.70f, 0.50f),
                    new Vector2(0.50f, 0.24f),
                };

                float[] maxUpCaps = { 1.0f, 0.70f };
                float[] upperPitches = { 0.0f, 15.0f, 35.0f, 60.0f, 80.0f, 90.0f };
                foreach (float maxUp in maxUpCaps)
                {
                    foreach (float pitchDeg in upperPitches)
                    {
                        for (int azDeg = -180; azDeg < 180; azDeg += 45)
                        {
                            Vector3 dir = SphericalDirHS(azDeg, pitchDeg);
                            foreach (Vector2 uv in probeUvs)
                            {
                                float litOrig = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                    res, uv, dir, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, maxUp, 1.0f, out _);
                                float litZeroBot = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                    zeroBotRes, uv, dir, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, maxUp, 1.0f, out _);
                                Assert.AreEqual(litOrig, litZeroBot, 0.0f,
                                    $"Cross-hemisphere leak detected at pitch={pitchDeg}, az={azDeg}, maxUp={maxUp}, uv={uv}.");
                            }
                        }
                    }
                }

                // Converse: zeroing top map leaves all strictly lower-hemisphere (lu < 0) evaluations bit-identical
                float[] lowerPitches = { -15.0f, -45.0f, -75.0f, -90.0f };
                foreach (float pitchDeg in lowerPitches)
                {
                    for (int azDeg = -180; azDeg < 180; azDeg += 60)
                    {
                        Vector3 dir = SphericalDirHS(azDeg, pitchDeg);
                        foreach (Vector2 uv in probeUvs)
                        {
                            float litOrig = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                res, uv, dir, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, 1.0f, 0.65f, out _);
                            float litZeroTop = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                zeroTopRes, uv, dir, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, 1.0f, 0.65f, out _);
                            Assert.AreEqual(litOrig, litZeroTop, 0.0f,
                                $"Lower-hemisphere leak detected at pitch={pitchDeg}, az={azDeg}, uv={uv}.");
                        }
                    }
                }

                // 4. C1 zenith & nadir continuity under BOTH unclamped (1.0) and beauty-clamped (maxUpSin=0.70, maxDownSin=0.60)
                (float maxUpSin, float maxDownSin)[] clampModes =
                {
                    (1.0f, 1.0f),
                    (0.70f, 0.60f),
                };

                foreach (var mode in clampModes)
                {
                    foreach (Vector2 uv in probeUvs)
                    {
                        float zenPole = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                            res, uv, Vector3.up, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, mode.maxUpSin, mode.maxDownSin, out _);
                        float nadPole = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                            res, uv, Vector3.down, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, mode.maxUpSin, mode.maxDownSin, out _);

                        float zenMin = float.MaxValue, zenMax = float.MinValue;
                        float nadMin = float.MaxValue, nadMax = float.MinValue;
                        for (int azDeg = 0; azDeg < 360; azDeg += 30)
                        {
                            float zRing = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                res, uv, SphericalDirHS(azDeg, 89.5f), 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, mode.maxUpSin, mode.maxDownSin, out _);
                            float nRing = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                res, uv, SphericalDirHS(azDeg, -89.5f), 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, mode.maxUpSin, mode.maxDownSin, out _);

                            zenMin = Mathf.Min(zenMin, zRing);
                            zenMax = Mathf.Max(zenMax, zRing);
                            nadMin = Mathf.Min(nadMin, nRing);
                            nadMax = Mathf.Max(nadMax, nRing);
                            Assert.LessOrEqual(Mathf.Abs(zRing - zenPole), 0.01f,
                                $"Zenith C1 discontinuity at uv={uv}, az={azDeg}, maxUp={mode.maxUpSin}.");
                            Assert.LessOrEqual(Mathf.Abs(nRing - nadPole), 0.01f,
                                $"Nadir C1 discontinuity at uv={uv}, az={azDeg}, maxDown={mode.maxDownSin}.");
                        }

                        Assert.LessOrEqual(zenMax - zenMin, 0.01f,
                            $"Zenith ring azimuth variation too large ({zenMax - zenMin:F4}) for maxUp={mode.maxUpSin}.");
                        Assert.LessOrEqual(nadMax - nadMin, 0.01f,
                            $"Nadir ring azimuth variation too large ({nadMax - nadMin:F4}) for maxDown={mode.maxDownSin}.");
                    }
                }

                // Verify beauty-clamp actually lifts zenith shadow threshold: St=0.65 is shadowed at 1.0, lit at maxUpSin=0.70
                float zenithUnclampedMid = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                    0.5f, 0.5f, 1.0f, 1.0f, new Vector4(0.65f, 0.65f, 0.5f, 0.5f),
                    Vector3.up, 0.045f, false, 1.0f, 1.0f, 1.0f, out _);
                float zenithBeautyClampedMid = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                    0.5f, 0.5f, 1.0f, 1.0f, new Vector4(0.65f, 0.65f, 0.5f, 0.5f),
                    Vector3.up, 0.045f, false, 1.0f, 0.70f, 1.0f, out _);
                Assert.Less(zenithUnclampedMid, 0.05f, "St=0.65 should be zenith-shadowed when maxUpSin=1.0.");
                Assert.Greater(zenithBeautyClampedMid, 0.95f, "St=0.65 should be zenith-lit when maxUpSin=0.70 (0.78*0.70=0.546).");

                // 5. Fix 3b exact front (1.0) and exact back (0.0) across interior face texels
                foreach (Vector2 uv in probeUvs)
                {
                    float litFront = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                        res, uv, Vector3.forward, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, 1.0f, 1.0f, out _);
                    float litBack = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                        res, uv, Vector3.back, 0.045f, res.Landmarks.SuggestedFlipHorizontal, 1.0f, 1.0f, 1.0f, out _);
                    Assert.AreEqual(1.0f, litFront, 1e-5f, $"Fix 3b exact front must be 1.0 at uv={uv}, got {litFront:F5}.");
                    Assert.AreEqual(0.0f, litBack, 1e-5f, $"Fix 3b exact back must be 0.0 at uv={uv}, got {litBack:F5}.");
                }

                // 6. Smooth non-black eye-hole harmonic inpainting (ToonEye compatibility)
                Vector2[] eyeHoleCenters =
                {
                    new Vector2(0.50f - eyeOffsetU, eyeCenterV),
                    new Vector2(0.50f + eyeOffsetU, eyeCenterV),
                };

                foreach (Vector2 eyeUv in eyeHoleCenters)
                {
                    Color32 baseEye = SampleNearest(res, eyeUv.x, eyeUv.y);
                    Assert.GreaterOrEqual(baseEye.a, 245, $"Enclosed eye hole A-mask must remain hole-filled at {eyeUv}.");

                    Color32 eyeOmni = SampleOmniNearest(res, eyeUv.x, eyeUv.y);
                    float eyeSt = eyeOmni.r / 255.0f;
                    float eyeSb = eyeOmni.g / 255.0f;
                    Vector3 eyeBent = ToonFaceSdfBaker.OctDecodeNormal(new Vector2(eyeOmni.b / 255.0f, eyeOmni.a / 255.0f));

                    Assert.GreaterOrEqual(eyeSt, 0.40f, $"Eye hole S_top_sw must be smoothly non-black at {eyeUv}, got {eyeSt:F3}.");
                    Assert.GreaterOrEqual(eyeSb, 0.35f, $"Eye hole S_bot_sw must be smoothly non-black at {eyeUv}, got {eyeSb:F3}.");
                    Assert.Greater(eyeBent.z, 0.45f, $"Eye hole bent normal must face forward cleanly at {eyeUv}, got {eyeBent}.");

                    // Check local smoothness across the enclosed hole interior (no sharp rim step or dark pit)
                    int cx = Mathf.RoundToInt(eyeUv.x * (res.OmniResolution - 1));
                    int cy = Mathf.RoundToInt(eyeUv.y * (res.OmniResolution - 1));
                    float maxAdjJump = 0.0f;
                    for (int dy = -3; dy <= 3; dy++)
                    {
                        for (int dx = -3; dx <= 3; dx++)
                        {
                            Color32 a = res.OmniPixels[(cy + dy) * res.OmniResolution + (cx + dx)];
                            Color32 b = res.OmniPixels[(cy + dy) * res.OmniResolution + (cx + dx + 1)];
                            maxAdjJump = Mathf.Max(maxAdjJump, Mathf.Abs(a.r - b.r) / 255.0f);
                            maxAdjJump = Mathf.Max(maxAdjJump, Mathf.Abs(a.g - b.g) / 255.0f);
                        }
                    }
                    Assert.LessOrEqual(maxAdjJump, 0.06f, $"Eye hole inpainting should be smooth without harsh rim jump, maxJump={maxAdjJump:F4}.");
                }
            }
            finally
            {
                if (omniTex != null)
                    Object.DestroyImmediate(omniTex);
                Object.DestroyImmediate(mesh);
            }
        }

        private static Vector3 SphericalDirHS(float azimuthDeg, float pitchDeg)
        {
            float azRad = azimuthDeg * Mathf.Deg2Rad;
            float pitchRad = pitchDeg * Mathf.Deg2Rad;
            float cosP = Mathf.Cos(pitchRad);
            return new Vector3(-Mathf.Sin(azRad) * cosP, Mathf.Sin(pitchRad), Mathf.Cos(azRad) * cosP).normalized;
        }

        private static Color32 SampleOmniNearest(ToonFaceSdfBakeResult result, float u, float v)
        {
            int px = Mathf.Clamp(Mathf.RoundToInt(u * (result.OmniResolution - 1)), 0, result.OmniResolution - 1);
            int py = Mathf.Clamp(Mathf.RoundToInt(v * (result.OmniResolution - 1)), 0, result.OmniResolution - 1);
            return result.OmniPixels[py * result.OmniResolution + px];
        }

        private static Mesh CreateSyntheticFaceMeshWithEyeHoles(
            bool mirrorUvX,
            float noseU,
            float noseV,
            float eyeOffsetU,
            float eyeCenterV,
            float eyeRadiusUv)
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
                    float localX = Mathf.Lerp(0.10f, -0.10f, fx);
                    float localY = Mathf.Lerp(-0.12f, 0.12f, fy);

                    float uRaw = Mathf.Lerp(0.16f, 0.84f, fx);
                    float u = mirrorUvX ? (1.0f - uRaw) : uRaw;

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

            var triList = new System.Collections.Generic.List<int>((grid - 1) * (grid - 1) * 6);
            float rSq = eyeRadiusUv * eyeRadiusUv;
            for (int y = 0; y < grid - 1; y++)
            {
                for (int x = 0; x < grid - 1; x++)
                {
                    int i00 = y * grid + x;
                    int i10 = i00 + 1;
                    int i01 = i00 + grid;
                    int i11 = i01 + 1;

                    Vector2 quadCenterUv = 0.25f * (uv1[i00] + uv1[i10] + uv1[i01] + uv1[i11]);
                    float dLeftSq = (quadCenterUv - new Vector2(0.50f - eyeOffsetU, eyeCenterV)).sqrMagnitude;
                    float dRightSq = (quadCenterUv - new Vector2(0.50f + eyeOffsetU, eyeCenterV)).sqrMagnitude;
                    if (dLeftSq < rSq || dRightSq < rSq)
                        continue;

                    triList.Add(i00);
                    triList.Add(i01);
                    triList.Add(i10);
                    triList.Add(i10);
                    triList.Add(i01);
                    triList.Add(i11);
                }
            }

            var mesh = new Mesh { name = mirrorUvX ? "SyntheticFaceEyeHole_MirrorUV" : "SyntheticFaceEyeHole_StdUV" };
            mesh.vertices = verts;
            mesh.uv = uv0;
            mesh.uv2 = uv1;
            mesh.triangles = triList.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
