using System;
using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.GPUDriven
{
    internal static class VividGPUDrivenCullingContextUtility
    {
        public const int DefaultForcedMeshLODNodeDepth = VividGPUDrivenDefaults.ForcedMeshLODNodeDepth;
        public const float DefaultMeshLODErrorThreshold = VividGPUDrivenDefaults.MeshLODErrorThreshold;
        private const int NearFrustumPlaneIndex = 4;
        private static readonly Plane[] s_FrustumPlanes = new Plane[6];

        public static void Build(
            this Camera camera,
            VividInstancePassMask passMask,
            out VividGPUCullingContext cullingContext,
            out VividGPULODSelectionContext lodSelectionContext
        )
        {
            if (camera == null)
            {
                throw new ArgumentNullException(nameof(camera));
            }

            Transform cameraTransform = camera.transform;
            Matrix4x4 viewMatrix = camera.worldToCameraMatrix;
            Matrix4x4 cullingProjectionMatrix = camera.projectionMatrix;
            Matrix4x4 lodProjectionMatrix = ResolveNonJitteredProjectionMatrix(camera);
            Vector2 displayPixelSize = ResolveDisplayPixelSize(camera);
            Build(
                viewMatrix,
                cullingProjectionMatrix,
                lodProjectionMatrix,
                cameraTransform.position,
                cameraTransform.right,
                cameraTransform.up,
                displayPixelSize,
                !camera.orthographic,
                passMask,
                Vector4.zero,
                cullAgainstNearPlane: true,
                out cullingContext,
                out lodSelectionContext
            );
        }

        public static void Build(
            Matrix4x4 viewMatrix,
            Matrix4x4 projectionMatrix,
            Vector3 cameraPositionWS,
            Vector3 cameraRightWS,
            Vector3 cameraUpWS,
            Vector2 pixelSize,
            bool isPerspective,
            VividInstancePassMask passMask,
            out VividGPUCullingContext cullingContext,
            out VividGPULODSelectionContext lodSelectionContext
        )
        {
            Build(
                viewMatrix,
                projectionMatrix,
                cameraPositionWS,
                cameraRightWS,
                cameraUpWS,
                pixelSize,
                isPerspective,
                passMask,
                Vector4.zero,
                cullAgainstNearPlane: true,
                out cullingContext,
                out lodSelectionContext
            );
        }

        public static void Build(
            Matrix4x4 viewMatrix,
            Matrix4x4 projectionMatrix,
            Vector3 cameraPositionWS,
            Vector3 cameraRightWS,
            Vector3 cameraUpWS,
            Vector2 pixelSize,
            bool isPerspective,
            VividInstancePassMask passMask,
            Vector4 cullingSphereWS,
            bool cullAgainstNearPlane,
            out VividGPUCullingContext cullingContext,
            out VividGPULODSelectionContext lodSelectionContext
        )
        {
            Build(
                viewMatrix,
                projectionMatrix,
                projectionMatrix,
                cameraPositionWS,
                cameraRightWS,
                cameraUpWS,
                pixelSize,
                isPerspective,
                passMask,
                cullingSphereWS,
                cullAgainstNearPlane,
                out cullingContext,
                out lodSelectionContext);
        }

        public static void Build(
            Matrix4x4 viewMatrix,
            Matrix4x4 cullingProjectionMatrix,
            Matrix4x4 lodProjectionMatrix,
            Vector3 cameraPositionWS,
            Vector3 cameraRightWS,
            Vector3 cameraUpWS,
            Vector2 pixelSize,
            bool isPerspective,
            VividInstancePassMask passMask,
            Vector4 cullingSphereWS,
            bool cullAgainstNearPlane,
            out VividGPUCullingContext cullingContext,
            out VividGPULODSelectionContext lodSelectionContext
        )
        {
            Matrix4x4 gpuCullingProjectionMatrix = GL.GetGPUProjectionMatrix(cullingProjectionMatrix, true);
            Matrix4x4 gpuCullingViewProjectionMatrix = gpuCullingProjectionMatrix * viewMatrix;
            Matrix4x4 cullingViewProjectionMatrix = cullingProjectionMatrix * viewMatrix;
            Matrix4x4 gpuLodViewProjectionMatrix = GL.GetGPUProjectionMatrix(lodProjectionMatrix, true) * viewMatrix;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullFrustumPlanesMarker.Auto())
            {
                GeometryUtility.CalculateFrustumPlanes(cullingViewProjectionMatrix, s_FrustumPlanes);
            }

            cullingContext = new VividGPUCullingContext
            {
                ViewProjectionMatrix = ToFloat4x4(gpuCullingViewProjectionMatrix),
                ViewMatrix = ToFloat4x4(viewMatrix),
                CameraPosition = new float4(cameraPositionWS.x, cameraPositionWS.y, cameraPositionWS.z, 1.0f),
                CullingSphereLS = BuildCullingSphereLS(viewMatrix, cullingSphereWS),
                PassMask = (int) passMask,
                CameraIsPerspective = isPerspective ? 1 : 0,
                BaseStartInstance = 0,
                MeshletListBuildJobsOffset = 0,
                MeshletRenderRequestsOffset = 0,
            };
            FillFrustumPlanes(ref cullingContext, s_FrustumPlanes, cullAgainstNearPlane);

            lodSelectionContext = new VividGPULODSelectionContext
            {
                ViewProjectionMatrix = ToFloat4x4(gpuLodViewProjectionMatrix),
                CameraPosition = new float4(cameraPositionWS.x, cameraPositionWS.y, cameraPositionWS.z, 1.0f),
                CameraUp = ToFloat4(cameraUpWS, 0.0f),
                CameraRight = ToFloat4(cameraRightWS, 0.0f),
                ScreenSizePixels = new float2(
                    Mathf.Max(1.0f, pixelSize.x),
                    Mathf.Max(1.0f, pixelSize.y)
                ),
            };
        }

        public static void BuildLODSelectionContext(
            this Camera camera,
            out VividGPULODSelectionContext lodSelectionContext
        )
        {
            if (camera == null)
            {
                throw new ArgumentNullException(nameof(camera));
            }

            Transform cameraTransform = camera.transform;
            Matrix4x4 viewMatrix = camera.worldToCameraMatrix;
            Matrix4x4 lodProjectionMatrix = ResolveNonJitteredProjectionMatrix(camera);
            Matrix4x4 gpuViewProjectionMatrix = GL.GetGPUProjectionMatrix(lodProjectionMatrix, true) * viewMatrix;
            Vector2 displayPixelSize = ResolveDisplayPixelSize(camera);

            lodSelectionContext = new VividGPULODSelectionContext
            {
                ViewProjectionMatrix = ToFloat4x4(gpuViewProjectionMatrix),
                CameraPosition = ToFloat4(cameraTransform.position, 1.0f),
                CameraUp = ToFloat4(cameraTransform.up, 0.0f),
                CameraRight = ToFloat4(cameraTransform.right, 0.0f),
                ScreenSizePixels = new float2(displayPixelSize.x, displayPixelSize.y),
            };
        }

        internal static unsafe Vector4 GetFrustumPlane(this in VividGPUCullingContext cullingContext, int planeIndex)
        {
            if (planeIndex < 0 || planeIndex >= 6)
            {
                throw new ArgumentOutOfRangeException(nameof(planeIndex));
            }

            fixed (float* frustumPlanes = cullingContext.FrustumPlanes)
            {
                int offset = planeIndex * 4;
                return new Vector4(
                    frustumPlanes[offset + 0],
                    frustumPlanes[offset + 1],
                    frustumPlanes[offset + 2],
                    frustumPlanes[offset + 3]
                );
            }
        }

        private static unsafe void FillFrustumPlanes(
            ref VividGPUCullingContext cullingContext,
            Plane[] frustumPlanes,
            bool cullAgainstNearPlane)
        {
            fixed (float* destination = cullingContext.FrustumPlanes)
            {
                int planeCount = Mathf.Min(frustumPlanes.Length, 6);
                for (int planeIndex = 0; planeIndex < planeCount; planeIndex++)
                {
                    Plane plane = frustumPlanes[planeIndex];
                    int offset = planeIndex * 4;
                    bool disablePlane = !cullAgainstNearPlane && planeIndex == NearFrustumPlaneIndex;
                    destination[offset + 0] = disablePlane ? 0.0f : plane.normal.x;
                    destination[offset + 1] = disablePlane ? 0.0f : plane.normal.y;
                    destination[offset + 2] = disablePlane ? 0.0f : plane.normal.z;
                    destination[offset + 3] = disablePlane ? 0.0f : plane.distance;
                }

                for (int planeIndex = planeCount; planeIndex < 6; planeIndex++)
                {
                    int offset = planeIndex * 4;
                    destination[offset + 0] = 0.0f;
                    destination[offset + 1] = 0.0f;
                    destination[offset + 2] = 0.0f;
                    destination[offset + 3] = 0.0f;
                }
            }
        }

        private static Matrix4x4 ResolveNonJitteredProjectionMatrix(Camera camera)
        {
            // Keep LOD decisions decoupled from TSR/TAA sub-pixel jitter so stationary
            // geometry never oscillates between adjacent LOD cuts across jitter phases.
            Matrix4x4 rawNonJittered = camera.nonJitteredProjectionMatrix;
            if (rawNonJittered.IsProjectionMatrixUsable())
            {
                return rawNonJittered;
            }

            Matrix4x4 resolvedNonJittered = camera.GetNonJitteredProjectionMatrix();
            if (resolvedNonJittered.IsProjectionMatrixUsable())
            {
                return resolvedNonJittered;
            }

            return camera.projectionMatrix;
        }

        private static Vector2 ResolveDisplayPixelSize(Camera camera)
        {
            // Target display resolution (camera.pixelWidth/Height) rather than dynamic
            // internal render resolution so temporal upscalers (TSR/FSR/DLSS) receive
            // full display-resolution geometric detail.
            return new Vector2(
                Mathf.Max(1.0f, GetCameraDisplayPixelWidth(camera)),
                Mathf.Max(1.0f, GetCameraDisplayPixelHeight(camera)));
        }

        private static float GetCameraDisplayPixelWidth(Camera camera)
        {
            if (camera.pixelWidth > 0)
            {
                return camera.pixelWidth;
            }

            if (camera.scaledPixelWidth > 0)
            {
                return camera.scaledPixelWidth;
            }

            return camera.pixelRect.width;
        }

        private static float GetCameraDisplayPixelHeight(Camera camera)
        {
            if (camera.pixelHeight > 0)
            {
                return camera.pixelHeight;
            }

            if (camera.scaledPixelHeight > 0)
            {
                return camera.scaledPixelHeight;
            }

            return camera.pixelRect.height;
        }

        private static float4 BuildCullingSphereLS(Matrix4x4 viewMatrix, Vector4 cullingSphereWS)
        {
            if (cullingSphereWS.w <= 0.0f)
                return float4.zero;

            // LightSphereCulling transforms caster centers with the view rotation only.
            // Keep the receiver center in the same translation-free space.
            Vector3 centerLS = viewMatrix.MultiplyVector(cullingSphereWS);
            return new float4(centerLS.x, centerLS.y, centerLS.z, cullingSphereWS.w);
        }

        private static float4 ToFloat4(Vector3 value, float w)
        {
            return new float4(value.x, value.y, value.z, w);
        }

        private static float4x4 ToFloat4x4(Matrix4x4 value)
        {
            return new float4x4(
                new float4(value.m00, value.m10, value.m20, value.m30),
                new float4(value.m01, value.m11, value.m21, value.m31),
                new float4(value.m02, value.m12, value.m22, value.m32),
                new float4(value.m03, value.m13, value.m23, value.m33)
            );
        }
    }
}
