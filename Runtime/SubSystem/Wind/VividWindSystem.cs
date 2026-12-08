using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Runtime
{
    /// <summary>
    /// Owns and dispatches VividRP's world-scale 2-tier Wind Field system:
    /// L0 Analytic Wind (Global Wind + Travelling Gusts + Turbulence + Local Wind Zones) and
    /// L1 Camera-Centered 2-Cascade 3D Dynamic Velocity Clipmap (with GlobalSDF obstacle deflection).
    /// Publishes global shader bindings (<c>VividWindCB</c>, <c>_VividLocalWindZones</c>,
    /// <c>_VividWindClipmapNear</c>, <c>_VividWindClipmapFar</c>) consumed by FluidSmoke, GPU Particles,
    /// and future Foliage/Hair. Zero managed heap allocations after warmup.
    /// </summary>
    public static class VividWindSystem
    {
        public const int MaxLocalZones = 32;
        public static readonly Vector3Int ClipmapResolution = new Vector3Int(64, 32, 64);

        private const int GroupSize = 4;
        private const float MaxFrameDeltaSeconds = 0.1f;

        private static readonly ProfilingSampler s_WindSimSampler = new("WindField.UpdateClipmaps");

        // Shader property IDs
        private static readonly int WindCBId = Shader.PropertyToID("VividWindCB");
        private static readonly int LocalWindZonesId = Shader.PropertyToID("_VividLocalWindZones");
        private static readonly int WindClipmapNearId = Shader.PropertyToID("_VividWindClipmapNear");
        private static readonly int WindClipmapFarId = Shader.PropertyToID("_VividWindClipmapFar");
        private static readonly int WindPrevCascadeId = Shader.PropertyToID("_WindPrevCascade");
        private static readonly int RwWindCascadeId = Shader.PropertyToID("_RWWindCascade");

        // GlobalSDF IDs
        private static readonly int GlobalSdfMipId = Shader.PropertyToID("_GlobalSdfMip");
        private static readonly int GlobalSdfUseMipTraceId = Shader.PropertyToID("_GlobalSdfUseMipTrace");
        private static readonly int GlobalSdfNearId = Shader.PropertyToID("_GlobalSdfNear");
        private static readonly int GlobalSdfMiddleId = Shader.PropertyToID("_GlobalSdfMiddle");
        private static readonly int GlobalSdfFarId = Shader.PropertyToID("_GlobalSdfFar");
        private static readonly int GlobalSdfPagesId = Shader.PropertyToID("_GlobalSdfPages");
        private static readonly int GlobalSdfLevelsId = Shader.PropertyToID("_GlobalSdfLevels");
        private static readonly int GlobalSdfScrollId = Shader.PropertyToID("_GlobalSdfScroll");

        private static readonly List<VividLocalWindZone> s_ZoneScratch = new(MaxLocalZones);
        private static readonly VividLocalWindZoneGpuData[] s_ZoneGpuScratch = new VividLocalWindZoneGpuData[MaxLocalZones];
        private static readonly Vector4[] s_FallbackSdfLevels =
        {
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f),
            new Vector4(1e6f, 1e6f, 1e6f, 1.0f)
        };
        private static readonly Vector4[] s_FallbackSdfScroll = new Vector4[VividGlobalSdfClipmap.LevelCount];
        private static readonly uint[] s_FallbackPages = new uint[1];

        private static ComputeShader s_WindCompute;
        private static int s_UpdateCascadeKernel = -1;

        private static RenderTexture s_NearA;
        private static RenderTexture s_NearB;
        private static RenderTexture s_FarA;
        private static RenderTexture s_FarB;
        private static RTHandle s_NearAHandle;
        private static RTHandle s_NearBHandle;
        private static RTHandle s_FarAHandle;
        private static RTHandle s_FarBHandle;
        private static RTHandle s_FallbackZero3DHandle;
        private static int s_PingPongIndex;
        private static bool s_HasValidHistory;

        private static Vector3 s_NearCenter;
        private static Vector3 s_NearPrevCenter;
        private static Vector3 s_FarCenter;
        private static Vector3 s_FarPrevCenter;

        private static GraphicsBuffer s_LocalZonesBuffer;
        private static GraphicsBuffer s_WindConstantBuffer;
        private static readonly VividWindCB[] s_WindCbUploadScratch = new VividWindCB[1];
        private static GraphicsBuffer s_FallbackGlobalSdfPagesBuffer;
        private static Texture3D s_FallbackZero3D;
        private static Texture3D s_FallbackSdf3D;

        private static bool s_Initialized;
        private static int s_LastSimulatedFrame = -1;
        private static float s_SimTime;
        private static double s_LastRealtimeSeconds = -1.0;
        private static VividWindCB s_LastPublishedCB;

        public static bool IsReady => s_WindCompute != null && s_UpdateCascadeKernel >= 0;
        public static float SimTime => s_SimTime;

        public static RenderTexture CurrentNearClipmap => (s_PingPongIndex & 1) == 0 ? s_NearA : s_NearB;
        public static RenderTexture CurrentFarClipmap => (s_PingPongIndex & 1) == 0 ? s_FarA : s_FarB;
        public static RTHandle ActiveNearClipmapRTHandle
        {
            get
            {
                EnsureSharedResources();
                var h = (s_PingPongIndex & 1) == 0 ? s_NearAHandle : s_NearBHandle;
                return h != null ? h : s_FallbackZero3DHandle;
            }
        }
        public static RTHandle ActiveFarClipmapRTHandle
        {
            get
            {
                EnsureSharedResources();
                var h = (s_PingPongIndex & 1) == 0 ? s_FarAHandle : s_FarBHandle;
                return h != null ? h : s_FallbackZero3DHandle;
            }
        }
        private static RenderTexture NextNearClipmap => (s_PingPongIndex & 1) == 0 ? s_NearB : s_NearA;
        private static RenderTexture NextFarClipmap => (s_PingPongIndex & 1) == 0 ? s_FarB : s_FarA;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Initialize()
        {
            if (s_Initialized && IsReady)
                return;

            s_WindCompute = VividWindResources.ResolveWindFieldSimCompute();
            s_UpdateCascadeKernel = s_WindCompute != null && s_WindCompute.HasKernel("UpdateWindCascadeCS")
                ? s_WindCompute.FindKernel("UpdateWindCascadeCS")
                : -1;

            EnsureSharedResources();
            s_Initialized = true;
        }

        public static void Deinitialize()
        {
            ReleaseRTHandle(ref s_NearAHandle);
            ReleaseRTHandle(ref s_NearBHandle);
            ReleaseRTHandle(ref s_FarAHandle);
            ReleaseRTHandle(ref s_FarBHandle);
            ReleaseRTHandle(ref s_FallbackZero3DHandle);
            DestroyRT(ref s_NearA);
            DestroyRT(ref s_NearB);
            DestroyRT(ref s_FarA);
            DestroyRT(ref s_FarB);

            ReleaseBuffer(ref s_LocalZonesBuffer);
            ReleaseBuffer(ref s_WindConstantBuffer);
            ReleaseBuffer(ref s_FallbackGlobalSdfPagesBuffer);

            if (s_FallbackZero3D != null) { CoreUtils.Destroy(s_FallbackZero3D); s_FallbackZero3D = null; }
            if (s_FallbackSdf3D != null) { CoreUtils.Destroy(s_FallbackSdf3D); s_FallbackSdf3D = null; }

            s_WindCompute = null;
            s_UpdateCascadeKernel = -1;
            s_PingPongIndex = 0;
            s_HasValidHistory = false;
            s_LastSimulatedFrame = -1;
            s_SimTime = 0.0f;
            s_LastRealtimeSeconds = -1.0;
            s_LastPublishedCB = default;
            s_Initialized = false;
        }

        /// <summary>
        /// Prepares wind state for the current frame into <see cref="VividWindFrameData"/> (0 B GC).
        /// </summary>
        public static bool PrepareFrame(ContextContainer frameData)
        {
            if (frameData == null)
                return false;

            var windData = frameData.GetOrCreate<VividWindFrameData>();
            var cameraData = frameData.Contains<VividCameraData>() ? frameData.Get<VividCameraData>() : null;
            var camera = cameraData?.camera;

            var globalWind = VividWindSceneRegistry.ResolveGlobalWind(camera);
            var zoneCount = Mathf.Min(VividWindSceneRegistry.CollectLocalWindZones(camera, s_ZoneScratch), MaxLocalZones);

            windData.globalWind = globalWind;
            windData.hasGlobalWind = globalWind != null;
            windData.hasLocalZones = zoneCount > 0;
            windData.localZoneCount = zoneCount;
            windData.isActive = windData.hasGlobalWind || windData.hasLocalZones;
            windData.simulatedThisFrame = false;
            windData.updatedFrameCount = Time.frameCount;

            if (windData.isActive)
                Initialize();

            return windData.isActive;
        }

        /// <summary>
        /// Publishes safe zero-wind global bindings when no wind components are active in the scene,
        /// preventing unbound SRVs in consumers (<c>FluidSmokeSim.compute</c>, <c>VividGpuParticleSimulate.compute</c>).
        /// </summary>
        public static void BindGlobals(CommandBuffer cmd)
        {
            if (cmd == null)
                return;

            EnsureSharedResources();
            SyncWindConstantBuffer();
            ConstantBuffer.PushGlobal(cmd, s_LastPublishedCB, WindCBId);
            cmd.SetGlobalBuffer(LocalWindZonesId, s_LocalZonesBuffer);
            cmd.SetGlobalTexture(WindClipmapNearId, CurrentNearClipmap != null ? (Texture)CurrentNearClipmap : s_FallbackZero3D);
            cmd.SetGlobalTexture(WindClipmapFarId, CurrentFarClipmap != null ? (Texture)CurrentFarClipmap : s_FallbackZero3D);
        }

        /// <summary>
        /// Explicitly binds wind constant buffer, local wind zones buffer, and 2-cascade 3D clipmaps
        /// onto a consumer <see cref="ComputeShader"/> kernel for D3D12 root-signature safety (even in standalone dispatches).
        /// </summary>
        public static void BindToCompute(CommandBuffer cmd, ComputeShader shader, int kernel)
        {
            if (cmd == null || shader == null || kernel < 0)
                return;

            EnsureSharedResources();
            SyncWindConstantBuffer();
            ConstantBuffer.Push(cmd, s_LastPublishedCB, shader, WindCBId);
            cmd.SetComputeBufferParam(shader, kernel, LocalWindZonesId, s_LocalZonesBuffer);
            cmd.SetComputeTextureParam(shader, kernel, WindClipmapNearId, CurrentNearClipmap != null ? (Texture)CurrentNearClipmap : s_FallbackZero3D);
            cmd.SetComputeTextureParam(shader, kernel, WindClipmapFarId, CurrentFarClipmap != null ? (Texture)CurrentFarClipmap : s_FallbackZero3D);
        }

        /// <summary>
        /// RenderGraph <see cref="ComputeCommandBuffer"/> overload of <see cref="BindToCompute(CommandBuffer, ComputeShader, int)"/>
        /// for async-compute-capable RenderGraph passes (e.g. <c>StrandHairVisibilityPass</c>).
        /// </summary>
        public static void BindToCompute(
            ComputeCommandBuffer cmd,
            ComputeShader shader,
            int kernel,
            TextureHandle nearClipmap,
            TextureHandle farClipmap)
        {
            if (cmd == null || shader == null || kernel < 0)
                return;

            EnsureSharedResources();
            SyncWindConstantBuffer();
            cmd.SetComputeConstantBufferParam(shader, WindCBId, s_WindConstantBuffer, 0, VividWindCB.Stride);
            cmd.SetComputeBufferParam(shader, kernel, LocalWindZonesId, s_LocalZonesBuffer);
            if (nearClipmap.IsValid())
                cmd.SetComputeTextureParam(shader, kernel, WindClipmapNearId, nearClipmap);
            if (farClipmap.IsValid())
                cmd.SetComputeTextureParam(shader, kernel, WindClipmapFarId, farClipmap);
        }

        private static void SyncWindConstantBuffer()
        {
            if (s_WindConstantBuffer == null || !s_WindConstantBuffer.IsValid())
                return;
            s_WindCbUploadScratch[0] = s_LastPublishedCB;
            s_WindConstantBuffer.SetData(s_WindCbUploadScratch);
        }

        private static double GetEditModeClockSeconds()
        {
#if UNITY_EDITOR
            return UnityEditor.EditorApplication.timeSinceStartup;
#else
            return Time.realtimeSinceStartupAsDouble;
#endif
        }

        /// <summary>
        /// Steps the 2-cascade dynamic 3D wind velocity clipmap at most once per world frame and publishes
        /// global wind shader bindings for all downstream consumers.
        /// </summary>
        public static void DispatchSimulation(
            CommandBuffer cmd,
            ContextContainer frameData,
            VividWindFrameData windData,
            float? overrideDeltaTime = null,
            Vector3? overrideAnchorWS = null)
        {
            if (cmd == null)
                return;

            EnsureSharedResources();

            if (windData == null || !windData.isActive)
            {
                s_LastPublishedCB = default;
                BindGlobals(cmd);
                return;
            }

            if (!IsReady)
            {
                Initialize();
                if (!IsReady)
                {
                    BindGlobals(cmd);
                    return;
                }
            }

            int currentFrame = Time.frameCount;
            bool alreadySimulatedThisFrame;
            if (overrideDeltaTime.HasValue)
            {
                alreadySimulatedThisFrame = false;
            }
            else if (Application.isPlaying)
            {
                alreadySimulatedThisFrame = s_LastSimulatedFrame == currentFrame;
            }
            else
            {
                // In Edit Mode Time.frameCount stays 0 across repaints; deduplicate multi-camera renders via monotonic clock.
                double now = GetEditModeClockSeconds();
                double elapsed = now - s_LastRealtimeSeconds;
                alreadySimulatedThisFrame = s_LastRealtimeSeconds >= 0.0 && elapsed >= 0.0 && elapsed < 0.004;
            }

            if (alreadySimulatedThisFrame)
            {
                BindGlobals(cmd);
                windData.simulatedThisFrame = true;
                return;
            }

            // Compute clamped delta time
            float dt;
            if (overrideDeltaTime.HasValue)
            {
                dt = Mathf.Clamp(overrideDeltaTime.Value, 1e-4f, MaxFrameDeltaSeconds);
            }
            else if (Application.isPlaying)
            {
                dt = Mathf.Clamp(Time.deltaTime, 0.0f, MaxFrameDeltaSeconds);
            }
            else
            {
                double now = GetEditModeClockSeconds();
                double elapsed = s_LastRealtimeSeconds < 0.0 ? (1.0 / 60.0) : (now - s_LastRealtimeSeconds);
                dt = elapsed < 0.0
                    ? (1.0f / 60.0f)
                    : Mathf.Clamp((float)elapsed, 1e-4f, MaxFrameDeltaSeconds);
                s_LastRealtimeSeconds = now;
            }

            s_SimTime += dt;

            var cameraData = frameData != null && frameData.Contains<VividCameraData>() ? frameData.Get<VividCameraData>() : null;
            var camera = cameraData?.camera;
            Vector3 anchorWS = overrideAnchorWS ?? (camera != null ? camera.transform.position : Vector3.zero);

            var globalWind = windData.globalWind;
            bool useClipmap = globalWind == null || globalWind.enableDynamicClipmap;
            Vector3 nearExtent = globalWind != null ? globalWind.nearExtentMeters : new Vector3(16.0f, 8.0f, 16.0f);
            Vector3 farExtent = globalWind != null ? globalWind.farExtentMeters : new Vector3(64.0f, 32.0f, 64.0f);

            // Snap cascade centers to integer voxel coordinates to avoid sub-voxel shimmer when camera moves
            Vector3 nearVoxel = new Vector3(
                (2.0f * nearExtent.x) / ClipmapResolution.x,
                (2.0f * nearExtent.y) / ClipmapResolution.y,
                (2.0f * nearExtent.z) / ClipmapResolution.z);
            Vector3 farVoxel = new Vector3(
                (2.0f * farExtent.x) / ClipmapResolution.x,
                (2.0f * farExtent.y) / ClipmapResolution.y,
                (2.0f * farExtent.z) / ClipmapResolution.z);

            Vector3 newNearCenter = SnapToVoxel(anchorWS, nearVoxel);
            Vector3 newFarCenter = SnapToVoxel(anchorWS, farVoxel);

            if (!s_HasValidHistory)
            {
                s_NearPrevCenter = newNearCenter;
                s_FarPrevCenter = newFarCenter;
            }
            else
            {
                s_NearPrevCenter = s_NearCenter;
                s_FarPrevCenter = s_FarCenter;
            }

            s_NearCenter = newNearCenter;
            s_FarCenter = newFarCenter;

            // Upload local wind zones
            int zoneCount = Mathf.Min(VividWindSceneRegistry.CollectLocalWindZones(camera, s_ZoneScratch), MaxLocalZones);
            for (int i = 0; i < zoneCount; i++)
                s_ZoneGpuScratch[i] = s_ZoneScratch[i].PackGpuData(s_SimTime);
            if (zoneCount > 0)
                s_LocalZonesBuffer.SetData(s_ZoneGpuScratch, 0, 0, zoneCount);

            var globalSdf = frameData != null && frameData.Contains<VividGlobalSdfFrameData>()
                ? frameData.Get<VividGlobalSdfFrameData>()
                : null;
            bool hasGlobalSdf = (globalWind == null || globalWind.enableGlobalSdfDeflection) && IsGlobalSdfValid(globalSdf);

            uint flags = 0u;
            if (globalWind != null) flags |= VividWindCB.FlagHasGlobalWind;
            if (useClipmap) flags |= VividWindCB.FlagHasClipmap;
            if (hasGlobalSdf) flags |= VividWindCB.FlagHasGlobalSdf;
            if (s_HasValidHistory) flags |= VividWindCB.FlagHasValidHistory;

            var cb = BuildWindCB(globalWind, nearExtent, farExtent, nearVoxel.x, farVoxel.x, dt, (uint)zoneCount, flags, 0u);

            if (useClipmap)
            {
                EnsureClipmapTextures();

                int gx = CoreUtils.DivRoundUp(ClipmapResolution.x, GroupSize);
                int gy = CoreUtils.DivRoundUp(ClipmapResolution.y, GroupSize);
                int gz = CoreUtils.DivRoundUp(ClipmapResolution.z, GroupSize);

                using (new ProfilingScope(cmd, s_WindSimSampler))
                {
                    // Cascade 0: Near
                    cb._WindCascadeIndex = 0u;
                    ConstantBuffer.Push(cmd, cb, s_WindCompute, WindCBId);
                    BindGlobalSdf(cmd, s_WindCompute, s_UpdateCascadeKernel, hasGlobalSdf ? globalSdf : null);
                    cmd.SetComputeBufferParam(s_WindCompute, s_UpdateCascadeKernel, LocalWindZonesId, s_LocalZonesBuffer);
                    cmd.SetComputeTextureParam(s_WindCompute, s_UpdateCascadeKernel, WindPrevCascadeId, CurrentNearClipmap);
                    cmd.SetComputeTextureParam(s_WindCompute, s_UpdateCascadeKernel, RwWindCascadeId, NextNearClipmap);
                    cmd.DispatchCompute(s_WindCompute, s_UpdateCascadeKernel, gx, gy, gz);

                    // Cascade 1: Far
                    cb._WindCascadeIndex = 1u;
                    ConstantBuffer.Push(cmd, cb, s_WindCompute, WindCBId);
                    BindGlobalSdf(cmd, s_WindCompute, s_UpdateCascadeKernel, hasGlobalSdf ? globalSdf : null);
                    cmd.SetComputeBufferParam(s_WindCompute, s_UpdateCascadeKernel, LocalWindZonesId, s_LocalZonesBuffer);
                    cmd.SetComputeTextureParam(s_WindCompute, s_UpdateCascadeKernel, WindPrevCascadeId, CurrentFarClipmap);
                    cmd.SetComputeTextureParam(s_WindCompute, s_UpdateCascadeKernel, RwWindCascadeId, NextFarClipmap);
                    cmd.DispatchCompute(s_WindCompute, s_UpdateCascadeKernel, gx, gy, gz);
                }

                s_PingPongIndex ^= 1;
                s_HasValidHistory = true;
            }

            cb._WindCascadeIndex = 0u;
            s_LastPublishedCB = cb;
            windData.constantBuffer = cb;
            windData.simulatedThisFrame = true;
            s_LastSimulatedFrame = currentFrame;

            BindGlobals(cmd);
        }

        /// <summary>
        /// CPU-side analytic wind query matching GPU <c>VividEvaluateAnalyticWindWS</c> (for gameplay/CPU particles, 0 B GC).
        /// </summary>
        public static Vector3 SampleAnalyticWindWS(Vector3 worldPos, Camera camera = null)
        {
            var globalWind = VividWindSceneRegistry.ResolveGlobalWind(camera);
            var zoneCount = Mathf.Min(VividWindSceneRegistry.CollectLocalWindZones(camera, s_ZoneScratch), MaxLocalZones);
            if (globalWind == null && zoneCount == 0)
                return Vector3.zero;

            Vector3 wind = Vector3.zero;
            if (globalWind != null)
            {
                var dir = globalWind.WindDirectionWS;
                float gust = 0.0f;
                if (globalWind.gustStrength > 1e-5f)
                {
                    float invScale = 1.0f / Mathf.Max(globalWind.gustSpatialScale, 1.0f);
                    float travelPhase = Vector3.Dot(worldPos, dir) * invScale * 6.2831853f - s_SimTime * globalWind.gustFrequency * 6.2831853f;
                    float crossPhase = Vector3.Dot(worldPos, new Vector3(-dir.z, 0.3f, dir.x)) * invScale * 2.7f;
                    float wave = 0.5f + 0.5f * Mathf.Sin(travelPhase + 0.65f * Mathf.Sin(crossPhase));
                    gust = globalWind.gustStrength * wave;
                }
                wind += dir * (globalWind.windSpeed + gust);
            }

            for (int i = 0; i < zoneCount; i++)
            {
                var z = s_ZoneScratch[i].PackGpuData(s_SimTime);
                var center = new Vector3(z.worldCenterAndMode.x, z.worldCenterAndMode.y, z.worldCenterAndMode.z);
                var rel = worldPos - center;
                var axisX = new Vector3(z.axisXAndRadius.x, z.axisXAndRadius.y, z.axisXAndRadius.z);
                var axisY = new Vector3(z.axisYAndShape.x, z.axisYAndShape.y, z.axisYAndShape.z);
                var axisZ = new Vector3(z.axisZAndFalloff.x, z.axisZAndFalloff.y, z.axisZAndFalloff.z);
                int mode = Mathf.RoundToInt(z.worldCenterAndMode.w);
                int shape = Mathf.RoundToInt(z.axisYAndShape.w);

                float normDist;
                if (shape == (int)VividLocalWindShape.Box)
                {
                    var lp = new Vector3(Vector3.Dot(rel, axisX), Vector3.Dot(rel, axisY), Vector3.Dot(rel, axisZ));
                    normDist = Mathf.Max(
                        Mathf.Abs(lp.x) / Mathf.Max(z.halfExtentsAndStrength.x, 1e-4f),
                        Mathf.Max(
                            Mathf.Abs(lp.y) / Mathf.Max(z.halfExtentsAndStrength.y, 1e-4f),
                            Mathf.Abs(lp.z) / Mathf.Max(z.halfExtentsAndStrength.z, 1e-4f)));
                }
                else
                {
                    normDist = rel.magnitude / Mathf.Max(z.axisXAndRadius.w, 1e-4f);
                }

                if (normDist >= 1.0f)
                    continue;

                float mask = Mathf.Clamp01((1.0f - normDist) / Mathf.Max(z.axisZAndFalloff.w, 0.05f));
                mask = mask * mask * (3.0f - 2.0f * mask);

                float str = z.halfExtentsAndStrength.w;
                if (mode == (int)VividLocalWindMode.Directional)
                {
                    wind += axisZ * (str * mask);
                }
                else if (mode == (int)VividLocalWindMode.Spherical)
                {
                    var d = rel.sqrMagnitude > 1e-8f ? rel.normalized : axisY;
                    wind += d * (str * mask);
                }
                else
                {
                    float axial = Vector3.Dot(rel, axisY);
                    var radialVec = rel - axisY * axial;
                    float radialDist = radialVec.magnitude;
                    var radialDir = radialDist > 1e-4f ? (radialVec / radialDist) : axisX;
                    var tangentDir = Vector3.Cross(axisY, radialDir);
                    float coreRamp = Mathf.Clamp01(radialDist / Mathf.Max(z.axisXAndRadius.w * 0.25f, 0.25f));
                    var v = tangentDir * (str * coreRamp)
                          - radialDir * (z.vortexParams.x * coreRamp)
                          + axisY * z.vortexParams.y;
                    wind += v * mask;
                }
            }

            return wind;
        }

        private static VividWindCB BuildWindCB(
            VividGlobalWind globalWind,
            Vector3 nearExtent,
            Vector3 farExtent,
            float nearVoxelX,
            float farVoxelX,
            float dt,
            uint zoneCount,
            uint flags,
            uint cascadeIndex)
        {
            var dir = globalWind != null ? globalWind.WindDirectionWS : Vector3.right;
            return new VividWindCB
            {
                _WindGlobalDirAndSpeed = new Vector4(dir.x, dir.y, dir.z, globalWind != null ? Mathf.Max(0.0f, globalWind.windSpeed) : 0.0f),
                _WindGustParams = new Vector4(
                    globalWind != null ? Mathf.Max(0.0f, globalWind.gustStrength) : 0.0f,
                    globalWind != null ? Mathf.Max(0.0f, globalWind.gustFrequency) : 0.0f,
                    globalWind != null ? 1.0f / Mathf.Max(1.0f, globalWind.gustSpatialScale) : 0.05f,
                    s_SimTime),
                _WindTurbulenceParams = new Vector4(
                    globalWind != null ? Mathf.Max(0.0f, globalWind.turbulenceStrength) : 0.0f,
                    globalWind != null ? Mathf.Max(0.0f, globalWind.turbulenceFrequency) : 0.0f,
                    globalWind != null ? 1.0f / Mathf.Max(0.5f, globalWind.turbulenceScale) : 0.25f,
                    dt),
                _WindSimParams = new Vector4(
                    globalWind != null ? Mathf.Clamp(globalWind.advectionRate, 0.0f, 2.0f) : 1.0f,
                    globalWind != null ? Mathf.Clamp(globalWind.relaxationRate, 0.25f, 12.0f) : 3.5f,
                    globalWind != null ? Mathf.Max(0.05f, globalWind.obstacleDeflectionMarginMeters) : 0.35f,
                    0.0f),
                _WindNearCenterAndVoxel = new Vector4(s_NearCenter.x, s_NearCenter.y, s_NearCenter.z, nearVoxelX),
                _WindNearExtentAndPad = new Vector4(nearExtent.x, nearExtent.y, nearExtent.z, 0.0f),
                _WindNearPrevCenterAndPad = new Vector4(s_NearPrevCenter.x, s_NearPrevCenter.y, s_NearPrevCenter.z, 0.0f),
                _WindFarCenterAndVoxel = new Vector4(s_FarCenter.x, s_FarCenter.y, s_FarCenter.z, farVoxelX),
                _WindFarExtentAndPad = new Vector4(farExtent.x, farExtent.y, farExtent.z, 0.0f),
                _WindFarPrevCenterAndPad = new Vector4(s_FarPrevCenter.x, s_FarPrevCenter.y, s_FarPrevCenter.z, 0.0f),
                _WindClipmapResolution = new Vector4(ClipmapResolution.x, ClipmapResolution.y, ClipmapResolution.z, 0.0f),
                _WindInvClipmapResolution = new Vector4(1.0f / ClipmapResolution.x, 1.0f / ClipmapResolution.y, 1.0f / ClipmapResolution.z, 0.0f),
                _WindReserved0 = Vector4.zero,
                _WindReserved1 = Vector4.zero,
                _WindLocalZoneCount = zoneCount,
                _WindFlags = flags,
                _WindCascadeIndex = cascadeIndex,
                _WindReservedUint = 0u,
                _WindReserved2 = Vector4.zero
            };
        }

        private static Vector3 SnapToVoxel(Vector3 pos, Vector3 voxel)
        {
            return new Vector3(
                Mathf.Floor(pos.x / Mathf.Max(voxel.x, 1e-4f)) * voxel.x,
                Mathf.Floor(pos.y / Mathf.Max(voxel.y, 1e-4f)) * voxel.y,
                Mathf.Floor(pos.z / Mathf.Max(voxel.z, 1e-4f)) * voxel.z);
        }

        private static bool IsGlobalSdfValid(VividGlobalSdfFrameData globalSdf)
        {
            return globalSdf != null
                && globalSdf.Recorded
                && globalSdf.Outputs != null
                && globalSdf.Outputs.Length >= VividGlobalSdfClipmap.LevelCount
                && globalSdf.Pages != null
                && globalSdf.Pages.innerHandle.IsValid();
        }

        private static void BindGlobalSdf(CommandBuffer cmd, ComputeShader shader, int kernel, VividGlobalSdfFrameData globalSdf)
        {
            if (IsGlobalSdfValid(globalSdf))
            {
                var nearTex = globalSdf.Outputs[0]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                var midTex = globalSdf.Outputs[1]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                var farTex = globalSdf.Outputs[2]?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                var mipTex = globalSdf.Mip?.innerHandle.ResolveTexture() ?? s_FallbackSdf3D;
                GraphicsBuffer pagesBuf = globalSdf.Pages.innerHandle;
                if (pagesBuf == null || !pagesBuf.IsValid())
                    pagesBuf = s_FallbackGlobalSdfPagesBuffer;

                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, nearTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, midTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, farTex);
                cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, mipTex);
                cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, pagesBuf);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, globalSdf.Levels);
                cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, globalSdf.Scroll);
                cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, globalSdf.Mip != null ? 1 : 0);
                return;
            }

            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfNearId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMiddleId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfFarId, s_FallbackSdf3D);
            cmd.SetComputeTextureParam(shader, kernel, GlobalSdfMipId, s_FallbackSdf3D);
            cmd.SetComputeBufferParam(shader, kernel, GlobalSdfPagesId, s_FallbackGlobalSdfPagesBuffer);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfLevelsId, s_FallbackSdfLevels);
            cmd.SetComputeVectorArrayParam(shader, GlobalSdfScrollId, s_FallbackSdfScroll);
            cmd.SetComputeIntParam(shader, GlobalSdfUseMipTraceId, 0);
        }

        private static void EnsureClipmapTextures()
        {
            if (s_NearA != null && s_NearA.IsCreated()
                && s_NearB != null && s_NearB.IsCreated()
                && s_FarA != null && s_FarA.IsCreated()
                && s_FarB != null && s_FarB.IsCreated())
            {
                return;
            }

            ReleaseRTHandle(ref s_NearAHandle);
            ReleaseRTHandle(ref s_NearBHandle);
            ReleaseRTHandle(ref s_FarAHandle);
            ReleaseRTHandle(ref s_FarBHandle);
            DestroyRT(ref s_NearA);
            DestroyRT(ref s_NearB);
            DestroyRT(ref s_FarA);
            DestroyRT(ref s_FarB);

            s_NearA = Create3D(ClipmapResolution, "VividWindClipmapNearA");
            s_NearB = Create3D(ClipmapResolution, "VividWindClipmapNearB");
            s_FarA = Create3D(ClipmapResolution, "VividWindClipmapFarA");
            s_FarB = Create3D(ClipmapResolution, "VividWindClipmapFarB");
            s_NearAHandle = RTHandles.Alloc(s_NearA);
            s_NearBHandle = RTHandles.Alloc(s_NearB);
            s_FarAHandle = RTHandles.Alloc(s_FarA);
            s_FarBHandle = RTHandles.Alloc(s_FarB);
            s_PingPongIndex = 0;
            s_HasValidHistory = false;
        }

        private static void EnsureSharedResources()
        {
            if (s_LocalZonesBuffer == null || !s_LocalZonesBuffer.IsValid())
            {
                ReleaseBuffer(ref s_LocalZonesBuffer);
                s_LocalZonesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxLocalZones, VividLocalWindZoneGpuData.Stride)
                {
                    name = "VividLocalWindZones"
                };
            }

            if (s_WindConstantBuffer == null || !s_WindConstantBuffer.IsValid())
            {
                ReleaseBuffer(ref s_WindConstantBuffer);
                s_WindConstantBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, 1, VividWindCB.Stride)
                {
                    name = "VividWindCBBuffer"
                };
            }

            if (s_FallbackGlobalSdfPagesBuffer == null || !s_FallbackGlobalSdfPagesBuffer.IsValid())
            {
                ReleaseBuffer(ref s_FallbackGlobalSdfPagesBuffer);
                s_FallbackGlobalSdfPagesBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "VividWindFallbackSdfPages"
                };
                s_FallbackGlobalSdfPagesBuffer.SetData(s_FallbackPages);
            }

            if (s_FallbackZero3D == null)
            {
                s_FallbackZero3D = new Texture3D(1, 1, 1, TextureFormat.RGBAHalf, false)
                {
                    name = "VividWindFallbackZero3D",
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackZero3D.SetPixel(0, 0, 0, Color.clear);
                s_FallbackZero3D.Apply(false, true);
                ReleaseRTHandle(ref s_FallbackZero3DHandle);
                s_FallbackZero3DHandle = RTHandles.Alloc(s_FallbackZero3D);
            }
            else if (s_FallbackZero3DHandle == null)
            {
                s_FallbackZero3DHandle = RTHandles.Alloc(s_FallbackZero3D);
            }

            if (s_FallbackSdf3D == null)
            {
                s_FallbackSdf3D = new Texture3D(1, 1, 1, TextureFormat.RHalf, false)
                {
                    name = "VividWindFallbackSdf3D",
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_FallbackSdf3D.SetPixel(0, 0, 0, new Color(8.0f, 0.0f, 0.0f, 0.0f));
                s_FallbackSdf3D.Apply(false, true);
            }
        }

        private static RenderTexture Create3D(Vector3Int size, string name)
        {
            var rt = new RenderTexture(size.x, size.y, 0)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                dimension = TextureDimension.Tex3D,
                volumeDepth = size.z,
                graphicsFormat = GraphicsFormat.R16G16B16A16_SFloat,
                enableRandomWrite = true,
                useMipMap = false,
                autoGenerateMips = false,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }

        private static void ReleaseRTHandle(ref RTHandle handle)
        {
            if (handle != null)
            {
                handle.Release();
                handle = null;
            }
        }

        private static void DestroyRT(ref RenderTexture rt)
        {
            if (rt != null)
            {
                rt.Release();
                CoreUtils.Destroy(rt);
                rt = null;
            }
        }

        private static void ReleaseBuffer(ref GraphicsBuffer buf)
        {
            if (buf != null)
            {
                buf.Release();
                buf = null;
            }
        }
    }
}
