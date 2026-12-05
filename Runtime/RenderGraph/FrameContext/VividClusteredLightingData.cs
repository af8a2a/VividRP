using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    public class VividClusteredLightingData : ContextItem
    {
        public RenderGraphBuffer directionalLights;
        public RenderGraphBuffer punctualLights;
        public RenderGraphBuffer areaLights;
        public RenderGraphBuffer reflectionProbes;
        public RenderGraphBuffer decalData;
        public RenderGraphBuffer bigTileLightList;
        public RenderGraphBuffer bigTileVolumetricLightList;
        public RenderGraphBuffer layeredOffset;       // Backed by UE _NumCulledLightsGrid (uint2, 8B/cell)
        public RenderGraphBuffer layeredLightList;    // Backed by UE _CulledLightDataGrid (uint localLightSlot)
        public RenderGraphBuffer logBaseBuffer;

        // UE-style GPU-resident light scene & standalone reflection probe cluster buffers
        public GraphicsBuffer localLightCullData;
        public GraphicsBuffer localLightShadingData;
        public GraphicsBuffer visibleLocalLightSlots;
        public GraphicsBuffer numCulledProbesGrid;
        public GraphicsBuffer culledProbeDataGrid;

        public Vector4 clusterZParams;
        public int localLightTotalCapacity;
        public int localLightDynamicBaseSlot;
        public int visibleLocalLightCount;
        public int shadowedPunctualCount;
        public int shadowedAreaCount;
        public int unshadowedPunctualCount;
        public int unshadowedAreaCount;
        public bool usesResidentLightGrid;

        public int directionalLightCount;
        public int punctualLightCount;
        public int areaLightCount;
        public int reflectionProbeCount;
        public int decalCount;
        public int mainDirectionalLightIndex;
        public int clusterTileSize;
        public int clusterSliceCount;
        public int clusterTileCountX;
        public int clusterTileCountY;
        public int bigTileCountX;
        public int bigTileCountY;
        public float clusterNearClip;
        public float clusterFarClip;
        public int clusterIsOrthographic;
        public float clusterScale;
        public float clusterBase;
        public int clusterLog2SliceCount;
        public bool supportsClusteredPunctualLights;
        public bool isLogBaseBufferEnabled;

        public override void Reset()
        {
            directionalLights = null;
            punctualLights = null;
            areaLights = null;
            reflectionProbes = null;
            decalData = null;
            bigTileLightList = null;
            bigTileVolumetricLightList = null;
            layeredOffset = null;
            layeredLightList = null;
            logBaseBuffer = null;
            localLightCullData = null;
            localLightShadingData = null;
            visibleLocalLightSlots = null;
            numCulledProbesGrid = null;
            culledProbeDataGrid = null;
            clusterZParams = Vector4.zero;
            localLightTotalCapacity = 0;
            localLightDynamicBaseSlot = 0;
            visibleLocalLightCount = 0;
            shadowedPunctualCount = 0;
            shadowedAreaCount = 0;
            unshadowedPunctualCount = 0;
            unshadowedAreaCount = 0;
            usesResidentLightGrid = false;
            directionalLightCount = 0;
            punctualLightCount = 0;
            areaLightCount = 0;
            reflectionProbeCount = 0;
            decalCount = 0;
            mainDirectionalLightIndex = -1;
            clusterTileSize = 0;
            clusterSliceCount = 0;
            clusterTileCountX = 0;
            clusterTileCountY = 0;
            bigTileCountX = 0;
            bigTileCountY = 0;
            clusterNearClip = 0.0f;
            clusterFarClip = 0.0f;
            clusterIsOrthographic = 0;
            clusterScale = 0.0f;
            clusterBase = 0.0f;
            clusterLog2SliceCount = 0;
            supportsClusteredPunctualLights = false;
            isLogBaseBufferEnabled = false;
        }
    }
}
