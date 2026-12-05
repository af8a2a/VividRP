using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor
{
    /// <summary>
    /// Seamless periodic Normal-to-Height baker using 2D Radix-2 FFT Frankot-Chellappa
    /// Poisson integration. Produces tileable linear grayscale height maps directly from
    /// BC5 / DXT5nm / RGB tangent-space normal maps without external DCC tools.
    /// </summary>
    public static class NormalToHeightBaker
    {
        private const string BakeMenuPath = "Assets/VividRP/Bake Seamless Height Map From Normal";

        public readonly struct BakeSettings
        {
            public readonly int resolution;
            public readonly float lowFrequencyCutoff;
            public readonly float baseColorCreviceWeight;
            public readonly bool flipGreen;
            public readonly float lowerPercentile;
            public readonly float upperPercentile;
            public readonly float smoothingSigma;

            public BakeSettings(
                int resolution = 1024,
                float lowFrequencyCutoff = 0.006f,
                float baseColorCreviceWeight = 0.20f,
                bool flipGreen = true,
                float lowerPercentile = 0.01f,
                float upperPercentile = 0.99f,
                float smoothingSigma = 0.9f)
            {
                this.resolution = resolution;
                this.lowFrequencyCutoff = lowFrequencyCutoff;
                this.baseColorCreviceWeight = baseColorCreviceWeight;
                this.flipGreen = flipGreen;
                this.lowerPercentile = lowerPercentile;
                this.upperPercentile = upperPercentile;
                this.smoothingSigma = smoothingSigma;
            }

            public static readonly BakeSettings CobblestoneDefault = new(
                resolution: 1024,
                lowFrequencyCutoff: 0.006f,
                baseColorCreviceWeight: 0.16f,
                flipGreen: true,
                lowerPercentile: 0.01f,
                upperPercentile: 0.99f,
                smoothingSigma: 1.0f);
        }

        [MenuItem(BakeMenuPath, true)]
        private static bool ValidateBakeSelectedNormals()
        {
            UnityEngine.Object[] selection = Selection.objects;
            for (int i = 0; i < selection.Length; i++)
            {
                if (selection[i] is Texture2D)
                {
                    return true;
                }
            }

            return false;
        }

        [MenuItem(BakeMenuPath, false, 200)]
        private static void BakeSelectedNormals()
        {
            UnityEngine.Object[] selection = Selection.objects;
            int baked = 0;
            for (int i = 0; i < selection.Length; i++)
            {
                if (selection[i] is not Texture2D normalTex)
                {
                    continue;
                }

                string normalPath = AssetDatabase.GetAssetPath(normalTex);
                if (string.IsNullOrEmpty(normalPath))
                {
                    continue;
                }

                Texture2D companionBase = TryFindCompanionBaseColor(normalPath);
                string outputPath = ResolveDefaultHeightAssetPath(normalPath);
                if (BakeToAsset(normalTex, companionBase, outputPath, BakeSettings.CobblestoneDefault) != null)
                {
                    baked++;
                }
            }

            if (baked > 0)
            {
                AssetDatabase.SaveAssets();
                Debug.Log($"[VividRP] Baked {baked} seamless height map(s) from selected normal map(s).");
            }
        }

        public static string ResolveDefaultHeightAssetPath(string normalAssetPath)
        {
            string dir = Path.GetDirectoryName(normalAssetPath)?.Replace('\\', '/') ?? "Assets";
            string stem = Path.GetFileNameWithoutExtension(normalAssetPath);
            if (stem.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase))
            {
                stem = stem.Substring(0, stem.Length - "_Normal".Length);
            }
            else if (stem.EndsWith("_N", StringComparison.OrdinalIgnoreCase))
            {
                stem = stem.Substring(0, stem.Length - "_N".Length);
            }

            return $"{dir}/{stem}_Height.png";
        }

        public static Texture2D BakeToAsset(
            Texture2D normalMap,
            Texture2D optionalBaseColorMap,
            string outputAssetPath,
            BakeSettings settings)
        {
            if (normalMap == null || string.IsNullOrEmpty(outputAssetPath))
            {
                return null;
            }

            int size = NextLowerOrEqualPowerOfTwo(Mathf.Clamp(settings.resolution, 64, 2048));
            Color[] normalPixels = ReadTextureLinear(normalMap, size);
            Color[] basePixels = optionalBaseColorMap != null && settings.baseColorCreviceWeight > 0.001f
                ? ReadTextureLinear(optionalBaseColorMap, size)
                : null;

            float[] heightField = IntegrateSeamlessHeight(normalPixels, basePixels, size, settings);

            var outTex = new Texture2D(size, size, TextureFormat.RGB24, false, linear: true);
            try
            {
                var outPixels = new Color32[size * size];
                for (int i = 0; i < outPixels.Length; i++)
                {
                    byte v = (byte)Mathf.Clamp(Mathf.RoundToInt(heightField[i] * 255f), 0, 255);
                    outPixels[i] = new Color32(v, v, v, 255);
                }

                outTex.SetPixels32(outPixels);
                outTex.Apply(false, false);

                string fullPath = Path.GetFullPath(outputAssetPath);
                string parentDir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                File.WriteAllBytes(fullPath, outTex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(outTex);
            }

            AssetDatabase.ImportAsset(outputAssetPath, ImportAssetOptions.ForceSynchronousImport);
            if (AssetImporter.GetAtPath(outputAssetPath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.None;
                importer.mipmapEnabled = true;
                importer.wrapMode = TextureWrapMode.Repeat;
                importer.filterMode = FilterMode.Trilinear;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.maxTextureSize = size;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(outputAssetPath);
        }

        public static float[] IntegrateSeamlessHeight(
            Color[] normalPixels,
            Color[] optionalBasePixels,
            int size,
            BakeSettings settings)
        {
            int count = size * size;
            bool isDxt5Nm = DetectDxt5NmEncoding(normalPixels);

            double[] pRe = new double[count];
            double[] pIm = new double[count];
            double[] qRe = new double[count];
            double[] qIm = new double[count];

            float greenSign = settings.flipGreen ? -1f : 1f;
            for (int i = 0; i < count; i++)
            {
                Color c = normalPixels[i];
                float nx = (isDxt5Nm ? c.a : c.r) * 2f - 1f;
                float ny = (c.g * 2f - 1f) * greenSign;
                float nzSq = Mathf.Max(0f, 1f - nx * nx - ny * ny);
                float nz = Mathf.Max(0.20f, Mathf.Sqrt(nzSq));

                // Slope dz/dx = -nx/nz, dz/dy = -ny/nz (right-handed UV tangent space)
                pRe[i] = -nx / nz;
                qRe[i] = -ny / nz;
            }

            FFT2D(pRe, pIm, size, inverse: false);
            FFT2D(qRe, qIm, size, inverse: false);

            double[] hRe = new double[count];
            double[] hIm = new double[count];
            double twoPiOverN = (2.0 * Math.PI) / size;
            double hp = Math.Max(0.0, settings.lowFrequencyCutoff);
            double sigma = Math.Max(0.0, settings.smoothingSigma);
            double halfSigmaSq = 0.5 * sigma * sigma;

            for (int y = 0; y < size; y++)
            {
                int ky = y <= size / 2 ? y : y - size;
                double wy = ky * twoPiOverN;
                int row = y * size;
                for (int x = 0; x < size; x++)
                {
                    int kx = x <= size / 2 ? x : x - size;
                    double wx = kx * twoPiOverN;
                    double denom = wx * wx + wy * wy;
                    if (denom < 1e-12)
                    {
                        hRe[row + x] = 0.0;
                        hIm[row + x] = 0.0;
                        continue;
                    }

                    // Frankot-Chellappa with smooth high-pass denominator to remove global bowing/tilt
                    // and optional periodic Gaussian low-pass (sigma) to suppress 1-2px crevice grit spikes:
                    // H = exp(-0.5 * |w|^2 * sigma^2) * (-i * wx * P - i * wy * Q) / (wx^2 + wy^2 + hp)
                    int idx = row + x;
                    double numRe = wx * pIm[idx] + wy * qIm[idx];
                    double numIm = -(wx * pRe[idx] + wy * qRe[idx]);
                    double lp = halfSigmaSq > 1e-8 ? Math.Exp(-denom * halfSigmaSq) : 1.0;
                    double invDenom = lp / (denom + hp);
                    hRe[idx] = numRe * invDenom;
                    hIm[idx] = numIm * invDenom;
                }
            }

            FFT2D(hRe, hIm, size, inverse: true);

            float[] height = new float[count];
            for (int i = 0; i < count; i++)
            {
                height[i] = (float)hRe[i];
            }

            NormalizeByPercentiles(height, settings.lowerPercentile, settings.upperPercentile);

            // Optional high-passed BaseColor luminance crevice reinforcement (sharpens dark mortar joints)
            if (optionalBasePixels != null && optionalBasePixels.Length == count && settings.baseColorCreviceWeight > 0.001f)
            {
                double[] lumRe = new double[count];
                double[] lumIm = new double[count];
                for (int i = 0; i < count; i++)
                {
                    Color bc = optionalBasePixels[i];
                    lumRe[i] = 0.2126 * bc.r + 0.7152 * bc.g + 0.0722 * bc.b;
                }

                // High-pass filter luminance so macro color changes do not tilt the floor
                FFT2D(lumRe, lumIm, size, inverse: false);
                double lumHp = Math.Max(0.002, hp * 2.5);
                for (int y = 0; y < size; y++)
                {
                    int ky = y <= size / 2 ? y : y - size;
                    double wy = ky * twoPiOverN;
                    int row = y * size;
                    for (int x = 0; x < size; x++)
                    {
                        int kx = x <= size / 2 ? x : x - size;
                        double wx = kx * twoPiOverN;
                        double w2 = wx * wx + wy * wy;
                        double lp = halfSigmaSq > 1e-8 ? Math.Exp(-w2 * halfSigmaSq) : 1.0;
                        double gain = lp * w2 / (w2 + lumHp);
                        lumRe[row + x] *= gain;
                        lumIm[row + x] *= gain;
                    }
                }

                FFT2D(lumRe, lumIm, size, inverse: true);
                float[] lumHpField = new float[count];
                for (int i = 0; i < count; i++)
                {
                    lumHpField[i] = (float)lumRe[i];
                }

                NormalizeByPercentiles(lumHpField, 0.02f, 0.98f);
                float w = Mathf.Clamp01(settings.baseColorCreviceWeight);
                for (int i = 0; i < count; i++)
                {
                    height[i] = Mathf.Clamp01(Mathf.Lerp(height[i], lumHpField[i], w));
                }

                NormalizeByPercentiles(height, settings.lowerPercentile, settings.upperPercentile);
            }

            return height;
        }

        private static bool DetectDxt5NmEncoding(Color[] pixels)
        {
            int sampleStride = Mathf.Max(1, pixels.Length / 1024);
            double sumR = 0.0;
            double sumB = 0.0;
            double varA = 0.0;
            double sumA = 0.0;
            int n = 0;

            for (int i = 0; i < pixels.Length; i += sampleStride)
            {
                Color c = pixels[i];
                sumR += c.r;
                sumB += c.b;
                sumA += c.a;
                n++;
            }

            if (n == 0)
            {
                return false;
            }

            double avgR = sumR / n;
            double avgB = sumB / n;
            double avgA = sumA / n;
            for (int i = 0; i < pixels.Length; i += sampleStride)
            {
                double d = pixels[i].a - avgA;
                varA += d * d;
            }

            varA /= n;
            return avgR > 0.96 && avgB > 0.96 && varA > 1e-4;
        }

        private static void NormalizeByPercentiles(float[] values, float lowPct, float highPct)
        {
            float[] sorted = new float[values.Length];
            Array.Copy(values, sorted, values.Length);
            Array.Sort(sorted);

            int loIdx = Mathf.Clamp((int)(sorted.Length * Mathf.Clamp01(lowPct)), 0, sorted.Length - 1);
            int hiIdx = Mathf.Clamp((int)(sorted.Length * Mathf.Clamp01(highPct)), loIdx, sorted.Length - 1);
            float lo = sorted[loIdx];
            float hi = sorted[hiIdx];
            float invRange = (hi - lo) > 1e-6f ? 1f / (hi - lo) : 1f;

            for (int i = 0; i < values.Length; i++)
            {
                values[i] = Mathf.Clamp01((values[i] - lo) * invRange);
            }
        }

        private static Color[] ReadTextureLinear(Texture2D source, int size)
        {
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                var cpu = new Texture2D(size, size, TextureFormat.RGBAFloat, false, linear: true);
                try
                {
                    cpu.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                    cpu.Apply(false, false);
                    return cpu.GetPixels();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(cpu);
                }
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        private static Texture2D TryFindCompanionBaseColor(string normalAssetPath)
        {
            string dir = Path.GetDirectoryName(normalAssetPath)?.Replace('\\', '/') ?? "Assets";
            string stem = Path.GetFileNameWithoutExtension(normalAssetPath);
            if (!stem.EndsWith("_Normal", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string prefix = stem.Substring(0, stem.Length - "_Normal".Length);
            string[] candidates =
            {
                $"{dir}/{prefix}_BaseColor.dds",
                $"{dir}/{prefix}_BaseColor.png",
                $"{dir}/{prefix}_BaseColor.tga",
                $"{dir}/{prefix}_Albedo.png",
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(candidates[i]);
                if (tex != null)
                {
                    return tex;
                }
            }

            return null;
        }

        private static int NextLowerOrEqualPowerOfTwo(int n)
        {
            int p = 1;
            while ((p << 1) <= n)
            {
                p <<= 1;
            }

            return p;
        }

        private static void FFT2D(double[] re, double[] im, int n, bool inverse)
        {
            double[] lineRe = new double[n];
            double[] lineIm = new double[n];

            // Rows
            for (int y = 0; y < n; y++)
            {
                int row = y * n;
                Array.Copy(re, row, lineRe, 0, n);
                Array.Copy(im, row, lineIm, 0, n);
                FFT1D(lineRe, lineIm, n, inverse);
                Array.Copy(lineRe, 0, re, row, n);
                Array.Copy(lineIm, 0, im, row, n);
            }

            // Columns
            for (int x = 0; x < n; x++)
            {
                for (int y = 0; y < n; y++)
                {
                    lineRe[y] = re[y * n + x];
                    lineIm[y] = im[y * n + x];
                }

                FFT1D(lineRe, lineIm, n, inverse);

                for (int y = 0; y < n; y++)
                {
                    re[y * n + x] = lineRe[y];
                    im[y * n + x] = lineIm[y];
                }
            }
        }

        private static void FFT1D(double[] re, double[] im, int n, bool inverse)
        {
            // Bit-reversal permutation
            int j = 0;
            for (int i = 1; i < n; i++)
            {
                int bit = n >> 1;
                while ((j & bit) != 0)
                {
                    j ^= bit;
                    bit >>= 1;
                }

                j ^= bit;
                if (i < j)
                {
                    (re[i], re[j]) = (re[j], re[i]);
                    (im[i], im[j]) = (im[j], im[i]);
                }
            }

            double sign = inverse ? 1.0 : -1.0;
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len >> 1;
                double ang = sign * (2.0 * Math.PI / len);
                double wLenRe = Math.Cos(ang);
                double wLenIm = Math.Sin(ang);

                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0;
                    double wIm = 0.0;
                    for (int k = 0; k < half; k++)
                    {
                        int u = i + k;
                        int v = u + half;
                        double tRe = re[v] * wRe - im[v] * wIm;
                        double tIm = re[v] * wIm + im[v] * wRe;

                        re[v] = re[u] - tRe;
                        im[v] = im[u] - tIm;
                        re[u] += tRe;
                        im[u] += tIm;

                        double nextWRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nextWRe;
                    }
                }
            }

            if (inverse)
            {
                double invN = 1.0 / n;
                for (int i = 0; i < n; i++)
                {
                    re[i] *= invN;
                    im[i] *= invN;
                }
            }
        }
    }
}
