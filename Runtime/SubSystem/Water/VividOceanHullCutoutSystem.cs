using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC GPU StructuredBuffer manager for WaveWorks P2 3D Open-Deck Hull Water Exclusion.
    /// Publishes <c>_VividOceanHullCutouts</c>, <c>_VividOceanHullCutoutParams</c>, and global keyword
    /// <c>VIVID_OCEAN_HULL_CUTOUT</c> consumed by <c>Ocean.shader</c> (Pass 1 &amp; Pass 2) and
    /// <c>OceanUnderwater.shader</c>. Zero RenderGraph / .vrdg changes and 0 ms cost when inactive.
    /// </summary>
    public static class VividOceanHullCutoutSystem
    {
        public const int MaxCutouts = 16;
        private const string CutoutKeywordName = "VIVID_OCEAN_HULL_CUTOUT";

        [StructLayout(LayoutKind.Sequential)]
        public struct OceanHullCutoutGpuData
        {
            public Vector4 WorldToLocalRow0;
            public Vector4 WorldToLocalRow1;
            public Vector4 WorldToLocalRow2;
            public Vector4 BoundsCenterAndRadiusSq;
            public Vector4 LocalCenterAndFloodY;
            public Vector4 HalfExtents;
            public Vector4 ShapeParams;
        }

        private static readonly int HullCutoutsBufferId = Shader.PropertyToID("_VividOceanHullCutouts");
        private static readonly int HullCutoutParamsId = Shader.PropertyToID("_VividOceanHullCutoutParams");

        private static readonly List<VividOceanHullCutout> s_Cutouts = new(MaxCutouts);
        private static readonly OceanHullCutoutGpuData[] s_CpuScratch = new OceanHullCutoutGpuData[MaxCutouts];

        private static GraphicsBuffer s_GpuBuffer;
        private static GlobalKeyword s_Keyword;
        private static bool s_KeywordInitialized;
        private static int s_ActiveCount;

        public static int ActiveCount => s_ActiveCount;
        public static bool HasActiveCutouts => s_ActiveCount > 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Deinitialize();
            s_Cutouts.Clear();
        }

        internal static void Register(VividOceanHullCutout cutout)
        {
            if (cutout != null && !s_Cutouts.Contains(cutout))
                s_Cutouts.Add(cutout);
        }

        internal static void Unregister(VividOceanHullCutout cutout)
        {
            if (cutout != null)
                s_Cutouts.Remove(cutout);
        }

        public static void Deinitialize()
        {
            if (s_GpuBuffer != null)
            {
                s_GpuBuffer.Release();
                s_GpuBuffer = null;
            }
            if (s_KeywordInitialized)
                Shader.DisableKeyword(s_Keyword);
            s_ActiveCount = 0;
        }

        private static void EnsureKeyword()
        {
            if (s_KeywordInitialized)
                return;
            s_Keyword = GlobalKeyword.Create(CutoutKeywordName);
            s_KeywordInitialized = true;
        }

        private static void EnsureBuffer()
        {
            int stride = Marshal.SizeOf<OceanHullCutoutGpuData>();
            if (s_GpuBuffer != null && s_GpuBuffer.IsValid() && s_GpuBuffer.count == MaxCutouts && s_GpuBuffer.stride == stride)
                return;

            s_GpuBuffer?.Release();
            s_GpuBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxCutouts, stride);
        }

        /// <summary>
        /// Zero-GC CPU check used by <see cref="VividOceanUnderwaterSystem"/> to suppress fullscreen
        /// underwater fog/meniscus passes when the active camera stands inside a dry below-waterline cabin.
        /// </summary>
        public static bool IsPointInsideAnyDryHull(Vector3 worldPos)
        {
            for (int i = s_Cutouts.Count - 1; i >= 0; i--)
            {
                VividOceanHullCutout c = s_Cutouts[i];
                if (c == null)
                {
                    s_Cutouts.RemoveAt(i);
                    continue;
                }
                if (c.isActiveAndEnabled && c.ContainsWorldPoint(worldPos))
                    return true;
            }
            return false;
        }

        public static void PrepareForRenderGraph(CommandBuffer preGraphCmd, ContextContainer frameData)
        {
            if (preGraphCmd == null)
                return;

            EnsureKeyword();

            Camera camera = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()?.camera
                : null;
            if (camera != null && camera.cameraType == CameraType.Preview)
                return;

            int count = 0;
            for (int i = s_Cutouts.Count - 1; i >= 0; i--)
            {
                VividOceanHullCutout c = s_Cutouts[i];
                if (c == null)
                {
                    s_Cutouts.RemoveAt(i);
                    continue;
                }
                if (!c.isActiveAndEnabled)
                    continue;

                if (count < MaxCutouts)
                {
                    c.FillGpuData(out s_CpuScratch[count]);
                    count++;
                }
            }

            s_ActiveCount = count;
            if (count == 0)
            {
                preGraphCmd.SetGlobalVector(HullCutoutParamsId, Vector4.zero);
                preGraphCmd.SetKeyword(s_Keyword, false);
                return;
            }

            EnsureBuffer();
            s_GpuBuffer.SetData(s_CpuScratch, 0, 0, count);
            preGraphCmd.SetGlobalBuffer(HullCutoutsBufferId, s_GpuBuffer);
            preGraphCmd.SetGlobalVector(HullCutoutParamsId, new Vector4(count, 0.0f, 0.0f, 0.0f));
            preGraphCmd.SetKeyword(s_Keyword, true);
        }
    }
}
