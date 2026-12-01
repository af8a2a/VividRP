using System;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Display limiting color space used by the ACES 2.0 Output Transform.
    /// Matches UE::Color::EColorSpace primaries for Rec.709 (sRGB), Display P3, Rec.2020, and ACEScg (AP1).
    /// </summary>
    internal enum Aces2ColorSpaceId
    {
        SRGB = 0,
        P3D65 = 1,
        Rec2020 = 2,
        AcesAp1 = 3,
        AcesAp0 = 4,
        AcesCam16 = 5,
    }

    /// <summary>
    /// Verbatim port of Unreal Engine's ACES 2.0 table generator
    /// (Engine/Source/Runtime/Renderer/Private/PostProcess/ACESUtils.cpp, adapted from OpenColorIO ACES2 v2.4.1)
    /// and UE::Color::FColorSpace primaries (Engine/Source/Runtime/Core/Private/ColorManagement/ColorSpace.cpp).
    /// </summary>
    internal sealed class Aces2TransformTables : IDisposable
    {
        internal const int TableSize = 360;
        internal const int TableAdditionalEntries = 2;
        internal const int TableTotalSize = TableSize + TableAdditionalEntries;
        internal const int GamutTableBaseIndex = 1;

        private const float ReferenceLuminance = 100f;
        private const float L_A = 100f;
        private const float Y_b = 20f;
        private const float AcResp = 1f;
        private const float Ra = 2f * AcResp;
        private const float Ba = 0.05f + (2f - Ra);
        private static readonly float3 Surround = new float3(0.9f, 0.59f, 0.9f); // Dim surround

        // Gamut compression constants (verbatim from UE ACESUtils.cpp)
        private const float SmoothCusps = 0.12f;
        private const float SmoothM = 0.27f;
        private const float CuspMidBlend = 1.3f;
        private const float FocusGainBlend = 0.3f;
        private const float FocusAdjustGain = 0.55f;
        private const float FocusDistance = 1.35f;
        private const float FocusDistanceScaling = 1.75f;
        private const float CompressionThreshold = 0.75f;

        // Table generation constants (verbatim from UE ACESUtils.cpp)
        private const float GammaMinimum = 0.0f;
        private const float GammaMaximum = 5.0f;
        private const float GammaSearchStep = 0.4f;
        private const float GammaAccuracy = 1e-5f;

        private static readonly float[] TestPositions = { 0.01f, 0.5f, 0.99f };

        internal readonly struct ColorSpaceMatrices
        {
            public readonly double3x3 RgbToXYZ;
            public readonly double3x3 XYZToRgb;

            public ColorSpaceMatrices(double2 red, double2 green, double2 blue, double2 white)
            {
                // Column-vector equivalent of UE FColorSpace::CalcRgbToXYZ() (row-vector transpose).
                var mat = new double3x3(
                    new double3(red.x, red.y, 1.0 - red.x - red.y),
                    new double3(green.x, green.y, 1.0 - green.x - green.y),
                    new double3(blue.x, blue.y, 1.0 - blue.x - blue.y));

                var inverse = math.inverse(mat);
                var whiteXYZ = new double3(white.x / white.y, 1.0, (1.0 - white.x - white.y) / white.y);
                var scale = math.mul(inverse, whiteXYZ);

                RgbToXYZ = new double3x3(
                    mat.c0 * scale.x,
                    mat.c1 * scale.y,
                    mat.c2 * scale.z);
                XYZToRgb = math.inverse(RgbToXYZ);
            }
        }

        private struct JMhParams
        {
            public float F_L;
            public float z;
            public float A_w;
            public float A_w_J;
            public float3 XYZ_w;
            public float3 D_RGB;
            public float3x3 MATRIX_RGB_to_CAM16;
            public float3x3 MATRIX_CAM16_to_RGB;
        }

        private struct ToneScaleParams
        {
            public float n;
            public float n_r;
            public float g;
            public float t_1;
            public float c_t;
            public float s_2;
            public float u_2;
            public float m_2;
        }

        private static readonly ColorSpaceMatrices ColorSpaceSRGB = new(
            new double2(0.64, 0.33),
            new double2(0.30, 0.60),
            new double2(0.15, 0.06),
            new double2(0.3127, 0.3290));

        private static readonly ColorSpaceMatrices ColorSpaceP3D65 = new(
            new double2(0.680, 0.320),
            new double2(0.265, 0.690),
            new double2(0.150, 0.060),
            new double2(0.3127, 0.3290));

        private static readonly ColorSpaceMatrices ColorSpaceRec2020 = new(
            new double2(0.708, 0.292),
            new double2(0.170, 0.797),
            new double2(0.131, 0.046),
            new double2(0.3127, 0.3290));

        private static readonly ColorSpaceMatrices ColorSpaceAP0 = new(
            new double2(0.7347, 0.2653),
            new double2(0.0000, 1.0000),
            new double2(0.0001, -0.0770),
            new double2(0.32168, 0.33767));

        private static readonly ColorSpaceMatrices ColorSpaceAP1 = new(
            new double2(0.713, 0.293),
            new double2(0.165, 0.830),
            new double2(0.128, 0.044),
            new double2(0.32168, 0.33767));

        private static readonly ColorSpaceMatrices ColorSpaceCAM16 = new(
            new double2(0.8336, 0.1735),
            new double2(2.3854, -1.4659),
            new double2(0.087, -0.125),
            new double2(0.333, 0.333));

        private readonly float[] m_ReachTableData = new float[TableSize];
        private readonly float3[] m_GamutCuspUnsorted = new float3[TableSize];
        private readonly float3[] m_GamutCuspTable = new float3[TableTotalSize];
        private readonly float[] m_GamutCuspUploadData = new float[TableTotalSize * 3];
        private readonly float[] m_GammaScratch = new float[TableSize];
        private readonly float[] m_UpperHullGammaData = new float[TableTotalSize];
        private readonly float3[] m_TestJMhScratch = new float3[3];

        private Texture2D m_ReachMTexture;
        private Texture2D m_GamutCuspTexture;
        private Texture2D m_UpperHullGammaTexture;

        private float m_CachedPeakLuminance = -1f;
        private Aces2ColorSpaceId m_CachedLimitingColorSpace = (Aces2ColorSpaceId)(-1);

        internal Texture2D ReachMTexture => m_ReachMTexture;
        internal Texture2D GamutCuspTexture => m_GamutCuspTexture;
        internal Texture2D UpperHullGammaTexture => m_UpperHullGammaTexture;

        internal static ColorSpaceMatrices GetColorSpace(Aces2ColorSpaceId colorSpace)
        {
            return colorSpace switch
            {
                Aces2ColorSpaceId.SRGB => ColorSpaceSRGB,
                Aces2ColorSpaceId.P3D65 => ColorSpaceP3D65,
                Aces2ColorSpaceId.Rec2020 => ColorSpaceRec2020,
                Aces2ColorSpaceId.AcesAp1 => ColorSpaceAP1,
                Aces2ColorSpaceId.AcesAp0 => ColorSpaceAP0,
                Aces2ColorSpaceId.AcesCam16 => ColorSpaceCAM16,
                _ => ColorSpaceSRGB,
            };
        }

        internal void EnsureResources(float peakLuminance, Aces2ColorSpaceId limitingColorSpace)
        {
            peakLuminance = math.clamp(peakLuminance, 100f, 10000f);

            bool texturesValid = m_ReachMTexture != null
                && m_GamutCuspTexture != null
                && m_UpperHullGammaTexture != null;

            if (texturesValid
                && m_CachedLimitingColorSpace == limitingColorSpace
                && math.abs(m_CachedPeakLuminance - peakLuminance) <= 1e-3f)
            {
                return;
            }

            EnsureTexturesAllocated();
            ComputeTables(peakLuminance, limitingColorSpace);
            UploadTables();

            m_CachedPeakLuminance = peakLuminance;
            m_CachedLimitingColorSpace = limitingColorSpace;
        }

        internal void ComputeTablesForTesting(
            float peakLuminance,
            Aces2ColorSpaceId limitingColorSpace,
            out float[] reachTable,
            out float3[] gamutCuspTable,
            out float[] upperHullGammaTable)
        {
            ComputeTables(peakLuminance, limitingColorSpace);
            reachTable = m_ReachTableData;
            gamutCuspTable = m_GamutCuspTable;
            upperHullGammaTable = m_UpperHullGammaData;
        }

        public void Dispose()
        {
            CoreUtils.Destroy(m_ReachMTexture);
            CoreUtils.Destroy(m_GamutCuspTexture);
            CoreUtils.Destroy(m_UpperHullGammaTexture);
            m_ReachMTexture = null;
            m_GamutCuspTexture = null;
            m_UpperHullGammaTexture = null;
            m_CachedPeakLuminance = -1f;
            m_CachedLimitingColorSpace = (Aces2ColorSpaceId)(-1);
        }

        private void EnsureTexturesAllocated()
        {
            if (m_ReachMTexture == null)
            {
                m_ReachMTexture = new Texture2D(TableSize, 1, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                {
                    name = "ACES2_ReachMTable",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
            }

            if (m_GamutCuspTexture == null)
            {
                m_GamutCuspTexture = new Texture2D(3, TableTotalSize, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                {
                    name = "ACES2_GamutCuspTable",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
            }

            if (m_UpperHullGammaTexture == null)
            {
                m_UpperHullGammaTexture = new Texture2D(TableTotalSize, 1, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                {
                    name = "ACES2_UpperHullGammaTable",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
            }
        }

        private void UploadTables()
        {
            m_ReachMTexture.SetPixelData(m_ReachTableData, 0);
            m_ReachMTexture.Apply(false, false);

            for (int y = 0; y < TableTotalSize; y++)
            {
                var entry = m_GamutCuspTable[y];
                int baseOffset = y * 3;
                m_GamutCuspUploadData[baseOffset] = entry.x;
                m_GamutCuspUploadData[baseOffset + 1] = entry.y;
                m_GamutCuspUploadData[baseOffset + 2] = entry.z;
            }

            m_GamutCuspTexture.SetPixelData(m_GamutCuspUploadData, 0);
            m_GamutCuspTexture.Apply(false, false);

            m_UpperHullGammaTexture.SetPixelData(m_UpperHullGammaData, 0);
            m_UpperHullGammaTexture.Apply(false, false);
        }

        private void ComputeTables(float peakLuminance, Aces2ColorSpaceId limitingColorSpaceId)
        {
            var limitingColorSpace = GetColorSpace(limitingColorSpaceId);

            MakeReachMTable(peakLuminance, m_ReachTableData);
            MakeGamutTable(limitingColorSpace, peakLuminance, m_GamutCuspUnsorted, m_GamutCuspTable);

            var tsParams = InitToneScaleParams(peakLuminance);
            var inputJMhParams = InitJMhParams(ColorSpaceAP0);

            float limitJMax = YToJ(peakLuminance, inputJMhParams);
            float midJ = YToJ(tsParams.c_t * 100f, inputJMhParams);

            float logPeak = math.log10(tsParams.n / tsParams.n_r);
            float focusDist = FocusDistance + FocusDistance * FocusDistanceScaling * logPeak;
            float lowerHullGamma = 1.14f + 0.07f * logPeak;

            var limitJMhParams = InitJMhParams(limitingColorSpace);

            MakeUpperHullGamma(
                m_GamutCuspTable,
                peakLuminance,
                limitJMax,
                midJ,
                focusDist,
                lowerHullGamma,
                limitJMhParams,
                m_GammaScratch,
                m_TestJMhScratch,
                m_UpperHullGammaData);
        }

        private static float CopySign(float magnitude, float signSource)
        {
            return MathF.CopySign(magnitude, signSource);
        }

        private static float PanlrcForward(float value, float fL)
        {
            float fLv = math.pow(fL * math.abs(value) / ReferenceLuminance, 0.42f);
            return (400f * CopySign(1f, value) * fLv) / (27.13f + fLv);
        }

        private static float PanlrcInverse(float value, float fL)
        {
            return CopySign(1f, value) * ReferenceLuminance / fL
                * math.pow((27.13f * math.abs(value) / (400f - math.abs(value))), 1f / 0.42f);
        }

        private static bool AnyBelowZero(float3 rgb)
        {
            return rgb.x < 0f || rgb.y < 0f || rgb.z < 0f;
        }

        private static bool OutsideHull(float3 rgb)
        {
            const float maxRgbTestVal = 1.0f;
            return rgb.x > maxRgbTestVal || rgb.y > maxRgbTestVal || rgb.z > maxRgbTestVal;
        }

        private static float YToJ(float y, in JMhParams p)
        {
            float fLy = math.pow(p.F_L * math.abs(y) / ReferenceLuminance, 0.42f);
            return CopySign(1f, y) * ReferenceLuminance
                * math.pow(((400f * fLy) / (27.13f + fLy)) / p.A_w_J, Surround.y * p.z);
        }

        private static float WrapTo360(float hue)
        {
            float y = hue % 360f;
            if (y < 0f)
                y += 360f;
            return y;
        }

        private static int HuePositionInUniformTable(float hue, int tableSize)
        {
            float wrappedHue = WrapTo360(hue);
            return (int)(wrappedHue / 360f * tableSize);
        }

        private static int ClampToTableBounds(int entry, int tableSize)
        {
            return math.min(tableSize - 1, math.max(0, entry));
        }

        private static float Smin(float a, float b, float s)
        {
            float h = math.max(s - math.abs(a - b), 0f) / s;
            return math.min(a, b) - h * h * h * s * (1f / 6f);
        }

        private static float3 JMhToRgb(float3 jmh, in JMhParams p)
        {
            float j = jmh.x;
            float m = jmh.y;
            float h = jmh.z;

            float hRad = h * math.PI / 180f;

            float scale = m / (43f * Surround.z);
            float a0 = p.A_w * math.pow(j / 100f, 1f / (Surround.y * p.z));
            float a = scale * math.cos(hRad);
            float b = scale * math.sin(hRad);

            float redA = (460f * a0 + 451f * a + 288f * b) / 1403f;
            float grnA = (460f * a0 - 891f * a - 261f * b) / 1403f;
            float bluA = (460f * a0 - 220f * a - 6300f * b) / 1403f;

            var camM = new float3(
                PanlrcInverse(redA, p.F_L) / p.D_RGB.x,
                PanlrcInverse(grnA, p.F_L) / p.D_RGB.y,
                PanlrcInverse(bluA, p.F_L) / p.D_RGB.z);

            return math.mul(p.MATRIX_CAM16_to_RGB, camM);
        }

        private static JMhParams InitJMhParams(in ColorSpaceMatrices inColorSpace)
        {
            var xyzW = math.mul(inColorSpace.RgbToXYZ, new double3(ReferenceLuminance, ReferenceLuminance, ReferenceLuminance));
            float yW = (float)xyzW.y;
            var rgbW = math.mul(ColorSpaceCAM16.XYZToRgb, xyzW);

            // Viewing condition dependent parameters
            float k = 1f / (5f * L_A + 1f);
            float k4 = math.pow(k, 4f);
            float n = Y_b / yW;
            float fL = 0.2f * k4 * (5f * L_A) + 0.1f * math.pow(1f - k4, 2f) * math.pow(5f * L_A, 1f / 3f);
            float z = 1.48f + math.sqrt(n);

            var dRgb = new float3(
                yW / (float)rgbW.x,
                yW / (float)rgbW.y,
                yW / (float)rgbW.z);

            var rgbWc = new float3(
                dRgb.x * (float)rgbW.x,
                dRgb.y * (float)rgbW.y,
                dRgb.z * (float)rgbW.z);

            var rgbAw = new float3(
                PanlrcForward(rgbWc.x, fL),
                PanlrcForward(rgbWc.y, fL),
                PanlrcForward(rgbWc.z, fL));

            float aW = Ra * rgbAw.x + rgbAw.y + Ba * rgbAw.z;
            float fLw = math.pow(fL, 0.42f);
            float aWj = (400f * fLw) / (27.13f + fLw);

            var toCam16 = math.mul(ColorSpaceCAM16.XYZToRgb, inColorSpace.RgbToXYZ) * 100.0;
            var cam16ToRgb = math.inverse(toCam16);

            return new JMhParams
            {
                XYZ_w = (float3)xyzW,
                F_L = fL,
                z = z,
                D_RGB = dRgb,
                A_w = aW,
                A_w_J = aWj,
                MATRIX_RGB_to_CAM16 = (float3x3)toCam16,
                MATRIX_CAM16_to_RGB = (float3x3)cam16ToRgb,
            };
        }

        private static ToneScaleParams InitToneScaleParams(float peakLuminance)
        {
            float n = peakLuminance;
            const float n_r = 100.0f;
            const float g = 1.15f;
            const float c = 0.18f;
            const float c_d = 10.013f;
            const float w_g = 0.14f;
            const float t_1 = 0.04f;
            const float r_hit_min = 128f;
            const float r_hit_max = 896f;

            float r_hit = r_hit_min + (r_hit_max - r_hit_min) * (math.log(n / n_r) / math.log(10000f / 100f));
            float m_0 = n / n_r;
            float m_1 = 0.5f * (m_0 + math.sqrt(m_0 * (m_0 + 4f * t_1)));
            float u = math.pow((r_hit / m_1) / ((r_hit / m_1) + 1f), g);
            float m = m_1 / u;
            float w_i = math.log(n / 100f) / math.log(2f);
            float c_t = c_d / n_r * (1f + w_i * w_g);
            float g_ip = 0.5f * (c_t + math.sqrt(c_t * (c_t + 4f * t_1)));
            float g_ipp2 = -(m_1 * math.pow(g_ip / m, 1f / g)) / (math.pow(g_ip / m, 1f / g) - 1f);
            float w_2 = c / g_ipp2;
            float s_2 = w_2 * m_1;
            float u_2 = math.pow((r_hit / m_1) / ((r_hit / m_1) + w_2), g);
            float m_2 = m_1 / u_2;

            return new ToneScaleParams
            {
                n = n,
                n_r = n_r,
                g = g,
                t_1 = t_1,
                c_t = c_t,
                s_2 = s_2,
                u_2 = u_2,
                m_2 = m_2,
            };
        }

        private static void MakeReachMTable(float peakLuminance, float[] outTable)
        {
            var p = InitJMhParams(ColorSpaceAP1);
            float limitJMax = YToJ(peakLuminance, p);

            for (int index = 0; index < TableSize; index++)
            {
                float hue = index;
                const float searchRange = 50f;

                float low = 0f;
                float high = low + searchRange;
                bool outside = false;

                while (!outside && high < 1300f)
                {
                    var searchJMh = new float3(limitJMax, high, hue);
                    var newLimitRgb = JMhToRgb(searchJMh, p);
                    outside = AnyBelowZero(newLimitRgb);

                    if (!outside)
                    {
                        low = high;
                        high += searchRange;
                    }
                }

                while (high - low > 1e-2f)
                {
                    float sampleM = (high + low) / 2f;
                    var searchJMh = new float3(limitJMax, sampleM, hue);
                    var newLimitRgb = JMhToRgb(searchJMh, p);
                    outside = AnyBelowZero(newLimitRgb);

                    if (outside)
                        high = sampleM;
                    else
                        low = sampleM;
                }

                outTable[index] = high;
            }
        }

        private static float3 HsvToRgb(float3 hsv)
        {
            float c = hsv.z * hsv.y;
            float x = c * (1f - math.abs((hsv.x * 6f) % 2f - 1f));
            float m = hsv.z - c;

            float3 rgb;
            if (hsv.x < 1f / 6f)
                rgb = new float3(c, x, 0f);
            else if (hsv.x < 2f / 6f)
                rgb = new float3(x, c, 0f);
            else if (hsv.x < 3f / 6f)
                rgb = new float3(0f, c, x);
            else if (hsv.x < 4f / 6f)
                rgb = new float3(0f, x, c);
            else if (hsv.x < 5f / 6f)
                rgb = new float3(x, 0f, c);
            else
                rgb = new float3(c, 0f, x);

            return rgb + m;
        }

        private static float3 RgbToJMh(float3 rgb, in JMhParams p)
        {
            float3 rgbM = math.mul(p.MATRIX_RGB_to_CAM16, rgb);

            float redA = PanlrcForward(rgbM.x * p.D_RGB.x, p.F_L);
            float grnA = PanlrcForward(rgbM.y * p.D_RGB.y, p.F_L);
            float bluA = PanlrcForward(rgbM.z * p.D_RGB.z, p.F_L);

            float a0 = 2f * redA + grnA + 0.05f * bluA;
            float a = redA - 12f * grnA / 11f + bluA / 11f;
            float b = (redA + grnA - 2f * bluA) / 9f;

            float j = 100f * math.pow(a0 / p.A_w, Surround.y * p.z);
            float m = j == 0f ? 0f : 43f * Surround.z * math.sqrt(a * a + b * b);

            float hRad = math.atan2(b, a);
            float h = (hRad * 180f / math.PI) % 360f;
            if (h < 0f)
                h += 360f;

            return new float3(j, m, h);
        }

        private static void MakeGamutTable(
            in ColorSpaceMatrices limitingColorSpace,
            float peakLuminance,
            float3[] unsortedScratch,
            float3[] outGamutCuspTable)
        {
            var p = InitJMhParams(limitingColorSpace);

            for (int i = 0; i < TableSize; i++)
            {
                float hNorm = (float)i / TableSize;
                var hsv = new float3(hNorm, 1f, 1f);
                var rgb = HsvToRgb(hsv);
                var scaledRgb = (peakLuminance / ReferenceLuminance) * rgb;
                unsortedScratch[i] = RgbToJMh(scaledRgb, p);
            }

            int minHIndex = 0;
            for (int i = 0; i < TableSize; i++)
            {
                if (unsortedScratch[i].z < unsortedScratch[minHIndex].z)
                    minHIndex = i;
            }

            for (int i = 0; i < TableSize; i++)
            {
                outGamutCuspTable[i + GamutTableBaseIndex] = unsortedScratch[(minHIndex + i) % TableSize];
            }

            // Copy last populated entry to first empty spot
            outGamutCuspTable[0] = outGamutCuspTable[GamutTableBaseIndex + TableSize - 1];

            // Copy first populated entry to last empty spot
            outGamutCuspTable[GamutTableBaseIndex + TableSize] = outGamutCuspTable[GamutTableBaseIndex];

            // Wrap the hues to maintain monotonicity outside [0.0, 360.0]
            var first = outGamutCuspTable[0];
            first.z -= 360f;
            outGamutCuspTable[0] = first;

            var last = outGamutCuspTable[TableSize + 1];
            last.z += 360f;
            outGamutCuspTable[TableSize + 1] = last;
        }

        private static float2 CuspToTable(float h, float3[] gt)
        {
            int idxLo = 0;
            int idxHi = GamutTableBaseIndex + TableSize;
            int idx = ClampToTableBounds(HuePositionInUniformTable(h, TableSize) + GamutTableBaseIndex, TableTotalSize);

            while (idxLo + 1 < idxHi)
            {
                if (h > gt[idx].z)
                    idxLo = idx;
                else
                    idxHi = idx;

                idx = ClampToTableBounds((idxLo + idxHi) / 2, TableTotalSize);
            }

            idxHi = math.max(1, idxHi);

            float3 lo = gt[idxHi - 1];
            float3 hi = gt[idxHi];

            float t = (h - lo.z) / (hi.z - lo.z);
            float cuspJ = math.lerp(lo.x, hi.x, t);
            float cuspM = math.lerp(lo.y, hi.y, t);

            return new float2(cuspJ, cuspM);
        }

        private static float GetFocusGain(float j, float cuspJ, float limitJMax)
        {
            float thr = math.lerp(cuspJ, limitJMax, FocusGainBlend);
            if (j > thr)
            {
                float gain = (limitJMax - thr) / math.max(0.0001f, limitJMax - math.min(limitJMax, j));
                return math.pow(math.log10(gain), 1f / FocusAdjustGain) + 1f;
            }
            return 1f;
        }

        private static float SolveJIntersect(float j, float m, float focusJ, float maxJ, float slopeGain)
        {
            float a = m / (focusJ * slopeGain);
            float b = j < focusJ
                ? 1f - m / slopeGain
                : -(1f + m / slopeGain + maxJ * m / (focusJ * slopeGain));
            float c = j < focusJ
                ? -j
                : maxJ * m / slopeGain + j;

            float root = math.sqrt(b * b - 4f * a * c);
            return j < focusJ
                ? 2f * c / (-b - root)
                : 2f * c / (-b + root);
        }

        private static float3 FindGamutBoundaryIntersection(
            float3 jmhS,
            float2 jmCuspIn,
            float jFocus,
            float jMax,
            float slopeGain,
            float gammaTop,
            float gammaBottom)
        {
            float s = math.max(0.000001f, SmoothCusps);
            var jmCusp = new float2(jmCuspIn.x, jmCuspIn.y * (1f + SmoothM * s));

            float jIntersectSource = SolveJIntersect(jmhS.x, jmhS.y, jFocus, jMax, slopeGain);
            float jIntersectCusp = SolveJIntersect(jmCusp.x, jmCusp.y, jFocus, jMax, slopeGain);

            float slope = jIntersectSource < jFocus
                ? jIntersectSource * (jIntersectSource - jFocus) / (jFocus * slopeGain)
                : (jMax - jIntersectSource) * (jIntersectSource - jFocus) / (jFocus * slopeGain);

            float mBoundaryLower = jIntersectCusp * math.pow(jIntersectSource / jIntersectCusp, 1f / gammaBottom)
                / (jmCusp.x / jmCusp.y - slope);
            float mBoundaryUpper = jmCusp.y * (jMax - jIntersectCusp)
                * math.pow((jMax - jIntersectSource) / (jMax - jIntersectCusp), 1f / gammaTop)
                / (slope * jmCusp.y + jMax - jmCusp.x);
            float mBoundary = jmCusp.y * Smin(mBoundaryLower / jmCusp.y, mBoundaryUpper / jmCusp.y, s);
            float jBoundary = jIntersectSource + slope * mBoundary;

            return new float3(jBoundary, mBoundary, jIntersectSource);
        }

        private static bool EvaluateGammaFit(
            float2 jmCusp,
            float3[] testJMh,
            float topGamma,
            float peakLuminance,
            float limitJMax,
            float midJ,
            float focusDist,
            float lowerHullGamma,
            in JMhParams limitJMhParams)
        {
            float focusJ = math.lerp(jmCusp.x, midJ, math.min(1f, CuspMidBlend - (jmCusp.x / limitJMax)));

            for (int testIndex = 0; testIndex < 3; testIndex++)
            {
                float slopeGain = limitJMax * focusDist * GetFocusGain(testJMh[testIndex].x, jmCusp.x, limitJMax);
                float3 approxLimit = FindGamutBoundaryIntersection(
                    testJMh[testIndex],
                    jmCusp,
                    focusJ,
                    limitJMax,
                    slopeGain,
                    topGamma,
                    lowerHullGamma);
                var approxJMh = new float3(approxLimit.x, approxLimit.y, testJMh[testIndex].z);
                float3 newLimitRgb = JMhToRgb(approxJMh, limitJMhParams);
                float3 newLimitRgbScaled = (ReferenceLuminance / peakLuminance) * newLimitRgb;

                if (!OutsideHull(newLimitRgbScaled))
                    return false;
            }

            return true;
        }

        private static void MakeUpperHullGamma(
            float3[] gamutCuspTable,
            float peakLuminance,
            float limitJMax,
            float midJ,
            float focusDist,
            float lowerHullGamma,
            in JMhParams limitJMhParams,
            float[] gammaScratch,
            float3[] testJMhScratch,
            float[] outGamutTopGamma)
        {
            for (int index = 0; index < TableSize; index++)
            {
                gammaScratch[index] = -1f;

                float hue = index;
                float2 jmCusp = CuspToTable(hue, gamutCuspTable);

                for (int testIndex = 0; testIndex < 3; testIndex++)
                {
                    float testJ = jmCusp.x + ((limitJMax - jmCusp.x) * TestPositions[testIndex]);
                    testJMhScratch[testIndex] = new float3(testJ, jmCusp.y, hue);
                }

                float low = GammaMinimum;
                float high = low + GammaSearchStep;
                bool outside = false;

                while (!outside && high < GammaMaximum)
                {
                    bool gammaFound = EvaluateGammaFit(
                        jmCusp,
                        testJMhScratch,
                        high,
                        peakLuminance,
                        limitJMax,
                        midJ,
                        focusDist,
                        lowerHullGamma,
                        limitJMhParams);
                    if (!gammaFound)
                    {
                        low = high;
                        high += GammaSearchStep;
                    }
                    else
                    {
                        outside = true;
                    }
                }

                while ((high - low) > GammaAccuracy)
                {
                    float testGamma = (high + low) / 2f;
                    bool gammaFound = EvaluateGammaFit(
                        jmCusp,
                        testJMhScratch,
                        testGamma,
                        peakLuminance,
                        limitJMax,
                        midJ,
                        focusDist,
                        lowerHullGamma,
                        limitJMhParams);
                    if (gammaFound)
                    {
                        high = testGamma;
                        gammaScratch[index] = high;
                    }
                    else
                    {
                        low = testGamma;
                    }
                }

                outGamutTopGamma[index + GamutTableBaseIndex] = gammaScratch[index];
            }

            // Copy last populated entry to first empty spot
            outGamutTopGamma[0] = gammaScratch[TableSize - 1];

            // Copy first populated entry to last empty spot
            outGamutTopGamma[TableTotalSize - 1] = gammaScratch[0];
        }
    }
}
