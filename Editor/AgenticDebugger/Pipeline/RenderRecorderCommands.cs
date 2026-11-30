using Newtonsoft.Json.Linq;
using Unity.Pipeline.Commands;

namespace VividRP.AgenticDebugger
{
    public static class RenderRecorderCommands
    {
        [CliCommand("agentic_render_recorder",
            "Deterministic frame-stepped VividRP camera sequence recorder (lossless FFV1 archive, on-demand preview MP4, and A/B diff comparison).",
            MainThreadRequired = true, Tags = new[] { "agentic-debugger/render-recorder" })]
        public static JObject Execute(
            [CliArg("action", "preflight | status | record | cancel | compare | preview.")] string action = "status",
            [CliArg("session_id", "Session ID for status filtering or cancel.")] string sessionId = null,
            [CliArg("output", "Run output directory (record) or output .mp4 path (compare/preview). Relative to project root or absolute.")] string output = null,
            [CliArg("camera", "Unique enabled Game camera name; defaults to MainCamera.")] string cameraName = null,
            [CliArg("label", "Optional human-readable run label stored in manifest.json.")] string label = null,
            [CliArg("width", "Even render width in 64..4096; 0 auto-detects from camera/GameView.")] int width = 0,
            [CliArg("height", "Even render height in 64..4096; 0 auto-detects from camera/GameView.")] int height = 0,
            [CliArg("frames", "Number of recorded frames, 1..2048.")] int frames = 96,
            [CliArg("warmup", "Number of warmup frames at frame-0 pose before recording, 0..512.")] int warmup = 16,
            [CliArg("fps", "Output video frame rate, 1..120.")] int fps = 32,
            [CliArg("reset_history", "Call ResetPostProcessingHistory() before frame 0 / warmup 0.")] bool resetHistory = true,
            [CliArg("generate_preview", "Also transcode preview.mp4 immediately after lossless.mkv completes.")] bool generatePreview = false,
            [CliArg("flip_vertical", "Apply vertical flip from bottom-left RenderTexture readback to top-down video.")] bool flipVertical = true,
            [CliArg("trajectory", "static | pan | subpixel_pan | orbit.")] string trajectory = "static",
            [CliArg("pan_x", "Local camera-right translation in meters across sequence (trajectory=pan).")] float panX = 0f,
            [CliArg("pan_y", "Local camera-up translation in meters across sequence (trajectory=pan).")] float panY = 0f,
            [CliArg("pan_z", "Local camera-forward translation in meters across sequence (trajectory=pan).")] float panZ = 0f,
            [CliArg("subpixel_x", "Horizontal pixel shift across sequence (trajectory=subpixel_pan).")] float subpixelX = 1f,
            [CliArg("subpixel_y", "Vertical pixel shift across sequence (trajectory=subpixel_pan).")] float subpixelY = 0f,
            [CliArg("depth", "Reference depth in meters for pixel-to-world conversion (trajectory=subpixel_pan).")] float depth = 2f,
            [CliArg("orbit_degrees", "Yaw degrees around pivot across sequence (trajectory=orbit).")] float orbitDegrees = 15f,
            [CliArg("orbit_distance", "Forward pivot distance in meters (trajectory=orbit).")] float orbitDistance = 3f,
            [CliArg("timeout_seconds", "Absolute recording lease in seconds, 1..600.")] float timeoutSeconds = 120f,
            [CliArg("max_in_flight", "Max concurrent RenderTexture/AsyncGPUReadback slots, 1..16.")] int maxInFlight = 4,
            [CliArg("input_a", "Run A directory (compare) or source run directory (preview).")] string inputA = null,
            [CliArg("input_b", "Run B directory (compare).")] string inputB = null,
            [CliArg("diff_gain", "Gain multiplier for third |A-B|*gain diff panel in compare; 0 outputs 2-panel A|B.")] float diffGain = 8f,
            [CliArg("strict_trajectory_hash", "Require identical camera pose & trajectoryHash between A and B in compare.")] bool strictTrajectoryHash = true,
            [CliArg("ffmpeg_path", "Explicit path to ffmpeg binary (overrides VIVID_FFMPEG, PATH, and imageio_ffmpeg).")] string ffmpegPath = null)
            => RenderRecorderBridge.Execute(
                action, sessionId, output, cameraName, label, width, height, frames, warmup, fps,
                resetHistory, generatePreview, flipVertical, trajectory,
                panX, panY, panZ, subpixelX, subpixelY, depth, orbitDegrees, orbitDistance,
                timeoutSeconds, maxInFlight, inputA, inputB, diffGain, strictTrajectoryHash, ffmpegPath);
    }
}
