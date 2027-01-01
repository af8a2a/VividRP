using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using Environment = VividRP.Samples.MaterialLookDev.MaterialLookDev.Environment;

namespace VividRP.Samples.MaterialLookDev.Editor
{
    public sealed class MaterialLookDevCapture : IVividCaptureObserver
    {
        private const int Width = 1920;
        private const int Height = 1080;
        // A change from sky lighting to the interior can take multiple GI sweeps to settle.
        private const int MinimumFramesPerPreset = 160;
        private readonly Camera stage;
        private VividCaptureOutcome outcome;

        private MaterialLookDevCapture(Camera camera) => stage = camera;

        public void BeginCamera(ScriptableRenderContext context, Camera camera, int frameIndex) { }

        public void EndCamera(ScriptableRenderContext context, Camera camera, int frameIndex, VividCaptureOutcome result)
        {
            if (camera == stage)
                outcome = result;
        }

        public void CameraSkipped(Camera camera, VividCaptureOutcome result)
        {
            if (camera == stage)
                outcome = result;
        }

        private void Render()
        {
            outcome = VividCaptureOutcome.Failed;
            stage.Render();
            if (outcome != VividCaptureOutcome.Submitted)
                throw new InvalidOperationException($"Material LookDev camera did not submit a frame ({outcome}).");
        }

        public static string Export(MaterialLookDev rig, string folder)
        {
            if (!rig || !rig.isActiveAndEnabled || !rig.IsConfigured || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Open the Material LookDev stage in Edit Mode before exporting.");
            if (GraphicsSettings.currentRenderPipeline is not VividRenderPipelineAsset pipeline || !pipeline.EnableGPUDriven)
                throw new InvalidOperationException("The pavilion requires VividRP with GPU Driven enabled.");

            string path = Path.Combine(folder, $"{rig.view}_{DateTime.Now:yyyyMMdd_HHmmss_fff}");
            var camera = rig.stageCamera;
            var observer = new MaterialLookDevCapture(camera);
            var cameraData = camera.GetVividAdditionalCameraData();
            // Read the last frame of a complete TAA cycle so the next preset ends at the same jitter phase.
            int cycle = cameraData.enableTAA ? Mathf.Max(1, cameraData.taaSampleCount) : 1;
            int frames = ((MinimumFramesPerPreset + cycle - 1) / cycle) * cycle;
            var previousTarget = camera.targetTexture;
            var previousActive = RenderTexture.active;
            var previousEnvironment = rig.environment;
            bool previousAsync = ShaderUtil.allowAsyncCompilation;
            if (!VividCaptureHooks.TryAcquire(observer))
                throw new InvalidOperationException("Another camera capture is already running.");
            RenderTexture target = null;
            Texture2D pixels = null;
            try
            {
                Directory.CreateDirectory(path);
                target = RenderTexture.GetTemporary(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                ShaderUtil.allowAsyncCompilation = false;
                pixels = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                camera.targetTexture = target;
                foreach (Environment environment in Enum.GetValues(typeof(Environment)))
                {
                    rig.environment = environment;
                    rig.Apply();
                    cameraData.ResetPostProcessingHistory();
                    for (int i = 0; i < frames; i++)
                        observer.Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                    RenderTexture.active = previousActive;
                    byte[] png = pixels.EncodeToPNG();
                    using var file = File.Open(Path.Combine(path, $"{environment}.png"), FileMode.CreateNew);
                    file.Write(png, 0, png.Length);
                }
            }
            finally
            {
                VividCaptureHooks.Release(observer);
                camera.targetTexture = previousTarget;
                RenderTexture.active = previousActive;
                ShaderUtil.allowAsyncCompilation = previousAsync;
                CoreUtils.Destroy(pixels);
                if (target != null)
                    RenderTexture.ReleaseTemporary(target);
                rig.environment = previousEnvironment;
                rig.Apply();
                cameraData.ResetPostProcessingHistory();
            }
            Debug.Log($"Material LookDev exported to {path}", rig);
            return path;
        }
    }
}
