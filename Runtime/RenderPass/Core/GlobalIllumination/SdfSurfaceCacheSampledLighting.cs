using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    /// <summary>
    /// Manages local-light uploads and world-space Onion ReGIR builds for Lumen Surface Cache
    /// sampled direct lighting (single-pass multi-iteration RIS).
    /// </summary>
    internal sealed class SdfSurfaceCacheSampledLighting : IDisposable
    {
        internal const int DirectEvalLightThreshold = 4;
        internal const int DefaultLocalIterations = 4;
        internal const int DefaultLocalCandidates = 4;

        private const string BuildKernelName = "ReGIRGridBuild";
        private const string PrepareLightPdfKernelName = "ReGIRPrepareLightPdf";
        private const string ReduceLightPdfKernelName = "ReGIRReduceLightPdf";
        private const string PresampleLocalLightsKernelName = "ReGIRPresampleLocalLights";

        private static readonly ProfilingSampler ReGIRBuildSampler = new("Lumen Surface Cache ReGIR Build");

        private static readonly int ReGIRLightsId = Shader.PropertyToID("_ReGIRLights");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int ReGIRLightSlotsId = Shader.PropertyToID("_ReGIRLightSlots");
        private static readonly int ReGIRUseResidentLightPoolId = Shader.PropertyToID("_ReGIRUseResidentLightPool");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int ReGIRParametersId = Shader.PropertyToID("_ReGIRParameters");
        private static readonly int ReGIRReservoirsId = Shader.PropertyToID("_ReGIRReservoirs");
        private static readonly int ReGIRLightPdfTextureId = Shader.PropertyToID("_ReGIRLightPdfTexture");
        private static readonly int ReGIRLightPdfMipInputId = Shader.PropertyToID("_ReGIRLightPdfMipInput");
        private static readonly int ReGIRLightPdfMipOutputId = Shader.PropertyToID("_ReGIRLightPdfMipOutput");
        private static readonly int ReGIRLightPdfSourceMipId = Shader.PropertyToID("_ReGIRLightPdfSourceMip");
        private static readonly int ReGIRPresampledLightsId = Shader.PropertyToID("_ReGIRPresampledLights");

        private static readonly int SampledLightingLocalIterationsId = Shader.PropertyToID("_SdfSampledLightingLocalIterations");
        private static readonly int SampledLightingLocalCandidatesId = Shader.PropertyToID("_SdfSampledLightingLocalCandidates");
        private static readonly int SampledLightingEvaluateAllId = Shader.PropertyToID("_SdfSampledLightingEvaluateAll");
        private static readonly int SampledLightingUseReGIRId = Shader.PropertyToID("_SdfSampledLightingUseReGIR");
        private static readonly int SampledLightingFrameId = Shader.PropertyToID("_SdfSampledLightingFrame");
        private static readonly int SampledLightingAccumulateId = Shader.PropertyToID("_SdfSampledLightingAccumulate");
        private static readonly int AccelerationStructureId = Shader.PropertyToID("_AccelerationStructure");

#if UNITY_EDITOR
        // -1 = auto (direct eval <= 4 lights, Onion ReGIR RIS > 4 lights),
        //  0 = force Onion ReGIR RIS even for <= 4 lights,
        //  1 = force EvaluateAllLights golden reference.
        internal static int EditorEvaluateAllLightsOverride = -1;
        internal static RayTracingAccelerationStructure EditorRayTracingAccelerationStructureOverride;
#endif

        private ComputeShader m_ReGIRGridBuildCompute;
        private int m_PrepareLightPdfKernel = -1;
        private int m_ReduceLightPdfKernel = -1;
        private int m_PresampleLocalLightsKernel = -1;
        private int m_BuildKernel = -1;

        private GraphicsBuffer m_LightBuffer;
        private GraphicsBuffer m_ParameterBuffer;
        private GraphicsBuffer m_ReservoirBuffer;
        private GraphicsBuffer m_PresampledLightBuffer;
        private GraphicsBuffer m_FallbackShadingBuffer;
        private GraphicsBuffer m_FallbackUintBuffer;
        private GraphicsBuffer m_ActiveShadingBuffer;
        private GraphicsBuffer m_ActiveReGIRSlotsBuffer;
        private bool m_UseResidentLightPool;
        private int m_LocalLightTotalCapacity;
        private RTHandle m_LightPdfTexture;
        private TextureHandle m_LightPdfHandle;

        private NativeArray<VividReGIRLightData> m_LightUploadData;
        private NativeArray<VividReGIRParameters> m_ParameterUploadData;
        private VividLightData m_FrameLightData;
        private VividRayTracingSettingsData m_FrameRayTracingData;

        private int m_LightPdfTextureSize;
        private int m_LightPdfTexelCount;
        private int m_LightPdfMipCount;
        private int m_LightPdfPrepareDispatchGroupCount;
        private int m_PresampledLightDispatchGroupCount;
        private int m_BuildDispatchGroupCount;
        private bool m_GpuPrepared;

        // Two-level static ReGIR cache:
        // Level 1 caches Light PDF mip pyramid + 128x1024 presampled light table when lights are unchanged.
        // Level 2 additionally caches Onion ReGIR cell reservoirs while the camera remains within deadzone.
        private bool m_HasValidLightPdfCache;
        private bool m_HasValidOnionCache;
        private ulong m_CachedLightHash;
        private int m_CachedLightCount;
        private bool m_CachedUseResidentPool;
        private GraphicsBuffer m_CachedShadingBuffer;
        private GraphicsBuffer m_CachedReGIRSlotsBuffer;
        private int m_CachedLightPdfTextureSize;
        private int m_CachedLightPdfMipCount;
        private int m_CachedPresampledCount;
        private int m_CachedReservoirCount;
        private Vector3 m_CachedOnionCenterWS;
        private VividReGIRParameters m_CachedOnionParameters;
        private bool m_NeedsLightPdfRebuild;
        private bool m_NeedsOnionGridRebuild;

        internal bool IsSupported => m_ReGIRGridBuildCompute != null && m_BuildKernel >= 0;
        internal bool HasLocalLights { get; private set; }
        internal int LocalLightCount { get; private set; }
        internal bool EvaluateAllLights { get; private set; }
        internal bool UseReGIR { get; private set; }
        internal bool NeedsReGIRBuild { get; private set; }
        internal bool UseHardwareRayTracing { get; private set; }
        internal int LocalIterations { get; private set; } = DefaultLocalIterations;
        internal int LocalCandidates { get; private set; } = DefaultLocalCandidates;
        internal ulong LightStateHash { get; private set; }
        internal uint ModeKey { get; private set; }

        internal void Initialize(VividRPCoreResources resources)
        {
            m_ReGIRGridBuildCompute = resources != null ? resources.ReGIRGridBuildCompute : null;
            m_PrepareLightPdfKernel = -1;
            m_ReduceLightPdfKernel = -1;
            m_PresampleLocalLightsKernel = -1;
            m_BuildKernel = -1;
            if (m_ReGIRGridBuildCompute == null)
                return;

            m_PrepareLightPdfKernel = TryFindKernel(m_ReGIRGridBuildCompute, PrepareLightPdfKernelName);
            m_ReduceLightPdfKernel = TryFindKernel(m_ReGIRGridBuildCompute, ReduceLightPdfKernelName);
            m_PresampleLocalLightsKernel = TryFindKernel(m_ReGIRGridBuildCompute, PresampleLocalLightsKernelName);
            m_BuildKernel = TryFindKernel(m_ReGIRGridBuildCompute, BuildKernelName);
            if (m_PrepareLightPdfKernel < 0
                || m_ReduceLightPdfKernel < 0
                || m_PresampleLocalLightsKernel < 0
                || m_BuildKernel < 0)
            {
                m_ReGIRGridBuildCompute = null;
                m_PrepareLightPdfKernel = -1;
                m_ReduceLightPdfKernel = -1;
                m_PresampleLocalLightsKernel = -1;
                m_BuildKernel = -1;
            }
        }

        internal void PrepareLightState(
            ContextContainer frameData,
            bool enabled = true,
            bool allowHardwareRayTracing = true,
            bool rayQueryKernelAvailable = false,
            int localIterations = DefaultLocalIterations,
            int localCandidates = DefaultLocalCandidates)
        {
            HasLocalLights = false;
            LocalLightCount = 0;
            EvaluateAllLights = false;
            UseReGIR = false;
            NeedsReGIRBuild = false;
            m_NeedsLightPdfRebuild = false;
            m_NeedsOnionGridRebuild = false;
            UseHardwareRayTracing = false;
            LocalIterations = Mathf.Clamp(localIterations, 1, 8);
            LocalCandidates = Mathf.Clamp(localCandidates, 1, 16);
            LightStateHash = 0UL;
            ModeKey = 0u;
            m_GpuPrepared = false;
            m_LightPdfHandle = default;
            m_FrameLightData = null;
            m_FrameRayTracingData = null;
            m_UseResidentLightPool = false;
            m_LocalLightTotalCapacity = 0;
            m_ActiveShadingBuffer = null;
            m_ActiveReGIRSlotsBuffer = null;

            if (!enabled || frameData == null)
                return;

            var cameraData = frameData.Contains<VividCameraData>() ? frameData.Get<VividCameraData>() : null;
            var camera = cameraData?.camera;
            int count = 0;
            ulong lightHash = 0UL;
            VividLightData lightData = null;

            if (camera != null
                && Lighting.VividLightSystem.CompleteCullForCamera(camera, cameraData.frameIndex, out var cullState))
            {
                var shadingBuf = Lighting.VividLightSystem.BufferSet?.LocalLightShadingBuffer;
                var scene = Lighting.VividLightSystem.Scene;
                if (shadingBuf != null && shadingBuf.IsValid() && scene != null)
                {
                    m_UseResidentLightPool = true;
                    count = Mathf.Max(0, cullState.Summary.ReGIRLightCount);
                    if (count <= 0)
                        return;
                    m_ActiveShadingBuffer = shadingBuf;
                    m_ActiveReGIRSlotsBuffer = cullState.ReGIRLightSlotsBuffer;
                    m_LocalLightTotalCapacity = scene.TotalCapacity;
                    lightHash = ComputeResidentLightHash(scene.LocalLightRevision, cullState.ReGIRLightSlots, count);
                }
            }

            if (!m_UseResidentLightPool)
            {
                lightData = frameData.GetOrCreate<VividLightData>();
                lightData.CompleteReGIRPrepare();
                count = lightData.reGIRLights != null
                    ? Mathf.Clamp(lightData.reGIRLightCount, 0, lightData.reGIRLights.Length)
                    : 0;
                if (count <= 0)
                    return;
                lightHash = ComputeLocalLightHash(lightData.reGIRLights, count);
            }

            bool hasRtasCandidate = false;
            if (allowHardwareRayTracing && rayQueryKernelAvailable && SystemInfo.supportsInlineRayTracing)
            {
#if UNITY_EDITOR
                if (EditorRayTracingAccelerationStructureOverride != null)
                    hasRtasCandidate = true;
#endif
                if (!hasRtasCandidate && frameData.Contains<VividRayTracingSettingsData>())
                {
                    m_FrameRayTracingData = frameData.Get<VividRayTracingSettingsData>();
                    hasRtasCandidate = m_FrameRayTracingData != null
                        && m_FrameRayTracingData.sceneAccelerationStructure != null;
                }
            }

            bool evaluateAll = ResolveEvaluateAll(count);
            HasLocalLights = true;
            LocalLightCount = count;
            EvaluateAllLights = evaluateAll;
            UseHardwareRayTracing = hasRtasCandidate;
            LightStateHash = lightHash;
            ModeKey = BuildModeKey(evaluateAll, hasRtasCandidate, LocalIterations, LocalCandidates);
            m_FrameLightData = lightData;
        }

        internal RayTracingAccelerationStructure ResolveBuiltAccelerationStructure()
        {
            if (!UseHardwareRayTracing)
                return null;

#if UNITY_EDITOR
            if (EditorRayTracingAccelerationStructureOverride != null)
                return EditorRayTracingAccelerationStructureOverride;
#endif
            if (m_FrameRayTracingData != null
                && m_FrameRayTracingData.hasBuiltAccelerationStructure
                && m_FrameRayTracingData.sceneAccelerationStructure != null)
            {
                return m_FrameRayTracingData.sceneAccelerationStructure;
            }

            return null;
        }

        internal void PrepareGpuResources(IRenderPass pass, Camera camera, uint frameIndex)
        {
            m_GpuPrepared = false;
            UseReGIR = false;
            NeedsReGIRBuild = false;
            m_NeedsLightPdfRebuild = false;
            m_NeedsOnionGridRebuild = false;
            m_LightPdfHandle = default;

            if (!HasLocalLights || LocalLightCount <= 0)
                return;
            if (!m_UseResidentLightPool && (m_FrameLightData == null || m_FrameLightData.reGIRLights == null))
                return;
            if (m_UseResidentLightPool && (m_ActiveShadingBuffer == null || !m_ActiveShadingBuffer.IsValid()
                    || m_ActiveReGIRSlotsBuffer == null || !m_ActiveReGIRSlotsBuffer.IsValid()))
                return;

            bool useReGIR = !EvaluateAllLights && IsSupported;
            VividReGIRParameters parameters;
            int reservoirCount;
            int presampledCount;
            bool uploadParameters = true;
            bool uploadLightBuffer = !m_UseResidentLightPool;
            if (useReGIR)
            {
                Vector3 centerWS = camera != null ? camera.transform.position : Vector3.zero;
                parameters = CreateOnionParameters(
                    centerWS,
                    LocalLightCount,
                    frameIndex,
                    out m_LightPdfTextureSize,
                    out m_LightPdfTexelCount,
                    out m_LightPdfMipCount);
                reservoirCount = Mathf.Max(1, (int)Math.Min(parameters.slotCount, int.MaxValue));
                presampledCount = ReGIRGridBuildPass.DefaultPresampledLightTileSize * ReGIRGridBuildPass.DefaultPresampledLightTileCount;
                m_LightPdfPrepareDispatchGroupCount = Mathf.Max(1, CoreUtils.DivRoundUp(m_LightPdfTexelCount, ReGIRGridBuildPass.ThreadGroupSize));
                m_PresampledLightDispatchGroupCount = Mathf.Max(1, CoreUtils.DivRoundUp(presampledCount, ReGIRGridBuildPass.ThreadGroupSize));
                m_BuildDispatchGroupCount = Mathf.Max(1, CoreUtils.DivRoundUp(reservoirCount, ReGIRGridBuildPass.ThreadGroupSize));

                bool lightPdfTexRecreated = EnsureLightPdfTexture(m_LightPdfTextureSize, m_LightPdfMipCount);
                bool lightStateMatches = m_HasValidLightPdfCache
                    && !lightPdfTexRecreated
                    && m_CachedLightHash == LightStateHash
                    && m_CachedLightCount == LocalLightCount
                    && m_CachedUseResidentPool == m_UseResidentLightPool
                    && m_CachedLightPdfTextureSize == m_LightPdfTextureSize
                    && m_CachedLightPdfMipCount == m_LightPdfMipCount
                    && m_CachedPresampledCount == presampledCount
                    && m_PresampledLightBuffer != null && m_PresampledLightBuffer.IsValid() && m_PresampledLightBuffer.count == presampledCount
                    && (!m_UseResidentLightPool || (ReferenceEquals(m_CachedShadingBuffer, m_ActiveShadingBuffer)
                        && ReferenceEquals(m_CachedReGIRSlotsBuffer, m_ActiveReGIRSlotsBuffer)));

                float deadzone = 0.5f * Mathf.Max(parameters.cellSize, 0.25f);
                bool onionGridMatches = lightStateMatches
                    && m_HasValidOnionCache
                    && m_CachedReservoirCount == reservoirCount
                    && m_ReservoirBuffer != null && m_ReservoirBuffer.IsValid() && m_ReservoirBuffer.count == reservoirCount
                    && m_ParameterBuffer != null && m_ParameterBuffer.IsValid()
                    && (centerWS - m_CachedOnionCenterWS).sqrMagnitude <= deadzone * deadzone;

                m_NeedsLightPdfRebuild = !lightStateMatches;
                m_NeedsOnionGridRebuild = !onionGridMatches;

                if (m_NeedsLightPdfRebuild || m_NeedsOnionGridRebuild)
                {
                    AccessFlags pdfAccess = m_NeedsLightPdfRebuild ? AccessFlags.ReadWrite : AccessFlags.Read;
                    m_LightPdfHandle = PassRecorder.ImportTextureForPass(pass, m_LightPdfTexture, pdfAccess);
                    bool handleValid = m_LightPdfHandle.IsValid();
                    if (!handleValid)
                    {
                        EvaluateAllLights = true;
                        ModeKey = BuildModeKey(true, UseHardwareRayTracing, LocalIterations, LocalCandidates);
                        m_NeedsLightPdfRebuild = false;
                        m_NeedsOnionGridRebuild = false;
                        reservoirCount = 1;
                        presampledCount = 1;
                    }
                    else
                    {
                        UseReGIR = true;
                        NeedsReGIRBuild = true;
                        m_CachedOnionParameters = parameters;
                    }
                }
                else
                {
                    // Both Light PDF/Presampled table and Onion Reservoirs are valid for the current static state.
                    UseReGIR = true;
                    NeedsReGIRBuild = false;
                    parameters = m_CachedOnionParameters;
                    uploadParameters = false;
                    uploadLightBuffer = false;
                }
            }
            else
            {
                EvaluateAllLights = true;
                ModeKey = BuildModeKey(true, UseHardwareRayTracing, LocalIterations, LocalCandidates);
                parameters = new VividReGIRParameters
                {
                    lightCount = (uint)LocalLightCount,
                    lightsPerCell = 1u,
                    slotCount = 1u,
                    frameIndex = frameIndex,
                    mode = VividReGIRMode.Onion,
                    sourceSamplingMode = VividReGIRSourceSamplingMode.PowerRIS,
                };
                reservoirCount = 1;
                presampledCount = 1;
            }

            bool lightBufRecreated = EnsureStructuredBuffer(ref m_LightBuffer, m_UseResidentLightPool ? 1 : LocalLightCount, VividReGIRLightData.Stride);
            bool paramBufRecreated = EnsureStructuredBuffer(ref m_ParameterBuffer, 1, VividReGIRParameters.Stride);
            bool reservoirBufRecreated = EnsureStructuredBuffer(ref m_ReservoirBuffer, reservoirCount, VividReGIRReservoir.Stride);
            bool presampledBufRecreated = EnsureStructuredBuffer(ref m_PresampledLightBuffer, presampledCount, ReGIRGridBuildPass.PresampledLightEntryStride);
            EnsureResidentFallbacks();

            if (lightBufRecreated || presampledBufRecreated)
            {
                m_HasValidLightPdfCache = false;
                m_HasValidOnionCache = false;
                if (UseReGIR)
                {
                    m_NeedsLightPdfRebuild = true;
                    m_NeedsOnionGridRebuild = true;
                    NeedsReGIRBuild = true;
                    uploadParameters = true;
                    uploadLightBuffer = !m_UseResidentLightPool;
                    if (!m_LightPdfHandle.IsValid() && m_LightPdfTexture != null)
                        m_LightPdfHandle = PassRecorder.ImportTextureForPass(pass, m_LightPdfTexture, AccessFlags.ReadWrite);
                }
            }
            else if (reservoirBufRecreated || paramBufRecreated)
            {
                m_HasValidOnionCache = false;
                if (UseReGIR)
                {
                    m_NeedsOnionGridRebuild = true;
                    NeedsReGIRBuild = true;
                    uploadParameters = true;
                    if (!m_LightPdfHandle.IsValid() && m_LightPdfTexture != null)
                        m_LightPdfHandle = PassRecorder.ImportTextureForPass(pass, m_LightPdfTexture, AccessFlags.Read);
                }
            }

            if (m_UseResidentLightPool)
            {
                if (pass != null && PassRecorder.IsPassTextureImportActive)
                {
                    PassRecorder.ImportBufferForPass(pass, m_ActiveShadingBuffer, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(pass, m_ActiveReGIRSlotsBuffer, AccessFlags.Read);
                }
            }
            else if (uploadLightBuffer)
            {
                EnsureNativeCapacity(ref m_LightUploadData, LocalLightCount);
                NativeArray<VividReGIRLightData>.Copy(m_FrameLightData.reGIRLights, m_LightUploadData, LocalLightCount);
                m_LightBuffer.SetData(m_LightUploadData, 0, 0, LocalLightCount);
            }

            if (uploadParameters)
            {
                EnsureNativeCapacity(ref m_ParameterUploadData, 1);
                m_ParameterUploadData[0] = parameters;
                m_ParameterBuffer.SetData(m_ParameterUploadData, 0, 0, 1);
            }

            m_GpuPrepared = true;
        }

        internal void RecordBuild(ComputeCommandBuffer cmd)
        {
            if (!m_GpuPrepared || !NeedsReGIRBuild || !IsSupported || !m_LightPdfHandle.IsValid())
                return;

            using var scope = new ProfilingScope(cmd, ReGIRBuildSampler);

            if (m_NeedsLightPdfRebuild)
            {
                // 1. Build 2D light-power PDF mip pyramid (Z-curve layout).
                BindResidentPool(cmd, m_ReGIRGridBuildCompute, m_PrepareLightPdfKernel);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_PrepareLightPdfKernel, ReGIRLightsId, m_LightBuffer);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_PrepareLightPdfKernel, ReGIRParametersId, m_ParameterBuffer);
                cmd.SetComputeTextureParam(m_ReGIRGridBuildCompute, m_PrepareLightPdfKernel, ReGIRLightPdfMipOutputId, m_LightPdfHandle, 0);
                cmd.DispatchCompute(m_ReGIRGridBuildCompute, m_PrepareLightPdfKernel, m_LightPdfPrepareDispatchGroupCount, 1, 1);

                for (int mipIndex = 1; mipIndex < m_LightPdfMipCount; mipIndex++)
                {
                    int mipSize = Mathf.Max(1, m_LightPdfTextureSize >> mipIndex);
                    cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_ReduceLightPdfKernel, ReGIRParametersId, m_ParameterBuffer);
                    cmd.SetComputeTextureParam(m_ReGIRGridBuildCompute, m_ReduceLightPdfKernel, ReGIRLightPdfMipInputId, m_LightPdfHandle, mipIndex - 1);
                    cmd.SetComputeTextureParam(m_ReGIRGridBuildCompute, m_ReduceLightPdfKernel, ReGIRLightPdfMipOutputId, m_LightPdfHandle, mipIndex);
                    cmd.SetComputeIntParam(m_ReGIRGridBuildCompute, ReGIRLightPdfSourceMipId, mipIndex - 1);
                    int groups = Mathf.Max(1, CoreUtils.DivRoundUp(mipSize, ReGIRGridBuildPass.PdfReduceThreadGroupSize));
                    cmd.DispatchCompute(m_ReGIRGridBuildCompute, m_ReduceLightPdfKernel, groups, groups, 1);
                }

                // 2. Presample local lights by radiant power (used both by Onion build and outside-Onion fallback).
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_PresampleLocalLightsKernel, ReGIRLightsId, m_LightBuffer);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_PresampleLocalLightsKernel, ReGIRParametersId, m_ParameterBuffer);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_PresampleLocalLightsKernel, ReGIRPresampledLightsId, m_PresampledLightBuffer);
                cmd.SetComputeTextureParam(m_ReGIRGridBuildCompute, m_PresampleLocalLightsKernel, ReGIRLightPdfTextureId, m_LightPdfHandle);
                cmd.DispatchCompute(m_ReGIRGridBuildCompute, m_PresampleLocalLightsKernel, m_PresampledLightDispatchGroupCount, 1, 1);

                m_HasValidLightPdfCache = true;
                m_CachedLightHash = LightStateHash;
                m_CachedLightCount = LocalLightCount;
                m_CachedUseResidentPool = m_UseResidentLightPool;
                m_CachedShadingBuffer = m_ActiveShadingBuffer;
                m_CachedReGIRSlotsBuffer = m_ActiveReGIRSlotsBuffer;
                m_CachedLightPdfTextureSize = m_LightPdfTextureSize;
                m_CachedLightPdfMipCount = m_LightPdfMipCount;
                m_CachedPresampledCount = m_PresampledLightBuffer != null ? m_PresampledLightBuffer.count : 0;
                m_NeedsLightPdfRebuild = false;
            }

            if (m_NeedsOnionGridRebuild)
            {
                // 3. Populate world-space Onion ReGIR cell reservoirs.
                BindResidentPool(cmd, m_ReGIRGridBuildCompute, m_BuildKernel);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_BuildKernel, ReGIRLightsId, m_LightBuffer);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_BuildKernel, ReGIRParametersId, m_ParameterBuffer);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_BuildKernel, ReGIRReservoirsId, m_ReservoirBuffer);
                cmd.SetComputeBufferParam(m_ReGIRGridBuildCompute, m_BuildKernel, ReGIRPresampledLightsId, m_PresampledLightBuffer);
                cmd.SetComputeTextureParam(m_ReGIRGridBuildCompute, m_BuildKernel, ReGIRLightPdfTextureId, m_LightPdfHandle);
                cmd.DispatchCompute(m_ReGIRGridBuildCompute, m_BuildKernel, m_BuildDispatchGroupCount, 1, 1);

                m_HasValidOnionCache = true;
                m_CachedReservoirCount = m_ReservoirBuffer != null ? m_ReservoirBuffer.count : 0;
                m_CachedOnionCenterWS = m_CachedOnionParameters.centerWS;
                m_NeedsOnionGridRebuild = false;
            }

            NeedsReGIRBuild = false;
        }

        internal void BindRayQueryAccelerationStructure(
            ComputeCommandBuffer cmd,
            ComputeShader shader,
            int kernel,
            RayTracingAccelerationStructure accelerationStructure)
        {
            if (accelerationStructure == null)
                return;

            cmd.SetRayTracingAccelerationStructure(shader, kernel, AccelerationStructureId, accelerationStructure);
        }

        internal void BindForCardDirectLighting(ComputeCommandBuffer cmd, ComputeShader shader, int kernel, uint frameIndex, bool accumulate = false)
        {
            if (!m_GpuPrepared)
                return;

            BindResidentPool(cmd, shader, kernel);
            cmd.SetComputeBufferParam(shader, kernel, ReGIRLightsId, m_LightBuffer);
            cmd.SetComputeBufferParam(shader, kernel, ReGIRParametersId, m_ParameterBuffer);
            cmd.SetComputeBufferParam(shader, kernel, ReGIRReservoirsId, m_ReservoirBuffer);
            cmd.SetComputeBufferParam(shader, kernel, ReGIRPresampledLightsId, m_PresampledLightBuffer);
            cmd.SetComputeIntParam(shader, SampledLightingLocalIterationsId, LocalIterations);
            cmd.SetComputeIntParam(shader, SampledLightingLocalCandidatesId, LocalCandidates);
            cmd.SetComputeIntParam(shader, SampledLightingEvaluateAllId, EvaluateAllLights ? 1 : 0);
            cmd.SetComputeIntParam(shader, SampledLightingUseReGIRId, UseReGIR ? 1 : 0);
            cmd.SetComputeIntParam(shader, SampledLightingFrameId, (int)frameIndex);
            cmd.SetComputeIntParam(shader, SampledLightingAccumulateId, accumulate ? 1 : 0);
        }

        internal static VividReGIRParameters CreateOnionParameters(
            Vector3 centerWS,
            int lightCount,
            uint frameIndex,
            out int lightPdfTextureSize,
            out int lightPdfTexelCount,
            out int lightPdfMipCount)
        {
            ReGIRGridBuildPass.ResolveLightPdfTextureLayout(
                lightCount,
                out lightPdfTextureSize,
                out lightPdfTexelCount,
                out lightPdfMipCount);

            float cellSize = ReGIRGridBuildPass.ResolveCellSize(VividReGIRMode.Onion);
            int cellCount = ReGIRGridBuildPass.ComputeOnionCellCount(
                ReGIRGridBuildPass.DefaultOnionDetailLayerGroups,
                ReGIRGridBuildPass.DefaultOnionCoverageLayers);
            int slotCount = ReGIRGridBuildPass.ComputeSlotCount(cellCount, ReGIRGridBuildPass.DefaultLightsPerCell);

            var parameters = new VividReGIRParameters
            {
                centerWS = centerWS,
                cellSize = cellSize,
                gridSizeX = ReGIRGridBuildPass.DefaultGridSizeX,
                gridSizeY = ReGIRGridBuildPass.DefaultGridSizeY,
                gridSizeZ = ReGIRGridBuildPass.DefaultGridSizeZ,
                lightsPerCell = ReGIRGridBuildPass.DefaultLightsPerCell,
                lightCount = (uint)Mathf.Max(lightCount, 0),
                slotCount = (uint)Mathf.Max(slotCount, 0),
                buildSamples = ReGIRGridBuildPass.DefaultBuildSamples,
                samplingJitter = ReGIRGridBuildPass.ResolveSamplingJitter(VividReGIRMode.Onion),
                frameIndex = frameIndex,
                mode = VividReGIRMode.Onion,
                sourceSamplingMode = VividReGIRSourceSamplingMode.PowerRIS,
                lightPdfTextureWidth = (uint)Mathf.Max(lightPdfTextureSize, 1),
                lightPdfTextureHeight = (uint)Mathf.Max(lightPdfTextureSize, 1),
                lightPdfTextureMipCount = (uint)Mathf.Max(lightPdfMipCount, 1),
            };

            ReGIRGridBuildPass.BuildOnionParameters(
                ref parameters,
                ReGIRGridBuildPass.DefaultOnionDetailLayerGroups,
                ReGIRGridBuildPass.DefaultOnionCoverageLayers,
                cellSize);

            return parameters;
        }

        internal static ulong ComputeLocalLightHash(VividReGIRLightData[] lights, int count)
        {
            if (lights == null || count <= 0)
                return 0UL;

            int clamped = count < lights.Length ? count : lights.Length;
            ulong hash = 14695981039346656037UL;
            hash = MixUInt(hash, (uint)clamped);
            for (int i = 0; i < clamped; i++)
            {
                VividReGIRLightData light = lights[i];
                hash = MixFloat(hash, light.positionWS.x);
                hash = MixFloat(hash, light.positionWS.y);
                hash = MixFloat(hash, light.positionWS.z);
                hash = MixFloat(hash, light.range);
                hash = MixFloat(hash, light.color.x);
                hash = MixFloat(hash, light.color.y);
                hash = MixFloat(hash, light.color.z);
                hash = MixUInt(hash, (uint)light.lightType);
                hash = MixFloat(hash, light.directionWS.x);
                hash = MixFloat(hash, light.directionWS.y);
                hash = MixFloat(hash, light.directionWS.z);
                hash = MixFloat(hash, light.angleScale);
                hash = MixFloat(hash, light.rightWS.x);
                hash = MixFloat(hash, light.rightWS.y);
                hash = MixFloat(hash, light.rightWS.z);
                hash = MixFloat(hash, light.angleOffset);
                hash = MixFloat(hash, light.upWS.x);
                hash = MixFloat(hash, light.upWS.y);
                hash = MixFloat(hash, light.upWS.z);
                hash = MixFloat(hash, light.shapeRadius);
                hash = MixFloat(hash, light.areaSize.x);
                hash = MixFloat(hash, light.areaSize.y);
                hash = MixUInt(hash, light.renderingLayerMask);
                hash = MixFloat(hash, light.cosBarnDoorAngle);
                hash = MixFloat(hash, light.barnDoorLength);
                hash = MixFloat(hash, light.shadowStrength);
                hash = MixFloat(hash, light.rangeAttenuationScale);
                hash = MixFloat(hash, light.rangeAttenuationBias);
                hash = MixFloat(hash, light.indirectMultiplier);
            }

            return hash != 0UL ? hash : 1UL;
        }

        private void EnsureResidentFallbacks()
        {
            if (m_FallbackShadingBuffer == null || !m_FallbackShadingBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackShadingBuffer);
                m_FallbackShadingBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    Lighting.VividLocalLightShadingGpuData.Stride);
            }
            if (m_FallbackUintBuffer == null || !m_FallbackUintBuffer.IsValid())
            {
                ReleaseBuffer(ref m_FallbackUintBuffer);
                m_FallbackUintBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            }
        }

        private void BindResidentPool(ComputeCommandBuffer cmd, ComputeShader shader, int kernel)
        {
            EnsureResidentFallbacks();
            bool active = m_UseResidentLightPool
                && m_ActiveShadingBuffer != null && m_ActiveShadingBuffer.IsValid()
                && m_ActiveReGIRSlotsBuffer != null && m_ActiveReGIRSlotsBuffer.IsValid();
            cmd.SetComputeIntParam(shader, ReGIRUseResidentLightPoolId, active ? 1 : 0);
            cmd.SetComputeIntParam(shader, LocalLightTotalCapacityId, active ? m_LocalLightTotalCapacity : 0);
            cmd.SetComputeBufferParam(shader, kernel, LocalLightShadingDataId, active ? m_ActiveShadingBuffer : m_FallbackShadingBuffer);
            cmd.SetComputeBufferParam(shader, kernel, ReGIRLightSlotsId, active ? m_ActiveReGIRSlotsBuffer : m_FallbackUintBuffer);
        }

        private static ulong ComputeResidentLightHash(uint localLightRevision, NativeArray<uint> slots, int count)
        {
            if (!slots.IsCreated || count <= 0)
                return 0UL;

            int clamped = count < slots.Length ? count : slots.Length;
            ulong hash = 14695981039346656037UL;
            hash = MixUInt(hash, localLightRevision);
            hash = MixUInt(hash, (uint)clamped);
            for (int i = 0; i < clamped; i++)
                hash = MixUInt(hash, slots[i]);
            return hash != 0UL ? hash : 1UL;
        }

        public void Dispose()
        {
            ReleaseBuffer(ref m_LightBuffer);
            ReleaseBuffer(ref m_ParameterBuffer);
            ReleaseBuffer(ref m_ReservoirBuffer);
            ReleaseBuffer(ref m_PresampledLightBuffer);
            ReleaseBuffer(ref m_FallbackShadingBuffer);
            ReleaseBuffer(ref m_FallbackUintBuffer);
            m_ActiveShadingBuffer = null;
            m_ActiveReGIRSlotsBuffer = null;
            m_UseResidentLightPool = false;
            m_LocalLightTotalCapacity = 0;
            ReleaseLightPdfTexture();
            DisposeNativeArray(ref m_LightUploadData);
            DisposeNativeArray(ref m_ParameterUploadData);

            m_ReGIRGridBuildCompute = null;
            m_PrepareLightPdfKernel = -1;
            m_ReduceLightPdfKernel = -1;
            m_PresampleLocalLightsKernel = -1;
            m_BuildKernel = -1;
            m_FrameLightData = null;
            m_FrameRayTracingData = null;
            m_LightPdfHandle = default;
            m_GpuPrepared = false;
            m_HasValidLightPdfCache = false;
            m_HasValidOnionCache = false;
            m_CachedLightHash = 0UL;
            m_CachedLightCount = 0;
            m_CachedUseResidentPool = false;
            m_CachedShadingBuffer = null;
            m_CachedReGIRSlotsBuffer = null;
            m_CachedLightPdfTextureSize = 0;
            m_CachedLightPdfMipCount = 0;
            m_CachedPresampledCount = 0;
            m_CachedReservoirCount = 0;
            m_CachedOnionCenterWS = Vector3.zero;
            m_CachedOnionParameters = default;
            m_NeedsLightPdfRebuild = false;
            m_NeedsOnionGridRebuild = false;
            HasLocalLights = false;
            LocalLightCount = 0;
            EvaluateAllLights = false;
            UseReGIR = false;
            NeedsReGIRBuild = false;
            UseHardwareRayTracing = false;
            LocalIterations = DefaultLocalIterations;
            LocalCandidates = DefaultLocalCandidates;
            LightStateHash = 0UL;
            ModeKey = 0u;
        }

        internal static uint BuildModeKey(bool evaluateAll, bool useHardwareRayTracing, int localIterations, int localCandidates)
        {
            uint evalMode = evaluateAll ? 1u : 2u;
            uint rqBit = useHardwareRayTracing ? 1u : 0u;
            return evalMode
                | (rqBit << 2)
                | ((uint)Mathf.Clamp(localIterations, 1, 8) << 4)
                | ((uint)Mathf.Clamp(localCandidates, 1, 16) << 8);
        }

        private bool ResolveEvaluateAll(int lightCount)
        {
#if UNITY_EDITOR
            if (EditorEvaluateAllLightsOverride == 1)
                return true;
            if (EditorEvaluateAllLightsOverride == 0 && IsSupported)
                return false;
#endif
            return lightCount <= DirectEvalLightThreshold || !IsSupported;
        }

        private bool EnsureLightPdfTexture(int textureSize, int mipCount)
        {
            textureSize = Mathf.Max(textureSize, 1);
            if (m_LightPdfTexture != null
                && m_LightPdfTexture.rt != null
                && m_LightPdfTexture.rt.width == textureSize
                && m_LightPdfTexture.rt.height == textureSize
                && m_LightPdfTexture.rt.mipmapCount == Mathf.Max(mipCount, 1))
            {
                return false;
            }

            ReleaseLightPdfTexture();
            m_LightPdfTexture = RTHandles.Alloc(
                width: textureSize,
                height: textureSize,
                colorFormat: GraphicsFormat.R32_SFloat,
                filterMode: FilterMode.Point,
                wrapMode: TextureWrapMode.Clamp,
                enableRandomWrite: true,
                useMipMap: true,
                autoGenerateMips: false,
                name: "SdfSurfaceCacheReGIRLightPdf");
            return true;
        }

        private void ReleaseLightPdfTexture()
        {
            if (m_LightPdfTexture == null)
                return;

            RTHandles.Release(m_LightPdfTexture);
            m_LightPdfTexture = null;
        }

        private static bool EnsureStructuredBuffer(ref GraphicsBuffer buffer, int count, int stride)
        {
            count = Mathf.Max(count, 1);
            if (buffer != null && buffer.IsValid() && buffer.count == count && buffer.stride == stride)
                return false;

            ReleaseBuffer(ref buffer);
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, stride);
            return true;
        }

        private static void ReleaseBuffer(ref GraphicsBuffer buffer)
        {
            buffer?.Dispose();
            buffer = null;
        }

        private static void EnsureNativeCapacity<T>(ref NativeArray<T> array, int requiredCapacity)
            where T : struct
        {
            requiredCapacity = Mathf.Max(requiredCapacity, 1);
            if (array.IsCreated && array.Length >= requiredCapacity)
                return;

            DisposeNativeArray(ref array);
            array = new NativeArray<T>(requiredCapacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        private static void DisposeNativeArray<T>(ref NativeArray<T> array)
            where T : struct
        {
            if (!array.IsCreated)
                return;

            array.Dispose();
            array = default;
        }

        private static int TryFindKernel(ComputeShader shader, string name)
        {
            try
            {
                return shader.FindKernel(name);
            }
            catch (ArgumentException)
            {
                return -1;
            }
        }

        private static ulong MixUInt(ulong hash, uint value)
        {
            hash ^= value;
            hash *= 1099511628211UL;
            return hash;
        }

        private static ulong MixFloat(ulong hash, float value)
        {
            // Canonicalize -0.0f / non-finite to 0 while preserving full HDR dynamic range.
            uint bits = float.IsFinite(value) && value != 0.0f
                ? unchecked((uint)BitConverter.SingleToInt32Bits(value))
                : 0u;
            return MixUInt(hash, bits);
        }
    }
}
