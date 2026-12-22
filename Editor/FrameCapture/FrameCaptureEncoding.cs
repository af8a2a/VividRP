using System;

// Pure snapshot encoding helpers for the "vivid-frame-capture" PNG encodings. No UnityEngine
// dependency: the Unity layer converts GPU readbacks into top-down RGBA float rows and maps
// GraphicsFormat to FrameCaptureFormatTraits. See Snapshot / SnapshotEncoding in types.ts.
namespace VividRP.Editor.FrameCapture
{
    /// <summary>Source texture properties that decide how a snapshot is encoded.</summary>
    internal struct FrameCaptureFormatTraits
    {
        /// <summary>Meaningful channels in the source format (1-4).</summary>
        internal int Channels;
        internal bool IsDepth;
        internal bool IsSrgb;
        /// <summary>8 bits per channel UNorm (not sRGB, not packed).</summary>
        internal bool IsUNorm8;
        /// <summary>Float, half or packed-float color data (HDR capable).</summary>
        internal bool IsFloat;
    }

    internal struct FrameCaptureChannelStats
    {
        internal float[] Min;
        internal float[] Max;
        /// <summary>Texels with at least one NaN / Infinity channel.</summary>
        internal int NonFiniteTexels;
    }

    internal struct FrameCaptureEncodedImage
    {
        internal string Encoding;
        /// <summary>Bits per PNG sample: 8 (byte[] RGBA8) or 16 (ushort[] RGBA16).</summary>
        internal int Bits;
        internal byte[] Rgba8;
        internal ushort[] Rgba16;
        internal float[] Scale;
        internal float[] Bias;
    }

    internal static class FrameCaptureEncoding
    {
        /// <summary>
        /// Forces channels the source format does not have to the contract defaults
        /// (missing color = 0, missing alpha = 1) so stats and PNGs do not carry SRV fill values.
        /// </summary>
        internal static void ApplyMissingChannelDefaults(float[] rgba, int channels)
        {
            if (rgba == null || channels >= 4)
                return;

            var start = Math.Max(1, channels);
            for (var i = 0; i < rgba.Length; i += 4)
            {
                for (var c = start; c < 4; c++)
                    rgba[i + c] = c == 3 ? 1f : 0f;
            }
        }

        internal static FrameCaptureChannelStats ComputeStats(float[] rgba)
        {
            var min = new[] { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
            var max = new[] { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
            var nonFinite = 0;
            for (var i = 0; i < rgba.Length; i += 4)
            {
                var texelNonFinite = false;
                for (var c = 0; c < 4; c++)
                {
                    var v = rgba[i + c];
                    if (float.IsNaN(v) || float.IsInfinity(v))
                    {
                        texelNonFinite = true;
                        continue;
                    }

                    if (v < min[c]) min[c] = v;
                    if (v > max[c]) max[c] = v;
                }

                if (texelNonFinite)
                    nonFinite++;
            }

            for (var c = 0; c < 4; c++)
            {
                if (min[c] > max[c])
                {
                    // No finite sample in this channel.
                    min[c] = 0f;
                    max[c] = 0f;
                }
            }

            return new FrameCaptureChannelStats { Min = min, Max = max, NonFiniteTexels = nonFinite };
        }

        internal static string ChooseEncoding(in FrameCaptureFormatTraits traits, in FrameCaptureChannelStats stats)
        {
            if (traits.IsDepth)
                return FrameCaptureEncodingName.Linear;
            if (traits.IsSrgb)
                return FrameCaptureEncodingName.Srgb8;
            if (traits.IsUNorm8)
                return FrameCaptureEncodingName.Linear;
            if (traits.IsFloat
                && traits.Channels >= 3
                && stats.Min[0] >= 0f && stats.Min[1] >= 0f && stats.Min[2] >= 0f)
            {
                return FrameCaptureEncodingName.Rgbe;
            }

            return FrameCaptureEncodingName.Linear;
        }

        /// <summary>
        /// Encodes top-down RGBA float texels. Linear data is 8-bit with scale 1 / bias 0 for
        /// 8-bit UNorm sources and 16-bit with the measured per-channel range otherwise.
        /// </summary>
        internal static FrameCaptureEncodedImage Encode(
            float[] rgba,
            in FrameCaptureFormatTraits traits,
            in FrameCaptureChannelStats stats)
        {
            var encoding = ChooseEncoding(traits, stats);
            switch (encoding)
            {
                case FrameCaptureEncodingName.Srgb8:
                    return new FrameCaptureEncodedImage { Encoding = encoding, Bits = 8, Rgba8 = EncodeSrgb8(rgba) };
                case FrameCaptureEncodingName.Rgbe:
                    return new FrameCaptureEncodedImage { Encoding = encoding, Bits = 8, Rgba8 = EncodeRgbe(rgba) };
            }

            if (traits.IsUNorm8 && !traits.IsDepth)
            {
                var scale8 = new[] { 1f, 1f, 1f, 1f };
                var bias8 = new[] { 0f, 0f, 0f, 0f };
                return new FrameCaptureEncodedImage
                {
                    Encoding = encoding, Bits = 8, Rgba8 = EncodeLinear8(rgba, scale8, bias8), Scale = scale8, Bias = bias8
                };
            }

            var scale = new float[4];
            var bias = new float[4];
            for (var c = 0; c < 4; c++)
            {
                bias[c] = stats.Min[c];
                var range = stats.Max[c] - stats.Min[c];
                scale[c] = range > 0f && !float.IsInfinity(range) ? range : 0f;
            }

            return new FrameCaptureEncodedImage
            {
                Encoding = encoding, Bits = 16, Rgba16 = EncodeLinear16(rgba, scale, bias), Scale = scale, Bias = bias
            };
        }

        internal static float LinearToSrgb(float v)
        {
            if (!(v > 0f)) return 0f;
            if (v >= 1f) return 1f;
            return v <= 0.0031308f ? v * 12.92f : 1.055f * (float)Math.Pow(v, 1.0 / 2.4) - 0.055f;
        }

        internal static float SrgbToLinear(float n)
        {
            return n <= 0.04045f ? n / 12.92f : (float)Math.Pow((n + 0.055f) / 1.055f, 2.4);
        }

        internal static byte[] EncodeSrgb8(float[] rgba)
        {
            var bytes = new byte[rgba.Length];
            for (var i = 0; i < rgba.Length; i += 4)
            {
                bytes[i] = Quantize8(LinearToSrgb(rgba[i]));
                bytes[i + 1] = Quantize8(LinearToSrgb(rgba[i + 1]));
                bytes[i + 2] = Quantize8(LinearToSrgb(rgba[i + 2]));
                bytes[i + 3] = Quantize8(rgba[i + 3]);
            }

            return bytes;
        }

        internal static byte[] EncodeLinear8(float[] rgba, float[] scale, float[] bias)
        {
            var bytes = new byte[rgba.Length];
            for (var i = 0; i < rgba.Length; i += 4)
            {
                for (var c = 0; c < 4; c++)
                    bytes[i + c] = Quantize8(Normalize(rgba[i + c], scale[c], bias[c]));
            }

            return bytes;
        }

        internal static ushort[] EncodeLinear16(float[] rgba, float[] scale, float[] bias)
        {
            var samples = new ushort[rgba.Length];
            for (var i = 0; i < rgba.Length; i += 4)
            {
                for (var c = 0; c < 4; c++)
                    samples[i + c] = Quantize16(Normalize(rgba[i + c], scale[c], bias[c]));
            }

            return samples;
        }

        /// <summary>Radiance RGBE. Non-finite or non-positive components encode as 0.</summary>
        internal static byte[] EncodeRgbe(float[] rgba)
        {
            var bytes = new byte[rgba.Length];
            for (var i = 0; i < rgba.Length; i += 4)
                EncodeRgbeTexel(rgba[i], rgba[i + 1], rgba[i + 2], bytes, i);
            return bytes;
        }

        internal static void EncodeRgbeTexel(float r, float g, float b, byte[] output, int offset)
        {
            r = SanitizePositive(r);
            g = SanitizePositive(g);
            b = SanitizePositive(b);
            var v = Math.Max(r, Math.Max(g, b));
            if (v < 1e-32f)
            {
                output[offset] = output[offset + 1] = output[offset + 2] = output[offset + 3] = 0;
                return;
            }

            // v = m * 2^e with m in [0.5, 1).
            var e = (int)Math.Floor(Math.Log(v, 2.0)) + 1;
            var m = v / Math.Pow(2.0, e);
            if (m >= 1.0) { m *= 0.5; e++; }
            else if (m < 0.5) { m *= 2.0; e--; }

            if (e + 128 > 255)
            {
                // Beyond RGBE range: clamp to the largest representable value.
                output[offset] = output[offset + 1] = output[offset + 2] = 255;
                output[offset + 3] = 255;
                return;
            }

            if (e + 128 < 1)
            {
                output[offset] = output[offset + 1] = output[offset + 2] = output[offset + 3] = 0;
                return;
            }

            var scale = m * 256.0 / v;
            output[offset] = (byte)Math.Min(255.0, Math.Floor(r * scale));
            output[offset + 1] = (byte)Math.Min(255.0, Math.Floor(g * scale));
            output[offset + 2] = (byte)Math.Min(255.0, Math.Floor(b * scale));
            output[offset + 3] = (byte)(e + 128);
        }

        /// <summary>Contract decode: (m + 0.5) / 256 * 2^(E - 128); E == 0 means 0.</summary>
        internal static float DecodeRgbe(byte m, byte e)
        {
            if (e == 0) return 0f;
            return (float)((m + 0.5) / 256.0 * Math.Pow(2.0, e - 128));
        }

        /// <summary>Flips bottom-up rows (render-target memory order on OpenGL-style platforms) to top-down in place.</summary>
        internal static void FlipRows(float[] rgba, int width, int height)
        {
            var row = width * 4;
            var temp = new float[row];
            for (var y = 0; y < height / 2; y++)
            {
                var top = y * row;
                var bottom = (height - 1 - y) * row;
                Array.Copy(rgba, top, temp, 0, row);
                Array.Copy(rgba, bottom, rgba, top, row);
                Array.Copy(temp, 0, rgba, bottom, row);
            }
        }

        private static double Normalize(float v, float scale, float bias)
        {
            if (float.IsNaN(v)) return 0.0;
            if (float.IsPositiveInfinity(v)) return 1.0;
            if (float.IsNegativeInfinity(v)) return 0.0;
            return scale > 0f ? ((double)v - bias) / scale : 0.0;
        }

        private static float SanitizePositive(float v)
        {
            return float.IsNaN(v) || float.IsInfinity(v) || v < 0f ? 0f : v;
        }

        private static byte Quantize8(double n)
        {
            if (!(n > 0.0)) return 0;
            if (n >= 1.0) return 255;
            return (byte)Math.Round(n * 255.0, MidpointRounding.AwayFromZero);
        }

        private static ushort Quantize16(double n)
        {
            if (!(n > 0.0)) return 0;
            if (n >= 1.0) return 65535;
            return (ushort)Math.Round(n * 65535.0, MidpointRounding.AwayFromZero);
        }
    }
}
