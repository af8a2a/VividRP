using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Unity.Collections;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.SceneManagement;
using VividRP.Runtime;

namespace VividRP.Editor.FrameCapture
{
    /// <summary>
    /// Per-pass frame capture for the VividRP render graph. Arms an editor-only recorder on
    /// <see cref="PassRecorder"/>, adds a copy + AsyncGPUReadback pass after every pass that writes a
    /// 2D texture in the next frame of the chosen camera, and writes a "vivid-frame-capture" v1
    /// folder (capture.json + textures/*.png). Does not use Unity's Frame Debugger.
    /// One API for the window, scripts and the Unity CLI command.
    /// </summary>
    public static class VividFrameCapture
    {
        public const string SceneViewCameraId = "sceneview";
        private const string LastResultKey = "VividRP.FrameCapture.LastResult";
        private const string ShaderPath = "/Editor/FrameCapture/VividFrameCaptureCopy.compute";

        public sealed class Settings
        {
            /// <summary>Output folder; null or empty uses &lt;project&gt;/FrameCaptures/&lt;yyyyMMdd-HHmmss&gt;. Relative paths are project-relative.</summary>
            public string OutputDirectory;
            /// <summary>Snapshots are point-downsampled so their longest side is at most this many pixels.</summary>
            public int MaxSize = 1280;
            public string Title;
            public string Description;
            /// <summary>Frames sampled after the capture frame for per-pass GPU time; 0 disables timing.</summary>
            public int TimingFrames = 16;
            public float TimeoutSeconds = 120f;
        }

        [Serializable]
        public sealed class Request
        {
            public string action = "status", cameraId, outputDirectory, title, description;
            public int maxSize = 1280, timingFrames = 16;
            public float timeoutSeconds = 120f;
        }

        [Serializable]
        public sealed class Result
        {
            public int schemaVersion = 1;
            public bool success = true;
            public string error, state, outputDirectory, captureJson, camera;
            public int passes, snapshotsScheduled, snapshotsWritten, pendingReadbacks;
            public int timingFramesObserved, gpuTimedPasses, warnings;
            public CameraInfo[] cameras;
        }

        [Serializable]
        public sealed class CameraInfo
        {
            public string id, name, type, scene;
            public bool enabled, main;
        }

        private static Job s_Active;

        public static bool IsRunning => s_Active != null;

        /// <summary>State of the running capture, or the last finished one in this Editor session.</summary>
        public static Result Status
        {
            get
            {
                if (s_Active != null)
                    return s_Active.Snapshot();
                var json = SessionState.GetString(LastResultKey, string.Empty);
                return string.IsNullOrEmpty(json) ? new Result { state = "idle" } : JsonUtility.FromJson<Result>(json);
            }
        }

        /// <summary>
        /// Arms a capture of the next VividRP frame rendered by <paramref name="camera"/>.
        /// Returns immediately; <paramref name="completed"/> runs on the main thread when the folder is written,
        /// or when the capture fails or is cancelled.
        /// </summary>
        public static Result Capture(Camera camera, Settings settings = null, Action<Result> completed = null)
        {
            settings ??= new Settings();
            Validate(camera, settings);
            var job = new Job(camera, settings, CreateOutputDirectory(settings.OutputDirectory), completed);
            s_Active = job;
            try
            {
                job.Start();
            }
            catch
            {
                job.Stop("failed", "Failed to start frame capture.");
                throw;
            }

            return job.Snapshot();
        }

        public static void Cancel()
        {
            s_Active?.Stop("cancelled", "Cancelled.");
        }

        /// <summary>JSON entry point for the Unity CLI: actions cameras, capture, status, cancel.</summary>
        public static string Execute(string requestJson)
        {
            try
            {
                var request = string.IsNullOrWhiteSpace(requestJson)
                    ? new Request()
                    : JsonUtility.FromJson<Request>(requestJson);
                if (request == null)
                    throw new ArgumentException("Request JSON is required.");

                switch (request.action)
                {
                    case "cameras":
                        return JsonUtility.ToJson(new Result { state = "complete", cameras = ListCameras() });
                    case "status":
                        return JsonUtility.ToJson(Status);
                    case "cancel":
                        Cancel();
                        return JsonUtility.ToJson(Status);
                    case "capture":
                        var camera = FindCamera(request.cameraId);
                        var result = Capture(camera, new Settings
                        {
                            OutputDirectory = request.outputDirectory,
                            MaxSize = request.maxSize,
                            Title = request.title,
                            Description = request.description,
                            TimingFrames = request.timingFrames,
                            TimeoutSeconds = request.timeoutSeconds
                        });
                        return JsonUtility.ToJson(result);
                    default:
                        throw new ArgumentException("Unknown action. Use cameras, capture, status or cancel.");
                }
            }
            catch (Exception exception)
            {
                return JsonUtility.ToJson(new Result { success = false, state = "failed", error = exception.Message });
            }
        }

        public static CameraInfo[] ListCameras()
        {
            var list = new List<CameraInfo>();
            var main = Camera.main;
            foreach (var camera in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include))
            {
                if (camera.cameraType != CameraType.Game)
                    continue;
                list.Add(new CameraInfo
                {
                    id = CameraId(camera), name = camera.name, type = camera.cameraType.ToString(),
                    scene = camera.gameObject.scene.path, enabled = camera.isActiveAndEnabled, main = camera == main
                });
            }

            list.Sort((a, b) => a.main != b.main ? (a.main ? -1 : 1) : string.CompareOrdinal(a.name, b.name));
            var sceneView = SceneView.lastActiveSceneView;
            if (sceneView != null && sceneView.camera != null)
            {
                list.Add(new CameraInfo
                {
                    id = SceneViewCameraId, name = "Scene View", type = CameraType.SceneView.ToString(),
                    scene = SceneManager.GetActiveScene().path, enabled = true
                });
            }

            return list.ToArray();
        }

        /// <summary>Resolves a camera id from <see cref="ListCameras"/>; null/empty selects Camera.main.</summary>
        public static Camera FindCamera(string id)
        {
            Camera camera;
            if (string.IsNullOrEmpty(id))
                camera = Camera.main;
            else if (id == SceneViewCameraId)
                camera = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.camera : null;
            else
            {
#if UNITY_6000_5_OR_NEWER
                camera = EditorUtility.EntityIdToObject(EntityId.FromULong(ulong.Parse(id, CultureInfo.InvariantCulture))) as Camera;
#else
                camera = EditorUtility.InstanceIDToObject(int.Parse(id, CultureInfo.InvariantCulture)) as Camera;
#endif
            }

            if (camera == null)
                throw new ArgumentException(string.IsNullOrEmpty(id)
                    ? "No camera tagged MainCamera; pass a cameraId from the 'cameras' action."
                    : "cameraId does not identify a camera.");
            return camera;
        }

        public static string CameraId(Camera camera)
        {
            if (camera == null)
                return null;
            if (camera.cameraType == CameraType.SceneView)
                return SceneViewCameraId;
#if UNITY_6000_5_OR_NEWER
            return EntityId.ToULong(camera.GetEntityId()).ToString(CultureInfo.InvariantCulture);
#else
            return camera.GetInstanceID().ToString(CultureInfo.InvariantCulture);
#endif
        }

        public static string DefaultOutputDirectory()
        {
            return Path.Combine(ProjectRoot(), "FrameCaptures", DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        }

        private static string ProjectRoot() => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        private static void Validate(Camera camera, Settings settings)
        {
            if (s_Active != null)
                throw new InvalidOperationException("A frame capture is already running.");
            if (PassRecorder.IsFrameCaptureRecorderActive)
                throw new InvalidOperationException("Another frame capture recorder owns the render graph hook.");
            if (camera == null)
                throw new ArgumentNullException(nameof(camera));
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView)
                throw new ArgumentException("Select a Game or Scene View camera.");
            if (!(GraphicsSettings.currentRenderPipeline is VividRenderPipelineAsset))
                throw new InvalidOperationException("The active render pipeline is not VividRP.");
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("Wait for compilation/import to finish.");
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                throw new NotSupportedException("Compute shaders and async GPU readback are required.");
            if (settings.MaxSize < 16 || settings.MaxSize > 16384)
                throw new ArgumentException("MaxSize must be within 16-16384.");
            if (settings.TimingFrames < 0 || settings.TimingFrames > 1024)
                throw new ArgumentException("TimingFrames must be within 0-1024.");
            if (!float.IsFinite(settings.TimeoutSeconds) || settings.TimeoutSeconds < 5f || settings.TimeoutSeconds > 3600f)
                throw new ArgumentException("TimeoutSeconds must be within 5-3600.");
        }

        private static string CreateOutputDirectory(string requested)
        {
            var folder = string.IsNullOrWhiteSpace(requested) ? DefaultOutputDirectory() : requested;
            if (!Path.IsPathRooted(folder))
                folder = Path.Combine(ProjectRoot(), folder);
            folder = Path.GetFullPath(folder);
            if (File.Exists(Path.Combine(folder, "capture.json")))
            {
                var suffix = 1;
                while (Directory.Exists(folder + "-" + suffix))
                    suffix++;
                folder = folder + "-" + suffix;
            }

            Directory.CreateDirectory(Path.Combine(folder, "textures"));
            return folder;
        }

        private sealed class SnapshotWork
        {
            internal FrameCaptureSnapshot Snapshot;
            internal FrameCapturePass Pass;
            internal FrameCaptureFormatTraits Traits;
            internal string ResourceName;
            internal string FileName;
            internal int Width;
            internal int Height;
            internal bool HalfPrecision;
            internal bool Submitted;
            internal bool Done;
        }

        private sealed class CopyPassData
        {
            internal Job Job;
            internal SnapshotWork Work;
            internal TextureHandle Source;
            internal bool SourceIsDepth;
            internal RenderTexture Destination;
            internal ComputeShader Shader;
            internal int Kernel;
            internal int SourceId;
            internal int Slice;
            internal int[] Size;
            internal TextureFormat ReadbackFormat;
            internal Action<AsyncGPUReadbackRequest> Callback;
        }

        private sealed class PassTiming
        {
            internal string Marker;
            internal FrameCapturePass Pass;
            internal ProfilerRecorder Recorder;
            internal long Nanoseconds;
            internal int Samples;
        }

        private static readonly BaseRenderFunc<CopyPassData, UnsafeGraphContext> s_CopyRenderFunc = ExecuteCopy;
        private static readonly int s_CaptureSizeId = Shader.PropertyToID("_CaptureSize");
        private static readonly int s_CaptureSliceId = Shader.PropertyToID("_CaptureSlice");
        private static readonly int s_CaptureDestinationId = Shader.PropertyToID("_CaptureDestination");
        private static readonly int s_SourceFloatId = Shader.PropertyToID("_CaptureSourceFloat");
        private static readonly int s_SourceFloatArrayId = Shader.PropertyToID("_CaptureSourceFloatArray");
        private static readonly int s_SourceDepthId = Shader.PropertyToID("_CaptureSourceDepth");
        private static readonly int s_SourceDepthArrayId = Shader.PropertyToID("_CaptureSourceDepthArray");
        private static readonly int s_SourceUIntId = Shader.PropertyToID("_CaptureSourceUInt");
        private static readonly int s_SourceSIntId = Shader.PropertyToID("_CaptureSourceSInt");

        private static void ExecuteCopy(CopyPassData data, UnsafeGraphContext context)
        {
            var job = data.Job;
            if (job == null || job.IsStopped)
                return;

            var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            cmd.SetComputeIntParams(data.Shader, s_CaptureSizeId, data.Size);
            cmd.SetComputeIntParam(data.Shader, s_CaptureSliceId, data.Slice);
            if (data.SourceIsDepth)
                context.cmd.SetComputeTextureParam(data.Shader, data.Kernel, data.SourceId, data.Source, 0, RenderTextureSubElement.Depth);
            else
                context.cmd.SetComputeTextureParam(data.Shader, data.Kernel, data.SourceId, data.Source);
            cmd.SetComputeTextureParam(data.Shader, data.Kernel, s_CaptureDestinationId, data.Destination);
            cmd.DispatchCompute(data.Shader, data.Kernel, (data.Size[2] + 7) / 8, (data.Size[3] + 7) / 8, 1);
            // The readback copies the staging texture at this point of the GPU timeline,
            // so later snapshots of the same size can reuse the staging texture.
            cmd.RequestAsyncReadback(data.Destination, 0, data.ReadbackFormat, data.Callback);
            data.Work.Submitted = true;
            job.OnCopySubmitted();
        }

        private sealed class Job : IVividFrameCaptureRecorder
        {
            private enum Phase { Waiting, Recording, Executing, Finished }

            private readonly Camera m_Camera;
            private readonly Settings m_Settings;
            private readonly string m_Folder;
            private readonly Action<Result> m_OnCompleted;
            private readonly double m_Started;
            private readonly FrameCaptureDocument m_Document = new FrameCaptureDocument();
            private readonly Dictionary<object, FrameCaptureResource> m_Resources = new Dictionary<object, FrameCaptureResource>();
            private readonly HashSet<FrameCaptureResource> m_ResolvedTextures = new HashSet<FrameCaptureResource>();
            private readonly List<Type> m_PassTypes = new List<Type>();
            private readonly List<SnapshotWork> m_Snapshots = new List<SnapshotWork>();
            private readonly Dictionary<long, RenderTexture> m_Staging = new Dictionary<long, RenderTexture>();
            private readonly HashSet<string> m_UsedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, string> m_WrittenByHash = new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly List<PassTiming> m_Timings = new List<PassTiming>();
            private readonly EditorApplication.CallbackFunction m_Update;
            private readonly AssemblyReloadEvents.AssemblyReloadCallback m_Reload;
            private readonly Action m_Quit;
            private readonly Action<PlayModeStateChange> m_PlayMode;
            private readonly Action<ScriptableRenderContext, Camera> m_EndCamera;
            private readonly HashSet<RenderGraphTexture> m_PassSnapshotTextures = new HashSet<RenderGraphTexture>();

            private ComputeShader m_Shader;
            private int m_KernelFloat, m_KernelFloatArray, m_KernelDepth, m_KernelDepthArray, m_KernelUInt, m_KernelSInt;
            private Phase m_Phase = Phase.Waiting;
            private bool m_Stopped, m_Acquired, m_GraphEnded, m_TimingActive, m_TimingDone;
            private int m_Submitted, m_Completed, m_Written, m_Warnings, m_TextureCount, m_BufferCount, m_ListCount, m_AsCount;
            private int m_TimingObservations, m_TimingSkipped, m_LastTimingFrame = -1;
            private string m_Error;
            private Result m_FinalResult;

            internal Job(Camera camera, Settings settings, string folder, Action<Result> completed)
            {
                m_Camera = camera;
                m_Settings = settings;
                m_Folder = folder;
                m_OnCompleted = completed;
                m_Started = EditorApplication.timeSinceStartup;
                m_Update = Update;
                m_Reload = () => Stop("cancelled", "Assembly reload.");
                m_Quit = () => Stop("cancelled", "Editor quitting.");
                m_PlayMode = _ => Stop("cancelled", "Play mode changed.");
                m_EndCamera = EndCamera;
            }

            internal bool IsStopped => m_Stopped;

            internal void Start()
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(VividFrameCapture).Assembly);
                if (package == null)
                    throw new InvalidOperationException("VividRP package info is unavailable.");
                m_Shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(package.assetPath + ShaderPath);
                if (m_Shader == null)
                    throw new InvalidOperationException("Frame capture copy shader is not imported: " + package.assetPath + ShaderPath);
                m_KernelFloat = m_Shader.FindKernel("CopyFloat");
                m_KernelFloatArray = m_Shader.FindKernel("CopyFloatArray");
                m_KernelDepth = m_Shader.FindKernel("CopyDepth");
                m_KernelDepthArray = m_Shader.FindKernel("CopyDepthArray");
                m_KernelUInt = m_Shader.FindKernel("CopyUInt");
                m_KernelSInt = m_Shader.FindKernel("CopySInt");

                m_Document.Title = string.IsNullOrWhiteSpace(m_Settings.Title) ? null : m_Settings.Title.Trim();
                m_Document.Description = string.IsNullOrWhiteSpace(m_Settings.Description) ? null : m_Settings.Description.Trim();
                m_Document.Source.PipelineVersion = package.version;
                m_Document.Source.UnityVersion = Application.unityVersion;
                m_Document.Source.GraphicsApi = SystemInfo.graphicsDeviceType.ToString();

                if (!PassRecorder.TryAcquireFrameCaptureRecorder(this))
                    throw new InvalidOperationException("Another frame capture recorder owns the render graph hook.");
                m_Acquired = true;
                EditorApplication.update += m_Update;
                AssemblyReloadEvents.beforeAssemblyReload += m_Reload;
                EditorApplication.quitting += m_Quit;
                EditorApplication.playModeStateChanged += m_PlayMode;
                RequestFrame();
            }

            internal Result Snapshot()
            {
                if (m_FinalResult != null)
                    return m_FinalResult;
                return new Result
                {
                    success = m_Error == null,
                    error = m_Error,
                    state = m_Phase switch
                    {
                        Phase.Waiting => "waiting",
                        Phase.Recording => "recording",
                        Phase.Executing => m_Completed < m_Snapshots.Count ? "readback" : (m_TimingDone ? "writing" : "timing"),
                        _ => "finished"
                    },
                    outputDirectory = m_Folder,
                    camera = m_Camera != null ? m_Camera.name : null,
                    passes = m_Document.Passes.Count,
                    snapshotsScheduled = m_Snapshots.Count,
                    snapshotsWritten = m_Written,
                    pendingReadbacks = m_Submitted - m_Completed,
                    timingFramesObserved = m_TimingObservations,
                    warnings = m_Warnings
                };
            }

            // ---- IVividFrameCaptureRecorder (called from PassRecorder.RecordRenderGraph) ----

            public bool BeginGraph(UnityEngine.Rendering.RenderGraphModule.RenderGraph renderGraph, ContextContainer frameData, RenderGraphData graphAsset)
            {
                if (m_Stopped || m_Phase != Phase.Waiting || !frameData.Contains<VividCameraData>())
                    return false;
                var cameraData = frameData.Get<VividCameraData>();
                if (cameraData.camera != m_Camera)
                    return false;

                m_Phase = Phase.Recording;
                var source = m_Document.Source;
                source.Camera = m_Camera.name;
                source.Width = cameraData.pixelWidth > 0 ? cameraData.pixelWidth : m_Camera.pixelWidth;
                source.Height = cameraData.pixelHeight > 0 ? cameraData.pixelHeight : m_Camera.pixelHeight;
                var scene = m_Camera.gameObject.scene;
                source.Scene = scene.IsValid() && !string.IsNullOrEmpty(scene.name) ? scene.name : SceneManager.GetActiveScene().name;
                if (graphAsset != null)
                {
                    var path = AssetDatabase.GetAssetPath(graphAsset);
                    source.Graph = string.IsNullOrEmpty(path) ? graphAsset.name : Path.GetFileNameWithoutExtension(path);
                }

                m_Document.CapturedAt = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
                return true;
            }

            public void PassRecorded(in VividFrameCapturePassEvent passEvent)
            {
                if (m_Stopped || m_Phase != Phase.Recording)
                    return;

                var pass = passEvent.Pass;
                var info = new FrameCapturePass
                {
                    Index = passEvent.PassIndex,
                    Name = ResolvePassName(passEvent),
                    Type = ResolvePassType(pass),
                    Active = passEvent.Active,
                    PassType = pass?.GetType().Name
                };
                if (passEvent.AsyncCompute)
                    info.AsyncCompute = true;
                m_Document.Passes.Add(info);
                m_PassTypes.Add(pass?.GetType());
                m_PassMarkers.Add(passEvent.RecordMarkerName);

                var resources = passEvent.Resources;
                if (resources == null)
                    return;

                var transientCount = 0;
                CollectAccess(info, resources.Textures, passEvent, ref transientCount);
                CollectAccess(info, resources.Buffers, passEvent, ref transientCount);
                CollectAccess(info, resources.RenderLists, passEvent, ref transientCount);
                CollectAccess(info, resources.AccelerationStructures, passEvent, ref transientCount);
                if (transientCount == 1)
                    info.AddNote("1 pass-local transient resource not snapshotted.");
                else if (transientCount > 1)
                    info.AddNote($"{transientCount} pass-local transient resources not snapshotted.");

                if (!passEvent.Active)
                    return;

                if (pass is IRenderGraphRecordingPass)
                    info.AddNote("Records nested render graph passes; GPU time is not attributed to this node.");

                m_PassSnapshotTextures.Clear();
                foreach (var entry in resources.Textures)
                {
                    if (entry?.Texture == null || (entry.Access & AccessFlags.Write) == 0)
                        continue;
                    try
                    {
                        ScheduleSnapshot(passEvent, info, entry);
                    }
                    catch (Exception exception)
                    {
                        m_Warnings++;
                        info.AddNote($"Snapshot of '{ResourceName(entry)}' was not scheduled: {exception.Message}");
                    }
                }
            }

            public void EndGraph(UnityEngine.Rendering.RenderGraphModule.RenderGraph renderGraph)
            {
                if (m_Stopped || m_Phase != Phase.Recording)
                    return;
                m_GraphEnded = true;
                m_Phase = Phase.Executing;
                StartTiming();
            }

            // ---- Recording helpers ----

            private static string ResolvePassName(in VividFrameCapturePassEvent passEvent)
            {
                var authored = passEvent.PassDefinition?.PassName;
                if (!string.IsNullOrWhiteSpace(authored))
                    return authored;
                if (!string.IsNullOrWhiteSpace(passEvent.DisplayName))
                    return passEvent.DisplayName;
                return passEvent.Pass?.GetType().Name ?? "Pass " + passEvent.PassIndex;
            }

            private static string ResolvePassType(IRenderPass pass)
            {
                if (pass is IRenderGraphRecordingPass) return FrameCapturePassType.Graph;
                if (pass is ComputePass) return FrameCapturePassType.Compute;
                if (pass is RasterPass) return FrameCapturePassType.Raster;
                return FrameCapturePassType.Unsafe;
            }

            private static string ResourceName(PassResourceEntry entry)
            {
                string name = null;
                switch (entry.ResourceType)
                {
                    case PassResourceType.Texture: name = entry.Texture?.desc?.Name; break;
                    case PassResourceType.Buffer: name = entry.Buffer?.desc?.Name; break;
                }

                return string.IsNullOrWhiteSpace(name) ? entry.Name : name;
            }

            private void CollectAccess(FrameCapturePass info, PassResourceEntry[] entries, in VividFrameCapturePassEvent passEvent, ref int transientCount)
            {
                if (entries == null)
                    return;
                foreach (var entry in entries)
                {
                    if (entry?.Descriptor == null)
                        continue;
                    var resource = GetOrAddResource(entry);
                    try
                    {
                        if (entry.ResourceType == PassResourceType.Texture)
                            ResolveTexture(resource, entry, passEvent);
                        else if (entry.ResourceType == PassResourceType.Buffer)
                            ResolveBuffer(resource, entry, passEvent);
                    }
                    catch (Exception)
                    {
                        // Keep the descriptor values; the render graph could not describe this handle.
                    }

                    if ((entry.Access & AccessFlags.Read) != 0 && !info.Reads.Contains(resource.Id))
                        info.Reads.Add(resource.Id);
                    if ((entry.Access & AccessFlags.Write) != 0 && !info.Writes.Contains(resource.Id))
                        info.Writes.Add(resource.Id);
                    if (entry.IsTransient && passEvent.Active)
                        transientCount++;
                }
            }

            private FrameCaptureResource GetOrAddResource(PassResourceEntry entry)
            {
                if (m_Resources.TryGetValue(entry.Descriptor, out var resource))
                    return resource;

                resource = new FrameCaptureResource { Name = ResourceName(entry) };
                switch (entry.ResourceType)
                {
                    case PassResourceType.Texture:
                        resource.Id = "tex" + m_TextureCount++;
                        resource.Kind = FrameCaptureResourceKind.Texture;
                        var desc = entry.Texture.desc;
                        if (desc != null)
                        {
                            resource.Width = desc.Width;
                            resource.Height = desc.Height;
                            resource.Dimension = desc.Dimension.ToString();
                            if (desc.Dimension == TextureDimension.Tex2DArray || desc.Dimension == TextureDimension.Tex3D)
                                resource.Depth = desc.Slices;
                            resource.Format = desc.ColorFormat != GraphicsFormat.None
                                ? desc.ColorFormat.ToString()
                                : DepthFormatName(desc.DepthBufferBits);
                            resource.MsaaSamples = (int)desc.MsaaSamples;
                        }

                        resource.Imported = PassRecorder.IsTextureImportedForFrameCapture(entry.Texture);
                        break;
                    case PassResourceType.Buffer:
                        resource.Id = "buf" + m_BufferCount++;
                        resource.Kind = FrameCaptureResourceKind.Buffer;
                        if (entry.Buffer.desc != null)
                        {
                            resource.Count = entry.Buffer.desc.Count;
                            resource.Stride = entry.Buffer.desc.Stride;
                        }

                        resource.Imported = PassRecorder.IsBufferImportedForFrameCapture(entry.Buffer);
                        break;
                    case PassResourceType.RenderList:
                        resource.Id = "list" + m_ListCount++;
                        resource.Kind = FrameCaptureResourceKind.RenderList;
                        break;
                    default:
                        resource.Id = "as" + m_AsCount++;
                        resource.Kind = FrameCaptureResourceKind.AccelerationStructure;
                        break;
                }

                m_Resources.Add(entry.Descriptor, resource);
                m_Document.Resources.Add(resource);
                return resource;
            }

            private static string DepthFormatName(DepthBits bits)
            {
                switch (bits)
                {
                    case DepthBits.None: return null;
                    case DepthBits.Depth16: return GraphicsFormat.D16_UNorm.ToString();
                    case DepthBits.Depth24: return GraphicsFormat.D24_UNorm_S8_UInt.ToString();
                    default: return GraphicsFormat.D32_SFloat_S8_UInt.ToString();
                }
            }

            private static bool TryGetTextureHandle(PassResourceEntry entry, in VividFrameCapturePassEvent passEvent, out TextureHandle handle)
            {
                handle = default;
                if (entry.IsTransient)
                    return false;
                var texture = entry.Texture;
                if (passEvent.TextureCache == null || !passEvent.TextureCache.TryGetValue(texture, out handle))
                    handle = texture.innerHandle;
                return handle.IsValid();
            }

            /// <summary>Replaces descriptor guesses with the render graph's actual texture properties once.</summary>
            private void ResolveTexture(FrameCaptureResource resource, PassResourceEntry entry, in VividFrameCapturePassEvent passEvent)
            {
                if (!passEvent.Active || m_ResolvedTextures.Contains(resource) || passEvent.RenderGraph == null)
                    return;
                if (!TryGetTextureHandle(entry, passEvent, out var handle))
                    return;
                if (PassRecorder.TryGetImportedRTHandleForFrameCapture(entry.Texture, out var rtHandle)
                    && rtHandle.rt == null && rtHandle.externalTexture == null)
                    return; // Built-in target: size/format are not queryable.

                var info = passEvent.RenderGraph.GetRenderTargetInfo(handle);
                if (info.width <= 0 || info.height <= 0)
                    return;
                var desc = passEvent.RenderGraph.GetTextureDesc(handle);
                var dimension = rtHandle?.rt != null ? rtHandle.rt.dimension : desc.dimension;
                resource.Width = info.width;
                resource.Height = info.height;
                resource.Dimension = dimension.ToString();
                resource.Depth = dimension == TextureDimension.Tex2DArray || dimension == TextureDimension.Tex3D
                    ? Math.Max(1, info.volumeDepth)
                    : (int?)null;
                resource.Format = info.format.ToString();
                resource.MsaaSamples = Math.Max(1, info.msaaSamples);
                resource.MipCount = rtHandle?.rt != null
                    ? rtHandle.rt.mipmapCount
                    : desc.useMipMap ? 1 + (int)Math.Floor(Math.Log(Math.Max(info.width, info.height), 2.0)) : 1;
                m_ResolvedTextures.Add(resource);
            }

            private static void ResolveBuffer(FrameCaptureResource resource, PassResourceEntry entry, in VividFrameCapturePassEvent passEvent)
            {
                if (!passEvent.Active || passEvent.RenderGraph == null || entry.IsTransient)
                    return;
                var buffer = entry.Buffer;
                BufferHandle handle;
                if (passEvent.BufferCache == null || !passEvent.BufferCache.TryGetValue(buffer, out handle))
                    handle = buffer.innerHandle;
                if (!handle.IsValid())
                    return;
                var desc = passEvent.RenderGraph.GetBufferDesc(handle);
                if (desc.count > 0) resource.Count = desc.count;
                if (desc.stride > 0) resource.Stride = desc.stride;
            }

            private void ScheduleSnapshot(in VividFrameCapturePassEvent passEvent, FrameCapturePass info, PassResourceEntry entry)
            {
                var texture = entry.Texture;
                var resource = m_Resources[entry.Descriptor];
                var name = resource.Name;
                if (entry.IsTransient || !m_PassSnapshotTextures.Add(texture))
                    return;
                if (!TryGetTextureHandle(entry, passEvent, out var handle))
                {
                    info.AddNote($"'{name}' has no render graph handle after recording; not snapshotted.");
                    return;
                }

                if (PassRecorder.TryGetImportedRTHandleForFrameCapture(texture, out var rtHandle)
                    && rtHandle.rt == null && rtHandle.externalTexture == null)
                {
                    info.AddNote($"'{name}' is a built-in render target (e.g. back buffer) and cannot be read; not snapshotted.");
                    return;
                }

                var renderGraph = passEvent.RenderGraph;
                var rtInfo = renderGraph.GetRenderTargetInfo(handle);
                var desc = renderGraph.GetTextureDesc(handle);
                var dimension = rtHandle?.rt != null ? rtHandle.rt.dimension : desc.dimension;
                var format = rtInfo.format;
                if (rtInfo.width <= 0 || rtInfo.height <= 0 || format == GraphicsFormat.None)
                {
                    info.AddNote($"'{name}' has unknown size or format; not snapshotted.");
                    return;
                }

                if (dimension != TextureDimension.Tex2D && dimension != TextureDimension.Tex2DArray)
                {
                    info.AddNote($"'{name}' is {dimension}; only 2D textures are snapshotted.");
                    return;
                }

                if (rtInfo.msaaSamples > 1)
                {
                    info.AddNote($"'{name}' is multisampled ({rtInfo.msaaSamples}x); not snapshotted.");
                    return;
                }

                if (GraphicsFormatUtility.IsCompressedFormat(format))
                {
                    info.AddNote($"'{name}' uses compressed format {format}; not snapshotted.");
                    return;
                }

                var isDepth = GraphicsFormatUtility.IsDepthFormat(format);
                if (!isDepth && GraphicsFormatUtility.IsStencilFormat(format))
                {
                    info.AddNote($"'{name}' is stencil-only ({format}); not snapshotted.");
                    return;
                }

                var isUInt = !isDepth && GraphicsFormatUtility.IsUIntFormat(format);
                var isSInt = !isDepth && GraphicsFormatUtility.IsSIntFormat(format);
                var isArray = dimension == TextureDimension.Tex2DArray;
                if (isArray && (isUInt || isSInt))
                {
                    info.AddNote($"'{name}' is an integer texture array; not snapshotted.");
                    return;
                }

                int kernel, sourceId;
                if (isDepth) { kernel = isArray ? m_KernelDepthArray : m_KernelDepth; sourceId = isArray ? s_SourceDepthArrayId : s_SourceDepthId; }
                else if (isUInt) { kernel = m_KernelUInt; sourceId = s_SourceUIntId; }
                else if (isSInt) { kernel = m_KernelSInt; sourceId = s_SourceSIntId; }
                else { kernel = isArray ? m_KernelFloatArray : m_KernelFloat; sourceId = isArray ? s_SourceFloatArrayId : s_SourceFloatId; }

                var traits = BuildTraits(format, isDepth);
                var halfPrecision = UsesHalfStaging(format, isDepth, isUInt || isSInt);
                ComputeSnapshotSize(rtInfo.width, rtInfo.height, m_Settings.MaxSize, out var width, out var height);
                var staging = GetStaging(width, height, halfPrecision);

                var fileName = UniqueFileName(info.Index, info.Name, name);
                var snapshot = new FrameCaptureSnapshot
                {
                    Resource = resource.Id,
                    Width = width,
                    Height = height,
                    Channels = traits.Channels,
                    IsDepth = isDepth ? true : (bool?)null,
                    TopDown = true
                };
                info.Snapshots.Add(snapshot);
                var work = new SnapshotWork
                {
                    Snapshot = snapshot, Pass = info, Traits = traits, ResourceName = name, FileName = fileName,
                    Width = width, Height = height, HalfPrecision = halfPrecision
                };
                m_Snapshots.Add(work);
                if (isArray)
                    info.AddNote($"'{name}' snapshot shows slice 0 of {Math.Max(1, rtInfo.volumeDepth)}.");
                if (GraphicsFormatUtility.IsStencilFormat(format))
                    info.AddNote($"'{name}' snapshot contains depth only (stencil not captured).");
                if (width != rtInfo.width || height != rtInfo.height)
                    info.AddNote($"'{name}' snapshot is point-sampled from {rtInfo.width}x{rtInfo.height} to {width}x{height}.");

                using (var builder = renderGraph.AddUnsafePass<CopyPassData>("VividRP.FrameCapture/" + info.Name + "/" + name, out var data))
                {
                    builder.UseTexture(handle, AccessFlags.Read);
                    builder.AllowPassCulling(false);
                    data.Job = this;
                    data.Work = work;
                    data.Source = handle;
                    data.SourceIsDepth = isDepth;
                    data.Destination = staging;
                    data.Shader = m_Shader;
                    data.Kernel = kernel;
                    data.SourceId = sourceId;
                    data.Slice = 0;
                    data.Size = new[] { rtInfo.width, rtInfo.height, width, height };
                    data.ReadbackFormat = halfPrecision ? TextureFormat.RGBAHalf : TextureFormat.RGBAFloat;
                    data.Callback = request => OnReadback(request, work);
                    builder.SetRenderFunc(s_CopyRenderFunc);
                }
            }

            private static FrameCaptureFormatTraits BuildTraits(GraphicsFormat format, bool isDepth)
            {
                if (isDepth)
                    return new FrameCaptureFormatTraits { Channels = 1, IsDepth = true };
                var channels = (int)GraphicsFormatUtility.GetComponentCount(format);
                channels = Math.Max(1, Math.Min(4, channels));
                var packed = GraphicsFormatUtility.IsPackedFormat(format);
                var bits = packed ? 0 : (int)GraphicsFormatUtility.GetBlockSize(format) * 8 / channels;
                return new FrameCaptureFormatTraits
                {
                    Channels = channels,
                    IsSrgb = GraphicsFormatUtility.IsSRGBFormat(format),
                    IsUNorm8 = !packed && bits == 8 && GraphicsFormatUtility.IsUNormFormat(format) && !GraphicsFormatUtility.IsSRGBFormat(format),
                    IsFloat = GraphicsFormatUtility.IsHDRFormat(format) || GraphicsFormatUtility.IsFloatFormat(format)
                };
            }

            /// <summary>Half staging is exact for 8-bit, packed (10/11-bit) and half sources.</summary>
            private static bool UsesHalfStaging(GraphicsFormat format, bool isDepth, bool isInteger)
            {
                if (isDepth || isInteger)
                    return false;
                if (GraphicsFormatUtility.IsPackedFormat(format) || GraphicsFormatUtility.IsHalfFormat(format))
                    return true;
                var channels = Math.Max(1, (int)GraphicsFormatUtility.GetComponentCount(format));
                return (int)GraphicsFormatUtility.GetBlockSize(format) * 8 / channels <= 8;
            }

            internal static void ComputeSnapshotSize(int sourceWidth, int sourceHeight, int maxSize, out int width, out int height)
            {
                var longest = Math.Max(sourceWidth, sourceHeight);
                if (longest <= maxSize)
                {
                    width = sourceWidth;
                    height = sourceHeight;
                    return;
                }

                var scale = (double)maxSize / longest;
                width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
                height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
            }

            private RenderTexture GetStaging(int width, int height, bool half)
            {
                var key = ((long)width << 32) | ((long)height << 1) | (half ? 1L : 0L);
                if (m_Staging.TryGetValue(key, out var texture) && texture != null)
                    return texture;
                var format = half ? GraphicsFormat.R16G16B16A16_SFloat : GraphicsFormat.R32G32B32A32_SFloat;
                texture = new RenderTexture(new RenderTextureDescriptor(width, height, format, 0)
                {
                    enableRandomWrite = true, msaaSamples = 1, useMipMap = false, autoGenerateMips = false
                })
                {
                    name = "VividRP.FrameCapture.Staging", hideFlags = HideFlags.HideAndDontSave
                };
                texture.Create();
                m_Staging[key] = texture;
                return texture;
            }

            private string UniqueFileName(int passIndex, string passName, string resourceName)
            {
                var stem = passIndex.ToString("D3", CultureInfo.InvariantCulture) + "_" + Sanitize(passName) + "__" + Sanitize(resourceName);
                var file = stem + ".png";
                for (var i = 2; !m_UsedFileNames.Add(file); i++)
                    file = stem + "_" + i.ToString(CultureInfo.InvariantCulture) + ".png";
                return file;
            }

            private static string Sanitize(string value)
            {
                if (string.IsNullOrEmpty(value))
                    return "unnamed";
                var builder = new StringBuilder(Math.Min(value.Length, 48));
                foreach (var c in value)
                {
                    if (builder.Length >= 48) break;
                    builder.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-');
                }

                return builder.ToString();
            }

            // ---- GPU completion ----

            internal void OnCopySubmitted() => m_Submitted++;

            private void OnReadback(AsyncGPUReadbackRequest request, SnapshotWork work)
            {
                try
                {
                    if (m_Stopped)
                        return;
                    if (request.hasError)
                        throw new InvalidOperationException("GPU readback failed.");

                    var texels = work.Width * work.Height * 4;
                    var rgba = new float[texels];
                    if (work.HalfPrecision)
                    {
                        var data = request.GetData<ushort>();
                        if (data.Length < texels) throw new InvalidOperationException("Readback is smaller than expected.");
                        for (var i = 0; i < texels; i++)
                            rgba[i] = Mathf.HalfToFloat(data[i]);
                    }
                    else
                    {
                        var data = request.GetData<float>();
                        if (data.Length < texels) throw new InvalidOperationException("Readback is smaller than expected.");
                        NativeArray<float>.Copy(data, rgba, texels);
                    }

                    // The copy kernel reads texels in memory order. Render targets are stored top-down on
                    // platforms where UV (0,0) is the top-left (D3D, Vulkan, Metal) and bottom-up on OpenGL;
                    // the PNG is always written top-down.
                    if (!SystemInfo.graphicsUVStartsAtTop)
                        FrameCaptureEncoding.FlipRows(rgba, work.Width, work.Height);
                    FrameCaptureEncoding.ApplyMissingChannelDefaults(rgba, work.Traits.Channels);
                    var stats = FrameCaptureEncoding.ComputeStats(rgba);
                    var image = FrameCaptureEncoding.Encode(rgba, work.Traits, stats);
                    var png = image.Bits == 16
                        ? ImageConversion.EncodeArrayToPNG(image.Rgba16, GraphicsFormat.R16G16B16A16_UNorm, (uint)work.Width, (uint)work.Height)
                        : ImageConversion.EncodeArrayToPNG(image.Rgba8, GraphicsFormat.R8G8B8A8_UNorm, (uint)work.Width, (uint)work.Height);
                    if (png == null || png.Length == 0)
                        throw new InvalidOperationException("PNG encoding failed.");
                    string hash;
                    using (var sha = SHA256.Create())
                        hash = BitConverter.ToString(sha.ComputeHash(png));
                    if (!m_WrittenByHash.TryGetValue(hash, out var relativePath))
                    {
                        File.WriteAllBytes(Path.Combine(m_Folder, "textures", work.FileName), png);
                        relativePath = "textures/" + work.FileName;
                        m_WrittenByHash[hash] = relativePath;
                    }

                    var snapshot = work.Snapshot;
                    snapshot.Encoding = image.Encoding;
                    snapshot.Scale = image.Encoding == FrameCaptureEncodingName.Linear ? image.Scale : null;
                    snapshot.Bias = image.Encoding == FrameCaptureEncodingName.Linear ? image.Bias : null;
                    snapshot.Min = stats.Min;
                    snapshot.Max = stats.Max;
                    snapshot.Image = relativePath;
                    if (stats.NonFiniteTexels > 0)
                        work.Pass.AddNote($"'{work.ResourceName}' has {stats.NonFiniteTexels} snapshot texels with NaN/Inf (excluded from min/max).");
                    if (image.Encoding == FrameCaptureEncodingName.Rgbe && work.Traits.Channels == 4
                        && (stats.Min[3] != 1f || stats.Max[3] != 1f))
                        work.Pass.AddNote($"'{work.ResourceName}' alpha is not stored (RGBE).");
                    m_Written++;
                }
                catch (Exception exception)
                {
                    m_Warnings++;
                    work.Pass.AddNote($"Snapshot of '{work.ResourceName}' failed: {exception.Message}");
                }
                finally
                {
                    work.Done = true;
                    m_Completed++;
                }
            }

            // ---- GPU timing (after the capture frame, normal frames only) ----

            private void StartTiming()
            {
                if (m_Settings.TimingFrames <= 0 || !SystemInfo.supportsGpuRecorder)
                {
                    m_TimingDone = true;
                    return;
                }

                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                var markers = new List<KeyValuePair<string, FrameCapturePass>>();
                for (var i = 0; i < m_Document.Passes.Count; i++)
                {
                    var pass = m_Document.Passes[i];
                    if (!pass.Active || pass.Type == FrameCapturePassType.Graph)
                        continue;
                    var marker = m_PassMarkers.Count > i ? m_PassMarkers[i] : null;
                    if (string.IsNullOrEmpty(marker))
                        continue;
                    counts.TryGetValue(marker, out var count);
                    counts[marker] = count + 1;
                    markers.Add(new KeyValuePair<string, FrameCapturePass>(marker, pass));
                }

                foreach (var pair in markers)
                {
                    if (counts[pair.Key] != 1)
                        continue; // Shared marker: time cannot be attributed to one pass.
                    var recorder = new ProfilerRecorder(ProfilerCategory.Render, pair.Key, 1,
                        ProfilerRecorderOptions.WrapAroundWhenCapacityReached
                        | ProfilerRecorderOptions.SumAllSamplesInFrame
                        | ProfilerRecorderOptions.GpuRecorder);
                    recorder.Start();
                    m_Timings.Add(new PassTiming { Marker = pair.Key, Pass = pair.Value, Recorder = recorder });
                }

                if (m_Timings.Count == 0)
                {
                    m_TimingDone = true;
                    return;
                }

                m_TimingActive = true;
                RenderPipelineManager.endCameraRendering += m_EndCamera;
            }

            private readonly List<string> m_PassMarkers = new List<string>();

            private void EndCamera(ScriptableRenderContext context, Camera camera)
            {
                if (m_Stopped || !m_TimingActive || camera != m_Camera)
                    return;
                // Play mode can render the camera more than once per frame (e.g. extra views);
                // count one observation per frame there.
                var frame = Time.frameCount;
                if (Application.isPlaying && frame == m_LastTimingFrame)
                    return;
                m_LastTimingFrame = frame;
                // GPU profiler data arrives a few frames late; skip frames that may still
                // report the capture frame (which contains the extra copy passes).
                if (m_TimingSkipped < 4)
                {
                    m_TimingSkipped++;
                    return;
                }

                foreach (var timing in m_Timings)
                {
                    if (!timing.Recorder.Valid || timing.Recorder.Count == 0)
                        continue;
                    var sample = timing.Recorder.GetSample(0);
                    // Exactly one execution per frame keeps the value attributable to this camera.
                    if (sample.Count == 1 && sample.Value > 0)
                    {
                        timing.Nanoseconds += sample.Value;
                        timing.Samples++;
                    }
                }

                m_TimingObservations++;
                if (m_TimingObservations >= m_Settings.TimingFrames)
                    FinishTiming();
            }

            private void FinishTiming()
            {
                if (!m_TimingActive)
                    return;
                m_TimingActive = false;
                m_TimingDone = true;
                RenderPipelineManager.endCameraRendering -= m_EndCamera;
                var required = Math.Max(1, (m_Settings.TimingFrames + 1) / 2);
                foreach (var timing in m_Timings)
                {
                    if (timing.Samples >= required)
                        timing.Pass.GpuMs = Math.Round(timing.Nanoseconds / (double)timing.Samples / 1e6, 4);
                    timing.Recorder.Dispose();
                }

                m_Timings.Clear();
            }

            private void DisposeTiming()
            {
                if (m_TimingActive)
                    RenderPipelineManager.endCameraRendering -= m_EndCamera;
                m_TimingActive = false;
                foreach (var timing in m_Timings)
                    timing.Recorder.Dispose();
                m_Timings.Clear();
            }

            // ---- Editor loop ----

            private void Update()
            {
                if (m_Stopped)
                    return;

                if (m_Camera == null)
                {
                    Stop("failed", "The capture camera was destroyed.");
                    return;
                }

                if (m_Phase == Phase.Executing && m_GraphEnded && m_Completed >= m_Snapshots.Count && m_TimingDone)
                {
                    Finish();
                    return;
                }

                if (EditorApplication.timeSinceStartup - m_Started > m_Settings.TimeoutSeconds)
                {
                    if (m_Phase == Phase.Executing && m_Completed >= m_Snapshots.Count)
                    {
                        // Only timing is missing: keep the capture, leave unmeasured passes without gpuMs.
                        FinishTiming();
                        Finish();
                    }
                    else
                    {
                        Stop("failed", m_Phase == Phase.Waiting
                            ? "Timed out waiting for the camera to render a VividRP frame. Make sure its view (Game or Scene view) is visible."
                            : "Timed out waiting for snapshot readbacks; partial capture.json written.");
                    }

                    return;
                }

                RequestFrame();
            }

            private void RequestFrame()
            {
                EditorApplication.QueuePlayerLoopUpdate();
                if (m_Camera != null && m_Camera.cameraType == CameraType.SceneView)
                {
                    foreach (SceneView view in SceneView.sceneViews)
                    {
                        if (view != null && view.camera == m_Camera)
                            view.Repaint();
                    }

                    return;
                }

                foreach (var window in UnityEngine.Resources.FindObjectsOfTypeAll<EditorWindow>())
                {
                    if (window != null && window.GetType().Name == "GameView")
                        window.Repaint();
                }
            }

            private void Finish()
            {
                try
                {
                    WriteDocument();
                    Stop("complete", null);
                }
                catch (Exception exception)
                {
                    Stop("failed", "Writing capture.json failed: " + exception.Message);
                }
            }

            private void WriteDocument()
            {
                for (var i = 0; i < m_Document.Passes.Count; i++)
                {
                    var pass = m_Document.Passes[i];
                    pass.Group = ResolveGroup(i < m_PassTypes.Count ? m_PassTypes[i] : null);
                }

                foreach (var work in m_Snapshots)
                {
                    if (!work.Done)
                        work.Pass.AddNote($"Snapshot of '{work.ResourceName}' was not read back.");
                }

                File.WriteAllText(Path.Combine(m_Folder, "capture.json"), m_Document.ToJson(), new UTF8Encoding(false));
            }

            internal void Stop(string state, string error)
            {
                if (m_Stopped)
                    return;

                var partial = state == "failed" && m_GraphEnded;
                if (partial)
                {
                    try { WriteDocument(); }
                    catch (Exception exception) { error += " (" + exception.Message + ")"; }
                }

                m_Error = error;
                var result = Snapshot();
                m_Stopped = true;
                m_Phase = Phase.Finished;
                result.state = state;
                result.success = state == "complete";
                result.error = error;
                result.gpuTimedPasses = CountTimedPasses();
                result.captureJson = state == "complete" || partial ? Path.Combine(m_Folder, "capture.json") : null;
                m_FinalResult = result;

                if (m_Acquired)
                    PassRecorder.ReleaseFrameCaptureRecorder(this);
                m_Acquired = false;
                EditorApplication.update -= m_Update;
                AssemblyReloadEvents.beforeAssemblyReload -= m_Reload;
                EditorApplication.quitting -= m_Quit;
                EditorApplication.playModeStateChanged -= m_PlayMode;
                DisposeTiming();

                // Staging textures must outlive in-flight readbacks; only early teardown has any.
                if (m_Submitted > m_Completed)
                    AsyncGPUReadback.WaitAllRequests();
                foreach (var texture in m_Staging.Values)
                {
                    if (texture != null)
                        UnityEngine.Object.DestroyImmediate(texture);
                }

                m_Staging.Clear();
                if (ReferenceEquals(s_Active, this))
                    s_Active = null;
                SessionState.SetString(LastResultKey, JsonUtility.ToJson(result));
                if (state == "complete")
                    Debug.Log($"[VividRP] Frame capture written: {result.captureJson} ({result.passes} passes, {result.snapshotsWritten} snapshots).");
                else
                    Debug.LogWarning($"[VividRP] Frame capture {state}: {error}");

                try { m_OnCompleted?.Invoke(result); }
                catch (Exception exception) { Debug.LogException(exception); }
            }

            private static readonly Dictionary<Type, string> s_GroupCache = new Dictionary<Type, string>();

            /// <summary>Group = source folder of the pass script (e.g. Core/Volumetric), else its namespace.</summary>
            private static string ResolveGroup(Type type)
            {
                if (type == null)
                    return null;
                if (s_GroupCache.TryGetValue(type, out var group))
                    return group;

                string path = null;
                foreach (var guid in AssetDatabase.FindAssets("t:MonoScript " + type.Name))
                {
                    var candidate = AssetDatabase.GUIDToAssetPath(guid);
                    var script = AssetDatabase.LoadAssetAtPath<MonoScript>(candidate);
                    if (script != null && script.GetClass() == type)
                    {
                        path = candidate;
                        break;
                    }
                }

                group = FrameCaptureGroupNames.FromScriptPath(path) ?? FrameCaptureGroupNames.FromNamespace(type.Namespace);
                s_GroupCache[type] = group;
                return group;
            }

            private int CountTimedPasses()
            {
                var count = 0;
                foreach (var pass in m_Document.Passes)
                {
                    if (pass.GpuMs.HasValue)
                        count++;
                }

                return count;
            }
        }
    }
}
