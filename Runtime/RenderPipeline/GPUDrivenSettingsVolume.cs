using System;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;

namespace VividRP.Runtime
{
    [Serializable]
    [VolumeComponentMenu("VividRP/GPU Driven Settings")]
    public sealed class GPUDrivenSettingsVolume : VolumeComponent
    {
        public ClampedIntParameter forcedMeshLODNodeDepth =
            new(0,VividGPUDrivenDefaults.ForcedMeshLODNodeDepth,32);

        [Tooltip("Maximum projected mesh LOD error in pixels (shadow texels in clipmap mode). Higher values allow coarser geometry.")]
        public MinFloatParameter meshLODPixelError =
            new(VividGPUDrivenDefaults.MeshLODErrorThreshold, 0f);

        [Tooltip("Route small opaque micro-polygon clusters to the compute software rasterizer (reversed-Z perspective views).")]
        public BoolParameter enableSoftwareRasterization =
            new(VividGPUDrivenDefaults.EnableSoftwareRasterization);

        [Tooltip("Maximum projected cluster bounding-box span in pixels routed to the software rasterizer.")]
        public ClampedFloatParameter softwareRasterMaxClusterPixels =
            new(VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels, 0f, 128f);

        [Obsolete("Use meshLODPixelError. The legacy heuristic threshold has been replaced by a pixel budget.")]
        public MinFloatParameter meshLODErrorThreshold
        {
            get => meshLODPixelError;
            set => meshLODPixelError = value;
        }

        public bool IsActive()
        {
            return active
                && ((forcedMeshLODNodeDepth != null && forcedMeshLODNodeDepth.overrideState)
                    || (meshLODPixelError != null && meshLODPixelError.overrideState)
                    || (enableSoftwareRasterization != null && enableSoftwareRasterization.overrideState)
                    || (softwareRasterMaxClusterPixels != null && softwareRasterMaxClusterPixels.overrideState));
        }

        internal static GPUDrivenSettingsData ResolveSettings(GPUDrivenSettingsVolume volume)
        {
            int forcedMeshLODNodeDepth = VividGPUDrivenDefaults.ForcedMeshLODNodeDepth;
            float meshLODPixelError = VividGPUDrivenDefaults.MeshLODErrorThreshold;
            bool enableSoftwareRasterization = VividGPUDrivenDefaults.EnableSoftwareRasterization;
            float softwareRasterMaxClusterPixels = VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels;

            if (volume == null || !volume.active)
            {
                return new GPUDrivenSettingsData(
                    forcedMeshLODNodeDepth,
                    meshLODPixelError,
                    enableSoftwareRasterization,
                    softwareRasterMaxClusterPixels);
            }

            if (volume.forcedMeshLODNodeDepth != null && volume.forcedMeshLODNodeDepth.overrideState)
            {
                forcedMeshLODNodeDepth = volume.forcedMeshLODNodeDepth.value;
            }

            if (volume.meshLODPixelError != null && volume.meshLODPixelError.overrideState)
            {
                meshLODPixelError = volume.meshLODPixelError.value;
            }

            if (volume.enableSoftwareRasterization != null && volume.enableSoftwareRasterization.overrideState)
            {
                enableSoftwareRasterization = volume.enableSoftwareRasterization.value;
            }

            if (volume.softwareRasterMaxClusterPixels != null && volume.softwareRasterMaxClusterPixels.overrideState)
            {
                softwareRasterMaxClusterPixels = volume.softwareRasterMaxClusterPixels.value;
            }

            return new GPUDrivenSettingsData(
                forcedMeshLODNodeDepth,
                Mathf.Max(0f, meshLODPixelError),
                enableSoftwareRasterization,
                Mathf.Clamp(softwareRasterMaxClusterPixels, 0f, 128f));
        }

        internal readonly struct GPUDrivenSettingsData
        {
            public GPUDrivenSettingsData(
                int forcedMeshLODNodeDepth,
                float meshLODPixelError,
                bool enableSoftwareRasterization = VividGPUDrivenDefaults.EnableSoftwareRasterization,
                float softwareRasterMaxClusterPixels = VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels)
            {
                this.forcedMeshLODNodeDepth = forcedMeshLODNodeDepth;
                this.meshLODPixelError = meshLODPixelError;
                this.enableSoftwareRasterization = enableSoftwareRasterization;
                this.softwareRasterMaxClusterPixels = softwareRasterMaxClusterPixels;
            }

            public readonly int forcedMeshLODNodeDepth;
            public readonly float meshLODPixelError;
            public readonly bool enableSoftwareRasterization;
            public readonly float softwareRasterMaxClusterPixels;
        }
    }
}
