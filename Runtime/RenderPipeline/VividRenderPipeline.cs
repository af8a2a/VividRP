using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RendererUtils;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.SubSystem.Decal;

namespace VividRP.Runtime
{
    public class VividRenderPipeline : RenderPipeline, IRenderGraphEnabledRenderPipeline
    {
        private const string RenderGraphName = "VividRP RenderGraph";
        private const string CoreBlitShaderName = "Hidden/VividRP/CoreBlit";
        private const string CoreBlitColorAndDepthShaderName = "Hidden/VividRP/CoreBlitColorAndDepth";
        private const string CoreBlitResourcePath = "Shaders/Core/Private/CoreBlit";
        private const string CoreBlitColorAndDepthResourcePath = "Shaders/Core/Private/CoreBlitColorAndDepth";
#if UNITY_EDITOR
        private static readonly string[] s_EditorPackageRootFallbacks =
        {
            "Packages/com.vivid.render-pipelines",
            "Packages/com.af8a2a.vividrp",
            "Packages/VividRP",
            "Packages/Custom_URP",
        };
#endif
        private static readonly ProfilerMarker s_RenderMarker = new("VividRP.RenderPipeline.Render");
        private static readonly ProfilerMarker s_ApplySRPBatcherMarker = new("VividRP.RenderPipeline.ApplySRPBatcherSetting");
        private static readonly ProfilerMarker s_EndFrameMarker = new("VividRP.RenderPipeline.RenderGraph.EndFrame");
        private static readonly ProfilerMarker s_RenderCameraMarker = new("VividRP.RenderPipeline.RenderCamera");
        private static readonly ProfilerMarker s_BeginCameraRenderingMarker = new("VividRP.RenderPipeline.RenderCamera.BeginCameraRendering");
        private static readonly ProfilerMarker s_RestoreProjectionStateMarker = new("VividRP.RenderPipeline.RenderCamera.RestoreProjectionState");
        private static readonly ProfilerMarker s_HDRStateMarker = new("VividRP.RenderPipeline.RenderCamera.HDRState");
        private static readonly ProfilerMarker s_VolumeUpdateMarker = new("VividRP.RenderPipeline.RenderCamera.VolumeUpdate");
        private static readonly ProfilerMarker s_CullingParametersMarker = new("VividRP.RenderPipeline.RenderCamera.CullingParameters");
        private static readonly ProfilerMarker s_EmitGeometryMarker = new("VividRP.RenderPipeline.RenderCamera.EmitGeometry");
        private static readonly ProfilerMarker s_ShadowDistanceMarker = new("VividRP.RenderPipeline.RenderCamera.ShadowDistance");
        private static readonly ProfilerMarker s_CullMarker = new("VividRP.RenderPipeline.RenderCamera.Cull");
        private static readonly ProfilerMarker s_CommandBufferGetMarker = new("VividRP.RenderPipeline.RenderCamera.CommandBuffer.Get");
        private static readonly ProfilerMarker s_PreviewCameraMarker = new("VividRP.RenderPipeline.RenderCamera.Preview");
        private static readonly ProfilerMarker s_SetupCameraPropertiesMarker = new("VividRP.RenderPipeline.RenderCamera.SetupCameraProperties");
        private static readonly ProfilerMarker s_PrepareFrameMarker = new("VividRP.RenderPipeline.RenderCamera.PrepareFrame");
        private static readonly ProfilerMarker s_ExecutePreGraphCommandsMarker = new("VividRP.RenderPipeline.RenderCamera.ExecutePreGraphCommands");
        private static readonly ProfilerMarker s_RenderGraphParametersMarker = new("VividRP.RenderPipeline.RenderCamera.RenderGraphParameters");
        private static readonly ProfilerMarker s_RecordAndExecuteRenderGraphMarker = new("VividRP.RenderPipeline.RenderCamera.RecordAndExecuteRenderGraph");
        private static readonly ProfilerMarker s_CommitFrameMarker = new("VividRP.RenderPipeline.RenderCamera.CommitFrame");
        private static readonly ProfilerMarker s_PostRenderMarker = new("VividRP.RenderPipeline.RenderCamera.PostRender");
        private static readonly ProfilerMarker s_RequestEditorTemporalRepaintMarker = new("VividRP.RenderPipeline.RenderCamera.RequestEditorTemporalRepaint");
        private static readonly ProfilerMarker s_ExecutePostGraphCommandsMarker = new("VividRP.RenderPipeline.RenderCamera.ExecutePostGraphCommands");
        private static readonly ProfilerMarker s_RenderSubmittedGizmosMarker = new("VividRP.RenderPipeline.RenderCamera.RenderSubmittedGizmos");
        private static readonly ProfilerMarker s_CommandBufferReleaseMarker = new("VividRP.RenderPipeline.RenderCamera.CommandBuffer.Release");
        private static readonly ProfilerMarker s_ContextSubmitMarker = new("VividRP.RenderPipeline.RenderCamera.ContextSubmit");
        private static readonly ProfilerMarker s_EndCameraRenderingMarker = new("VividRP.RenderPipeline.RenderCamera.EndCameraRendering");
        private static readonly ProfilerMarker s_RenderGraphBeginRecordingMarker = new("VividRP.RenderPipeline.RenderGraph.BeginRecording");
        private static readonly ProfilerMarker s_RenderGraphRecordMarker = new("VividRP.RenderPipeline.RenderGraph.Record");
        private static readonly ProfilerMarker s_RenderGraphEndRecordingAndExecuteMarker = new("VividRP.RenderPipeline.RenderGraph.EndRecordingAndExecute");
        private static readonly ProfilerMarker s_RenderGraphAbortFrameMarker = new("VividRP.RenderPipeline.RenderGraph.AbortFrame");
        private static readonly ProfilerMarker s_RenderGraphResetAfterExceptionMarker = new("VividRP.RenderPipeline.RenderGraph.ResetAfterException");
        private static readonly Action<ScriptableRenderContext, Camera> s_BeginCameraRenderingDispatcher =
            CreateRenderPipelineManagerCameraRenderingDispatcher("BeginCameraRendering");
        private static readonly ShaderTagId[] s_PreviewCameraShaderTagIds =
        {
            new(RenderGraphRenderListDesc.ForwardShaderTagName),
            new("ForwardOnly"),
            new("Forward"),
            new(RenderGraphRenderListDesc.DefaultUnlitShaderTagName),
            new("UniversalForwardOnly"),
            new("UniversalForward"),
            new("ForwardBase"),
            new("Always"),
        };

        private readonly VividRenderPipelineAsset m_Asset;
        private bool m_ProbeVolumesInitialized;
        private readonly bool m_PreviousUseScriptableRenderPipelineBatching;
        private bool m_EnableHdrOnce = true;
        private DebugDisplaySettingsUI m_DebugDisplaySettingsUI;
        private RenderGraph m_RenderGraph;
        private CameraRelativeSystem<ToonOutlineTsrComparison> m_OutlineComparisons;
        private bool m_RuntimeResourcesInitialized;
        private bool m_RequiredResourcesWarningLogged;
        private int m_EditModePipelineFrameIndex;
#if UNITY_EDITOR
        private readonly CommandBuffer m_StartupIsolationCommands;
#endif

        public VividRenderPipeline(VividRenderPipelineAsset asset)
        {
            m_Asset = asset;
            m_PreviousUseScriptableRenderPipelineBatching = GraphicsSettings.useScriptableRenderPipelineBatching;
#if UNITY_EDITOR
            // Keep the declared pipeline type while bypassing all runtime subsystem
            // initialization. Plugin preloading and Editor callbacks remain independent.
            if (System.Environment.GetEnvironmentVariable("VIVIDRP_STARTUP_SRP") == "minimal")
            {
                m_StartupIsolationCommands = new CommandBuffer { name = "VividRP Startup Isolation" };
                Debug.Log("[VividRP] Startup isolation: minimal SRP; VividRP runtime subsystems are bypassed.");
                return;
            }
#endif
            ApplySRPBatcherSetting(asset);
            ApplyVirtualTextureStreamingSettings(asset);

            m_RenderGraph = new RenderGraph(RenderGraphName); 
            m_DebugDisplaySettingsUI = new DebugDisplaySettingsUI();
            m_DebugDisplaySettingsUI.RegisterDebug(VividRenderingDebugDisplaySettings.Instance);

            TryInitializeRuntimeResources();
        }

        protected override void Render(ScriptableRenderContext context, List<Camera> cameras)
        {
#if UNITY_EDITOR
            if (m_StartupIsolationCommands != null)
            {
                RenderStartupIsolation(context, cameras);
                return;
            }
#endif
            using var renderScope = s_RenderMarker.Auto();
            RenderPassGpuProfiler.Collect();
            if (ToonOutlineTsrComparison.IsRequested)
            {
                m_OutlineComparisons ??= new CameraRelativeSystem<ToonOutlineTsrComparison>();
                m_OutlineComparisons.PurgeDestroyedCameras();
            }
            else if (m_OutlineComparisons != null)
            {
                m_OutlineComparisons.Dispose();
                m_OutlineComparisons = null;
            }
            using (s_ApplySRPBatcherMarker.Auto())
            {
                ApplySRPBatcherSetting(m_Asset);
                ApplyVirtualTextureStreamingSettings(m_Asset);
            }

            if (!TryInitializeRuntimeResources())
            {
#if UNITY_EDITOR
                foreach (var camera in cameras)
                    VividCaptureHooks.Skip(camera, VividCaptureOutcome.ResourcesUnavailable);
#endif
                return;
            }

            // Subsystems with global budgets must see one token for every camera in this render.
            int frameIndex = ResolvePipelineFrameIndex(
                Application.isPlaying,
                Time.frameCount,
                ref m_EditModePipelineFrameIndex);
            ObjectDispatcherService.BeginPipelineFrame(frameIndex);
            VirtualTextureSystem.BeginFrame(frameIndex, cameras);
            try
            {
                // Play Mode already completed the canonical main-thread pre-render sync in
                // PostLateUpdate (before FinishFrameRendering), so this call is an O(1) no-op across
                // all cameras and extra Render() passes in the same frame. In Edit Mode (or an early
                // manual Camera.Render() prior to PostLateUpdate), sync once here outside the camera loop.
                if (HasNonPreviewCamera(cameras))
                    ObjectDispatcherService.SyncPipelineFrame(frameIndex);

                foreach (var camera in cameras)
                    RenderCamera(context, camera, frameIndex);

                VirtualTextureSystem.EndFrame(context, frameIndex);
            }
            finally
            {
                VirtualTextureSystem.AbortFrameIfActive();
                ObjectDispatcherService.EndPipelineFrame();
            }

            using (s_EndFrameMarker.Auto())
            {
                m_RenderGraph.EndFrame();
            }
        }

#if UNITY_EDITOR
        private void RenderStartupIsolation(ScriptableRenderContext context, List<Camera> cameras)
        {
            for (var i = 0; i < cameras.Count; i++)
            {
                var camera = cameras[i];
                if (camera == null)
                    continue;

                context.SetupCameraProperties(camera);
                m_StartupIsolationCommands.Clear();
                m_StartupIsolationCommands.ClearRenderTarget(true, true, camera.backgroundColor);
                context.ExecuteCommandBuffer(m_StartupIsolationCommands);
            }

            context.Submit();
        }
#endif

        internal static int ResolvePipelineFrameIndex(
            bool isPlaying,
            int playModeFrameIndex,
            ref int editModeFrameIndex)
        {
            if (isPlaying)
                return playModeFrameIndex;

            unchecked
            {
                editModeFrameIndex++;
            }

            if (editModeFrameIndex < 0)
                editModeFrameIndex = 1;

            return editModeFrameIndex;
        }

        private static void ApplyVirtualTextureStreamingSettings(VividRenderPipelineAsset asset)
        {
            if (asset == null)
                return;

            VirtualTextureSystem.ConfigureBudgets(
                asset.VirtualTextureMaxResidencyAllocationsPerFrame,
                asset.VirtualTextureMaxPrefetchAllocationsPerFrame,
                asset.VirtualTextureMaxPageUploadsPerFrame,
                ResolveVirtualTextureUploadByteBudget(
                    asset.VirtualTextureMaxUploadBytesPerFrameMiB));
            VTStreamChunkManager.Shared.Configure(
                asset.VirtualTextureIOBackend,
                asset.VirtualTextureMaxInFlightChunks,
                asset.VirtualTextureDecodeConcurrency,
                asset.VirtualTextureDecodedCacheBudgetMiB);
        }

        internal static int ResolveVirtualTextureUploadByteBudget(int budgetMiB)
        {
            if (budgetMiB <= 0)
                return 0;

            long budgetBytes = (long)budgetMiB * 1024L * 1024L;
            return budgetBytes >= int.MaxValue ? int.MaxValue : (int)budgetBytes;
        }

        internal static bool HasNonPreviewCamera(List<Camera> cameras)
        {
            if (cameras == null)
                return false;

            for (int i = 0; i < cameras.Count; i++)
            {
                Camera camera = cameras[i];
                if (camera != null && camera.cameraType != CameraType.Preview)
                    return true;
            }

            return false;
        }

        private void RenderCamera(ScriptableRenderContext context, Camera camera, int frameIndex)
        {
#if UNITY_EDITOR
            var observer = VividCaptureHooks.Begin(context, camera, frameIndex);
            if (observer == null)
            {
                RenderCameraCore(context, camera, frameIndex);
                return;
            }
            var outcome = VividCaptureOutcome.Failed;
            try
            {
                outcome = RenderCameraCore(context, camera, frameIndex);
            }
            finally
            {
                VividCaptureHooks.End(observer, context, camera, frameIndex, outcome);
            }
#else
            RenderCameraCore(context, camera, frameIndex);
#endif
        }

        private VividCaptureOutcome RenderCameraCore(ScriptableRenderContext context, Camera camera, int frameIndex)
        {
            using var renderCameraScope = s_RenderCameraMarker.Auto();
            using (s_BeginCameraRenderingMarker.Auto())
            {
                DispatchBeginCameraRendering(context, camera);
            }

            // External callbacks animate the character and camera once. Both graphs use that pose
            // and the same pipeline frame token, with separate camera histories and submissions.
            try
            {
                ToonOutlineTsrComparison comparison = null;
                if (m_OutlineComparisons != null)
                {
                    if (ToonOutlineTsrComparison.CanCompare(camera, out var data)
                        && PassRecorder.HasAntialiasingPass(m_Asset.RenderGraphAsset))
                    {
                        comparison = m_OutlineComparisons.GetOrCreateBase(camera);
                        comparison.Prepare(camera, data);
                        if (RenderCameraGraph(context, comparison.Reference, frameIndex, comparison)
                                != VividCaptureOutcome.Submitted || !comparison.HasReference)
                            comparison = null;
                    }
                    else
                    {
                        m_OutlineComparisons.CleanupCamera(camera);
                    }
                }

                return RenderCameraGraph(context, camera, frameIndex, comparison);
            }
            finally
            {
                using (s_EndCameraRenderingMarker.Auto())
                {
                    EndCameraRendering(context, camera);
                }
            }
        }

        private VividCaptureOutcome RenderCameraGraph(ScriptableRenderContext context, Camera camera, int frameIndex,
            ToonOutlineTsrComparison comparison)
        {
            bool isReference = comparison != null && comparison.Reference == camera;
            using (s_BeginCameraRenderingMarker.Auto())
            {
                // Schedule after beginCameraRendering callbacks so their final camera
                // state is captured while Unity culling overlaps the PrimitiveScene Burst jobs below.
                // SceneWorld ingestion already ran once at PostLateUpdate / Render() entry.
                if (!VividGPUDrivenSystem.ScheduleCullForCamera(camera, frameIndex)
                    && camera.cameraType != CameraType.Preview)
                {
                    VividMeshletRendererDatabase.instance.SyncDirtyRenderers();
                }
            }

            DecalSystem.ScheduleCullForCamera(camera);
            Particle.VividParticleSubsystem.PrepareForCamera(camera, frameIndex);
            Lighting.VividLightSystem.ScheduleCullForCamera(camera, frameIndex);

            CommandBuffer cmdBuffer = null;
            var shouldSubmit = false;
            var preparedVirtualTextureFeedback = false;
            var renderGraphExecuted = false;
            CameraHistory cameraHistory = null;
            var cameraHistoryFrameActive = false;
            var projectionState = camera.CaptureProjectionState();

            try
            {
                using (s_RestoreProjectionStateMarker.Auto())
                {
                    camera.RestoreProjectionState(projectionState);
                }

                using (s_HDRStateMarker.Auto())
                {
                    if (!isReference)
                        VividHDROutputUtility.SetHDRState(camera, ref m_EnableHdrOnce);
                }

                using (s_VolumeUpdateMarker.Auto())
                {
                    VividVolumeManagerUtility.Update(camera);
                }

                VividCameraData.EnsureCameraDepthTextureMode(camera);

                ScriptableCullingParameters cullingParameters;
                using (s_CullingParametersMarker.Auto())
                {
                    if (!camera.TryGetCullingParameters(out cullingParameters))
                        return VividCaptureOutcome.CullingUnavailable;
                }

                using (s_EmitGeometryMarker.Auto())
                {
                    EmitGeometryForCamera(camera);
                }

                using (s_ShadowDistanceMarker.Auto())
                {
                    ApplyShadowDistanceOverride(camera, ref cullingParameters);
                }

                cullingParameters.cullingOptions |= CullingOptions.DisablePerObjectCulling
                    | CullingOptions.NeedsReflectionProbes;

                CullingResults cullingResults;
                using (s_CullMarker.Auto())
                {
                    cullingResults = context.Cull(ref cullingParameters);
                }

                using (s_CommandBufferGetMarker.Auto())
                {
                    cmdBuffer = CommandBufferPool.Get("VividRP");
                }

                if (ShouldUsePreviewCameraRenderPath(camera.cameraType))
                {
                    // Preview cameras bypass FrameContextSystem, so invoke the
                    // subsystem entry point explicitly for this path.
                    VividPerObjectBuffer.PrepareAndBind(cmdBuffer);
                    using (s_PreviewCameraMarker.Auto())
                    {
                        RenderPreviewCamera(context, camera, cullingResults, cmdBuffer);
                    }

                    shouldSubmit = true;
                    return VividCaptureOutcome.PreviewCamera;
                }

                var graphAsset = m_Asset.RenderGraphAsset;
                cameraHistory = camera.GetVividCameraHistory();
                cameraHistory.BeginFrame(
                    camera.scaledPixelWidth > 0 ? camera.scaledPixelWidth : camera.pixelWidth,
                    camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : camera.pixelHeight);
                cameraHistoryFrameActive = true;
                PassRecorder.InitializeContext(
                    context,
                    camera,
                    cullingResults,
                    graphAsset,
                    frameIndex,
                    cullingParameters.shadowDistance);
                var cameraData = PassRecorder.GetFrameData().Get<VividCameraData>();
                cameraData.toonOutlineComparison = comparison;
                cameraHistory.SetReferenceSize(
                    cameraData?.actualWidth ?? camera.pixelWidth,
                    cameraData?.actualHeight ?? camera.pixelHeight);
                using (s_SetupCameraPropertiesMarker.Auto())
                {
                    context.SetupCameraProperties(camera);
                }

                using (s_PrepareFrameMarker.Auto())
                {
                    PassRecorder.PrepareFrame(graphAsset, cmdBuffer);
                    var frameData = PassRecorder.GetFrameData();
                    VividWindSystem.PrepareFrame(frameData);
                    VividWindSystem.DispatchSimulation(cmdBuffer, frameData, frameData.Get<VividWindFrameData>());
                    VividOceanSystem.PrepareForRenderGraph(cmdBuffer, frameData);
                    VividOceanKelvinWakeSystem.PrepareForRenderGraph(cmdBuffer, frameData);
                    VividOceanHullCutoutSystem.PrepareForRenderGraph(cmdBuffer, frameData);
                    VividOceanShoreFieldSystem.PrepareForRenderGraph(context, cmdBuffer, frameData);
                    VividShallowWaterSystem.PrepareForRenderGraph(cmdBuffer, frameData);
                    VividOceanSpraySystem.PrepareForRenderGraph(frameData);
                    HairGroomSystem.RecordDotsProxyWindUpdates(cmdBuffer, frameIndex);
                }

                preparedVirtualTextureFeedback = true;
                shouldSubmit = true;
                using (s_ExecutePreGraphCommandsMarker.Auto())
                {
                    context.ExecuteCommandBuffer(cmdBuffer);
                }

                cmdBuffer.Clear();

                // RenderGraph owns the profiling scope across graphics submissions. An implicit
                // named-buffer scope would close around it whenever an async pass flushes the buffer.
                cmdBuffer.name = string.Empty;

                RenderGraphParameters renderGraphParams;
                using (s_RenderGraphParametersMarker.Auto())
                {
                    renderGraphParams = new RenderGraphParameters
                    {
                        scriptableRenderContext = context,
                        commandBuffer = cmdBuffer,
                        currentFrameIndex = PassRecorder.GetFrameData().Get<VividCameraData>()?.frameIndex ?? Time.frameCount,
                        executionId = camera.GetEntityId(),
                        generateDebugData = !isReference && camera.cameraType != CameraType.Preview && !camera.isProcessingRenderRequest,
                    };
                }

                using (s_RecordAndExecuteRenderGraphMarker.Auto())
                {
                    if (!TryRecordAndExecuteRenderGraph(
                            m_RenderGraph,
                            renderGraphParams,
                            context,
                            graphAsset,
                            m_Asset != null && m_Asset.EnableAsyncCompute))
                    {
                        return VividCaptureOutcome.RenderGraphFailed;
                    }
                }

                renderGraphExecuted = true;

                using (s_CommitFrameMarker.Auto())
                {
                    PassRecorder.CommitFrame();
                }

                using (s_SetupCameraPropertiesMarker.Auto())
                {
                    context.SetupCameraProperties(camera);
                }

                using (s_PostRenderMarker.Auto())
                {
                    FrameContextSystem.ExecutePostRender(PassRecorder.GetFrameData(), cmdBuffer);
                }

                using (s_RequestEditorTemporalRepaintMarker.Auto())
                {
                    if (!isReference)
                        RequestEditorTemporalRepaint();
                }

                using (s_ExecutePostGraphCommandsMarker.Auto())
                {
                    context.ExecuteCommandBuffer(cmdBuffer);
                }

                cmdBuffer.Clear();
                using (s_RenderSubmittedGizmosMarker.Auto())
                {
                    if (!isReference)
                        RenderSubmittedGizmos(context, camera, graphAsset);
                }

                cameraHistory.CommitFrame();
                cameraHistoryFrameActive = false;
                return VividCaptureOutcome.Submitted;
            }
            finally
            {
                if (cameraHistoryFrameActive)
                {
                    cameraHistory?.AbortFrame();
                    cameraHistoryFrameActive = false;
                }

                if (cmdBuffer != null)
                {
                    using (s_CommandBufferReleaseMarker.Auto())
                    {
                        cmdBuffer.Clear();
                        CommandBufferPool.Release(cmdBuffer);
                    }
                }

                try
                {
                    if (shouldSubmit)
                    {
                        using (s_ContextSubmitMarker.Auto())
                        {
                            context.Submit();
                        }

                        if (preparedVirtualTextureFeedback)
                        {
                            if (renderGraphExecuted)
                                VirtualTextureSystem.ScheduleCameraFeedbackReadback(camera, frameIndex);
                            else
                                VirtualTextureSystem.DiscardCameraFeedbackWrite(camera);
                        }
                    }
                    else if (preparedVirtualTextureFeedback)
                    {
                        VirtualTextureSystem.DiscardCameraFeedbackWrite(camera);
                    }
                }
                finally
                {
                    using (s_RestoreProjectionStateMarker.Auto())
                    {
                        camera.RestoreProjectionState(projectionState);
                    }
                }
            }
        }

        private bool TryInitializeRuntimeResources()
        {
            if (m_RuntimeResourcesInitialized)
                return true;

            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            TryResolveRequiredBlitShaders(
                resources,
                out var coreBlitShader,
                out var coreBlitColorAndDepthShader);

#if UNITY_EDITOR
            if (coreBlitShader == null || coreBlitColorAndDepthShader == null)
            {
                PipelineResourceManager.InvalidateCache();
                resources = PipelineResourceManager.Get<VividRPCoreResources>();
                TryResolveRequiredBlitShaders(
                    resources,
                    out coreBlitShader,
                    out coreBlitColorAndDepthShader);
            }
#endif

            if (coreBlitShader == null || coreBlitColorAndDepthShader == null)
            {
                LogRequiredResourcesNotReady();
                RequestEditorResourceRetry();
                return false;
            }

            VividVolumeManagerUtility.Initialize();
            Blitter.Initialize(coreBlitShader, coreBlitColorAndDepthShader);
            BlueNoise.Initialize();
            Hammersley.Initialize();
            RTHandles.Initialize(Screen.width, Screen.height);
            LensFlareCommonSRP.Initialize();
            m_ProbeVolumesInitialized = VividAdaptiveProbeVolumeUtility.Initialize(m_Asset);
            VividPerObjectBufferSystem.Initialize();
            VividPreIntegratedFGDSystem.Initialize();
            VividReflectionProbeAtlasSystem.Initialize();
            VividGPUDrivenSystem.Initialize();
            Particle.VividParticleSubsystem.Initialize();
#if DLSS_PLUGIN_INTEGRATE
            DLSSExtension.Initialize();
#endif

            m_RuntimeResourcesInitialized = true;
            m_RequiredResourcesWarningLogged = false;
            return true;
        }

        internal static bool TryResolveRequiredBlitShaders(
            VividRPCoreResources resources,
            out Shader coreBlitShader,
            out Shader coreBlitColorAndDepthShader)
        {
            coreBlitShader = ResolveRequiredShader(
                resources?.CoreBlitShader,
                CoreBlitShaderName,
                CoreBlitResourcePath);
            coreBlitColorAndDepthShader = ResolveRequiredShader(
                resources?.CoreBlitColorAndDepthShader,
                CoreBlitColorAndDepthShaderName,
                CoreBlitColorAndDepthResourcePath);

            return coreBlitShader != null && coreBlitColorAndDepthShader != null;
        }

        private static Shader ResolveRequiredShader(Shader resourceShader, string shaderName, string resourcePath)
        {
            if (resourceShader != null)
                return resourceShader;

            var shader = Shader.Find(shaderName);
            if (shader != null)
                return shader;

#if UNITY_EDITOR
            return LoadEditorShaderResource(resourcePath);
#else
            return null;
#endif
        }

#if UNITY_EDITOR
        private static Shader LoadEditorShaderResource(string resourcePath)
        {
            var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(VividRenderPipeline).Assembly);
            var shader = LoadEditorShaderResource(packageInfo?.assetPath, resourcePath);
            if (shader != null)
                return shader;

            for (var i = 0; i < s_EditorPackageRootFallbacks.Length; i++)
            {
                shader = LoadEditorShaderResource(s_EditorPackageRootFallbacks[i], resourcePath);
                if (shader != null)
                    return shader;
            }

            return null;
        }

        private static Shader LoadEditorShaderResource(string packageRoot, string resourcePath)
        {
            if (string.IsNullOrEmpty(packageRoot) || string.IsNullOrEmpty(resourcePath))
                return null;

            var normalizedPackageRoot = packageRoot.Replace('\\', '/').TrimEnd('/');
            var normalizedResourcePath = resourcePath.TrimStart('/', '\\').Replace('\\', '/');
            return UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(
                $"{normalizedPackageRoot}/{normalizedResourcePath}.shader");
        }
#endif

        private void LogRequiredResourcesNotReady()
        {
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isUpdating || UnityEditor.EditorApplication.isCompiling)
                return;
#endif
            if (m_RequiredResourcesWarningLogged)
                return;

            Debug.LogWarning(
                "[VividRP] Required blit shaders are not ready. VividRP will skip rendering and retry after Unity finishes importing pipeline resources.");
            m_RequiredResourcesWarningLogged = true;
        }

        private static void RequestEditorResourceRetry()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
#endif
        }

        private void DispatchBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (s_BeginCameraRenderingDispatcher != null)
            {
                s_BeginCameraRenderingDispatcher(context, camera);
                return;
            }

            BeginCameraRendering(context, camera);
        }

        private static Action<ScriptableRenderContext, Camera> CreateRenderPipelineManagerCameraRenderingDispatcher(string methodName)
        {
            var method = typeof(RenderPipelineManager).GetMethod(
                methodName,
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic,
                null,
                new[] { typeof(ScriptableRenderContext), typeof(Camera) },
                null);

            if (method == null)
                return null;

            try
            {
                return (Action<ScriptableRenderContext, Camera>)Delegate.CreateDelegate(
                    typeof(Action<ScriptableRenderContext, Camera>),
                    method);
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (MemberAccessException)
            {
                return null;
            }
        }

        private static void ApplyShadowDistanceOverride(Camera camera, ref ScriptableCullingParameters cullingParameters)
        {
            if (camera == null)
                return;

            var shadowDistance = Mathf.Min(cullingParameters.shadowDistance, camera.farClipPlane);
            var csmSettings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
            if (csmSettings != null && csmSettings.IsActive())
                shadowDistance = Mathf.Min(shadowDistance, csmSettings.maxShadowDistance.value);

            cullingParameters.shadowDistance = Mathf.Max(0.0f, shadowDistance);
        }

        internal static bool TryRecordAndExecuteRenderGraph(
            RenderGraph renderGraph,
            in RenderGraphParameters renderGraphParams,
            Action recordRenderGraph,
            Action onException = null)
        {
            if (renderGraph == null)
                throw new ArgumentNullException(nameof(renderGraph));
            if (recordRenderGraph == null)
                throw new ArgumentNullException(nameof(recordRenderGraph));

            try
            {
                using (s_RenderGraphBeginRecordingMarker.Auto())
                {
                    renderGraph.BeginRecording(renderGraphParams);
                }

                using (s_RenderGraphRecordMarker.Auto())
                {
                    recordRenderGraph();
                }

                using (s_RenderGraphEndRecordingAndExecuteMarker.Auto())
                {
                    renderGraph.EndRecordingAndExecute();
                }

                return true;
            }
            catch (Exception exception)
            {
                try
                {
                    using (s_RenderGraphAbortFrameMarker.Auto())
                    {
                        onException?.Invoke();
                    }
                }
                catch (Exception cleanupException)
                {
                    Debug.LogException(cleanupException);
                }

                using (s_RenderGraphResetAfterExceptionMarker.Auto())
                {
                    renderGraph.ResetGraphAndLogException(exception);
                }

                return false;
            }
        }

        private static bool TryRecordAndExecuteRenderGraph(
            RenderGraph renderGraph,
            in RenderGraphParameters renderGraphParams,
            ScriptableRenderContext context,
            RenderGraphData graphAsset,
            bool enableAsyncCompute)
        {
            if (renderGraph == null)
                throw new ArgumentNullException(nameof(renderGraph));

            try
            {
                using (s_RenderGraphBeginRecordingMarker.Auto())
                {
                    renderGraph.BeginRecording(renderGraphParams);
                }

                using (s_RenderGraphRecordMarker.Auto())
                {
                    PassRecorder.RecordRenderGraph(
                        renderGraph,
                        context,
                        graphAsset,
                        enableAsyncCompute);
                }

                using (s_RenderGraphEndRecordingAndExecuteMarker.Auto())
                {
                    renderGraph.EndRecordingAndExecute();
                }

                return true;
            }
            catch (Exception exception)
            {
                try
                {
                    using (s_RenderGraphAbortFrameMarker.Auto())
                    {
                        PassRecorder.AbortFrame();
                    }
                }
                catch (Exception cleanupException)
                {
                    Debug.LogException(cleanupException);
                }

                using (s_RenderGraphResetAfterExceptionMarker.Auto())
                {
                    renderGraph.ResetGraphAndLogException(exception);
                }

                return false;
            }
        }

        internal static void ReleaseConstantBuffersForShutdown()
        {
            ConstantBuffer.ReleaseAll();
        }

        internal static void ApplySRPBatcherSetting(VividRenderPipelineAsset asset)
        {
            GraphicsSettings.useScriptableRenderPipelineBatching = asset != null && asset.EnableSRPBatcher;
        }

        internal static bool ShouldEmitWorldGeometry(CameraType cameraType)
        {
            // SceneView editor world geometry participates in culling and would pollute SSR inputs.
            return false;
        }

        internal static bool CanRenderGizmos(CameraType cameraType)
        {
            return cameraType == CameraType.Game || cameraType == CameraType.SceneView;
        }

        internal static bool CanRenderGizmos(Camera camera)
        {
            return camera != null && CanRenderGizmos(camera.cameraType);
        }

        internal static bool ShouldUsePreviewCameraRenderPath(CameraType cameraType)
        {
            return cameraType == CameraType.Preview;
        }

        internal static bool ShouldRenderPreImageEffectGizmosInRenderGraph(CameraType cameraType)
        {
            return cameraType == CameraType.Game;
        }

        internal static bool ShouldRenderPreImageEffectGizmosInRenderGraph(Camera camera)
        {
            return camera != null && ShouldRenderPreImageEffectGizmosInRenderGraph(camera.cameraType);
        }

        private static void EmitGeometryForCamera(Camera camera)
        {
#if UNITY_EDITOR
            if (camera == null)
                return;

            if (ShouldEmitWorldGeometry(camera.cameraType))
                ScriptableRenderContext.EmitWorldGeometryForSceneView(camera);
#endif
        }

        private static void RenderPreviewCamera(
            ScriptableRenderContext context,
            Camera camera,
            CullingResults cullingResults,
            CommandBuffer cmdBuffer)
        {
            context.SetupCameraProperties(camera);
            ClearPreviewCameraTarget(cmdBuffer, camera);

            DrawPreviewCameraRenderers(
                context,
                cmdBuffer,
                camera,
                cullingResults,
                RenderQueueRange.opaque,
                SortingCriteria.CommonOpaque);

            if (camera.clearFlags == CameraClearFlags.Skybox)
                DrawPreviewCameraSkybox(context, cmdBuffer, camera);

            DrawPreviewCameraRenderers(
                context,
                cmdBuffer,
                camera,
                cullingResults,
                RenderQueueRange.transparent,
                SortingCriteria.CommonTransparent);

            context.ExecuteCommandBuffer(cmdBuffer);
            cmdBuffer.Clear();
        }

        private static void ClearPreviewCameraTarget(CommandBuffer cmdBuffer, Camera camera)
        {
            if (cmdBuffer == null || camera == null)
                return;

            cmdBuffer.ClearRenderTarget(true, true, ResolvePreviewCameraClearColor(camera));
        }

        private static Color ResolvePreviewCameraClearColor(Camera camera)
        {
            if (camera != null && camera.clearFlags == CameraClearFlags.SolidColor)
                return camera.backgroundColor;

#if UNITY_EDITOR
            return CoreRenderPipelinePreferences.previewBackgroundColor;
#else
            return camera != null ? camera.backgroundColor : Color.black;
#endif
        }

        private static void DrawPreviewCameraRenderers(
            ScriptableRenderContext context,
            CommandBuffer cmdBuffer,
            Camera camera,
            CullingResults cullingResults,
            RenderQueueRange renderQueueRange,
            SortingCriteria sortingCriteria)
        {
            if (cmdBuffer == null || camera == null)
                return;

            var desc = new RendererListDesc(s_PreviewCameraShaderTagIds, cullingResults, camera)
            {
                renderQueueRange = renderQueueRange,
                sortingCriteria = sortingCriteria,
                layerMask = camera.cullingMask,
                renderingLayerMask = uint.MaxValue,
                rendererConfiguration = PerObjectData.None
            };

            if (!desc.IsValid())
                return;

            var rendererList = context.CreateRendererList(desc);
            CoreUtils.DrawRendererList(cmdBuffer, rendererList);
        }

        private static void DrawPreviewCameraSkybox(
            ScriptableRenderContext context,
            CommandBuffer cmdBuffer,
            Camera camera)
        {
            if (cmdBuffer == null || camera == null)
                return;

            var rendererList = context.CreateSkyboxRendererList(camera);
            CoreUtils.DrawRendererList(cmdBuffer, rendererList);
        }

        private static void RenderSubmittedGizmos(
            ScriptableRenderContext context,
            Camera camera,
            RenderGraphData graphAsset)
        {
#if UNITY_EDITOR
            if (!CanRenderGizmos(camera) || !UnityEditor.Handles.ShouldRenderGizmos())
                return;

            context.SetupCameraProperties(camera);

            if (PassRecorder.ShouldRenderPreImageEffectGizmosOutsideRenderGraph(graphAsset))
                context.DrawGizmos(camera, GizmoSubset.PreImageEffects);

            context.DrawGizmos(camera, GizmoSubset.PostImageEffects);
#endif
        }

        internal static bool ShouldRequestEditorTemporalRepaint(
            bool isPlaying,
            bool isFrameDebuggerEnabled,
            VividAntialiasingData antialiasingData)
        {
            return !isPlaying
                && !isFrameDebuggerEnabled
                && antialiasingData != null
                && antialiasingData.usesTemporalJitter;
        }

        private static void RequestEditorTemporalRepaint()
        {
#if UNITY_EDITOR
            var antialiasingData = PassRecorder.GetFrameData().Get<VividAntialiasingData>();
            if (!ShouldRequestEditorTemporalRepaint(
                    Application.isPlaying,
                    UnityEngine.FrameDebugger.enabled,
                    antialiasingData))
            {
                return;
            }

            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
#endif
        }

        protected override void Dispose(bool disposing)
        {
#if UNITY_EDITOR
            if (m_StartupIsolationCommands != null)
            {
                m_StartupIsolationCommands.Release();
                base.Dispose(disposing);
                return;
            }
#endif
            m_OutlineComparisons?.Dispose();
            PassRecorder.Dispose();
            CameraHistorySystem.Dispose();
            VirtualTextureSystem.Deinitialize();
            SkyManager.Deinitialize();
            VividWindSystem.Deinitialize();
            VividShallowWaterSystem.Deinitialize();
            VividOceanSystem.Deinitialize();
            VividOceanKelvinWakeSystem.Deinitialize();
            VividOceanHullCutoutSystem.Deinitialize();
            VividOceanShoreFieldSystem.Deinitialize();
            VividSparseVolumeStreamingManager.Deinitialize();
            VividFluidSmokeSystem.Deinitialize();
            LTCAreaLightSystem.Deinitialize();
            VividPreIntegratedFGDSystem.Deinitialize();
            VividVolumeManagerUtility.Deinitialize();
            DecalSystem.Deinitialize();
            VividReflectionProbeAtlasSystem.Deinitialize();
            VividGPUDrivenSystem.Deinitialize();
            Particle.VividParticleSubsystem.Deinitialize();
#if DLSS_PLUGIN_INTEGRATE
            DLSSExtension.Shutdown();
#endif
            m_DebugDisplaySettingsUI?.UnregisterDebug();
            m_DebugDisplaySettingsUI = null;

            m_RenderGraph?.Cleanup();
            m_RenderGraph = null;
            BlueNoise.Cleanup();
            LensFlareCommonSRP.Dispose();
            Blitter.Cleanup();
            VividPerObjectBufferSystem.Deinitialize();
            PipelineResourceManager.Cleanup();
            VividAdaptiveProbeVolumeUtility.Cleanup(m_ProbeVolumesInitialized);
            ReleaseConstantBuffersForShutdown();

            var currentPipeline = RenderPipelineManager.currentPipeline;
            if (currentPipeline == null || ReferenceEquals(currentPipeline, this))
                GraphicsSettings.useScriptableRenderPipelineBatching = m_PreviousUseScriptableRenderPipelineBatching;

            base.Dispose(disposing);
        }

        /// <inheritdoc/>
        public bool isImmediateModeSupported => false;
    }
}
