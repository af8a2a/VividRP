using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace VividRP.Samples.WaterLookDev.Editor
{
    /// <summary>
    /// Generates seamless tileable Assassin's Creed III style Multi-Ramp coastal foam textures:
    ///   - <c>OceanShoreFoam_MultiRampMask.png</c> (512x512 Linear RGBA8, Repeat):
    ///       R = sparse outer wisps: broken fragments of the primary foam-cell walls + drifting flecks (~10% coverage)
    ///       G = interconnected polygonal foam lace with mixed cell sizes and torn gaps (~30% coverage)
    ///       B = dense boiling frothy impact foam (~78% coverage)
    ///       A = high-contrast low-frequency organic shoreline breakup & height relief
    ///   - <c>OceanShoreFoam_MultiRampLUT.png</c> (256x8 Linear RGBA8, Clamp):
    ///       U = coastal foamAmount [0..1]
    ///       R = outer wisps activation ramp
    ///       G = medium lacy web activation ramp
    ///       B = inner dense froth activation ramp
    ///       A = subsurface aerated bubble veil ramp
    /// </summary>
    public static class OceanShoreFoamTextureGenerator
    {
        public const string DefaultMaskPath = "Packages/com.vivid.render-pipelines/Samples/WaterLookDev/Ocean/OceanShoreFoam_MultiRampMask.png";
        public const string DefaultRampPath = "Packages/com.vivid.render-pipelines/Samples/WaterLookDev/Ocean/OceanShoreFoam_MultiRampLUT.png";

        private const int MaskSize = 512;
        private const int LutWidth = 256;
        private const int LutHeight = 8;

        [MenuItem("VividRP/Water/Generate AC3 Multi-Ramp Shore Foam Textures")]
        public static void RegenerateDefaultTexturesMenu()
        {
            EnsureDefaultTextures(forceRegenerate: true, out var maskTex, out var rampTex);
            Debug.Log($"[OceanMultiRampFoam] Generated seamless AC3 Multi-Ramp textures: mask={(maskTex != null ? maskTex.name : "null")}, ramp={(rampTex != null ? rampTex.name : "null")}");
        }

        public static void EnsureDefaultTextures(
            bool forceRegenerate,
            out Texture2D maskTex,
            out Texture2D rampTex)
        {
            EnsureFolderForAsset(DefaultMaskPath);

            bool maskExists = File.Exists(ToFullPath(DefaultMaskPath));
            bool rampExists = File.Exists(ToFullPath(DefaultRampPath));
            bool wroteAny = false;

            if (forceRegenerate || !maskExists)
            {
                WriteMultiDensityFoamMaskPng(DefaultMaskPath);
                wroteAny = true;
            }

            if (forceRegenerate || !rampExists)
            {
                WriteMultiRampLutPng(DefaultRampPath);
                wroteAny = true;
            }

            if (wroteAny)
            {
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }

            ConfigureLinearTextureImporter(DefaultMaskPath, wrapMode: TextureWrapMode.Repeat, generateMipmaps: true, anisoLevel: 4);
            ConfigureLinearTextureImporter(DefaultRampPath, wrapMode: TextureWrapMode.Clamp, generateMipmaps: false, anisoLevel: 0);

            maskTex = AssetDatabase.LoadAssetAtPath<Texture2D>(DefaultMaskPath);
            rampTex = AssetDatabase.LoadAssetAtPath<Texture2D>(DefaultRampPath);
        }

        private static void WriteMultiDensityFoamMaskPng(string assetPath)
        {
            var pixels = new Color32[MaskSize * MaskSize];
            float invSize = 1.0f / MaskSize;

            Parallel.For(0, MaskSize, y =>
            {
                float v = (y + 0.5f) * invSize;
                int rowOffset = y * MaskSize;

                for (int x = 0; x < MaskSize; x++)
                {
                    float u = (x + 0.5f) * invSize;

                    // Gentle, LOW-frequency curl warp only: cells stay organic and slightly sheared, but the warp
                    // period is several cells wide, so walls never twist into curly scribbles.
                    PeriodicCurlWarp(u, v, 2, 17u, out float cu1, out float cv1);
                    PeriodicCurlWarp(u, v, 4, 53u, out float cu2, out float cv2);
                    float wu = cu1 * 0.034f + cu2 * 0.008f;
                    float wv = cv1 * 0.034f + cv2 * 0.008f;

                    // --- Channel A: Seamless low-frequency organic shoreline breakup & height relief ---
                    // Raw fBm has std ~0.10; remap ~+/-2 sigma to [0, 1] for a high-contrast (but unclipped) breakup mask.
                    float breakupRaw = Clamp01(PeriodicFbm(u, v, 3, 4, 901u));
                    float breakupA = SmoothStep(0.22f, 0.70f, breakupRaw);

                    // --- Shared polygonal foam-cell network (R and G reuse the same primary cells, so the outer
                    //     wisps are literally fragments of the lace that fills in toward the rock) ---
                    // A tiny cell-scale wobble keeps walls from looking like straight cracked-glass Voronoi edges.
                    PeriodicCurlWarp(u, v, 12, 211u, out float cu3, out float cv3);
                    float gu = u + wu + cu3 * 0.0045f;
                    float gv = v + wv + cv3 * 0.0045f;
                    PeriodicVoronoi3(gu, gv, 9, 503u, out float gf3a, out float gf2a, out float gf1a);
                    PeriodicVoronoi(gu + 0.31f, gv + 0.13f, 19, 617u, out _, out float gf2b, out float gf1b);
                    PeriodicVoronoi(gu + 0.53f, gv + 0.71f, 40, 733u, out _, out float gf2c, out float gf1c);
                    float edgeA = gf2a - gf1a;
                    float edgeB = gf2b - gf1b;
                    float edgeC = gf2c - gf1c;
                    // Plateau-border nodes: where three cells meet (F3 ~ F1) foam walls swell into small clumps
                    float nodeA = SmoothStep(0.20f, 0.05f, gf3a - gf1a);

                    // --- Channel R: Sparse outer wisps (~10% coverage): broken fragments of the primary cell walls;
                    //     where walls erode away the swollen junction nodes survive as drifting foam flecks ---
                    float rWall = SmoothStep(0.10f, 0.012f, edgeA);
                    float rErode = SmoothStep(0.36f, 0.54f, PeriodicFbm(gu, gv, 10, 2, 409u));
                    float rNodes = nodeA * SmoothStep(0.30f, 0.50f, PeriodicFbm(gu + 0.23f, gv + 0.59f, 14, 2, 1511u)) * 0.9f;
                    float rPatch = SmoothStep(0.40f, 0.64f, PeriodicFbm(u + wu * 0.5f, v + wv * 0.5f, 3, 3, 307u));
                    float rVal = Clamp01(MathF.Max(rWall * rErode, rNodes) * rPatch);

                    // --- Channel G: Interconnected polygonal foam lace (~25% coverage) ---
                    //   * primary cell walls with noise-varied thickness and swollen junction nodes
                    //   * secondary subdivision only inside part of the cells -> mixed large/small bubbles
                    //   * fine micro-bubble lace only where breakup is dense
                    //   * occasional wall gaps so the network reads as torn lace, not a perfect grid
                    float thickN = PeriodicFbm(gu + 0.71f, gv + 0.29f, 6, 3, 811u);
                    float primaryThick = Lerp(0.10f, 0.22f, thickN) * Lerp(0.85f, 1.15f, breakupA);
                    float primaryWall = MathF.Max(SmoothStep(primaryThick, 0.014f, edgeA), nodeA);
                    float subdivMask = SmoothStep(0.40f, 0.60f, PeriodicFbm(gu, gv, 5, 2, 907u));
                    float secondaryWall = SmoothStep(0.12f, 0.012f, edgeB) * 0.85f * subdivMask;
                    float fineWall = SmoothStep(0.14f, 0.016f, edgeC) * 0.42f * subdivMask * SmoothStep(0.45f, 0.85f, breakupA);
                    float wallKeep = SmoothStep(0.32f, 0.46f, PeriodicFbm(gu + 0.17f, gv + 0.41f, 12, 2, 1009u));
                    float webVoid = SmoothStep(0.24f, 0.48f, PeriodicFbm(u + wu * 0.5f, v + wv * 0.5f, 4, 3, 821u));
                    float gRaw = MathF.Max(primaryWall * Lerp(0.55f, 1.0f, wallKeep), MathF.Max(secondaryWall, fineWall) * wallKeep);
                    float gVal = Clamp01(MathF.Max(gRaw * Lerp(0.45f, 1.0f, webVoid), rVal * 0.9f));

                    // --- Channel B: Dense boiling frothy impact foam (mottled bubbly clusters with dark micro-pores) ---
                    float bu = u + wu * 0.45f;
                    float bv = v + wv * 0.45f;
                    PeriodicVoronoi(bu, bv, 14, 941u, out _, out float bf2a, out float bf1a);
                    PeriodicVoronoi(bu + 0.27f, bv + 0.61f, 28, 1061u, out _, out float bf2b, out float bf1b);
                    PeriodicVoronoi(bu + 0.43f, bv + 0.19f, 52, 1181u, out _, out float bf2c, out float bf1c);

                    float frothBody = 0.36f + 0.48f * PeriodicFbm(bu, bv, 6, 4, 1297u);
                    float bubbleWalls = SmoothStep(0.24f, 0.03f, bf2a - bf1a) * 0.36f
                                      + SmoothStep(0.20f, 0.03f, bf2b - bf1b) * 0.26f;
                    // Micro bubble pinholes & organic cavities keep dense foam frothy instead of a flat white pancake
                    float cavityMask = SmoothStep(0.38f, 0.78f, PeriodicFbm(bu, bv, 9, 2, 1423u));
                    float microPores = SmoothStep(0.26f, 0.04f, bf1b) * 0.50f * cavityMask
                                     + SmoothStep(0.22f, 0.03f, bf1c) * 0.32f;
                    float bVal = Clamp01((frothBody + bubbleWalls - microPores) * Lerp(0.68f, 1.06f, breakupRaw));

                    pixels[rowOffset + x] = new Color32(
                        (byte)Mathf.RoundToInt(rVal * 255.0f),
                        (byte)Mathf.RoundToInt(gVal * 255.0f),
                        (byte)Mathf.RoundToInt(bVal * 255.0f),
                        (byte)Mathf.RoundToInt(breakupA * 255.0f));
                }
            });

            var tex = new Texture2D(MaskSize, MaskSize, TextureFormat.RGBA32, mipChain: false, linear: true);
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            File.WriteAllBytes(ToFullPath(assetPath), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static void WriteMultiRampLutPng(string assetPath)
        {
            var pixels = new Color32[LutWidth * LutHeight];
            float invW = 1.0f / (LutWidth - 1);

            for (int x = 0; x < LutWidth; x++)
            {
                float u = x * invW;

                // Staggered AC3 Multi-Ramp curves matching the 3 horizontal gradient bars:
                //   R (outer sparse wisps)  -> appears earliest [0.04..0.30]
                //   G (medium lacy web)     -> dominates the mid & near-shore surf apron [0.22..0.62]
                //   B (inner dense froth)   -> strictly limited to the narrow cliff impact zone [0.74..0.98]
                //   A (subsurface veil)     -> emerald aerated bubble cloud underneath surf
                float rampR = SmoothStep(0.04f, 0.30f, u);
                float rampG = SmoothStep(0.22f, 0.62f, u);
                float rampB = SmoothStep(0.74f, 0.98f, u) * 0.82f;
                float rampA = SmoothStep(0.08f, 0.68f, u) * (1.0f - 0.30f * SmoothStep(0.86f, 1.0f, u));

                var c = new Color32(
                    (byte)Mathf.RoundToInt(Clamp01(rampR) * 255.0f),
                    (byte)Mathf.RoundToInt(Clamp01(rampG) * 255.0f),
                    (byte)Mathf.RoundToInt(Clamp01(rampB) * 255.0f),
                    (byte)Mathf.RoundToInt(Clamp01(rampA) * 255.0f));

                for (int y = 0; y < LutHeight; y++)
                    pixels[y * LutWidth + x] = c;
            }

            var tex = new Texture2D(LutWidth, LutHeight, TextureFormat.RGBA32, mipChain: false, linear: true);
            tex.SetPixels32(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            File.WriteAllBytes(ToFullPath(assetPath), tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }

        private static void ConfigureLinearTextureImporter(
            string assetPath,
            TextureWrapMode wrapMode,
            bool generateMipmaps,
            int anisoLevel)
        {
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
                return;

            bool dirty = false;
            if (importer.textureType != TextureImporterType.Default) { importer.textureType = TextureImporterType.Default; dirty = true; }
            if (importer.sRGBTexture) { importer.sRGBTexture = false; dirty = true; }
            if (importer.wrapMode != wrapMode) { importer.wrapMode = wrapMode; dirty = true; }
            if (importer.mipmapEnabled != generateMipmaps) { importer.mipmapEnabled = generateMipmaps; dirty = true; }
            if (importer.filterMode != FilterMode.Trilinear && generateMipmaps) { importer.filterMode = FilterMode.Trilinear; dirty = true; }
            if (importer.filterMode != FilterMode.Bilinear && !generateMipmaps) { importer.filterMode = FilterMode.Bilinear; dirty = true; }
            if (importer.anisoLevel != anisoLevel) { importer.anisoLevel = anisoLevel; dirty = true; }
            if (importer.textureCompression != TextureImporterCompression.Uncompressed) { importer.textureCompression = TextureImporterCompression.Uncompressed; dirty = true; }
            if (importer.alphaSource != TextureImporterAlphaSource.FromInput) { importer.alphaSource = TextureImporterAlphaSource.FromInput; dirty = true; }

            if (dirty)
                importer.SaveAndReimport();
        }

        // =====================================================================
        // Exact Periodic Seamless 2D Noise, Curl Warp & Voronoi Primitives
        // =====================================================================

        private static void PeriodicVoronoi(
            float u,
            float v,
            int period,
            uint seed,
            out float cellId,
            out float f2,
            out float f1)
        {
            float px = Wrap01(u) * period;
            float py = Wrap01(v) * period;
            int ix = (int)MathF.Floor(px);
            int iy = (int)MathF.Floor(py);
            float fx = px - ix;
            float fy = py - iy;

            float best1 = 8.0f;
            float best2 = 8.0f;
            float bestId = 0.0f;

            for (int oy = -1; oy <= 1; oy++)
            {
                int cy = Mod(iy + oy, period);
                for (int ox = -1; ox <= 1; ox++)
                {
                    int cx = Mod(ix + ox, period);
                    Hash2(cx, cy, seed, out float rx, out float ry);
                    float dx = ox + (0.10f + 0.80f * rx) - fx;
                    float dy = oy + (0.10f + 0.80f * ry) - fy;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d < best1)
                    {
                        best2 = best1;
                        best1 = d;
                        bestId = rx;
                    }
                    else if (d < best2)
                    {
                        best2 = d;
                    }
                }
            }

            f1 = best1;
            f2 = best2;
            cellId = bestId;
        }

        // Periodic Voronoi returning the three nearest feature distances (F3 locates triple-cell junctions).
        private static void PeriodicVoronoi3(
            float u,
            float v,
            int period,
            uint seed,
            out float f3,
            out float f2,
            out float f1)
        {
            float px = Wrap01(u) * period;
            float py = Wrap01(v) * period;
            int ix = (int)MathF.Floor(px);
            int iy = (int)MathF.Floor(py);
            float fx = px - ix;
            float fy = py - iy;

            float best1 = 8.0f;
            float best2 = 8.0f;
            float best3 = 8.0f;

            for (int oy = -1; oy <= 1; oy++)
            {
                int cy = Mod(iy + oy, period);
                for (int ox = -1; ox <= 1; ox++)
                {
                    int cx = Mod(ix + ox, period);
                    Hash2(cx, cy, seed, out float rx, out float ry);
                    float dx = ox + (0.10f + 0.80f * rx) - fx;
                    float dy = oy + (0.10f + 0.80f * ry) - fy;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d < best1)
                    {
                        best3 = best2;
                        best2 = best1;
                        best1 = d;
                    }
                    else if (d < best2)
                    {
                        best3 = best2;
                        best2 = d;
                    }
                    else if (d < best3)
                    {
                        best3 = d;
                    }
                }
            }

            f1 = best1;
            f2 = best2;
            f3 = best3;
        }

        private static void PeriodicCurlWarp(float u, float v, int basePeriod, uint seed, out float wu, out float wv)
        {
            const float eps = 0.004f;
            float nYp = PeriodicFbm(u, v + eps, basePeriod, 3, seed);
            float nYm = PeriodicFbm(u, v - eps, basePeriod, 3, seed);
            float nXp = PeriodicFbm(u + eps, v, basePeriod, 3, seed);
            float nXm = PeriodicFbm(u - eps, v, basePeriod, 3, seed);
            float inv2Eps = 1.0f / (2.0f * eps);
            // Divergence-free curl of scalar stream function
            float dNdv = (nYp - nYm) * inv2Eps;
            float dNdu = (nXp - nXm) * inv2Eps;
            wu = Clamp(dNdv * 0.14f, -1.0f, 1.0f);
            wv = Clamp(-dNdu * 0.14f, -1.0f, 1.0f);
        }

        private static float PeriodicFbm(float u, float v, int basePeriod, int octaves, uint seed)
        {
            float sum = 0.0f;
            float amp = 0.5f;
            float norm = 0.0f;
            int period = basePeriod;

            for (int i = 0; i < octaves; i++)
            {
                sum += PeriodicValueNoise(u, v, period, seed + (uint)i * 7919u) * amp;
                norm += amp;
                amp *= 0.5f;
                period *= 2;
            }

            return norm > 1e-5f ? sum / norm : 0.0f;
        }

        private static float PeriodicValueNoise(float u, float v, int period, uint seed)
        {
            float px = Wrap01(u) * period;
            float py = Wrap01(v) * period;
            int ix = (int)MathF.Floor(px);
            int iy = (int)MathF.Floor(py);
            float fx = px - ix;
            float fy = py - iy;
            float sx = fx * fx * (3.0f - 2.0f * fx);
            float sy = fy * fy * (3.0f - 2.0f * fy);

            int x0 = Mod(ix, period);
            int x1 = Mod(ix + 1, period);
            int y0 = Mod(iy, period);
            int y1 = Mod(iy + 1, period);

            float v00 = Hash1(x0, y0, seed);
            float v10 = Hash1(x1, y0, seed);
            float v01 = Hash1(x0, y1, seed);
            float v11 = Hash1(x1, y1, seed);

            float vx0 = Lerp(v00, v10, sx);
            float vx1 = Lerp(v01, v11, sx);
            return Lerp(vx0, vx1, sy);
        }

        private static uint MixHash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }

        private static float Hash1(int x, int y, uint seed)
        {
            uint h = MixHash((uint)x * 374761393u ^ (uint)y * 668265263u ^ seed * 2246822519u);
            return (h & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }

        private static void Hash2(int x, int y, uint seed, out float r1, out float r2)
        {
            uint h1 = MixHash((uint)x * 374761393u ^ (uint)y * 668265263u ^ seed * 2246822519u);
            uint h2 = MixHash(h1 ^ 0x9E3779B9u);
            r1 = (h1 & 0x00FFFFFFu) * (1.0f / 16777216.0f);
            r2 = (h2 & 0x00FFFFFFu) * (1.0f / 16777216.0f);
        }

        private static int Mod(int a, int m)
        {
            int r = a % m;
            return r < 0 ? r + m : r;
        }

        private static float Wrap01(float v)
        {
            float r = v - MathF.Floor(v);
            return r < 0.0f ? r + 1.0f : r;
        }

        private static float SmoothStep(float e0, float e1, float x)
        {
            float t = Clamp01((x - e0) / (e1 - e0));
            return t * t * (3.0f - 2.0f * t);
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;
        private static float Clamp01(float v) => v < 0.0f ? 0.0f : (v > 1.0f ? 1.0f : v);
        private static float Clamp(float v, float lo, float hi) => v < lo ? lo : (v > hi ? hi : v);

        private static string ToFullPath(string assetPath)
        {
            // Resolve Packages/com.vivid.render-pipelines/... cleanly to absolute disk path
            string full = Path.GetFullPath(assetPath);
            if (Directory.Exists(Path.GetDirectoryName(full)))
                return full;

            // Unity package path mapping: Packages/com.vivid.render-pipelines -> Packages/VividRP
            const string pkgPrefix = "Packages/com.vivid.render-pipelines/";
            if (assetPath.StartsWith(pkgPrefix, StringComparison.Ordinal))
            {
                string rel = assetPath.Substring(pkgPrefix.Length);
                string candidate = Path.GetFullPath(Path.Combine("Packages/VividRP", rel));
                return candidate;
            }
            return full;
        }

        private static void EnsureFolderForAsset(string assetPath)
        {
            string dir = Path.GetDirectoryName(ToFullPath(assetPath));
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
        }
    }
}
