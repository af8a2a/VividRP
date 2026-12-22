using Unity.Pipeline.Commands;
using VividRP.Editor.FrameCapture;

namespace VividRP.Editor
{
    public static class VividFrameCaptureCommands
    {
        [CliCommand("vivid_frame_capture", "VividRP per-pass frame capture (capture.json + PNG snapshots for the web Frame Debugger); JSON request/result.",
            MainThreadRequired = true, Tags = new[] { "vividrp/diagnostics" })]
        public static string Execute([CliArg("request", "JSON with action: cameras, capture (cameraId, outputDirectory, maxSize, title, description, timingFrames, timeoutSeconds), status or cancel.")] string request = "{\"action\":\"status\"}")
            => VividFrameCapture.Execute(request);
    }
}
