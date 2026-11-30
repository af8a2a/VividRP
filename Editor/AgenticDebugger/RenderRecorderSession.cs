using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace VividRP.AgenticDebugger
{
    internal readonly struct RecorderVec3
    {
        internal readonly float X;
        internal readonly float Y;
        internal readonly float Z;

        internal RecorderVec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static RecorderVec3 operator +(RecorderVec3 a, RecorderVec3 b) => new RecorderVec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static RecorderVec3 operator -(RecorderVec3 a, RecorderVec3 b) => new RecorderVec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static RecorderVec3 operator *(RecorderVec3 v, float s) => new RecorderVec3(v.X * s, v.Y * s, v.Z * s);

        internal static RecorderVec3 Cross(RecorderVec3 a, RecorderVec3 b) => new RecorderVec3(
            a.Y * b.Z - a.Z * b.Y,
            a.Z * b.X - a.X * b.Z,
            a.X * b.Y - a.Y * b.X);

        internal float LengthSquared() => X * X + Y * Y + Z * Z;
    }

    internal readonly struct RecorderQuat
    {
        internal readonly float X;
        internal readonly float Y;
        internal readonly float Z;
        internal readonly float W;

        internal RecorderQuat(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        internal static RecorderQuat Identity => new RecorderQuat(0f, 0f, 0f, 1f);

        internal static RecorderQuat FromAxisAngleDegrees(RecorderVec3 axis, float degrees)
        {
            float lenSq = axis.LengthSquared();
            if (lenSq <= 1e-12f) return Identity;
            float invLen = 1f / MathF.Sqrt(lenSq);
            float halfRad = degrees * (MathF.PI / 360f);
            float s = MathF.Sin(halfRad) * invLen;
            float c = MathF.Cos(halfRad);
            return new RecorderQuat(axis.X * s, axis.Y * s, axis.Z * s, c);
        }

        internal static RecorderQuat Multiply(RecorderQuat a, RecorderQuat b) => new RecorderQuat(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

        internal RecorderVec3 Rotate(RecorderVec3 v)
        {
            var u = new RecorderVec3(X, Y, Z);
            var t = RecorderVec3.Cross(u, v) + v * W;
            return v + RecorderVec3.Cross(u, t) * 2f;
        }
    }

    internal readonly struct RecorderPose
    {
        internal readonly RecorderVec3 Position;
        internal readonly RecorderQuat Rotation;

        internal RecorderPose(RecorderVec3 position, RecorderQuat rotation)
        {
            Position = position;
            Rotation = rotation;
        }
    }

    internal enum RenderRecorderTrajectoryKind
    {
        Static,
        Pan,
        SubpixelPan,
        Orbit
    }

    internal sealed class RenderRecorderFailure : Exception
    {
        internal readonly string Code;

        internal RenderRecorderFailure(string code, string message) : base(message)
        {
            Code = code;
        }
    }

    internal sealed class RenderRecorderConfig
    {
        internal string SessionId;
        internal string OutputDirectory;
        internal string CameraName;
        internal string Label;
        internal int Width;
        internal int Height;
        internal int Frames;
        internal int WarmupFrames;
        internal int Fps;
        internal bool ResetHistory;
        internal bool GeneratePreview;
        internal bool FlipVertical;
        internal RenderRecorderTrajectoryKind Trajectory;
        internal float PanX;
        internal float PanY;
        internal float PanZ;
        internal float SubpixelX;
        internal float SubpixelY;
        internal float ReferenceDepth;
        internal float OrbitDegrees;
        internal float OrbitDistance;
        internal float VerticalFovDegrees;
        internal RecorderPose BasePose;
        internal float TimeoutSeconds;
        internal int MaxInFlightReadbacks;
        internal string FfmpegPath;
        internal string UnityVersion;
        internal string GraphicsApi;
        internal bool GraphicsUvStartsAtTop;

        internal static bool TryParseTrajectory(string value, out RenderRecorderTrajectoryKind kind)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                kind = RenderRecorderTrajectoryKind.Static;
                return true;
            }

            switch (value.Trim().ToLowerInvariant())
            {
                case "static":
                    kind = RenderRecorderTrajectoryKind.Static;
                    return true;
                case "pan":
                    kind = RenderRecorderTrajectoryKind.Pan;
                    return true;
                case "subpixel_pan":
                    kind = RenderRecorderTrajectoryKind.SubpixelPan;
                    return true;
                case "orbit":
                    kind = RenderRecorderTrajectoryKind.Orbit;
                    return true;
                default:
                    kind = RenderRecorderTrajectoryKind.Static;
                    return false;
            }
        }

        internal static string TrajectoryName(RenderRecorderTrajectoryKind kind) => kind switch
        {
            RenderRecorderTrajectoryKind.Static => "static",
            RenderRecorderTrajectoryKind.Pan => "pan",
            RenderRecorderTrajectoryKind.SubpixelPan => "subpixel_pan",
            RenderRecorderTrajectoryKind.Orbit => "orbit",
            _ => "static"
        };

        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(OutputDirectory))
                throw new RenderRecorderFailure("invalid_output", "Output directory is required.");
            if (Width < 64 || Width > 4096 || (Width & 1) != 0)
                throw new RenderRecorderFailure("invalid_resolution", "Width must be an even integer in 64..4096.");
            if (Height < 64 || Height > 4096 || (Height & 1) != 0)
                throw new RenderRecorderFailure("invalid_resolution", "Height must be an even integer in 64..4096.");
            if (Frames < 1 || Frames > 2048)
                throw new RenderRecorderFailure("invalid_frames", "frames must be between 1 and 2048.");
            if (WarmupFrames < 0 || WarmupFrames > 512)
                throw new RenderRecorderFailure("invalid_warmup", "warmup must be between 0 and 512.");
            if (Fps < 1 || Fps > 120)
                throw new RenderRecorderFailure("invalid_fps", "fps must be between 1 and 120.");
            if (float.IsNaN(TimeoutSeconds) || float.IsInfinity(TimeoutSeconds) || TimeoutSeconds < 1f || TimeoutSeconds > 600f)
                throw new RenderRecorderFailure("invalid_timeout", "timeout_seconds must be between 1 and 600.");
            if (MaxInFlightReadbacks < 1 || MaxInFlightReadbacks > 16)
                throw new RenderRecorderFailure("invalid_in_flight", "max_in_flight must be between 1 and 16.");
            if (Trajectory == RenderRecorderTrajectoryKind.SubpixelPan)
            {
                if (!float.IsFinite(ReferenceDepth) || ReferenceDepth <= 0.001f)
                    throw new RenderRecorderFailure("invalid_trajectory", "depth must be > 0.001 for subpixel_pan.");
                if (!float.IsFinite(VerticalFovDegrees) || VerticalFovDegrees <= 0.1f || VerticalFovDegrees >= 179f)
                    throw new RenderRecorderFailure("invalid_trajectory", "Camera vertical FOV must be in (0.1, 179) for subpixel_pan.");
            }
            if (Trajectory == RenderRecorderTrajectoryKind.Orbit)
            {
                if (!float.IsFinite(OrbitDistance) || OrbitDistance <= 0.001f)
                    throw new RenderRecorderFailure("invalid_trajectory", "orbit_distance must be > 0.001 for orbit.");
                if (!float.IsFinite(OrbitDegrees))
                    throw new RenderRecorderFailure("invalid_trajectory", "orbit_degrees must be finite for orbit.");
            }
            if (!float.IsFinite(PanX) || !float.IsFinite(PanY) || !float.IsFinite(PanZ)
                || !float.IsFinite(SubpixelX) || !float.IsFinite(SubpixelY))
                throw new RenderRecorderFailure("invalid_trajectory", "Trajectory offsets must be finite numbers.");
        }

        internal string ComputeTrajectoryHash()
        {
            var sb = new StringBuilder(256);
            var ic = CultureInfo.InvariantCulture;
            sb.Append("v1|")
              .Append(TrajectoryName(Trajectory)).Append('|')
              .Append(Width).Append('x').Append(Height).Append('|')
              .Append(Frames).Append('|').Append(WarmupFrames).Append('|').Append(Fps).Append('|')
              .Append(ResetHistory ? '1' : '0').Append('|')
              .Append(VerticalFovDegrees.ToString("R", ic)).Append('|')
              .Append(BasePose.Position.X.ToString("R", ic)).Append(',')
              .Append(BasePose.Position.Y.ToString("R", ic)).Append(',')
              .Append(BasePose.Position.Z.ToString("R", ic)).Append('|')
              .Append(BasePose.Rotation.X.ToString("R", ic)).Append(',')
              .Append(BasePose.Rotation.Y.ToString("R", ic)).Append(',')
              .Append(BasePose.Rotation.Z.ToString("R", ic)).Append(',')
              .Append(BasePose.Rotation.W.ToString("R", ic)).Append('|')
              .Append(PanX.ToString("R", ic)).Append(',')
              .Append(PanY.ToString("R", ic)).Append(',')
              .Append(PanZ.ToString("R", ic)).Append('|')
              .Append(SubpixelX.ToString("R", ic)).Append(',')
              .Append(SubpixelY.ToString("R", ic)).Append(',')
              .Append(ReferenceDepth.ToString("R", ic)).Append('|')
              .Append(OrbitDegrees.ToString("R", ic)).Append(',')
              .Append(OrbitDistance.ToString("R", ic));

            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            return BitConverter.ToString(hash).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    internal static class RenderRecorderTrajectoryEvaluator
    {
        internal static float ComputePixelWorldSize(float referenceDepth, float verticalFovDegrees, int height)
        {
            double halfFovRad = verticalFovDegrees * (Math.PI / 360.0);
            return (float)(2.0 * referenceDepth * Math.Tan(halfFovRad) / height);
        }

        internal static RecorderPose Evaluate(RenderRecorderConfig config, int frameIndex)
        {
            if (frameIndex <= 0 || config.Frames <= 1)
                return config.BasePose;

            int clamped = frameIndex >= config.Frames ? config.Frames - 1 : frameIndex;
            float t = (float)clamped / (config.Frames - 1);

            var basePos = config.BasePose.Position;
            var baseRot = config.BasePose.Rotation;

            switch (config.Trajectory)
            {
                case RenderRecorderTrajectoryKind.Static:
                    return config.BasePose;

                case RenderRecorderTrajectoryKind.Pan:
                {
                    var right = baseRot.Rotate(new RecorderVec3(1f, 0f, 0f));
                    var up = baseRot.Rotate(new RecorderVec3(0f, 1f, 0f));
                    var forward = baseRot.Rotate(new RecorderVec3(0f, 0f, 1f));
                    var delta = right * (config.PanX * t) + up * (config.PanY * t) + forward * (config.PanZ * t);
                    return new RecorderPose(basePos + delta, baseRot);
                }

                case RenderRecorderTrajectoryKind.SubpixelPan:
                {
                    float pixelWorldSize = ComputePixelWorldSize(config.ReferenceDepth, config.VerticalFovDegrees, config.Height);
                    var right = baseRot.Rotate(new RecorderVec3(1f, 0f, 0f));
                    var up = baseRot.Rotate(new RecorderVec3(0f, 1f, 0f));
                    var delta = right * (config.SubpixelX * pixelWorldSize * t) + up * (config.SubpixelY * pixelWorldSize * t);
                    return new RecorderPose(basePos + delta, baseRot);
                }

                case RenderRecorderTrajectoryKind.Orbit:
                {
                    var forward = baseRot.Rotate(new RecorderVec3(0f, 0f, 1f));
                    var pivot = basePos + forward * config.OrbitDistance;
                    var offset = basePos - pivot;
                    var yaw = RecorderQuat.FromAxisAngleDegrees(new RecorderVec3(0f, 1f, 0f), config.OrbitDegrees * t);
                    var pos = pivot + yaw.Rotate(offset);
                    var rot = RecorderQuat.Multiply(yaw, baseRot);
                    return new RecorderPose(pos, rot);
                }

                default:
                    return config.BasePose;
            }
        }
    }

    internal sealed class RenderRecorderFrameReorderBuffer
    {
        private readonly int expectedFrames;
        private readonly Dictionary<int, byte[]> pending = new Dictionary<int, byte[]>();
        internal int NextExpectedIndex { get; private set; }
        internal int PendingCount => pending.Count;

        internal RenderRecorderFrameReorderBuffer(int expectedFrames)
        {
            if (expectedFrames < 1) throw new ArgumentOutOfRangeException(nameof(expectedFrames));
            this.expectedFrames = expectedFrames;
        }

        internal int PushAndDrain(int frameIndex, byte[] rgbaBytes, Action<int, byte[]> onOrderedFrame)
        {
            if (frameIndex < 0 || frameIndex >= expectedFrames)
                throw new RenderRecorderFailure("frame_index_out_of_range", $"Frame index {frameIndex} is outside [0, {expectedFrames - 1}].");
            if (frameIndex < NextExpectedIndex || pending.ContainsKey(frameIndex))
                throw new RenderRecorderFailure("duplicate_frame_index", $"Frame index {frameIndex} was already received.");
            if (rgbaBytes == null)
                throw new RenderRecorderFailure("null_frame_data", $"Frame {frameIndex} buffer is null.");

            pending[frameIndex] = rgbaBytes;
            int drained = 0;
            while (pending.TryGetValue(NextExpectedIndex, out var ready))
            {
                pending.Remove(NextExpectedIndex);
                onOrderedFrame(NextExpectedIndex, ready);
                NextExpectedIndex++;
                drained++;
            }
            return drained;
        }
    }

    internal sealed class RenderRecorderTemporalStats
    {
        public int framesAnalyzed { get; set; }
        public double meanLuma { get; set; }
        public double minFrameMeanLuma { get; set; }
        public double maxFrameMeanLuma { get; set; }
        public double maxNonBlackRatio { get; set; }
        public double meanFrameAbsLumaDelta { get; set; }
        public double maxFrameMeanAbsLumaDelta { get; set; }
        public int peakPixelLumaDelta { get; set; }
        public string firstFrameSha256 { get; set; }
        public string midFrameSha256 { get; set; }
        public string lastFrameSha256 { get; set; }
        public bool firstLastIdentical { get; set; }
        public bool allFramesBlack { get; set; }
    }

    internal sealed class RenderRecorderTemporalAccumulator
    {
        private readonly int totalFrames;
        private readonly int midFrameIndex;
        private readonly int expectedBytes;
        private byte[] previousLuma;
        private double sumFrameMeanLuma;
        private double minFrameMeanLuma = double.MaxValue;
        private double maxFrameMeanLuma = double.MinValue;
        private double maxNonBlackRatio;
        private double sumInterFrameMeanAbsDelta;
        private double maxInterFrameMeanAbsDelta;
        private int peakPixelDelta;
        private int interFramePairs;
        private int count;
        private string firstHash;
        private string midHash;
        private string lastHash;

        internal RenderRecorderTemporalAccumulator(int width, int height, int totalFrames)
        {
            this.totalFrames = totalFrames;
            midFrameIndex = totalFrames / 2;
            expectedBytes = checked(width * height * 4);
            previousLuma = new byte[checked(width * height)];
        }

        internal void Observe(int frameIndex, byte[] rgbaBytes)
        {
            if (rgbaBytes == null || rgbaBytes.Length != expectedBytes)
                throw new RenderRecorderFailure("frame_size_mismatch",
                    $"Frame {frameIndex} byte length {(rgbaBytes == null ? 0 : rgbaBytes.Length)} does not match expected {expectedBytes}.");

            int pixelCount = expectedBytes >> 2;
            long lumaSum = 0;
            int nonBlack = 0;
            long absDeltaSum = 0;
            int framePeakDelta = 0;
            bool hasPrevious = count > 0;

            for (int p = 0, b = 0; p < pixelCount; p++, b += 4)
            {
                int r = rgbaBytes[b];
                int g = rgbaBytes[b + 1];
                int bl = rgbaBytes[b + 2];
                // Rec.709 integer luma approximation in [0, 255]
                byte luma = (byte)((54 * r + 183 * g + 19 * bl + 128) >> 8);
                lumaSum += luma;
                if ((r | g | bl) != 0) nonBlack++;

                if (hasPrevious)
                {
                    int delta = luma - previousLuma[p];
                    if (delta < 0) delta = -delta;
                    absDeltaSum += delta;
                    if (delta > framePeakDelta) framePeakDelta = delta;
                }

                previousLuma[p] = luma;
            }

            double frameMean = (double)lumaSum / pixelCount;
            double nonBlackRatio = (double)nonBlack / pixelCount;
            sumFrameMeanLuma += frameMean;
            if (frameMean < minFrameMeanLuma) minFrameMeanLuma = frameMean;
            if (frameMean > maxFrameMeanLuma) maxFrameMeanLuma = frameMean;
            if (nonBlackRatio > maxNonBlackRatio) maxNonBlackRatio = nonBlackRatio;

            if (hasPrevious)
            {
                double meanAbsDelta = (double)absDeltaSum / pixelCount;
                sumInterFrameMeanAbsDelta += meanAbsDelta;
                if (meanAbsDelta > maxInterFrameMeanAbsDelta) maxInterFrameMeanAbsDelta = meanAbsDelta;
                if (framePeakDelta > peakPixelDelta) peakPixelDelta = framePeakDelta;
                interFramePairs++;
            }

            if (frameIndex == 0 || frameIndex == midFrameIndex || frameIndex == totalFrames - 1)
            {
                string hash = ComputeSha256Hex(rgbaBytes);
                if (frameIndex == 0) firstHash = hash;
                if (frameIndex == midFrameIndex) midHash = hash;
                if (frameIndex == totalFrames - 1) lastHash = hash;
            }

            count++;
        }

        internal RenderRecorderTemporalStats Build() => new RenderRecorderTemporalStats
        {
            framesAnalyzed = count,
            meanLuma = count > 0 ? Math.Round(sumFrameMeanLuma / count, 4) : 0.0,
            minFrameMeanLuma = count > 0 ? Math.Round(minFrameMeanLuma, 4) : 0.0,
            maxFrameMeanLuma = count > 0 ? Math.Round(maxFrameMeanLuma, 4) : 0.0,
            maxNonBlackRatio = Math.Round(maxNonBlackRatio, 6),
            meanFrameAbsLumaDelta = interFramePairs > 0 ? Math.Round(sumInterFrameMeanAbsDelta / interFramePairs, 6) : 0.0,
            maxFrameMeanAbsLumaDelta = Math.Round(maxInterFrameMeanAbsDelta, 6),
            peakPixelLumaDelta = peakPixelDelta,
            firstFrameSha256 = firstHash,
            midFrameSha256 = midHash,
            lastFrameSha256 = lastHash,
            firstLastIdentical = !string.IsNullOrEmpty(firstHash) && firstHash == lastHash,
            allFramesBlack = count > 0 && maxNonBlackRatio <= 0.0
        };

        private static string ComputeSha256Hex(byte[] bytes)
        {
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(bytes);
            return BitConverter.ToString(digest).Replace("-", string.Empty).ToLowerInvariant();
        }
    }

    internal sealed class RenderRecorderManifest
    {
        public int schemaVersion { get; set; } = 1;
        public string sessionId { get; set; }
        public string utc { get; set; }
        public string label { get; set; }
        public string unityVersion { get; set; }
        public string graphicsApi { get; set; }
        public bool graphicsUvStartsAtTop { get; set; }
        public bool flipVertical { get; set; }
        public string cameraName { get; set; }
        public int width { get; set; }
        public int height { get; set; }
        public int frames { get; set; }
        public int warmupFrames { get; set; }
        public int fps { get; set; }
        public bool resetHistory { get; set; }
        public string trajectory { get; set; }
        public float verticalFov { get; set; }
        public float[] basePosition { get; set; }
        public float[] baseRotation { get; set; }
        public float[] pan { get; set; }
        public float[] subpixel { get; set; }
        public float referenceDepth { get; set; }
        public float orbitDegrees { get; set; }
        public float orbitDistance { get; set; }
        public string trajectoryHash { get; set; }
        public string losslessFile { get; set; }
        public string previewFile { get; set; }
        public RenderRecorderTemporalStats temporalStats { get; set; }

        internal static RenderRecorderManifest Create(RenderRecorderConfig config, string losslessFile, string previewFile, RenderRecorderTemporalStats stats)
        {
            return new RenderRecorderManifest
            {
                schemaVersion = 1,
                sessionId = config.SessionId,
                utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                label = config.Label,
                unityVersion = config.UnityVersion,
                graphicsApi = config.GraphicsApi,
                graphicsUvStartsAtTop = config.GraphicsUvStartsAtTop,
                flipVertical = config.FlipVertical,
                cameraName = config.CameraName,
                width = config.Width,
                height = config.Height,
                frames = config.Frames,
                warmupFrames = config.WarmupFrames,
                fps = config.Fps,
                resetHistory = config.ResetHistory,
                trajectory = RenderRecorderConfig.TrajectoryName(config.Trajectory),
                verticalFov = config.VerticalFovDegrees,
                basePosition = new[] { config.BasePose.Position.X, config.BasePose.Position.Y, config.BasePose.Position.Z },
                baseRotation = new[] { config.BasePose.Rotation.X, config.BasePose.Rotation.Y, config.BasePose.Rotation.Z, config.BasePose.Rotation.W },
                pan = new[] { config.PanX, config.PanY, config.PanZ },
                subpixel = new[] { config.SubpixelX, config.SubpixelY },
                referenceDepth = config.ReferenceDepth,
                orbitDegrees = config.OrbitDegrees,
                orbitDistance = config.OrbitDistance,
                trajectoryHash = config.ComputeTrajectoryHash(),
                losslessFile = losslessFile,
                previewFile = previewFile,
                temporalStats = stats
            };
        }

        internal static List<string> ValidateCompareCompatibility(RenderRecorderManifest a, RenderRecorderManifest b, bool strictTrajectoryHash)
        {
            var mismatches = new List<string>();
            if (a == null || b == null)
            {
                mismatches.Add("Missing manifest.");
                return mismatches;
            }
            if (a.width != b.width || a.height != b.height)
                mismatches.Add($"Resolution differs: A={a.width}x{a.height}, B={b.width}x{b.height}.");
            if (a.frames != b.frames)
                mismatches.Add($"Frame count differs: A={a.frames}, B={b.frames}.");
            if (a.fps != b.fps)
                mismatches.Add($"FPS differs: A={a.fps}, B={b.fps}.");
            if (!string.Equals(a.trajectory, b.trajectory, StringComparison.Ordinal))
                mismatches.Add($"Trajectory differs: A={a.trajectory}, B={b.trajectory}.");
            if (strictTrajectoryHash && !string.Equals(a.trajectoryHash, b.trajectoryHash, StringComparison.Ordinal))
                mismatches.Add($"Trajectory/pose hash differs: A={a.trajectoryHash}, B={b.trajectoryHash}.");
            return mismatches;
        }
    }

    internal static class RenderRecorderFfmpeg
    {
        private static string cachedResolvedPath;

        internal static string ResolveExecutable(string explicitPath, out string source)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                string full = Path.GetFullPath(explicitPath.Trim());
                if (File.Exists(full))
                {
                    source = "explicit";
                    return full;
                }
                throw new RenderRecorderFailure("ffmpeg_not_found", $"Explicit ffmpeg_path does not exist: {full}");
            }

            string env = Environment.GetEnvironmentVariable("VIVID_FFMPEG");
            if (!string.IsNullOrWhiteSpace(env))
            {
                string full = Path.GetFullPath(env.Trim());
                if (File.Exists(full))
                {
                    source = "env:VIVID_FFMPEG";
                    return full;
                }
            }

            if (!string.IsNullOrEmpty(cachedResolvedPath) && File.Exists(cachedResolvedPath))
            {
                source = "cached";
                return cachedResolvedPath;
            }

            string fromPath = FindOnPath(IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (!string.IsNullOrEmpty(fromPath))
            {
                cachedResolvedPath = fromPath;
                source = "PATH";
                return fromPath;
            }

            string fromImageio = TryResolveImageioFfmpeg();
            if (!string.IsNullOrEmpty(fromImageio))
            {
                cachedResolvedPath = fromImageio;
                source = "imageio_ffmpeg";
                return fromImageio;
            }

            source = "none";
            return null;
        }

        private static string FindOnPath(string fileName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathEnv)) return null;
            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string candidate = Path.Combine(dir.Trim(), fileName);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
            return null;
        }

        private static bool IsWindows() => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        private static string TryResolveImageioFfmpeg()
        {
            string[] pythonCandidates = IsWindows()
                ? new[] { "python.exe", "python3.exe", "py.exe" }
                : new[] { "python3", "python" };

            foreach (string py in pythonCandidates)
            {
                string pyPath = FindOnPath(py);
                if (string.IsNullOrEmpty(pyPath)) continue;
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = pyPath,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    psi.ArgumentList.Add("-I");
                    psi.ArgumentList.Add("-c");
                    psi.ArgumentList.Add("import imageio_ffmpeg; print(imageio_ffmpeg.get_ffmpeg_exe())");

                    using var proc = Process.Start(psi);
                    if (proc == null) continue;
                    string stdout = proc.StandardOutput.ReadToEnd().Trim();
                    if (!proc.WaitForExit(3000))
                    {
                        try { proc.Kill(); } catch { }
                        continue;
                    }
                    if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout) && File.Exists(stdout))
                        return Path.GetFullPath(stdout);
                }
                catch
                {
                    // Try next Python executable.
                }
            }

            return null;
        }

        internal static List<string> BuildLosslessPipeArgs(int width, int height, int fps, bool flipVertical, string outputMkvPath)
        {
            var args = new List<string>
            {
                "-hide_banner",
                "-loglevel", "error",
                "-f", "rawvideo",
                "-pix_fmt", "rgba",
                "-s", $"{width}x{height}",
                "-r", fps.ToString(CultureInfo.InvariantCulture),
                "-i", "pipe:0"
            };
            if (flipVertical)
            {
                args.Add("-vf");
                args.Add("vflip");
            }
            args.Add("-an");
            args.Add("-c:v");
            args.Add("ffv1");
            args.Add("-level");
            args.Add("3");
            args.Add("-g");
            args.Add("1");
            args.Add("-slices");
            args.Add("4");
            args.Add("-pix_fmt");
            args.Add("bgr0");
            args.Add(outputMkvPath);
            return args;
        }

        internal static List<string> BuildPreviewTranscodeArgs(string inputMkvPath, string outputMp4Path, int fps, int frames)
        {
            return new List<string>
            {
                "-hide_banner",
                "-loglevel", "error",
                "-i", inputMkvPath,
                "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                "-an",
                "-c:v", "libx264",
                "-crf", "14",
                "-pix_fmt", "yuv420p",
                "-r", fps.ToString(CultureInfo.InvariantCulture),
                "-movflags", "+faststart",
                outputMp4Path
            };
        }

        internal static List<string> BuildCompareArgs(string inputA, string inputB, string outputMp4Path, int fps, int frames, float diffGain)
        {
            string filter;
            if (diffGain > 0f)
            {
                string gain = diffGain.ToString("0.###", CultureInfo.InvariantCulture);
                filter =
                    $"[0:v]format=rgb24,split=2[a0][a1];" +
                    $"[1:v]format=rgb24,split=2[b0][b1];" +
                    $"[a1][b1]blend=all_mode=difference," +
                    $"lutrgb=r='clip(val*{gain},0,255)':g='clip(val*{gain},0,255)':b='clip(val*{gain},0,255)'[diff];" +
                    $"[a0][b0][diff]hstack=inputs=3,format=yuv420p[out]";
            }
            else
            {
                filter = "[0:v]format=rgb24[a0];[1:v]format=rgb24[b0];[a0][b0]hstack=inputs=2,format=yuv420p[out]";
            }

            return new List<string>
            {
                "-hide_banner",
                "-loglevel", "error",
                "-i", inputA,
                "-i", inputB,
                "-filter_complex", filter,
                "-map", "[out]",
                "-frames:v", frames.ToString(CultureInfo.InvariantCulture),
                "-an",
                "-c:v", "libx264",
                "-crf", "14",
                "-pix_fmt", "yuv420p",
                "-r", fps.ToString(CultureInfo.InvariantCulture),
                "-movflags", "+faststart",
                outputMp4Path
            };
        }

        internal static void Run(string ffmpegPath, IReadOnlyList<string> args, int timeoutMs)
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            for (int i = 0; i < args.Count; i++) psi.ArgumentList.Add(args[i]);

            using var proc = Process.Start(psi);
            if (proc == null)
                throw new RenderRecorderFailure("ffmpeg_launch_failed", "Failed to start ffmpeg process.");

            var stderrBuilder = new StringBuilder();
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) stderrBuilder.AppendLine(e.Data); };
            proc.BeginErrorReadLine();
            proc.StandardOutput.ReadToEnd();

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { }
                throw new RenderRecorderFailure("ffmpeg_timeout", $"ffmpeg timed out after {timeoutMs} ms.");
            }
            proc.WaitForExit();

            if (proc.ExitCode != 0)
                throw new RenderRecorderFailure("ffmpeg_failed",
                    $"ffmpeg exited with code {proc.ExitCode}: {stderrBuilder.ToString().Trim()}");
        }
    }

    internal sealed class FfmpegPipeWriter : IDisposable
    {
        private readonly Process process;
        private readonly Stream stdin;
        private readonly StringBuilder stderr = new StringBuilder();
        private readonly object stderrLock = new object();
        private bool completed;
        private bool disposed;

        internal FfmpegPipeWriter(string ffmpegPath, IReadOnlyList<string> args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = false,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            for (int i = 0; i < args.Count; i++) psi.ArgumentList.Add(args[i]);

            process = Process.Start(psi);
            if (process == null)
                throw new RenderRecorderFailure("ffmpeg_launch_failed", "Failed to start ffmpeg lossless encoder.");

            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                lock (stderrLock) stderr.AppendLine(e.Data);
            };
            process.BeginErrorReadLine();
            stdin = process.StandardInput.BaseStream;
        }

        internal void WriteFrame(byte[] rgbaBytes)
        {
            if (disposed || completed)
                throw new RenderRecorderFailure("encoder_closed", "Cannot write to a closed ffmpeg pipe.");
            try
            {
                stdin.Write(rgbaBytes, 0, rgbaBytes.Length);
            }
            catch (Exception e)
            {
                throw new RenderRecorderFailure("ffmpeg_pipe_write_failed",
                    $"Failed writing frame to ffmpeg stdin: {e.Message}. Stderr: {ReadStderr()}");
            }
        }

        internal void Complete(int timeoutMs = 30000)
        {
            if (completed || disposed) return;
            completed = true;
            try
            {
                stdin.Flush();
                stdin.Close();
            }
            catch (Exception e)
            {
                throw new RenderRecorderFailure("ffmpeg_pipe_close_failed",
                    $"Failed closing ffmpeg stdin: {e.Message}. Stderr: {ReadStderr()}");
            }

            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(); } catch { }
                throw new RenderRecorderFailure("ffmpeg_finalize_timeout", $"ffmpeg did not finish encoding within {timeoutMs} ms.");
            }
            process.WaitForExit();

            if (process.ExitCode != 0)
                throw new RenderRecorderFailure("ffmpeg_encode_failed",
                    $"ffmpeg lossless encode exited with code {process.ExitCode}: {ReadStderr()}");
        }

        internal void Abort()
        {
            if (disposed) return;
            completed = true;
            try { stdin.Close(); } catch { }
            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch { }
        }

        private string ReadStderr()
        {
            lock (stderrLock) return stderr.ToString().Trim();
        }

        public void Dispose()
        {
            if (disposed) return;
            if (!completed) Abort();
            disposed = true;
            try { process.Dispose(); } catch { }
        }
    }

    internal interface IRenderRecorderOperations : IDisposable
    {
        void Prepare(RenderRecorderConfig config);
        void RenderWarmupFrame(int warmupIndex, RecorderPose pose, bool resetHistory);
        bool CanSubmitRecordFrame { get; }
        void RenderAndQueueReadback(int frameIndex, RecorderPose pose, bool resetHistory);
        void PollCompletedReadbacks(Action<int, byte[]> onFrameReady);
        int PendingReadbackCount { get; }
        void WriteEncodedFrame(int frameIndex, byte[] rgbaBytes);
        void FinishEncoding(RenderRecorderConfig config, out string losslessPath, out string previewPath);
        void AbortEncoding();
    }

    // Pure C# state machine with zero Unity dependency so it can be exercised
    // directly in an ordinary .NET process without launching Unity Test Framework.
    internal sealed class RenderRecorderSession
    {
        internal readonly RenderRecorderConfig Config;
        internal readonly double Deadline;
        internal string Id => Config.SessionId;
        internal string State { get; private set; } = "preparing";
        internal string Code { get; private set; } = "pending";
        internal string Message { get; private set; }
        internal int WarmupDone { get; private set; }
        internal int FramesRendered { get; private set; }
        internal int FramesEncoded { get; private set; }
        internal string LosslessPath { get; private set; }
        internal string PreviewPath { get; private set; }
        internal string ManifestPath { get; private set; }
        internal RenderRecorderManifest Manifest { get; private set; }
        internal bool Terminal => State == "ready" || State == "failed" || State == "cancelled";

        private readonly IRenderRecorderOperations operations;
        private readonly RenderRecorderFrameReorderBuffer reorderBuffer;
        private readonly RenderRecorderTemporalAccumulator stats;
        private bool disposed;

        internal RenderRecorderSession(RenderRecorderConfig config, double deadline, IRenderRecorderOperations operations)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            config.Validate();
            Deadline = deadline;
            this.operations = operations ?? throw new ArgumentNullException(nameof(operations));
            reorderBuffer = new RenderRecorderFrameReorderBuffer(config.Frames);
            stats = new RenderRecorderTemporalAccumulator(config.Width, config.Height, config.Frames);
        }

        internal void Start()
        {
            try
            {
                operations.Prepare(Config);
                State = Config.WarmupFrames > 0 ? "warmup" : "recording";
                Code = "pending";
                Message = Config.WarmupFrames > 0
                    ? $"Warming up {Config.WarmupFrames} frames."
                    : $"Recording {Config.Frames} frames.";
            }
            catch (RenderRecorderFailure e)
            {
                Fail(e.Code, e.Message);
            }
            catch (Exception e)
            {
                Fail("prepare_failed", e.Message);
            }
        }

        internal void Tick(double now)
        {
            if (Terminal) return;
            if (now >= Deadline)
            {
                Fail("record_timeout", "Recording deadline expired before completion.");
                return;
            }

            try
            {
                DrainReadbacks();

                if (State == "warmup")
                {
                    bool reset = Config.ResetHistory && WarmupDone == 0;
                    var pose = RenderRecorderTrajectoryEvaluator.Evaluate(Config, 0);
                    operations.RenderWarmupFrame(WarmupDone, pose, reset);
                    WarmupDone++;
                    if (WarmupDone >= Config.WarmupFrames)
                    {
                        State = "recording";
                        Message = $"Recording {Config.Frames} frames.";
                    }
                    return;
                }

                if (State == "recording")
                {
                    if (FramesRendered < Config.Frames)
                    {
                        if (!operations.CanSubmitRecordFrame)
                            return;

                        bool reset = Config.ResetHistory && Config.WarmupFrames == 0 && FramesRendered == 0;
                        var pose = RenderRecorderTrajectoryEvaluator.Evaluate(Config, FramesRendered);
                        operations.RenderAndQueueReadback(FramesRendered, pose, reset);
                        FramesRendered++;
                    }

                    DrainReadbacks();

                    if (FramesRendered >= Config.Frames)
                    {
                        State = "draining";
                        Message = "Draining in-flight GPU readbacks.";
                    }
                    return;
                }

                if (State == "draining")
                {
                    if (operations.PendingReadbackCount > 0 || FramesEncoded < Config.Frames)
                        return;

                    State = "finalizing";
                    Message = "Finalizing lossless archive and manifest.";
                    operations.FinishEncoding(Config, out string losslessPath, out string previewPath);
                    LosslessPath = losslessPath;
                    PreviewPath = previewPath;

                    string losslessFile = string.IsNullOrEmpty(losslessPath) ? null : Path.GetFileName(losslessPath);
                    string previewFile = string.IsNullOrEmpty(previewPath) ? null : Path.GetFileName(previewPath);
                    Manifest = RenderRecorderManifest.Create(Config, losslessFile, previewFile, stats.Build());
                    ManifestPath = Path.Combine(Config.OutputDirectory, "manifest.json");
                    File.WriteAllText(ManifestPath, JsonConvert.SerializeObject(Manifest, Formatting.Indented), Encoding.UTF8);

                    State = "ready";
                    Code = "ok";
                    Message = $"Recorded {FramesEncoded} frames.";
                    Cleanup();
                }
            }
            catch (RenderRecorderFailure e)
            {
                Fail(e.Code, e.Message);
            }
            catch (Exception e)
            {
                Fail("record_failed", e.Message);
            }
        }

        internal void Cancel(string reason)
        {
            if (Terminal) return;
            State = "cancelled";
            Code = "cancelled";
            Message = string.IsNullOrWhiteSpace(reason) ? "Cancelled." : reason;
            try { operations.AbortEncoding(); } catch { }
            Cleanup();
        }

        private void DrainReadbacks()
        {
            operations.PollCompletedReadbacks((frameIndex, rgbaBytes) =>
            {
                reorderBuffer.PushAndDrain(frameIndex, rgbaBytes, (orderedIndex, orderedBytes) =>
                {
                    stats.Observe(orderedIndex, orderedBytes);
                    operations.WriteEncodedFrame(orderedIndex, orderedBytes);
                    FramesEncoded++;
                });
            });
        }

        private void Fail(string code, string message)
        {
            State = "failed";
            Code = code;
            Message = message;
            try { operations.AbortEncoding(); } catch { }
            Cleanup();
        }

        private void Cleanup()
        {
            if (disposed) return;
            disposed = true;
            try { operations.Dispose(); } catch { }
        }

        internal JObject Snapshot()
        {
            var obj = new JObject
            {
                ["success"] = State != "failed" && State != "cancelled",
                ["sessionId"] = Id,
                ["state"] = State,
                ["code"] = Code,
                ["message"] = Message,
                ["outputDirectory"] = Config.OutputDirectory,
                ["camera"] = Config.CameraName,
                ["width"] = Config.Width,
                ["height"] = Config.Height,
                ["fps"] = Config.Fps,
                ["trajectory"] = RenderRecorderConfig.TrajectoryName(Config.Trajectory),
                ["warmupDone"] = WarmupDone,
                ["warmupTotal"] = Config.WarmupFrames,
                ["framesRendered"] = FramesRendered,
                ["framesEncoded"] = FramesEncoded,
                ["framesTotal"] = Config.Frames,
                ["pendingReadbacks"] = disposed ? 0 : operations.PendingReadbackCount
            };

            if (!string.IsNullOrEmpty(LosslessPath)) obj["losslessPath"] = LosslessPath;
            if (!string.IsNullOrEmpty(PreviewPath)) obj["previewPath"] = PreviewPath;
            if (!string.IsNullOrEmpty(ManifestPath)) obj["manifestPath"] = ManifestPath;
            if (Manifest?.temporalStats != null) obj["temporalStats"] = JObject.FromObject(Manifest.temporalStats);
            return obj;
        }
    }

    internal static class RenderRecorderCompare
    {
        internal static JObject CompareRuns(
            string inputDirA,
            string inputDirB,
            string outputMp4Path,
            float diffGain,
            bool strictTrajectoryHash,
            string explicitFfmpegPath)
        {
            if (string.IsNullOrWhiteSpace(inputDirA) || string.IsNullOrWhiteSpace(inputDirB))
                throw new RenderRecorderFailure("invalid_input", "Both input_a and input_b run directories are required.");
            if (string.IsNullOrWhiteSpace(outputMp4Path))
                throw new RenderRecorderFailure("invalid_output", "output path (.mp4) is required for compare.");
            if (!string.Equals(Path.GetExtension(outputMp4Path), ".mp4", StringComparison.OrdinalIgnoreCase))
                throw new RenderRecorderFailure("invalid_output", "Compare output path must end in .mp4.");
            if (File.Exists(outputMp4Path))
                throw new RenderRecorderFailure("path_exists", $"Output file already exists: {outputMp4Path}");
            if (!float.IsFinite(diffGain) || diffGain < 0f || diffGain > 255f)
                throw new RenderRecorderFailure("invalid_diff_gain", "diff_gain must be in [0, 255].");

            string manifestPathA = Path.Combine(inputDirA, "manifest.json");
            string manifestPathB = Path.Combine(inputDirB, "manifest.json");
            if (!File.Exists(manifestPathA))
                throw new RenderRecorderFailure("manifest_missing", $"Run A manifest not found: {manifestPathA}");
            if (!File.Exists(manifestPathB))
                throw new RenderRecorderFailure("manifest_missing", $"Run B manifest not found: {manifestPathB}");

            var manifestA = JsonConvert.DeserializeObject<RenderRecorderManifest>(File.ReadAllText(manifestPathA, Encoding.UTF8));
            var manifestB = JsonConvert.DeserializeObject<RenderRecorderManifest>(File.ReadAllText(manifestPathB, Encoding.UTF8));
            var mismatches = RenderRecorderManifest.ValidateCompareCompatibility(manifestA, manifestB, strictTrajectoryHash);
            if (mismatches.Count > 0)
                throw new RenderRecorderFailure("manifest_mismatch", string.Join(" ", mismatches));

            string videoA = Path.Combine(inputDirA, manifestA.losslessFile ?? "lossless.mkv");
            string videoB = Path.Combine(inputDirB, manifestB.losslessFile ?? "lossless.mkv");
            if (!File.Exists(videoA))
                throw new RenderRecorderFailure("input_video_missing", $"Run A lossless video not found: {videoA}");
            if (!File.Exists(videoB))
                throw new RenderRecorderFailure("input_video_missing", $"Run B lossless video not found: {videoB}");

            string ffmpeg = RenderRecorderFfmpeg.ResolveExecutable(explicitFfmpegPath, out _);
            if (string.IsNullOrEmpty(ffmpeg))
                throw new RenderRecorderFailure("ffmpeg_not_found", "ffmpeg was not found on PATH, VIVID_FFMPEG, or imageio_ffmpeg.");

            string outDir = Path.GetDirectoryName(outputMp4Path);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            var args = RenderRecorderFfmpeg.BuildCompareArgs(videoA, videoB, outputMp4Path, manifestA.fps, manifestA.frames, diffGain);
            RenderRecorderFfmpeg.Run(ffmpeg, args, timeoutMs: 180000);

            return new JObject
            {
                ["success"] = true,
                ["code"] = "ok",
                ["outputPath"] = outputMp4Path,
                ["inputA"] = videoA,
                ["inputB"] = videoB,
                ["width"] = manifestA.width,
                ["height"] = manifestA.height,
                ["frames"] = manifestA.frames,
                ["fps"] = manifestA.fps,
                ["trajectory"] = manifestA.trajectory,
                ["diffGain"] = diffGain,
                ["layout"] = diffGain > 0f ? "A | B | |A-B|*gain" : "A | B",
                ["runAStats"] = manifestA.temporalStats != null ? JObject.FromObject(manifestA.temporalStats) : null,
                ["runBStats"] = manifestB.temporalStats != null ? JObject.FromObject(manifestB.temporalStats) : null
            };
        }

        internal static JObject GeneratePreviewFromRun(string inputDir, string outputMp4Path, string explicitFfmpegPath)
        {
            if (string.IsNullOrWhiteSpace(inputDir))
                throw new RenderRecorderFailure("invalid_input", "input_a (run directory) is required for preview.");

            string manifestPath = Path.Combine(inputDir, "manifest.json");
            if (!File.Exists(manifestPath))
                throw new RenderRecorderFailure("manifest_missing", $"Run manifest not found: {manifestPath}");

            var manifest = JsonConvert.DeserializeObject<RenderRecorderManifest>(File.ReadAllText(manifestPath, Encoding.UTF8));
            if (manifest == null || manifest.frames < 1 || manifest.fps < 1)
                throw new RenderRecorderFailure("invalid_manifest", $"Invalid manifest: {manifestPath}");

            string losslessPath = Path.Combine(inputDir, manifest.losslessFile ?? "lossless.mkv");
            if (!File.Exists(losslessPath))
                throw new RenderRecorderFailure("input_video_missing", $"Lossless archive not found: {losslessPath}");

            string targetMp4 = string.IsNullOrWhiteSpace(outputMp4Path)
                ? Path.Combine(inputDir, "preview.mp4")
                : outputMp4Path;
            if (!string.Equals(Path.GetExtension(targetMp4), ".mp4", StringComparison.OrdinalIgnoreCase))
                throw new RenderRecorderFailure("invalid_output", "Preview output path must end in .mp4.");
            if (File.Exists(targetMp4))
                throw new RenderRecorderFailure("path_exists", $"Output file already exists: {targetMp4}");

            string ffmpeg = RenderRecorderFfmpeg.ResolveExecutable(explicitFfmpegPath, out _);
            if (string.IsNullOrEmpty(ffmpeg))
                throw new RenderRecorderFailure("ffmpeg_not_found", "ffmpeg was not found on PATH, VIVID_FFMPEG, or imageio_ffmpeg.");

            string outDir = Path.GetDirectoryName(targetMp4);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            var args = RenderRecorderFfmpeg.BuildPreviewTranscodeArgs(losslessPath, targetMp4, manifest.fps, manifest.frames);
            RenderRecorderFfmpeg.Run(ffmpeg, args, timeoutMs: 120000);

            return new JObject
            {
                ["success"] = true,
                ["code"] = "ok",
                ["inputLossless"] = losslessPath,
                ["outputPath"] = targetMp4,
                ["width"] = manifest.width,
                ["height"] = manifest.height,
                ["frames"] = manifest.frames,
                ["fps"] = manifest.fps
            };
        }
    }
}
