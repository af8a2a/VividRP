using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    /// <summary>
    /// Per-frame GPU-Driven Clustered Decal Grid state published by ClusteredDecalGridPass
    /// and consumed by ClusteredDecalResolvePass, ForwardRefractionPass, DrawTransparentPass,
    /// and ClusterDebugPass via FrameResourceSlots.ClusteredDecalGrid.
    /// </summary>
    public sealed class VividClusteredDecalData : ContextItem
    {
        public GraphicsBuffer decalInstances;
        public GraphicsBuffer decalLifetimes;
        public GraphicsBuffer decalMaterials;
        public GraphicsBuffer visibleDecalCounter;
        public GraphicsBuffer decalClusterOffset;
        public GraphicsBuffer decalClusterIndexList;
        public GraphicsBuffer decalActiveTileList;
        public GraphicsBuffer decalActiveTileIndirectArgs;
        public GraphicsBuffer logBaseBuffer;
        public RenderTexture decalColorTextureArray;
        public RenderTexture decalLinearTextureArray;

        public BufferHandle decalClusterOffsetHandle;
        public BufferHandle decalClusterIndexListHandle;
        public BufferHandle decalActiveTileListHandle;
        public BufferHandle decalActiveTileIndirectArgsHandle;

        public int activePoolSlotCount;
        public int clusterTileSize;
        public int clusterSliceCount;
        public int clusterTileCountX;
        public int clusterTileCountY;
        public int resolveTileCountX;
        public int resolveTileCountY;
        public float clusterNearClip;
        public float clusterFarClip;
        public int clusterIsOrthographic;
        public float clusterBase;
        public int clusterLog2SliceCount;
        public float currentTime;
        public bool isLogBaseBufferEnabled;
        public bool useBindlessTextures;
        public bool isEnabled;

        public bool HasValidBuffers =>
            isEnabled
            && decalInstances != null
            && decalMaterials != null
            && decalClusterOffset != null
            && decalClusterIndexList != null
            && decalActiveTileList != null
            && decalActiveTileIndirectArgs != null;

        public override void Reset()
        {
            decalInstances = null;
            decalLifetimes = null;
            decalMaterials = null;
            visibleDecalCounter = null;
            decalClusterOffset = null;
            decalClusterIndexList = null;
            decalActiveTileList = null;
            decalActiveTileIndirectArgs = null;
            logBaseBuffer = null;
            decalColorTextureArray = null;
            decalLinearTextureArray = null;

            decalClusterOffsetHandle = default;
            decalClusterIndexListHandle = default;
            decalActiveTileListHandle = default;
            decalActiveTileIndirectArgsHandle = default;

            activePoolSlotCount = 0;
            clusterTileSize = 0;
            clusterSliceCount = 0;
            clusterTileCountX = 0;
            clusterTileCountY = 0;
            resolveTileCountX = 0;
            resolveTileCountY = 0;
            clusterNearClip = 0.0f;
            clusterFarClip = 0.0f;
            clusterIsOrthographic = 0;
            clusterBase = 0.0f;
            clusterLog2SliceCount = 0;
            currentTime = 0.0f;
            isLogBaseBufferEnabled = false;
            useBindlessTextures = false;
            isEnabled = false;
        }
    }
}
