using System;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 1: Zero-GC punctual shadow-light collector, pruned light grid resource manager,
    // and GPU dispatcher for VSMPruneLightGridCS / VSMMarkCoarsePagesUnified / VSMMarkLocalReceiverPages.
    internal sealed class VirtualShadowMapLocalLightGrid : IDisposable
    {
        internal const int MaxFullLocalVSMs = 64;
        private const uint PunctualTypePoint = 0u;
        private const uint PunctualTypeSpot = 1u;
        private const uint AreaTypeTube = 0u;
        private const uint AreaTypeRectangle = 1u;

        internal static readonly int LayeredOffsetId = Shader.PropertyToID("_VSMLayeredOffset");
        internal static readonly int NumCulledLightsGridId = Shader.PropertyToID("_VSMNumCulledLightsGrid");
        internal static readonly int LayeredLightListId = Shader.PropertyToID("_VSMLayeredLightList");
        internal static readonly int LogBaseBufferId = Shader.PropertyToID("_VSMLogBaseBuffer");
        internal static readonly int PunctualLightsId = Shader.PropertyToID("_VSMPunctualLights");
        internal static readonly int PunctualLightVSMInfoId = Shader.PropertyToID("_VSMPunctualLightVSMInfo");
        internal static readonly int AreaLightsId = Shader.PropertyToID("_VSMAreaLights");
        internal static readonly int AreaLightVSMInfoId = Shader.PropertyToID("_VSMAreaLightVSMInfo");
        internal static readonly int ResidentLocalLightShadingDataId = Shader.PropertyToID("_VSMResidentLocalLightShadingData");
        internal static readonly int PrunedLightOffsetCountRWId = Shader.PropertyToID("_VSMPrunedLightOffsetCountRW");
        internal static readonly int PrunedLightIndicesRWId = Shader.PropertyToID("_VSMPrunedLightIndicesRW");
        internal static readonly int PrunedLightOffsetCountId = Shader.PropertyToID("_VSMPrunedLightOffsetCount");
        internal static readonly int PrunedLightIndicesId = Shader.PropertyToID("_VSMPrunedLightIndices");
        internal static readonly int ClusterCountId = Shader.PropertyToID("_VSMClusterCount");
        internal static readonly int PunctualLightCountId = Shader.PropertyToID("_VSMPunctualLightCount");
        internal static readonly int AreaLightCountId = Shader.PropertyToID("_VSMAreaLightCount");
        internal static readonly int PruneAreaCategoryEnabledId = Shader.PropertyToID("_VSMPruneAreaCategoryEnabled");
        internal static readonly int MarkCoarsePagesLocalId = Shader.PropertyToID("_VSMMarkCoarsePagesLocal");
        internal static readonly int UseResidentLightGridId = Shader.PropertyToID("_VSMUseResidentLightGrid");
        internal static readonly int ResidentLocalLightCapacityId = Shader.PropertyToID("_VSMResidentLocalLightCapacity");
        internal static readonly int LocalPagePressureEnabledId = Shader.PropertyToID("_VSMLocalPagePressureEnabled");
        internal static readonly int CameraViewParamsId = Shader.PropertyToID("_VSMCameraViewParams");
        internal static readonly int ClusterParamsId = Shader.PropertyToID("_VSMClusterParams");
        internal static readonly int ClusterDepthParamsId = Shader.PropertyToID("_VSMClusterDepthParams");
        internal static readonly int ClusterZParamsId = Shader.PropertyToID("_VSMClusterZParams");
        internal static readonly int CameraViewMatrixId = Shader.PropertyToID("_VSMCameraViewMatrix");

        private static readonly int PageRequestFlagsId = Shader.PropertyToID("_VSMPageRequestFlags");
        private static readonly int DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int GBuffer1Id = Shader.PropertyToID("_GBuffer1");
        private static readonly int SubstrateClosureBufferId = Shader.PropertyToID("_SubstrateClosureBuffer");
        private static readonly int SubstrateClosureBufferEnabledId = Shader.PropertyToID("_SubstrateClosureBufferEnabled");
        private static readonly int PageTableEntryCountId = Shader.PropertyToID("_VSMPrototypePageTableEntryCount");
        private static readonly int PageSizeId = Shader.PropertyToID("_VSMPrototypePageSize");
        private static readonly int RequestEnabledId = Shader.PropertyToID("_VSMPrototypeRequestEnabled");
        private static readonly int OutputWidthId = Shader.PropertyToID("_CSMOutputWidth");
        private static readonly int OutputHeightId = Shader.PropertyToID("_CSMOutputHeight");
        private static readonly int InvViewProjMatrixId = Shader.PropertyToID("_CSMInvViewProjMatrix");

        private static readonly ProfilingSampler PruneSampler = new("VSM.PruneLightGrid");
        private static readonly ProfilingSampler MarkLocalSampler = new("VSM.MarkLocalReceivers");

        private const int MaxStickyCameras = 4;
        private const float FullVsmStickySortBoost = 1.25f;
        private const float FullVsmDemoteThresholdScale = 0.80f;
        private const float FullVsmPromoteThresholdScale = 1.10f;

        private VividVSMLocalLightDescriptor[] m_CollectedDescriptors = new VividVSMLocalLightDescriptor[16];
        private int[] m_CandidateLightIndices = new int[32];
        private bool[] m_CandidateIsAreaLight = new bool[32];
        private float[] m_CandidateScreenDiameters = new float[32];
        private float[] m_CandidateSortScores = new float[32];
        private bool[] m_CandidateWasFull = new bool[32];
        private readonly ulong[] m_StickyCameraIds = new ulong[MaxStickyCameras];
        private readonly int[] m_StickyFullCounts = new int[MaxStickyCameras];
        private readonly ulong[] m_StickyFullLightIds = new ulong[MaxStickyCameras * MaxFullLocalVSMs];
        private int m_StickyNextEvictSlot;
        private int2[] m_PunctualVSMInfoUpload = new int2[16];
        private int4[] m_AreaVSMInfoUpload = new int4[16];
        private GraphicsBuffer m_PunctualLightVSMInfo;
        private GraphicsBuffer m_AreaLightVSMInfo;
        private GraphicsBuffer m_FallbackPunctualLights;
        private GraphicsBuffer m_FallbackAreaLights;
        private GraphicsBuffer m_FallbackLogBaseBuffer;
        private GraphicsBuffer m_FallbackResidentShadingData;
        private GraphicsBuffer m_FallbackNumCulledLightsGrid;
        private GraphicsBuffer m_FallbackLayeredOffset;
        private GraphicsBuffer m_PrunedLightOffsetCount;
        private GraphicsBuffer m_PrunedLightIndices;
        private GraphicsBuffer m_UnifiedProjections;
        private GraphicsBuffer m_LocalPageRequestFlags;
        private GraphicsBuffer m_LocalPageReceiverMasks;

        private GraphicsBuffer m_SourcePunctualLights;
        private GraphicsBuffer m_SourceAreaLights;
        private GraphicsBuffer m_SourceResidentShadingData;
        private GraphicsBuffer m_SourceLayeredOffset;
        private GraphicsBuffer m_SourceLayeredLightList;
        private GraphicsBuffer m_SourceLogBaseBuffer;
        private VirtualShadowMapRegistry m_SourceRegistry;

        private bool m_UseResidentLightGrid;
        private int m_ResidentLocalLightCapacity;
        private int m_CollectedCount;
        private int m_CollectedAreaLightCount;
        private int m_PunctualLightCount;
        private int m_AreaLightCount;
        private int m_ClusterCount;
        private int m_UnifiedProjectionCount;
        private int m_UnifiedPageTableEntryCount;
        private Vector4 m_CameraViewParams;
        private Vector4 m_ClusterParams;
        private Vector4 m_ClusterDepthParams;
        private Vector4 m_ClusterZParams;
        private Matrix4x4 m_CameraViewMatrix;
        private bool m_MarkCoarsePagesLocal;

        internal bool Active { get; private set; }
        internal bool UsesResidentLightGrid => m_UseResidentLightGrid;
        internal int ResidentLocalLightCapacity => m_ResidentLocalLightCapacity;
        internal int CollectedLightCount => m_CollectedCount;
        internal int CollectedAreaLightCount => m_CollectedAreaLightCount;
        internal bool HasCollectedAreaLights => m_CollectedAreaLightCount > 0;
        internal int PunctualLightCount => m_PunctualLightCount;
        internal int AreaLightCount => m_AreaLightCount;
        internal int ClusterCount => m_ClusterCount;
        internal int UnifiedProjectionCount => m_UnifiedProjectionCount;
        internal int UnifiedPageTableEntryCount => m_UnifiedPageTableEntryCount;
        internal GraphicsBuffer SourcePunctualLights => m_SourcePunctualLights ?? m_FallbackPunctualLights;
        internal GraphicsBuffer SourceAreaLights => m_SourceAreaLights ?? m_FallbackAreaLights;
        internal GraphicsBuffer SourceResidentShadingData => m_SourceResidentShadingData ?? m_FallbackResidentShadingData;
        internal GraphicsBuffer SourceLogBaseBuffer => m_SourceLogBaseBuffer ?? m_FallbackLogBaseBuffer;
        internal GraphicsBuffer PunctualLightVSMInfo => m_PunctualLightVSMInfo;
        internal GraphicsBuffer AreaLightVSMInfo => m_AreaLightVSMInfo;
        internal GraphicsBuffer PrunedLightOffsetCount => m_PrunedLightOffsetCount;
        internal GraphicsBuffer PrunedLightIndices => m_PrunedLightIndices;
        internal GraphicsBuffer UnifiedProjections => m_UnifiedProjections;
        internal GraphicsBuffer LocalPageRequestFlags => m_LocalPageRequestFlags;
        internal GraphicsBuffer LocalPageReceiverMasks => m_LocalPageReceiverMasks;
        internal Vector4 CameraViewParams => m_CameraViewParams;
        internal Vector4 ClusterParams => m_ClusterParams;
        internal Vector4 ClusterDepthParams => m_ClusterDepthParams;
        internal Vector4 ClusterZParams => m_ClusterZParams;
        internal Matrix4x4 CameraViewMatrix => m_CameraViewMatrix;
        internal VividVSMLocalLightDescriptor[] CollectedDescriptors => m_CollectedDescriptors;
        internal int2[] PunctualVSMInfoUpload => m_PunctualVSMInfoUpload;
        internal int4[] AreaVSMInfoUpload => m_AreaVSMInfoUpload;

        internal void Disable()
        {
            Active = false;
            m_UseResidentLightGrid = false;
            m_ResidentLocalLightCapacity = 0;
            m_CollectedCount = 0;
            m_CollectedAreaLightCount = 0;
            m_PunctualLightCount = 0;
            m_AreaLightCount = 0;
            m_ClusterCount = 0;
            m_UnifiedProjectionCount = 0;
            m_UnifiedPageTableEntryCount = 0;
            m_SourcePunctualLights = null;
            m_SourceAreaLights = null;
            m_SourceResidentShadingData = null;
            m_SourceLayeredOffset = null;
            m_SourceLayeredLightList = null;
            m_SourceLogBaseBuffer = null;
            m_SourceRegistry = null;
        }

        // Collects shadow-casting local lights from VividLightSystem (preferred resident path)
        // or legacy VividLightData into reusable scratch arrays (0B GC steady state).
        internal int CollectLocalLights(
            VividLightData lightData,
            VividCameraData cameraData,
            int localMaxResolution,
            float localLodBias,
            float distantThresholdPx,
            bool useReceiverMask,
            int maxFullLocalFaces = MaxFullLocalVSMs,
            bool adaptiveDistantThreshold = false)
        {
            if (cameraData?.camera == null)
            {
                m_UseResidentLightGrid = false;
                m_ResidentLocalLightCapacity = 0;
                m_CollectedCount = 0;
                m_CollectedAreaLightCount = 0;
                m_PunctualLightCount = 0;
                m_AreaLightCount = 0;
                return 0;
            }

            Camera camera = cameraData.camera;
            ulong cameraId = EntityId.ToULong(camera.GetEntityId());
            int viewportHeight = cameraData.actualHeight > 0 ? cameraData.actualHeight : camera.pixelHeight;

            if (VividRP.Runtime.Lighting.VividLightSystem.CompleteCullForCamera(
                    camera,
                    cameraData.frameIndex,
                    out var cullState))
            {
                var bufferSet = VividRP.Runtime.Lighting.VividLightSystem.BufferSet;
                var shadingBuf = bufferSet?.LocalLightShadingBuffer;
                if (shadingBuf != null && shadingBuf.IsValid())
                {
                    int totalCap = VividRP.Runtime.Lighting.VividLightSystem.Scene != null
                        ? VividRP.Runtime.Lighting.VividLightSystem.Scene.TotalCapacity
                        : shadingBuf.count;
                    return CollectLocalLightsFromCullState(
                        cullState,
                        totalCap,
                        viewportHeight,
                        localMaxResolution,
                        localLodBias,
                        distantThresholdPx,
                        useReceiverMask,
                        maxFullLocalFaces,
                        adaptiveDistantThreshold,
                        cameraId);
                }
            }

            if (lightData == null)
            {
                m_UseResidentLightGrid = false;
                m_ResidentLocalLightCapacity = 0;
                m_CollectedCount = 0;
                m_CollectedAreaLightCount = 0;
                m_PunctualLightCount = 0;
                m_AreaLightCount = 0;
                return 0;
            }

            return CollectLocalLights(
                lightData,
                camera.transform.position,
                camera.fieldOfView,
                viewportHeight,
                localMaxResolution,
                localLodBias,
                distantThresholdPx,
                useReceiverMask,
                maxFullLocalFaces,
                adaptiveDistantThreshold,
                cameraId);
        }

        internal static float ResolveEffectiveDistantThresholdPx(
            float baseDistantThresholdPx,
            int candidateCount,
            bool adaptive)
        {
            if (!adaptive || baseDistantThresholdPx <= 0.0f || candidateCount <= 16)
                return baseDistantThresholdPx;
            // Quantize excess candidate count into buckets of 8 lights so +/-1 light entering or
            // leaving the frustum does not jitter the threshold for all other lights.
            int bucket = (candidateCount - 16) / 8;
            float densityScale = Mathf.Min(1.6f, 1.0f + bucket * 0.12f);
            return baseDistantThresholdPx * densityScale;
        }

        private int FindStickyCameraSlot(ulong cameraId)
        {
            if (cameraId == 0ul)
                return -1;
            for (int i = 0; i < MaxStickyCameras; i++)
            {
                if (m_StickyCameraIds[i] == cameraId)
                    return i;
            }
            return -1;
        }

        private bool WasPreviouslyFull(int stickySlot, ulong lightEntityId)
        {
            if (stickySlot < 0 || lightEntityId == 0ul)
                return false;
            int baseIdx = stickySlot * MaxFullLocalVSMs;
            int count = m_StickyFullCounts[stickySlot];
            for (int i = 0; i < count; i++)
            {
                if (m_StickyFullLightIds[baseIdx + i] == lightEntityId)
                    return true;
            }
            return false;
        }

        private void CommitStickyFullLights(ulong cameraId)
        {
            if (cameraId == 0ul)
                return;
            int slot = FindStickyCameraSlot(cameraId);
            if (slot < 0)
            {
                for (int i = 0; i < MaxStickyCameras; i++)
                {
                    if (m_StickyCameraIds[i] == 0ul)
                    {
                        slot = i;
                        break;
                    }
                }
                if (slot < 0)
                {
                    slot = m_StickyNextEvictSlot;
                    m_StickyNextEvictSlot = (m_StickyNextEvictSlot + 1) % MaxStickyCameras;
                }
                m_StickyCameraIds[slot] = cameraId;
            }

            int baseIdx = slot * MaxFullLocalVSMs;
            int count = 0;
            for (int i = 0; i < m_CollectedCount && count < MaxFullLocalVSMs; i++)
            {
                if (!m_CollectedDescriptors[i].IsSinglePage && m_CollectedDescriptors[i].LightEntityId != 0ul)
                    m_StickyFullLightIds[baseIdx + count++] = m_CollectedDescriptors[i].LightEntityId;
            }
            m_StickyFullCounts[slot] = count;
        }

        private int CollectLocalLightsFromCullState(
            VividRP.Runtime.Lighting.VividLightCameraCullState cullState,
            int totalSlotCapacity,
            int viewportHeight,
            int localMaxResolution,
            float localLodBias,
            float distantThresholdPx,
            bool useReceiverMask,
            int maxFullLocalFaces = MaxFullLocalVSMs,
            bool adaptiveDistantThreshold = false,
            ulong cameraId = 0ul)
        {
            m_UseResidentLightGrid = true;
            m_ResidentLocalLightCapacity = Mathf.Max(totalSlotCapacity, 1);
            m_CollectedCount = 0;
            m_CollectedAreaLightCount = 0;
            m_PunctualLightCount = m_ResidentLocalLightCapacity;
            m_AreaLightCount = m_ResidentLocalLightCapacity;

            EnsurePunctualUploadCapacity(m_ResidentLocalLightCapacity);
            for (int i = 0; i < m_ResidentLocalLightCapacity; i++)
                m_PunctualVSMInfoUpload[i] = new int2(-1, 0);
            EnsureAreaUploadCapacity(m_ResidentLocalLightCapacity);
            for (int i = 0; i < m_ResidentLocalLightCapacity; i++)
                m_AreaVSMInfoUpload[i] = new int4(-1, 0, 0, 0);

            int rawCandidateCount = cullState.Summary.ShadowCandidateCount;
            if (rawCandidateCount <= 0 || !cullState.ShadowCandidates.IsCreated)
                return 0;

            var candidates = cullState.ShadowCandidates;
            int resolvedLocalRes = VirtualShadowMapProjectionSet.ResolveResolution(
                localMaxResolution > 0 ? localMaxResolution : VirtualShadowMapRegistry.DefaultLocalMaxResolution,
                VirtualShadowMapRegistry.DefaultLocalMaxResolution);

            int stickySlot = FindStickyCameraSlot(cameraId);
            int candidateCount = 0;
            EnsureCandidateCapacity(Mathf.Max(rawCandidateCount, 1));
            for (int i = 0; i < rawCandidateCount; i++)
            {
                var cand = candidates[i];
                if (cand.localLightSlot < 0 || cand.localLightSlot >= m_ResidentLocalLightCapacity)
                    continue;
                if (cand.shadowStrength <= 0.0f || cand.effectiveRange <= 0.0f)
                    continue;

                bool isArea = (cand.typeAndFlags & (uint)VividRP.Runtime.Lighting.VividLocalLightFlags.IsArea) != 0u;
                var kind = (VividRP.Runtime.Lighting.VividLocalLightKind)(cand.typeAndFlags & (uint)VividRP.Runtime.Lighting.VividLocalLightFlags.KindMask);
                if (isArea)
                {
                    if (kind != VividRP.Runtime.Lighting.VividLocalLightKind.Tube
                        && kind != VividRP.Runtime.Lighting.VividLocalLightKind.Rect)
                        continue;
                    m_AreaVSMInfoUpload[cand.localLightSlot] = new int4(-1, 0, math.asint(Mathf.Clamp01(cand.shadowStrength)), 0);
                }
                else
                {
                    if (kind != VividRP.Runtime.Lighting.VividLocalLightKind.Point
                        && kind != VividRP.Runtime.Lighting.VividLocalLightKind.Spot)
                        continue;
                }

                bool wasFull = WasPreviouslyFull(stickySlot, cand.lightEntityId);
                m_CandidateLightIndices[candidateCount] = i;
                m_CandidateIsAreaLight[candidateCount] = isArea;
                m_CandidateScreenDiameters[candidateCount] = cand.projectedScreenDiameterPx;
                m_CandidateWasFull[candidateCount] = wasFull;
                m_CandidateSortScores[candidateCount] = wasFull
                    ? cand.projectedScreenDiameterPx * FullVsmStickySortBoost
                    : cand.projectedScreenDiameterPx;
                candidateCount++;
            }

            // Stable descending insertion sort (0B GC) with sticky priority boost so borderline
            // Full VSM lights do not flip-flop to Single-Page on small camera movements.
            for (int i = 1; i < candidateCount; i++)
            {
                int idx = m_CandidateLightIndices[i];
                bool isArea = m_CandidateIsAreaLight[i];
                float diam = m_CandidateScreenDiameters[i];
                float score = m_CandidateSortScores[i];
                bool wasFull = m_CandidateWasFull[i];
                int j = i - 1;
                while (j >= 0 && m_CandidateSortScores[j] < score)
                {
                    m_CandidateLightIndices[j + 1] = m_CandidateLightIndices[j];
                    m_CandidateIsAreaLight[j + 1] = m_CandidateIsAreaLight[j];
                    m_CandidateScreenDiameters[j + 1] = m_CandidateScreenDiameters[j];
                    m_CandidateSortScores[j + 1] = m_CandidateSortScores[j];
                    m_CandidateWasFull[j + 1] = m_CandidateWasFull[j];
                    j--;
                }
                m_CandidateLightIndices[j + 1] = idx;
                m_CandidateIsAreaLight[j + 1] = isArea;
                m_CandidateScreenDiameters[j + 1] = diam;
                m_CandidateSortScores[j + 1] = score;
                m_CandidateWasFull[j + 1] = wasFull;
            }

            int fullFaceBudget = Mathf.Clamp(maxFullLocalFaces, 1, MaxFullLocalVSMs);
            float effectiveDistantThresholdPx = ResolveEffectiveDistantThresholdPx(
                distantThresholdPx, candidateCount, adaptiveDistantThreshold);
            int fullVsmUsed = 0;
            int singlePageVsmUsed = 0;
            int maxSinglePageVSMs = (int)VirtualShadowMapAddressing.MaxSinglePageShadowMaps;

            for (int c = 0; c < candidateCount; c++)
            {
                var cand = candidates[m_CandidateLightIndices[c]];
                bool isArea = m_CandidateIsAreaLight[c];
                float projectedDiameterPx = m_CandidateScreenDiameters[c];
                bool wasFull = m_CandidateWasFull[c];
                var kind = (VividRP.Runtime.Lighting.VividLocalLightKind)(cand.typeAndFlags & (uint)VividRP.Runtime.Lighting.VividLocalLightFlags.KindMask);

                VividVSMLightType vsmLightType;
                int faceCost;
                if (isArea)
                {
                    vsmLightType = kind == VividRP.Runtime.Lighting.VividLocalLightKind.Tube
                        ? VividVSMLightType.Tube
                        : VividVSMLightType.Rect;
                    faceCost = VirtualShadowMapRegistry.PointFaceCount;
                }
                else
                {
                    vsmLightType = kind == VividRP.Runtime.Lighting.VividLocalLightKind.Point
                        ? VividVSMLightType.Point
                        : VividVSMLightType.Spot;
                    faceCost = vsmLightType == VividVSMLightType.Point ? VirtualShadowMapRegistry.PointFaceCount : 1;
                }

                float lightThresholdPx = wasFull
                    ? effectiveDistantThresholdPx * FullVsmDemoteThresholdScale
                    : (stickySlot >= 0 ? effectiveDistantThresholdPx * FullVsmPromoteThresholdScale : effectiveDistantThresholdPx);
                bool isSinglePage = effectiveDistantThresholdPx > 0.0f && viewportHeight > 0 && projectedDiameterPx <= lightThresholdPx;
                if (!isSinglePage && fullVsmUsed + faceCost > fullFaceBudget)
                {
                    if (distantThresholdPx > 0.0f)
                        isSinglePage = true;
                    else
                        continue;
                }

                if (isSinglePage)
                {
                    if (singlePageVsmUsed + faceCost > maxSinglePageVSMs)
                        continue;
                    singlePageVsmUsed += faceCost;
                }
                else
                {
                    fullVsmUsed += faceCost;
                }

                EnsureDescriptorCapacity(m_CollectedCount + 1);
                if (isArea)
                    m_CollectedAreaLightCount++;
                m_CollectedDescriptors[m_CollectedCount++] = new VividVSMLocalLightDescriptor
                {
                    LightEntityId = cand.lightEntityId,
                    LightType = vsmLightType,
                    PositionWS = new Vector3(cand.positionWS.x, cand.positionWS.y, cand.positionWS.z),
                    Rotation = new Quaternion(cand.rotationWS.x, cand.rotationWS.y, cand.rotationWS.z, cand.rotationWS.w),
                    Range = cand.effectiveRange,
                    SpotAngle = isArea ? 90.0f : cand.spotAngle,
                    SourceRadius = cand.sourceRadius,
                    NormalBias = 1.0f,
                    ResolutionLodBias = localLodBias,
                    TexelDitherScale = 1.0f,
                    MaxResolution = resolvedLocalRes,
                    MinMipLevel = 0u,
                    IsSinglePage = isSinglePage,
                    UseReceiverMask = useReceiverMask && !isSinglePage,
                    ForceUncached = false,
                    IsAreaLight = isArea,
                    PunctualLightIndex = (uint)cand.localLightSlot,
                };
            }

            CommitStickyFullLights(cameraId);
            return m_CollectedCount;
        }

        internal int CollectLocalLights(
            VividLightData lightData,
            Vector3 cameraPosWS,
            float cameraFovDeg,
            int viewportHeight,
            int localMaxResolution,
            float localLodBias,
            float distantThresholdPx,
            bool useReceiverMask,
            int maxFullLocalFaces = MaxFullLocalVSMs,
            bool adaptiveDistantThreshold = false,
            ulong cameraId = 0ul)
        {
            m_UseResidentLightGrid = false;
            m_ResidentLocalLightCapacity = 0;
            m_CollectedCount = 0;
            m_CollectedAreaLightCount = 0;
            m_PunctualLightCount = 0;
            m_AreaLightCount = 0;
            if (lightData == null)
                return 0;

            lightData.CompleteLightGridPrepare();
            int punctualCount = lightData.punctualLightCount;
            int areaCount = lightData.areaLightCount;
            m_PunctualLightCount = punctualCount;
            m_AreaLightCount = areaCount;
            EnsurePunctualUploadCapacity(Mathf.Max(punctualCount, 1));
            for (int i = 0; i < punctualCount; i++)
                m_PunctualVSMInfoUpload[i] = new int2(-1, 0);
            EnsureAreaUploadCapacity(Mathf.Max(areaCount, 1));
            for (int i = 0; i < areaCount; i++)
                m_AreaVSMInfoUpload[i] = new int4(-1, 0, 0, 0);

            int punctualIterCount = (punctualCount > 0 && lightData.punctualLights != null && lightData.punctualLightShadowMeta != null)
                ? Mathf.Min(punctualCount, Mathf.Min(lightData.punctualLightShadowMeta.Length, lightData.punctualLights.Length)) : 0;
            int areaIterCount = (areaCount > 0 && lightData.areaLights != null && lightData.areaLightShadowMeta != null)
                ? Mathf.Min(areaCount, Mathf.Min(lightData.areaLightShadowMeta.Length, lightData.areaLights.Length)) : 0;
            if (punctualIterCount == 0 && areaIterCount == 0)
                return 0;

            int resolvedLocalRes = VirtualShadowMapProjectionSet.ResolveResolution(
                localMaxResolution > 0 ? localMaxResolution : VirtualShadowMapRegistry.DefaultLocalMaxResolution,
                VirtualShadowMapRegistry.DefaultLocalMaxResolution);

            // 1. Gather shadow-casting Point/Spot & LTC AreaLight (Rectangle/Tube) candidates scored by screen diameter.
            int stickySlot = FindStickyCameraSlot(cameraId);
            int candidateCount = 0;
            EnsureCandidateCapacity(Mathf.Max(punctualIterCount + areaIterCount, 1));
            for (int i = 0; i < punctualIterCount; i++)
            {
                ref readonly VividLightData.PunctualLightShadowMeta meta = ref lightData.punctualLightShadowMeta[i];
                if ((meta.flags & VividLightRenderDataFlags.CastShadows) == 0)
                    continue;

                ref readonly VividLightData.PunctualLightData light = ref lightData.punctualLights[i];
                if (light.shadowStrength <= 0.0f || light.range <= 0.0f)
                    continue;
                if (light.lightType != PunctualTypePoint && light.lightType != PunctualTypeSpot)
                    continue;

                float diam = VirtualShadowMapRegistry.CalculateProjectedScreenDiameter(
                    light.positionWS, light.range, cameraPosWS, cameraFovDeg, viewportHeight);
                bool wasFull = WasPreviouslyFull(stickySlot, EntityId.ToULong(meta.lightEntityId));
                m_CandidateLightIndices[candidateCount] = i;
                m_CandidateIsAreaLight[candidateCount] = false;
                m_CandidateScreenDiameters[candidateCount] = diam;
                m_CandidateWasFull[candidateCount] = wasFull;
                m_CandidateSortScores[candidateCount] = wasFull ? diam * FullVsmStickySortBoost : diam;
                candidateCount++;
            }

            for (int i = 0; i < areaIterCount; i++)
            {
                ref readonly VividLightData.AreaLightShadowMeta meta = ref lightData.areaLightShadowMeta[i];
                if ((meta.flags & VividLightRenderDataFlags.CastShadows) == 0 || meta.shadowStrength <= 0.0f)
                    continue;

                ref readonly VividLightData.AreaLightData light = ref lightData.areaLights[i];
                if (light.range <= 0.0f)
                    continue;
                bool isTube = light.lightType == AreaTypeTube;
                bool isRect = light.lightType == AreaTypeRectangle;
                if (!isTube && !isRect)
                    continue;
                if (light.width <= 1e-4f || (isRect && light.height <= 1e-4f))
                    continue;

                float effectiveRange = VirtualShadowMapRegistry.CalculateAreaEffectiveRange(
                    light.range, light.width, light.height, isTube);
                m_AreaVSMInfoUpload[i] = new int4(-1, 0, math.asint(Mathf.Clamp01(meta.shadowStrength)), 0);
                float diam = VirtualShadowMapRegistry.CalculateProjectedScreenDiameter(
                    light.positionWS, effectiveRange, cameraPosWS, cameraFovDeg, viewportHeight);
                bool wasFull = WasPreviouslyFull(stickySlot, EntityId.ToULong(meta.lightEntityId));
                m_CandidateLightIndices[candidateCount] = i;
                m_CandidateIsAreaLight[candidateCount] = true;
                m_CandidateScreenDiameters[candidateCount] = diam;
                m_CandidateWasFull[candidateCount] = wasFull;
                m_CandidateSortScores[candidateCount] = wasFull ? diam * FullVsmStickySortBoost : diam;
                candidateCount++;
            }

            // 2. Stable descending sort (zero-GC insertion sort) with sticky boost so borderline lights stay stable.
            for (int i = 1; i < candidateCount; i++)
            {
                int idx = m_CandidateLightIndices[i];
                bool isArea = m_CandidateIsAreaLight[i];
                float diam = m_CandidateScreenDiameters[i];
                float score = m_CandidateSortScores[i];
                bool wasFull = m_CandidateWasFull[i];
                int j = i - 1;
                while (j >= 0 && m_CandidateSortScores[j] < score)
                {
                    m_CandidateLightIndices[j + 1] = m_CandidateLightIndices[j];
                    m_CandidateIsAreaLight[j + 1] = m_CandidateIsAreaLight[j];
                    m_CandidateScreenDiameters[j + 1] = m_CandidateScreenDiameters[j];
                    m_CandidateSortScores[j + 1] = m_CandidateSortScores[j];
                    m_CandidateWasFull[j + 1] = m_CandidateWasFull[j];
                    j--;
                }
                m_CandidateLightIndices[j + 1] = idx;
                m_CandidateIsAreaLight[j + 1] = isArea;
                m_CandidateScreenDiameters[j + 1] = diam;
                m_CandidateSortScores[j + 1] = score;
                m_CandidateWasFull[j + 1] = wasFull;
            }

            // 3. Assign Full VSM slots up to fullFaceBudget, automatically downgrading distant/overflow lights to Single-Page.
            int fullFaceBudget = Mathf.Clamp(maxFullLocalFaces, 1, MaxFullLocalVSMs);
            float effectiveDistantThresholdPx = ResolveEffectiveDistantThresholdPx(
                distantThresholdPx, candidateCount, adaptiveDistantThreshold);
            int fullVsmUsed = 0;
            int singlePageVsmUsed = 0;
            int maxSinglePageVSMs = (int)VirtualShadowMapAddressing.MaxSinglePageShadowMaps;

            for (int c = 0; c < candidateCount; c++)
            {
                int i = m_CandidateLightIndices[c];
                bool isArea = m_CandidateIsAreaLight[c];
                float projectedDiameterPx = m_CandidateScreenDiameters[c];
                bool wasFull = m_CandidateWasFull[c];

                VividVSMLightType vsmLightType;
                int faceCost;
                if (isArea)
                {
                    ref readonly VividLightData.AreaLightData area = ref lightData.areaLights[i];
                    vsmLightType = area.lightType == AreaTypeTube ? VividVSMLightType.Tube : VividVSMLightType.Rect;
                    faceCost = VirtualShadowMapRegistry.PointFaceCount;
                }
                else
                {
                    ref readonly VividLightData.PunctualLightData p = ref lightData.punctualLights[i];
                    vsmLightType = p.lightType == PunctualTypePoint ? VividVSMLightType.Point : VividVSMLightType.Spot;
                    faceCost = vsmLightType == VividVSMLightType.Point ? VirtualShadowMapRegistry.PointFaceCount : 1;
                }

                float lightThresholdPx = wasFull
                    ? effectiveDistantThresholdPx * FullVsmDemoteThresholdScale
                    : (stickySlot >= 0 ? effectiveDistantThresholdPx * FullVsmPromoteThresholdScale : effectiveDistantThresholdPx);
                bool isSinglePage = effectiveDistantThresholdPx > 0.0f && viewportHeight > 0 && projectedDiameterPx <= lightThresholdPx;
                if (!isSinglePage && fullVsmUsed + faceCost > fullFaceBudget)
                {
                    if (distantThresholdPx > 0.0f)
                        isSinglePage = true;
                    else
                        continue;
                }

                if (isSinglePage)
                {
                    if (singlePageVsmUsed + faceCost > maxSinglePageVSMs)
                        continue;
                    singlePageVsmUsed += faceCost;
                }
                else
                {
                    fullVsmUsed += faceCost;
                }

                EnsureDescriptorCapacity(m_CollectedCount + 1);
                if (isArea)
                {
                    m_CollectedAreaLightCount++;
                    ref readonly VividLightData.AreaLightShadowMeta meta = ref lightData.areaLightShadowMeta[i];
                    ref readonly VividLightData.AreaLightData area = ref lightData.areaLights[i];
                    bool isTube = vsmLightType == VividVSMLightType.Tube;
                    float effectiveRange = VirtualShadowMapRegistry.CalculateAreaEffectiveRange(
                        area.range, area.width, area.height, isTube);
                    float sourceRadius = isTube
                        ? 0.5f * area.width
                        : 0.5f * Mathf.Sqrt(area.width * area.width + area.height * area.height);
                    Vector3 forward = area.forwardWS.sqrMagnitude > 1e-8f ? area.forwardWS.normalized : Vector3.forward;
                    Vector3 up = area.upWS.sqrMagnitude > 1e-8f ? area.upWS.normalized : Vector3.up;
                    if (Mathf.Abs(Vector3.Dot(forward, up)) > 0.999f)
                        up = Mathf.Abs(forward.y) < 0.99f ? Vector3.up : Vector3.right;

                    m_CollectedDescriptors[m_CollectedCount++] = new VividVSMLocalLightDescriptor
                    {
                        LightEntityId = EntityId.ToULong(meta.lightEntityId),
                        LightType = vsmLightType,
                        PositionWS = area.positionWS,
                        Rotation = Quaternion.LookRotation(forward, up),
                        Range = effectiveRange,
                        SpotAngle = 90.0f,
                        SourceRadius = sourceRadius,
                        NormalBias = 1.0f,
                        ResolutionLodBias = localLodBias,
                        TexelDitherScale = 1.0f,
                        MaxResolution = resolvedLocalRes,
                        MinMipLevel = 0u,
                        IsSinglePage = isSinglePage,
                        UseReceiverMask = useReceiverMask && !isSinglePage,
                        ForceUncached = false,
                        IsAreaLight = true,
                        PunctualLightIndex = (uint)i,
                    };
                }
                else
                {
                    ref readonly VividLightData.PunctualLightShadowMeta meta = ref lightData.punctualLightShadowMeta[i];
                    ref readonly VividLightData.PunctualLightData light = ref lightData.punctualLights[i];
                    Vector3 forward = light.directionWS.sqrMagnitude > 1e-8f ? light.directionWS.normalized : Vector3.forward;
                    Vector3 up = light.upWS.sqrMagnitude > 1e-8f ? light.upWS.normalized : Vector3.up;
                    if (Mathf.Abs(Vector3.Dot(forward, up)) > 0.999f)
                        up = Mathf.Abs(forward.y) < 0.99f ? Vector3.up : Vector3.right;

                    m_CollectedDescriptors[m_CollectedCount++] = new VividVSMLocalLightDescriptor
                    {
                        LightEntityId = EntityId.ToULong(meta.lightEntityId),
                        LightType = vsmLightType,
                        PositionWS = light.positionWS,
                        Rotation = Quaternion.LookRotation(forward, up),
                        Range = light.range,
                        SpotAngle = meta.spotAngle,
                        SourceRadius = meta.shapeRadius,
                        NormalBias = 1.0f,
                        ResolutionLodBias = localLodBias,
                        TexelDitherScale = 1.0f,
                        MaxResolution = resolvedLocalRes,
                        MinMipLevel = 0u,
                        IsSinglePage = isSinglePage,
                        UseReceiverMask = useReceiverMask && !isSinglePage,
                        ForceUncached = false,
                        IsAreaLight = false,
                        PunctualLightIndex = (uint)i,
                    };
                }
            }

            CommitStickyFullLights(cameraId);
            return m_CollectedCount;
        }

        internal void PopulatePunctualVSMInfo(VirtualShadowMapRegistry registry)
        {
            if (registry == null || (m_PunctualLightCount <= 0 && m_AreaLightCount <= 0))
                return;

            for (int i = 0; i < m_PunctualLightCount; i++)
                m_PunctualVSMInfoUpload[i] = new int2(-1, 0);
            for (int i = 0; i < m_AreaLightCount; i++)
                m_AreaVSMInfoUpload[i] = new int4(-1, 0, m_AreaVSMInfoUpload[i].z, 0);

            for (int vsmId = registry.DirectionalCount; vsmId < registry.ProjectionCount; vsmId++)
            {
                ref readonly VirtualShadowMapProjection proj = ref registry.Projections[vsmId];
                uint baseVsmId = proj.IdentityAndOrigin.x;
                if ((uint)vsmId != baseVsmId)
                    continue; // Cube faces 1..5 share Face0's BaseVSMId.
                uint lightIdx = proj.Extended.z;
                bool isArea = (proj.Extended.w & 1u) != 0u;
                if (isArea)
                {
                    if (lightIdx < (uint)m_AreaLightCount)
                        m_AreaVSMInfoUpload[lightIdx] = new int4((int)baseVsmId, (int)proj.Meta.y, m_AreaVSMInfoUpload[lightIdx].z, 0);
                }
                else
                {
                    if (lightIdx < (uint)m_PunctualLightCount)
                        m_PunctualVSMInfoUpload[lightIdx] = new int2((int)baseVsmId, (int)proj.Meta.y);
                }
            }
        }

        // Populates per-punctual-light & per-area-light VSM info from Registry projections and prepares GPU buffers + RenderGraph reads.
        internal bool PrepareForPass(
            IRenderPass pass,
            VirtualShadowMapRegistry registry,
            VividClusteredLightingData clustered,
            VividCameraData cameraData,
            float globalLocalLodBias,
            bool markCoarsePagesLocal = true)
        {
            Active = false;
            if (registry == null || clustered == null || cameraData?.camera == null
                || !clustered.supportsClusteredPunctualLights
                || m_CollectedCount <= 0
                || (m_PunctualLightCount <= 0 && m_AreaLightCount <= 0)
                || registry.ProjectionCount <= 0
                || registry.TotalPageTableEntries <= 0)
            {
                return false;
            }

            GraphicsBuffer offsetBuffer = clustered.layeredOffset?.ImportedBuffer;
            GraphicsBuffer listBuffer = clustered.layeredLightList?.ImportedBuffer;
            if (offsetBuffer == null || listBuffer == null || !offsetBuffer.IsValid() || !listBuffer.IsValid())
                return false;

            bool useResident = m_UseResidentLightGrid && clustered.usesResidentLightGrid
                && clustered.localLightShadingData != null && clustered.localLightShadingData.IsValid();

            GraphicsBuffer punctualBuffer = clustered.punctualLights?.ImportedBuffer;
            GraphicsBuffer areaBuffer = clustered.areaLights?.ImportedBuffer;
            GraphicsBuffer logBaseBuffer = clustered.logBaseBuffer?.ImportedBuffer;

            if (!useResident)
            {
                if (punctualBuffer == null || logBaseBuffer == null
                    || !punctualBuffer.IsValid() || !logBaseBuffer.IsValid())
                {
                    return false;
                }
            }

            int clusterCount = Mathf.Max(1, clustered.clusterTileCountX * clustered.clusterTileCountY * clustered.clusterSliceCount);
            int listCapacity = Mathf.Max(1, listBuffer.count);
            EnsureGpuBuffers(
                Mathf.Max(m_PunctualLightCount, 1),
                Mathf.Max(m_AreaLightCount, 1),
                clusterCount,
                listCapacity,
                registry.ProjectionCount,
                registry.TotalPageTableEntries);

            PopulatePunctualVSMInfo(registry);

            m_UseResidentLightGrid = useResident;
            if (useResident)
                m_ResidentLocalLightCapacity = Mathf.Max(clustered.localLightTotalCapacity, m_ResidentLocalLightCapacity);
            m_SourceResidentShadingData = useResident ? clustered.localLightShadingData : m_FallbackResidentShadingData;
            m_SourcePunctualLights = punctualBuffer != null && punctualBuffer.IsValid() ? punctualBuffer : m_FallbackPunctualLights;
            m_SourceAreaLights = areaBuffer != null && areaBuffer.IsValid() ? areaBuffer : m_FallbackAreaLights;
            m_SourceLayeredOffset = offsetBuffer;
            m_SourceLayeredLightList = listBuffer;
            m_SourceLogBaseBuffer = logBaseBuffer != null && logBaseBuffer.IsValid() ? logBaseBuffer : m_FallbackLogBaseBuffer;
            m_SourceRegistry = registry;
            m_ClusterCount = clusterCount;
            m_UnifiedProjectionCount = registry.ProjectionCount;
            m_UnifiedPageTableEntryCount = registry.TotalPageTableEntries;
            m_MarkCoarsePagesLocal = markCoarsePagesLocal;

            Camera camera = cameraData.camera;
            Matrix4x4 projMatrix = cameraData.nonJitteredProjectionMatrix;
            int width = Mathf.Max(1, cameraData.actualWidth > 0 ? cameraData.actualWidth : camera.pixelWidth);
            int height = Mathf.Max(1, cameraData.actualHeight > 0 ? cameraData.actualHeight : camera.pixelHeight);
            bool isPerspective = !camera.orthographic;
            float radiusX = 1.0f / Mathf.Max(width * Mathf.Abs(projMatrix.m00), 1e-6f);
            float radiusY = 1.0f / Mathf.Max(height * Mathf.Abs(projMatrix.m11), 1e-6f);
            float radiusScreen = Mathf.Min(radiusX, radiusY);
            float orthoRadiusWorld = isPerspective ? 0.0f : radiusScreen;
            m_CameraViewParams = new Vector4(radiusScreen, isPerspective ? 1.0f : 0.0f, orthoRadiusWorld, globalLocalLodBias);
            m_ClusterParams = new Vector4(
                clustered.clusterTileSize,
                clustered.clusterTileCountX,
                clustered.clusterTileCountY,
                clustered.clusterSliceCount);
            m_ClusterDepthParams = new Vector4(
                clustered.clusterNearClip,
                clustered.clusterFarClip,
                clustered.clusterBase,
                (!useResident && clustered.isLogBaseBufferEnabled) ? 1.0f : 0.0f);
            m_ClusterZParams = clustered.clusterZParams.z > 0.0f
                ? clustered.clusterZParams
                : LightGridPass.ComputeZParams(
                    clustered.clusterNearClip,
                    clustered.clusterFarClip,
                    clustered.clusterSliceCount);
            m_CameraViewMatrix = cameraData.viewMatrix;

            if (pass != null)
            {
                if (useResident)
                    PassRecorder.ImportBufferForPass(pass, m_SourceResidentShadingData, AccessFlags.Read);
                else
                {
                    PassRecorder.ImportBufferForPass(pass, m_SourcePunctualLights, AccessFlags.Read);
                    if (m_SourceAreaLights != null && m_SourceAreaLights.IsValid())
                        PassRecorder.ImportBufferForPass(pass, m_SourceAreaLights, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(pass, m_SourceLogBaseBuffer, AccessFlags.Read);
                }
                PassRecorder.ImportBufferForPass(pass, offsetBuffer, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(pass, listBuffer, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(pass, m_PunctualLightVSMInfo, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_AreaLightVSMInfo, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_PrunedLightOffsetCount, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_PrunedLightIndices, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_UnifiedProjections, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_LocalPageRequestFlags, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_LocalPageReceiverMasks, AccessFlags.ReadWrite);
            }

            Active = true;
            return true;
        }

        internal void RecordPruneAndMark(
            CommandBuffer cmd,
            ComputeShader shader,
            int clearLocalKernel,
            int markCoarseUnifiedKernel,
            int pruneKernel,
            int markLocalKernel,
            int receiverWidth,
            int receiverHeight,
            Matrix4x4 invViewProjection,
            bool cullBackfacingPixels,
            RTHandle depthTexture,
            RTHandle gbuffer1,
            int directionalProjectionCount,
            int directionalPageTableEntryCount,
            GraphicsBuffer localPagePressure = null,
            bool localPagePressureEnabled = false,
            int frameIndex = 0,
            TextureHandle substrateClosureBuffer = default,
            bool hasSubstrateClosureBuffer = false)
        {
            if (!Active || pruneKernel < 0 || markLocalKernel < 0 || m_SourceRegistry == null)
                return;

            if (m_PunctualLightCount > 0)
                cmd.SetBufferData(m_PunctualLightVSMInfo, m_PunctualVSMInfoUpload, 0, 0, m_PunctualLightCount);
            if (m_AreaLightCount > 0)
                cmd.SetBufferData(m_AreaLightVSMInfo, m_AreaVSMInfoUpload, 0, 0, m_AreaLightCount);
            cmd.SetBufferData(m_UnifiedProjections, m_SourceRegistry.Projections, 0, 0, m_UnifiedProjectionCount);

            if (localPagePressure != null && localPagePressure.IsValid())
            {
                VirtualShadowMapPerformanceThrottle.BeginLocalFrame(
                    cmd,
                    frameIndex,
                    m_SourceRegistry.DirectionalCount,
                    m_UnifiedProjectionCount,
                    localPagePressureEnabled,
                    m_UnifiedProjections,
                    localPagePressure);
            }

            cmd.SetComputeIntParam(shader, PageTableEntryCountId, m_UnifiedPageTableEntryCount);
            cmd.SetComputeIntParam(shader, PageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
            cmd.SetComputeIntParam(shader, RequestEnabledId, 1);
            cmd.SetComputeIntParam(shader, VirtualShadowMapPrototypeRuntime.ReceiverMaskEnabledId, 1);
            cmd.SetComputeIntParam(shader, VirtualShadowMapProjectionSet.CountId, m_UnifiedProjectionCount);

            if (clearLocalKernel >= 0)
            {
                cmd.SetComputeBufferParam(shader, clearLocalKernel, PageRequestFlagsId, m_LocalPageRequestFlags);
                cmd.SetComputeBufferParam(shader, clearLocalKernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, m_LocalPageReceiverMasks);
                cmd.DispatchCompute(shader, clearLocalKernel, CoreUtils.DivRoundUp(m_UnifiedPageTableEntryCount, 64), 1, 1);
            }

            if (markCoarseUnifiedKernel >= 0)
            {
                cmd.SetComputeIntParam(shader, MarkCoarsePagesLocalId, m_MarkCoarsePagesLocal ? 1 : 0);
                cmd.SetComputeBufferParam(shader, markCoarseUnifiedKernel, VirtualShadowMapProjectionSet.BufferId, m_UnifiedProjections);
                cmd.SetComputeBufferParam(shader, markCoarseUnifiedKernel, PageRequestFlagsId, m_LocalPageRequestFlags);
                cmd.SetComputeBufferParam(shader, markCoarseUnifiedKernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, m_LocalPageReceiverMasks);
                cmd.DispatchCompute(shader, markCoarseUnifiedKernel, CoreUtils.DivRoundUp(m_UnifiedProjectionCount, 64), 1, 1);
            }

            using (new ProfilingScope(cmd, PruneSampler))
            {
                cmd.SetComputeIntParam(shader, ClusterCountId, m_ClusterCount);
                cmd.SetComputeIntParam(shader, PunctualLightCountId, m_PunctualLightCount);
                cmd.SetComputeIntParam(shader, AreaLightCountId, m_AreaLightCount);
                cmd.SetComputeIntParam(shader, PruneAreaCategoryEnabledId, m_CollectedAreaLightCount > 0 ? 1 : 2);
                cmd.SetComputeIntParam(shader, UseResidentLightGridId, m_UseResidentLightGrid ? 1 : 0);
                cmd.SetComputeIntParam(shader, ResidentLocalLightCapacityId, m_ResidentLocalLightCapacity);
                cmd.SetComputeBufferParam(shader, pruneKernel, LayeredOffsetId, m_UseResidentLightGrid ? m_FallbackLayeredOffset : m_SourceLayeredOffset);
                cmd.SetComputeBufferParam(shader, pruneKernel, NumCulledLightsGridId, m_UseResidentLightGrid ? m_SourceLayeredOffset : m_FallbackNumCulledLightsGrid);
                cmd.SetComputeBufferParam(shader, pruneKernel, LayeredLightListId, m_SourceLayeredLightList);
                cmd.SetComputeBufferParam(shader, pruneKernel, PunctualLightVSMInfoId, m_PunctualLightVSMInfo);
                cmd.SetComputeBufferParam(shader, pruneKernel, AreaLightVSMInfoId, m_AreaLightVSMInfo);
                cmd.SetComputeBufferParam(shader, pruneKernel, PrunedLightOffsetCountRWId, m_PrunedLightOffsetCount);
                cmd.SetComputeBufferParam(shader, pruneKernel, PrunedLightIndicesRWId, m_PrunedLightIndices);
                cmd.DispatchCompute(shader, pruneKernel, CoreUtils.DivRoundUp(m_ClusterCount, 64), 1, 1);
            }

            using (new ProfilingScope(cmd, MarkLocalSampler))
            {
                bool bindPressure = localPagePressureEnabled && localPagePressure != null && localPagePressure.IsValid();
                cmd.SetComputeIntParam(shader, ClusterCountId, m_ClusterCount);
                cmd.SetComputeIntParam(shader, PunctualLightCountId, m_PunctualLightCount);
                cmd.SetComputeIntParam(shader, AreaLightCountId, m_AreaLightCount);
                cmd.SetComputeIntParam(shader, UseResidentLightGridId, m_UseResidentLightGrid ? 1 : 0);
                cmd.SetComputeIntParam(shader, ResidentLocalLightCapacityId, m_ResidentLocalLightCapacity);
                cmd.SetComputeIntParam(shader, OutputWidthId, receiverWidth);
                cmd.SetComputeIntParam(shader, OutputHeightId, receiverHeight);
                cmd.SetComputeIntParam(shader, VirtualShadowMapReceiverQuality.CullBackfacingPixelsId, cullBackfacingPixels ? 1 : 0);
                cmd.SetComputeIntParam(shader, LocalPagePressureEnabledId, bindPressure ? 1 : 0);
                cmd.SetComputeMatrixParam(shader, InvViewProjMatrixId, invViewProjection);
                cmd.SetComputeVectorParam(shader, CameraViewParamsId, m_CameraViewParams);
                cmd.SetComputeVectorParam(shader, ClusterParamsId, m_ClusterParams);
                cmd.SetComputeVectorParam(shader, ClusterDepthParamsId, m_ClusterDepthParams);
                cmd.SetComputeVectorParam(shader, ClusterZParamsId, m_ClusterZParams);
                cmd.SetComputeMatrixParam(shader, CameraViewMatrixId, m_CameraViewMatrix);

                cmd.SetComputeBufferParam(shader, markLocalKernel, VirtualShadowMapProjectionSet.BufferId, m_UnifiedProjections);
                cmd.SetComputeBufferParam(shader, markLocalKernel, PageRequestFlagsId, m_LocalPageRequestFlags);
                cmd.SetComputeBufferParam(shader, markLocalKernel, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, m_LocalPageReceiverMasks);
                cmd.SetComputeBufferParam(shader, markLocalKernel, ResidentLocalLightShadingDataId, SourceResidentShadingData);
                cmd.SetComputeBufferParam(shader, markLocalKernel, PunctualLightsId, SourcePunctualLights);
                cmd.SetComputeBufferParam(shader, markLocalKernel, PunctualLightVSMInfoId, m_PunctualLightVSMInfo);
                cmd.SetComputeBufferParam(shader, markLocalKernel, AreaLightsId, SourceAreaLights);
                cmd.SetComputeBufferParam(shader, markLocalKernel, AreaLightVSMInfoId, m_AreaLightVSMInfo);
                cmd.SetComputeBufferParam(shader, markLocalKernel, PrunedLightOffsetCountId, m_PrunedLightOffsetCount);
                cmd.SetComputeBufferParam(shader, markLocalKernel, PrunedLightIndicesId, m_PrunedLightIndices);
                cmd.SetComputeBufferParam(shader, markLocalKernel, LogBaseBufferId, SourceLogBaseBuffer);
                if (localPagePressure != null && localPagePressure.IsValid())
                    cmd.SetComputeBufferParam(shader, markLocalKernel, VirtualShadowMapReceiverQuality.PressureId, localPagePressure);
                else if (VirtualShadowMapPrototypeRuntime.PagePressure != null && VirtualShadowMapPrototypeRuntime.PagePressure.IsValid())
                    cmd.SetComputeBufferParam(shader, markLocalKernel, VirtualShadowMapReceiverQuality.PressureId, VirtualShadowMapPrototypeRuntime.PagePressure);
                cmd.SetComputeTextureParam(shader, markLocalKernel, DepthTextureId, depthTexture);
                cmd.SetComputeTextureParam(shader, markLocalKernel, GBuffer1Id, gbuffer1);
                bool bindSubstrate = hasSubstrateClosureBuffer && substrateClosureBuffer.IsValid();
                cmd.SetComputeIntParam(shader, SubstrateClosureBufferEnabledId, bindSubstrate ? 1 : 0);
                cmd.SetComputeTextureParam(
                    shader,
                    markLocalKernel,
                    SubstrateClosureBufferId,
                    substrateClosureBuffer.IsValid()
                        ? (RenderTargetIdentifier)substrateClosureBuffer
                        : (RenderTargetIdentifier)VividSubstrateMaterialFrameData.GetOrCreateDummyClosureBuffer());

                const int stride = 2;
                cmd.DispatchCompute(shader, markLocalKernel,
                    CoreUtils.DivRoundUp(receiverWidth, 8 * stride),
                    CoreUtils.DivRoundUp(receiverHeight, 8 * stride), 1);
            }

            // Restore directional uniform values so Phase 1 never perturbs downstream directional passes.
            cmd.SetComputeIntParam(shader, LocalPagePressureEnabledId, 0);
            cmd.SetComputeIntParam(shader, VirtualShadowMapProjectionSet.CountId, directionalProjectionCount);
            cmd.SetComputeIntParam(shader, PageTableEntryCountId, directionalPageTableEntryCount);
            m_SourceRegistry.CommitRecordedFrame();
        }

        private void EnsureDescriptorCapacity(int required)
        {
            if (m_CollectedDescriptors.Length >= required) return;
            Array.Resize(ref m_CollectedDescriptors, Mathf.NextPowerOfTwo(required));
        }

        private void EnsureCandidateCapacity(int required)
        {
            if (m_CandidateLightIndices.Length >= required) return;
            int next = Mathf.NextPowerOfTwo(required);
            Array.Resize(ref m_CandidateLightIndices, next);
            Array.Resize(ref m_CandidateIsAreaLight, next);
            Array.Resize(ref m_CandidateScreenDiameters, next);
            Array.Resize(ref m_CandidateSortScores, next);
            Array.Resize(ref m_CandidateWasFull, next);
        }

        private void EnsurePunctualUploadCapacity(int required)
        {
            if (m_PunctualVSMInfoUpload.Length >= required) return;
            Array.Resize(ref m_PunctualVSMInfoUpload, Mathf.NextPowerOfTwo(required));
        }

        private void EnsureAreaUploadCapacity(int required)
        {
            if (m_AreaVSMInfoUpload.Length >= required) return;
            Array.Resize(ref m_AreaVSMInfoUpload, Mathf.NextPowerOfTwo(required));
        }

        private void EnsureGpuBuffers(int punctualCapacity, int areaCapacity, int clusterCount, int listCapacity, int projectionCapacity, int pageTableCapacity)
        {
            if (m_PunctualLightVSMInfo == null || !m_PunctualLightVSMInfo.IsValid() || m_PunctualLightVSMInfo.count < punctualCapacity)
            {
                m_PunctualLightVSMInfo?.Dispose();
                m_PunctualLightVSMInfo = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(punctualCapacity), sizeof(int) * 2)
                { name = "VSMPunctualLightVSMInfo" };
            }
            if (m_AreaLightVSMInfo == null || !m_AreaLightVSMInfo.IsValid() || m_AreaLightVSMInfo.count < areaCapacity)
            {
                m_AreaLightVSMInfo?.Dispose();
                m_AreaLightVSMInfo = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(areaCapacity), sizeof(int) * 4)
                { name = "VSMAreaLightVSMInfo" };
            }
            if (m_FallbackPunctualLights == null || !m_FallbackPunctualLights.IsValid())
            {
                m_FallbackPunctualLights?.Dispose();
                m_FallbackPunctualLights = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VividLightData.PunctualLightData.Stride)
                { name = "VSMPunctualLightsFallback" };
                m_FallbackPunctualLights.SetData(new VividLightData.PunctualLightData[1]);
            }
            if (m_FallbackAreaLights == null || !m_FallbackAreaLights.IsValid())
            {
                m_FallbackAreaLights?.Dispose();
                m_FallbackAreaLights = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, VividLightData.AreaLightData.Stride)
                { name = "VSMAreaLightsFallback" };
                m_FallbackAreaLights.SetData(new VividLightData.AreaLightData[1]);
            }
            if (m_FallbackLogBaseBuffer == null || !m_FallbackLogBaseBuffer.IsValid())
            {
                m_FallbackLogBaseBuffer?.Dispose();
                m_FallbackLogBaseBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float))
                { name = "VSMLogBaseFallback" };
                m_FallbackLogBaseBuffer.SetData(new[] { 1.05f });
            }
            if (m_FallbackResidentShadingData == null || !m_FallbackResidentShadingData.IsValid())
            {
                m_FallbackResidentShadingData?.Dispose();
                m_FallbackResidentShadingData = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    VividRP.Runtime.Lighting.VividLocalLightShadingGpuData.Stride)
                { name = "VSMResidentLocalLightShadingFallback" };
            }
            if (m_FallbackNumCulledLightsGrid == null || !m_FallbackNumCulledLightsGrid.IsValid())
            {
                m_FallbackNumCulledLightsGrid?.Dispose();
                m_FallbackNumCulledLightsGrid = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint) * 2)
                { name = "VSMNumCulledLightsGridFallback" };
                m_FallbackNumCulledLightsGrid.SetData(new uint[] { 0u, 0u });
            }
            if (m_FallbackLayeredOffset == null || !m_FallbackLayeredOffset.IsValid())
            {
                m_FallbackLayeredOffset?.Dispose();
                m_FallbackLayeredOffset = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                { name = "VSMLayeredOffsetFallback" };
                m_FallbackLayeredOffset.SetData(new uint[] { 0u });
            }
            int offsetCountCapacity = clusterCount * 2;
            if (m_PrunedLightOffsetCount == null || !m_PrunedLightOffsetCount.IsValid() || m_PrunedLightOffsetCount.count < offsetCountCapacity)
            {
                m_PrunedLightOffsetCount?.Dispose();
                m_PrunedLightOffsetCount = new GraphicsBuffer(GraphicsBuffer.Target.Structured, offsetCountCapacity, sizeof(uint))
                { name = "VSMPrunedLightOffsetCount" };
            }
            if (m_PrunedLightIndices == null || !m_PrunedLightIndices.IsValid() || m_PrunedLightIndices.count < listCapacity)
            {
                m_PrunedLightIndices?.Dispose();
                m_PrunedLightIndices = new GraphicsBuffer(GraphicsBuffer.Target.Structured, listCapacity, sizeof(uint))
                { name = "VSMPrunedLightIndices" };
            }
            if (m_UnifiedProjections == null || !m_UnifiedProjections.IsValid() || m_UnifiedProjections.count < projectionCapacity)
            {
                m_UnifiedProjections?.Dispose();
                m_UnifiedProjections = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(projectionCapacity), VirtualShadowMapProjection.Stride)
                { name = "VSMUnifiedProjectionsLocal" };
            }
            if (m_LocalPageRequestFlags == null || !m_LocalPageRequestFlags.IsValid() || m_LocalPageRequestFlags.count < pageTableCapacity)
            {
                m_LocalPageRequestFlags?.Dispose();
                m_LocalPageRequestFlags = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(pageTableCapacity), sizeof(uint))
                { name = "VSMLocalPageRequestFlags" };
            }
            if (m_LocalPageReceiverMasks == null || !m_LocalPageReceiverMasks.IsValid() || m_LocalPageReceiverMasks.count < pageTableCapacity)
            {
                m_LocalPageReceiverMasks?.Dispose();
                m_LocalPageReceiverMasks = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.NextPowerOfTwo(pageTableCapacity), sizeof(uint) * 2)
                { name = "VSMLocalPageReceiverMasks" };
            }
        }

        public void Dispose()
        {
            Disable();
            m_PunctualLightVSMInfo?.Dispose(); m_PunctualLightVSMInfo = null;
            m_AreaLightVSMInfo?.Dispose(); m_AreaLightVSMInfo = null;
            m_FallbackPunctualLights?.Dispose(); m_FallbackPunctualLights = null;
            m_FallbackAreaLights?.Dispose(); m_FallbackAreaLights = null;
            m_FallbackLogBaseBuffer?.Dispose(); m_FallbackLogBaseBuffer = null;
            m_FallbackResidentShadingData?.Dispose(); m_FallbackResidentShadingData = null;
            m_FallbackNumCulledLightsGrid?.Dispose(); m_FallbackNumCulledLightsGrid = null;
            m_FallbackLayeredOffset?.Dispose(); m_FallbackLayeredOffset = null;
            m_PrunedLightOffsetCount?.Dispose(); m_PrunedLightOffsetCount = null;
            m_PrunedLightIndices?.Dispose(); m_PrunedLightIndices = null;
            m_UnifiedProjections?.Dispose(); m_UnifiedProjections = null;
            m_LocalPageRequestFlags?.Dispose(); m_LocalPageRequestFlags = null;
            m_LocalPageReceiverMasks?.Dispose(); m_LocalPageReceiverMasks = null;
            Array.Clear(m_StickyCameraIds, 0, m_StickyCameraIds.Length);
            Array.Clear(m_StickyFullCounts, 0, m_StickyFullCounts.Length);
            m_StickyNextEvictSlot = 0;
        }
    }
}
