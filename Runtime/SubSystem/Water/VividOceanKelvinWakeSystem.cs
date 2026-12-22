using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Phase 6: Zero-GC GPU Analytical Long-Range Kelvin Wake &amp; Propeller Wash Subsystem.
    /// Uploads compact curved vessel wake breadcrumb rings (up to 128 nodes = 6 KB VRAM) from active
    /// <see cref="VividOceanBuoyancyBody"/> instances, bounds groups of consecutive wake segments
    /// for vertex and fragment sampling, and publishes the wake data and global keyword
    /// <c>VIVID_OCEAN_KELVIN_WAKE</c> consumed directly by <c>VividOceanSampling.hlsl</c> / <c>Ocean.shader</c>.
    /// </summary>
    public static class VividOceanKelvinWakeSystem
    {
        public const int MaxWakeNodes = 128;
        // Matches the four-segment groups and 32 float4 bounds in VividOceanSampling.hlsl.
        private const int SegmentsPerGroup = 4;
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
        private static readonly int WakeGroupBoundsId = Shader.PropertyToID("_VividOceanWakeGroupBounds");

        private static readonly VividOceanWakeNodeGpuData[] s_NodeScratch = new VividOceanWakeNodeGpuData[MaxWakeNodes];
        private static readonly Vector4[] s_GroupBounds = new Vector4[(MaxWakeNodes - 1 + SegmentsPerGroup - 1) / SegmentsPerGroup];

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

        // A group includes the shared end node. Both the expanding ring and wash capsule
        // have monotonically increasing support in arc length and half beam. Bounding the
        // endpoints also covers every midpoint and closest point, including tight turns.
        private static void BuildGroupBounds(int nodeCount)
        {
            for (int first = 0; first < nodeCount - 1; first += SegmentsPerGroup)
            {
                int last = Mathf.Min(first + SegmentsPerGroup, nodeCount - 1);
                Vector4 start = s_NodeScratch[first].PosAndAge;
                float minX = start.x, maxX = start.x, minZ = start.y, maxZ = start.y;
                float arc = start.w;
                float beam = s_NodeScratch[first].DirAndSpeed.w;
                for (int i = first + 1; i <= last; ++i)
                {
                    ref readonly var node = ref s_NodeScratch[i];
                    Vector4 p = node.PosAndAge;
                    minX = Mathf.Min(minX, p.x);
                    minZ = Mathf.Min(minZ, p.y);
                    maxX = Mathf.Max(maxX, p.x);
                    maxZ = Mathf.Max(maxZ, p.y);
                    arc = Mathf.Max(arc, p.w);
                    beam = Mathf.Max(beam, node.DirAndSpeed.w);
                }

                // Mirror maxR and cutoff in VividSampleOceanKelvinWake, rounded outwards.
                float ring = beam * 0.65f + arc / 3f + (1.12f + arc * 0.046f) * 2.6f;
                float wash = beam * (0.58f + 0.026f * arc) * 2.35f;
                float padding = Mathf.Max(ring, wash) + 0.01f;
                s_GroupBounds[first / SegmentsPerGroup] =
                    new Vector4(minX - padding, minZ - padding, maxX + padding, maxZ + padding);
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

            BuildGroupBounds(totalNodes);
            s_WakeNodeBuffer.SetData(s_NodeScratch, 0, 0, totalNodes);

            preGraphCmd.SetGlobalBuffer(WakeNodesId, s_WakeNodeBuffer);
            preGraphCmd.SetGlobalVectorArray(WakeGroupBoundsId, s_GroupBounds);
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
