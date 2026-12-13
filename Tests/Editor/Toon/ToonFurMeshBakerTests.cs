using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using VividRP.Editor.Toon;

namespace VividRP.Editor.Tests.Toon
{
    [TestFixture]
    public sealed class ToonFurMeshBakerTests
    {
        [Test]
        public void Bake_TailSpine_CurvedJTube_UnwrapsCylindricalUv1AlignsCombFlowAndDropsSpikes()
        {
            const float radius = 0.04f;
            const float expectedArcLength = 0.62f;
            Mesh source = CreateCurvedTailWithSpikes(radius, expectedArcLength);
            Mesh baked = null;
            try
            {
                ToonFurMeshBakeOptions options = ToonFurMeshBakeOptions.CreatePreset(ToonFurBakePreset.TailSpine);
                options.TaubinSmoothingPasses = 2;
                options.MaxSpikeTriangles = 64;

                baked = ToonFurMeshBaker.Bake(source, optionalAlbedoMap: null, in options, out ToonFurMeshBakeReport report);

                Assert.IsTrue(report.Success, report.Diagnostic);
                Assert.IsNotNull(baked);
                Assert.AreEqual(1, report.ProcessedComponentCount, "Expected single main tail core after spike cleanup.");
                Assert.AreEqual(2, report.DroppedSpikeComponentCount, "Expected both rigid detached spikes to be dropped.");
                Assert.Greater(report.SeamCloneCount, 0, "Expected cylindrical seam vertices to be cloned for unwrap.");
                Assert.Greater(report.UnwrappedSeamTriangleCount, 0, "Expected seam-crossing triangles to be unwrapped.");
                Assert.IsTrue(report.Uv7Baked, "UV7 smooth normals should be baked.");
                Assert.IsTrue(report.Uv4Preserved, "UV4 must stay untouched for MotionVectors.");

                // Geodesic arc length & circumference accuracy
                Assert.AreEqual(expectedArcLength, report.MeasuredArcLength, expectedArcLength * 0.18f,
                    $"Measured geodesic arc length drifted: {report.MeasuredArcLength:F3}m vs {expectedArcLength:F3}m.");
                float expectedCircum = 2.0f * Mathf.PI * radius;
                Assert.AreEqual(expectedCircum, report.MeasuredMeanCircumference, expectedCircum * 0.20f);
                Assert.AreEqual(Mathf.Round(report.RecommendedStrandTiling.x), report.RecommendedStrandTiling.x, 1e-4f,
                    "Recommended U tiling must be an integer for seamless 360-degree cylindrical wrap.");

                // Zero seam-stretched triangles in UV1
                Vector2[] uv1 = baked.uv2;
                int[] tris = baked.triangles;
                Assert.AreEqual(baked.vertexCount, uv1.Length);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    float u0 = uv1[tris[t]].x;
                    float u1 = uv1[tris[t + 1]].x;
                    float u2 = uv1[tris[t + 2]].x;
                    float spanU = Mathf.Max(u0, Mathf.Max(u1, u2)) - Mathf.Min(u0, Mathf.Min(u1, u2));
                    Assert.LessOrEqual(spanU, 0.50f,
                        $"Triangle {t / 3} spans UV1.x={spanU:F3} > 0.5 (cylindrical seam unwrap failed).");
                }

                // UV2 comb flow unit-length & tangent to smooth normal; COLOR.r ramps up from root -> plume
                var uv2Comb = new List<Vector3>();
                baked.GetUVs(ToonFurMeshBaker.CombFlowUvChannel, uv2Comb);
                Assert.AreEqual(baked.vertexCount, uv2Comb.Count);

                Vector3[] normals = baked.normals;
                Color[] colors = baked.colors;
                double rootLenSum = 0.0, plumeLenSum = 0.0;
                int rootCnt = 0, plumeCnt = 0;

                for (int i = 0; i < baked.vertexCount; i++)
                {
                    Assert.AreEqual(1.0f, uv2Comb[i].magnitude, 0.03f, $"UV2 comb vector not unit length at v={i}.");
                    Assert.Less(Mathf.Abs(Vector3.Dot(uv2Comb[i], normals[i])), 0.25f,
                        $"UV2 comb vector should lie tangent to the tail surface at v={i}.");

                    float s = colors[i].g;
                    if (s < 0.06f) { rootLenSum += colors[i].r; rootCnt++; }
                    else if (s > 0.55f && s < 0.85f) { plumeLenSum += colors[i].r; plumeCnt++; }
                }

                Assert.Greater(rootCnt, 0);
                Assert.Greater(plumeCnt, 0);
                Assert.Greater(plumeLenSum / plumeCnt, rootLenSum / rootCnt + 0.30,
                    "Plume fur length mask (COLOR.r) must be significantly fuller than root waist taper.");
            }
            finally
            {
                Object.DestroyImmediate(source);
                if (baked != null) Object.DestroyImmediate(baked);
            }
        }

        [Test]
        public void Bake_EarPinna_WithPinkInnerAlbedo_ZeroMasksBareInnerSkinAndKeepsOuterVelvet()
        {
            Mesh ear = CreateSyntheticEarCone();
            Texture2D albedo = CreateEarAlbedoPinkFrontPurpleBack(64);
            Mesh baked = null;
            try
            {
                ToonFurMeshBakeOptions options = ToonFurMeshBakeOptions.CreatePreset(ToonFurBakePreset.EarPinna);
                options.BareSkinFacingOS = Vector3.forward; // Front inner ear faces +Z in local space

                baked = ToonFurMeshBaker.Bake(ear, albedo, in options, out ToonFurMeshBakeReport report);

                Assert.IsTrue(report.Success, report.Diagnostic);
                Assert.IsNotNull(baked);
                Assert.Greater(report.BareSkinVertexCount, 10, "Expected pink front inner ear vertices to be zero-masked.");
                Assert.IsTrue(report.Uv7Baked);
                Assert.IsTrue(report.Uv4Preserved);

                Vector3[] normals = baked.normals;
                Color[] colors = baked.colors;
                Vector2[] uv0 = baked.uv;
                int pinkBareChecked = 0;
                int purpleVelvetChecked = 0;

                for (int i = 0; i < baked.vertexCount; i++)
                {
                    // Deep inside pink front face (uv0.y < 0.30 and facing +Z)
                    if (uv0[i].y < 0.28f && normals[i].z > 0.70f && colors[i].g > 0.25f && colors[i].g < 0.75f)
                    {
                        Assert.AreEqual(0.0f, colors[i].r, 1e-3f,
                            $"Bare pink inner ear vertex {i} must have COLOR.r == 0 to clip outer fur shells.");
                        pinkBareChecked++;
                    }
                    // Deep inside purple outer back face (uv0.y > 0.72 and facing -Z)
                    else if (uv0[i].y > 0.72f && normals[i].z < -0.60f && colors[i].g > 0.30f && colors[i].g < 0.80f)
                    {
                        Assert.Greater(colors[i].r, 0.55f,
                            $"Outer purple ear vertex {i} should keep active velvet fur length mask.");
                        purpleVelvetChecked++;
                    }
                }

                Assert.Greater(pinkBareChecked, 0, "Synthetic ear test did not cover inner pink vertices.");
                Assert.Greater(purpleVelvetChecked, 0, "Synthetic ear test did not cover outer purple vertices.");
            }
            finally
            {
                Object.DestroyImmediate(ear);
                Object.DestroyImmediate(albedo);
                if (baked != null) Object.DestroyImmediate(baked);
            }
        }

        [Test]
        public void Bake_PlushTuft_MirroredPair_TapersBackFacesAndMirrorsCombFlow()
        {
            Mesh tufts = CreateMirroredTuftPair();
            Mesh baked = null;
            try
            {
                ToonFurMeshBakeOptions options = ToonFurMeshBakeOptions.CreatePreset(ToonFurBakePreset.PlushTuft);
                options.FrontFacingOS = Vector3.forward;
                options.BackFaceLengthScale = 0.15f;

                baked = ToonFurMeshBaker.Bake(tufts, optionalAlbedoMap: null, in options, out ToonFurMeshBakeReport report);

                Assert.IsTrue(report.Success, report.Diagnostic);
                Assert.IsNotNull(baked);
                Assert.AreEqual(2, report.ProcessedComponentCount, "Expected both mirrored tufts to be processed.");

                Vector3[] verts = baked.vertices;
                Vector3[] normals = baked.normals;
                Color[] colors = baked.colors;
                var uv2Comb = new List<Vector3>();
                baked.GetUVs(ToonFurMeshBaker.CombFlowUvChannel, uv2Comb);

                double frontLenSum = 0.0, backLenSum = 0.0;
                int frontCnt = 0, backCnt = 0;
                double leftCombX = 0.0, rightCombX = 0.0;
                int leftCnt = 0, rightCnt = 0;

                for (int i = 0; i < baked.vertexCount; i++)
                {
                    if (colors[i].g > 0.45f)
                    {
                        if (normals[i].z > 0.55f) { frontLenSum += colors[i].r; frontCnt++; }
                        else if (normals[i].z < -0.55f) { backLenSum += colors[i].r; backCnt++; }
                    }

                    if (verts[i].x > 0.02f) { rightCombX += uv2Comb[i].x; rightCnt++; }
                    else if (verts[i].x < -0.02f) { leftCombX += uv2Comb[i].x; leftCnt++; }
                }

                Assert.Greater(frontCnt, 0);
                Assert.Greater(backCnt, 0);
                Assert.Greater(frontLenSum / frontCnt, backLenSum / backCnt + 0.35,
                    "Front-facing tuft fur must stay fuller than back-facing anti-clip scalp side.");
                Assert.Greater(rightCnt, 0);
                Assert.Greater(leftCnt, 0);
                Assert.Less((rightCombX / rightCnt) * (leftCombX / leftCnt), 0.0,
                    "Mirrored left/right tufts should sweep symmetrically outward with opposite X comb signs.");
            }
            finally
            {
                Object.DestroyImmediate(tufts);
                if (baked != null) Object.DestroyImmediate(baked);
            }
        }

        private static Mesh CreateCurvedTailWithSpikes(float radius, float totalArcLen)
        {
            const int rings = 28;
            const int segs = 16;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            // Quarter-circle J-curve starting at top waist (0, 0.70, 0), curving down (-Y) then outward (+X)
            float bendRadius = totalArcLen / (0.5f * Mathf.PI);
            for (int r = 0; r < rings; r++)
            {
                float s = (float)r / (rings - 1);
                float angle = s * (0.5f * Mathf.PI);
                Vector3 center = new Vector3(
                    bendRadius * (1.0f - Mathf.Cos(angle)),
                    0.70f - bendRadius * Mathf.Sin(angle),
                    0.0f);
                Vector3 tangent = new Vector3(Mathf.Sin(angle), -Mathf.Cos(angle), 0.0f).normalized;
                Vector3 nrm = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0.0f).normalized;
                Vector3 bin = Vector3.forward;

                float ringRad = radius * (1.0f - 0.15f * s);
                for (int j = 0; j < segs; j++)
                {
                    float phi = (float)j / segs * 2.0f * Mathf.PI;
                    Vector3 p = center + (nrm * Mathf.Cos(phi) + bin * Mathf.Sin(phi)) * ringRad;
                    verts.Add(p);
                    uvs.Add(new Vector2((float)j / segs, s));
                }
            }

            for (int r = 0; r < rings - 1; r++)
            {
                for (int j = 0; j < segs; j++)
                {
                    int jn = (j + 1) % segs;
                    int i00 = r * segs + j;
                    int i10 = r * segs + jn;
                    int i01 = (r + 1) * segs + j;
                    int i11 = (r + 1) * segs + jn;
                    tris.Add(i00); tris.Add(i01); tris.Add(i10);
                    tris.Add(i10); tris.Add(i01); tris.Add(i11);
                }
            }

            // Add 2 detached small rigid spike tetrahedra near the tip (4 tris each <= MaxSpikeTriangles)
            void AddSpike(Vector3 pos)
            {
                int b = verts.Count;
                verts.Add(pos + new Vector3(0.0f, 0.0f, 0.0f));
                verts.Add(pos + new Vector3(0.01f, 0.0f, 0.0f));
                verts.Add(pos + new Vector3(0.0f, 0.01f, 0.0f));
                verts.Add(pos + new Vector3(0.0f, 0.0f, 0.015f));
                for (int k = 0; k < 4; k++) uvs.Add(Vector2.zero);
                tris.Add(b + 0); tris.Add(b + 1); tris.Add(b + 2);
                tris.Add(b + 0); tris.Add(b + 2); tris.Add(b + 3);
                tris.Add(b + 0); tris.Add(b + 3); tris.Add(b + 1);
                tris.Add(b + 1); tris.Add(b + 3); tris.Add(b + 2);
            }
            AddSpike(new Vector3(bendRadius + 0.08f, 0.70f - bendRadius, 0.05f));
            AddSpike(new Vector3(bendRadius + 0.08f, 0.70f - bendRadius, -0.05f));

            var mesh = new Mesh { name = "SyntheticCurvedTail" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateSyntheticEarCone()
        {
            const int rings = 18;
            const int segs = 20;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            for (int r = 0; r < rings; r++)
            {
                float s = (float)r / (rings - 1);
                float radX = Mathf.Lerp(0.032f, 0.004f, s);
                float radZ = Mathf.Lerp(0.020f, 0.003f, s);
                float y = s * 0.085f;
                for (int j = 0; j < segs; j++)
                {
                    float phi = (float)j / segs * 2.0f * Mathf.PI;
                    float px = 0.05f + Mathf.Cos(phi) * radX;
                    float pz = Mathf.Sin(phi) * radZ; // pz > 0 => front inner ear (+Z); pz < 0 => back outer ear (-Z)
                    verts.Add(new Vector3(px, y, pz));
                    // Map front (+Z, sin(phi) > 0) to UV0.y in [0.05..0.42] (pink), back (-Z) to [0.58..0.95] (purple)
                    float v0 = Mathf.Lerp(0.95f, 0.05f, Mathf.Sin(phi) * 0.5f + 0.5f);
                    uvs.Add(new Vector2(s, v0));
                }
            }

            for (int r = 0; r < rings - 1; r++)
            {
                for (int j = 0; j < segs; j++)
                {
                    int jn = (j + 1) % segs;
                    int i00 = r * segs + j;
                    int i10 = r * segs + jn;
                    int i01 = (r + 1) * segs + j;
                    int i11 = (r + 1) * segs + jn;
                    // Outward-facing Unity left-handed winding (+Z on front, -Z on back)
                    tris.Add(i00); tris.Add(i01); tris.Add(i10);
                    tris.Add(i10); tris.Add(i01); tris.Add(i11);
                }
            }

            var mesh = new Mesh { name = "SyntheticEarPinna" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Texture2D CreateEarAlbedoPinkFrontPurpleBack(int res)
        {
            var tex = new Texture2D(res, res, TextureFormat.RGBA32, mipChain: false, linear: false);
            var pix = new Color32[res * res];
            for (int y = 0; y < res; y++)
            {
                float v = (float)y / (res - 1);
                Color32 col = v < 0.48f
                    ? new Color32(236, 148, 168, 255) // Rosy pink inner ear skin (R > B)
                    : new Color32(118, 76, 198, 255); // Deep violet outer ear fur (B > R)
                for (int x = 0; x < res; x++)
                    pix[y * res + x] = col;
            }
            tex.SetPixels32(pix);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        private static Mesh CreateMirroredTuftPair()
        {
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            void AddTuft(float xSign)
            {
                const int rings = 10;
                const int segs = 12;
                int baseOffset = verts.Count;
                for (int r = 0; r < rings; r++)
                {
                    float s = (float)r / (rings - 1);
                    Vector3 cen = new Vector3(xSign * (0.05f + 0.02f * s), 0.03f * s, 0.0f);
                    float rad = Mathf.Lerp(0.010f, 0.002f, s);
                    for (int j = 0; j < segs; j++)
                    {
                        float phi = (float)j / segs * 2.0f * Mathf.PI;
                        verts.Add(cen + new Vector3(Mathf.Cos(phi) * rad, 0.0f, Mathf.Sin(phi) * rad));
                        uvs.Add(new Vector2((float)j / segs, s));
                    }
                }
                for (int r = 0; r < rings - 1; r++)
                {
                    for (int j = 0; j < segs; j++)
                    {
                        int jn = (j + 1) % segs;
                        int i00 = baseOffset + r * segs + j;
                        int i10 = baseOffset + r * segs + jn;
                        int i01 = baseOffset + (r + 1) * segs + j;
                        int i11 = baseOffset + (r + 1) * segs + jn;
                        tris.Add(i00); tris.Add(i01); tris.Add(i10);
                        tris.Add(i10); tris.Add(i01); tris.Add(i11);
                    }
                }
            }

            AddTuft(-1.0f);
            AddTuft(+1.0f);

            var mesh = new Mesh { name = "SyntheticMirroredTufts" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
