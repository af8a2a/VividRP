using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC World-Space Coastal Height &amp; 2D Jump Flooding Algorithm (JFA) Shore Distance Field System.
    /// Captures a cached camera-centered 256 m x 256 m top-down orthographic heightmap of all opaque scene geometry
    /// (MeshRenderers, Terrains, rocks, piers) and runs a 9-step 2D JFA compute pipeline to produce a bilinear
    /// <c>RGBA16F</c> world-space shore field:
    /// <list type="bullet">
    ///   <item><c>R</c>: exact view-independent horizontal distance to nearest shoreline (meters, 0 on land)</item>
    ///   <item><c>G</c>: exact view-independent vertical water depth straight down to seabed (meters)</item>
    ///   <item><c>B, A</c>: smooth 360-degree outward seaward shoreline normal XZ</item>
    /// </list>
    /// Steady-state frames (camera rotating/orbiting or moving within 24 m of window center) incur
    /// 0 draw calls, 0 compute dispatches, and 0 B GC.
    /// </summary>
    public static class VividOceanShoreFieldSystem
    {
        public const int Resolution = 512;
        public const float WorldSizeMeters = 256.0f;
        private const float HalfSizeMeters = WorldSizeMeters * 0.5f;
        private const float TexelSizeMeters = WorldSizeMeters / Resolution;
        private const float SnapStepMeters = 8.0f;
        private const float RecenterThresholdMeters = 24.0f;
        private const float TopOffsetMeters = 64.0f;
        private const float BottomOffsetMeters = 48.0f;
        private const int MaxVesselExclusions = 8;

        private const string ShoreFieldKeywordName = "VIVID_OCEAN_SHORE_FIELD";

        private static readonly int ShoreFieldMapId = Shader.PropertyToID("_VividOceanShoreFieldMap");
        private static readonly int ShoreFieldParamsId = Shader.PropertyToID("_VividOceanShoreFieldParams");
        private static readonly int ShoreCaptureBoundsId = Shader.PropertyToID("_ShoreCaptureBounds");
        private static readonly int ShoreCaptureDepthRangeId = Shader.PropertyToID("_ShoreCaptureDepthRange");

        private static readonly int ShoreHeightTexId = Shader.PropertyToID("_ShoreHeightTex");
        private static readonly int ShoreJfaReadId = Shader.PropertyToID("_ShoreJfaRead");
        private static readonly int ShoreJfaWriteId = Shader.PropertyToID("_ShoreJfaWrite");
        private static readonly int ShoreFieldOutId = Shader.PropertyToID("_ShoreFieldOut");
        private static readonly int ShoreFieldGridId = Shader.PropertyToID("_ShoreFieldGrid");
        private static readonly int ShoreFieldOriginAndStepId = Shader.PropertyToID("_ShoreFieldOriginAndStep");
        private static readonly int ShoreExclusionCenterFwdId = Shader.PropertyToID("_ShoreExclusionCenterFwd");
        private static readonly int ShoreExclusionExtentsId = Shader.PropertyToID("_ShoreExclusionExtents");

        private static readonly ProfilingSampler s_CaptureSampler = new("Ocean.ShoreFieldCaptureAndJFA");

        private static readonly ShaderTagId[] s_CaptureShaderTags =
        {
            new("VividPreDepth"),
            new("VividGBuffer"),
            new("VividForward"),
            new("SRPDefaultUnlit"),
            new("UniversalForward"),
        };

        private static readonly Vector4[] s_ExclusionCenterFwd = new Vector4[MaxVesselExclusions];
        private static readonly Vector4[] s_ExclusionExtents = new Vector4[MaxVesselExclusions];

        private static Shader s_HeightCaptureShader;
        private static Material s_HeightCaptureMaterial;
        private static ComputeShader s_JfaCompute;
        private static int s_SeedKernel = -1;
        private static int s_StepKernel = -1;
        private static int s_FinalizeKernel = -1;

        private static GameObject s_OrthoCameraGo;
        private static Camera s_OrthoCamera;

        private static RenderTexture s_HeightRT;
        private static RenderTexture s_DepthRT;
        private static RenderTexture s_JfaPingRT;
        private static RenderTexture s_JfaPongRT;
        private static RenderTexture s_ShoreFieldRT;
        private static RTHandle s_ShoreFieldRTH;

        private static GlobalKeyword s_ShoreFieldKeyword;
        private static bool s_KeywordInitialized;

        private static bool s_HasValidCapture;
        private static bool s_IsActiveThisFrame;
        private static Vector2 s_CachedCenterXZ;
        private static float s_CachedSeaLevelY;
        private static ulong s_CachedSceneHandle;
        private static int s_CaptureCount;

        public static bool IsReady =>
            s_HeightCaptureMaterial != null
            && s_JfaCompute != null
            && s_SeedKernel >= 0
            && s_StepKernel >= 0
            && s_FinalizeKernel >= 0;

        public static bool IsActive => s_IsActiveThisFrame && s_HasValidCapture && s_ShoreFieldRT != null;
        public static Vector2 CachedOriginMinXZ => new(s_CachedCenterXZ.x - HalfSizeMeters, s_CachedCenterXZ.y - HalfSizeMeters);
        public static int TotalCaptureCount => s_CaptureCount;
        internal static RenderTexture ShoreFieldTexture => s_ShoreFieldRT;
        internal static RTHandle ShoreFieldRTHandle => s_ShoreFieldRTH;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        /// <summary>
        /// Forces the cached world-space coastal shore field to re-capture on the next rendered frame.
        /// Call after procedurally rebuilding terrain, islands, or static coastal geometry in Editor scripts.
        /// </summary>
        public static void Invalidate()
        {
            s_HasValidCapture = false;
        }

        public static void Initialize()
        {
            if (!s_KeywordInitialized)
            {
                s_ShoreFieldKeyword = GlobalKeyword.Create(ShoreFieldKeywordName);
                s_KeywordInitialized = true;
            }

            if (s_HeightCaptureShader == null)
                s_HeightCaptureShader = VividOceanResources.ResolveOceanShoreHeightCaptureShader();

            if (s_HeightCaptureMaterial == null && s_HeightCaptureShader != null && s_HeightCaptureShader.isSupported)
                s_HeightCaptureMaterial = CoreUtils.CreateEngineMaterial(s_HeightCaptureShader);

            if (s_JfaCompute == null)
            {
                s_JfaCompute = VividOceanResources.ResolveOceanShoreFieldJfaCompute();
                if (s_JfaCompute != null)
                {
                    s_SeedKernel = s_JfaCompute.HasKernel("SeedShoreJfaCS") ? s_JfaCompute.FindKernel("SeedShoreJfaCS") : -1;
                    s_StepKernel = s_JfaCompute.HasKernel("StepShoreJfaCS") ? s_JfaCompute.FindKernel("StepShoreJfaCS") : -1;
                    s_FinalizeKernel = s_JfaCompute.HasKernel("FinalizeShoreJfaCS") ? s_JfaCompute.FindKernel("FinalizeShoreJfaCS") : -1;
                }
            }
        }

        public static void Deinitialize()
        {
            if (s_ShoreFieldRTH != null)
            {
                s_ShoreFieldRTH.Release();
                s_ShoreFieldRTH = null;
            }
            ReleaseRT(ref s_HeightRT);
            ReleaseRT(ref s_DepthRT);
            ReleaseRT(ref s_JfaPingRT);
            ReleaseRT(ref s_JfaPongRT);
            ReleaseRT(ref s_ShoreFieldRT);

            if (s_HeightCaptureMaterial != null)
            {
                CoreUtils.Destroy(s_HeightCaptureMaterial);
                s_HeightCaptureMaterial = null;
            }
            if (s_OrthoCameraGo != null)
            {
                CoreUtils.Destroy(s_OrthoCameraGo);
                s_OrthoCameraGo = null;
                s_OrthoCamera = null;
            }

            s_HeightCaptureShader = null;
            s_JfaCompute = null;
            s_SeedKernel = -1;
            s_StepKernel = -1;
            s_FinalizeKernel = -1;
            s_HasValidCapture = false;
            s_IsActiveThisFrame = false;
            s_CachedSceneHandle = 0UL;
            s_CaptureCount = 0;
        }

        internal static void PrepareForRenderGraph(
            ScriptableRenderContext context,
            CommandBuffer cmd,
            ContextContainer frameData)
        {
            s_IsActiveThisFrame = false;
            if (cmd == null || frameData == null)
                return;

            Initialize();

            VividOceanSpectrumSettings settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null || !settings.isActiveAndEnabled || !IsReady || !SystemInfo.supportsComputeShaders)
            {
                cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                return;
            }

            VividCameraData cameraData = frameData.Contains<VividCameraData>() ? frameData.Get<VividCameraData>() : null;
            Camera camera = cameraData?.camera;
            if (camera == null || camera.cameraType == CameraType.Preview || camera.cameraType == CameraType.Reflection)
            {
                if (s_HasValidCapture && s_ShoreFieldRT != null)
                    BindGlobals(cmd);
                else
                    cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                return;
            }

            EnsureResources();
            if (s_ShoreFieldRT == null || s_OrthoCamera == null)
            {
                cmd.SetKeyword(in s_ShoreFieldKeyword, false);
                return;
            }

            Vector3 camPos = camera.transform.position;
            float seaLevelY = settings.seaLevelY;
            ulong sceneHandle = camera.scene.handle.GetRawData();

            bool needsRecapture = !s_HasValidCapture
                || sceneHandle != s_CachedSceneHandle
                || Mathf.Abs(seaLevelY - s_CachedSeaLevelY) > 0.05f
                || Mathf.Abs(camPos.x - s_CachedCenterXZ.x) > RecenterThresholdMeters
                || Mathf.Abs(camPos.z - s_CachedCenterXZ.y) > RecenterThresholdMeters;

            if (needsRecapture)
            {
                float snappedX = Mathf.Round(camPos.x / SnapStepMeters) * SnapStepMeters;
                float snappedZ = Mathf.Round(camPos.z / SnapStepMeters) * SnapStepMeters;

                if (CaptureAndComputeShoreField(context, cmd, camera, snappedX, snappedZ, seaLevelY))
                {
                    s_CachedCenterXZ = new Vector2(snappedX, snappedZ);
                    s_CachedSeaLevelY = seaLevelY;
                    s_CachedSceneHandle = sceneHandle;
                    s_HasValidCapture = true;
                    s_CaptureCount++;
                }
            }

            if (s_HasValidCapture)
            {
                s_IsActiveThisFrame = true;
                BindGlobals(cmd);
            }
            else
            {
                cmd.SetKeyword(in s_ShoreFieldKeyword, false);
            }
        }

        private static bool CaptureAndComputeShoreField(
            ScriptableRenderContext context,
            CommandBuffer cmd,
            Camera activeCamera,
            float centerX,
            float centerZ,
            float seaLevelY)
        {
            float topY = seaLevelY + TopOffsetMeters;
            float spanY = TopOffsetMeters + BottomOffsetMeters;

            s_OrthoCamera.scene = activeCamera.scene;
            s_OrthoCamera.cullingMask = activeCamera.cullingMask;
            s_OrthoCamera.orthographic = true;
            s_OrthoCamera.orthographicSize = HalfSizeMeters;
            s_OrthoCamera.aspect = 1.0f;
            s_OrthoCamera.nearClipPlane = 0.5f;
            s_OrthoCamera.farClipPlane = spanY;
            s_OrthoCamera.ResetProjectionMatrix();

            Transform t = s_OrthoCamera.transform;
            t.position = new Vector3(centerX, topY, centerZ);
            t.rotation = Quaternion.Euler(90.0f, 0.0f, 0.0f);

            if (!s_OrthoCamera.TryGetCullingParameters(out ScriptableCullingParameters cullParams))
                return false;

            cullParams.isOrthographic = true;
            CullingResults cullResults = context.Cull(ref cullParams);

            var sortingSettings = new SortingSettings(s_OrthoCamera)
            {
                criteria = SortingCriteria.CommonOpaque
            };
            var drawingSettings = new DrawingSettings(s_CaptureShaderTags[0], sortingSettings)
            {
                overrideMaterial = s_HeightCaptureMaterial,
                overrideMaterialPassIndex = 0,
                enableInstancing = true,
                perObjectData = PerObjectData.None
            };
            for (int i = 1; i < s_CaptureShaderTags.Length; i++)
                drawingSettings.SetShaderPassName(i, s_CaptureShaderTags[i]);

            var filteringSettings = new FilteringSettings(RenderQueueRange.opaque, activeCamera.cullingMask);
            var rlParams = new RendererListParams(cullResults, drawingSettings, filteringSettings);
            RendererList rendererList = context.CreateRendererList(ref rlParams);

            // Collect active moving vessel exclusion OBBs so cruising ships never leave frozen ghost islands in the cached shore map
            int exclusionCount = CollectVesselExclusions();

            float originMinX = centerX - HalfSizeMeters;
            float originMinZ = centerZ - HalfSizeMeters;
            int groups = (Resolution + 7) / 8;

            using (new ProfilingScope(cmd, s_CaptureSampler))
            {
                // 1. Render top-down orthographic world-Y heightmap via explicit world->clip bounds (never alters unity_MatrixVP)
                cmd.SetGlobalVector(ShoreCaptureBoundsId, new Vector4(centerX, centerZ, 1.0f / HalfSizeMeters, topY));
                cmd.SetGlobalVector(ShoreCaptureDepthRangeId, new Vector4(topY, 1.0f / spanY, 0.0f, 0.0f));
                cmd.SetRenderTarget(s_HeightRT, s_DepthRT);
                cmd.ClearRenderTarget(true, true, new Color(-100.0f, 0.0f, 0.0f, 1.0f));
                cmd.DrawRendererList(rendererList);

                // 2. Seed 2D Jump Flooding Algorithm (JFA) land mask & exclude dynamic vessels
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldGridId, new Vector4(Resolution, seaLevelY, WorldSizeMeters, TexelSizeMeters));
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, 1.0f, exclusionCount));
                if (exclusionCount > 0)
                {
                    cmd.SetComputeVectorArrayParam(s_JfaCompute, ShoreExclusionCenterFwdId, s_ExclusionCenterFwd);
                    cmd.SetComputeVectorArrayParam(s_JfaCompute, ShoreExclusionExtentsId, s_ExclusionExtents);
                }

                cmd.SetComputeTextureParam(s_JfaCompute, s_SeedKernel, ShoreHeightTexId, s_HeightRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_SeedKernel, ShoreJfaWriteId, s_JfaPingRT);
                cmd.DispatchCompute(s_JfaCompute, s_SeedKernel, groups, groups, 1);

                // 3. 9-step Jump Flooding (256 -> 128 -> 64 -> 32 -> 16 -> 8 -> 4 -> 2 -> 1)
                RenderTexture readRT = s_JfaPingRT;
                RenderTexture writeRT = s_JfaPongRT;
                for (int step = Resolution >> 1; step >= 1; step >>= 1)
                {
                    cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, step, exclusionCount));
                    cmd.SetComputeTextureParam(s_JfaCompute, s_StepKernel, ShoreJfaReadId, readRT);
                    cmd.SetComputeTextureParam(s_JfaCompute, s_StepKernel, ShoreJfaWriteId, writeRT);
                    cmd.DispatchCompute(s_JfaCompute, s_StepKernel, groups, groups, 1);

                    RenderTexture tmp = readRT;
                    readRT = writeRT;
                    writeRT = tmp;
                }

                // 4. Finalize bilinear RGBA16F (shoreDistMeters, trueDepthMeters, shoreNormalX, shoreNormalZ)
                cmd.SetComputeVectorParam(s_JfaCompute, ShoreFieldOriginAndStepId, new Vector4(originMinX, originMinZ, 1.0f, exclusionCount));
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreHeightTexId, s_HeightRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreJfaReadId, readRT);
                cmd.SetComputeTextureParam(s_JfaCompute, s_FinalizeKernel, ShoreFieldOutId, s_ShoreFieldRT);
                cmd.DispatchCompute(s_JfaCompute, s_FinalizeKernel, groups, groups, 1);
            }

            return true;
        }

        private static int CollectVesselExclusions()
        {
            var bodies = VividOceanBuoyancyBody.ActiveBodies;
            int count = 0;
            for (int i = 0; i < bodies.Count && count < MaxVesselExclusions; i++)
            {
                VividOceanBuoyancyBody body = bodies[i];
                if (body == null || !body.isActiveAndEnabled)
                    continue;

                Vector3 pos = body.transform.position;
                Vector3 fwd = body.transform.forward;
                fwd.y = 0.0f;
                float lenSq = fwd.x * fwd.x + fwd.z * fwd.z;
                if (lenSq > 1e-4f)
                {
                    float inv = 1.0f / Mathf.Sqrt(lenSq);
                    fwd.x *= inv;
                    fwd.z *= inv;
                }
                else
                {
                    fwd.x = 0.0f;
                    fwd.z = 1.0f;
                }

                // Pad hull footprint slightly (+1.6m) so masts, decks, and bow overhangs are completely excluded
                float halfW = Mathf.Max(body.pontoonHalfBeam, 1.0f) + 1.6f;
                float halfL = Mathf.Max(body.pontoonHalfLength, 2.0f) + 2.2f;
                s_ExclusionCenterFwd[count] = new Vector4(pos.x, pos.z, fwd.x, fwd.z);
                s_ExclusionExtents[count] = new Vector4(halfW, halfL, 0.0f, 0.0f);
                count++;
            }
            return count;
        }

        private static void BindGlobals(CommandBuffer cmd)
        {
            float originMinX = s_CachedCenterXZ.x - HalfSizeMeters;
            float originMinZ = s_CachedCenterXZ.y - HalfSizeMeters;
            cmd.SetGlobalTexture(ShoreFieldMapId, s_ShoreFieldRT);
            cmd.SetGlobalVector(ShoreFieldParamsId, new Vector4(originMinX, originMinZ, 1.0f / WorldSizeMeters, WorldSizeMeters));
            cmd.SetKeyword(in s_ShoreFieldKeyword, true);
        }

        private static void EnsureResources()
        {
            if (s_OrthoCameraGo == null || s_OrthoCamera == null)
            {
                s_OrthoCameraGo = new GameObject("VividOceanShoreFieldCamera")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_OrthoCamera = s_OrthoCameraGo.AddComponent<Camera>();
                s_OrthoCamera.enabled = false;
                s_OrthoCamera.clearFlags = CameraClearFlags.Nothing;
                s_OrthoCamera.orthographic = true;
                s_OrthoCamera.allowHDR = false;
                s_OrthoCamera.allowMSAA = false;
            }

            if (s_HeightRT == null || !s_HeightRT.IsCreated())
            {
                s_HeightRT = CreateRT("VividOceanShoreHeight", GraphicsFormat.R32_SFloat, DepthBits.None, false, FilterMode.Point);
            }
            if (s_DepthRT == null || !s_DepthRT.IsCreated())
            {
                s_DepthRT = new RenderTexture(Resolution, Resolution, 24, RenderTextureFormat.Depth)
                {
                    name = "VividOceanShoreDepth",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                s_DepthRT.Create();
            }
            if (s_JfaPingRT == null || !s_JfaPingRT.IsCreated())
            {
                s_JfaPingRT = CreateRT("VividOceanShoreJfaPing", GraphicsFormat.R32G32_SFloat, DepthBits.None, true, FilterMode.Point);
            }
            if (s_JfaPongRT == null || !s_JfaPongRT.IsCreated())
            {
                s_JfaPongRT = CreateRT("VividOceanShoreJfaPong", GraphicsFormat.R32G32_SFloat, DepthBits.None, true, FilterMode.Point);
            }
            if (s_ShoreFieldRT == null || !s_ShoreFieldRT.IsCreated())
            {
                if (s_ShoreFieldRTH != null)
                {
                    s_ShoreFieldRTH.Release();
                    s_ShoreFieldRTH = null;
                }
                s_ShoreFieldRT = CreateRT("VividOceanShoreField", GraphicsFormat.R16G16B16A16_SFloat, DepthBits.None, true, FilterMode.Bilinear);
            }
            if (s_ShoreFieldRTH == null && s_ShoreFieldRT != null)
            {
                s_ShoreFieldRTH = RTHandles.Alloc(s_ShoreFieldRT);
            }
        }

        private static RenderTexture CreateRT(
            string name,
            GraphicsFormat format,
            DepthBits depthBits,
            bool randomWrite,
            FilterMode filterMode)
        {
            var desc = new RenderTextureDescriptor(Resolution, Resolution, format, (int)depthBits)
            {
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
                enableRandomWrite = randomWrite,
                sRGB = false
            };
            var rt = new RenderTexture(desc)
            {
                name = name,
                filterMode = filterMode,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        private static void ReleaseRT(ref RenderTexture rt)
        {
            if (rt == null)
                return;
            rt.Release();
            CoreUtils.Destroy(rt);
            rt = null;
        }
    }
}
