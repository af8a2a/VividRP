using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Runtime
{
    public static partial class PassRecorder
    {
        private static readonly CompiledRenderGraphSession s_EmptySession = new();
        private static readonly Dictionary<RenderGraphData, CompiledRenderGraphSession> s_CompiledSessions = new();
        private static readonly List<RenderGraphData> s_DeadSessionKeys = new();
        private static readonly List<CompiledRenderGraphSession> s_DisposeSessionScratch = new();
        private static readonly Action<IRenderPass> s_DisposePassAction = DisposeRenderPassForSession;
        private static readonly Action<IRenderPass> s_CleanupPassFrameStateAction = CleanupPassFrameState;
        private static CompiledRenderGraphSession s_FallbackSession;
        private static CompiledRenderGraphSession s_ActiveSession = s_EmptySession;

        private static List<IRenderPass> s_RenderPasses = s_EmptySession.RenderPasses;
        private static readonly ContextContainer s_FrameData = new();
        private static Dictionary<IRenderPass, PassResource> s_PassResources = s_EmptySession.PassResources;
        private static Dictionary<IRenderPass, int> s_PassIndices = s_EmptySession.PassIndices;
        private static Dictionary<IRenderPass, Vector2Int> s_PassRenderSizes = s_EmptySession.PassRenderSizes;
        private static Dictionary<IRenderPass, Dictionary<string, AccessFlags>> s_PassResourceAccessOverrides = s_EmptySession.PassResourceAccessOverrides;
        private static readonly Dictionary<RenderGraphTexture, RTHandle> s_ImportedRTHandles = new();
        private static readonly Dictionary<IRenderPass, List<ImportedPassHandle>> s_PassImportedHandles = new();
        private static readonly HashSet<RenderGraphTexture> s_FrameImportedTextures = new();
        private static readonly HashSet<RenderGraphBuffer> s_FrameImportedBuffers = new();
        private static readonly Dictionary<RTHandle, TextureHandle> s_TextureImportCache = new(16);
        private static readonly Dictionary<GraphicsBuffer, BufferHandle> s_BufferImportCache = new(16);
        private static readonly Dictionary<RenderGraphTexture, TextureHandle> s_RecordGraphTextureCache = new(64);
        private static readonly Dictionary<RenderGraphBuffer, BufferHandle> s_RecordGraphBufferCache = new(16);
        private static readonly Dictionary<RenderGraphRenderList, RendererListHandle> s_RecordGraphRenderListCache = new(16);
        private static readonly Dictionary<RenderGraphAccelerationStructure, RayTracingAccelerationStructureHandle> s_RecordGraphAccelerationStructureCache = new(8);
        private static bool[] s_PassActiveStates = s_EmptySession.PassActiveStates;
        private static RenderGraph s_CurrentRenderGraph;
        private static int s_InactiveBypassVersion;

        private static RenderGraphData s_CurrentGraphAsset;
        private static List<RenderGraphPassDefinition> s_RuntimePassDefinitions = s_EmptySession.RuntimePassDefinitions;
        private static long s_CurrentImportVersion;
        private static bool s_IsCompiled;
        private static bool s_RenderedPreImageEffectGizmosInGraph;
        private static bool s_HasCascadedShadowCasterPass;
        private static int s_EditModeFrameIndex;

        internal static int CompiledSessionCount => s_CompiledSessions.Count + (s_FallbackSession != null ? 1 : 0);

        internal static CompiledRenderGraphSession ActiveSession => s_ActiveSession;

        internal static bool UsesExperimentalMeshShaderRasterization
        {
            get
            {
                foreach (IRenderPass pass in s_RenderPasses)
                {
                    if (pass is VisibilityBufferPass visibilityBufferPass
                        && visibilityBufferPass.RasterizationPath
                        == VisibilityBufferRasterizationPath.ExperimentalMeshShader)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

#if UNITY_EDITOR
        private sealed class RenderGizmosPassData
        {
            public RendererListHandle GizmoRendererList;
            public Texture ExposureTexture;
            public TextureHandle Color;
            public TextureHandle Depth;
            public bool HasDepth;
        }

        private static readonly BaseRenderFunc<RenderGizmosPassData, UnsafeGraphContext> s_RenderGizmosRenderFunc =
            ExecuteRenderGizmosPass;
#endif
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void InitializeContext(
            ScriptableRenderContext context,
            Camera camera,
            CullingResults cullingResults,
            RenderGraphData graphAsset,
            int pipelineFrameIndex = -1,
            float cullingShadowDistance = float.PositiveInfinity)
        {
            using var initializeContextScope = RenderPassProfilingUtility.InitializeContextMarker.Auto();

            using (RenderPassProfilingUtility.InitializeContextClearFrameCachesMarker.Auto())
            {
                ColorGradingSettingsResolver.ClearFrameCache(s_FrameData);
                VividColorPyramidRuntimeUtility.ClearFrameCache(s_FrameData);
                if (s_FrameData.Contains<VividSdfScreenTraceData>())
                    s_FrameData.Get<VividSdfScreenTraceData>().Reset();
                if (s_FrameData.Contains<VividSdfReceiverFrameData>())
                    s_FrameData.Get<VividSdfReceiverFrameData>().Reset();
                if (s_FrameData.Contains<VividLumenIndirectDiffuseFrameData>())
                    s_FrameData.Get<VividLumenIndirectDiffuseFrameData>().Reset();
                if (s_FrameData.Contains<VividGlobalSdfFrameData>())
                    s_FrameData.Get<VividGlobalSdfFrameData>().Reset();
                if (s_FrameData.Contains<FrameResourceTable>())
                    s_FrameData.Get<FrameResourceTable>().Reset();
                if (s_FrameData.Contains<VividSubstrateMaterialFrameData>())
                    s_FrameData.Get<VividSubstrateMaterialFrameData>().Reset();
                if (s_FrameData.Contains<StrandHairFrameData>())
                    s_FrameData.Get<StrandHairFrameData>().Reset();
                if (s_FrameData.Contains<VividRefractionFrameData>())
                    s_FrameData.Get<VividRefractionFrameData>().Reset();
                if (s_FrameData.Contains<VividSkyAtmosphereFrameData>())
                    s_FrameData.Get<VividSkyAtmosphereFrameData>().Reset();
                if (s_FrameData.Contains<VividFogFrameData>())
                    s_FrameData.Get<VividFogFrameData>().Reset();
                if (s_FrameData.Contains<VividExposureData>())
                    s_FrameData.Get<VividExposureData>().Reset();
            }

            VividRenderingData renderingData;
            VividCameraData cameraData;
            VividAntialiasingData antialiasingData;
            VividGPUDrivenFrameData gpuDrivenFrameData;
            VividGPUDrivenDecalData gpuDrivenDecalData;
            VividLightData lightData;
            VividShadowData shadowData;
            using (RenderPassProfilingUtility.InitializeContextResolveFrameDataMarker.Auto())
            {
                renderingData = s_FrameData.GetOrCreate<VividRenderingData>();
                cameraData = s_FrameData.GetOrCreate<VividCameraData>();
                antialiasingData = s_FrameData.GetOrCreate<VividAntialiasingData>();
                gpuDrivenFrameData = s_FrameData.GetOrCreate<VividGPUDrivenFrameData>();
                gpuDrivenDecalData = s_FrameData.GetOrCreate<VividGPUDrivenDecalData>();
                lightData = s_FrameData.GetOrCreate<VividLightData>();
                shadowData = s_FrameData.GetOrCreate<VividShadowData>();
            }

            int frameIndex;
            using (RenderPassProfilingUtility.InitializeContextResolveFrameIndexMarker.Auto())
            {
                frameIndex = pipelineFrameIndex >= 0
                    ? pipelineFrameIndex
                    : ResolveFrameIndex();
            }

            VividAdditionalCameraData additionalCameraData;
            using (RenderPassProfilingUtility.InitializeContextResolveAdditionalCameraDataMarker.Auto())
            {
                additionalCameraData = camera.GetComponent<VividAdditionalCameraData>();
                if (additionalCameraData == null && camera.cameraType == CameraType.Game)
                    additionalCameraData = camera.GetVividAdditionalCameraData();
            }

            using (RenderPassProfilingUtility.InitializeContextAntialiasingResolveMarker.Auto())
            {
                bool hasAntialiasingPass;
                using (RenderPassProfilingUtility.InitializeContextAntialiasingResolveHasPassMarker.Auto())
                {
                    hasAntialiasingPass = HasAntialiasingPass(graphAsset);
                }

                using (RenderPassProfilingUtility.InitializeContextAntialiasingResolveDataMarker.Auto())
                {
                    VividAntialiasingRuntimeUtility.Resolve(
                        camera,
                        additionalCameraData,
                        hasAntialiasingPass,
                        antialiasingData,
                        HasNeuralRenderingPass(s_RenderPasses));
                }
            }

            using (RenderPassProfilingUtility.InitializeContextAntialiasingJitterMarker.Auto())
            {
                VividAntialiasingRuntimeUtility.ApplyJitter(camera, additionalCameraData, antialiasingData, frameIndex);
            }

            using (RenderPassProfilingUtility.InitializeContextUpdateCameraMatricesMarker.Auto())
            {
                if (additionalCameraData != null)
                    additionalCameraData.UpdateCameraMatrices(true);
            }

            using (RenderPassProfilingUtility.InitializeContextPopulateCameraDataMarker.Auto())
            {
                cameraData.SetCamera(camera);
                cameraData.additionalData = additionalCameraData;
                cameraData.renderType = additionalCameraData != null ? additionalCameraData.renderType : VividCameraRenderType.Base;
                cameraData.clearDepth = additionalCameraData == null || additionalCameraData.clearDepth;
                cameraData.pixelWidth = camera.pixelWidth;
                cameraData.pixelHeight = camera.pixelHeight;
                cameraData.pixelRect = camera.pixelRect;
                cameraData.CacheCameraFrameProperties(camera);
                var actualSize = ResolveActualCameraSize(camera, antialiasingData);
                cameraData.actualWidth = actualSize.x;
                cameraData.actualHeight = actualSize.y;
                cameraData.frameIndex = frameIndex;
                cameraData.hdrOutputAllowed = VividHDROutputUtility.HDROutputAllowedForCamera(camera);
                cameraData.hdrOutputActive = VividHDROutputUtility.HDROutputActiveForCamera(camera);
                cameraData.hdrDisplayInformation = cameraData.hdrOutputActive
                    ? VividHDROutputUtility.HDRDisplayInformationForCamera(camera)
                    : VividHDROutputUtility.DefaultHDRDisplayInformation;
                cameraData.hdrDisplayColorGamut = cameraData.hdrOutputActive
                    ? VividHDROutputUtility.HDRDisplayColorGamutForCamera(camera)
                    : ColorGamut.sRGB;
            }

            using (RenderPassProfilingUtility.InitializeContextPopulateRenderingDataMarker.Auto())
            {
                renderingData.cullingResults = cullingResults;
                renderingData.context = context;
                gpuDrivenFrameData.Reset();
                gpuDrivenDecalData.Reset();
            }

            using (RenderPassProfilingUtility.InitializeContextLightDataUpdateMarker.Auto())
            {
                lightData.UpdateForResidentLightSystem(cullingResults, cameraData.viewMatrix);
            }

            using (RenderPassProfilingUtility.InitializeContextShadowDataUpdateMarker.Auto())
            {
                shadowData.Update(cullingResults, lightData, cameraData, cullingShadowDistance);
            }
        }

        private static int ResolveFrameIndex()
        {
            if (Application.isPlaying)
                return Time.frameCount;

            unchecked
            {
                s_EditModeFrameIndex++;
            }

            if (s_EditModeFrameIndex < 0)
                s_EditModeFrameIndex = 1;

            return s_EditModeFrameIndex;
        }

        private static Vector2Int ResolveActualCameraSize(Camera camera, VividAntialiasingData antialiasingData)
        {
            if (camera == null)
                return Vector2Int.one;

            if (antialiasingData != null
                && (antialiasingData.hasAntialiasingPass || antialiasingData.hasNeuralRenderingPass)
                && antialiasingData.renderSize.x > 0
                && antialiasingData.renderSize.y > 0)
            {
                return antialiasingData.renderSize;
            }

            var width = camera.scaledPixelWidth > 0 ? camera.scaledPixelWidth : camera.pixelWidth;
            var height = camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : camera.pixelHeight;
            width = Mathf.Max(1, width > 0 ? width : Screen.width);
            height = Mathf.Max(1, height > 0 ? height : Screen.height);
            return new Vector2Int(width, height);
        }

        internal static void SetGPUDrivenFrameData(
            GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            GraphicsBuffer visibleMeshletIndirectDrawArgsBuffer,
            PrimitiveScene.VividPrimitiveDrawSet primitiveDrawSet = null,
            PrimitiveScene.VividPrimitiveDrawSet primitiveShadowDrawSet = null,
            PrimitiveScene.VividPrimitiveDrawSet staticPrimitiveShadowDrawSet = null,
            PrimitiveScene.VividPrimitiveDrawSet dynamicPrimitiveShadowDrawSet = null,
            bool requiresDualSlabSidecar = false,
            bool requiresSubstrateBuffer = false)
        {
            var gpuDrivenFrameData = s_FrameData.GetOrCreate<VividGPUDrivenFrameData>();
            gpuDrivenFrameData.visibleMeshletRenderRequestsBuffer = visibleMeshletRenderRequestsBuffer;
            gpuDrivenFrameData.visibleMeshletIndirectDrawArgsBuffer = visibleMeshletIndirectDrawArgsBuffer;
            gpuDrivenFrameData.requiresDualSlabSidecar = requiresDualSlabSidecar;
            gpuDrivenFrameData.requiresSubstrateBuffer = requiresSubstrateBuffer;
            gpuDrivenFrameData.primitiveDrawSet = primitiveDrawSet;
            gpuDrivenFrameData.primitiveShadowDrawSet = primitiveShadowDrawSet;
            gpuDrivenFrameData.staticPrimitiveShadowDrawSet = staticPrimitiveShadowDrawSet;
            gpuDrivenFrameData.dynamicPrimitiveShadowDrawSet = dynamicPrimitiveShadowDrawSet;
            gpuDrivenFrameData.ResetOcclusion();
        }

        internal static void SetGPUDrivenOcclusionFrameData(
            bool enabled,
            bool historyValid,
            GPUDriven.VividGPUDrivenCullingBuffers buffers,
            bool observationMode = false,
            GPUDriven.VividGPUDrivenOcclusionCullingParameters observationRetestParameters = default)
        {
            var gpuDrivenFrameData = s_FrameData.GetOrCreate<VividGPUDrivenFrameData>();
            gpuDrivenFrameData.ResetOcclusion();
            if (!enabled || buffers == null || !buffers.SupportsOcclusion)
                return;

            gpuDrivenFrameData.occlusionCullingEnabled = true;
            gpuDrivenFrameData.occlusionHistoryValid = historyValid;
            gpuDrivenFrameData.occlusionObservationMode = observationMode;
            gpuDrivenFrameData.occludedMeshletRenderRequestsBuffer = buffers.OccludedMeshletRenderRequestsBuffer;
            gpuDrivenFrameData.occludedMeshletRenderRequestCounterBuffer = buffers.OccludedMeshletRenderRequestCounterBuffer;
            gpuDrivenFrameData.occludedMeshletIndirectDispatchArgsBuffer = buffers.OccludedMeshletIndirectDispatchArgsBuffer;
            gpuDrivenFrameData.recoveredMeshletRenderRequestsBuffer = buffers.RecoveredMeshletRenderRequestsBuffer;
            gpuDrivenFrameData.recoveredRendererListMeshletCountsBuffer = buffers.RecoveredRendererListMeshletCountsBuffer;
            gpuDrivenFrameData.recoveredMeshletIndirectDrawArgsBuffer = buffers.RecoveredMeshletIndirectDrawArgsBuffer;
            gpuDrivenFrameData.occludedInstanceTasksBuffer = buffers.OccludedInstanceTasksBuffer;
            gpuDrivenFrameData.occludedInstanceArgsBuffer = buffers.OccludedInstanceArgsBuffer;
            gpuDrivenFrameData.occludedHierarchyNodeTasksBuffer = buffers.OccludedHierarchyNodeTasksBuffer;
            gpuDrivenFrameData.occludedHierarchyNodeArgsBuffer = buffers.OccludedHierarchyNodeArgsBuffer;
            gpuDrivenFrameData.observationRetestParameters = observationRetestParameters;
        }

        internal static void SetGPUDrivenSoftwareRasterFrameData(
            bool enabled,
            float maxClusterPixels,
            GPUDriven.VividGPUDrivenCullingBuffers buffers)
        {
            var gpuDrivenFrameData = s_FrameData.GetOrCreate<VividGPUDrivenFrameData>();
            gpuDrivenFrameData.softwareRasterizationEnabled = enabled && buffers != null;
            gpuDrivenFrameData.softwareRasterMaxClusterPixels = enabled ? maxClusterPixels : 0f;
            gpuDrivenFrameData.swVisibleMeshletRenderRequestsBuffer = enabled ? buffers?.SwVisibleMeshletRenderRequestsBuffer : null;
            gpuDrivenFrameData.swVisibleMeshletCounterBuffer = enabled ? buffers?.SwVisibleMeshletCounterBuffer : null;
            gpuDrivenFrameData.swVisibleMeshletIndirectDispatchArgsBuffer = enabled ? buffers?.SwVisibleMeshletIndirectDispatchArgsBuffer : null;
            gpuDrivenFrameData.swMaskedVisibleMeshletRenderRequestsBuffer = enabled ? buffers?.SwMaskedVisibleMeshletRenderRequestsBuffer : null;
            gpuDrivenFrameData.swMaskedVisibleMeshletCounterBuffer = enabled ? buffers?.SwMaskedVisibleMeshletCounterBuffer : null;
            gpuDrivenFrameData.swMaskedVisibleMeshletIndirectDispatchArgsBuffer = enabled ? buffers?.SwMaskedVisibleMeshletIndirectDispatchArgsBuffer : null;
            gpuDrivenFrameData.swRecoveredMeshletRenderRequestsBuffer = enabled ? buffers?.SwRecoveredMeshletRenderRequestsBuffer : null;
            gpuDrivenFrameData.swRecoveredMeshletCounterBuffer = enabled ? buffers?.SwRecoveredMeshletCounterBuffer : null;
            gpuDrivenFrameData.swRecoveredMeshletIndirectDispatchArgsBuffer = enabled ? buffers?.SwRecoveredMeshletIndirectDispatchArgsBuffer : null;
            gpuDrivenFrameData.swMaskedRecoveredMeshletRenderRequestsBuffer = enabled ? buffers?.SwMaskedRecoveredMeshletRenderRequestsBuffer : null;
            gpuDrivenFrameData.swMaskedRecoveredMeshletCounterBuffer = enabled ? buffers?.SwMaskedRecoveredMeshletCounterBuffer : null;
            gpuDrivenFrameData.swMaskedRecoveredMeshletIndirectDispatchArgsBuffer = enabled ? buffers?.SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer : null;
        }

        internal static void SetGPUDrivenTessellationFrameData(
            bool enabled,
            float pixelsPerEdge,
            int maxPatchSplitLevels)
        {
            var gpuDrivenFrameData = s_FrameData.GetOrCreate<VividGPUDrivenFrameData>();
            gpuDrivenFrameData.naniteTessellationEnabled = enabled;
            gpuDrivenFrameData.tessellationPixelsPerEdge = pixelsPerEdge;
            gpuDrivenFrameData.maxPatchSplitLevels = maxPatchSplitLevels;
        }

        internal static ContextContainer GetFrameData()
        {
            return s_FrameData;
        }

        private static int ResolvePassIndex(IRenderPass pass)
        {
            return pass != null && s_PassIndices.TryGetValue(pass, out var passIndex)
                ? passIndex
                : -1;
        }

        private static RenderPassProfilerMarkers GetPassMarkers(IRenderPass pass, string displayName = null)
        {
            var passIndex = ResolvePassIndex(pass);
            if (string.IsNullOrWhiteSpace(displayName))
            {
                var passDefinition = GetRuntimePassDefinition(s_RuntimePassDefinitions, passIndex);
                displayName = passDefinition?.PassName;
            }

            return RenderPassProfilingUtility.GetMarkers(pass, displayName, passIndex);
        }

        private static void CreateRenderPass(IRenderPass pass, string displayName = null)
        {
            if (pass == null)
                return;

            var markers = GetPassMarkers(pass, displayName);
            using (markers.Create.Auto())
            {
                pass.Create();
            }
        }

        private static void PrepareRenderPass(IRenderPass pass, string displayName = null)
        {
            if (pass == null)
                return;

            var markers = GetPassMarkers(pass, displayName);
            var cameraData = s_FrameData.GetOrCreate<VividCameraData>();
            var renderSize = new Vector2Int(
                CameraDimensionUtility.ResolveCameraDimension(
                    cameraData.actualWidth,
                    cameraData.pixelWidth,
                    Screen.width),
                CameraDimensionUtility.ResolveCameraDimension(
                    cameraData.actualHeight,
                    cameraData.pixelHeight,
                    Screen.height));

            if (!s_PassRenderSizes.TryGetValue(pass, out var previousRenderSize)
                || previousRenderSize != renderSize)
            {
                using (markers.Resize.Auto())
                {
                    pass.Resize(renderSize.x, renderSize.y);
                }

                s_PassRenderSizes[pass] = renderSize;
            }

            using (markers.Prepare.Auto())
            {
                pass.Prepare(s_FrameData);
            }
        }

        private static void PrepareRenderGraphPass(IRenderPass pass)
        {
            if (pass is IRenderGraphPreparePass preparePass)
                preparePass.PrepareRenderGraph(s_FrameData);
        }

        private static void DisposeRenderPass(IRenderPass pass, string displayName = null)
        {
            if (pass == null)
                return;

            var markers = GetPassMarkers(pass, displayName);
            using (markers.Dispose.Auto())
            {
                pass.Dispose();
            }
        }

        private static void DisposeRenderPassForSession(IRenderPass pass)
        {
            DisposeRenderPass(pass);
        }

        private static void CleanupPassFrameState(IRenderPass pass)
        {
            if (pass == null)
                return;

            s_PassImportedHandles.Remove(pass);
            RemovePassWrittenHistories(pass);
        }

        private static void ActivateSession(CompiledRenderGraphSession session)
        {
            session ??= s_EmptySession;
            s_ActiveSession = session;
            s_RenderPasses = session.RenderPasses;
            s_RuntimePassDefinitions = session.RuntimePassDefinitions;
            s_PassResources = session.PassResources;
            s_PassIndices = session.PassIndices;
            s_PassRenderSizes = session.PassRenderSizes;
            s_PassResourceAccessOverrides = session.PassResourceAccessOverrides;
            s_PassActiveStates = session.PassActiveStates;
            s_CurrentGraphAsset = session.GraphAsset;
            s_CurrentImportVersion = session.ImportVersion;
            s_IsCompiled = session.IsCompiled;
            s_HasCascadedShadowCasterPass = session.HasCascadedShadowCasterPass;
        }

        private static void DisposeSession(CompiledRenderGraphSession session)
        {
            if (session == null)
                return;

            var previousSession = s_ActiveSession;
            ActivateSession(session);
            session.Dispose(s_DisposePassAction, s_CleanupPassFrameStateAction);
            if (ReferenceEquals(previousSession, session))
                ActivateSession(s_EmptySession);
            else
                ActivateSession(previousSession);
        }

        private static void PruneDeadSessions()
        {
            if (s_CompiledSessions.Count == 0)
                return;

            s_DeadSessionKeys.Clear();
            foreach (var kvp in s_CompiledSessions)
            {
                if (kvp.Key == null)
                    s_DeadSessionKeys.Add(kvp.Key);
            }

            for (var i = 0; i < s_DeadSessionKeys.Count; i++)
            {
                var key = s_DeadSessionKeys[i];
                if (s_CompiledSessions.TryGetValue(key, out var deadSession))
                {
                    s_CompiledSessions.Remove(key);
                    DisposeSession(deadSession);
                }
            }

            s_DeadSessionKeys.Clear();
        }

        public static void Dispose()
        {
            s_DisposeSessionScratch.Clear();
            foreach (var session in s_CompiledSessions.Values)
            {
                if (session != null)
                    s_DisposeSessionScratch.Add(session);
            }
            s_CompiledSessions.Clear();

            if (s_FallbackSession != null)
            {
                s_DisposeSessionScratch.Add(s_FallbackSession);
                s_FallbackSession = null;
            }

            if (s_ActiveSession != null
                && !ReferenceEquals(s_ActiveSession, s_EmptySession)
                && !s_DisposeSessionScratch.Contains(s_ActiveSession))
            {
                s_DisposeSessionScratch.Add(s_ActiveSession);
            }

            for (var i = 0; i < s_DisposeSessionScratch.Count; i++)
                DisposeSession(s_DisposeSessionScratch[i]);
            s_DisposeSessionScratch.Clear();

            if (s_EmptySession.RenderPasses.Count > 0 || s_EmptySession.PassResources.Count > 0)
                DisposeSession(s_EmptySession);
            else
                s_EmptySession.ClearState();

            ActivateSession(s_EmptySession);
            ClearFrameImportedHandles();
            ClearImportedTextures();
            s_PassImportedHandles.Clear();
            DisposePassWrittenHistories();
            ClearRecordGraphResourceCaches();
            VividAntialiasingRuntimeUtility.Clear();
            if (s_FrameData.Contains<VividLightData>())
                s_FrameData.Get<VividLightData>().ReleaseLightGridNativeResources();
            if (s_FrameData.Contains<VividExposureData>())
                s_FrameData.Get<VividExposureData>().Reset();
            FrameContextSystem.Clear();
            VividRayTracingAccelerationStructureStatsRegistry.Clear();
            s_EditModeFrameIndex = 0;
            RenderPassProfilingUtility.Clear();
            RenderGraphDummyTextures.Dispose();
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void PrepareFrame(RenderGraphData graphAsset, CommandBuffer cmdBuffer)
        {
            using var prepareFrameScope = RenderPassProfilingUtility.PrepareFrameMarker.Auto();
            using (RenderPassProfilingUtility.PrepareFrameEnsureCompiledMarker.Auto())
            {
                EnsureCompiled(graphAsset);
            }

            using (RenderPassProfilingUtility.PrepareFrameClearImportedHandlesMarker.Auto())
            {
                ClearFrameImportedHandles();
            }

            s_RenderedPreImageEffectGizmosInGraph = false;

            // Advance temporal state and set all shader globals before any pass executes.
            using (RenderPassProfilingUtility.PrepareFrameContextUpdateMarker.Auto())
            {
                FrameContextSystem.Update(s_FrameData, cmdBuffer);
            }

            using (RenderPassProfilingUtility.PrepareFrameClearImportedTexturesMarker.Auto())
            {
                ClearImportedTextures();
            }
        }

        internal static void AbortFrame()
        {
            VirtualTextureSystem.AbortPageTableUpdates();
            if (s_FrameData.Contains<FrameResourceTable>())
                s_FrameData.Get<FrameResourceTable>().Reset();
            ClearImportedTextures();
            ClearFrameImportedHandles();
            s_RenderedPreImageEffectGizmosInGraph = false;
        }

        internal static bool HasActiveRenderGraph => s_CurrentRenderGraph != null;

        /// <summary>
        /// Creates a CoreRP RenderGraph-managed frame texture and registers its access for a specific pass during Prepare().
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TextureHandle CreateTextureForPass(
            IRenderPass pass,
            in TextureDesc desc,
            AccessFlags access = AccessFlags.ReadWrite)
        {
            var handle = CreateTextureHandle(in desc);
            RegisterImportedTextureForPass(pass, handle, access);
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TextureHandle CreateTextureHandle(in TextureDesc desc)
        {
            if (s_CurrentRenderGraph == null)
            {
                Debug.LogWarning("[VividRP] Cannot create texture: RenderGraph is not active. Call CreateTexture*() only during Prepare().");
                return default;
            }

            return s_CurrentRenderGraph.CreateTexture(desc);
        }

        /// <summary>
        /// Creates a CoreRP RenderGraph-managed frame buffer and registers its access for a specific pass during Prepare().
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static BufferHandle CreateBufferForPass(
            IRenderPass pass,
            in BufferDesc desc,
            AccessFlags access = AccessFlags.ReadWrite)
        {
            var handle = CreateBufferHandle(in desc);
            RegisterImportedBufferForPass(pass, handle, access);
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static BufferHandle CreateBufferHandle(in BufferDesc desc)
        {
            if (s_CurrentRenderGraph == null)
            {
                Debug.LogWarning("[VividRP] Cannot create buffer: RenderGraph is not active. Call CreateBuffer*() only during Prepare().");
                return default;
            }

            return s_CurrentRenderGraph.CreateBuffer(desc);
        }

        /// <summary>
        /// Imports an external RTHandle for a specific pass during Prepare().
        /// Returns a TextureHandle that can be assigned to pass member variables.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TextureHandle ImportTextureForPass(IRenderPass pass, RTHandle rtHandle, AccessFlags access = AccessFlags.Read)
        {
            var handle = ImportTextureHandle(rtHandle);
            RegisterImportedTextureForPass(pass, handle, access);
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TextureHandle ImportTextureHandle(RTHandle rtHandle)
        {
            if (s_CurrentRenderGraph == null)
            {
                Debug.LogWarning("[VividRP] Cannot import texture: RenderGraph is not active. Call Import() only during Prepare().");
                return default;
            }

            if (rtHandle == null)
            {
                Debug.LogWarning("[VividRP] Cannot import texture: RTHandle is null");
                return default;
            }

            if (!s_TextureImportCache.TryGetValue(rtHandle, out var handle))
            {
                handle = s_CurrentRenderGraph.ImportTexture(rtHandle);
                s_TextureImportCache.Add(rtHandle, handle);
            }

            return handle;
        }

        internal static void BindImportedTexture(RenderGraphTexture texture, TextureHandle handle)
        {
            if (texture == null || !handle.IsValid())
                return;

            texture.SetImportedHandle(handle);
            s_FrameImportedTextures.Add(texture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static BufferHandle ImportBufferForPass(
            IRenderPass pass,
            GraphicsBuffer graphicsBuffer,
            AccessFlags access = AccessFlags.Read)
        {
            var handle = ImportBufferHandle(graphicsBuffer);
            RegisterImportedBufferForPass(pass, handle, access);
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static BufferHandle ImportBufferHandle(GraphicsBuffer graphicsBuffer)
        {
            if (s_CurrentRenderGraph == null)
            {
                Debug.LogWarning("[VividRP] Cannot import buffer: RenderGraph is not active. Call Import() only during Prepare().");
                return default;
            }

            if (graphicsBuffer == null)
            {
                Debug.LogWarning("[VividRP] Cannot import buffer: GraphicsBuffer is null");
                return default;
            }

            if (!s_BufferImportCache.TryGetValue(graphicsBuffer, out var handle))
            {
                handle = s_CurrentRenderGraph.ImportBuffer(graphicsBuffer);
                s_BufferImportCache.Add(graphicsBuffer, handle);
            }

            return handle;
        }

        internal static void BindImportedBuffer(RenderGraphBuffer buffer, BufferHandle handle)
        {
            if (buffer == null || !handle.IsValid())
                return;

            buffer.SetImportedHandle(handle);
            s_FrameImportedBuffers.Add(buffer);
        }

        internal static bool IsPassTextureImportActive => s_CurrentRenderGraph != null;

        internal static void RegisterImportedTextureForPass(
            IRenderPass pass,
            TextureHandle handle,
            AccessFlags access = AccessFlags.Read)
        {
            if (pass == null || !handle.IsValid())
                return;

            var importedHandle = ImportedPassHandle.Texture(handle, access);
            RegisterImportedHandleForPass(pass, importedHandle);
        }

        internal static void RegisterImportedBufferForPass(
            IRenderPass pass,
            BufferHandle handle,
            AccessFlags access = AccessFlags.Read)
        {
            if (pass == null || !handle.IsValid())
                return;

            var importedHandle = ImportedPassHandle.Buffer(handle, access);
            RegisterImportedHandleForPass(pass, importedHandle);
        }

        private static void RegisterImportedHandleForPass(IRenderPass pass, ImportedPassHandle importedHandle)
        {
            if (!s_PassImportedHandles.TryGetValue(pass, out var handles))
            {
                handles = new List<ImportedPassHandle>(32);
                s_PassImportedHandles[pass] = handles;
            }

            for (var i = 0; i < handles.Count; i++)
            {
                if (handles[i].HasSameHandle(importedHandle))
                {
                    var mergedAccess = handles[i].Access | importedHandle.Access;
                    if (mergedAccess != handles[i].Access)
                        handles[i] = handles[i].WithAccess(mergedAccess);
                    return;
                }
            }

            handles.Add(importedHandle);
        }

        /// <summary>
        /// Imports an external RTHandle into a RenderGraphTexture for use in passes.
        /// The imported texture will be available for the current frame only.
        /// Call this before RecordRenderGraph() to make the external resource available to passes.
        /// </summary>
        /// <param name="texture">The RenderGraphTexture to import into</param>
        /// <param name="rtHandle">The external RTHandle to import</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ImportTexture(RenderGraphTexture texture, RTHandle rtHandle)
        {
            if (texture == null)
            {
                Debug.LogWarning("[VividRP] Cannot import texture: RenderGraphTexture is null");
                return;
            }

            if (rtHandle == null)
            {
                Debug.LogWarning("[VividRP] Cannot import texture: RTHandle is null");
                return;
            }

            s_ImportedRTHandles[texture] = rtHandle;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void CommitFrame()
        {
            using var commitFrameScope = RenderPassProfilingUtility.CommitFrameMarker.Auto();
            VirtualTextureSystem.CommitPageTableUpdates();
            if (s_FrameData.Contains<VividGlobalSdfFrameData>())
                s_FrameData.Get<VividGlobalSdfFrameData>().Commit();
            if (s_FrameData.Contains<FrameResourceTable>())
                s_FrameData.Get<FrameResourceTable>().Reset();
            using (RenderPassProfilingUtility.CommitFrameClearImportedHandlesMarker.Auto())
            {
                ClearFrameImportedHandles();
            }
        }

        internal static bool HasRenderGizmoPrePostProcessBoundary(RenderGraphData graphAsset)
        {
            EnsureCompiled(graphAsset);
            return HasRenderGizmoPrePostProcessBoundary(s_RenderPasses);
        }

        internal static bool HasAntialiasingPass(RenderGraphData graphAsset)
        {
            EnsureCompiled(graphAsset);
            return HasAntialiasingPass(s_RenderPasses);
        }

        internal static bool HasCascadedShadowCasterPass => s_HasCascadedShadowCasterPass;

        internal static void RegisterCascadedShadowCasterPass()
        {
            s_HasCascadedShadowCasterPass = true;
            if (s_ActiveSession != null)
                s_ActiveSession.HasCascadedShadowCasterPass = true;
        }

        internal static bool HasRenderGizmoPrePostProcessBoundary(IReadOnlyList<IRenderPass> renderPasses)
        {
            if (renderPasses == null)
                return false;

            for (var index = 0; index < renderPasses.Count; index++)
            {
                var renderPass = renderPasses[index];
                if (renderPass is IRenderGizmoPrePostProcessBoundaryPass)
                    return true;
            }

            return false;
        }

        internal static bool HasAntialiasingPass(IReadOnlyList<IRenderPass> renderPasses)
        {
            if (renderPasses == null)
                return false;

            for (var index = 0; index < renderPasses.Count; index++)
            {
                var renderPass = renderPasses[index];
                if (renderPass is AntialiasingPass)
                    return true;
            }

            return false;
        }

        internal static bool HasNeuralRenderingPass(IReadOnlyList<IRenderPass> renderPasses)
        {
            if (renderPasses == null)
                return false;

            for (var index = 0; index < renderPasses.Count; index++)
            {
                if (renderPasses[index] is DLSSNeuralRenderingPass)
                    return true;
            }

            return false;
        }

        internal static bool ShouldRenderPreImageEffectGizmosOutsideRenderGraph(RenderGraphData graphAsset)
        {
            return ShouldRenderPreImageEffectGizmosOutsideRenderGraph(
                HasRenderGizmoPrePostProcessBoundary(graphAsset),
                s_RenderedPreImageEffectGizmosInGraph);
        }

        internal static bool ShouldRenderPreImageEffectGizmosOutsideRenderGraph(
            bool hasRenderGizmoPrePostProcessBoundary,
            bool renderedPreImageEffectGizmosInGraph)
        {
            return !hasRenderGizmoPrePostProcessBoundary || !renderedPreImageEffectGizmosInGraph;
        }

        /// <summary>
        /// Clears all imported textures at the start of each frame.
        /// </summary>
        private static void ClearImportedTextures()
        {
            foreach (var importedTexture in s_ImportedRTHandles.Keys)
            {
                importedTexture?.ClearImportedHandle();
            }

            s_ImportedRTHandles.Clear();
            foreach (var handles in s_PassImportedHandles.Values)
                handles?.Clear();
            ClearPassWrittenHistories();
            s_TextureImportCache.Clear();
            s_BufferImportCache.Clear();
            s_CurrentRenderGraph = null;
        }

        private static void ClearFrameImportedHandles()
        {
            foreach (var texture in s_FrameImportedTextures)
            {
                texture?.ClearImportedHandle();
            }
            foreach (var buffer in s_FrameImportedBuffers)
            {
                buffer?.ClearImportedHandle();
            }

            s_FrameImportedTextures.Clear();
            s_FrameImportedBuffers.Clear();
        }

        internal static void EnsureCompiled(RenderGraphData graphAsset)
        {
            if (s_IsCompiled && s_CurrentGraphAsset == graphAsset)
            {
                if (graphAsset == null || graphAsset.ImportVersion == s_CurrentImportVersion)
                    return;
            }

            if (graphAsset == null)
            {
                if (s_FallbackSession != null && s_FallbackSession.Matches(null))
                {
                    ActivateSession(s_FallbackSession);
                    return;
                }
            }
            else if (s_CompiledSessions.TryGetValue(graphAsset, out var cachedSession)
                     && cachedSession != null
                     && cachedSession.Matches(graphAsset))
            {
                ActivateSession(cachedSession);
                return;
            }

            Compile(graphAsset);
        }

        private static void Compile(RenderGraphData graphAsset)
        {
            using var compileScope = RenderPassProfilingUtility.CompileMarker.Auto();
            PruneDeadSessions();

            if (graphAsset == null)
            {
                if (s_FallbackSession != null)
                {
                    var oldFallback = s_FallbackSession;
                    s_FallbackSession = null;
                    DisposeSession(oldFallback);
                }
            }
            else if (s_CompiledSessions.TryGetValue(graphAsset, out var existingSession))
            {
                s_CompiledSessions.Remove(graphAsset);
                DisposeSession(existingSession);
            }

            var session = new CompiledRenderGraphSession
            {
                GraphAsset = graphAsset,
                ImportVersion = graphAsset != null ? graphAsset.ImportVersion : 0,
                IsCompiled = false,
            };
            ActivateSession(session);

            if (graphAsset == null)
            {
                // Fallback graph (keeps the pipeline running without an authored asset).
                var fallbackPass = new FullScreenPass();
                session.PassIndices[fallbackPass] = 0;
                session.RenderPasses.Add(fallbackPass);
                session.RuntimePassDefinitions.Add(null);
            }
            else
            {
                var passDefinitions = graphAsset.Passes ?? new List<RenderGraphPassDefinition>();
                var textures = CreateRuntimeTextures(graphAsset);
                var buffers = CreateRuntimeBuffers(graphAsset);
                var renderLists = CreateRuntimeRenderLists(graphAsset);
                var accelerationStructures = CreateRuntimeAccelerationStructures(graphAsset);
                var indexedPasses = new IRenderPass[passDefinitions.Count];
                var indexedPassTypes = new Type[passDefinitions.Count];

                for (var passIndex = 0; passIndex < passDefinitions.Count; passIndex++)
                {
                    var passDef = passDefinitions[passIndex];
                    if (string.IsNullOrEmpty(passDef?.PassType))
                        continue;

                    var passType = ResolveType(passDef.PassType);
                    if (passType == null)
                    {
                        Debug.LogWarning($"[VividRP] Could not resolve pass type: {passDef.PassType}");
                        continue;
                    }

                    if (!typeof(IRenderPass).IsAssignableFrom(passType))
                    {
                        Debug.LogWarning($"[VividRP] Pass type does not implement IRenderPass: {passType.FullName}");
                        continue;
                    }

                    IRenderPass pass;
                    try
                    {
                        pass = (IRenderPass)Activator.CreateInstance(passType);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                        continue;
                    }

                    RenderGraphPassFloatParameterUtility.ApplyFloatParameters(pass, passType, passDef?.FloatParameters);
                    RenderGraphPassEnumParameterUtility.ApplyEnumParameters(pass, passType, passDef?.EnumParameters);
                    RenderGraphPassRenderListDescParameterUtility.ApplyParameters(
                        pass,
                        passType,
                        passDef?.RenderListDescParameters);

                    ApplyResourceBindings(
                        pass,
                        passType,
                        passDef,
                        textures,
                        buffers,
                        renderLists,
                        accelerationStructures);

                    indexedPasses[passIndex] = pass;
                    indexedPassTypes[passIndex] = passType;
                    var accessOverrides = BuildResourceAccessOverrides(passType, passDef);
                    if (accessOverrides != null && accessOverrides.Count > 0)
                        session.PassResourceAccessOverrides[pass] = accessOverrides;

                    session.PassIndices[pass] = session.RenderPasses.Count;
                    session.RenderPasses.Add(pass);
                    session.RuntimePassDefinitions.Add(passDef);
                }

                for (var passIndex = 0; passIndex < passDefinitions.Count; passIndex++)
                {
                    var pass = indexedPasses[passIndex];
                    var passType = indexedPassTypes[passIndex];
                    if (pass == null || passType == null)
                        continue;

                    ApplyPassFieldBindings(
                        passIndex,
                        pass,
                        passType,
                        passDefinitions,
                        indexedPasses,
                        indexedPassTypes);
                }

                EnsureMaterialClassificationGBuffer1Bindings(
                    passDefinitions,
                    indexedPasses,
                    indexedPassTypes);

                EnsureFrameResourceSlotOrdering(session);
            }

            foreach (var pass in session.RenderPasses)
            {
                CreateRenderPass(pass);
                GetCurrentPassResources(pass);
            }

            session.EnsurePassActiveStatesCapacity(session.RenderPasses.Count);
            session.IsCompiled = true;

            if (graphAsset == null)
                s_FallbackSession = session;
            else
                s_CompiledSessions[graphAsset] = session;

            ActivateSession(session);
        }

        // Enforces [FrameResourceSlot] Write -> ReadWrite -> Read ordering even for pre-imported
        // RenderGraph assets that have not yet been reimported after new slot attributes are added.
        private static void EnsureFrameResourceSlotOrdering(CompiledRenderGraphSession session)
        {
            if (session == null || session.RenderPasses.Count <= 1)
                return;

            int count = session.RenderPasses.Count;
            var slotMaps = new Dictionary<string, AccessFlags>[count];
            bool hasAnySlot = false;
            for (int i = 0; i < count; i++)
            {
                var pass = session.RenderPasses[i];
                if (pass == null)
                    continue;
                Dictionary<string, AccessFlags> map = null;
                foreach (var attr in pass.GetType().EnumerateFrameResourceSlotAccesses())
                {
                    if (string.IsNullOrWhiteSpace(attr.SlotName))
                        continue;
                    map ??= new Dictionary<string, AccessFlags>(StringComparer.Ordinal);
                    map[attr.SlotName] = map.TryGetValue(attr.SlotName, out var existing)
                        ? existing | attr.Access
                        : attr.Access;
                    hasAnySlot = true;
                }
                slotMaps[i] = map;
            }

            if (!hasAnySlot)
                return;

            var deps = new HashSet<int>[count];
            for (int i = 0; i < count; i++)
                deps[i] = new HashSet<int>();

            bool needsReorder = false;
            for (int i = 0; i < count; i++)
            {
                var readerMap = slotMaps[i];
                if (readerMap == null)
                    continue;
                foreach (var kv in readerMap)
                {
                    var access = kv.Value;
                    if ((access & AccessFlags.Read) == 0)
                        continue;
                    bool currentWrites = (access & AccessFlags.Write) != 0;
                    for (int j = 0; j < count; j++)
                    {
                        if (j == i)
                            continue;
                        var writerMap = slotMaps[j];
                        if (writerMap == null || !writerMap.TryGetValue(kv.Key, out var writerAccess))
                            continue;
                        if ((writerAccess & AccessFlags.Write) == 0)
                            continue;
                        if (!currentWrites || (writerAccess & AccessFlags.Read) == 0)
                        {
                            deps[i].Add(j);
                            if (j > i)
                                needsReorder = true;
                        }
                    }
                }
            }

            if (!needsReorder)
                return;

            static bool BindingWritesResource(CompiledRenderGraphSession s, IRenderPass pass, RenderGraphPassResourceBinding b)
            {
                if (pass == null || b == null || string.IsNullOrEmpty(b.FieldName))
                    return false;
                var meta = PassTypeMetadataCache.GetOrCreate(pass.GetType());
                if (meta == null || !meta.TryGetResourceField(b.FieldName, out var fieldMeta) || fieldMeta?.ResourceAttribute == null)
                    return false;
                AccessFlags access = fieldMeta.ResourceAttribute.Access;
                if (s.PassResourceAccessOverrides.TryGetValue(pass, out var overrides)
                    && overrides != null
                    && overrides.TryGetValue(fieldMeta.Field.Name, out var overrideAccess))
                {
                    access = overrideAccess;
                }
                return (access & AccessFlags.Write) != 0;
            }

            // Preserve existing PassField and shared-resource WAW/WAR/RAW dependencies (excluding benign RAR).
            for (int i = 0; i < count; i++)
            {
                var passI = session.RenderPasses[i];
                var defI = i < session.RuntimePassDefinitions.Count ? session.RuntimePassDefinitions[i] : null;
                if (defI?.ResourceBindings == null)
                    continue;
                for (int b = 0; b < defI.ResourceBindings.Count; b++)
                {
                    var binding = defI.ResourceBindings[b];
                    if (binding == null)
                        continue;
                    if (binding.SourceKind == RenderGraphPassBindingSourceKind.PassField)
                    {
                        if (binding.SourcePassIndex >= 0 && binding.SourcePassIndex < count && binding.SourcePassIndex != i)
                            deps[i].Add(binding.SourcePassIndex);
                        continue;
                    }
                    if (binding.SourceKind != RenderGraphPassBindingSourceKind.Resource)
                        continue;
                    bool iWrites = BindingWritesResource(session, passI, binding);
                    for (int j = 0; j < i; j++)
                    {
                        var passJ = session.RenderPasses[j];
                        var defJ = j < session.RuntimePassDefinitions.Count ? session.RuntimePassDefinitions[j] : null;
                        if (defJ?.ResourceBindings == null)
                            continue;
                        for (int bj = 0; bj < defJ.ResourceBindings.Count; bj++)
                        {
                            var other = defJ.ResourceBindings[bj];
                            if (other == null || other.SourceKind != RenderGraphPassBindingSourceKind.Resource)
                                continue;
                            if (other.ResourceKind == binding.ResourceKind && other.ResourceIndex == binding.ResourceIndex)
                            {
                                if (iWrites || BindingWritesResource(session, passJ, other))
                                    deps[i].Add(j);
                                break;
                            }
                        }
                    }
                }
            }

            // Stable Kahn topological sort (always pick lowest original index among ready nodes).
            var indegree = new int[count];
            var dependents = new List<int>[count];
            for (int i = 0; i < count; i++)
                dependents[i] = new List<int>();
            for (int i = 0; i < count; i++)
            {
                indegree[i] = deps[i].Count;
                foreach (int dep in deps[i])
                    dependents[dep].Add(i);
            }

            var ordered = new List<int>(count);
            var visited = new bool[count];
            for (int step = 0; step < count; step++)
            {
                int next = -1;
                for (int i = 0; i < count; i++)
                {
                    if (!visited[i] && indegree[i] == 0)
                    {
                        next = i;
                        break;
                    }
                }
                if (next < 0)
                    return; // Cycle guard: leave existing order unchanged.
                visited[next] = true;
                ordered.Add(next);
                var nextDependents = dependents[next];
                for (int k = 0; k < nextDependents.Count; k++)
                    indegree[nextDependents[k]]--;
            }

            var reorderedPasses = new List<IRenderPass>(count);
            var reorderedDefs = new List<RenderGraphPassDefinition>(count);
            for (int newIdx = 0; newIdx < count; newIdx++)
            {
                int oldIdx = ordered[newIdx];
                reorderedPasses.Add(session.RenderPasses[oldIdx]);
                reorderedDefs.Add(oldIdx < session.RuntimePassDefinitions.Count ? session.RuntimePassDefinitions[oldIdx] : null);
            }

            session.RenderPasses.Clear();
            session.RenderPasses.AddRange(reorderedPasses);
            session.RuntimePassDefinitions.Clear();
            session.RuntimePassDefinitions.AddRange(reorderedDefs);
            session.PassIndices.Clear();
            for (int i = 0; i < count; i++)
                session.PassIndices[session.RenderPasses[i]] = i;
        }

        internal static bool[] GetPassActiveStatesBuffer(int passCount)
        {
            if (s_PassActiveStates.Length < passCount)
            {
                s_PassActiveStates = s_ActiveSession != null
                    ? s_ActiveSession.EnsurePassActiveStatesCapacity(passCount)
                    : new bool[passCount];
            }

            return s_PassActiveStates;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static RenderGraphTexture[] CreateRuntimeTextures(RenderGraphData graphAsset)
        {
            if (graphAsset.TextureDescriptors == null || graphAsset.TextureDescriptors.Count == 0)
                return Array.Empty<RenderGraphTexture>();

            var textures = new RenderGraphTexture[graphAsset.TextureDescriptors.Count];
            for (var i = 0; i < textures.Length; i++)
            {
                var texture = new RenderGraphTexture();
                var desc = graphAsset.TextureDescriptors[i];
                texture.desc = desc != null ? desc.Clone() : new RenderGraphTextureDesc();
                textures[i] = texture;
            }

            return textures;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static RenderGraphBuffer[] CreateRuntimeBuffers(RenderGraphData graphAsset)
        {
            if (graphAsset.BufferDescriptors == null || graphAsset.BufferDescriptors.Count == 0)
                return Array.Empty<RenderGraphBuffer>();

            var buffers = new RenderGraphBuffer[graphAsset.BufferDescriptors.Count];
            for (var i = 0; i < buffers.Length; i++)
            {
                var buffer = new RenderGraphBuffer();
                var desc = graphAsset.BufferDescriptors[i];
                buffer.desc = desc != null ? desc.Clone() : new RenderGraphBufferDesc();
                buffers[i] = buffer;
            }

            return buffers;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static RenderGraphRenderList[] CreateRuntimeRenderLists(RenderGraphData graphAsset)
        {
            if (graphAsset.RenderListDescriptors == null || graphAsset.RenderListDescriptors.Count == 0)
                return Array.Empty<RenderGraphRenderList>();

            var renderLists = new RenderGraphRenderList[graphAsset.RenderListDescriptors.Count];
            for (var i = 0; i < renderLists.Length; i++)
            {
                var renderList = new RenderGraphRenderList();
                var desc = graphAsset.RenderListDescriptors[i];
                renderList.desc = desc != null ? desc.Clone() : new RenderGraphRenderListDesc();
                renderLists[i] = renderList;
            }

            return renderLists;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static RenderGraphAccelerationStructure[] CreateRuntimeAccelerationStructures(RenderGraphData graphAsset)
        {
            if (graphAsset.AccelerationStructureDescriptors == null || graphAsset.AccelerationStructureDescriptors.Count == 0)
                return Array.Empty<RenderGraphAccelerationStructure>();

            var accelerationStructures = new RenderGraphAccelerationStructure[graphAsset.AccelerationStructureDescriptors.Count];
            for (var i = 0; i < accelerationStructures.Length; i++)
            {
                var accelerationStructure = new RenderGraphAccelerationStructure();
                var desc = graphAsset.AccelerationStructureDescriptors[i];
                accelerationStructure.desc = desc != null
                    ? desc.Clone()
                    : new RenderGraphAccelerationStructureDesc();
                accelerationStructures[i] = accelerationStructure;
            }

            return accelerationStructures;
        }

        private static Type ResolveType(string assemblyQualifiedOrFullName)
        {
            if (string.IsNullOrEmpty(assemblyQualifiedOrFullName))
                return null;

            var type = Type.GetType(assemblyQualifiedOrFullName, throwOnError: false);
            if (type != null)
                return type;

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                type = assembly.GetType(assemblyQualifiedOrFullName, throwOnError: false);
                if (type != null)
                    return type;
            }

            if (assemblyQualifiedOrFullName.StartsWith(
                    "VividRP.Runtime.RenderPass.Core.CSMShadowResolvePass",
                    StringComparison.Ordinal))
            {
                return typeof(VividRP.Runtime.RenderPass.Core.ScreenSpaceShadowPass);
            }

            return null;
        }
        private static bool TryResolvePassField(
            PassTypeMetadata metadata,
            Type passType,
            string fieldName,
            out FieldInfo field,
            out PassResourceFieldMetadata fieldMeta)
        {
            if (metadata != null && metadata.TryGetResourceField(fieldName, out fieldMeta))
            {
                field = fieldMeta.Field;
                return field != null;
            }

            fieldMeta = null;
            field = passType != null ? passType.GetInstanceField(fieldName) : null;
            return field != null;
        }

        private static bool IsFieldDeclaredTransient(FieldInfo field, PassResourceFieldMetadata fieldMeta)
        {
            return fieldMeta != null
                ? fieldMeta.IsDeclaredTransient
                : field.IsDeclaredTransientResourceField();
        }

        private static object GetPassFieldValue(object pass, FieldInfo field, PassResourceFieldMetadata fieldMeta)
        {
            if (fieldMeta?.Getter != null)
                return fieldMeta.Getter(pass);

            return field?.GetValue(pass);
        }

        private static void SetPassFieldValue(object pass, FieldInfo field, PassResourceFieldMetadata fieldMeta, object value)
        {
            if (fieldMeta?.Setter != null)
            {
                fieldMeta.Setter(pass, value);
                return;
            }

            field?.SetValue(pass, value);
        }

        private static object GetBypassFieldValue(IRenderPass pass, FieldInfo field)
        {
            if (pass == null || field == null)
                return null;

            var metadata = PassTypeMetadataCache.GetOrCreate(pass.GetType());
            if (metadata != null && metadata.TryGetResourceField(field.Name, out var fieldMeta) && fieldMeta.Getter != null)
                return fieldMeta.Getter(pass);

            return field.GetValue(pass);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ApplyResourceBindings(
            IRenderPass pass,
            Type passType,
            RenderGraphPassDefinition passDef,
            RenderGraphTexture[] textures,
            RenderGraphBuffer[] buffers,
            RenderGraphRenderList[] renderLists,
            RenderGraphAccelerationStructure[] accelerationStructures)
        {
            if (passDef.ResourceBindings == null || passDef.ResourceBindings.Count == 0)
                return;

            var metadata = PassTypeMetadataCache.GetOrCreate(passType);
            foreach (var binding in passDef.ResourceBindings)
            {
                if (binding == null || string.IsNullOrEmpty(binding.FieldName))
                    continue;

                if (!TryResolvePassField(metadata, passType, binding.FieldName, out var field, out var fieldMeta))
                    continue;

                if (IsFieldDeclaredTransient(field, fieldMeta))
                {
                    LogSkippedTransientResourceBinding(passType, binding.FieldName);
                    continue;
                }

                if (binding.SourceKind == RenderGraphPassBindingSourceKind.PassField)
                    continue;

                switch (binding.ResourceKind)
                {
                    case RenderGraphResourceKind.Texture:
                        if (field.FieldType != typeof(RenderGraphTexture))
                            break;

                        if (binding.ResourceIndex >= 0 && binding.ResourceIndex < textures.Length)
                        {
                            SetPassFieldValue(pass, field, fieldMeta, textures[binding.ResourceIndex]);
                        }
                        break;
                    case RenderGraphResourceKind.Buffer:
                        if (binding.ResourceIndex >= 0 && binding.ResourceIndex < buffers.Length &&
                            field.FieldType == typeof(RenderGraphBuffer))
                        {
                            SetPassFieldValue(pass, field, fieldMeta, buffers[binding.ResourceIndex]);
                        }
                        break;
                    case RenderGraphResourceKind.RenderList:
                        if (binding.ResourceIndex >= 0 && binding.ResourceIndex < renderLists.Length &&
                            field.FieldType == typeof(RenderGraphRenderList))
                        {
                            SetPassFieldValue(pass, field, fieldMeta, renderLists[binding.ResourceIndex]);
                        }
                        break;
                    case RenderGraphResourceKind.AccelerationStructure:
                        if (binding.ResourceIndex >= 0 && binding.ResourceIndex < accelerationStructures.Length &&
                            field.FieldType == typeof(RenderGraphAccelerationStructure))
                        {
                            SetPassFieldValue(pass, field, fieldMeta, accelerationStructures[binding.ResourceIndex]);
                        }
                        break;
                }
            }
        }

        private static void ApplyPassFieldBindings(
            int passIndex,
            IRenderPass pass,
            Type passType,
            IReadOnlyList<RenderGraphPassDefinition> passDefinitions,
            IReadOnlyList<IRenderPass> indexedPasses,
            IReadOnlyList<Type> indexedPassTypes)
        {
            var passDef = passDefinitions[passIndex];
            if (passDef?.ResourceBindings == null || passDef.ResourceBindings.Count == 0)
                return;

            var metadata = PassTypeMetadataCache.GetOrCreate(passType);
            foreach (var binding in passDef.ResourceBindings)
            {
                if (binding == null || binding.SourceKind != RenderGraphPassBindingSourceKind.PassField || string.IsNullOrEmpty(binding.FieldName))
                    continue;

                if (!TryResolvePassField(metadata, passType, binding.FieldName, out var field, out var fieldMeta))
                    continue;

                if (IsFieldDeclaredTransient(field, fieldMeta))
                {
                    LogSkippedTransientResourceBinding(passType, binding.FieldName);
                    continue;
                }

                var sourcePassType = binding.SourcePassIndex >= 0 && binding.SourcePassIndex < indexedPassTypes.Count
                    ? indexedPassTypes[binding.SourcePassIndex]
                    : null;
                var sourceMetadata = PassTypeMetadataCache.GetOrCreate(sourcePassType);
                if (TryResolvePassField(sourceMetadata, sourcePassType, binding.SourceFieldName, out var sourceField, out var sourceFieldMeta)
                    && IsFieldDeclaredTransient(sourceField, sourceFieldMeta))
                {
                    LogSkippedTransientResourceBinding(sourcePassType, binding.SourceFieldName);
                    continue;
                }

                var sharedResource = ResolvePassFieldValue(
                    binding.SourcePassIndex,
                    binding.SourceFieldName,
                    indexedPasses,
                    indexedPassTypes,
                    passDefinitions,
                    new HashSet<string>(StringComparer.Ordinal));

                if (sharedResource != null && field.FieldType.IsInstanceOfType(sharedResource))
                {
                    SetPassFieldValue(pass, field, fieldMeta, sharedResource);
                }
            }
        }

        // Legacy .vrdg graphs that predate MaterialClassificationPass or ForwardRefractionPass's
        // GBuffer1 read port do not explicitly wire m_GBuffer1. Auto-bind m_GBuffer1 from the same
        // GBuffer producer (or DeferredLightingPass / GBufferPass / VisibilityBufferGBufferResolvePass)
        // at graph compile time with zero per-frame runtime overhead.
        private static void EnsureMaterialClassificationGBuffer1Bindings(
            IReadOnlyList<RenderGraphPassDefinition> passDefinitions,
            IReadOnlyList<IRenderPass> indexedPasses,
            IReadOnlyList<Type> indexedPassTypes)
        {
            for (var passIndex = 0; passIndex < passDefinitions.Count; passIndex++)
            {
                var pass = indexedPasses[passIndex];
                var passType = indexedPassTypes[passIndex];
                if (pass == null
                    || (passType != typeof(VividRP.Runtime.RenderPass.Core.MaterialClassificationPass)
                        && passType != typeof(VividRP.Runtime.RenderPass.Core.ForwardRefractionPass)))
                    continue;

                var passDef = passDefinitions[passIndex];
                bool hasGBuffer1Binding = false;
                RenderGraphPassResourceBinding gbuffer0Binding = null;
                if (passDef?.ResourceBindings != null)
                {
                    foreach (var binding in passDef.ResourceBindings)
                    {
                        if (binding == null)
                            continue;
                        if (binding.FieldName == "m_GBuffer1")
                            hasGBuffer1Binding = true;
                        else if (binding.FieldName == "m_GBuffer0")
                            gbuffer0Binding = binding;
                    }
                }

                if (hasGBuffer1Binding)
                    continue;

                var metadata = PassTypeMetadataCache.GetOrCreate(passType);
                if (!TryResolvePassField(metadata, passType, "m_GBuffer1", out var targetField, out var targetFieldMeta))
                    continue;

                object resolvedGBuffer1 = null;
                if (gbuffer0Binding != null
                    && gbuffer0Binding.SourceKind == RenderGraphPassBindingSourceKind.PassField
                    && gbuffer0Binding.SourcePassIndex >= 0
                    && gbuffer0Binding.SourcePassIndex < indexedPasses.Count)
                {
                    resolvedGBuffer1 = ResolvePassFieldValue(
                        gbuffer0Binding.SourcePassIndex,
                        "m_GBuffer1",
                        indexedPasses,
                        indexedPassTypes,
                        passDefinitions,
                        new HashSet<string>(StringComparer.Ordinal));
                }

                if (resolvedGBuffer1 == null)
                {
                    resolvedGBuffer1 = TryFindPassGBuffer1(
                        indexedPasses,
                        indexedPassTypes,
                        typeof(VividRP.Runtime.RenderPass.Core.DeferredLightingPass));
                }

                if (resolvedGBuffer1 == null)
                {
                    resolvedGBuffer1 = TryFindPassGBuffer1(
                        indexedPasses,
                        indexedPassTypes,
                        typeof(VividRP.Runtime.RenderPass.Core.VisibilityBufferGBufferResolvePass));
                }

                if (resolvedGBuffer1 == null)
                {
                    resolvedGBuffer1 = TryFindPassGBuffer1(
                        indexedPasses,
                        indexedPassTypes,
                        typeof(VividRP.Runtime.RenderPass.Core.GBufferPass));
                }

                if (resolvedGBuffer1 != null && targetField.FieldType.IsInstanceOfType(resolvedGBuffer1))
                {
                    SetPassFieldValue(pass, targetField, targetFieldMeta, resolvedGBuffer1);
                }
            }
        }

        private static object TryFindPassGBuffer1(
            IReadOnlyList<IRenderPass> indexedPasses,
            IReadOnlyList<Type> indexedPassTypes,
            Type expectedPassType)
        {
            for (var otherIndex = 0; otherIndex < indexedPasses.Count; otherIndex++)
            {
                var otherType = indexedPassTypes[otherIndex];
                if (otherType != expectedPassType || indexedPasses[otherIndex] == null)
                    continue;

                var otherMetadata = PassTypeMetadataCache.GetOrCreate(otherType);
                if (TryResolvePassField(otherMetadata, otherType, "m_GBuffer1", out var otherField, out var otherFieldMeta))
                {
                    var value = GetPassFieldValue(indexedPasses[otherIndex], otherField, otherFieldMeta);
                    if (value != null)
                        return value;
                }
            }

            return null;
        }

        private static Dictionary<string, AccessFlags> BuildResourceAccessOverrides(Type passType, RenderGraphPassDefinition passDef)
        {
            if (passType == null || passDef?.ResourceBindings == null || passDef.ResourceBindings.Count == 0)
                return null;

            Dictionary<string, AccessFlags> accessOverrides = null;
            var metadata = PassTypeMetadataCache.GetOrCreate(passType);

            foreach (var binding in passDef.ResourceBindings)
            {
                if (binding == null
                    || string.IsNullOrEmpty(binding.FieldName))
                {
                    continue;
                }

                if (!metadata.TryGetResourceField(binding.FieldName, out var fieldMeta))
                    continue;

                var field = fieldMeta.Field;
                var attr = fieldMeta.ResourceAttribute;
                if (attr == null || fieldMeta.IsDeclaredTransient)
                    continue;

                var effectiveAccess = ShouldPreserveWriteOnlyColorAttachmentAccess(passType, binding, attr)
                    ? attr.Access
                    : RenderGraphPassBindingUtility.ResolveEffectiveAccess(binding, attr.Access);
                if (effectiveAccess == attr.Access)
                    continue;

                accessOverrides ??= new Dictionary<string, AccessFlags>(StringComparer.Ordinal);
                accessOverrides[field.Name] = effectiveAccess;
            }

            return accessOverrides;
        }

        private static bool ShouldPreserveWriteOnlyColorAttachmentAccess(
            Type passType,
            RenderGraphPassResourceBinding binding,
            RenderGraphResource attr)
        {
            return passType != null
                   && typeof(RasterPass).IsAssignableFrom(passType)
                   && binding != null
                   && RenderGraphPassBindingUtility.UsesInputConnection(binding.ConnectionKind)
                   && attr != null
                   && attr.AllowWriteOnlyInput
                   && attr.AttachmentIndex >= 0
                   && !attr.IsDepthAttachment
                   && (attr.Access & AccessFlags.Write) != 0
                   && (attr.Access & AccessFlags.Read) == 0;
        }

        private static object ResolvePassFieldValue(
            int passIndex,
            string fieldName,
            IReadOnlyList<IRenderPass> indexedPasses,
            IReadOnlyList<Type> indexedPassTypes,
            IReadOnlyList<RenderGraphPassDefinition> passDefinitions,
            ISet<string> visited)
        {
            if (passIndex < 0 || passIndex >= indexedPasses.Count || string.IsNullOrEmpty(fieldName))
                return null;

            var visitKey = $"{passIndex}:{fieldName}";
            if (!visited.Add(visitKey))
                return null;

            var sourcePass = indexedPasses[passIndex];
            var sourcePassType = indexedPassTypes[passIndex];
            if (sourcePass == null || sourcePassType == null)
                return null;

            var sourceMetadata = PassTypeMetadataCache.GetOrCreate(sourcePassType);
            if (!TryResolvePassField(sourceMetadata, sourcePassType, fieldName, out var sourceField, out var sourceFieldMeta))
                return null;

            if (IsFieldDeclaredTransient(sourceField, sourceFieldMeta))
                return null;

            var sourceValue = GetPassFieldValue(sourcePass, sourceField, sourceFieldMeta);
            var sourcePassDef = passDefinitions[passIndex];
            var sourceBinding = sourcePassDef?.ResourceBindings?.Find(binding => binding != null && binding.FieldName == fieldName);
            if (sourceBinding?.SourceKind == RenderGraphPassBindingSourceKind.PassField)
            {
                var resolvedValue = ResolvePassFieldValue(
                    sourceBinding.SourcePassIndex,
                    sourceBinding.SourceFieldName,
                    indexedPasses,
                    indexedPassTypes,
                    passDefinitions,
                    visited);
                if (resolvedValue != null && sourceField.FieldType.IsInstanceOfType(resolvedValue))
                {
                    SetPassFieldValue(sourcePass, sourceField, sourceFieldMeta, resolvedValue);
                    sourceValue = resolvedValue;
                }
            }

            return sourceValue;
        }

        private static void LogSkippedTransientResourceBinding(Type passType, string fieldName)
        {
            Debug.LogWarning(
                $"[VividRP] Skipping legacy RenderGraph binding for transient field '{fieldName}' on '{passType?.FullName ?? "<Unknown Pass>"}'.");
        }
#if UNITY_EDITOR
        private static void RecordRenderGizmosPass(
            RenderGraph renderGraph,
            GizmoSubset gizmoSubset,
            RenderGraphTexture colorTexture,
            RenderGraphTexture depthTexture,
            Dictionary<RenderGraphTexture, TextureHandle> textureCache)
        {
            var camera = s_FrameData.GetOrCreate<VividCameraData>().camera;
            if (renderGraph == null || !VividRenderPipeline.CanRenderGizmos(camera) || colorTexture == null)
                return;

            if (!UnityEditor.Handles.ShouldRenderGizmos())
                return;

            using var builder = renderGraph.AddUnsafePass<RenderGizmosPassData>(
                gizmoSubset == GizmoSubset.PreImageEffects ? "PrePostprocessGizmos" : "Gizmos",
                out var passData);

            passData.Color = GetOrCreateTextureHandle(renderGraph, colorTexture, textureCache);
            passData.HasDepth = depthTexture != null;
            if (passData.HasDepth)
                passData.Depth = GetOrCreateTextureHandle(renderGraph, depthTexture, textureCache);
            passData.GizmoRendererList = renderGraph.CreateGizmoRendererList(camera, gizmoSubset);
            passData.ExposureTexture = GetGizmoExposureTexture();

            builder.UseTexture(passData.Color, AccessFlags.Write);
            if (passData.HasDepth)
                builder.UseTexture(passData.Depth, AccessFlags.ReadWrite);
            builder.UseRendererList(passData.GizmoRendererList);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc<RenderGizmosPassData>(s_RenderGizmosRenderFunc);
        }

        private static void ExecuteRenderGizmosPass(RenderGizmosPassData data, UnsafeGraphContext context)
        {
            Gizmos.exposure = data.ExposureTexture;
            if (data.HasDepth)
                context.cmd.SetRenderTarget(data.Color, data.Depth);
            else
                context.cmd.SetRenderTarget(data.Color);
            context.cmd.DrawRendererList(data.GizmoRendererList);
        }

        private static Texture GetGizmoExposureTexture()
        {
            var exposureData = s_FrameData.Get<VividExposureData>();
            return exposureData.currentExposureTexture;
        }

        private static bool TryGetPreImageEffectGizmoTargets(
            int boundaryPassIndex,
            PassResource boundaryResources,
            out RenderGraphTexture colorTexture,
            out RenderGraphTexture depthTexture)
        {
            colorTexture = GetPreImageEffectGizmoColorTexture(boundaryResources);
            depthTexture = GetPreImageEffectGizmoDepthTexture(boundaryPassIndex);
            return colorTexture != null;
        }

        private static RenderGraphTexture GetPreImageEffectGizmoColorTexture(PassResource boundaryResources)
        {
            if (boundaryResources?.Textures == null)
                return null;

            foreach (var entry in boundaryResources.Textures)
            {
                if (entry?.Texture == null || entry.IsDepthAttachment)
                    continue;

                if (string.Equals(entry.Name, "source", StringComparison.OrdinalIgnoreCase))
                    return entry.Texture;
            }

            foreach (var entry in boundaryResources.Textures)
            {
                if (entry?.Texture == null || entry.IsDepthAttachment)
                    continue;

                return entry.Texture;
            }

            return null;
        }

        private static RenderGraphTexture GetPreImageEffectGizmoDepthTexture(int boundaryPassIndex)
        {
            for (var passIndex = boundaryPassIndex - 1; passIndex >= 0; passIndex--)
            {
                var resources = GetCurrentPassResources(s_RenderPasses[passIndex]);
                if (resources?.Textures == null)
                    continue;

                foreach (var entry in resources.Textures)
                {
                    if (entry?.Texture == null || !entry.IsDepthAttachment)
                        continue;

                    if (entry.Texture.desc != null && entry.Texture.desc.DepthBufferBits == DepthBits.None)
                        continue;

                    return entry.Texture;
                }
            }

            return null;
        }
#endif

        public static void RecordRenderGraph(
            RenderGraph renderGraph,
            ScriptableRenderContext context,
            RenderGraphData graphAsset,
            bool enableAsyncCompute = true)
        {
            using var recordRenderGraphScope = RenderPassProfilingUtility.RecordRenderGraphMarker.Auto();
            using (RenderPassProfilingUtility.RecordRenderGraphEnsureCompiledMarker.Auto())
            {
                EnsureCompiled(graphAsset);
            }

            using (RenderPassProfilingUtility.RecordRenderGraphSetCurrentGraphMarker.Auto())
            {
                s_TextureImportCache.Clear();
                s_BufferImportCache.Clear();
                s_CurrentRenderGraph = renderGraph;
            }

            using (RenderPassProfilingUtility.RecordRenderGraphImportBlueNoiseMarker.Auto())
            {
                BlueNoise.Instance?.ImportResources(renderGraph);
            }

            var passDefinitions = s_RuntimePassDefinitions;
            bool[] passActiveStates;
            using (RenderPassProfilingUtility.RecordRenderGraphAllocatePassActiveStatesMarker.Auto())
            {
                passActiveStates = GetPassActiveStatesBuffer(s_RenderPasses.Count);
            }

            using (RenderPassProfilingUtility.PrepareAllMarker.Auto())
            {
                for (var passIndex = 0; passIndex < s_RenderPasses.Count; passIndex++)
                {
                    var pass = s_RenderPasses[passIndex];
                    var markers = GetPassMarkers(pass);
                    PassResource resources;
                    using (RenderPassProfilingUtility.RecordRenderGraphPrepareAllResolveResourcesMarker.Auto())
                    using (markers.RecordGraphResolveResources.Auto())
                    {
                        resources = GetCurrentPassResources(pass);
                    }

                    var passDefinition = GetRuntimePassDefinition(passDefinitions, passIndex);
                    bool isActive;
                    using (RenderPassProfilingUtility.RecordRenderGraphPrepareAllEvaluateActiveMarker.Auto())
                    {
                        isActive = IsRenderPassActive(pass);
                    }

                    passActiveStates[passIndex] = isActive;

                    if (isActive)
                    {
                        using (RenderPassProfilingUtility.RecordRenderGraphPrepareAllPrepareActiveMarker.Auto())
                        {
                            PrepareRenderPass(pass);
                        }

                        using (RenderPassProfilingUtility.RecordRenderGraphPrepareAllResolveResourcesMarker.Auto())
                        using (markers.RecordGraphResolveResources.Auto())
                        {
                            GetCurrentPassResources(pass);
                        }
                    }
                    else
                    {
                        using (RenderPassProfilingUtility.RecordRenderGraphPrepareAllApplyInactiveBypassMarker.Auto())
                        using (markers.RecordGraphInactiveBypass.Auto())
                        {
                            ApplyInactivePassBypassDescriptors(pass, resources, passDefinition);
                        }
                    }
                }

            }

            VirtualTextureSystem.RecordPageTableUpdates(renderGraph);

            // Resolve shared imported RenderGraph handles for water subsystems while s_TextureImportCache is active
            // so Async Compute producer passes share the exact TextureHandles declared by ForwardRefractionPass.
            TextureHandle oceanDispHandle = VividOceanSystem.IsActive && VividOceanSystem.DisplacementRTHandle != null
                ? ImportTextureHandle(VividOceanSystem.DisplacementRTHandle)
                : default;
            TextureHandle oceanDerivHandle = VividOceanSystem.IsActive && VividOceanSystem.DerivativesRTHandle != null
                ? ImportTextureHandle(VividOceanSystem.DerivativesRTHandle)
                : default;
            TextureHandle oceanSlopeMomentsHandle = VividOceanSystem.IsActive && VividOceanSystem.SlopeMomentsRTHandle != null
                ? ImportTextureHandle(VividOceanSystem.SlopeMomentsRTHandle)
                : default;
            TextureHandle oceanOrbitalHandle = VividOceanSystem.IsActive && VividOceanSystem.OrbitalRTHandle != null
                ? ImportTextureHandle(VividOceanSystem.OrbitalRTHandle)
                : default;
            BufferHandle oceanBuoyHandle = default;
            if (VividOceanSystem.HasPendingRenderGraphDispatch)
            {
                oceanBuoyHandle = VividOceanSystem.PendingBuoyancyGpuBuffer != null
                    ? ImportBufferHandle(VividOceanSystem.PendingBuoyancyGpuBuffer)
                    : default;
                VividOceanSystem.RecordRenderGraphPass(
                    renderGraph,
                    oceanDispHandle,
                    oceanDerivHandle,
                    oceanSlopeMomentsHandle,
                    oceanOrbitalHandle,
                    oceanBuoyHandle,
                    enableAsyncCompute);
            }

            var sdfFrameDataForWater = s_FrameData != null && s_FrameData.Contains<VividGlobalSdfFrameData>()
                ? s_FrameData.Get<VividGlobalSdfFrameData>()
                : null;
            bool hasActiveGlobalSdfPass = sdfFrameDataForWater != null
                && sdfFrameDataForWater.State != null
                && HasActivePassOfType<RenderPass.Core.GlobalSdfClipmapPass>(passActiveStates);

            TextureHandle shallowOutHandle = VividShallowWaterSystem.IsActive && VividShallowWaterSystem.OutputFieldRTHandle != null
                ? ImportTextureHandle(VividShallowWaterSystem.OutputFieldRTHandle)
                : default;
            TextureHandle coastalFoamAHandle = VividShallowWaterSystem.IsCoastalOceanModeActive && VividShallowWaterSystem.CoastalFoamARTHandle != null
                ? ImportTextureHandle(VividShallowWaterSystem.CoastalFoamARTHandle)
                : default;
            TextureHandle coastalFoamBHandle = VividShallowWaterSystem.IsCoastalOceanModeActive && VividShallowWaterSystem.CoastalFoamBRTHandle != null
                ? ImportTextureHandle(VividShallowWaterSystem.CoastalFoamBRTHandle)
                : default;
            TextureHandle rockRunoffPrevHandle = VividOceanShoreFieldSystem.IsActive && VividOceanShoreFieldSystem.RockRunoffRTHandle != null
                ? ImportTextureHandle(VividOceanShoreFieldSystem.RockRunoffRTHandle)
                : default;
            bool hasPendingShallowWater = VividShallowWaterSystem.HasPendingRenderGraphDispatch;
            if (hasPendingShallowWater)
            {
                bool deferAfterGlobalSdf = VividShallowWaterSystem.PendingWantsGlobalSdf && hasActiveGlobalSdfPass;

                if (!deferAfterGlobalSdf)
                {
                    VividShallowWaterSystem.RecordRenderGraphPass(
                        renderGraph,
                        shallowOutHandle,
                        oceanDispHandle,
                        oceanOrbitalHandle,
                        coastalFoamAHandle,
                        coastalFoamBHandle,
                        rockRunoffPrevHandle,
                        s_FrameData,
                        enableAsyncCompute);
                    hasPendingShallowWater = false;
                }
            }

            bool hasPendingOceanSpraySim = VividOceanSpraySystem.HasPendingSimulateJob;
            if (hasPendingOceanSpraySim && !hasActiveGlobalSdfPass)
            {
                VividOceanSpraySystem.RecordSimulatePass(
                    renderGraph,
                    oceanDispHandle,
                    oceanDerivHandle,
                    s_FrameData,
                    enableAsyncCompute);
                hasPendingOceanSpraySim = false;
            }

            s_CurrentRenderGraph = null;

            using (RenderPassProfilingUtility.RecordRenderGraphClearResourceCachesMarker.Auto())
            {
                ClearRecordGraphResourceCaches();
            }

            var textureCache = s_RecordGraphTextureCache;
            var bufferCache = s_RecordGraphBufferCache;
            var renderListCache = s_RecordGraphRenderListCache;
            var accelerationStructureCache = s_RecordGraphAccelerationStructureCache;
            var recordedPreImageEffectGizmos = false;
            var frameResources = FrameResourceTable.GetOrCreate(s_FrameData);
            TextureHandle pendingUnderwaterColorHandle = default;
            TextureHandle pendingUnderwaterDepthHandle = default;
            TextureHandle pendingUnderwaterOpaqueDepthHandle = default;
            TextureHandle pendingUnderwaterDirShadowHandle = default;
            TextureHandle underwaterAlbedoHandle = default;
            TextureHandle underwaterNormalHandle = default;
            int pendingUnderwaterWidth = 0;
            int pendingUnderwaterHeight = 0;
            bool hasPendingUnderwater = false;
#if UNITY_EDITOR
            var frameCapture = s_FrameCaptureRecorder;
            if (frameCapture != null)
                frameCapture = BeginFrameCapture(frameCapture, renderGraph, graphAsset);
#endif

            using (RenderPassProfilingUtility.RecordRenderGraphRecordPassesMarker.Auto())
            {
                for (var passIndex = 0; passIndex < s_RenderPasses.Count; passIndex++)
                {
                    var pass = s_RenderPasses[passIndex];
                    var markers = GetPassMarkers(pass);
                    using (markers.RecordGraphPrepareRenderGraph.Auto())
                    {
                        PrepareRenderGraphPass(pass);
                    }

                    if (hasPendingUnderwater && pass is ISceneColorBoundaryPass underwaterBoundaryPass)
                    {
                        var boundaryColorSource = underwaterBoundaryPass.GetSceneColorInput();
                        TextureHandle targetColorHandle = (boundaryColorSource != null
                            && textureCache.TryGetValue(boundaryColorSource, out var boundaryColorHandle)
                            && boundaryColorHandle.IsValid())
                            ? boundaryColorHandle
                            : pendingUnderwaterColorHandle;

                        if (VividOceanSpraySystem.HasActiveRenderJob)
                        {
                            VividOceanSpraySystem.RecordRenderPass(
                                renderGraph,
                                s_FrameData,
                                targetColorHandle,
                                pendingUnderwaterDepthHandle,
                                pendingUnderwaterDirShadowHandle,
                                pendingUnderwaterWidth,
                                pendingUnderwaterHeight);
                        }

                        VividOceanUnderwaterSystem.RecordRenderGraphPasses(
                            renderGraph,
                            s_FrameData,
                            targetColorHandle,
                            pendingUnderwaterDepthHandle,
                            pendingUnderwaterOpaqueDepthHandle,
                            pendingUnderwaterDirShadowHandle,
                            underwaterAlbedoHandle,
                            underwaterNormalHandle,
                            oceanDispHandle,
                            oceanDerivHandle,
                            shallowOutHandle,
                            pendingUnderwaterWidth,
                            pendingUnderwaterHeight);
                        hasPendingUnderwater = false;
                    }

                    if (frameResources != null
                        && frameResources.HasPendingTextureExtractors
                        && pass is ISceneColorBoundaryPass sceneColorBoundaryPass)
                    {
                        var source = sceneColorBoundaryPass.GetSceneColorInput();
                        if (source != null
                            && textureCache.TryGetValue(source, out var color)
                            && color.IsValid())
                        {
                            var extractionContext = new FrameResourceExtractionContext(renderGraph, textureCache);
                            frameResources.TryRunTextureExtractors(
                                FrameResourceSlots.SceneColorPrePostProcess,
                                renderGraph,
                                source,
                                color,
                                in extractionContext);
                        }
                    }

#if UNITY_EDITOR
                    if (!recordedPreImageEffectGizmos && pass is IRenderGizmoPrePostProcessBoundaryPass)
                    {
                        var boundaryResources = GetCurrentPassResources(pass);
                        var camera = s_FrameData.GetOrCreate<VividCameraData>().camera;
                        if (VividRenderPipeline.ShouldRenderPreImageEffectGizmosInRenderGraph(camera)
                            && TryGetPreImageEffectGizmoTargets(
                                passIndex,
                                boundaryResources,
                                out var gizmoColorTexture,
                                out var gizmoDepthTexture))
                        {
                            using (RenderPassProfilingUtility.RecordRenderGraphRecordGizmosMarker.Auto())
                            {
                                RecordRenderGizmosPass(
                                    renderGraph,
                                    GizmoSubset.PreImageEffects,
                                    gizmoColorTexture,
                                    gizmoDepthTexture,
                                    textureCache);
                            }

                            s_RenderedPreImageEffectGizmosInGraph = true;
                        }

                        recordedPreImageEffectGizmos = true;
                    }
#endif
                    PassResource resources;
                    using (markers.RecordGraphResolveResources.Auto())
                    {
                        resources = GetCurrentPassResources(pass);
                    }

                    var passDefinition = GetRuntimePassDefinition(passDefinitions, passIndex);

                    if (passIndex < passActiveStates.Length && !passActiveStates[passIndex])
                    {
                        using (markers.RecordGraphInactiveBypass.Auto())
                        {
                            ApplyInactivePassBypassHandles(
                                renderGraph,
                                pass,
                                resources,
                                passDefinition,
                                textureCache,
                                bufferCache);
                        }

#if UNITY_EDITOR
                        if (frameCapture != null)
                        {
                            frameCapture = NotifyFrameCapturePass(
                                frameCapture,
                                renderGraph,
                                passIndex,
                                pass,
                                resources,
                                passDefinition,
                                false,
                                enableAsyncCompute,
                                markers,
                                textureCache,
                                bufferCache);
                        }
#endif
                        continue;
                    }

                    if (pass is IRenderGraphRecordingPass graphRecordingPass)
                    {
                        using (markers.RecordGraph.Auto())
                        {
                            graphRecordingPass.RecordGraph(new RenderGraphRecordingContext(
                                renderGraph,
                                s_FrameData,
                                passDefinition,
                                enableAsyncCompute,
                                textureCache,
                                bufferCache,
                                renderListCache,
                                accelerationStructureCache,
                                resources,
                                passDefinition?.PassName));
                        }

                        // Use the same opaque surface summary that lit this camera's scene color.
                        if (pass is RenderPass.Core.DeferredLightingPass lighting && VividOceanSystem.IsActive)
                        {
                            textureCache.TryGetValue(lighting.SurfaceAlbedo, out underwaterAlbedoHandle);
                            textureCache.TryGetValue(lighting.SurfaceNormal, out underwaterNormalHandle);
                        }
                    }
                    else if (pass is ComputePass computePass)
                    {
                        RecordComputePass(
                            renderGraph,
                            computePass,
                            resources,
                            passDefinition,
                            enableAsyncCompute,
                            textureCache,
                            bufferCache,
                            renderListCache,
                            accelerationStructureCache);

                        if (frameResources != null)
                        {
                            if (computePass is RenderPass.Core.CopyDepthPass copyDepthPass
                                && copyDepthPass.DepthTexture != null
                                && textureCache.TryGetValue(copyDepthPass.DepthTexture, out var copiedDepthHandle)
                                && copiedDepthHandle.IsValid())
                            {
                                frameResources.PublishTexture(FrameResourceSlots.OpaqueDepthTexture, copiedDepthHandle);
                            }
                            else if (computePass is RenderPass.Core.HZBGeneratePass hzbPass
                                && hzbPass.HzbTexture != null
                                && textureCache.TryGetValue(hzbPass.HzbTexture, out var hzbDepthHandle)
                                && hzbDepthHandle.IsValid())
                            {
                                frameResources.PublishTexture(FrameResourceSlots.OpaqueDepthTexture, hzbDepthHandle);
                            }
                        }
                        if (hasPendingShallowWater && computePass is RenderPass.Core.GlobalSdfClipmapPass)
                        {
                            VividShallowWaterSystem.RecordRenderGraphPass(
                                renderGraph,
                                shallowOutHandle,
                                oceanDispHandle,
                                oceanOrbitalHandle,
                                coastalFoamAHandle,
                                coastalFoamBHandle,
                                rockRunoffPrevHandle,
                                s_FrameData,
                                enableAsyncCompute);
                            hasPendingShallowWater = false;
                        }

                        if (hasPendingOceanSpraySim && computePass is RenderPass.Core.GlobalSdfClipmapPass)
                        {
                            VividOceanSpraySystem.RecordSimulatePass(
                                renderGraph,
                                oceanDispHandle,
                                oceanDerivHandle,
                                s_FrameData,
                                enableAsyncCompute);
                            hasPendingOceanSpraySim = false;
                        }
                    }
                    else if (pass is RasterPass rasterPass)
                    {
                        RecordRasterPass(
                            renderGraph,
                            rasterPass,
                            resources,
                            textureCache,
                            bufferCache,
                            renderListCache,
                            accelerationStructureCache);

                        if (frameResources != null
                            && rasterPass is RenderPass.Core.MotionVectorPass motionVectorPass
                            && motionVectorPass.ObjectMotionDepthTexture != null
                            && textureCache.TryGetValue(motionVectorPass.ObjectMotionDepthTexture, out var objectMotionDepthHandle)
                            && objectMotionDepthHandle.IsValid())
                        {
                            frameResources.PublishTexture(FrameResourceSlots.ObjectMotionDepth, objectMotionDepthHandle);
                        }
                    }
                    else if (pass is UnsafePass unsafePass)
                    {
                        RecordUnsafePass(
                            renderGraph,
                            unsafePass,
                            resources,
                            passDefinition,
                            enableAsyncCompute,
                            textureCache,
                            bufferCache,
                            renderListCache,
                            accelerationStructureCache);

                        if (unsafePass is RenderPass.Core.ForwardRefractionPass refractionPass
                            && refractionPass.ColorTexture != null
                            && refractionPass.DepthTexture != null
                            && refractionPass.OpaqueDepthTexture != null
                            && textureCache.TryGetValue(refractionPass.ColorTexture, out var refractionColorHandle)
                            && textureCache.TryGetValue(refractionPass.DepthTexture, out var refractionDepthHandle)
                            && textureCache.TryGetValue(refractionPass.OpaqueDepthTexture, out var refractionOpaqueDepthHandle))
                        {
                            TextureHandle refractionDirShadowHandle = default;
                            if (refractionPass.DirectionalShadowTexture != null)
                                textureCache.TryGetValue(refractionPass.DirectionalShadowTexture, out refractionDirShadowHandle);

                            pendingUnderwaterColorHandle = refractionColorHandle;
                            pendingUnderwaterDepthHandle = refractionDepthHandle;
                            pendingUnderwaterOpaqueDepthHandle = refractionOpaqueDepthHandle;
                            pendingUnderwaterDirShadowHandle = refractionDirShadowHandle;
                            pendingUnderwaterWidth = refractionPass.ViewportWidth;
                            pendingUnderwaterHeight = refractionPass.ViewportHeight;
                            hasPendingUnderwater = true;
                        }
                    }

#if UNITY_EDITOR
                    if (frameCapture != null)
                    {
                        frameCapture = NotifyFrameCapturePass(
                            frameCapture,
                            renderGraph,
                            passIndex,
                            pass,
                            resources,
                            passDefinition,
                            true,
                            enableAsyncCompute,
                            markers,
                            textureCache,
                            bufferCache);
                    }
#endif
                }

                if (hasPendingOceanSpraySim)
                {
                    VividOceanSpraySystem.RecordSimulatePass(
                        renderGraph,
                        oceanDispHandle,
                        oceanDerivHandle,
                        s_FrameData,
                        enableAsyncCompute);
                    hasPendingOceanSpraySim = false;
                }

                if (hasPendingUnderwater)
                {
                    if (VividOceanSpraySystem.HasActiveRenderJob)
                    {
                        VividOceanSpraySystem.RecordRenderPass(
                            renderGraph,
                            s_FrameData,
                            pendingUnderwaterColorHandle,
                            pendingUnderwaterDepthHandle,
                            pendingUnderwaterDirShadowHandle,
                            pendingUnderwaterWidth,
                            pendingUnderwaterHeight);
                    }

                    VividOceanUnderwaterSystem.RecordRenderGraphPasses(
                        renderGraph,
                        s_FrameData,
                        pendingUnderwaterColorHandle,
                        pendingUnderwaterDepthHandle,
                        pendingUnderwaterOpaqueDepthHandle,
                        pendingUnderwaterDirShadowHandle,
                        underwaterAlbedoHandle,
                        underwaterNormalHandle,
                        oceanDispHandle,
                        oceanDerivHandle,
                        shallowOutHandle,
                        pendingUnderwaterWidth,
                        pendingUnderwaterHeight);
                    hasPendingUnderwater = false;
                }

                if (hasPendingShallowWater)
                {
                    VividShallowWaterSystem.RecordRenderGraphPass(
                        renderGraph,
                        shallowOutHandle,
                        oceanDispHandle,
                        oceanOrbitalHandle,
                        coastalFoamAHandle,
                        coastalFoamBHandle,
                        rockRunoffPrevHandle,
                        s_FrameData,
                        enableAsyncCompute);
                    hasPendingShallowWater = false;
                }

                if (VividOceanSystem.HasPendingBuoyancyReadback)
                {
                    VividOceanSystem.RecordBuoyancyReadbackPass(renderGraph, oceanBuoyHandle);
                }
            }

#if UNITY_EDITOR
            if (frameCapture != null)
                EndFrameCapture(frameCapture, renderGraph);
#endif

            using (RenderPassProfilingUtility.RecordRenderGraphClearResourceCachesMarker.Auto())
            {
                ClearRecordGraphResourceCaches();
            }
        }

        private static void ClearRecordGraphResourceCaches()
        {
            s_TextureImportCache.Clear();
            s_BufferImportCache.Clear();
            s_RecordGraphTextureCache.Clear();
            s_RecordGraphBufferCache.Clear();
            s_RecordGraphRenderListCache.Clear();
            s_RecordGraphAccelerationStructureCache.Clear();
        }

        private static RenderGraphPassDefinition GetRuntimePassDefinition(
            IReadOnlyList<RenderGraphPassDefinition> passDefinitions,
            int passIndex)
        {
            return passDefinitions != null && passIndex >= 0 && passIndex < passDefinitions.Count
                ? passDefinitions[passIndex]
                : null;
        }

        private static bool HasActivePassOfType<TPass>(bool[] passActiveStates) where TPass : class, IRenderPass
        {
            if (passActiveStates == null)
                return false;

            int count = s_RenderPasses.Count;
            for (int i = 0; i < count; i++)
            {
                if (i < passActiveStates.Length && passActiveStates[i] && s_RenderPasses[i] is TPass)
                    return true;
            }

            return false;
        }

        private static bool IsRenderPassActive(IRenderPass pass)
        {
            return pass == null || pass.IsActive(s_FrameData);
        }

        private static void ApplyInactivePassBypassDescriptors(
            IRenderPass pass,
            PassResource resources,
            RenderGraphPassDefinition passDefinition)
        {
            if (pass == null || resources?.BypassRules == null || resources.BypassRules.Length == 0)
                return;

            foreach (var rule in resources.BypassRules)
            {
                if (rule == null)
                    continue;

                switch (rule.ResourceType)
                {
                    case PassResourceType.Texture:
                        CopyBypassTextureDescriptor(pass, rule);
                        break;
                    case PassResourceType.Buffer:
                        CopyBypassBufferDescriptor(pass, rule);
                        break;
                }
            }
        }

        private static void CopyBypassTextureDescriptor(IRenderPass pass, PassBypassRule rule)
        {
            var sourceTexture = rule.SourceEntry?.Texture ?? GetBypassFieldValue(pass, rule.SourceField) as RenderGraphTexture;
            var outputTexture = rule.OutputEntry?.Texture ?? GetBypassFieldValue(pass, rule.OutputField) as RenderGraphTexture;
            var sourceDescriptor = sourceTexture?.desc;
            if (sourceDescriptor == null || outputTexture == null)
                return;

            outputTexture.desc ??= new RenderGraphTextureDesc();
            sourceDescriptor.Copy(outputTexture.desc);
        }

        private static void CopyBypassBufferDescriptor(IRenderPass pass, PassBypassRule rule)
        {
            var sourceBuffer = rule.SourceEntry?.Buffer ?? GetBypassFieldValue(pass, rule.SourceField) as RenderGraphBuffer;
            var outputBuffer = rule.OutputEntry?.Buffer ?? GetBypassFieldValue(pass, rule.OutputField) as RenderGraphBuffer;
            var sourceDescriptor = sourceBuffer?.desc;
            if (sourceDescriptor == null || outputBuffer == null)
                return;

            outputBuffer.desc = sourceDescriptor.Clone();
        }

        internal static void ApplyInactivePassBypassHandles(
            RenderGraph renderGraph,
            IRenderPass pass,
            PassResource resources,
            RenderGraphPassDefinition passDefinition,
            Dictionary<RenderGraphTexture, TextureHandle> textureCache,
            Dictionary<RenderGraphBuffer, BufferHandle> bufferCache)
        {
            var bypassVersion = NextInactiveBypassVersion();

            if (pass != null && resources?.BypassRules != null)
            {
                var bypassRules = resources.BypassRules;
                for (var i = 0; i < bypassRules.Length; i++)
                {
                    var rule = bypassRules[i];
                    if (rule == null)
                        continue;

                    if (TryApplyInactivePassBypassHandle(
                            renderGraph,
                            pass,
                            rule,
                            textureCache,
                            bufferCache))
                    {
                        rule.AppliedBypassVersion = bypassVersion;
                    }
                }
            }

            ClearInactivePassUnbypassedOutputs(resources, bypassVersion);
        }

        private static int NextInactiveBypassVersion()
        {
            unchecked
            {
                s_InactiveBypassVersion++;
                if (s_InactiveBypassVersion == 0)
                    s_InactiveBypassVersion = 1;
            }

            return s_InactiveBypassVersion;
        }

        private static bool TryApplyInactivePassBypassHandle(
            RenderGraph renderGraph,
            IRenderPass pass,
            PassBypassRule rule,
            Dictionary<RenderGraphTexture, TextureHandle> textureCache,
            Dictionary<RenderGraphBuffer, BufferHandle> bufferCache)
        {
            if (renderGraph == null || pass == null || rule == null)
                return false;

            switch (rule.ResourceType)
            {
                case PassResourceType.Texture:
                {
                    var sourceTexture = rule.SourceEntry?.Texture ?? GetBypassFieldValue(pass, rule.SourceField) as RenderGraphTexture;
                    var outputTexture = rule.OutputEntry?.Texture ?? GetBypassFieldValue(pass, rule.OutputField) as RenderGraphTexture;
                    if (sourceTexture == null || outputTexture == null)
                        return false;

                    var sourceHandle = GetOrCreateTextureHandle(renderGraph, sourceTexture, textureCache);
                    if (!sourceHandle.IsValid())
                        return false;

                    outputTexture.ClearImportedHandle();
                    outputTexture.innerHandle = sourceHandle;
                    textureCache[outputTexture] = sourceHandle;
                    return true;
                }
                case PassResourceType.Buffer:
                {
                    var sourceBuffer = rule.SourceEntry?.Buffer ?? GetBypassFieldValue(pass, rule.SourceField) as RenderGraphBuffer;
                    var outputBuffer = rule.OutputEntry?.Buffer ?? GetBypassFieldValue(pass, rule.OutputField) as RenderGraphBuffer;
                    if (sourceBuffer == null || outputBuffer == null)
                        return false;

                    var sourceHandle = GetOrCreateBufferHandle(renderGraph, sourceBuffer, bufferCache);
                    if (!sourceHandle.IsValid())
                        return false;

                    outputBuffer.ClearImportedHandle();
                    outputBuffer.innerHandle = sourceHandle;
                    bufferCache[outputBuffer] = sourceHandle;
                    return true;
                }
                default:
                    return false;
            }
        }

        private static void ClearInactivePassUnbypassedOutputs(
            PassResource resources,
            int bypassVersion)
        {
            if (resources == null)
                return;

            var bypassRules = resources.BypassRules;
            ClearInactivePassUnbypassedTextures(resources.Textures, bypassRules, bypassVersion);
            ClearInactivePassUnbypassedBuffers(resources.Buffers, bypassRules, bypassVersion);
            ClearInactivePassUnbypassedRenderLists(resources.RenderLists, bypassRules, bypassVersion);
            ClearInactivePassUnbypassedAccelerationStructures(resources.AccelerationStructures, bypassRules, bypassVersion);
        }

        private static bool ShouldClearInactivePassOutput(
            PassResourceEntry entry,
            PassBypassRule[] bypassRules,
            int bypassVersion)
        {
            if (entry == null)
                return false;

            if ((entry.Access & AccessFlags.Write) == 0 || (entry.Access & AccessFlags.Read) != 0)
                return false;

            return !WasInactivePassOutputBypassed(entry, bypassRules, bypassVersion);
        }

        private static bool WasInactivePassOutputBypassed(
            PassResourceEntry entry,
            PassBypassRule[] bypassRules,
            int bypassVersion)
        {
            if (entry == null || bypassRules == null)
                return false;

            for (var i = 0; i < bypassRules.Length; i++)
            {
                var rule = bypassRules[i];
                if (rule == null || rule.AppliedBypassVersion != bypassVersion)
                    continue;

                if (ReferenceEquals(rule.OutputEntry, entry))
                    return true;

                var field = entry.Field;
                if (field != null
                    && (ReferenceEquals(rule.OutputField, field)
                        || string.Equals(rule.OutputFieldName, field.Name, StringComparison.Ordinal)))
                {
                    return true;
                }
            }

            return false;
        }

        private static void ClearInactivePassUnbypassedTextures(
            PassResourceEntry[] entries,
            PassBypassRule[] bypassRules,
            int bypassVersion)
        {
            if (entries == null)
                return;

            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (!ShouldClearInactivePassOutput(entry, bypassRules, bypassVersion))
                    continue;

                entry.Texture?.ClearImportedHandle();
            }
        }

        private static void ClearInactivePassUnbypassedBuffers(
            PassResourceEntry[] entries,
            PassBypassRule[] bypassRules,
            int bypassVersion)
        {
            if (entries == null)
                return;

            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (!ShouldClearInactivePassOutput(entry, bypassRules, bypassVersion) || entry.Buffer == null)
                    continue;

                entry.Buffer.ClearImportedHandle();
            }
        }

        private static void ClearInactivePassUnbypassedRenderLists(
            PassResourceEntry[] entries,
            PassBypassRule[] bypassRules,
            int bypassVersion)
        {
            if (entries == null)
                return;

            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (!ShouldClearInactivePassOutput(entry, bypassRules, bypassVersion) || entry.RenderList == null)
                    continue;

                entry.RenderList.innerHandle = default;
            }
        }

        private static void ClearInactivePassUnbypassedAccelerationStructures(
            PassResourceEntry[] entries,
            PassBypassRule[] bypassRules,
            int bypassVersion)
        {
            if (entries == null)
                return;

            for (var i = 0; i < entries.Length; i++)
            {
                var entry = entries[i];
                if (!ShouldClearInactivePassOutput(entry, bypassRules, bypassVersion) || entry.AccelerationStructure == null)
                    continue;

                entry.AccelerationStructure.innerHandle = default;
            }
        }

        private static PassResource GetCurrentPassResources(IRenderPass pass, string displayName = null)
        {
            var needsRefresh = pass is IDynamicPassResourceLayout dynamicLayoutPass
                               && dynamicLayoutPass.IsPassResourceLayoutDirty;

            var hasResources = s_PassResources.TryGetValue(pass, out var resources);
            if (hasResources
                && needsRefresh
                && pass is IStablePassResourceLayout
                && pass.TryRefresh(resources))
            {
                ApplyResourceAccessOverrides(pass, resources);

                if (pass is IDynamicPassResourceLayout refreshedStableLayoutPass)
                    refreshedStableLayoutPass.ClearPassResourceLayoutDirty();

                return resources;
            }

            if (!hasResources || needsRefresh)
            {
                var markers = GetPassMarkers(pass, displayName);
                using (markers.Initialize.Auto())
                {
                    resources = pass.Initialize();
                }

                ApplyResourceAccessOverrides(pass, resources);
                s_PassResources[pass] = resources;

                if (pass is IDynamicPassResourceLayout refreshedDynamicLayoutPass)
                    refreshedDynamicLayoutPass.ClearPassResourceLayoutDirty();
            }

            return resources;
        }

        private static void ApplyResourceAccessOverrides(IRenderPass pass, PassResource resources)
        {
            if (pass == null
                || resources == null
                || !s_PassResourceAccessOverrides.TryGetValue(pass, out var accessOverrides)
                || accessOverrides == null
                || accessOverrides.Count == 0)
            {
                return;
            }

            foreach (var entry in resources.AllEntries)
            {
                var fieldName = entry?.Field?.Name;
                if (string.IsNullOrEmpty(fieldName))
                    continue;

                if (accessOverrides.TryGetValue(fieldName, out var access))
                    entry.Access = access;
            }
        }

    }
}
