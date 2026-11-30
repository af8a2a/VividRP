using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.AgenticDebugger
{
    /// <summary>
    /// Main-thread Editor API for deterministic frame-stepped VividRP camera sequence recording.
    /// Zero idle subscriptions or per-camera allocations when inactive.
    /// </summary>
    public static class RenderRecorderBridge
    {
        private static RenderRecorderSession session;
        private static JObject lastTerminalSnapshot;
        private static bool subscribed;

        private static readonly EditorApplication.CallbackFunction TickCallback = Tick;
        private static readonly AssemblyReloadEvents.AssemblyReloadCallback ReloadCallback = () => CancelInternal("Assembly reload.");
        private static readonly Action QuitCallback = () => CancelInternal("Editor quitting.");
        private static readonly Action<PlayModeStateChange> PlayModeCallback = _ => CancelInternal("Play mode changed.");

        internal static bool HasActiveSession => session != null && !session.Terminal;

        public static JObject Execute(
            string action = "status",
            string sessionId = null,
            string output = null,
            string cameraName = null,
            string label = null,
            int width = 0,
            int height = 0,
            int frames = 96,
            int warmup = 16,
            int fps = 32,
            bool resetHistory = true,
            bool generatePreview = false,
            bool flipVertical = true,
            string trajectory = "static",
            float panX = 0f,
            float panY = 0f,
            float panZ = 0f,
            float subpixelX = 1f,
            float subpixelY = 0f,
            float depth = 2f,
            float orbitDegrees = 15f,
            float orbitDistance = 3f,
            float timeoutSeconds = 120f,
            int maxInFlight = 4,
            string inputA = null,
            string inputB = null,
            float diffGain = 8f,
            bool strictTrajectoryHash = true,
            string ffmpegPath = null)
        {
            try
            {
                switch (action)
                {
                    case "preflight":
                        return Preflight(cameraName, ffmpegPath);
                    case "status":
                        return Status(sessionId);
                    case "record":
                        return StartRecord(
                            output, cameraName, label, width, height, frames, warmup, fps,
                            resetHistory, generatePreview, flipVertical, trajectory,
                            panX, panY, panZ, subpixelX, subpixelY, depth,
                            orbitDegrees, orbitDistance, timeoutSeconds, maxInFlight, ffmpegPath);
                    case "cancel":
                        return Cancel(sessionId);
                    case "compare":
                        return Compare(inputA, inputB, output, diffGain, strictTrajectoryHash, ffmpegPath);
                    case "preview":
                        return Preview(inputA, output, ffmpegPath);
                    default:
                        return Error("unknown_action", "Supported actions: preflight | status | record | cancel | compare | preview.");
                }
            }
            catch (RenderRecorderFailure e)
            {
                return Error(e.Code, e.Message);
            }
            catch (Exception e)
            {
                return Error("unexpected_error", e.Message);
            }
        }

        private static JObject Preflight(string cameraName, string explicitFfmpegPath)
        {
            string ffmpeg = null;
            string ffmpegSource = "none";
            string ffmpegError = null;
            try
            {
                ffmpeg = RenderRecorderFfmpeg.ResolveExecutable(explicitFfmpegPath, out ffmpegSource);
            }
            catch (RenderRecorderFailure e)
            {
                ffmpegError = e.Message;
            }

            var pipeline = GraphicsSettings.currentRenderPipeline;
            bool isVividRp = pipeline != null && pipeline.GetType().FullName == "VividRP.Runtime.VividRenderPipelineAsset";
            Camera camera = FindCamera(cameraName);
            ResolveResolution(camera, 0, 0, out int autoWidth, out int autoHeight);

            bool busy = HasActiveSession || FrameDebuggerBridge.HasActiveCapture || PixCaptureBridge.HasSession;
            bool ready = isVividRp && SystemInfo.supportsAsyncGPUReadback && !string.IsNullOrEmpty(ffmpeg) && camera != null && !busy;

            return new JObject
            {
                ["success"] = true,
                ["ready"] = ready,
                ["unityVersion"] = Application.unityVersion,
                ["graphicsApi"] = SystemInfo.graphicsDeviceType.ToString(),
                ["graphicsUvStartsAtTop"] = SystemInfo.graphicsUVStartsAtTop,
                ["supportsAsyncGPUReadback"] = SystemInfo.supportsAsyncGPUReadback,
                ["vividRpActive"] = isVividRp,
                ["busy"] = busy,
                ["ffmpegFound"] = !string.IsNullOrEmpty(ffmpeg),
                ["ffmpegPath"] = ffmpeg,
                ["ffmpegSource"] = ffmpegSource,
                ["ffmpegError"] = ffmpegError,
                ["cameraFound"] = camera != null,
                ["cameraName"] = camera != null ? camera.name : null,
                ["autoWidth"] = autoWidth,
                ["autoHeight"] = autoHeight
            };
        }

        private static JObject Status(string expectedSessionId)
        {
            if (session != null)
            {
                if (!string.IsNullOrEmpty(expectedSessionId) && expectedSessionId != session.Id)
                    return Error("session_mismatch", $"Active session is {session.Id}, not {expectedSessionId}.");
                return session.Snapshot();
            }

            if (lastTerminalSnapshot != null)
            {
                if (!string.IsNullOrEmpty(expectedSessionId) && expectedSessionId != (string)lastTerminalSnapshot["sessionId"])
                    return Error("session_mismatch", $"Last session is {(string)lastTerminalSnapshot["sessionId"]}, not {expectedSessionId}.");
                return (JObject)lastTerminalSnapshot.DeepClone();
            }

            return new JObject
            {
                ["success"] = true,
                ["state"] = "idle",
                ["code"] = "idle",
                ["message"] = "No recording session active."
            };
        }

        private static JObject StartRecord(
            string output, string cameraName, string label,
            int width, int height, int frames, int warmup, int fps,
            bool resetHistory, bool generatePreview, bool flipVertical, string trajectory,
            float panX, float panY, float panZ,
            float subpixelX, float subpixelY, float depth,
            float orbitDegrees, float orbitDistance,
            float timeoutSeconds, int maxInFlight, string explicitFfmpegPath)
        {
            if (HasActiveSession)
                return Error("busy", "A render recording session is already running; wait or cancel it first.");
            if (FrameDebuggerBridge.HasActiveCapture)
                return Error("busy", "Release or disable Frame Debugger before recording.");
            if (PixCaptureBridge.HasSession)
                return Error("busy", "Release the active PIX capture session before recording.");
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode != EditorApplication.isPlaying)
                return Error("editor_busy", "Wait for compilation, import, or play mode transition to finish.");

            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (!pipeline || pipeline.GetType().FullName != "VividRP.Runtime.VividRenderPipelineAsset")
                return Error("requires_vividrp", "Select a VividRP pipeline before recording.");
            if (!SystemInfo.supportsAsyncGPUReadback)
                return Error("readback_unavailable", "SystemInfo.supportsAsyncGPUReadback is false on this graphics device.");

            if (!RenderRecorderConfig.TryParseTrajectory(trajectory, out var trajectoryKind))
                return Error("invalid_trajectory", "Supported trajectories: static | pan | subpixel_pan | orbit.");

            Camera camera = FindCamera(cameraName);
            if (!camera)
                return Error("no_camera", "Supply a unique enabled Game camera name, or tag MainCamera.");
            if (camera.cameraType != CameraType.Game)
                return Error("unsupported_camera", "Render recorder supports Game cameras only.");

            string ffmpeg = RenderRecorderFfmpeg.ResolveExecutable(explicitFfmpegPath, out _);
            if (string.IsNullOrEmpty(ffmpeg))
                return Error("ffmpeg_not_found", "ffmpeg was not found on PATH, VIVID_FFMPEG, or imageio_ffmpeg.");

            ResolveResolution(camera, width, height, out int resolvedWidth, out int resolvedHeight);

            string id = Guid.NewGuid().ToString("N");
            string outputDir = ResolvePath(string.IsNullOrWhiteSpace(output)
                ? Path.Combine("Temp", "AgenticDebugger", "Recordings", id)
                : output);

            if (File.Exists(Path.Combine(outputDir, "lossless.mkv"))
                || File.Exists(Path.Combine(outputDir, "manifest.json"))
                || (generatePreview && File.Exists(Path.Combine(outputDir, "preview.mp4"))))
            {
                return Error("path_exists", $"Output directory already contains recording artifacts: {outputDir}");
            }

            var pos = camera.transform.position;
            var rot = camera.transform.rotation;
            var config = new RenderRecorderConfig
            {
                SessionId = id,
                OutputDirectory = outputDir,
                CameraName = camera.name,
                Label = string.IsNullOrWhiteSpace(label) ? Path.GetFileName(outputDir) : label.Trim(),
                Width = resolvedWidth,
                Height = resolvedHeight,
                Frames = frames,
                WarmupFrames = warmup,
                Fps = fps,
                ResetHistory = resetHistory,
                GeneratePreview = generatePreview,
                FlipVertical = flipVertical,
                Trajectory = trajectoryKind,
                PanX = panX,
                PanY = panY,
                PanZ = panZ,
                SubpixelX = subpixelX,
                SubpixelY = subpixelY,
                ReferenceDepth = depth,
                OrbitDegrees = orbitDegrees,
                OrbitDistance = orbitDistance,
                VerticalFovDegrees = camera.fieldOfView,
                BasePose = new RecorderPose(
                    new RecorderVec3(pos.x, pos.y, pos.z),
                    new RecorderQuat(rot.x, rot.y, rot.z, rot.w)),
                TimeoutSeconds = timeoutSeconds,
                MaxInFlightReadbacks = maxInFlight,
                FfmpegPath = ffmpeg,
                UnityVersion = Application.unityVersion,
                GraphicsApi = SystemInfo.graphicsDeviceType.ToString(),
                GraphicsUvStartsAtTop = SystemInfo.graphicsUVStartsAtTop
            };
            config.Validate();

            var operations = new UnityRenderRecorderOperations(camera);
            var created = new RenderRecorderSession(config, EditorApplication.timeSinceStartup + timeoutSeconds, operations);
            session = created;
            lastTerminalSnapshot = null;
            Subscribe();
            created.Start();

            if (created.Terminal)
                FinalizeSessionReference();

            return Status(id);
        }

        private static JObject Cancel(string sessionId)
        {
            if (session == null)
                return Error("no_session", "No active recording session to cancel.");
            if (string.IsNullOrEmpty(sessionId) || sessionId != session.Id)
                return Error("session_mismatch", $"Active session is {session.Id}; pass matching session_id to cancel.");

            session.Cancel("Cancelled by owner.");
            FinalizeSessionReference();
            return (JObject)lastTerminalSnapshot.DeepClone();
        }

        private static JObject Compare(string inputA, string inputB, string output, float diffGain, bool strictTrajectoryHash, string explicitFfmpegPath)
        {
            if (string.IsNullOrWhiteSpace(inputA) || string.IsNullOrWhiteSpace(inputB))
                return Error("invalid_input", "Both input_a and input_b run directories are required.");
            if (string.IsNullOrWhiteSpace(output))
                return Error("invalid_output", "output (.mp4) is required for compare.");

            string resolvedA = ResolvePath(inputA);
            string resolvedB = ResolvePath(inputB);
            string resolvedOut = ResolvePath(output);
            return RenderRecorderCompare.CompareRuns(resolvedA, resolvedB, resolvedOut, diffGain, strictTrajectoryHash, explicitFfmpegPath);
        }

        private static JObject Preview(string inputDir, string output, string explicitFfmpegPath)
        {
            if (string.IsNullOrWhiteSpace(inputDir))
                return Error("invalid_input", "input_a (run directory) is required for preview.");

            string resolvedInput = ResolvePath(inputDir);
            string resolvedOut = string.IsNullOrWhiteSpace(output) ? null : ResolvePath(output);
            return RenderRecorderCompare.GeneratePreviewFromRun(resolvedInput, resolvedOut, explicitFfmpegPath);
        }

        private static void Tick()
        {
            if (session == null)
            {
                Unsubscribe();
                return;
            }

            session.Tick(EditorApplication.timeSinceStartup);
            if (session.Terminal)
                FinalizeSessionReference();
        }

        private static void CancelInternal(string reason)
        {
            if (session == null)
            {
                Unsubscribe();
                return;
            }
            session.Cancel(reason);
            FinalizeSessionReference();
        }

        private static void FinalizeSessionReference()
        {
            if (session != null)
                lastTerminalSnapshot = session.Snapshot();
            session = null;
            Unsubscribe();
        }

        private static void Subscribe()
        {
            if (subscribed) return;
            EditorApplication.update += TickCallback;
            AssemblyReloadEvents.beforeAssemblyReload += ReloadCallback;
            EditorApplication.quitting += QuitCallback;
            EditorApplication.playModeStateChanged += PlayModeCallback;
            subscribed = true;
        }

        private static void Unsubscribe()
        {
            if (!subscribed) return;
            EditorApplication.update -= TickCallback;
            AssemblyReloadEvents.beforeAssemblyReload -= ReloadCallback;
            EditorApplication.quitting -= QuitCallback;
            EditorApplication.playModeStateChanged -= PlayModeCallback;
            subscribed = false;
        }

        private static string ResolvePath(string rawPath)
        {
            if (Path.IsPathRooted(rawPath)) return Path.GetFullPath(rawPath);
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.GetFullPath(Path.Combine(projectRoot, rawPath));
        }

        private static Camera FindCamera(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Camera.main;

            Camera match = null;
            var cameras = UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
            for (int i = 0; i < cameras.Length; i++)
            {
                var c = cameras[i];
                if (!c || !c.isActiveAndEnabled || c.cameraType != CameraType.Game) continue;
                if (!string.Equals(c.name, name, StringComparison.Ordinal)) continue;
                if (match != null) return null; // Ambiguous camera name
                match = c;
            }
            return match;
        }

        private static void ResolveResolution(Camera camera, int requestedWidth, int requestedHeight, out int width, out int height)
        {
            int w = requestedWidth;
            int h = requestedHeight;
            if (w <= 0 || h <= 0)
            {
                if (camera != null && camera.targetTexture != null)
                {
                    if (w <= 0) w = camera.targetTexture.width;
                    if (h <= 0) h = camera.targetTexture.height;
                }
                else if (TryGetMainGameViewSize(out int gvW, out int gvH))
                {
                    if (w <= 0) w = gvW;
                    if (h <= 0) h = gvH;
                }
                else if (camera != null && camera.pixelWidth > 0 && camera.pixelHeight > 0)
                {
                    if (w <= 0) w = camera.pixelWidth;
                    if (h <= 0) h = camera.pixelHeight;
                }
                else
                {
                    if (w <= 0) w = 1280;
                    if (h <= 0) h = 720;
                }
            }

            width = Math.Max(64, w & ~1);
            height = Math.Max(64, h & ~1);
        }

        private static bool TryGetMainGameViewSize(out int width, out int height)
        {
            width = 0;
            height = 0;
            try
            {
                var method = typeof(Handles).GetMethod("GetMainGameViewSize", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (method?.Invoke(null, null) is Vector2 size && size.x >= 64f && size.y >= 64f)
                {
                    width = Mathf.RoundToInt(size.x);
                    height = Mathf.RoundToInt(size.y);
                    return true;
                }
            }
            catch
            {
                // Fall back to camera pixel size.
            }
            return false;
        }

        private static JObject Error(string code, string message) => new JObject
        {
            ["success"] = false,
            ["code"] = code,
            ["message"] = message
        };

        private sealed class UnityRenderRecorderOperations : IRenderRecorderOperations, IVividCaptureObserver
        {
            private sealed class ReadbackSlot
            {
                public RenderTexture Target;
                public AsyncGPUReadbackRequest Request;
                public int FrameIndex;
                public bool InUse;
            }

            private readonly Camera camera;
            private readonly VividAdditionalCameraData additionalCameraData;
            private readonly Stack<byte[]> bufferPool = new Stack<byte[]>();

            private Vector3 savedPosition;
            private Quaternion savedRotation;
            private RenderTexture savedTargetTexture;
            private bool savedEnabled;
            private bool cameraStateSaved;
            private bool hooksAcquired;

            private ReadbackSlot[] slots;
            private RenderTexture warmupTarget;
            private int frameByteCount;

            private FfmpegPipeWriter pipeWriter;
            private string losslessPath;
            private bool expectedRenderActive;
            private bool observedSubmitted;
            private VividCaptureOutcome observedOutcome;
            private bool disposed;

            internal UnityRenderRecorderOperations(Camera camera)
            {
                this.camera = camera;
                additionalCameraData = camera ? camera.GetComponent<VividAdditionalCameraData>() : null;
            }

            public int PendingReadbackCount
            {
                get
                {
                    if (slots == null) return 0;
                    int count = 0;
                    for (int i = 0; i < slots.Length; i++)
                        if (slots[i].InUse) count++;
                    return count;
                }
            }

            public bool CanSubmitRecordFrame
            {
                get
                {
                    if (slots == null) return false;
                    for (int i = 0; i < slots.Length; i++)
                        if (!slots[i].InUse) return true;
                    return false;
                }
            }

            public void Prepare(RenderRecorderConfig config)
            {
                if (!camera)
                    throw new RenderRecorderFailure("camera_destroyed", "Target camera is no longer valid.");
                if (!VividCaptureHooks.TryAcquire(this))
                    throw new RenderRecorderFailure("capture_hook_busy", "Another VividCaptureHooks observer already owns the camera boundary.");
                hooksAcquired = true;

                savedPosition = camera.transform.position;
                savedRotation = camera.transform.rotation;
                savedTargetTexture = camera.targetTexture;
                savedEnabled = camera.enabled;
                cameraStateSaved = true;

                frameByteCount = checked(config.Width * config.Height * 4);
                warmupTarget = CreateTarget(config.Width, config.Height, "VividRP_Recorder_Warmup");
                slots = new ReadbackSlot[config.MaxInFlightReadbacks];
                for (int i = 0; i < slots.Length; i++)
                {
                    slots[i] = new ReadbackSlot
                    {
                        Target = CreateTarget(config.Width, config.Height, $"VividRP_Recorder_Slot_{i}")
                    };
                }

                Directory.CreateDirectory(config.OutputDirectory);
                losslessPath = Path.Combine(config.OutputDirectory, "lossless.mkv");
                var encodeArgs = RenderRecorderFfmpeg.BuildLosslessPipeArgs(
                    config.Width, config.Height, config.Fps, config.FlipVertical, losslessPath);
                pipeWriter = new FfmpegPipeWriter(config.FfmpegPath, encodeArgs);
            }

            public void RenderWarmupFrame(int warmupIndex, RecorderPose pose, bool resetHistory)
            {
                RenderIntoTarget(warmupTarget, pose, resetHistory, $"warmup frame {warmupIndex}");
            }

            public void RenderAndQueueReadback(int frameIndex, RecorderPose pose, bool resetHistory)
            {
                ReadbackSlot freeSlot = null;
                for (int i = 0; i < slots.Length; i++)
                {
                    if (!slots[i].InUse)
                    {
                        freeSlot = slots[i];
                        break;
                    }
                }
                if (freeSlot == null)
                    throw new RenderRecorderFailure("no_free_slot", "No free readback slot available.");

                RenderIntoTarget(freeSlot.Target, pose, resetHistory, $"frame {frameIndex}");
                freeSlot.FrameIndex = frameIndex;
                freeSlot.Request = AsyncGPUReadback.Request(freeSlot.Target, 0, TextureFormat.RGBA32);
                freeSlot.InUse = true;
            }

            public void PollCompletedReadbacks(Action<int, byte[]> onFrameReady)
            {
                if (slots == null) return;
                for (int i = 0; i < slots.Length; i++)
                {
                    var slot = slots[i];
                    if (!slot.InUse || !slot.Request.done) continue;

                    slot.InUse = false;
                    if (slot.Request.hasError)
                        throw new RenderRecorderFailure("readback_failed", $"AsyncGPUReadback failed on frame {slot.FrameIndex}.");

                    var nativeData = slot.Request.GetData<byte>();
                    if (nativeData.Length != frameByteCount)
                        throw new RenderRecorderFailure("readback_size_mismatch",
                            $"Readback length {nativeData.Length} did not match expected {frameByteCount} on frame {slot.FrameIndex}.");

                    byte[] buffer = bufferPool.Count > 0 ? bufferPool.Pop() : new byte[frameByteCount];
                    nativeData.CopyTo(buffer);
                    onFrameReady(slot.FrameIndex, buffer);
                }
            }

            public void WriteEncodedFrame(int frameIndex, byte[] rgbaBytes)
            {
                try
                {
                    pipeWriter.WriteFrame(rgbaBytes);
                }
                finally
                {
                    if (rgbaBytes != null && rgbaBytes.Length == frameByteCount && bufferPool.Count < 16)
                        bufferPool.Push(rgbaBytes);
                }
            }

            public void FinishEncoding(RenderRecorderConfig config, out string outLosslessPath, out string outPreviewPath)
            {
                pipeWriter.Complete(timeoutMs: 60000);
                outLosslessPath = losslessPath;
                outPreviewPath = null;

                if (config.GeneratePreview)
                {
                    string previewTarget = Path.Combine(config.OutputDirectory, "preview.mp4");
                    var previewArgs = RenderRecorderFfmpeg.BuildPreviewTranscodeArgs(losslessPath, previewTarget, config.Fps, config.Frames);
                    RenderRecorderFfmpeg.Run(config.FfmpegPath, previewArgs, timeoutMs: 120000);
                    outPreviewPath = previewTarget;
                }
            }

            public void AbortEncoding()
            {
                pipeWriter?.Abort();
            }

            public void BeginCamera(ScriptableRenderContext context, Camera renderedCamera, int frameIndex)
            {
            }

            public void EndCamera(ScriptableRenderContext context, Camera renderedCamera, int frameIndex, VividCaptureOutcome outcome)
            {
                if (!expectedRenderActive || !ReferenceEquals(renderedCamera, camera)) return;
                observedOutcome = outcome;
                if (outcome == VividCaptureOutcome.Submitted)
                    observedSubmitted = true;
            }

            public void CameraSkipped(Camera skippedCamera, VividCaptureOutcome outcome)
            {
                if (!expectedRenderActive || !ReferenceEquals(skippedCamera, camera)) return;
                observedOutcome = outcome;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed = true;

                try
                {
                    if (PendingReadbackCount > 0)
                        AsyncGPUReadback.WaitAllRequests();
                }
                catch { }

                try { pipeWriter?.Dispose(); } catch { }
                pipeWriter = null;

                if (cameraStateSaved && camera)
                {
                    try
                    {
                        camera.targetTexture = savedTargetTexture;
                        camera.transform.SetPositionAndRotation(savedPosition, savedRotation);
                        camera.enabled = savedEnabled;
                    }
                    catch { }
                }

                DestroyTarget(ref warmupTarget);
                if (slots != null)
                {
                    for (int i = 0; i < slots.Length; i++)
                    {
                        slots[i].InUse = false;
                        DestroyTarget(ref slots[i].Target);
                    }
                    slots = null;
                }

                if (hooksAcquired)
                {
                    VividCaptureHooks.Release(this);
                    hooksAcquired = false;
                }

                bufferPool.Clear();
            }

            private void RenderIntoTarget(RenderTexture target, RecorderPose pose, bool resetHistory, string label)
            {
                if (!camera)
                    throw new RenderRecorderFailure("camera_destroyed", $"Camera was destroyed before {label}.");

                camera.transform.SetPositionAndRotation(
                    new Vector3(pose.Position.X, pose.Position.Y, pose.Position.Z),
                    new Quaternion(pose.Rotation.X, pose.Rotation.Y, pose.Rotation.Z, pose.Rotation.W));
                camera.targetTexture = target;

                if (resetHistory && additionalCameraData != null)
                    additionalCameraData.ResetPostProcessingHistory();

                observedSubmitted = false;
                observedOutcome = VividCaptureOutcome.Failed;
                expectedRenderActive = true;
                try
                {
                    camera.Render();
                }
                finally
                {
                    expectedRenderActive = false;
                }

                if (!observedSubmitted)
                    throw new RenderRecorderFailure("camera_not_submitted",
                        $"VividRP did not submit {label} for camera '{camera.name}' (outcome={observedOutcome}).");
            }

            private static RenderTexture CreateTarget(int width, int height, string name)
            {
                var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                {
                    name = name,
                    hideFlags = HideFlags.HideAndDontSave,
                    useMipMap = false,
                    autoGenerateMips = false
                };
                rt.Create();
                return rt;
            }

            private static void DestroyTarget(ref RenderTexture rt)
            {
                if (!rt) return;
                rt.Release();
                UnityEngine.Object.DestroyImmediate(rt);
                rt = null;
            }
        }
    }
}
