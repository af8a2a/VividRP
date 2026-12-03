namespace VividRP.Runtime.GPUDriven
{
    public static class VividGPUDrivenDefaults
    {
        // SetComputeIntParam preserves these bits as uint 0xffffffff in HLSL.
        // Keep in sync with VIVID_INVALID_FORCED_MESH_LOD_NODE_DEPTH.
        public const int ForcedMeshLODNodeDepth = -1;
        // Maximum projected linear error in pixels (texels for VSM clipmaps).
        public const float MeshLODErrorThreshold = 1.0f;
        // Enable compute micro-polygon software rasterization for small opaque clusters on supported reversed-Z views.
        public const bool EnableSoftwareRasterization = true;
        // Maximum projected screen-space bounding-box extent (in pixels) eligible for SW rasterization.
        public const float SoftwareRasterMaxClusterPixels = 32.0f;
        // Enable GPU-feedback MeshLOD geometry residency streaming (root LOD 0 always resident).
        public const bool EnableGeometryStreaming = false;
        // Target GPU VRAM budget (in MiB) for resident MeshLOD geometry pages when streaming is active.
        public const float GeometryStreamingBudgetMB = 256.0f;
        // Idle frames before unused fine MeshLOD levels are eligible for LRU eviction back toward root LOD 0.
        public const int GeometryStreamingEvictionFrames = 120;
        // Global WPO disable distance cap in meters (0 = no global cap; positive values fade & disable WPO past distance).
        public const float DefaultWpoDisableDistance = 0.0f;
        // Enable UE5-style Nanite Tessellation (recursive patch splitting + micro-triangle SW rasterization) for displacement Slab materials.
        public const bool EnableNaniteTessellation = true;
        // Target screen-space micro-triangle edge length in pixels for Nanite Tessellation.
        public const float TessellationPixelsPerEdge = 4.0f;
        // Maximum recursive PatchSplit levels (1..6, matching UE 5.7.4 NANITE_TESSELLATION_MAX_PATCH_SPLIT_LEVELS).
        public const int MaxPatchSplitLevels = 6;
    }
}
