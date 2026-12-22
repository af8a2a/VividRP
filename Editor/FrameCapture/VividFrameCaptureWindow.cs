using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.FrameCapture
{
    /// <summary>Tools > VividRP > Frame Capture: per-pass capture for the web Frame Debugger viewer.</summary>
    internal sealed class VividFrameCaptureWindow : EditorWindow
    {
        private const string PrefPrefix = "VividRP.FrameCapture.";

        private VividFrameCapture.CameraInfo[] m_Cameras = Array.Empty<VividFrameCapture.CameraInfo>();
        private string[] m_CameraLabels = Array.Empty<string>();
        private int m_CameraIndex;
        private string m_OutputDirectory = string.Empty;
        private int m_MaxSize = 1280;
        private int m_TimingFrames = 16;
        private string m_Title = string.Empty;
        private string m_Description = string.Empty;
        private string m_LastError;
        private Vector2 m_Scroll;

        [MenuItem("Tools/VividRP/Frame Capture")]
        private static void Open()
        {
            var window = GetWindow<VividFrameCaptureWindow>();
            window.titleContent = new GUIContent("Frame Capture");
            window.minSize = new Vector2(380f, 360f);
            window.Show();
        }

        private void OnEnable()
        {
            m_MaxSize = EditorPrefs.GetInt(PrefPrefix + "MaxSize", 1280);
            m_TimingFrames = EditorPrefs.GetInt(PrefPrefix + "TimingFrames", 16);
            RefreshCameras();
        }

        private void OnInspectorUpdate()
        {
            if (VividFrameCapture.IsRunning)
                Repaint();
        }

        private void RefreshCameras()
        {
            try
            {
                m_Cameras = VividFrameCapture.ListCameras();
            }
            catch (Exception exception)
            {
                m_Cameras = Array.Empty<VividFrameCapture.CameraInfo>();
                m_LastError = exception.Message;
            }

            m_CameraLabels = new string[m_Cameras.Length];
            for (var i = 0; i < m_Cameras.Length; i++)
            {
                var camera = m_Cameras[i];
                var label = camera.name;
                if (camera.main) label += " (Main Camera)";
                if (!camera.enabled) label += " [disabled]";
                m_CameraLabels[i] = label.Replace('/', '\u2215');
            }

            m_CameraIndex = Mathf.Clamp(m_CameraIndex, 0, Math.Max(0, m_Cameras.Length - 1));
        }

        private void OnGUI()
        {
            m_Scroll = EditorGUILayout.BeginScrollView(m_Scroll);
            var running = VividFrameCapture.IsRunning;

            EditorGUILayout.HelpBox(
                "Captures every render graph pass of the next frame of the selected camera: pass list, resources and a PNG " +
                "snapshot of each written 2D texture. Output is a 'vivid-frame-capture' folder for the web Frame Debugger.",
                MessageType.None);

            using (new EditorGUI.DisabledScope(running))
            {
                EditorGUILayout.BeginHorizontal();
                if (m_Cameras.Length == 0)
                    EditorGUILayout.LabelField("Camera", "No Game or Scene View camera found");
                else
                    m_CameraIndex = EditorGUILayout.Popup("Camera", m_CameraIndex, m_CameraLabels);
                if (GUILayout.Button("Refresh", GUILayout.Width(64f)))
                    RefreshCameras();
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.BeginHorizontal();
                m_OutputDirectory = EditorGUILayout.TextField(
                    new GUIContent("Output Folder", "Empty = <project>/FrameCaptures/<yyyyMMdd-HHmmss>"), m_OutputDirectory);
                if (GUILayout.Button("...", GUILayout.Width(28f)))
                {
                    var picked = EditorUtility.SaveFolderPanel("Frame Capture Output", m_OutputDirectory, string.Empty);
                    if (!string.IsNullOrEmpty(picked))
                        m_OutputDirectory = picked;
                }

                EditorGUILayout.EndHorizontal();

                m_MaxSize = EditorGUILayout.IntSlider(
                    new GUIContent("Max Snapshot Size", "Longest side of each PNG; larger textures are point-downsampled."),
                    m_MaxSize, 128, 4096);
                m_TimingFrames = EditorGUILayout.IntSlider(
                    new GUIContent("GPU Timing Frames", "Frames sampled after the capture for per-pass GPU time (0 = off)."),
                    m_TimingFrames, 0, 128);
                m_Title = EditorGUILayout.TextField("Title", m_Title);
                EditorGUILayout.LabelField("Description");
                m_Description = EditorGUILayout.TextArea(m_Description, GUILayout.MinHeight(40f));
            }

            EditorGUILayout.Space();
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(running || m_Cameras.Length == 0))
            {
                if (GUILayout.Button("Capture", GUILayout.Height(28f)))
                    StartCapture();
            }

            using (new EditorGUI.DisabledScope(!running))
            {
                if (GUILayout.Button("Cancel", GUILayout.Height(28f), GUILayout.Width(80f)))
                    VividFrameCapture.Cancel();
            }

            EditorGUILayout.EndHorizontal();

            DrawStatus();
            EditorGUILayout.EndScrollView();
        }

        private void StartCapture()
        {
            m_LastError = null;
            EditorPrefs.SetInt(PrefPrefix + "MaxSize", m_MaxSize);
            EditorPrefs.SetInt(PrefPrefix + "TimingFrames", m_TimingFrames);
            try
            {
                var camera = VividFrameCapture.FindCamera(m_Cameras[m_CameraIndex].id);
                VividFrameCapture.Capture(camera, new VividFrameCapture.Settings
                {
                    OutputDirectory = string.IsNullOrWhiteSpace(m_OutputDirectory) ? null : m_OutputDirectory,
                    MaxSize = m_MaxSize,
                    TimingFrames = m_TimingFrames,
                    Title = m_Title,
                    Description = m_Description
                }, _ => Repaint());
            }
            catch (Exception exception)
            {
                m_LastError = exception.Message;
            }
        }

        private void DrawStatus()
        {
            if (!string.IsNullOrEmpty(m_LastError))
                EditorGUILayout.HelpBox(m_LastError, MessageType.Error);

            var status = VividFrameCapture.Status;
            if (status == null || status.state == "idle")
                return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Status", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("State", status.state);
            if (!string.IsNullOrEmpty(status.camera))
                EditorGUILayout.LabelField("Camera", status.camera);
            EditorGUILayout.LabelField("Passes", status.passes.ToString());
            EditorGUILayout.LabelField("Snapshots", $"{status.snapshotsWritten} / {status.snapshotsScheduled} written");
            if (status.pendingReadbacks > 0)
                EditorGUILayout.LabelField("Pending Readbacks", status.pendingReadbacks.ToString());
            if (status.timingFramesObserved > 0 || status.gpuTimedPasses > 0)
                EditorGUILayout.LabelField("GPU Timing", $"{status.timingFramesObserved} frames, {status.gpuTimedPasses} passes timed");
            if (status.warnings > 0)
                EditorGUILayout.LabelField("Warnings", $"{status.warnings} (see pass notes)");
            if (!string.IsNullOrEmpty(status.error))
                EditorGUILayout.HelpBox(status.error, status.success ? MessageType.Info : MessageType.Warning);

            if (!string.IsNullOrEmpty(status.outputDirectory))
            {
                EditorGUILayout.SelectableLabel(status.outputDirectory, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight));
                using (new EditorGUI.DisabledScope(!Directory.Exists(status.outputDirectory)))
                {
                    if (GUILayout.Button("Show in Explorer"))
                        EditorUtility.RevealInFinder(Path.Combine(status.outputDirectory, "capture.json"));
                }
            }
        }
    }
}
