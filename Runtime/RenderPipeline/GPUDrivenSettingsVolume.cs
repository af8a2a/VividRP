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

        [Tooltip("Enable GPU-feedback driven MeshLOD geometry streaming with root LOD 0 always resident.")]
        public BoolParameter enableGeometryStreaming =
            new(VividGPUDrivenDefaults.EnableGeometryStreaming);

        [Tooltip("Resident GPU geometry streaming budget in MiB (fine LOD pages are LRU-evicted above this budget).")]
        public ClampedFloatParameter geometryStreamingBudgetMB =
            new(VividGPUDrivenDefaults.GeometryStreamingBudgetMB, 16f, 4096f);

        [Tooltip("Number of idle frames before unused fine MeshLOD levels are eligible for LRU eviction.")]
        public ClampedIntParameter geometryStreamingEvictionFrames =
            new(VividGPUDrivenDefaults.GeometryStreamingEvictionFrames, 10, 600);

        [Tooltip("Global WPO disable distance in meters (0 = no global cap). Beyond this distance, WPO smoothly fades to 0 and unlocks SW rasterization & normal-cone culling.")]
        public MinFloatParameter defaultWpoDisableDistance =
            new(VividGPUDrivenDefaults.DefaultWpoDisableDistance, 0f);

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
                    || (softwareRasterMaxClusterPixels != null && softwareRasterMaxClusterPixels.overrideState)
                    || (enableGeometryStreaming != null && enableGeometryStreaming.overrideState)
                    || (geometryStreamingBudgetMB != null && geometryStreamingBudgetMB.overrideState)
                    || (geometryStreamingEvictionFrames != null && geometryStreamingEvictionFrames.overrideState)
                    || (defaultWpoDisableDistance != null && defaultWpoDisableDistance.overrideState));
        }

        internal static GPUDrivenSettingsData ResolveSettings(GPUDrivenSettingsVolume volume)
        {
            int forcedMeshLODNodeDepth = VividGPUDrivenDefaults.ForcedMeshLODNodeDepth;
            float meshLODPixelError = VividGPUDrivenDefaults.MeshLODErrorThreshold;
            bool enableSoftwareRasterization = VividGPUDrivenDefaults.EnableSoftwareRasterization;
            float softwareRasterMaxClusterPixels = VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels;
            bool enableGeometryStreaming = VividGPUDrivenDefaults.EnableGeometryStreaming;
            float geometryStreamingBudgetMB = VividGPUDrivenDefaults.GeometryStreamingBudgetMB;
            int geometryStreamingEvictionFrames = VividGPUDrivenDefaults.GeometryStreamingEvictionFrames;
            float defaultWpoDisableDistance = VividGPUDrivenDefaults.DefaultWpoDisableDistance;

            if (volume == null || !volume.active)
            {
                return new GPUDrivenSettingsData(
                    forcedMeshLODNodeDepth,
                    meshLODPixelError,
                    enableSoftwareRasterization,
                    softwareRasterMaxClusterPixels,
                    enableGeometryStreaming,
                    geometryStreamingBudgetMB,
                    geometryStreamingEvictionFrames,
                    defaultWpoDisableDistance);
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

            if (volume.enableGeometryStreaming != null && volume.enableGeometryStreaming.overrideState)
            {
                enableGeometryStreaming = volume.enableGeometryStreaming.value;
            }

            if (volume.geometryStreamingBudgetMB != null && volume.geometryStreamingBudgetMB.overrideState)
            {
                geometryStreamingBudgetMB = volume.geometryStreamingBudgetMB.value;
            }

            if (volume.geometryStreamingEvictionFrames != null && volume.geometryStreamingEvictionFrames.overrideState)
            {
                geometryStreamingEvictionFrames = volume.geometryStreamingEvictionFrames.value;
            }

            if (volume.defaultWpoDisableDistance != null && volume.defaultWpoDisableDistance.overrideState)
            {
                defaultWpoDisableDistance = volume.defaultWpoDisableDistance.value;
            }

            return new GPUDrivenSettingsData(
                forcedMeshLODNodeDepth,
                Mathf.Max(0f, meshLODPixelError),
                enableSoftwareRasterization,
                Mathf.Clamp(softwareRasterMaxClusterPixels, 0f, 128f),
                enableGeometryStreaming,
                Mathf.Clamp(geometryStreamingBudgetMB, 16f, 4096f),
                Mathf.Clamp(geometryStreamingEvictionFrames, 10, 600),
                float.IsFinite(defaultWpoDisableDistance) ? Mathf.Max(0f, defaultWpoDisableDistance) : 0f);
        }

        internal readonly struct GPUDrivenSettingsData
        {
            public GPUDrivenSettingsData(
                int forcedMeshLODNodeDepth,
                float meshLODPixelError,
                bool enableSoftwareRasterization = VividGPUDrivenDefaults.EnableSoftwareRasterization,
                float softwareRasterMaxClusterPixels = VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels,
                bool enableGeometryStreaming = VividGPUDrivenDefaults.EnableGeometryStreaming,
                float geometryStreamingBudgetMB = VividGPUDrivenDefaults.GeometryStreamingBudgetMB,
                int geometryStreamingEvictionFrames = VividGPUDrivenDefaults.GeometryStreamingEvictionFrames,
                float defaultWpoDisableDistance = VividGPUDrivenDefaults.DefaultWpoDisableDistance)
            {
                this.forcedMeshLODNodeDepth = forcedMeshLODNodeDepth;
                this.meshLODPixelError = meshLODPixelError;
                this.enableSoftwareRasterization = enableSoftwareRasterization;
                this.softwareRasterMaxClusterPixels = softwareRasterMaxClusterPixels;
                this.enableGeometryStreaming = enableGeometryStreaming;
                this.geometryStreamingBudgetMB = geometryStreamingBudgetMB;
                this.geometryStreamingEvictionFrames = geometryStreamingEvictionFrames;
                this.defaultWpoDisableDistance = defaultWpoDisableDistance;
            }

            public readonly int forcedMeshLODNodeDepth;
            public readonly float meshLODPixelError;
            public readonly bool enableSoftwareRasterization;
            public readonly float softwareRasterMaxClusterPixels;
            public readonly bool enableGeometryStreaming;
            public readonly float geometryStreamingBudgetMB;
            public readonly int geometryStreamingEvictionFrames;
            public readonly float defaultWpoDisableDistance;
        }
    }
}
