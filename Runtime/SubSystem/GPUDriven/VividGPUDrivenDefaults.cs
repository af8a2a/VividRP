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
    }
}
