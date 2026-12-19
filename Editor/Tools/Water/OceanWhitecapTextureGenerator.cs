using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.Water
{
    /// <summary>
    /// Clean-room offline procedural generator for VividRP's 1024x1024 seamlessly tileable
    /// open-sea whitecap composite mask (<c>Texture/Water/OceanWhitecapMask_1024.png</c>):
    ///   - R: Ridged filigree lace + soft aerated cloud halo (calibrated min=0, median~0.58, p90~0.92, max=1)
    ///   - G: 3-scale periodic micro-bubble perforation (range [0.55, 1.0], mean~0.93 for clean mip convergence)
    ///   - B: High-frequency fluffy breaking wave-hat crown granules
    ///   - A: Low-frequency macro breakup mask (mean~0.50) eliminating 30-80m tiling repetition
    /// Imported as linear BC7 with 11 Kaiser mip levels and 8x anisotropic filtering (~1.33 MB VRAM).
    /// </summary>
    public static class OceanWhitecapTextureGenerator
    {
        public const int TextureSize = 1024;
        public const string RelativeAssetPath = "Texture/Water/OceanWhitecapMask_1024.png";
        public const string CanonicalAssetPath = "Packages/com.vivid.render-pipelines/" + RelativeAssetPath;

        [MenuItem("Tools/VividRP/Water/Generate Ocean Whitecap Mask")]
        public static void GenerateFromMenu()
        {
            string summary = GenerateAsset();
            Debug.Log($"[VividRP] {summary}");
        }

        public static string GenerateAsset()
        {
            string assetPath = VividPackagePathUtility.GetPreferredAssetPath(RelativeAssetPath);
            string fullPath = Path.GetFullPath(assetPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            const int n = TextureSize;
            const int total = n * n;

            float[] rawR = new float[total];
            float[] rawG = new float[total];
            float[] rawB = new float[total];
            float[] rawA = new float[total];

            // Precompute all 4 channels in parallel across scanlines using exact integer-period
            // gradient & Worley cellular noises so all 4 edges wrap seamlessly with zero seam.
            Parallel.For(0, n, y =>
            {
                float v = (y + 0.5f) / n;
                int row = y * n;
                for (int x = 0; x < n; x++)
                {
                    float u = (x + 0.5f) / n;
                    int idx = row + x;

                    // Domain warp shared gently by filigree lace (periodic at period 6 and 14)
                    float wx = PeriodicGradNoise(u, v, 6, 101u) * 0.042f + PeriodicGradNoise(u, v, 14, 211u) * 0.016f;
                    float wy = PeriodicGradNoise(u, v, 6, 307u) * 0.042f + PeriodicGradNoise(u, v, 14, 409u) * 0.016f;
                    float wu = Wrap01(u + wx);
                    float wv = Wrap01(v + wy);

                    // --- Channel R: Fine ridged cellular filigree web + soft aerated cloud halo ---
                    // 1) Organic Voronoi edge webs (bright sharp strands, dark rounded open-water pockets)
                    float vEdge0 = PeriodicWorleyEdge(wu, wv, 8, 503u, out float f1_0);
                    float vEdge1 = PeriodicWorleyEdge(wu, wv, 18, 617u, out float f1_1);
                    float vEdge2 = PeriodicWorleyEdge(wu, wv, 38, 733u, out _);

                    float web0 = Mathf.Exp(-vEdge0 * 7.5f);
                    float web1 = Mathf.Exp(-vEdge1 * 9.0f);
                    float web2 = Mathf.Exp(-vEdge2 * 10.5f);

                    // Break web uniformity with periodic ridged multifractal filaments
                    float r0 = RidgedNoise(wu, wv, 8, 821u);
                    float r1 = RidgedNoise(wu, wv, 16, 941u);
                    float r2 = RidgedNoise(wu, wv, 32, 1061u);
                    float r3 = RidgedNoise(wu, wv, 64, 1187u);
                    float ridged = r0 * 0.34f + r1 * 0.30f + r2 * 0.22f + r3 * 0.14f;

                    float strands = Mathf.Clamp01(web0 * 0.44f + web1 * 0.34f + web2 * 0.22f);
                    float filigree = Mathf.Clamp01(strands * 0.62f + ridged * 0.52f);

                    // 2) Soft 5-octave aerated cloud halo surrounding strands + pocket voids
                    float cloud = 0.5f + 0.5f * (
                        PeriodicGradNoise(wu, wv, 4, 1301u) * 0.38f +
                        PeriodicGradNoise(wu, wv, 8, 1427u) * 0.26f +
                        PeriodicGradNoise(wu, wv, 16, 1553u) * 0.18f +
                        PeriodicGradNoise(wu, wv, 32, 1693u) * 0.11f +
                        PeriodicGradNoise(wu, wv, 64, 1811u) * 0.07f);
                    float pocketVoid = SmoothStep(0.05f, 0.42f, f1_0) * 0.65f + SmoothStep(0.04f, 0.38f, f1_1) * 0.35f;

                    // Combine: thin ridges sit at top [0.78..1.0], soft clouds fill [0.35..0.78], pocket holes sit at [0..0.35]
                    rawR[idx] = Mathf.Clamp01(cloud * 0.52f + filigree * 0.58f - (1.0f - pocketVoid) * 0.24f);

                    // --- Channel G: 3-scale periodic micro-bubble perforation ([0.56, 1.0], mean ~ 0.94 for clean mip convergence) ---
                    // Bright bubble walls (~0.985-1.0) with clustered crisp circular dark pores (~0.56-0.74) at ~11cm, 4.8cm, 2.1cm (at 4m tile)
                    float bEdge0 = PeriodicWorleyEdge(u, v, 36, 2003u, out float bF1_0);
                    float bEdge1 = PeriodicWorleyEdge(u, v, 84, 2129u, out float bF1_1);
                    float bEdge2 = PeriodicWorleyEdge(u, v, 192, 2267u, out float bF1_2);

                    // Organically clustered round pores (~15-19% area) so close-up lace perforates cleanly
                    // while coarse mip average stays ~0.94 (avoiding far-field dimming under saturate(4.5 * (G - 0.76)))
                    float clusterMod = 0.5f + 0.5f * (
                        PeriodicGradNoise(u, v, 12, 2389u) * 0.65f +
                        PeriodicGradNoise(u, v, 28, 2503u) * 0.35f);
                    float pore0 = (1.0f - SmoothStep(0.08f, 0.22f, bF1_0)) * SmoothStep(0.03f, 0.14f, bEdge0) * SmoothStep(0.28f, 0.72f, clusterMod);
                    float pore1 = (1.0f - SmoothStep(0.08f, 0.21f, bF1_1)) * SmoothStep(0.03f, 0.13f, bEdge1) * (0.42f + 0.58f * clusterMod);
                    float pore2 = (1.0f - SmoothStep(0.09f, 0.22f, bF1_2)) * SmoothStep(0.02f, 0.12f, bEdge2) * 0.62f;
                    float poreDepth = Mathf.Clamp01(Mathf.Max(pore0, Mathf.Max(pore1 * 0.88f, pore2 * 0.65f)));

                    float wallBoost = 0.985f + 0.015f * Mathf.Clamp01(Mathf.Exp(-bEdge1 * 10.0f));
                    rawG[idx] = Mathf.Lerp(wallBoost, 0.56f, poreDepth);

                    // --- Channel B: High-frequency fluffy breaking wave-hat crown billows & spray tufts ---
                    // Domain-warped turbulent FBM + wispy crest ridges + fine frothy grain (zero uniform polka-dots)
                    float hWx = PeriodicGradNoise(u, v, 10, 2713u) * 0.028f + PeriodicGradNoise(u, v, 24, 2837u) * 0.010f;
                    float hWy = PeriodicGradNoise(u, v, 10, 2953u) * 0.028f + PeriodicGradNoise(u, v, 24, 3067u) * 0.010f;
                    float hu = Wrap01(u + hWx);
                    float hv = Wrap01(v + hWy);

                    float b0 = 0.5f + 0.5f * PeriodicGradNoise(hu, hv, 8, 3001u);
                    float b1 = 0.5f + 0.5f * PeriodicGradNoise(hu, hv, 16, 3137u);
                    float b2 = 0.5f + 0.5f * PeriodicGradNoise(hu, hv, 32, 3259u);
                    float b3 = 0.5f + 0.5f * PeriodicGradNoise(u, v, 64, 3391u);
                    float b4 = 0.5f + 0.5f * PeriodicGradNoise(u, v, 128, 3527u);
                    float b5 = 0.5f + 0.5f * PeriodicGradNoise(u, v, 256, 3659u);
                    float tufts = b0 * 0.26f + b1 * 0.24f + b2 * 0.20f + b3 * 0.15f + b4 * 0.09f + b5 * 0.06f;
                    float hatRidge = RidgedNoise(hu, hv, 16, 3779u) * 0.55f + RidgedNoise(hu, hv, 36, 3911u) * 0.45f;
                    float crestBillow = Mathf.Clamp01(tufts * 0.78f + hatRidge * 0.34f - 0.10f);
                    rawB[idx] = Mathf.Pow(crestBillow, 1.40f);

                    // --- Channel A: Low-frequency macro anti-tiling breakup mask (mean ~ 0.50) ---
                    float a0 = PeriodicGradNoise(u, v, 2, 4001u);
                    float a1 = PeriodicGradNoise(u, v, 4, 4127u);
                    float a2 = PeriodicGradNoise(u, v, 8, 4259u);
                    rawA[idx] = Mathf.Clamp01(0.5f + (a0 * 0.54f + a1 * 0.30f + a2 * 0.16f) * 0.72f);
                }
            });

            // Calibrate Channel R histogram strictly to min=0, median~0.58, p90~0.92, max=1.0
            CalibrateHistogramR(rawR, out float rMed, out float rP90);
            // Calibrate Channel B to crisp high-contrast breaking tufts [0..1]
            NormalizePercentiles(rawB, 0.01f, 0.99f);
            // Center Channel A cleanly around 0.50 with natural spread [0.05..0.95]
            NormalizePercentiles(rawA, 0.01f, 0.99f);

            double sumR = 0, sumG = 0, sumB = 0, sumA = 0;
            int porePixels = 0;
            Color32[] pixels = new Color32[total];
            for (int i = 0; i < total; i++)
            {
                float cr = Mathf.Clamp01(rawR[i]);
                float cg = Mathf.Clamp(rawG[i], 0.55f, 1.0f);
                float cb = Mathf.Clamp01(rawB[i]);
                float ca = Mathf.Clamp01(rawA[i]);
                sumR += cr;
                sumG += cg;
                sumB += cb;
                sumA += ca;
                if (cg < 0.78f) porePixels++;
                pixels[i] = new Color32(
                    (byte)Mathf.RoundToInt(cr * 255.0f),
                    (byte)Mathf.RoundToInt(cg * 255.0f),
                    (byte)Mathf.RoundToInt(cb * 255.0f),
                    (byte)Mathf.RoundToInt(ca * 255.0f));
            }

            Texture2D tex = new Texture2D(n, n, TextureFormat.RGBA32, false, true);
            try
            {
                tex.SetPixels32(pixels);
                tex.Apply(false, false);
                File.WriteAllBytes(fullPath, tex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                importer.alphaIsTransparency = false;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 8;
                importer.mipmapEnabled = true;
                importer.mipmapFilter = TextureImporterMipFilter.KaiserFilter;
                importer.mipMapsPreserveCoverage = false;
                importer.maxTextureSize = TextureSize;
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                importer.SaveAndReimport();
            }

            return $"Generated {assetPath} ({n}x{n}, BC7 linear, Aniso 8x, Kaiser Mips) | "
                 + $"R(mean={sumR / total:F3}, med={rMed:F3}, p90={rP90:F3}) "
                 + $"G(mean={sumG / total:F3}, porePct={100.0 * porePixels / total:F1}%) "
                 + $"B(mean={sumB / total:F3}) A(mean={sumA / total:F3})";
        }

        private static void CalibrateHistogramR(float[] data, out float finalMedian, out float finalP90)
        {
            float[] sorted = (float[])data.Clone();
            Array.Sort(sorted);
            int len = sorted.Length;
            float p01 = sorted[(int)(len * 0.005f)];
            float p50 = sorted[(int)(len * 0.50f)];
            float p90 = sorted[(int)(len * 0.90f)];
            float p99 = sorted[(int)(len * 0.995f)];

            float spanLo = Mathf.Max(p50 - p01, 1e-4f);
            float spanMid = Mathf.Max(p90 - p50, 1e-4f);
            float spanHi = Mathf.Max(p99 - p90, 1e-4f);

            // Smooth monotonic piecewise remap: p01->0.0, p50->0.58, p90->0.92, p99->1.0
            for (int i = 0; i < len; i++)
            {
                float x = data[i];
                float y;
                if (x <= p01)
                    y = 0.0f;
                else if (x <= p50)
                    y = 0.58f * ((x - p01) / spanLo);
                else if (x <= p90)
                    y = 0.58f + 0.34f * ((x - p50) / spanMid);
                else if (x < p99)
                    y = 0.92f + 0.08f * ((x - p90) / spanHi);
                else
                    y = 1.0f;
                data[i] = Mathf.Clamp01(y);
            }

            Array.Copy(data, sorted, len);
            Array.Sort(sorted);
            finalMedian = sorted[(int)(len * 0.50f)];
            finalP90 = sorted[(int)(len * 0.90f)];
        }

        private static void NormalizePercentiles(float[] data, float loFrac, float hiFrac)
        {
            float[] sorted = (float[])data.Clone();
            Array.Sort(sorted);
            int len = sorted.Length;
            float lo = sorted[(int)(len * loFrac)];
            float hi = sorted[(int)(len * hiFrac)];
            float inv = 1.0f / Mathf.Max(hi - lo, 1e-4f);
            for (int i = 0; i < len; i++)
                data[i] = Mathf.Clamp01((data[i] - lo) * inv);
        }

        private static float Wrap01(float x)
        {
            x -= Mathf.Floor(x);
            return x;
        }

        private static float SmoothStep(float e0, float e1, float x)
        {
            float t = Mathf.Clamp01((x - e0) / Mathf.Max(e1 - e0, 1e-5f));
            return t * t * (3.0f - 2.0f * t);
        }

        private static uint Hash2D(int ix, int iy, uint seed)
        {
            uint h = (uint)ix * 374761393u + (uint)iy * 668265263u + seed * 1442695041u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }

        private static float PeriodicGradNoise(float u, float v, int period, uint seed)
        {
            float px = u * period;
            float py = v * period;
            int x0 = (int)Mathf.Floor(px);
            int y0 = (int)Mathf.Floor(py);
            float fx = px - x0;
            float fy = py - y0;

            int ix0 = ((x0 % period) + period) % period;
            int iy0 = ((y0 % period) + period) % period;
            int ix1 = (ix0 + 1) % period;
            int iy1 = (iy0 + 1) % period;

            // Quintic C2 interpolation
            float ux = fx * fx * fx * (fx * (fx * 6.0f - 15.0f) + 10.0f);
            float uy = fy * fy * fy * (fy * (fy * 6.0f - 15.0f) + 10.0f);

            float g00 = GradDot(ix0, iy0, fx, fy, seed);
            float g10 = GradDot(ix1, iy0, fx - 1.0f, fy, seed);
            float g01 = GradDot(ix0, iy1, fx, fy - 1.0f, seed);
            float g11 = GradDot(ix1, iy1, fx - 1.0f, fy - 1.0f, seed);

            float nx0 = g00 + (g10 - g00) * ux;
            float nx1 = g01 + (g11 - g01) * ux;
            return nx0 + (nx1 - nx0) * uy;
        }

        private static float GradDot(int ix, int iy, float dx, float dy, uint seed)
        {
            uint h = Hash2D(ix, iy, seed);
            float ang = (h & 0xFFFFu) * (6.28318530718f / 65536.0f);
            return Mathf.Cos(ang) * dx + Mathf.Sin(ang) * dy;
        }

        private static float RidgedNoise(float u, float v, int period, uint seed)
        {
            float n = PeriodicGradNoise(u, v, period, seed);
            float ridge = 1.0f - Mathf.Clamp01(Mathf.Abs(n) * 1.45f);
            return ridge * ridge * ridge;
        }

        private static float PeriodicWorleyEdge(float u, float v, int period, uint seed, out float f1Out)
        {
            float px = u * period;
            float py = v * period;
            int cx = (int)Mathf.Floor(px);
            int cy = (int)Mathf.Floor(py);
            float fx = px - cx;
            float fy = py - cy;

            float d1 = 8.0f;
            float d2 = 8.0f;
            for (int oy = -1; oy <= 1; oy++)
            {
                int ny = ((cy + oy) % period + period) % period;
                for (int ox = -1; ox <= 1; ox++)
                {
                    int nx = ((cx + ox) % period + period) % period;
                    uint h0 = Hash2D(nx, ny, seed);
                    uint h1 = Hash2D(nx, ny, seed ^ 0x9E3779B9u);
                    float jx = 0.12f + 0.76f * ((h0 & 0xFFFFu) / 65535.0f);
                    float jy = 0.12f + 0.76f * ((h1 & 0xFFFFu) / 65535.0f);
                    float dx = (ox + jx) - fx;
                    float dy = (oy + jy) - fy;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (dist < d1)
                    {
                        d2 = d1;
                        d1 = dist;
                    }
                    else if (dist < d2)
                    {
                        d2 = dist;
                    }
                }
            }
            f1Out = d1;
            return Mathf.Max(0.0f, d2 - d1);
        }
    }
}
