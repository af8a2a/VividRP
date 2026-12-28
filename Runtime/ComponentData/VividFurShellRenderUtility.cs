using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC <see cref="CommandBuffer"/> / <see cref="RasterCommandBuffer"/> dispatcher for active
    /// <see cref="VividFurShellRenderer"/> components across VividRP RenderGraph passes
    /// (<c>VividPreDepth</c>, <c>VividGBuffer</c>, <c>MotionVectors</c>, <c>VividToonForward</c>, and VSM <c>ShadowCaster</c>).
    /// Eliminates <see cref="Graphics.RenderMeshInstanced"/> scene-queue injection, native culling duplication,
    /// and per-camera <see cref="RenderPipelineManager.beginCameraRendering"/> overhead.
    /// </summary>
    internal static class VividFurShellRenderUtility
    {
        private static readonly Plane[] s_FrustumPlanes = new Plane[6];

        internal static bool HasActiveRenderers => VividFurShellRenderer.ActiveRenderers.Count > 0;

        internal static void DrawPreDepth(RasterCommandBuffer cmd, Camera camera, int frameCount)
        {
            if (cmd == null || camera == null || camera.cameraType == CameraType.Preview)
                return;

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return;

            GeometryUtility.CalculateFrustumPlanes(camera, s_FrustumPlanes);

            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.TryPrepareVisualPass(
                        camera,
                        frameCount,
                        s_FrustumPlanes,
                        VividFurShellRenderer.FurPassSlot.PreDepth,
                        out VividFurShellRenderer.PreparedCommandDraw draw))
                {
                    continue;
                }

                cmd.DrawMeshInstanced(
                    draw.Mesh,
                    draw.SubMeshIndex,
                    draw.Material,
                    draw.PassIndex,
                    draw.Matrices,
                    draw.ShellCount,
                    draw.PropertyBlock);
            }
        }

        internal static void DrawGBuffer(CommandBuffer cmd, Camera camera, int frameCount)
        {
            if (cmd == null || camera == null || camera.cameraType == CameraType.Preview)
                return;

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return;

            GeometryUtility.CalculateFrustumPlanes(camera, s_FrustumPlanes);

            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.TryPrepareVisualPass(
                        camera,
                        frameCount,
                        s_FrustumPlanes,
                        VividFurShellRenderer.FurPassSlot.GBuffer,
                        out VividFurShellRenderer.PreparedCommandDraw draw))
                {
                    continue;
                }

                cmd.DrawMeshInstanced(
                    draw.Mesh,
                    draw.SubMeshIndex,
                    draw.Material,
                    draw.PassIndex,
                    draw.Matrices,
                    draw.ShellCount,
                    draw.PropertyBlock);
            }
        }

        internal static void DrawMotionVectors(RasterCommandBuffer cmd, Camera camera, int frameCount)
        {
            if (cmd == null || camera == null || camera.cameraType == CameraType.Preview)
                return;

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return;

            GeometryUtility.CalculateFrustumPlanes(camera, s_FrustumPlanes);

            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.TryPrepareVisualPass(
                        camera,
                        frameCount,
                        s_FrustumPlanes,
                        VividFurShellRenderer.FurPassSlot.MotionVectors,
                        out VividFurShellRenderer.PreparedCommandDraw draw))
                {
                    continue;
                }

                cmd.DrawMeshInstanced(
                    draw.Mesh,
                    draw.SubMeshIndex,
                    draw.Material,
                    draw.PassIndex,
                    draw.Matrices,
                    draw.ShellCount,
                    draw.PropertyBlock);
            }
        }

        internal static void DrawToonForward(CommandBuffer cmd, Camera camera, int frameCount)
        {
            if (cmd == null || camera == null || camera.cameraType == CameraType.Preview)
                return;

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return;

            GeometryUtility.CalculateFrustumPlanes(camera, s_FrustumPlanes);

            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.TryPrepareVisualPass(
                        camera,
                        frameCount,
                        s_FrustumPlanes,
                        VividFurShellRenderer.FurPassSlot.ToonForward,
                        out VividFurShellRenderer.PreparedCommandDraw draw))
                {
                    continue;
                }

                cmd.DrawMeshInstanced(
                    draw.Mesh,
                    draw.SubMeshIndex,
                    draw.Material,
                    draw.PassIndex,
                    draw.Matrices,
                    draw.ShellCount,
                    draw.PropertyBlock);
            }
        }

        internal static bool HasActiveShadowCasters(int cameraCullingMask, int frameCount, out bool anyMoved)
        {
            anyMoved = false;
            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return false;

            bool found = false;
            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.IsShadowCasterEligible(cameraCullingMask, frameCount, out bool moved))
                    continue;

                found = true;
                if (moved)
                    anyMoved = true;
            }

            return found;
        }

        internal static void TryAccumulateShadowCasterBounds(
            Camera camera,
            int frameCount,
            ref bool hasUnityShadowCasters,
            ref Bounds combinedBounds)
        {
            if (camera == null || camera.cameraType == CameraType.Preview)
                return;

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return;

            int cullingMask = camera.cullingMask;
            Vector3 cameraPosWS = camera.transform.position;

            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.TryPrepareShadowCaster(
                        cullingMask,
                        cameraPosWS,
                        hasLodCamera: true,
                        frameCount,
                        out VividFurShellRenderer.PreparedCommandDraw draw))
                {
                    continue;
                }

                if (!hasUnityShadowCasters)
                {
                    combinedBounds = draw.WorldBounds;
                    hasUnityShadowCasters = true;
                }
                else
                {
                    combinedBounds.Encapsulate(draw.WorldBounds);
                }
            }
        }

        internal static void DrawFallbackShadowCasters(
            CommandBuffer cmd,
            int cameraCullingMask,
            Camera lodCamera,
            int frameCount)
        {
            if (cmd == null)
                return;

            IReadOnlyList<VividFurShellRenderer> renderers = VividFurShellRenderer.ActiveRenderers;
            int count = renderers.Count;
            if (count == 0)
                return;

            bool hasLodCamera = lodCamera != null;
            Vector3 lodCameraPosWS = hasLodCamera ? lodCamera.transform.position : Vector3.zero;

            for (int i = 0; i < count; i++)
            {
                VividFurShellRenderer renderer = renderers[i];
                if (renderer == null)
                    continue;

                if (!renderer.TryPrepareShadowCaster(
                        cameraCullingMask,
                        lodCameraPosWS,
                        hasLodCamera,
                        frameCount,
                        out VividFurShellRenderer.PreparedCommandDraw draw))
                {
                    continue;
                }

                cmd.DrawMeshInstanced(
                    draw.Mesh,
                    draw.SubMeshIndex,
                    draw.Material,
                    draw.PassIndex,
                    draw.Matrices,
                    draw.ShellCount,
                    draw.PropertyBlock);
            }
        }
    }
}
