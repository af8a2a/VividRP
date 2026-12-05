using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    public class LightGridGlobalPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        private static readonly int DirectionalLightsId = Shader.PropertyToID("_DirectionalLights");
        private static readonly int DirectionalLightCountId = Shader.PropertyToID("_DirectionalLightCount");
        private static readonly int MainDirectionalLightIndexId = Shader.PropertyToID("_MainDirectionalLightIndex");
        private static readonly int LocalLightCullDataId = Shader.PropertyToID("_VividLocalLightCullData");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int LocalLightDynamicBaseSlotId = Shader.PropertyToID("_VividLocalLightDynamicBaseSlot");
        private static readonly int VisibleLocalLightSlotsId = Shader.PropertyToID("_VisibleLocalLightSlots");
        private static readonly int VisibleLocalLightCountId = Shader.PropertyToID("_VisibleLocalLightCount");
        private static readonly int PunctualLightCountId = Shader.PropertyToID("_PunctualLightCount");
        private static readonly int AreaLightCountId = Shader.PropertyToID("_AreaLightCount");
        private static readonly int ReflectionProbesId = Shader.PropertyToID("_ReflectionProbes");
        private static readonly int ReflectionProbeCountId = Shader.PropertyToID("_ReflectionProbeCount");
        private static readonly int ClusteredPunctualLightGridEnabledId = Shader.PropertyToID("_ClusteredPunctualLightGridEnabled");
        private static readonly int ClusteredAreaLightGridEnabledId = Shader.PropertyToID("_ClusteredAreaLightGridEnabled");
        private static readonly int ClusteredReflectionProbeGridEnabledId = Shader.PropertyToID("_ClusteredReflectionProbeGridEnabled");

        // New UE-style cluster buffers + standalone ReflectionProbeCluster buffers
        private static readonly int NumCulledLightsGridId = Shader.PropertyToID("_NumCulledLightsGrid");
        private static readonly int CulledLightDataGridId = Shader.PropertyToID("_CulledLightDataGrid");
        private static readonly int NumCulledProbesGridId = Shader.PropertyToID("_NumCulledProbesGrid");
        private static readonly int CulledProbeDataGridId = Shader.PropertyToID("_CulledProbeDataGrid");
        private static readonly int LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");

        // Shared cluster grid uniforms
        private static readonly int NearPlaneId = Shader.PropertyToID("g_fNearPlane");
        private static readonly int FarPlaneId = Shader.PropertyToID("g_fFarPlane");
        private static readonly int Log2NumClustersId = Shader.PropertyToID("g_iLog2NumClusters");
        private static readonly int IsLogBaseBufferEnabledId = Shader.PropertyToID("g_isLogBaseBufferEnabled");
        private static readonly int NumTileClusteredXId = Shader.PropertyToID("_NumTileClusteredX");
        private static readonly int NumTileClusteredYId = Shader.PropertyToID("_NumTileClusteredY");
        private static readonly int ClusterTileSizeId = Shader.PropertyToID("_ClusterTileSize");
        private static readonly int ClusterSliceCountId = Shader.PropertyToID("_ClusterSliceCount");
        private static readonly int ClusterTileCountXId = Shader.PropertyToID("_ClusterTileCountX");
        private static readonly int ClusterTileCountYId = Shader.PropertyToID("_ClusterTileCountY");
        private static readonly int ClusterNearClipId = Shader.PropertyToID("_ClusterNearClip");
        private static readonly int ClusterFarClipId = Shader.PropertyToID("_ClusterFarClip");
        private static readonly int ClusterIsOrthographicId = Shader.PropertyToID("_ClusterIsOrthographic");

        [RenderGraphResource(Name = "DirectionalLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_DirectionalLightBuffer;

        [RenderGraphResource(Name = "PunctualLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_PunctualLightBuffer;

        [RenderGraphResource(Name = "AreaLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_AreaLightBuffer;

        [RenderGraphResource(Name = "ReflectionProbes", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_ReflectionProbeBuffer;

        [RenderGraphResource(Name = "LayeredOffset", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredOffsetBuffer;

        [RenderGraphResource(Name = "LayeredLightList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredLightListBuffer;

        [RenderGraphResource(Name = "LogBaseBuffer", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LogBaseBuffer;

        private GraphicsBuffer m_LocalLightCullBuffer;
        private GraphicsBuffer m_LocalLightShadingBuffer;
        private GraphicsBuffer m_VisibleLocalSlotsBuffer;
        private GraphicsBuffer m_NumCulledProbesGridBuffer;
        private GraphicsBuffer m_CulledProbeDataGridBuffer;

        private Vector4 m_ClusterZParams;
        private int m_LocalLightTotalCapacity;
        private int m_LocalLightDynamicBaseSlot;
        private int m_VisibleLocalLightCount;
        private int m_DirectionalLightCount;
        private int m_PunctualLightCount;
        private int m_AreaLightCount;
        private int m_ReflectionProbeCount;
        private int m_MainDirectionalLightIndex;
        private int m_ClusterTileSize;
        private int m_ClusterSliceCount;
        private int m_ClusterTileCountX;
        private int m_ClusterTileCountY;
        private float m_ClusterNearClip;
        private float m_ClusterFarClip;
        private int m_ClusterIsOrthographic;
        private int m_ClusterLog2SliceCount;
        private bool m_SupportsClusteredPunctualLights;
        private bool m_SupportsClusteredAreaLights;
        private bool m_SupportsClusteredReflectionProbes;

        public LightGridGlobalPass()
        {
            profilingSampler = new ProfilingSampler(nameof(LightGridGlobalPass));
            m_DirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", VividLightData.DirectionalLightData.Stride);
            m_PunctualLightBuffer = RenderGraphBuffer.CreateStructured("PunctualLights", VividLightData.PunctualLightData.Stride);
            m_AreaLightBuffer = RenderGraphBuffer.CreateStructured("AreaLights", VividLightData.AreaLightData.Stride);
            m_ReflectionProbeBuffer = RenderGraphBuffer.CreateStructured("ReflectionProbes", VividLightData.ReflectionProbeData.Stride);
            m_LayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", sizeof(uint) * 2);
            m_LayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", sizeof(uint));
            m_LogBaseBuffer = RenderGraphBuffer.CreateStructured("LogBaseBuffer", sizeof(float));
        }

        public override void Create()
        {
        }

        public override void Prepare(ContextContainer frameData)
        {
            var data = frameData.GetOrCreate<VividClusteredLightingData>();
            m_DirectionalLightBuffer = data.directionalLights;
            m_PunctualLightBuffer = data.punctualLights;
            m_AreaLightBuffer = data.areaLights;
            m_ReflectionProbeBuffer = data.reflectionProbes;
            m_LayeredOffsetBuffer = data.layeredOffset;
            m_LayeredLightListBuffer = data.layeredLightList;
            m_LogBaseBuffer = data.logBaseBuffer;

            m_LocalLightCullBuffer = data.localLightCullData;
            m_LocalLightShadingBuffer = data.localLightShadingData;
            m_VisibleLocalSlotsBuffer = data.visibleLocalLightSlots;
            m_NumCulledProbesGridBuffer = data.numCulledProbesGrid;
            m_CulledProbeDataGridBuffer = data.culledProbeDataGrid;

            m_ClusterZParams = data.clusterZParams;
            m_LocalLightTotalCapacity = data.localLightTotalCapacity;
            m_LocalLightDynamicBaseSlot = data.localLightDynamicBaseSlot;
            m_VisibleLocalLightCount = data.visibleLocalLightCount;
            m_DirectionalLightCount = data.directionalLightCount;
            m_PunctualLightCount = data.punctualLightCount;
            m_AreaLightCount = data.areaLightCount;
            m_ReflectionProbeCount = data.reflectionProbeCount;
            m_MainDirectionalLightIndex = data.mainDirectionalLightIndex;
            m_ClusterTileSize = data.clusterTileSize;
            m_ClusterSliceCount = data.clusterSliceCount;
            m_ClusterTileCountX = data.clusterTileCountX;
            m_ClusterTileCountY = data.clusterTileCountY;
            m_ClusterNearClip = data.clusterNearClip;
            m_ClusterFarClip = data.clusterFarClip;
            m_ClusterIsOrthographic = data.clusterIsOrthographic;
            m_ClusterLog2SliceCount = data.clusterLog2SliceCount;

            bool hasGrid = data.usesResidentLightGrid
                && m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid()
                && m_LayeredOffsetBuffer?.ImportedGraphicsBuffer != null
                && m_LayeredLightListBuffer?.ImportedGraphicsBuffer != null;

            m_SupportsClusteredPunctualLights = hasGrid && m_PunctualLightCount > 0;
            m_SupportsClusteredAreaLights = hasGrid && m_AreaLightCount > 0;
            m_SupportsClusteredReflectionProbes = m_ReflectionProbeCount > 0
                && m_ReflectionProbeBuffer?.ImportedGraphicsBuffer != null
                && m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid()
                && m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid();
        }

        public override void Record(UnsafePassContext context)
        {
            var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            using (new ProfilingScope(cmd, profilingSampler))
            {
                cmd.SetGlobalInt(DirectionalLightCountId, m_DirectionalLightCount);
                cmd.SetGlobalInt(MainDirectionalLightIndexId, m_MainDirectionalLightIndex);
                cmd.SetGlobalInt(PunctualLightCountId, m_PunctualLightCount);
                cmd.SetGlobalInt(AreaLightCountId, m_AreaLightCount);
                cmd.SetGlobalInt(VisibleLocalLightCountId, m_VisibleLocalLightCount);
                cmd.SetGlobalInt(LocalLightTotalCapacityId, m_LocalLightTotalCapacity);
                cmd.SetGlobalInt(LocalLightDynamicBaseSlotId, m_LocalLightDynamicBaseSlot);
                cmd.SetGlobalInt(ReflectionProbeCountId, m_ReflectionProbeCount);

                cmd.SetGlobalInt(ClusteredPunctualLightGridEnabledId, m_SupportsClusteredPunctualLights ? 1 : 0);
                cmd.SetGlobalInt(ClusteredAreaLightGridEnabledId, m_SupportsClusteredAreaLights ? 1 : 0);
                cmd.SetGlobalInt(ClusteredReflectionProbeGridEnabledId, m_SupportsClusteredReflectionProbes ? 1 : 0);

                cmd.SetGlobalVector(LightGridZParamsId, m_ClusterZParams);
                cmd.SetGlobalInt(ClusterTileSizeId, m_ClusterTileSize);
                cmd.SetGlobalInt(ClusterSliceCountId, m_ClusterSliceCount);
                cmd.SetGlobalInt(ClusterTileCountXId, m_ClusterTileCountX);
                cmd.SetGlobalInt(ClusterTileCountYId, m_ClusterTileCountY);
                cmd.SetGlobalInt(ClusterIsOrthographicId, m_ClusterIsOrthographic);
                cmd.SetGlobalFloat(ClusterNearClipId, m_ClusterNearClip);
                cmd.SetGlobalFloat(ClusterFarClipId, m_ClusterFarClip);
                cmd.SetGlobalFloat(NearPlaneId, m_ClusterNearClip);
                cmd.SetGlobalFloat(FarPlaneId, m_ClusterFarClip);
                cmd.SetGlobalInt(Log2NumClustersId, m_ClusterLog2SliceCount);
                cmd.SetGlobalInt(IsLogBaseBufferEnabledId, 0);
                cmd.SetGlobalInt(NumTileClusteredXId, m_ClusterTileCountX);
                cmd.SetGlobalInt(NumTileClusteredYId, m_ClusterTileCountY);

                if (m_DirectionalLightBuffer?.ImportedGraphicsBuffer != null)
                    cmd.SetGlobalBuffer(DirectionalLightsId, m_DirectionalLightBuffer.ImportedGraphicsBuffer);

                if (m_LocalLightCullBuffer != null && m_LocalLightCullBuffer.IsValid())
                    cmd.SetGlobalBuffer(LocalLightCullDataId, m_LocalLightCullBuffer);

                if (m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid())
                    cmd.SetGlobalBuffer(LocalLightShadingDataId, m_LocalLightShadingBuffer);

                if (m_VisibleLocalSlotsBuffer != null && m_VisibleLocalSlotsBuffer.IsValid())
                    cmd.SetGlobalBuffer(VisibleLocalLightSlotsId, m_VisibleLocalSlotsBuffer);

                if (m_LayeredOffsetBuffer?.ImportedGraphicsBuffer != null)
                    cmd.SetGlobalBuffer(NumCulledLightsGridId, m_LayeredOffsetBuffer.ImportedGraphicsBuffer);

                if (m_LayeredLightListBuffer?.ImportedGraphicsBuffer != null)
                    cmd.SetGlobalBuffer(CulledLightDataGridId, m_LayeredLightListBuffer.ImportedGraphicsBuffer);

                if (m_ReflectionProbeBuffer?.ImportedGraphicsBuffer != null)
                    cmd.SetGlobalBuffer(ReflectionProbesId, m_ReflectionProbeBuffer.ImportedGraphicsBuffer);

                if (m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid())
                    cmd.SetGlobalBuffer(NumCulledProbesGridId, m_NumCulledProbesGridBuffer);

                if (m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid())
                    cmd.SetGlobalBuffer(CulledProbeDataGridId, m_CulledProbeDataGridBuffer);
            }
        }

        public override void Dispose()
        {
            m_DirectionalLightBuffer = null;
            m_PunctualLightBuffer = null;
            m_AreaLightBuffer = null;
            m_ReflectionProbeBuffer = null;
            m_LayeredOffsetBuffer = null;
            m_LayeredLightListBuffer = null;
            m_LogBaseBuffer = null;
            m_LocalLightCullBuffer = null;
            m_LocalLightShadingBuffer = null;
            m_VisibleLocalSlotsBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;
        }
    }
}
