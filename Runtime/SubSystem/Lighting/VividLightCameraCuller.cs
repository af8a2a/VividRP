using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Per-camera reusable light culling state holding:
    /// - Pending Burst job handle & consistency token (CameraId / FrameIndex / LocalLightRevision)
    /// - 4-bucketed VisibleLocalLightSlots [SP|SA|UP|UA] & GPU StructuredBuffer (4B/light)
    /// - ReGIRLightSlots & GPU StructuredBuffer (4B/light)
    /// - ShadowCandidates for VirtualShadowMapLocalLightGrid
    /// - Resolved visible Directional lights and MainDirectionalLight selection
    /// Zero steady-state managed allocations.
    /// </summary>
    internal sealed class VividLightCameraCullState : IDisposable
    {
        internal const float DefaultReGIRBoxHalfExtent = 80.0f;
        internal const float FrustumGuardBandPixels = 4.0f;
        private const int CullBatchSize = 64;
        private const int MaxFrustumCount = 2;

        private static readonly ProfilerMarker s_ScheduleMarker = new("VividRP.LightCuller.Schedule");
        private static readonly ProfilerMarker s_CompleteMarker = new("VividRP.LightCuller.Complete");
        private static readonly ProfilerMarker s_UploadMarker = new("VividRP.LightCuller.UploadIndices");

        private readonly Plane[] m_PlaneScratch = new Plane[VividLightCameraClassifyJob.PlanesPerFrustum];
        private readonly Matrix4x4[] m_ViewScratch = new Matrix4x4[MaxFrustumCount];
        private readonly Matrix4x4[] m_ProjScratch = new Matrix4x4[MaxFrustumCount];

        private NativeArray<float4> m_FrustumPlanes;
        private NativeArray<byte> m_ClassifyMask;
        private NativeArray<uint> m_VisibleSlots;
        private NativeArray<uint> m_ReGIRSlots;
        private NativeArray<VividShadowLightCandidate> m_ShadowCandidates;
        private NativeArray<VividLightCameraCullSummary> m_Summary;
        private NativeList<VividDirectionalLightRecord> m_VisibleDirectionalLights;

        private GraphicsBuffer m_VisibleSlotsBuffer;
        private GraphicsBuffer m_ReGIRSlotsBuffer;

        private JobHandle m_PendingJob;
        private bool m_HasPendingJob;
        private bool m_IsCompleted;
        private bool m_IndicesUploaded;
        private bool m_IsDisposed;

        private ulong m_CameraEntityIdKey;
        private int m_FrameIndex = -1;
        private uint m_LocalLightRevision;
        private uint m_DirectionalLightRevision;
        private uint m_PendingToken;
        private int m_MainDirectionalLightIndex = -1;
        private ulong m_MainDirectionalLightEntityId;
        private long m_LastIndexUploadBytes;

        public VividLightCameraCullState()
        {
            m_FrustumPlanes = new NativeArray<float4>(
                MaxFrustumCount * VividLightCameraClassifyJob.PlanesPerFrustum,
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_Summary = new NativeArray<VividLightCameraCullSummary>(1, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            m_VisibleDirectionalLights = new NativeList<VividDirectionalLightRecord>(8, Allocator.Persistent);
            EnsureWorkingCapacity(64);
        }

        public bool IsCompleted => m_IsCompleted;
        public bool HasPendingJob => m_HasPendingJob;
        public ulong CameraEntityIdKey => m_CameraEntityIdKey;
        public int FrameIndex => m_FrameIndex;
        public uint LocalLightRevision => m_LocalLightRevision;
        public uint PendingToken => m_PendingToken;
        public long LastIndexUploadBytes => m_LastIndexUploadBytes;

        public VividLightCameraCullSummary Summary => m_IsCompleted && m_Summary.IsCreated ? m_Summary[0] : default;
        public NativeArray<uint> VisibleLocalLightSlots => m_VisibleSlots;
        public NativeArray<uint> ReGIRLightSlots => m_ReGIRSlots;
        public NativeArray<VividShadowLightCandidate> ShadowCandidates => m_ShadowCandidates;
        public NativeArray<VividDirectionalLightRecord> VisibleDirectionalLights => m_VisibleDirectionalLights.AsArray();
        public int VisibleDirectionalLightCount => m_VisibleDirectionalLights.IsCreated ? m_VisibleDirectionalLights.Length : 0;
        public int MainDirectionalLightIndex => m_MainDirectionalLightIndex;
        public ulong MainDirectionalLightEntityId => m_MainDirectionalLightEntityId;
        public GraphicsBuffer VisibleLocalLightSlotsBuffer => m_VisibleSlotsBuffer;
        public GraphicsBuffer ReGIRLightSlotsBuffer => m_ReGIRSlotsBuffer;

        public bool Matches(ulong cameraEntityIdKey, int frameIndex, uint localLightRevision)
        {
            return (m_HasPendingJob || m_IsCompleted)
                && m_CameraEntityIdKey == cameraEntityIdKey
                && m_FrameIndex == frameIndex
                && m_LocalLightRevision == localLightRevision;
        }

        public void Schedule(
            Camera camera,
            VividLightScene scene,
            int frameIndex,
            uint pendingToken,
            float reGIRBoxHalfExtent = DefaultReGIRBoxHalfExtent)
        {
            ThrowIfDisposed();
            if (camera == null)
                throw new ArgumentNullException(nameof(camera));
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));

            using (s_ScheduleMarker.Auto())
            {
                CompletePendingJobOnly();

                int pixelWidth = camera.scaledPixelWidth > 0 ? camera.scaledPixelWidth : Mathf.Max(1, camera.pixelWidth);
                int pixelHeight = camera.scaledPixelHeight > 0 ? camera.scaledPixelHeight : Mathf.Max(1, camera.pixelHeight);

                int frustumCount = ExtractCameraViewProjections(camera, pixelWidth, pixelHeight);
                ExtractFrustumPlanes(frustumCount);

                Scene camScene = camera.scene;
                int camSceneHandle = VividLightScene.GetSceneHandleKey(camScene);
                float3 camPosWS = camera.transform.position;
                float tanHalfFovY = math.tan(math.radians(math.clamp(camera.fieldOfView, 1.0f, 179.0f) * 0.5f));
                int isOrtho = camera.orthographic ? 1 : 0;
                float orthoHeight = math.max(camera.orthographicSize * 2.0f, 1e-4f);

                ScheduleCore(
                    EntityId.ToULong(camera.GetEntityId()),
                    frameIndex,
                    pendingToken,
                    scene,
                    frustumCount,
                    camera.cullingMask,
                    camSceneHandle,
                    camPosWS,
                    tanHalfFovY,
                    pixelHeight,
                    isOrtho,
                    orthoHeight,
                    reGIRBoxHalfExtent,
                    RenderSettings.sun);
            }
        }

        /// <summary>
        /// Matrix-driven schedule entry point for deterministic unit tests (perspective/ortho/stereo without Camera mutation).
        /// </summary>
        internal void ScheduleWithMatrices(
            ulong cameraEntityIdKey,
            Matrix4x4 viewMatrix,
            Matrix4x4 projectionMatrix,
            int pixelWidth,
            int pixelHeight,
            int cameraCullingMask,
            int cameraSceneHandle,
            float3 cameraPosWS,
            float cameraFovDeg,
            bool isOrthographic,
            float orthoHalfHeight,
            VividLightScene scene,
            int frameIndex,
            uint pendingToken,
            float reGIRBoxHalfExtent = DefaultReGIRBoxHalfExtent,
            Light sunLight = null)
        {
            ThrowIfDisposed();
            CompletePendingJobOnly();

            m_ViewScratch[0] = viewMatrix;
            m_ProjScratch[0] = ExpandProjectionForCoarseCulling(projectionMatrix, pixelWidth, pixelHeight);
            ExtractFrustumPlanes(1);

            float tanHalfFovY = math.tan(math.radians(math.clamp(cameraFovDeg, 1.0f, 179.0f) * 0.5f));
            ScheduleCore(
                cameraEntityIdKey,
                frameIndex,
                pendingToken,
                scene,
                frustumCount: 1,
                cameraCullingMask,
                cameraSceneHandle,
                cameraPosWS,
                tanHalfFovY,
                pixelHeight,
                isOrthographic ? 1 : 0,
                math.max(orthoHalfHeight * 2.0f, 1e-4f),
                reGIRBoxHalfExtent,
                sunLight);
        }

        public void Complete(bool uploadGpuIndexBuffers = true)
        {
            ThrowIfDisposed();
            if (!m_IsCompleted && m_HasPendingJob)
            {
                using (s_CompleteMarker.Auto())
                {
                    m_PendingJob.Complete();
                    m_PendingJob = default;
                    m_HasPendingJob = false;
                    m_IsCompleted = true;
                }
            }

            if (uploadGpuIndexBuffers && m_IsCompleted && !m_IndicesUploaded)
                UploadIndexBuffers();
        }

        /// <summary>
        /// Write barrier invoked before VividLightScene mutates NativeContainers.
        /// Waits for any in-flight readers and invalidates results without publishing/uploading stale data.
        /// </summary>
        public void CompleteAndInvalidate()
        {
            if (m_IsDisposed)
                return;

            CompletePendingJobOnly();
            m_IsCompleted = false;
            m_IndicesUploaded = false;
            m_FrameIndex = -1;
            m_LocalLightRevision = 0u;
            m_DirectionalLightRevision = 0u;
            m_PendingToken = 0u;
            m_MainDirectionalLightIndex = -1;
            m_MainDirectionalLightEntityId = 0ul;
            m_LastIndexUploadBytes = 0L;
            if (m_VisibleDirectionalLights.IsCreated)
                m_VisibleDirectionalLights.Clear();
            if (m_Summary.IsCreated)
                m_Summary[0] = default;
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            CompletePendingJobOnly();
            m_IsDisposed = true;

            m_VisibleSlotsBuffer?.Dispose();
            m_VisibleSlotsBuffer = null;
            m_ReGIRSlotsBuffer?.Dispose();
            m_ReGIRSlotsBuffer = null;

            if (m_FrustumPlanes.IsCreated) m_FrustumPlanes.Dispose();
            if (m_ClassifyMask.IsCreated) m_ClassifyMask.Dispose();
            if (m_VisibleSlots.IsCreated) m_VisibleSlots.Dispose();
            if (m_ReGIRSlots.IsCreated) m_ReGIRSlots.Dispose();
            if (m_ShadowCandidates.IsCreated) m_ShadowCandidates.Dispose();
            if (m_Summary.IsCreated) m_Summary.Dispose();
            if (m_VisibleDirectionalLights.IsCreated) m_VisibleDirectionalLights.Dispose();
        }

        internal static Matrix4x4 ExpandProjectionForCoarseCulling(
            Matrix4x4 projection,
            int pixelWidth,
            int pixelHeight)
        {
            // beginCameraRendering fires before TAA/TSR/FSR/DLSS jitter is applied.
            // Expand the unjittered frustum by a 4px guard band so temporal jitter never
            // turns a CPU coarse reject into a screen-edge false negative.
            float hScale = 1.0f / (1.0f + (2.0f * FrustumGuardBandPixels) / Mathf.Max(1, pixelWidth));
            float vScale = 1.0f / (1.0f + (2.0f * FrustumGuardBandPixels) / Mathf.Max(1, pixelHeight));
            for (int col = 0; col < 4; col++)
            {
                projection[0, col] *= hScale;
                projection[1, col] *= vScale;
            }

            return projection;
        }

        private void ScheduleCore(
            ulong cameraEntityIdKey,
            int frameIndex,
            uint pendingToken,
            VividLightScene scene,
            int frustumCount,
            int cameraCullingMask,
            int cameraSceneHandle,
            float3 cameraPosWS,
            float tanHalfFovY,
            int viewportHeight,
            int isOrthographic,
            float orthoHeightWorld,
            float reGIRBoxHalfExtent,
            Light sunLight)
        {
            m_CameraEntityIdKey = cameraEntityIdKey;
            m_FrameIndex = frameIndex;
            m_LocalLightRevision = scene.LocalLightRevision;
            m_DirectionalLightRevision = scene.DirectionalLightRevision;
            m_PendingToken = pendingToken;
            m_IsCompleted = false;
            m_IndicesUploaded = false;
            m_LastIndexUploadBytes = 0L;

            ResolveDirectionalLights(scene, cameraCullingMask, cameraSceneHandle, sunLight);

            NativeArray<VividLocalLightCullRecord> records = scene.DenseCullRecords;
            int inputCount = records.Length;
            if (inputCount == 0)
            {
                m_Summary[0] = default;
                m_HasPendingJob = false;
                m_IsCompleted = true;
                return;
            }

            EnsureWorkingCapacity(inputCount);

            var classifyJob = new VividLightCameraClassifyJob
            {
                CullingRecords = records,
                FrustumPlanes = m_FrustumPlanes,
                ClassifyMask = m_ClassifyMask,
                FrustumCount = frustumCount,
                CameraCullingMask = cameraCullingMask,
                CameraSceneHandle = cameraSceneHandle,
                ReGIRBoxCenterWS = cameraPosWS,
                ReGIRBoxHalfExtents = new float3(reGIRBoxHalfExtent, reGIRBoxHalfExtent, reGIRBoxHalfExtent),
            };
            JobHandle classifyHandle = classifyJob.Schedule(inputCount, CullBatchSize);

            var compactJob = new VividLightCameraCompactJob
            {
                CullingRecords = records,
                ClassifyMask = m_ClassifyMask,
                CullGpuMirror = scene.CullGpuMirror,
                ShadowMetaMirror = scene.ShadowMetaMirror,
                VisibleLocalLightSlots = m_VisibleSlots,
                ReGIRLightSlots = m_ReGIRSlots,
                ShadowCandidates = m_ShadowCandidates,
                Summary = m_Summary,
                InputCount = inputCount,
                CameraPosWS = cameraPosWS,
                TanHalfFovY = tanHalfFovY,
                ViewportHeight = viewportHeight,
                IsOrthographic = isOrthographic,
                OrthoHeightWorld = orthoHeightWorld,
            };

            m_PendingJob = compactJob.Schedule(classifyHandle);
            m_HasPendingJob = true;
            JobHandle.ScheduleBatchedJobs();
        }

        private void ResolveDirectionalLights(
            VividLightScene scene,
            int cameraCullingMask,
            int cameraSceneHandle,
            Light sunLight)
        {
            m_VisibleDirectionalLights.Clear();
            m_MainDirectionalLightIndex = -1;
            m_MainDirectionalLightEntityId = 0ul;

            NativeArray<VividDirectionalLightRecord> allDir = scene.ActiveDirectionalRecords;
            if (allDir.Length == 0)
                return;

            ulong sunKey = sunLight != null ? EntityId.ToULong(sunLight.GetEntityId()) : 0ul;
            float brightestIntensity = float.NegativeInfinity;
            int brightestIdx = -1;
            ulong brightestKey = 0ul;

            for (int i = 0; i < allDir.Length; i++)
            {
                VividDirectionalLightRecord rec = allDir[i];
                bool isPreview = (rec.gpuData.flags & (uint) VividDirectionalLightFlags.IsPreviewScene) != 0u;
                if (cameraSceneHandle != 0)
                {
                    if (rec.sceneHandle != cameraSceneHandle)
                        continue;
                }
                else if (isPreview)
                {
                    continue;
                }

                if ((rec.cullingMask & cameraCullingMask) == 0)
                    continue;

                int outIdx = m_VisibleDirectionalLights.Length;
                m_VisibleDirectionalLights.Add(rec);

                if (sunKey != 0ul && rec.lightEntityId == sunKey)
                {
                    m_MainDirectionalLightIndex = outIdx;
                    m_MainDirectionalLightEntityId = rec.lightEntityId;
                }

                if (rec.intensity > brightestIntensity)
                {
                    brightestIntensity = rec.intensity;
                    brightestIdx = outIdx;
                    brightestKey = rec.lightEntityId;
                }
            }

            if (m_MainDirectionalLightIndex < 0 && brightestIdx >= 0)
            {
                m_MainDirectionalLightIndex = brightestIdx;
                m_MainDirectionalLightEntityId = brightestKey;
            }
        }

        private int ExtractCameraViewProjections(Camera camera, int pixelWidth, int pixelHeight)
        {
            if (camera.stereoEnabled)
            {
                m_ViewScratch[0] = camera.GetStereoViewMatrix(Camera.StereoscopicEye.Left);
                m_ProjScratch[0] = ExpandProjectionForCoarseCulling(
                    camera.GetStereoNonJitteredProjectionMatrix(Camera.StereoscopicEye.Left),
                    pixelWidth,
                    pixelHeight);
                m_ViewScratch[1] = camera.GetStereoViewMatrix(Camera.StereoscopicEye.Right);
                m_ProjScratch[1] = ExpandProjectionForCoarseCulling(
                    camera.GetStereoNonJitteredProjectionMatrix(Camera.StereoscopicEye.Right),
                    pixelWidth,
                    pixelHeight);
                return 2;
            }

            m_ViewScratch[0] = camera.worldToCameraMatrix;
            m_ProjScratch[0] = ExpandProjectionForCoarseCulling(
                camera.nonJitteredProjectionMatrix,
                pixelWidth,
                pixelHeight);
            return 1;
        }

        private void ExtractFrustumPlanes(int frustumCount)
        {
            for (int f = 0; f < frustumCount; f++)
            {
                GeometryUtility.CalculateFrustumPlanes(m_ProjScratch[f] * m_ViewScratch[f], m_PlaneScratch);
                int planeBase = f * VividLightCameraClassifyJob.PlanesPerFrustum;
                for (int p = 0; p < VividLightCameraClassifyJob.PlanesPerFrustum; p++)
                {
                    Plane plane = m_PlaneScratch[p];
                    Vector3 n = plane.normal;
                    m_FrustumPlanes[planeBase + p] = new float4(n.x, n.y, n.z, plane.distance);
                }
            }
        }

        private void UploadIndexBuffers()
        {
            using (s_UploadMarker.Auto())
            {
                VividLightCameraCullSummary summary = m_Summary[0];
                EnsureIndexBuffer(ref m_VisibleSlotsBuffer, Mathf.Max(1, summary.VisibleLocalLightCount), "VividLightCull_VisibleLocalSlots");
                EnsureIndexBuffer(ref m_ReGIRSlotsBuffer, Mathf.Max(1, summary.ReGIRLightCount), "VividLightCull_ReGIRSlots");

                long bytes = 0L;
                if (summary.VisibleLocalLightCount > 0)
                {
                    m_VisibleSlotsBuffer.SetData(m_VisibleSlots, 0, 0, summary.VisibleLocalLightCount);
                    bytes += (long) summary.VisibleLocalLightCount * sizeof(uint);
                }

                if (summary.ReGIRLightCount > 0)
                {
                    m_ReGIRSlotsBuffer.SetData(m_ReGIRSlots, 0, 0, summary.ReGIRLightCount);
                    bytes += (long) summary.ReGIRLightCount * sizeof(uint);
                }

                m_LastIndexUploadBytes = bytes;
                m_IndicesUploaded = true;
            }
        }

        private static void EnsureIndexBuffer(ref GraphicsBuffer buffer, int requiredCount, string name)
        {
            if (buffer != null && buffer.IsValid() && buffer.count >= requiredCount)
                return;

            buffer?.Dispose();
            buffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                Mathf.NextPowerOfTwo(Mathf.Max(64, requiredCount)),
                sizeof(uint))
            {
                name = name,
            };
        }

        private void EnsureWorkingCapacity(int requiredCount)
        {
            requiredCount = Mathf.Max(64, requiredCount);
            if (m_ClassifyMask.IsCreated && m_ClassifyMask.Length >= requiredCount)
                return;

            int cap = Mathf.NextPowerOfTwo(requiredCount);
            ReallocateArray(ref m_ClassifyMask, cap);
            ReallocateArray(ref m_VisibleSlots, cap);
            ReallocateArray(ref m_ReGIRSlots, cap);
            ReallocateArray(ref m_ShadowCandidates, cap);
        }

        private static void ReallocateArray<T>(ref NativeArray<T> array, int capacity) where T : struct
        {
            if (array.IsCreated)
                array.Dispose();
            array = new NativeArray<T>(capacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        private void CompletePendingJobOnly()
        {
            if (!m_HasPendingJob)
                return;

            m_PendingJob.Complete();
            m_PendingJob = default;
            m_HasPendingJob = false;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividLightCameraCullState));
        }
    }

    /// <summary>
    /// Manages pooled per-camera VividLightCameraCullState instances and mutation barriers.
    /// </summary>
    internal sealed class VividLightCameraCuller : IDisposable
    {
        private readonly Dictionary<ulong, VividLightCameraCullState> m_CameraStates = new(8);
        private readonly List<VividLightCameraCullState> m_AllStates = new(8);
        private uint m_NextToken = 1u;
        private bool m_IsDisposed;

        public VividLightCameraCullState Schedule(Camera camera, VividLightScene scene, int frameIndex)
        {
            ThrowIfDisposed();
            if (camera == null || scene == null)
                return null;

            ulong key = EntityId.ToULong(camera.GetEntityId());
            VividLightCameraCullState state = GetOrCreateState(key);
            uint token = AllocateToken();
            state.Schedule(camera, scene, frameIndex, token);
            return state;
        }

        public VividLightCameraCullState CompleteOrRebuild(
            Camera camera,
            VividLightScene scene,
            int frameIndex,
            bool uploadGpuIndexBuffers = true)
        {
            ThrowIfDisposed();
            if (camera == null || scene == null)
                return null;

            ulong key = EntityId.ToULong(camera.GetEntityId());
            VividLightCameraCullState state = GetOrCreateState(key);
            if (!state.Matches(key, frameIndex, scene.LocalLightRevision))
            {
                uint token = AllocateToken();
                state.Schedule(camera, scene, frameIndex, token);
            }

            state.Complete(uploadGpuIndexBuffers);
            return state;
        }

        public bool TryGetState(Camera camera, out VividLightCameraCullState state)
        {
            state = null;
            if (m_IsDisposed || camera == null)
                return false;

            return m_CameraStates.TryGetValue(EntityId.ToULong(camera.GetEntityId()), out state);
        }

        // Short-lived views must retire their native arrays and both index buffers with the camera.
        internal void ReleaseCameraState(EntityId cameraId)
        {
            ulong key = EntityId.ToULong(cameraId);
            if (!m_CameraStates.TryGetValue(key, out var state))
                return;

            state.Dispose();
            m_CameraStates.Remove(key);
            m_AllStates.Remove(state);
        }

        /// <summary>
        /// Global mutation barrier: completes and invalidates all active per-camera cull jobs
        /// before VividLightScene modifies any NativeContainer.
        /// </summary>
        public void CompleteAndInvalidateAll()
        {
            if (m_IsDisposed)
                return;

            for (int i = 0; i < m_AllStates.Count; i++)
                m_AllStates[i].CompleteAndInvalidate();
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            for (int i = 0; i < m_AllStates.Count; i++)
                m_AllStates[i].Dispose();
            m_AllStates.Clear();
            m_CameraStates.Clear();
        }

        private VividLightCameraCullState GetOrCreateState(ulong cameraKey)
        {
            if (m_CameraStates.TryGetValue(cameraKey, out VividLightCameraCullState existing))
                return existing;

            var created = new VividLightCameraCullState();
            m_CameraStates.Add(cameraKey, created);
            m_AllStates.Add(created);
            return created;
        }

        private uint AllocateToken()
        {
            uint token = m_NextToken++;
            if (m_NextToken == 0u)
                m_NextToken = 1u;
            return token;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividLightCameraCuller));
        }
    }
}
