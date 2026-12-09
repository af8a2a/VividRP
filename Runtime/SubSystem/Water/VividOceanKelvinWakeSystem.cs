using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Phase 6: Zero-GC GPU Analytical Long-Range Kelvin Wake &amp; Propeller Wash Subsystem.
    /// Uploads compact curved vessel wake breadcrumb rings (up to 128 nodes = 6 KB VRAM) from active
    /// <see cref="VividOceanBuoyancyBody"/> instances, computes a tight world XZ AABB for O(1) shader
    /// early-out across 95%+ of ocean pixels, and publishes <c>_VividOceanWakeNodes</c>,
    /// <c>_VividOceanWakeParams</c>, <c>_VividOceanWakeBounds</c>, and global keyword
    /// <c>VIVID_OCEAN_KELVIN_WAKE</c> consumed directly by <c>VividOceanSampling.hlsl</c> / <c>Ocean.shader</c>.
    /// </summary>
    public static class VividOceanKelvinWakeSystem
    {
        public const int MaxWakeNodes = 128;
        private const float BoundsPaddingMeters = 42.0f;
        private const string KelvinWakeKeywordName = "VIVID_OCEAN_KELVIN_WAKE";

        // 48 bytes (3 x float4) - byte-identical mirror of VividOceanWakeNodeData in VividOceanSampling.hlsl
        [StructLayout(LayoutKind.Sequential)]
        internal struct VividOceanWakeNodeGpuData
        {
            public Vector4 PosAndAge;      // (worldX, worldZ, ageSeconds, arcLengthMeters)
            public Vector4 DirAndSpeed;    // (fwdX, fwdZ, speedMps, hullHalfBeam)
            public Vector4 StrengthParams; // (kelvinStrength, propWashStrength, maxAgeSeconds, vesselId)

            public const int Stride = 48;
        }

        private static readonly int WakeNodesId = Shader.PropertyToID("_VividOceanWakeNodes");
        private static readonly int WakeParamsId = Shader.PropertyToID("_VividOceanWakeParams");
        private static readonly int WakeBoundsId = Shader.PropertyToID("_VividOceanWakeBounds");

        private static readonly VividOceanWakeNodeGpuData[] s_NodeScratch = new VividOceanWakeNodeGpuData[MaxWakeNodes];

        private static GraphicsBuffer s_WakeNodeBuffer;
        private static GlobalKeyword s_KelvinKeyword;
        private static bool s_KeywordInitialized;
        private static bool s_IsActiveThisFrame;
        private static int s_ActiveNodeCount;

        public static bool IsActive => s_IsActiveThisFrame && s_ActiveNodeCount >= 2;
        public static int ActiveNodeCount => s_ActiveNodeCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
        }

        public static void Deinitialize()
        {
            if (s_WakeNodeBuffer != null)
            {
                s_WakeNodeBuffer.Release();
                s_WakeNodeBuffer = null;
            }

            if (s_KeywordInitialized)
                Shader.DisableKeyword(s_KelvinKeyword);

            s_IsActiveThisFrame = false;
            s_ActiveNodeCount = 0;
        }

        private static void EnsureResources()
        {
            if (!s_KeywordInitialized)
            {
                s_KelvinKeyword = GlobalKeyword.Create(KelvinWakeKeywordName);
                s_KeywordInitialized = true;
            }

            if (s_WakeNodeBuffer == null || !s_WakeNodeBuffer.IsValid())
            {
                s_WakeNodeBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    MaxWakeNodes,
                    VividOceanWakeNodeGpuData.Stride);
                s_WakeNodeBuffer.SetData(s_NodeScratch);
            }
        }

        /// <summary>
        /// Zero-GC pre-graph upload of active vessel curved wake trails and AABB bounds.
        /// </summary>
        public static void PrepareForRenderGraph(CommandBuffer preGraphCmd, ContextContainer frameData)
        {
            s_IsActiveThisFrame = false;
            s_ActiveNodeCount = 0;

            if (preGraphCmd == null)
                return;

            EnsureResources();

            Camera camera = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera != null && camera.cameraType == CameraType.Preview)
                return;

            VividOceanSpectrumSettings settings = VividOceanSceneRegistry.SelectPrimary();
            if (settings == null || !settings.enableKelvinWake || settings.kelvinWakeGlobalScale <= 1e-4f)
            {
                DisableKeyword(preGraphCmd);
                return;
            }

            var bodies = VividOceanBuoyancyBody.ActiveBodies;
            if (bodies.Count == 0)
            {
                DisableKeyword(preGraphCmd);
                return;
            }

            int totalNodes = 0;
            float minX = float.MaxValue;
            float minZ = float.MaxValue;
            float maxX = float.MinValue;
            float maxZ = float.MinValue;

            for (int b = 0; b < bodies.Count && totalNodes < MaxWakeNodes; b++)
            {
                VividOceanBuoyancyBody body = bodies[b];
                if (body == null || !body.isActiveAndEnabled || !body.enableKelvinWakeTrail)
                    continue;

                int added = body.CopyWakeNodesToScratch(
                    s_NodeScratch,
                    totalNodes,
                    MaxWakeNodes - totalNodes,
                    vesselIndex: b + 1,
                    ref minX,
                    ref minZ,
                    ref maxX,
                    ref maxZ);
                totalNodes += added;
            }

            if (totalNodes < 2)
            {
                DisableKeyword(preGraphCmd);
                return;
            }

            s_WakeNodeBuffer.SetData(s_NodeScratch, 0, 0, totalNodes);

            preGraphCmd.SetGlobalBuffer(WakeNodesId, s_WakeNodeBuffer);
            preGraphCmd.SetGlobalVector(WakeParamsId, new Vector4(
                totalNodes,
                Mathf.Max(settings.kelvinWakeGlobalScale, 0.0f),
                Mathf.Max(settings.propWashGlobalScale, 0.0f),
                VividOceanSystem.SimTime));
            preGraphCmd.SetGlobalVector(WakeBoundsId, new Vector4(
                minX - BoundsPaddingMeters,
                minZ - BoundsPaddingMeters,
                maxX + BoundsPaddingMeters,
                maxZ + BoundsPaddingMeters));
            preGraphCmd.SetKeyword(s_KelvinKeyword, true);

            s_ActiveNodeCount = totalNodes;
            s_IsActiveThisFrame = true;
        }

        private static void DisableKeyword(CommandBuffer cmd)
        {
            if (s_KeywordInitialized)
                cmd.SetKeyword(s_KelvinKeyword, false);
            cmd.SetGlobalVector(WakeParamsId, Vector4.zero);
        }
    }
}
