using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using VividRP.AgenticDebugger;

internal static class Program
{
    private static int passed;

    private static int Main()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "VividRP_RenderRecorderChecks_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            TestTrajectoryMath();
            TestTrajectoryHashSensitivity();
            TestFrameReorderBuffer();
            TestTemporalAccumulator();
            TestSessionLifecycleAndBackpressure(tempRoot);
            TestSessionTimeoutAndCancel(tempRoot);
            TestManifestCompatibility();
            TestEndToEndFfmpegPipeAndCompare(tempRoot);

            Console.WriteLine($"PASS: {passed} RenderRecorderChecks assertions passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex.Message}");
            Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch { }
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        passed++;
    }

    private static void CheckNear(float actual, float expected, float tol, string message)
    {
        if (MathF.Abs(actual - expected) > tol)
            throw new InvalidOperationException($"{message}: expected {expected}, got {actual}");
        passed++;
    }

    private static RenderRecorderConfig CreateBaseConfig(string outDir, int w = 64, int h = 64, int frames = 5, int warmup = 2)
    {
        return new RenderRecorderConfig
        {
            SessionId = "test-session",
            OutputDirectory = outDir,
            CameraName = "Main Camera",
            Label = "test",
            Width = w,
            Height = h,
            Frames = frames,
            WarmupFrames = warmup,
            Fps = 24,
            ResetHistory = true,
            GeneratePreview = false,
            FlipVertical = true,
            Trajectory = RenderRecorderTrajectoryKind.Static,
            VerticalFovDegrees = 60f,
            BasePose = new RecorderPose(new RecorderVec3(1f, 2f, 3f), RecorderQuat.Identity),
            ReferenceDepth = 2f,
            SubpixelX = 1f,
            SubpixelY = 0f,
            OrbitDegrees = 90f,
            OrbitDistance = 4f,
            TimeoutSeconds = 60f,
            MaxInFlightReadbacks = 2,
            FfmpegPath = null,
            UnityVersion = "7000.0.0a22",
            GraphicsApi = "Direct3D12",
            GraphicsUvStartsAtTop = true
        };
    }

    private static void TestTrajectoryMath()
    {
        // Pan with 90-deg yaw around +Y: camera right becomes (0, 0, -1), forward becomes (1, 0, 0).
        var cfg = CreateBaseConfig("unused", 64, 64, 5, 0);
        cfg.Trajectory = RenderRecorderTrajectoryKind.Pan;
        cfg.BasePose = new RecorderPose(
            new RecorderVec3(0f, 1f, 0f),
            RecorderQuat.FromAxisAngleDegrees(new RecorderVec3(0f, 1f, 0f), 90f));
        cfg.PanX = 2f;
        cfg.PanY = 0f;
        cfg.PanZ = 0f;

        var p0 = RenderRecorderTrajectoryEvaluator.Evaluate(cfg, 0);
        var pMid = RenderRecorderTrajectoryEvaluator.Evaluate(cfg, 2);
        var pEnd = RenderRecorderTrajectoryEvaluator.Evaluate(cfg, 4);

        CheckNear(p0.Position.Z, 0f, 1e-5f, "pan frame 0 Z");
        CheckNear(pMid.Position.Z, -1f, 1e-5f, "pan mid Z");
        CheckNear(pEnd.Position.Z, -2f, 1e-5f, "pan end Z");

        // Subpixel pan exact formula: 2 * depth * tan(fov/2) / height
        cfg.Trajectory = RenderRecorderTrajectoryKind.SubpixelPan;
        cfg.BasePose = new RecorderPose(new RecorderVec3(0f, 0f, 0f), RecorderQuat.Identity);
        cfg.VerticalFovDegrees = 90f; // tan(45 deg) = 1
        cfg.Height = 100;
        cfg.ReferenceDepth = 5f;
        cfg.SubpixelX = 1f;
        cfg.SubpixelY = 2f;
        float expectedPx = 2f * 5f * 1f / 100f; // 0.1
        var spEnd = RenderRecorderTrajectoryEvaluator.Evaluate(cfg, 4);
        CheckNear(spEnd.Position.X, expectedPx, 1e-5f, "subpixel end X");
        CheckNear(spEnd.Position.Y, 2f * expectedPx, 1e-5f, "subpixel end Y");

        // Orbit around pivot at distance 4 along +Z: start (0,0,0), pivot (0,0,4), yaw +90 deg -> (-4, 0, 4)
        cfg.Trajectory = RenderRecorderTrajectoryKind.Orbit;
        cfg.OrbitDegrees = 90f;
        cfg.OrbitDistance = 4f;
        var orbEnd = RenderRecorderTrajectoryEvaluator.Evaluate(cfg, 4);
        CheckNear(orbEnd.Position.X, -4f, 1e-4f, "orbit end X");
        CheckNear(orbEnd.Position.Y, 0f, 1e-4f, "orbit end Y");
        CheckNear(orbEnd.Position.Z, 4f, 1e-4f, "orbit end Z");
        var forwardEnd = orbEnd.Rotation.Rotate(new RecorderVec3(0f, 0f, 1f));
        CheckNear(forwardEnd.X, 1f, 1e-4f, "orbit end forward points to pivot +X");
        CheckNear(forwardEnd.Z, 0f, 1e-4f, "orbit end forward Z");
    }

    private static void TestTrajectoryHashSensitivity()
    {
        var a = CreateBaseConfig("a");
        var b = CreateBaseConfig("b");
        Check(a.ComputeTrajectoryHash() == b.ComputeTrajectoryHash(), "identical trajectories must produce identical hash");

        b.BasePose = new RecorderPose(new RecorderVec3(1.001f, 2f, 3f), RecorderQuat.Identity);
        Check(a.ComputeTrajectoryHash() != b.ComputeTrajectoryHash(), "pose change must alter trajectory hash");
    }

    private static void TestFrameReorderBuffer()
    {
        var buf = new RenderRecorderFrameReorderBuffer(4);
        var order = new List<int>();
        Action<int, byte[]> sink = (idx, _) => order.Add(idx);

        Check(buf.PushAndDrain(2, new byte[] { 2 }, sink) == 0, "out-of-order frame 2 waits");
        Check(buf.PushAndDrain(0, new byte[] { 0 }, sink) == 1, "frame 0 drains immediately");
        Check(buf.PushAndDrain(3, new byte[] { 3 }, sink) == 0, "frame 3 waits for frame 1");
        Check(buf.PushAndDrain(1, new byte[] { 1 }, sink) == 3, "frame 1 drains 1,2,3 in order");
        Check(order.Count == 4 && order[0] == 0 && order[1] == 1 && order[2] == 2 && order[3] == 3,
            "reordered frames emitted in exact ascending order");

        bool threwDuplicate = false;
        try { buf.PushAndDrain(1, new byte[] { 1 }, sink); }
        catch (RenderRecorderFailure e) { threwDuplicate = e.Code == "duplicate_frame_index"; }
        Check(threwDuplicate, "duplicate frame index rejected");
    }

    private static void TestTemporalAccumulator()
    {
        var acc = new RenderRecorderTemporalAccumulator(2, 2, 3);
        byte[] f0 = MakeSolidRgba(2, 2, 100, 100, 100, 255);
        byte[] f1 = MakeSolidRgba(2, 2, 110, 110, 110, 255);
        byte[] f2 = MakeSolidRgba(2, 2, 120, 120, 120, 255);

        acc.Observe(0, f0);
        acc.Observe(1, f1);
        acc.Observe(2, f2);
        var stats = acc.Build();

        Check(stats.framesAnalyzed == 3, "3 frames analyzed");
        Check(!stats.allFramesBlack, "frames are not black");
        Check(!stats.firstLastIdentical, "changing frames have different hashes");
        Check(stats.peakPixelLumaDelta == 10, $"expected peak luma delta 10, got {stats.peakPixelLumaDelta}");
        Check(!string.IsNullOrEmpty(stats.firstFrameSha256)
            && !string.IsNullOrEmpty(stats.midFrameSha256)
            && !string.IsNullOrEmpty(stats.lastFrameSha256), "first/mid/last hashes populated");
    }

    private sealed class FakeOperations : IRenderRecorderOperations
    {
        internal readonly List<(int warmupIdx, bool reset)> Warmups = new List<(int, bool)>();
        internal readonly List<(int frameIdx, bool reset)> Submitted = new List<(int, bool)>();
        internal readonly List<int> EncodedOrder = new List<int>();
        private readonly Queue<(int frameIdx, byte[] data)> ready = new Queue<(int, byte[])>();
        private readonly List<(int frameIdx, byte[] data)> delayed = new List<(int, byte[])>();
        private readonly int width;
        private readonly int height;
        private readonly int maxInFlight;
        internal bool Aborted;
        internal bool Disposed;
        internal bool FinishCalled;
        internal bool FailOnPoll;

        internal FakeOperations(int width, int height, int maxInFlight)
        {
            this.width = width;
            this.height = height;
            this.maxInFlight = maxInFlight;
        }

        public int PendingReadbackCount => ready.Count + delayed.Count;
        public bool CanSubmitRecordFrame => PendingReadbackCount < maxInFlight;

        public void Prepare(RenderRecorderConfig config)
        {
            Directory.CreateDirectory(config.OutputDirectory);
        }

        public void RenderWarmupFrame(int warmupIndex, RecorderPose pose, bool resetHistory)
        {
            Warmups.Add((warmupIndex, resetHistory));
        }

        public void RenderAndQueueReadback(int frameIndex, RecorderPose pose, bool resetHistory)
        {
            Submitted.Add((frameIndex, resetHistory));
            byte v = (byte)(20 + frameIndex * 10);
            var bytes = MakeSolidRgba(width, height, v, v, v, 255);
            // Reverse arrival order of pairs to exercise reorder buffer.
            delayed.Add((frameIndex, bytes));
            if (delayed.Count >= 2)
            {
                ready.Enqueue(delayed[1]);
                ready.Enqueue(delayed[0]);
                delayed.Clear();
            }
        }

        public void PollCompletedReadbacks(Action<int, byte[]> onFrameReady)
        {
            if (FailOnPoll)
                throw new RenderRecorderFailure("readback_failed", "Simulated readback error.");
            while (ready.Count > 0)
            {
                var item = ready.Dequeue();
                onFrameReady(item.frameIdx, item.data);
            }
            if (delayed.Count > 0 && Submitted.Count >= 5)
            {
                foreach (var item in delayed) ready.Enqueue(item);
                delayed.Clear();
            }
        }

        public void WriteEncodedFrame(int frameIndex, byte[] rgbaBytes) => EncodedOrder.Add(frameIndex);

        public void FinishEncoding(RenderRecorderConfig config, out string losslessPath, out string previewPath)
        {
            FinishCalled = true;
            losslessPath = Path.Combine(config.OutputDirectory, "lossless.mkv");
            File.WriteAllBytes(losslessPath, new byte[] { 1, 2, 3, 4 });
            previewPath = null;
        }

        public void AbortEncoding() => Aborted = true;
        public void Dispose() => Disposed = true;
    }

    private static void TestSessionLifecycleAndBackpressure(string tempRoot)
    {
        string outDir = Path.Combine(tempRoot, "fake_run");
        var cfg = CreateBaseConfig(outDir, 64, 64, frames: 5, warmup: 2);
        var ops = new FakeOperations(64, 64, maxInFlight: 2);
        var session = new RenderRecorderSession(cfg, deadline: 100.0, ops);

        session.Start();
        Check(session.State == "warmup", "starts in warmup state");

        double t = 1.0;
        for (int i = 0; i < 40 && !session.Terminal; i++, t += 0.5)
            session.Tick(t);

        Check(session.State == "ready", $"expected ready, got {session.State}: {session.Message}");
        Check(ops.Warmups.Count == 2 && ops.Warmups[0].reset && !ops.Warmups[1].reset, "resetHistory fires only on warmup 0");
        Check(ops.Submitted.Count == 5 && !ops.Submitted[0].reset, "frame 0 does not re-reset after warmup");
        Check(ops.EncodedOrder.Count == 5, "all 5 frames encoded");
        for (int i = 0; i < 5; i++)
            Check(ops.EncodedOrder[i] == i, $"encoded order[{i}] == {i}");
        Check(ops.FinishCalled && ops.Disposed && !ops.Aborted, "clean finish and dispose");
        Check(File.Exists(Path.Combine(outDir, "manifest.json")), "manifest.json written");
    }

    private static void TestSessionTimeoutAndCancel(string tempRoot)
    {
        var cfg1 = CreateBaseConfig(Path.Combine(tempRoot, "timeout_run"), 64, 64, frames: 5, warmup: 2);
        var ops1 = new FakeOperations(64, 64, 2);
        var s1 = new RenderRecorderSession(cfg1, deadline: 5.0, ops1);
        s1.Start();
        s1.Tick(6.0);
        Check(s1.State == "failed" && s1.Code == "record_timeout" && ops1.Aborted && ops1.Disposed,
            "timeout aborts encoder and disposes resources");

        var cfg2 = CreateBaseConfig(Path.Combine(tempRoot, "cancel_run"), 64, 64, frames: 5, warmup: 2);
        var ops2 = new FakeOperations(64, 64, 2);
        var s2 = new RenderRecorderSession(cfg2, deadline: 50.0, ops2);
        s2.Start();
        s2.Cancel("User requested cancel.");
        Check(s2.State == "cancelled" && ops2.Aborted && ops2.Disposed, "cancel aborts encoder and disposes resources");

        var cfg3 = CreateBaseConfig(Path.Combine(tempRoot, "fail_run"), 64, 64, frames: 5, warmup: 0);
        var ops3 = new FakeOperations(64, 64, 2) { FailOnPoll = true };
        var s3 = new RenderRecorderSession(cfg3, deadline: 50.0, ops3);
        s3.Start();
        s3.Tick(1.0);
        Check(s3.State == "failed" && s3.Code == "readback_failed" && ops3.Aborted && ops3.Disposed,
            "readback failure transitions to failed, aborts encoder, and disposes resources");
    }

    private static void TestManifestCompatibility()
    {
        var cfgA = CreateBaseConfig("A");
        var cfgB = CreateBaseConfig("B");
        var mA = RenderRecorderManifest.Create(cfgA, "lossless.mkv", null, new RenderRecorderTemporalStats());
        var mB = RenderRecorderManifest.Create(cfgB, "lossless.mkv", null, new RenderRecorderTemporalStats());
        Check(RenderRecorderManifest.ValidateCompareCompatibility(mA, mB, strictTrajectoryHash: true).Count == 0,
            "compatible manifests pass strict check");

        mB.frames = 10;
        Check(RenderRecorderManifest.ValidateCompareCompatibility(mA, mB, strictTrajectoryHash: false).Count > 0,
            "frame count mismatch rejected");
    }

    private static void TestEndToEndFfmpegPipeAndCompare(string tempRoot)
    {
        string ffmpeg = RenderRecorderFfmpeg.ResolveExecutable(null, out string source);
        if (string.IsNullOrEmpty(ffmpeg))
        {
            Console.WriteLine("SKIP: ffmpeg not available on this machine; skipping real pipe/compare integration test.");
            return;
        }
        Console.WriteLine($"Using ffmpeg ({source}): {ffmpeg}");

        const int w = 64, h = 64, frames = 8, fps = 16;
        string runADir = Path.Combine(tempRoot, "runA");
        string runBDir = Path.Combine(tempRoot, "runB");
        Directory.CreateDirectory(runADir);
        Directory.CreateDirectory(runBDir);

        byte[][] framesA = new byte[frames][];
        byte[][] framesB = new byte[frames][];
        for (int f = 0; f < frames; f++)
        {
            framesA[f] = MakePatternRgba(w, h, f, extraDeltaOnBar: 0);
            framesB[f] = MakePatternRgba(w, h, f, extraDeltaOnBar: f == 3 ? 24 : 0);
        }

        // Stream Run A through FfmpegPipeWriter (with flipVertical = true)
        string mkvA = Path.Combine(runADir, "lossless.mkv");
        var accA = new RenderRecorderTemporalAccumulator(w, h, frames);
        using (var writer = new FfmpegPipeWriter(ffmpeg, RenderRecorderFfmpeg.BuildLosslessPipeArgs(w, h, fps, flipVertical: true, mkvA)))
        {
            for (int f = 0; f < frames; f++)
            {
                accA.Observe(f, framesA[f]);
                writer.WriteFrame(framesA[f]);
            }
            writer.Complete();
        }
        var cfgA = CreateBaseConfig(runADir, w, h, frames, warmup: 0);
        cfgA.Fps = fps;
        cfgA.Trajectory = RenderRecorderTrajectoryKind.SubpixelPan;
        File.WriteAllText(Path.Combine(runADir, "manifest.json"),
            Newtonsoft.Json.JsonConvert.SerializeObject(RenderRecorderManifest.Create(cfgA, "lossless.mkv", null, accA.Build()), Newtonsoft.Json.Formatting.Indented),
            Encoding.UTF8);

        // Decode lossless.mkv back to raw RGB24 and verify bit-exact RGB equality (accounting for vflip, even when input A=0)
        byte[] decodedA = DecodeToRawRgb24(ffmpeg, mkvA);
        int rgbFrameBytes = w * h * 3;
        Check(decodedA.Length == rgbFrameBytes * frames, $"decoded byte count mismatch: {decodedA.Length}");
        for (int f = 0; f < frames; f++)
        {
            for (int y = 0; y < h; y++)
            {
                int srcRow = (h - 1 - y) * w * 4; // vflip maps bottom row to top row
                int dstRow = f * rgbFrameBytes + y * w * 3;
                for (int x = 0; x < w; x++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        byte expected = framesA[f][srcRow + x * 4 + c];
                        byte actual = decodedA[dstRow + x * 3 + c];
                        if (expected != actual)
                            throw new InvalidOperationException($"Bit-exact lossless mismatch at frame {f}, y={y}, x={x}, c={c}: expected {expected}, got {actual}");
                    }
                }
            }
        }
        passed++; // Bit-exact lossless opaque RGB archive verified!

        // Stream Run B
        string mkvB = Path.Combine(runBDir, "lossless.mkv");
        var accB = new RenderRecorderTemporalAccumulator(w, h, frames);
        using (var writer = new FfmpegPipeWriter(ffmpeg, RenderRecorderFfmpeg.BuildLosslessPipeArgs(w, h, fps, flipVertical: true, mkvB)))
        {
            for (int f = 0; f < frames; f++)
            {
                accB.Observe(f, framesB[f]);
                writer.WriteFrame(framesB[f]);
            }
            writer.Complete();
        }
        var cfgB = CreateBaseConfig(runBDir, w, h, frames, warmup: 0);
        cfgB.Fps = fps;
        cfgB.Trajectory = RenderRecorderTrajectoryKind.SubpixelPan;
        File.WriteAllText(Path.Combine(runBDir, "manifest.json"),
            Newtonsoft.Json.JsonConvert.SerializeObject(RenderRecorderManifest.Create(cfgB, "lossless.mkv", null, accB.Build()), Newtonsoft.Json.Formatting.Indented),
            Encoding.UTF8);

        // On-demand preview MP4 from Run A
        int frameBytes = w * h * 4;
        JObject previewRes = RenderRecorderCompare.GeneratePreviewFromRun(runADir, null, ffmpeg);
        Check((bool)previewRes["success"], "preview generation succeeded");
        string previewPath = (string)previewRes["outputPath"];
        Check(File.Exists(previewPath) && new FileInfo(previewPath).Length > 0, "preview.mp4 exists and non-empty");
        byte[] decodedPreview = DecodeToRawRgba(ffmpeg, previewPath);
        Check(decodedPreview.Length == frameBytes * frames, "preview.mp4 has exact frame count");

        // Compare 3-panel [A | B | |A-B|*8]
        string cmp3Path = Path.Combine(tempRoot, "compare_3panel.mp4");
        JObject cmp3Res = RenderRecorderCompare.CompareRuns(runADir, runBDir, cmp3Path, diffGain: 8f, strictTrajectoryHash: true, explicitFfmpegPath: ffmpeg);
        Check((bool)cmp3Res["success"] && (string)cmp3Res["layout"] == "A | B | |A-B|*gain", "3-panel compare succeeded");
        byte[] decodedCmp3 = DecodeToRawRgba(ffmpeg, cmp3Path);
        Check(decodedCmp3.Length == (w * 3) * h * 4 * frames, "3-panel compare MP4 has exact 3*W x H x frames size");

        // Compare 2-panel [A | B]
        string cmp2Path = Path.Combine(tempRoot, "compare_2panel.mp4");
        JObject cmp2Res = RenderRecorderCompare.CompareRuns(runADir, runBDir, cmp2Path, diffGain: 0f, strictTrajectoryHash: true, explicitFfmpegPath: ffmpeg);
        Check((bool)cmp2Res["success"] && (string)cmp2Res["layout"] == "A | B", "2-panel compare succeeded");
        byte[] decodedCmp2 = DecodeToRawRgba(ffmpeg, cmp2Path);
        Check(decodedCmp2.Length == (w * 2) * h * 4 * frames, "2-panel compare MP4 has exact 2*W x H x frames size");

        // Verify overwrite protection
        bool threwOverwrite = false;
        try { RenderRecorderCompare.CompareRuns(runADir, runBDir, cmp2Path, 0f, true, ffmpeg); }
        catch (RenderRecorderFailure e) { threwOverwrite = e.Code == "path_exists"; }
        Check(threwOverwrite, "compare refuses to overwrite existing output file");
    }

    private static byte[] DecodeToRawRgba(string ffmpeg, string inputPath) => DecodeToRaw(ffmpeg, inputPath, "rgba");
    private static byte[] DecodeToRawRgb24(string ffmpeg, string inputPath) => DecodeToRaw(ffmpeg, inputPath, "rgb24");

    private static byte[] DecodeToRaw(string ffmpeg, string inputPath, string pixFmt)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(inputPath);
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("rawvideo");
        psi.ArgumentList.Add("-pix_fmt");
        psi.ArgumentList.Add(pixFmt);
        psi.ArgumentList.Add("pipe:1");

        using var proc = Process.Start(psi);
        using var ms = new MemoryStream();
        var stderr = new StringBuilder();
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) stderr.AppendLine(e.Data); };
        proc.BeginErrorReadLine();
        proc.StandardOutput.BaseStream.CopyTo(ms);
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg decode failed: {stderr}");
        return ms.ToArray();
    }

    private static byte[] MakeSolidRgba(int w, int h, byte r, byte g, byte b, byte a)
    {
        var bytes = new byte[w * h * 4];
        for (int i = 0; i < bytes.Length; i += 4)
        {
            bytes[i] = r;
            bytes[i + 1] = g;
            bytes[i + 2] = b;
            bytes[i + 3] = a;
        }
        return bytes;
    }

    private static byte[] MakePatternRgba(int w, int h, int frame, int extraDeltaOnBar)
    {
        var bytes = new byte[w * h * 4];
        int barX = (frame * 5) % w;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                bool inBar = Math.Abs(x - barX) <= 2;
                byte r = (byte)(inBar ? Math.Min(255, 200 + extraDeltaOnBar) : (x * 255 / w));
                byte g = (byte)(y * 255 / h); // vertical gradient verifies exact vflip orientation
                byte b = (byte)((frame * 23) & 0xFF);
                bytes[idx] = r;
                bytes[idx + 1] = g;
                bytes[idx + 2] = b;
                bytes[idx + 3] = 0; // Mirrors FinalBlitPass alpha=0 output to ensure lossless archive stays opaque RGB.
            }
        }
        return bytes;
    }
}
