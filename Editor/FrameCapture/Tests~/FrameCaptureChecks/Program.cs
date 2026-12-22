using System;
using System.Globalization;
using System.Text.Json;
using VividRP.Editor.FrameCapture;

static class Program
{
    static int s_Checks;

    static void Check(bool value, string message)
    {
        if (!value) throw new Exception("FAILED: " + message);
        s_Checks++;
    }

    static void Main()
    {
        // Decimal-comma culture must not leak into JSON numbers.
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Rgbe();
        Srgb8();
        Linear8();
        Linear16();
        Selection();
        StatsAndChannels();
        Rows();
        Groups();
        Json();
        Console.WriteLine($"FrameCaptureChecks: {s_Checks} checks passed.");
    }

    static void Rgbe()
    {
        var random = new Random(1234);
        var bytes = new byte[4];
        for (var i = 0; i < 20000; i++)
        {
            var exponent = random.Next(-20, 20);
            var r = (float)(random.NextDouble() * Math.Pow(2, exponent));
            var g = (float)(random.NextDouble() * Math.Pow(2, exponent));
            var b = (float)(random.NextDouble() * Math.Pow(2, exponent));
            FrameCaptureEncoding.EncodeRgbeTexel(r, g, b, bytes, 0);
            var max = Math.Max(r, Math.Max(g, b));
            if (max < 1e-30f) continue;
            // Shared exponent: absolute error is bounded by one mantissa step of the largest channel.
            var tolerance = max / 128.0;
            Check(Math.Abs(FrameCaptureEncoding.DecodeRgbe(bytes[0], bytes[3]) - r) <= tolerance, $"rgbe r {r}");
            Check(Math.Abs(FrameCaptureEncoding.DecodeRgbe(bytes[1], bytes[3]) - g) <= tolerance, $"rgbe g {g}");
            Check(Math.Abs(FrameCaptureEncoding.DecodeRgbe(bytes[2], bytes[3]) - b) <= tolerance, $"rgbe b {b}");
        }

        FrameCaptureEncoding.EncodeRgbeTexel(0f, 0f, 0f, bytes, 0);
        Check(bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0 && bytes[3] == 0, "rgbe zero");
        Check(FrameCaptureEncoding.DecodeRgbe(200, 0) == 0f, "rgbe E=0 decodes to 0");
        FrameCaptureEncoding.EncodeRgbeTexel(float.NaN, -1f, float.PositiveInfinity, bytes, 0);
        Check(bytes[3] == 0, "rgbe non-finite/negative -> 0");
        FrameCaptureEncoding.EncodeRgbeTexel(1f, 0.5f, 0.25f, bytes, 0);
        Check(bytes[3] == 129 && bytes[0] == 128 && bytes[1] == 64 && bytes[2] == 32, "rgbe reference texel (1, .5, .25)");
    }

    static void Srgb8()
    {
        var rgba = new float[256 * 4];
        for (var k = 0; k < 256; k++)
        {
            rgba[k * 4] = FrameCaptureEncoding.SrgbToLinear(k / 255f);
            rgba[k * 4 + 1] = FrameCaptureEncoding.SrgbToLinear(k / 255f);
            rgba[k * 4 + 2] = FrameCaptureEncoding.SrgbToLinear(k / 255f);
            rgba[k * 4 + 3] = k / 255f;
        }

        var bytes = FrameCaptureEncoding.EncodeSrgb8(rgba);
        for (var k = 0; k < 256; k++)
            Check(bytes[k * 4] == k && bytes[k * 4 + 2] == k && bytes[k * 4 + 3] == k, $"srgb8 round trip {k}");
    }

    static void Linear8()
    {
        var rgba = new float[256 * 4];
        for (var k = 0; k < 256; k++)
            for (var c = 0; c < 4; c++)
                rgba[k * 4 + c] = k / 255f;
        var traits = new FrameCaptureFormatTraits { Channels = 4, IsUNorm8 = true };
        var stats = FrameCaptureEncoding.ComputeStats(rgba);
        var image = FrameCaptureEncoding.Encode(rgba, traits, stats);
        Check(image.Encoding == "linear" && image.Bits == 8, "unorm8 -> linear 8-bit");
        Check(image.Scale[0] == 1f && image.Bias[0] == 0f, "unorm8 scale 1 bias 0");
        for (var k = 0; k < 256; k++)
            Check(image.Rgba8[k * 4 + 1] == k, $"unorm8 exact {k}");
    }

    static void Linear16()
    {
        var random = new Random(42);
        const int texels = 4096;
        var rgba = new float[texels * 4];
        for (var i = 0; i < texels; i++)
        {
            rgba[i * 4] = (float)(random.NextDouble() * 8 - 3);      // signed
            rgba[i * 4 + 1] = (float)(random.NextDouble() * 1e-3);  // tiny range
            rgba[i * 4 + 2] = 0.25f;                                 // constant
            rgba[i * 4 + 3] = (float)random.NextDouble();
        }

        var traits = new FrameCaptureFormatTraits { Channels = 4, IsFloat = true };
        var stats = FrameCaptureEncoding.ComputeStats(rgba);
        var image = FrameCaptureEncoding.Encode(rgba, traits, stats);
        Check(image.Encoding == "linear" && image.Bits == 16, "signed float -> linear 16-bit");
        Check(image.Scale[2] == 0f && image.Bias[2] == 0.25f, "constant channel: scale 0, bias = value");
        for (var i = 0; i < texels; i++)
        {
            for (var c = 0; c < 4; c++)
            {
                var n = image.Rgba16[i * 4 + c] / 65535.0;
                var decoded = n * image.Scale[c] + image.Bias[c];
                var tolerance = image.Scale[c] / 65535.0 * 0.5 + Math.Abs(rgba[i * 4 + c]) * 1e-6 + 1e-7;
                Check(Math.Abs(decoded - rgba[i * 4 + c]) <= tolerance, $"linear16 decode texel {i} c{c}: v={rgba[i * 4 + c]} decoded={decoded} n={image.Rgba16[i * 4 + c]} scale={image.Scale[c]} bias={image.Bias[c]} tol={tolerance}");
            }
        }

        // Depth: always linear 16-bit with measured range, 1 channel.
        var depth = new float[] { 0.1f, 0, 0, 1, 0.9f, 0, 0, 1 };
        var depthTraits = new FrameCaptureFormatTraits { Channels = 1, IsDepth = true };
        var depthStats = FrameCaptureEncoding.ComputeStats(depth);
        var depthImage = FrameCaptureEncoding.Encode(depth, depthTraits, depthStats);
        Check(depthImage.Encoding == "linear" && depthImage.Bits == 16, "depth -> linear16");
        Check(depthImage.Rgba16[0] == 0 && depthImage.Rgba16[4] == 65535, "depth min/max map to 0/65535");
        Check(Math.Abs(depthImage.Bias[0] - 0.1f) < 1e-7 && Math.Abs(depthImage.Scale[0] - 0.8f) < 1e-6, "depth scale/bias");
    }

    static void Selection()
    {
        var positive = new FrameCaptureChannelStats { Min = new float[] { 0, 0, 0, 1 }, Max = new float[] { 9, 9, 9, 1 } };
        var negative = new FrameCaptureChannelStats { Min = new float[] { -1, 0, 0, 1 }, Max = new float[] { 9, 9, 9, 1 } };
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 4, IsSrgb = true }, positive) == "srgb8", "sRGB -> srgb8");
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 4, IsUNorm8 = true }, positive) == "linear", "UNorm8 -> linear");
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 3, IsFloat = true }, positive) == "rgbe", "positive HDR -> rgbe");
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 4, IsFloat = true }, negative) == "linear", "signed HDR -> linear");
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 2, IsFloat = true }, positive) == "linear", "2-channel float -> linear");
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 1, IsDepth = true }, positive) == "linear", "depth -> linear");
        Check(FrameCaptureEncoding.ChooseEncoding(new FrameCaptureFormatTraits { Channels = 4 }, positive) == "linear", "other -> linear");
    }

    static void StatsAndChannels()
    {
        var rgba = new float[] { 0.5f, 7f, 7f, 0f, float.NaN, 7f, 7f, 0f, 2f, 7f, 7f, 0f };
        FrameCaptureEncoding.ApplyMissingChannelDefaults(rgba, 1);
        Check(rgba[1] == 0f && rgba[2] == 0f && rgba[3] == 1f, "missing channels -> 0, alpha 1");
        var stats = FrameCaptureEncoding.ComputeStats(rgba);
        Check(stats.NonFiniteTexels == 1, "non-finite texel counted");
        Check(stats.Min[0] == 0.5f && stats.Max[0] == 2f, "NaN excluded from min/max");
        Check(stats.Min[3] == 1f && stats.Max[3] == 1f, "alpha stats");
        var allNaN = FrameCaptureEncoding.ComputeStats(new[] { float.NaN, float.NaN, float.NaN, float.NaN });
        Check(allNaN.Min[0] == 0f && allNaN.Max[0] == 0f, "no finite samples -> 0 range");
    }

    static void Rows()
    {
        var rgba = new float[2 * 3 * 4];
        for (var y = 0; y < 3; y++)
            for (var x = 0; x < 2; x++)
                rgba[(y * 2 + x) * 4] = y;
        FrameCaptureEncoding.FlipRows(rgba, 2, 3);
        Check(rgba[0] == 2 && rgba[2 * 4] == 1 && rgba[4 * 4] == 0, "rows flipped bottom-up -> top-down");
    }

    static void Groups()
    {
        Check(FrameCaptureGroupNames.FromScriptPath("Packages/com.vivid.render-pipelines/Runtime/RenderPass/Core/Volumetric/VolumetricLightingPass.cs") == "Core/Volumetric", "group from RenderPass folder");
        Check(FrameCaptureGroupNames.FromScriptPath("Packages/com.vivid.render-pipelines/Runtime/SubSystem/GPUDriven/X.cs") == "SubSystem/GPUDriven", "group from Runtime folder");
        Check(FrameCaptureGroupNames.FromScriptPath("Packages/com.vivid.render-pipelines/Runtime/RenderPass/X.cs") == null, "top-level pass has no group");
        Check(FrameCaptureGroupNames.FromScriptPath(null) == null, "no script path");
        Check(FrameCaptureGroupNames.FromNamespace("VividRP.Runtime.RenderPass.Core.Sigma") == "RenderPass/Core/Sigma", "group from namespace");
        Check(FrameCaptureGroupNames.FromNamespace("VividRP.Runtime") == null, "root namespace has no group");
    }

    static void Json()
    {
        var document = new FrameCaptureDocument
        {
            Title = "Test \"capture\"\n",
            CapturedAt = "2026-12-22T12:00:00.000+08:00",
            Source = { Camera = "Main Camera", Width = 1920, Height = 1080, Graph = "Standard", UnityVersion = "6000.7.0b1" }
        };
        document.Resources.Add(new FrameCaptureResource { Id = "tex0", Name = "GBuffer0", Kind = "texture", Width = 1920, Height = 1080, Format = "R8G8B8A8_SRGB", Dimension = "Tex2D", Imported = false });
        document.Resources.Add(new FrameCaptureResource { Id = "buf0", Name = "Lights", Kind = "buffer", Count = 64, Stride = 16 });
        var pass = new FrameCapturePass { Index = 0, Name = "GBuffer", Type = "raster", Active = true, PassType = "GBufferPass", GpuMs = 0.125, Group = "Core" };
        pass.Reads.Add("buf0");
        pass.Writes.Add("tex0");
        pass.Snapshots.Add(new FrameCaptureSnapshot
        {
            Resource = "tex0", Image = "textures/000_GBuffer__GBuffer0.png", Width = 960, Height = 540, Encoding = "linear",
            Scale = new[] { 1.5f, 1f, 1f, 1f }, Bias = new[] { -0.25f, 0f, 0f, 0f }, Channels = 4, TopDown = true,
            Min = new[] { -0.25f, 0f, 0f, 0f }, Max = new[] { 1.25f, 1f, 1f, 1f }
        });
        pass.Snapshots.Add(new FrameCaptureSnapshot { Resource = "tex0", Width = 1, Height = 1 }); // never read back: omitted
        pass.AddNote("note one.");
        document.Passes.Add(pass);
        document.Passes.Add(new FrameCapturePass { Index = 1, Name = "Disabled", Type = "compute", Active = false });

        var json = document.ToJson();
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        Check(root.GetProperty("format").GetString() == "vivid-frame-capture", "json format");
        Check(root.GetProperty("version").GetInt32() == 1, "json version");
        Check(root.GetProperty("title").GetString() == "Test \"capture\"\n", "json string escaping");
        Check(!root.TryGetProperty("description", out _), "absent optional omitted");
        Check(!root.TryGetProperty("frameGpuMs", out _), "unmeasured frame time omitted");
        var source = root.GetProperty("source");
        Check(source.GetProperty("pipeline").GetString() == "VividRP" && source.GetProperty("width").GetInt32() == 1920, "json source");
        Check(!source.TryGetProperty("scene", out _), "absent scene omitted");
        var resources = root.GetProperty("resources");
        Check(resources.GetArrayLength() == 2, "json resources");
        Check(resources[0].GetProperty("imported").GetBoolean() == false, "explicit false kept");
        Check(!resources[1].TryGetProperty("width", out _) && resources[1].GetProperty("stride").GetInt32() == 16, "buffer fields");
        var passes = root.GetProperty("passes");
        var first = passes[0];
        Check(first.GetProperty("gpuMs").GetDouble() == 0.125, "gpuMs invariant number");
        Check(first.GetProperty("snapshots").GetArrayLength() == 1, "incomplete snapshot omitted");
        var snapshot = first.GetProperty("snapshots")[0];
        Check(snapshot.GetProperty("scale")[0].GetDouble() == 1.5 && snapshot.GetProperty("bias")[0].GetDouble() == -0.25, "scale/bias arrays");
        Check(snapshot.GetProperty("topDown").GetBoolean() && !snapshot.TryGetProperty("isDepth", out _), "snapshot flags");
        Check(first.GetProperty("notes").GetString() == "note one.", "notes");
        var second = passes[1];
        Check(second.GetProperty("active").GetBoolean() == false && second.GetProperty("snapshots").GetArrayLength() == 0, "inactive pass");
        Check(second.GetProperty("reads").GetArrayLength() == 0 && !second.TryGetProperty("gpuMs", out _), "inactive pass arrays");
        Check(!json.Contains("null"), "no null literals");
    }
}
