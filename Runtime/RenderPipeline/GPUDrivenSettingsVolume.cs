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

        [Tooltip("Enable Nanite Tessellation (adaptive patch splitting + micro-triangle displacement rasterization) for Slab materials with @vivid-displacement hooks.")]
        public BoolParameter enableNaniteTessellation =
            new(VividGPUDrivenDefaults.EnableNaniteTessellation);

        [Tooltip("Target screen-space edge length in pixels for Nanite Tessellation micro-triangles. Lower values produce denser displacement.")]
        public ClampedFloatParameter tessellationPixelsPerEdge =
            new(VividGPUDrivenDefaults.TessellationPixelsPerEdge, 1f, 32f);

        [Tooltip("Maximum recursive PatchSplit subdivision levels for Nanite Tessellation (1..6).")]
        public ClampedIntParameter maxPatchSplitLevels =
            new(VividGPUDrivenDefaults.MaxPatchSplitLevels, 1, VividTessellationTable.MaxPatchSplitLevels);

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
                    || (defaultWpoDisableDistance != null && defaultWpoDisableDistance.overrideState)
                    || (enableNaniteTessellation != null && enableNaniteTessellation.overrideState)
                    || (tessellationPixelsPerEdge != null && tessellationPixelsPerEdge.overrideState)
                    || (maxPatchSplitLevels != null && maxPatchSplitLevels.overrideState));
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
            bool enableNaniteTessellation = VividGPUDrivenDefaults.EnableNaniteTessellation;
            float tessellationPixelsPerEdge = VividGPUDrivenDefaults.TessellationPixelsPerEdge;
            int maxPatchSplitLevels = VividGPUDrivenDefaults.MaxPatchSplitLevels;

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
                    defaultWpoDisableDistance,
                    enableNaniteTessellation,
                    tessellationPixelsPerEdge,
                    maxPatchSplitLevels);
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

            if (volume.enableNaniteTessellation != null && volume.enableNaniteTessellation.overrideState)
            {
                enableNaniteTessellation = volume.enableNaniteTessellation.value;
            }

            if (volume.tessellationPixelsPerEdge != null && volume.tessellationPixelsPerEdge.overrideState)
            {
                tessellationPixelsPerEdge = volume.tessellationPixelsPerEdge.value;
            }

            if (volume.maxPatchSplitLevels != null && volume.maxPatchSplitLevels.overrideState)
            {
                maxPatchSplitLevels = volume.maxPatchSplitLevels.value;
            }

            return new GPUDrivenSettingsData(
                forcedMeshLODNodeDepth,
                Mathf.Max(0f, meshLODPixelError),
                enableSoftwareRasterization,
                Mathf.Clamp(softwareRasterMaxClusterPixels, 0f, 128f),
                enableGeometryStreaming,
                Mathf.Clamp(geometryStreamingBudgetMB, 16f, 4096f),
                Mathf.Clamp(geometryStreamingEvictionFrames, 10, 600),
                float.IsFinite(defaultWpoDisableDistance) ? Mathf.Max(0f, defaultWpoDisableDistance) : 0f,
                enableNaniteTessellation,
                float.IsFinite(tessellationPixelsPerEdge) ? Mathf.Clamp(tessellationPixelsPerEdge, 1f, 32f) : VividGPUDrivenDefaults.TessellationPixelsPerEdge,
                Mathf.Clamp(maxPatchSplitLevels, 1, VividTessellationTable.MaxPatchSplitLevels));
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
                float defaultWpoDisableDistance = VividGPUDrivenDefaults.DefaultWpoDisableDistance,
                bool enableNaniteTessellation = VividGPUDrivenDefaults.EnableNaniteTessellation,
                float tessellationPixelsPerEdge = VividGPUDrivenDefaults.TessellationPixelsPerEdge,
                int maxPatchSplitLevels = VividGPUDrivenDefaults.MaxPatchSplitLevels)
            {
                this.forcedMeshLODNodeDepth = forcedMeshLODNodeDepth;
                this.meshLODPixelError = meshLODPixelError;
                this.enableSoftwareRasterization = enableSoftwareRasterization;
                this.softwareRasterMaxClusterPixels = softwareRasterMaxClusterPixels;
                this.enableGeometryStreaming = enableGeometryStreaming;
                this.geometryStreamingBudgetMB = geometryStreamingBudgetMB;
                this.geometryStreamingEvictionFrames = geometryStreamingEvictionFrames;
                this.defaultWpoDisableDistance = defaultWpoDisableDistance;
                this.enableNaniteTessellation = enableNaniteTessellation;
                this.tessellationPixelsPerEdge = tessellationPixelsPerEdge;
                this.maxPatchSplitLevels = maxPatchSplitLevels;
            }

            public readonly int forcedMeshLODNodeDepth;
            public readonly float meshLODPixelError;
            public readonly bool enableSoftwareRasterization;
            public readonly float softwareRasterMaxClusterPixels;
            public readonly bool enableGeometryStreaming;
            public readonly float geometryStreamingBudgetMB;
            public readonly int geometryStreamingEvictionFrames;
            public readonly float defaultWpoDisableDistance;
            public readonly bool enableNaniteTessellation;
            public readonly float tessellationPixelsPerEdge;
            public readonly int maxPatchSplitLevels;
        }
    }
}
