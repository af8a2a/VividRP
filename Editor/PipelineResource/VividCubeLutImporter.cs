using System;
using System.Globalization;
using System.IO;
using Unity.Mathematics;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace VividRP.Editor
{
    /// <summary>
    /// Imports standard Adobe 3D .cube LUT files (16³, 32³, or 64³) as linear RGBAHalf
    /// <see cref="Texture3D"/> assets ready for VividRP <c>TonemappingMode.External</c>.
    /// </summary>
    [ScriptedImporter(1, "cube")]
    internal sealed class VividCubeLutImporter : ScriptedImporter
    {
        private static readonly char[] TokenSeparators = { ' ', '\t' };

        public override void OnImportAsset(AssetImportContext ctx)
        {
            if (!TryParseCube3D(ctx, out int lutSize, out half4[] pixels))
                return;

            var texture = new Texture3D(
                lutSize,
                lutSize,
                lutSize,
                GraphicsFormat.R16G16B16A16_SFloat,
                TextureCreationFlags.None)
            {
                name = Path.GetFileNameWithoutExtension(ctx.assetPath),
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };

            // Adobe .cube order (R fastest, then G, then B slowest) matches Unity Texture3D linear layout (x + y*N + z*N*N).
            texture.SetPixelData(pixels, 0);
            texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);

            ctx.AddObjectToAsset("MainAsset", texture);
            ctx.SetMainObject(texture);
        }

        internal static bool IsSupportedCubeSize(int size)
        {
            return size == 16 || size == 32 || size == 64;
        }

        private static bool TryParseCube3D(AssetImportContext ctx, out int lutSize, out half4[] pixels)
        {
            lutSize = 0;
            pixels = null;

            int expectedCount = 0;
            int writeIndex = 0;
            int lineNumber = 0;
            bool warnedNonUnitDomain = false;

            using var reader = new StreamReader(ctx.assetPath);
            string rawLine;
            while ((rawLine = reader.ReadLine()) != null)
            {
                lineNumber++;

                int commentIndex = rawLine.IndexOf('#');
                string line = (commentIndex >= 0 ? rawLine.Substring(0, commentIndex) : rawLine).Trim();
                if (line.Length == 0)
                    continue;

                if (StartsWithKeyword(line, "TITLE"))
                    continue;

                if (StartsWithKeyword(line, "LUT_1D_SIZE"))
                {
                    ctx.LogImportError($"{ctx.assetPath}({lineNumber}): 1D .cube LUTs are not supported; expected LUT_3D_SIZE (16, 32, or 64).");
                    return false;
                }

                if (StartsWithKeyword(line, "LUT_3D_SIZE"))
                {
                    if (lutSize != 0)
                    {
                        ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Duplicate LUT_3D_SIZE declaration.");
                        return false;
                    }

                    string[] parts = line.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out lutSize))
                    {
                        ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Invalid LUT_3D_SIZE directive '{line}'.");
                        return false;
                    }

                    if (!IsSupportedCubeSize(lutSize))
                    {
                        ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Unsupported LUT_3D_SIZE {lutSize}. Supported cubic sizes are 16, 32, and 64.");
                        return false;
                    }

                    expectedCount = lutSize * lutSize * lutSize;
                    pixels = new half4[expectedCount];
                    continue;
                }

                if (StartsWithKeyword(line, "DOMAIN_MIN") || StartsWithKeyword(line, "DOMAIN_MAX"))
                {
                    if (!TryParseDomain(ctx, line, lineNumber, out float3 domain))
                        return false;

                    float target = StartsWithKeyword(line, "DOMAIN_MIN") ? 0f : 1f;
                    if (!warnedNonUnitDomain && (Math.Abs(domain.x - target) > 1e-4f || Math.Abs(domain.y - target) > 1e-4f || Math.Abs(domain.z - target) > 1e-4f))
                    {
                        warnedNonUnitDomain = true;
                        ctx.LogImportWarning($"{ctx.assetPath}({lineNumber}): Non-standard {line}; VividRP External LUT sampling expects [0, 1] ARRI LogC3 input domain.");
                    }
                    continue;
                }

                if (StartsWithKeyword(line, "LUT_3D_INPUT_RANGE"))
                {
                    string[] parts = line.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3
                        && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float rMin)
                        && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float rMax)
                        && !warnedNonUnitDomain
                        && (Math.Abs(rMin) > 1e-4f || Math.Abs(rMax - 1f) > 1e-4f))
                    {
                        warnedNonUnitDomain = true;
                        ctx.LogImportWarning($"{ctx.assetPath}({lineNumber}): Non-standard {line}; VividRP External LUT sampling expects [0, 1] ARRI LogC3 input range.");
                    }
                    continue;
                }

                string[] tokens = line.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length != 3
                    || !TryParseFiniteFloat(tokens[0], out float r)
                    || !TryParseFiniteFloat(tokens[1], out float g)
                    || !TryParseFiniteFloat(tokens[2], out float b))
                {
                    ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Invalid .cube entry '{line}'. Expected 3 finite RGB floats or a supported header keyword.");
                    return false;
                }

                if (pixels == null)
                {
                    ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Encountered LUT data before LUT_3D_SIZE declaration.");
                    return false;
                }

                if (writeIndex >= expectedCount)
                {
                    ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Too many LUT entries; expected {expectedCount} for LUT_3D_SIZE {lutSize}.");
                    return false;
                }

                pixels[writeIndex++] = new half4(
                    (half)Mathf.Clamp(r, -65504f, 65504f),
                    (half)Mathf.Clamp(g, -65504f, 65504f),
                    (half)Mathf.Clamp(b, -65504f, 65504f),
                    (half)1.0f);
            }

            if (lutSize == 0 || pixels == null)
            {
                ctx.LogImportError($"{ctx.assetPath}: Missing LUT_3D_SIZE declaration.");
                return false;
            }

            if (writeIndex != expectedCount)
            {
                ctx.LogImportError($"{ctx.assetPath}: Incomplete .cube LUT; expected {expectedCount} entries for LUT_3D_SIZE {lutSize}, found {writeIndex}.");
                return false;
            }

            return true;
        }

        private static bool StartsWithKeyword(string line, string keyword)
        {
            if (!line.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
                return false;

            return line.Length == keyword.Length || char.IsWhiteSpace(line[keyword.Length]);
        }

        private static bool TryParseDomain(AssetImportContext ctx, string line, int lineNumber, out float3 value)
        {
            value = default;
            string[] parts = line.Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4
                || !TryParseFiniteFloat(parts[1], out float x)
                || !TryParseFiniteFloat(parts[2], out float y)
                || !TryParseFiniteFloat(parts[3], out float z))
            {
                ctx.LogImportError($"{ctx.assetPath}({lineNumber}): Invalid domain directive '{line}'.");
                return false;
            }

            value = new float3(x, y, z);
            return true;
        }

        private static bool TryParseFiniteFloat(string token, out float value)
        {
            return float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !float.IsNaN(value)
                && !float.IsInfinity(value);
        }
    }
}
