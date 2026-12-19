using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    internal struct AutoExposureSettingsData
    {
        public bool enabled;
        public AutoExposureMode mode;
        public float exposureLowPercent;
        public float exposureHighPercent;
        public float minAverageLuminance;
        public float maxAverageLuminance;
        public bool applyPhysicalCameraExposure;
        public float manualEV100;
        public float manualAverageSceneLuminance;
        public float exposureCompensationSettings;
        public float exposureCompensationCurveStops;
        public float exposureCompensationAll;
        public float fixedExposureScale;
        public float deltaTime;
        public float exposureSpeedUp;
        public float exposureSpeedDown;
        public float histogramScale;
        public float histogramBias;
        public float luminanceMin;
        public float exponentialUpM;
        public float exponentialDownM;
        public float startDistance;
        public float forceTarget;
        public Texture exposureCompensationCurveTexture;
        public float exposureCompensationCurveScale;
        public float exposureCompensationCurveBias;
        public bool exposureCompensationCurveEnabled;
        public float targetMidGray;
        public Texture exposureMeteringMask;
        public float blackHistogramBucketInfluence;

        public static AutoExposureSettingsData CreateDefault()
        {
            var histogramScaleBias = AutoExposureSettingsResolver.BuildHistogramScaleBiasFromEV100(-10f, 20f);
            var histogramLogRange = AutoExposureSettingsResolver.ResolveHistogramLogRangeFromEV100(-10f, 20f);
            var defaultCurveScaleBias = AutoExposureCompensationCurveUtility.ComputeScaleBias(
                AutoExposureCompensationCurveUtility.DefaultCurveMinEV100,
                AutoExposureCompensationCurveUtility.DefaultCurveMaxEV100);

            return new AutoExposureSettingsData
            {
                enabled = false,
                mode = AutoExposureMode.Histogram,
                exposureLowPercent = 0.1f,
                exposureHighPercent = 0.9f,
                minAverageLuminance = AutoExposureSettingsResolver.MiddleGrey,
                maxAverageLuminance = AutoExposureSettingsResolver.MiddleGrey,
                applyPhysicalCameraExposure = false,
                manualEV100 = 0f,
                manualAverageSceneLuminance = AutoExposureSettingsResolver.MiddleGrey,
                exposureCompensationSettings = 1f,
                exposureCompensationCurveStops = 0f,
                exposureCompensationAll = 1f,
                fixedExposureScale = 1f,
                deltaTime = 1f / 60f,
                exposureSpeedUp = 1f,
                exposureSpeedDown = 1f,
                histogramScale = histogramScaleBias.x,
                histogramBias = histogramScaleBias.y,
                luminanceMin = Mathf.Pow(2f, histogramLogRange.x),
                exponentialUpM = 1f,
                exponentialDownM = 1f,
                startDistance = AutoExposureSettingsResolver.DefaultStartDistance,
                forceTarget = 1f,
                exposureCompensationCurveTexture = null,
                exposureCompensationCurveScale = defaultCurveScaleBias.x,
                exposureCompensationCurveBias = defaultCurveScaleBias.y,
                exposureCompensationCurveEnabled = false,
                targetMidGray = AutoExposureSettingsResolver.MiddleGrey,
                exposureMeteringMask = null,
                blackHistogramBucketInfluence = 0f,
            };
        }
    }

    internal sealed class VividExposureData : ContextItem
    {
        public AutoExposureSettingsData settings;
        public GraphicsBuffer defaultExposureBuffer;
        public GraphicsBuffer previousExposureBuffer;
        public GraphicsBuffer currentExposureBuffer;
        public GraphicsBuffer frameExposureBuffer;
        public GraphicsBuffer preExposureBuffer;
        public GraphicsBuffer histogramBuffer;
        public RenderTexture previousExposureTexture;
        public RenderTexture currentExposureTexture;
        public RenderTexture dlssExposureTexture;
        public bool exposureEnabled;
        public bool autoExposureEnabled;
        public bool hasValidHistory;
        public float dlssPreExposure;

        public override void Reset()
        {
            settings = AutoExposureSettingsData.CreateDefault();
            defaultExposureBuffer = null;
            previousExposureBuffer = null;
            currentExposureBuffer = null;
            frameExposureBuffer = null;
            preExposureBuffer = null;
            histogramBuffer = null;
            previousExposureTexture = null;
            currentExposureTexture = null;
            dlssExposureTexture = null;
            exposureEnabled = false;
            autoExposureEnabled = false;
            hasValidHistory = false;
            dlssPreExposure = 1f;
        }
    }

    internal sealed class AutoExposureHistoryState : CameraRelativeState
    {
        public CameraHistoryBuffer exposureBufferHistory;
        public CameraHistoryTexture exposureTextureHistory;
        public bool hasValidHistory;
        public bool wasEnabledLastFrame;
        public AutoExposureMode lastMode;

        public override void Dispose()
        {
            exposureBufferHistory = null;
            exposureTextureHistory = null;
            hasValidHistory = false;
            wasEnabledLastFrame = false;
            lastMode = AutoExposureMode.Histogram;
        }
    }

    internal sealed class AutoExposureHistorySystem : CameraRelativeSystem<AutoExposureHistoryState>
    {
    }

    internal static class AutoExposureHistoryUtility
    {
        internal static bool HasUsableExposureState(
            bool stateHasValidHistory,
            bool hasAllocatedPreviousBuffer)
        {
            // The Unreal eye-adaptation buffer is a self-contained physical state
            // (scale, target, luminance, compensation). It remains usable
            // when an editor repaint advances the camera sequence without
            // executing an auto-exposure write.
            return stateHasValidHistory && hasAllocatedPreviousBuffer;
        }
    }

    internal static class VividAutoExposureSystem
    {
        private const int AutoExposureVectorStride = sizeof(float) * 4;
        private const string BuildHistogramKernelName = "BuildHistogram";
        private const string ResolveExposureKernelName = "ResolveExposure";
        private const string ResolveBasicExposureKernelName = "ResolveBasicExposure";

        internal static readonly int PreExposureBufferId = Shader.PropertyToID("_VividAutoExposurePreExposureBuffer");

        private static readonly AutoExposureHistorySystem s_HistorySystem = new();
        private static readonly Vector4[] s_ExposureBufferData = new Vector4[1];
        private static readonly CameraHistoryBufferAllocator
            s_AutoExposureBufferAllocator = AllocateAutoExposureBuffer;

        private static GraphicsBuffer s_DefaultExposureBuffer;
        private static bool s_Initialized;

        public static bool IsInitialized => s_Initialized;

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#else
        [RuntimeInitializeOnLoadMethod]
#endif
        private static void AutoInitialize()
        {
            Initialize();
        }

        internal static bool SupportsDispatch(ComputeShader computeShader)
        {
            return computeShader != null
                && computeShader.HasKernel(BuildHistogramKernelName)
                && computeShader.HasKernel(ResolveExposureKernelName)
                && computeShader.HasKernel(ResolveBasicExposureKernelName);
        }

        public static void Initialize()
        {
            if (s_Initialized)
                return;

            FrameContextSystem.SubsystemDispose -= OnSubsystemDispose;
            FrameContextSystem.SubsystemDispose += OnSubsystemDispose;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
#endif
            s_Initialized = true;
        }

        internal static void UpdateFrame(ContextContainer frameData, CommandBuffer cmd)
        {
            using (RenderPassProfilingUtility.PrepareFrameSubsystemAutoExposureMarker.Auto())
            {
                if (frameData == null || cmd == null)
                    return;

                PrepareFrame(frameData);
                BindFrameGlobals(cmd, frameData.Get<VividExposureData>());
            }
        }

        public static void Deinitialize()
        {
            if (!s_Initialized && s_DefaultExposureBuffer == null)
                return;

            FrameContextSystem.SubsystemDispose -= OnSubsystemDispose;
#if UNITY_EDITOR
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
#endif
            s_HistorySystem.Dispose();
            s_DefaultExposureBuffer?.Dispose();
            s_DefaultExposureBuffer = null;
            AutoExposureCompensationCurveUtility.Dispose();
            s_Initialized = false;
        }

        private static void OnSubsystemDispose()
        {
            Deinitialize();
        }

#if UNITY_EDITOR
        private static void OnBeforeAssemblyReload()
        {
            Deinitialize();
        }
#endif

        internal static void PrepareFrame(ContextContainer frameData)
        {
            if (!IsInitialized)
                Initialize();

            if (frameData == null)
                return;

            var exposureData = frameData.GetOrCreate<VividExposureData>();
            var cameraData = frameData.Get<VividCameraData>();
            var temporalData = frameData.GetOrCreate<VividTemporalData>();
            var camera = cameraData?.camera;
            var postProcessingAllowed = camera != null && CoreUtils.ArePostProcessesEnabled(camera);
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            var autoExposureCompute = resources?.AutoExposureCompute;

            EnsureDefaultExposureBuffer();
            s_HistorySystem.PurgeDestroyedCameras();

            var settings = postProcessingAllowed
                ? AutoExposureSettingsResolver.Resolve(
                    camera,
                    temporalData != null && temporalData.isFirstFrame,
                    temporalData != null && temporalData.resetPostProcessingHistory)
                : AutoExposureSettingsData.CreateDefault();
            settings = AutoExposureSettingsResolver.ResolvePhysicalCameraFallback(settings, camera);
            var hasAutoExposureCompute = SupportsDispatch(autoExposureCompute);

            var exposureEnabled = postProcessingAllowed
                && settings.enabled
                && camera != null
                && (settings.mode == AutoExposureMode.Manual || hasAutoExposureCompute);
            var autoExposureEnabled = exposureEnabled
                && settings.mode != AutoExposureMode.Manual
                && hasAutoExposureCompute;
            var dlssActive = false;
#if DLSS_PLUGIN_INTEGRATE
            var antialiasingData = frameData.Get<VividAntialiasingData>();
            dlssActive = antialiasingData?.effectiveMode
                == VividAntialiasingMode.DeepLearningSuperSampling;
#endif

            // Histogram/Basic exposure lives only in GPU history. DLSS requires the
            // exact scalar that was already applied to its input color, so do
            // not apply that GPU-only pre-exposure while DLSS owns AA. Manual
            // exposure is CPU-known and can be forwarded without ambiguity.
            var bypassDynamicPreExposureForDlss = dlssActive && autoExposureEnabled;
            var dlssPreExposure = exposureEnabled
                && settings.mode == AutoExposureMode.Manual
                    ? settings.fixedExposureScale
                    : 1f;

            AutoExposureHistoryState state = null;
            if (exposureEnabled)
            {
                state = s_HistorySystem.GetOrCreateBase(camera);
                PrepareAutoExposureHistory(state, camera);

                if (!state.wasEnabledLastFrame
                    || state.lastMode != settings.mode
                    || (temporalData != null && temporalData.resetPostProcessingHistory))
                {
                    state.hasValidHistory = false;
                    settings.forceTarget = 1f;
                }

                var manualCurrentBuffer = state.exposureBufferHistory?.GetCurrent();
                if (settings.mode == AutoExposureMode.Manual
                    && IsValidBuffer(manualCurrentBuffer))
                {
                    WriteExposureBuffer(
                        manualCurrentBuffer,
                        settings.fixedExposureScale,
                        settings.manualAverageSceneLuminance,
                        settings.exposureCompensationAll);
                    state.exposureBufferHistory.MarkWritten();
                    state.hasValidHistory = true;
                    state.wasEnabledLastFrame = true;
                }

                state.lastMode = settings.mode;
            }
            else if (s_HistorySystem.TryGetBase(camera, out state))
            {
                state.hasValidHistory = false;
                state.wasEnabledLastFrame = false;
            }

            var defaultExposureBuffer = s_DefaultExposureBuffer;
            var bufferHistory = exposureEnabled ? state?.exposureBufferHistory : null;
            var textureHistory = exposureEnabled ? state?.exposureTextureHistory : null;
            var historyPreviousBuffer = bufferHistory?.GetPrevious();
            var historyCurrentBuffer = bufferHistory?.GetCurrent();
            var hasAllocatedPreviousBuffer = IsValidBuffer(historyPreviousBuffer);
            var hasAllocatedCurrentBuffer = IsValidBuffer(historyCurrentBuffer);
            var hasValidBufferHistory = AutoExposureHistoryUtility.HasUsableExposureState(
                state?.hasValidHistory == true,
                hasAllocatedPreviousBuffer);
            var hasValidTextureHistory = textureHistory?.IsValid() == true;
            var hasValidHistory = exposureEnabled
                && state != null
                && state.hasValidHistory
                && hasValidBufferHistory;
            var previousExposureBuffer = exposureEnabled && hasAllocatedPreviousBuffer
                ? historyPreviousBuffer
                : defaultExposureBuffer;
            var currentExposureBuffer = exposureEnabled && hasAllocatedCurrentBuffer
                ? historyCurrentBuffer
                : defaultExposureBuffer;
            var frameExposureBuffer = exposureEnabled
                ? settings.mode == AutoExposureMode.Manual
                    ? currentExposureBuffer ?? previousExposureBuffer ?? defaultExposureBuffer
                    : hasValidHistory
                        ? previousExposureBuffer ?? defaultExposureBuffer
                        : defaultExposureBuffer
                : defaultExposureBuffer;
            var preExposureBuffer = bypassDynamicPreExposureForDlss
                ? defaultExposureBuffer
                : exposureEnabled
                && settings.mode == AutoExposureMode.Manual
                && hasAllocatedCurrentBuffer
                    ? historyCurrentBuffer
                    : hasValidHistory && hasAllocatedPreviousBuffer
                        ? historyPreviousBuffer
                        : defaultExposureBuffer;
            var previousExposureTexture = exposureEnabled && textureHistory?.GetPrevious()?.rt != null
                ? textureHistory.GetPrevious().rt
                : null;
            var currentExposureTexture = exposureEnabled && textureHistory?.GetCurrent()?.rt != null
                ? textureHistory.GetCurrent().rt
                : null;
            // DLSS consumes only the previous completed exposure. The current texture is the
            // AutoExposurePass write target later in this frame; publishing it would create a
            // hidden GPU dependency cycle when auto exposure meters the DLSS output.
            var dlssExposureTexture = hasValidHistory && hasValidTextureHistory
                ? previousExposureTexture
                : null;

            exposureData.settings = settings;
            exposureData.defaultExposureBuffer = defaultExposureBuffer;
            exposureData.previousExposureBuffer = previousExposureBuffer;
            exposureData.currentExposureBuffer = currentExposureBuffer;
            exposureData.frameExposureBuffer = frameExposureBuffer;
            exposureData.preExposureBuffer = preExposureBuffer;
            exposureData.previousExposureTexture = previousExposureTexture;
            exposureData.currentExposureTexture = currentExposureTexture;
            exposureData.dlssExposureTexture = dlssExposureTexture;
            exposureData.exposureEnabled = exposureEnabled;
            exposureData.autoExposureEnabled = autoExposureEnabled;
            exposureData.hasValidHistory = hasValidHistory;
            exposureData.dlssPreExposure = dlssPreExposure;
        }

        internal static void CommitFrame(
            Camera camera,
            bool exposureTextureWritten)
        {
            if (!s_HistorySystem.TryGetBase(camera, out var state) || state == null)
                return;

            state.exposureBufferHistory?.MarkWritten();
            if (exposureTextureWritten)
                state.exposureTextureHistory?.MarkWritten();
            state.hasValidHistory = true;
            state.wasEnabledLastFrame = true;
        }

        internal static GraphicsBuffer GetOrCreateDefaultExposureBuffer()
        {
            EnsureDefaultExposureBuffer();
            return s_DefaultExposureBuffer;
        }

        internal static GraphicsBuffer ResolvePreExposureBuffer(VividExposureData exposureData)
        {
            if (exposureData != null)
            {
                if (IsValidBuffer(exposureData.preExposureBuffer))
                    return exposureData.preExposureBuffer;
                if (IsValidBuffer(exposureData.defaultExposureBuffer))
                    return exposureData.defaultExposureBuffer;
            }

            return GetOrCreateDefaultExposureBuffer();
        }

        private static bool IsValidBuffer(GraphicsBuffer buffer)
        {
            return buffer != null && buffer.IsValid();
        }

        private static void BindFrameGlobals(CommandBuffer cmd, VividExposureData exposureData)
        {
            if (cmd == null)
                return;

            var preExposureBuffer = ResolvePreExposureBuffer(exposureData);
            if (IsValidBuffer(preExposureBuffer))
                cmd.SetGlobalBuffer(PreExposureBufferId, preExposureBuffer);
        }

        private static void EnsureDefaultExposureBuffer()
        {
            if (!s_Initialized)
                Initialize();

            if (IsValidBuffer(s_DefaultExposureBuffer)
                && s_DefaultExposureBuffer.count == 1
                && s_DefaultExposureBuffer.stride == AutoExposureVectorStride)
            {
                return;
            }

            s_DefaultExposureBuffer?.Dispose();
            s_DefaultExposureBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                1,
                AutoExposureVectorStride);
            s_DefaultExposureBuffer.name = "VividRP Auto Exposure Default";
            WriteExposureBuffer(s_DefaultExposureBuffer, 1f, AutoExposureSettingsResolver.MiddleGrey, 1f);
        }

        private static void PrepareAutoExposureHistory(AutoExposureHistoryState state, Camera camera)
        {
            if (state == null || camera == null)
                return;

            var cameraHistory = camera.GetVividCameraHistory();
            if (!cameraHistory.IsFrameActive)
            {
                state.exposureBufferHistory = null;
                state.exposureTextureHistory = null;
                return;
            }

            state.exposureBufferHistory = cameraHistory.GetOrCreateBuffer(
                CameraHistoryIds.AutoExposureBuffer,
                2,
                new CameraHistoryBufferDescriptor(
                    1,
                    AutoExposureVectorStride,
                    GraphicsBuffer.Target.Structured),
                s_AutoExposureBufferAllocator);
            state.exposureTextureHistory = cameraHistory.GetOrCreateTexture(
                CameraHistoryIds.AutoExposureTexture,
                2,
                new CameraHistoryTextureDescriptor(
                    1,
                    1,
                    GraphicsFormat.R32G32_SFloat,
                    filterMode: FilterMode.Point,
                    wrapMode: TextureWrapMode.Clamp,
                    enableRandomWrite: true));
        }

        private static GraphicsBuffer AllocateAutoExposureBuffer(
            in CameraHistoryBufferDescriptor descriptor,
            string resourceName,
            int resourceIndex)
        {
            var buffer = new GraphicsBuffer(
                descriptor.Target,
                descriptor.UsageFlags,
                descriptor.Count,
                descriptor.Stride)
            {
                name = resourceName,
            };
            WriteExposureBuffer(buffer, 1f, AutoExposureSettingsResolver.MiddleGrey, 1f);
            return buffer;
        }

        private static void WriteExposureBuffer(GraphicsBuffer buffer, float exposureScale, float averageSceneLuminance, float middleGreyCompensation)
        {
            if (!IsValidBuffer(buffer))
                return;

            s_ExposureBufferData[0] = new Vector4(exposureScale, exposureScale, averageSceneLuminance, middleGreyCompensation);
            buffer.SetData(s_ExposureBufferData);
        }
    }

    internal static class AutoExposureSettingsResolver
    {
        internal const float MiddleGrey = 0.18f;
        internal const float DefaultStartDistance = 1.5f;
        internal const float DefaultLensAttenuation = 0.78f;

        private const float IsoSaturationSpeedConstant = 0.78f;
        private const float PercentToScale = 0.01f;
        private const float MinSpeed = 0.001f;
        private const float FrameTimeEpsilon = 1f / 60f;
        private const float EditorExposureDeltaTime = 0.033f;

        internal static float ResolveExposureDeltaTime(bool isPlaying, float deltaTime)
        {
            // Editor repaints are not simulation frames, so irregular Time.deltaTime
            // must not alter adaptation speed during interactive viewport redraws.
            return isPlaying
                ? Mathf.Max(deltaTime, 1e-6f)
                : EditorExposureDeltaTime;
        }

        internal static AutoExposureSettingsData Resolve(
            Camera camera,
            bool isFirstFrame,
            bool resetHistory = false)
        {
            var settings = AutoExposureSettingsData.CreateDefault();
            var stack = VolumeManager.instance.stack;
            if (stack == null)
                return settings;

            var autoExposure = stack.GetComponent<AutoExposure>();
            if (autoExposure == null)
                return settings;

            return ResolveFromComponent(autoExposure, camera, isFirstFrame || resetHistory);
        }

        internal static AutoExposureSettingsData ResolveFromComponent(
            AutoExposure autoExposure,
            Camera camera,
            bool forceFirstFrame)
        {
            var settings = AutoExposureSettingsData.CreateDefault();
            if (autoExposure == null)
                return settings;

            settings.mode = autoExposure.mode.value;
            settings.applyPhysicalCameraExposure = autoExposure.applyPhysicalCameraExposure.value;
            settings.exposureMeteringMask = autoExposure.exposureMeteringMask.value;
            settings.blackHistogramBucketInfluence = 0f;
            settings.manualEV100 = ResolveManualEV100(
                camera,
                autoExposure.manualEV100.value,
                settings.applyPhysicalCameraExposure);
            settings.targetMidGray = MiddleGrey;
            settings.exposureCompensationSettings = ResolveExposureCompensation(
                autoExposure.exposureCompensation.value);
            settings.exposureCompensationCurveStops = settings.mode == AutoExposureMode.Manual
                ? ResolveExposureCompensationCurveStops(
                    autoExposure.exposureCompensationCurve.value,
                    settings.manualEV100)
                : 0f;
            settings.exposureCompensationAll = ResolveExposureCompensationAll(
                settings.exposureCompensationSettings,
                settings.exposureCompensationCurveStops);
            settings.manualAverageSceneLuminance = ResolveAverageSceneLuminanceFromEV100(
                settings.manualEV100);
            settings.fixedExposureScale = ResolveManualExposureScale(
                settings.manualEV100,
                settings.exposureCompensationAll);

            var curveTextureData = AutoExposureCompensationCurveUtility.Resolve(
                autoExposure.exposureCompensationCurve.value);
            settings.exposureCompensationCurveTexture = curveTextureData.texture;
            settings.exposureCompensationCurveScale = curveTextureData.scale;
            settings.exposureCompensationCurveBias = curveTextureData.bias;
            settings.exposureCompensationCurveEnabled = curveTextureData.enabled;

            if (settings.mode == AutoExposureMode.Manual)
            {
                settings.enabled = autoExposure.enabled.value;
                settings.forceTarget = 1f;
                return settings;
            }

            var usesHistogramPercentiles = settings.mode == AutoExposureMode.Histogram;
            var percentValue = autoExposure.percent.value;
            var exposureHighPercent = usesHistogramPercentiles
                ? Mathf.Clamp(percentValue.y, 1f, 99f) * PercentToScale
                : 1f;
            var exposureLowPercent = usesHistogramPercentiles
                ? Mathf.Min(
                    Mathf.Clamp(percentValue.x, 1f, 99f) * PercentToScale,
                    exposureHighPercent)
                : 0f;
            var maxWhitePointLuminance = ResolveWhitePointLuminanceFromEV100(
                autoExposure.maxEV100.value);
            var minWhitePointLuminance = Mathf.Min(
                ResolveWhitePointLuminanceFromEV100(autoExposure.minEV100.value),
                maxWhitePointLuminance);
            var histogramLogRangeValue = autoExposure.histogramLogRange.value;
            var histogramLogRange = ResolveHistogramLogRangeFromEV100(
                histogramLogRangeValue.x,
                histogramLogRangeValue.y);
            var histogramScaleBias = BuildHistogramScaleBias(
                histogramLogRange.x,
                histogramLogRange.y);
            var validRange = autoExposure.minEV100.value < autoExposure.maxEV100.value;
            var validSpeeds = autoExposure.speedUp.value > 0f
                && autoExposure.speedDown.value > 0f;

            settings.enabled = autoExposure.IsActive();
            settings.exposureLowPercent = exposureLowPercent;
            settings.exposureHighPercent = exposureHighPercent;
            settings.minAverageLuminance = minWhitePointLuminance * MiddleGrey;
            settings.maxAverageLuminance = maxWhitePointLuminance * MiddleGrey;
            settings.deltaTime = ResolveExposureDeltaTime(
                Application.isPlaying,
                Time.deltaTime);
            settings.exposureSpeedUp = Mathf.Max(autoExposure.speedUp.value, MinSpeed);
            settings.exposureSpeedDown = Mathf.Max(autoExposure.speedDown.value, MinSpeed);
            settings.histogramScale = histogramScaleBias.x;
            settings.histogramBias = histogramScaleBias.y;
            settings.luminanceMin = settings.mode == AutoExposureMode.Basic
                ? 1e-4f
                : Mathf.Pow(2f, histogramLogRange.x);
            settings.exponentialUpM = ComputeExponentialTransitionMultiplier(
                settings.exposureSpeedUp,
                DefaultStartDistance);
            settings.exponentialDownM = ComputeExponentialTransitionMultiplier(
                settings.exposureSpeedDown,
                DefaultStartDistance);
            settings.startDistance = DefaultStartDistance;
            settings.forceTarget = forceFirstFrame || !validRange || !validSpeeds ? 1f : 0f;
            return settings;
        }

        internal static float ResolveExposureCompensation(float compensationStops)
        {
            return Mathf.Pow(2f, compensationStops);
        }

        internal static float ResolveExposureCompensationCurveStops(AnimationCurve curve, float averageSceneEV100)
        {
            if (!HasExposureCompensationCurve(curve))
                return 0f;

            return curve.Evaluate(averageSceneEV100);
        }

        internal static float ResolveExposureCompensationAll(float exposureCompensationSettings, float exposureCompensationCurveStops)
        {
            return exposureCompensationSettings * Mathf.Pow(2f, exposureCompensationCurveStops);
        }

        internal static AutoExposureSettingsData ResolvePhysicalCameraFallback(AutoExposureSettingsData settings, Camera camera)
        {
            if (settings.enabled || camera == null || !camera.usePhysicalProperties)
                return settings;

            settings.enabled = true;
            settings.mode = AutoExposureMode.Manual;
            settings.applyPhysicalCameraExposure = true;
            settings.manualEV100 = ResolvePhysicalCameraEV100(camera);
            settings.exposureCompensationSettings = 1f;
            settings.exposureCompensationCurveStops = 0f;
            settings.exposureCompensationAll = 1f;
            settings.manualAverageSceneLuminance = ResolveAverageSceneLuminanceFromEV100(settings.manualEV100);
            settings.fixedExposureScale = ResolveManualExposureScale(settings.manualEV100, settings.exposureCompensationAll);
            settings.targetMidGray = MiddleGrey;
            settings.forceTarget = 1f;
            return settings;
        }

        internal static float ResolveManualEV100(Camera camera, float manualEV100, bool applyPhysicalCameraExposure)
        {
            if (!applyPhysicalCameraExposure)
                return manualEV100;

            return ResolvePhysicalCameraEV100(camera);
        }

        internal static float ResolvePhysicalCameraEV100(Camera camera)
        {
            if (camera == null)
                return 0f;

            var aperture = Mathf.Max(camera.aperture, 1e-4f);
            var shutterSpeed = Mathf.Max(camera.shutterSpeed, 1e-6f);
            var iso = Mathf.Max((float)camera.iso, 1f);
            return ColorUtils.ComputeEV100(aperture, shutterSpeed, iso);
        }

        internal static float ResolveLuminanceMaxFromLensAttenuation(float lensAttenuation = DefaultLensAttenuation)
        {
            return IsoSaturationSpeedConstant / Mathf.Max(lensAttenuation, 0.01f);
        }

        internal static float ResolveWhitePointLuminanceFromEV100(float ev100)
        {
            return ResolveLuminanceMaxFromLensAttenuation() * Mathf.Pow(2f, ev100);
        }

        internal static float ResolveLog2LuminanceFromEV100(float ev100)
        {
            return ev100 + Mathf.Log(ResolveLuminanceMaxFromLensAttenuation(), 2f);
        }

        internal static Vector2 ResolveHistogramLogRangeFromEV100(float histogramMinEV100, float histogramMaxEV100)
        {
            var histogramLogMax = ResolveLog2LuminanceFromEV100(histogramMaxEV100);
            var histogramLogMin = Mathf.Min(
                ResolveLog2LuminanceFromEV100(histogramMinEV100),
                histogramLogMax - 1f);
            return new Vector2(histogramLogMin, histogramLogMax);
        }

        internal static float ResolveAverageSceneLuminanceFromEV100(float ev100)
        {
            return ResolveWhitePointLuminanceFromEV100(ev100) * MiddleGrey;
        }

        internal static float ResolveAverageSceneEV100FromLuminance(float averageSceneLuminance)
        {
            var luminanceMax = ResolveLuminanceMaxFromLensAttenuation();
            var normalizedLuminance = averageSceneLuminance / Mathf.Max(MiddleGrey * luminanceMax, 1e-6f);
            return Mathf.Log(Mathf.Max(normalizedLuminance, 1e-6f), 2f);
        }

        internal static float ResolveManualExposureScale(float ev100, float exposureCompensation)
        {
            var whitePointLuminance = ResolveWhitePointLuminanceFromEV100(ev100);
            return exposureCompensation / Mathf.Max(whitePointLuminance, 1e-6f);
        }

        internal static bool HasExposureCompensationCurve(AnimationCurve curve)
        {
            if (curve == null || curve.length == 0)
                return false;

            var curveDomain = ResolveExposureCompensationCurveDomain(curve);
            for (var keyIndex = 0; keyIndex < curve.length; keyIndex++)
            {
                if (Mathf.Abs(curve[keyIndex].value) > 1e-3f)
                    return true;
            }

            const int sampleCount = 17;

            for (var sampleIndex = 0; sampleIndex < sampleCount; sampleIndex++)
            {
                var sampleT = sampleCount == 1 ? 0f : sampleIndex / (float)(sampleCount - 1);
                var ev100 = Mathf.Lerp(curveDomain.x, curveDomain.y, sampleT);
                if (Mathf.Abs(curve.Evaluate(ev100)) > 1e-3f)
                    return true;
            }

            return false;
        }

        internal static Vector2 ResolveExposureCompensationCurveDomain(AnimationCurve curve)
        {
            if (curve == null || curve.length == 0)
            {
                return new Vector2(
                    AutoExposureCompensationCurveUtility.DefaultCurveMinEV100,
                    AutoExposureCompensationCurveUtility.DefaultCurveMaxEV100);
            }

            var firstKey = curve[0];
            var minEV100 = firstKey.time;
            var maxEV100 = firstKey.time;

            for (var keyIndex = 1; keyIndex < curve.length; keyIndex++)
            {
                var key = curve[keyIndex];
                minEV100 = Mathf.Min(minEV100, key.time);
                maxEV100 = Mathf.Max(maxEV100, key.time);
            }

            if (Mathf.Abs(maxEV100 - minEV100) < 1e-3f)
            {
                minEV100 -= 1f;
                maxEV100 += 1f;
            }

            return new Vector2(minEV100, maxEV100);
        }

        internal static Vector2 BuildHistogramScaleBiasFromEV100(float histogramMinEV100, float histogramMaxEV100)
        {
            var histogramLogRange = ResolveHistogramLogRangeFromEV100(histogramMinEV100, histogramMaxEV100);
            return BuildHistogramScaleBias(histogramLogRange.x, histogramLogRange.y);
        }

        internal static Vector2 BuildHistogramScaleBias(float histogramLogMin, float histogramLogMax)
        {
            var resolvedLogMax = Mathf.Max(histogramLogMax, histogramLogMin + 1e-4f);
            var resolvedLogMin = Mathf.Min(histogramLogMin, resolvedLogMax - 1e-4f);
            var histogramDelta = Mathf.Max(resolvedLogMax - resolvedLogMin, 1e-4f);
            var histogramScale = 1f / histogramDelta;
            var histogramBias = -resolvedLogMin * histogramScale;
            return new Vector2(histogramScale, histogramBias);
        }

        internal static float ComputeExponentialTransitionMultiplier(float adaptationSpeed, float startDistance)
        {
            var safeSpeed = Mathf.Max(adaptationSpeed, MinSpeed);
            var startTime = startDistance / safeSpeed;
            var denominator = (1f - Mathf.Pow(2f, -FrameTimeEpsilon * safeSpeed)) * startTime;
            return denominator > 1e-6f ? FrameTimeEpsilon / denominator : 1f;
        }
    }

    internal readonly struct AutoExposureExposureState
    {
        public readonly float currentExposureScale;
        public readonly float targetExposureScale;
        public readonly float averageSceneLuminance;
        public readonly float middleGreyCompensation;

        public AutoExposureExposureState(
            float currentExposureScale,
            float targetExposureScale,
            float averageSceneLuminance,
            float middleGreyCompensation)
        {
            this.currentExposureScale = currentExposureScale;
            this.targetExposureScale = targetExposureScale;
            this.averageSceneLuminance = averageSceneLuminance;
            this.middleGreyCompensation = middleGreyCompensation;
        }

        public Vector4 ToVector4()
        {
            return new Vector4(
                currentExposureScale,
                targetExposureScale,
                averageSceneLuminance,
                middleGreyCompensation);
        }

        public static AutoExposureExposureState FromVector4(Vector4 value)
        {
            return new AutoExposureExposureState(value.x, value.y, value.z, value.w);
        }
    }

    internal static class AutoExposureReferenceSolver
    {
        internal const int HistogramBinCount = 64;

        private const float Epsilon = 1e-4f;

        internal static bool TryResolveAverageSceneLuminance(
            IReadOnlyList<uint> histogram,
            float lowPercent,
            float highPercent,
            float histogramScale,
            float histogramBias,
            out float averageSceneLuminance)
        {
            averageSceneLuminance = AutoExposureSettingsResolver.MiddleGrey;
            if (histogram == null)
                return false;

            var histogramSum = 0f;
            for (var bucketIndex = 0; bucketIndex < HistogramBinCount; bucketIndex++)
                histogramSum += ResolveHistogramBucketValue(histogram, bucketIndex);

            if (histogramSum <= Epsilon)
            {
                averageSceneLuminance = 1f;
                return true;
            }

            var minFractionSum = histogramSum * lowPercent;
            var maxFractionSum = histogramSum * highPercent;
            var weightedLogLuminanceSum = 0f;
            var weightedSampleCount = 0f;

            for (var bucketIndex = 0; bucketIndex < HistogramBinCount; bucketIndex++)
            {
                var localValue = ResolveHistogramBucketValue(histogram, bucketIndex);

                var subtractedLow = Mathf.Min(localValue, minFractionSum);
                localValue -= subtractedLow;
                minFractionSum -= subtractedLow;
                maxFractionSum -= subtractedLow;

                localValue = Mathf.Min(localValue, maxFractionSum);
                maxFractionSum -= localValue;

                var histogramPosition = bucketIndex / (float)(HistogramBinCount - 1);
                var logLuminance = ResolveLogLuminanceFromHistogramPosition(histogramPosition, histogramScale, histogramBias);
                weightedLogLuminanceSum += logLuminance * localValue;
                weightedSampleCount += localValue;
            }

            var averageLogLuminance = weightedLogLuminanceSum / Mathf.Max(weightedSampleCount, Epsilon);
            averageSceneLuminance = Mathf.Pow(2f, averageLogLuminance);
            return true;
        }

        internal static bool TryResolveBasicAverageSceneLuminance(
            IReadOnlyList<uint> accumulator,
            float histogramScale,
            float histogramBias,
            out float averageSceneLuminance)
        {
            averageSceneLuminance = AutoExposureSettingsResolver.MiddleGrey;
            if (accumulator == null || accumulator.Count < 2)
                return false;

            var weightedScaledLogLuminance = UIntBitsToFloat(accumulator[0]);
            var totalWeight = Mathf.Max(UIntBitsToFloat(accumulator[1]), 1e-10f);
            var averageScaledLogLuminance = weightedScaledLogLuminance / totalWeight;
            var averageLogLuminance = ResolveLogLuminanceFromHistogramPosition(
                averageScaledLogLuminance,
                histogramScale,
                histogramBias);
            averageSceneLuminance = Mathf.Pow(2f, averageLogLuminance);
            return true;
        }

        internal static AutoExposureExposureState ResolveExposureState(
            IReadOnlyList<uint> histogram,
            in AutoExposureSettingsData settings,
            Vector4 previousExposureState)
        {
            var previousState = AutoExposureExposureState.FromVector4(previousExposureState);
            float averageSceneLuminance;
            bool resolvedAverageSceneLuminance;
            if (settings.mode == AutoExposureMode.Basic)
            {
                resolvedAverageSceneLuminance = TryResolveBasicAverageSceneLuminance(
                    histogram,
                    settings.histogramScale,
                    settings.histogramBias,
                    out averageSceneLuminance);
            }
            else
            {
                resolvedAverageSceneLuminance = TryResolveAverageSceneLuminance(
                    histogram,
                    settings.exposureLowPercent,
                    settings.exposureHighPercent,
                    settings.histogramScale,
                    settings.histogramBias,
                    out averageSceneLuminance);
            }

            if (!resolvedAverageSceneLuminance)
            {
                return previousState;
            }

            var targetAverageLuminance = Mathf.Clamp(
                averageSceneLuminance,
                settings.minAverageLuminance,
                settings.maxAverageLuminance);
            var targetExposure = targetAverageLuminance / AutoExposureSettingsResolver.MiddleGrey;

            // Matches UE EyeAdaptationCommon: evaluate the compensation curve LUT
            // on the current frame's AverageSceneLuminance.
            var curveCompensationLinear = SampleExposureCompensationFromCurveLUT(
                averageSceneLuminance,
                settings);
            var middleGreyExposureCompensation =
                settings.exposureCompensationSettings * curveCompensationLinear;
            var oldExposure = middleGreyExposureCompensation
                / Mathf.Max(previousState.currentExposureScale, Epsilon);
            var estimatedExposure = ComputeAdaptedExposure(oldExposure, targetExposure, settings);
            var smoothedExposure = Mathf.Clamp(
                estimatedExposure,
                settings.minAverageLuminance / AutoExposureSettingsResolver.MiddleGrey,
                settings.maxAverageLuminance / AutoExposureSettingsResolver.MiddleGrey);

            var smoothedExposureScale = middleGreyExposureCompensation / Mathf.Max(smoothedExposure, Epsilon);
            var targetExposureScale = middleGreyExposureCompensation / Mathf.Max(targetExposure, Epsilon);
            return new AutoExposureExposureState(
                smoothedExposureScale,
                targetExposureScale,
                averageSceneLuminance,
                middleGreyExposureCompensation);
        }

        private static float ResolveHistogramBucketValue(IReadOnlyList<uint> histogram, int bucketIndex)
        {
            if (histogram == null || bucketIndex < 0 || bucketIndex >= histogram.Count)
                return 0f;

            return histogram[bucketIndex];
        }

        private static float UIntBitsToFloat(uint value)
        {
            return BitConverter.Int32BitsToSingle(unchecked((int)value));
        }

        private static float ResolveLogLuminanceFromHistogramPosition(float histogramPosition, float histogramScale, float histogramBias)
        {
            return (histogramPosition - histogramBias) / Mathf.Max(histogramScale, Epsilon);
        }

        private static float ComputeAdaptedExposure(float oldExposure, float targetExposure, in AutoExposureSettingsData settings)
        {
            var logTargetExposure = Mathf.Log(Mathf.Max(targetExposure, Epsilon), 2f);
            var logOldExposure = Mathf.Log(Mathf.Max(oldExposure, Epsilon), 2f);
            var logDiff = logTargetExposure - logOldExposure;
            var adaptationSpeed = logDiff > 0f ? settings.exposureSpeedUp : settings.exposureSpeedDown;
            var slopeModifier = logDiff > 0f ? settings.exponentialUpM : settings.exponentialDownM;
            var absLogDiff = Mathf.Abs(logDiff);

            var exponential = ExponentialAdaption(
                logOldExposure,
                logTargetExposure,
                settings.deltaTime,
                adaptationSpeed,
                slopeModifier);
            var linear = LinearAdaption(
                logOldExposure,
                logTargetExposure,
                settings.deltaTime,
                adaptationSpeed);
            var adaptedLogExposure = absLogDiff > settings.startDistance ? linear : exponential;
            var adaptedExposure = Mathf.Pow(2f, adaptedLogExposure);
            return Mathf.Lerp(adaptedExposure, targetExposure, settings.forceTarget);
        }

        private static float ExponentialAdaption(float current, float target, float frameTime, float adaptationSpeed, float slopeModifier)
        {
            var factor = 1f - Mathf.Pow(2f, -frameTime * adaptationSpeed);
            return current + (target - current) * factor * slopeModifier;
        }

        private static float LinearAdaption(float current, float target, float frameTime, float adaptationSpeed)
        {
            var offset = frameTime * adaptationSpeed;
            return current < target
                ? Mathf.Min(target, current + offset)
                : Mathf.Max(target, current - offset);
        }

        internal static float SampleCurveTextureBilinearGpuExact(Texture2D curveTexture, float lutU)
        {
            if (curveTexture == null || curveTexture.width <= 0)
                return 1f;

            // Match D3D12/Vulkan/Metal SampleLevel(sampler_LinearClamp, float2(lutU, 0.5), 0):
            // hardware bilinear maps texel i center to (i + 0.5) / width.
            var sampleX = Mathf.Clamp(lutU * curveTexture.width - 0.5f, 0f, curveTexture.width - 1f);
            var x0 = Mathf.FloorToInt(sampleX);
            var x1 = Mathf.Min(x0 + 1, curveTexture.width - 1);
            var frac = sampleX - x0;
            return Mathf.Lerp(curveTexture.GetPixel(x0, 0).r, curveTexture.GetPixel(x1, 0).r, frac);
        }

        private static float SampleExposureCompensationFromCurveLUT(float averageSceneLuminance, in AutoExposureSettingsData settings)
        {
            if (averageSceneLuminance <= 0f
                || !settings.exposureCompensationCurveEnabled
                || settings.exposureCompensationCurveTexture == null
                || settings.exposureCompensationCurveTexture is not Texture2D curveTexture)
            {
                return 1f;
            }

            var averageSceneEV100 = AutoExposureSettingsResolver.ResolveAverageSceneEV100FromLuminance(averageSceneLuminance);
            var lutU = averageSceneEV100 * settings.exposureCompensationCurveScale
                + settings.exposureCompensationCurveBias;
            return SampleCurveTextureBilinearGpuExact(curveTexture, lutU);
        }
    }

    internal readonly struct AutoExposureCompensationCurveTextureData
    {
        public readonly Texture texture;
        public readonly float scale;
        public readonly float bias;
        public readonly bool enabled;

        public AutoExposureCompensationCurveTextureData(Texture texture, float scale, float bias, bool enabled)
        {
            this.texture = texture;
            this.scale = scale;
            this.bias = bias;
            this.enabled = enabled;
        }
    }

    internal static class AutoExposureCompensationCurveUtility
    {
        internal const int CurveSampleCount = 256;

        internal const float DefaultCurveMinEV100 = -16f;
        internal const float DefaultCurveMaxEV100 = 16f;
        internal const float DefaultCurveRange = DefaultCurveMaxEV100 - DefaultCurveMinEV100;

        private static readonly Color[] s_CurveSamples = new Color[CurveSampleCount];

        private static Texture2D s_CurveTexture;
        private static int s_CachedCurveHash;
        private static bool s_HasCachedCurve;
        private static Vector2 s_CachedCurveDomain = new(DefaultCurveMinEV100, DefaultCurveMaxEV100);

        // Matches UE GetExposureCompensationCurveLUTScaleBias() verbatim:
        // Scale = (NumSamples - 1) / (NumSamples * (MaxX - MinX))
        // Bias  = (0.5 / NumSamples) - (MinX * Scale)
        internal static Vector2 ComputeScaleBias(float minEV100, float maxEV100)
        {
            var range = Mathf.Max(maxEV100 - minEV100, 1e-4f);
            var scale = (CurveSampleCount - 1) / (CurveSampleCount * range);
            var bias = (0.5f / CurveSampleCount) - (minEV100 * scale);
            return new Vector2(scale, bias);
        }

        internal static AutoExposureCompensationCurveTextureData Resolve(AnimationCurve curve)
        {
            if (!AutoExposureSettingsResolver.HasExposureCompensationCurve(curve))
            {
                var defaultScaleBias = ComputeScaleBias(DefaultCurveMinEV100, DefaultCurveMaxEV100);
                return new AutoExposureCompensationCurveTextureData(
                    Texture2D.whiteTexture,
                    defaultScaleBias.x,
                    defaultScaleBias.y,
                    false);
            }

            EnsureCurveTexture();

            var curveDomain = AutoExposureSettingsResolver.ResolveExposureCompensationCurveDomain(curve);
            var curveHash = ComputeCurveHash(curve, curveDomain);

            if (!s_HasCachedCurve || curveHash != s_CachedCurveHash)
            {
                RebuildCurveTexture(curve, curveDomain);
                s_CachedCurveHash = curveHash;
                s_CachedCurveDomain = curveDomain;
                s_HasCachedCurve = true;
            }

            var scaleBias = ComputeScaleBias(s_CachedCurveDomain.x, s_CachedCurveDomain.y);
            return new AutoExposureCompensationCurveTextureData(
                s_CurveTexture,
                scaleBias.x,
                scaleBias.y,
                true);
        }

        internal static void Dispose()
        {
            CoreUtils.Destroy(s_CurveTexture);
            s_CurveTexture = null;
            s_CachedCurveHash = 0;
            s_HasCachedCurve = false;
            s_CachedCurveDomain = new Vector2(DefaultCurveMinEV100, DefaultCurveMaxEV100);
        }

        private static void EnsureCurveTexture()
        {
            if (s_CurveTexture != null)
                return;

            s_CurveTexture = new Texture2D(CurveSampleCount, 1, TextureFormat.RGBAFloat, false, true)
            {
                name = "VividRP Auto Exposure Compensation Curve",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        private static void RebuildCurveTexture(AnimationCurve curve, Vector2 curveDomain)
        {
            // Matches UE CreateCurveLUT(): bake exp2(Bias) at evenly spaced samples across [MinX, MaxX].
            var delta = (curveDomain.y - curveDomain.x) / (CurveSampleCount - 1);
            for (var sampleIndex = 0; sampleIndex < CurveSampleCount; sampleIndex++)
            {
                var ev100 = curveDomain.x + delta * sampleIndex;
                var curveStops = curve.Evaluate(ev100);
                var linearMultiplier = Mathf.Pow(2f, curveStops);
                s_CurveSamples[sampleIndex] = new Color(linearMultiplier, 0f, 0f, 0f);
            }

            s_CurveTexture.SetPixels(s_CurveSamples);
            s_CurveTexture.Apply(false, false);
        }

        private static int ComputeCurveHash(AnimationCurve curve, Vector2 curveDomain)
        {
            unchecked
            {
                var hash = 17;
                hash = hash * 31 + curveDomain.x.GetHashCode();
                hash = hash * 31 + curveDomain.y.GetHashCode();
                hash = hash * 31 + curve.preWrapMode.GetHashCode();
                hash = hash * 31 + curve.postWrapMode.GetHashCode();

                hash = hash * 31 + curve.length;

                for (var keyIndex = 0; keyIndex < curve.length; keyIndex++)
                {
                    var key = curve[keyIndex];
                    hash = hash * 31 + key.time.GetHashCode();
                    hash = hash * 31 + key.value.GetHashCode();
                    hash = hash * 31 + key.inTangent.GetHashCode();
                    hash = hash * 31 + key.outTangent.GetHashCode();
                    hash = hash * 31 + key.inWeight.GetHashCode();
                    hash = hash * 31 + key.outWeight.GetHashCode();
                    hash = hash * 31 + key.weightedMode.GetHashCode();
                }

                return hash;
            }
        }
    }
}
