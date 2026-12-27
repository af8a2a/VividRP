using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.Lighting;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Reusable zero-allocation helper that prepares and binds VividRP's shared
    /// Directional Lights, Clustered Punctual/Area LightGrid, Resident Local Light Pool,
    /// Reflection Probe Grid, and Sky IBL Cubemap for custom Forward raster passes.
    /// </summary>
    internal sealed class VividForwardLightingBinder : IDisposable
    {
        private static readonly int DirectionalLightsId = Shader.PropertyToID("_DirectionalLights");
        private static readonly int DirectionalLightCountId = Shader.PropertyToID("_DirectionalLightCount");
        private static readonly int MainDirectionalLightIndexId = Shader.PropertyToID("_MainDirectionalLightIndex");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int PunctualLightCountId = Shader.PropertyToID("_PunctualLightCount");
        private static readonly int AreaLightCountId = Shader.PropertyToID("_AreaLightCount");
        private static readonly int ReflectionProbesId = Shader.PropertyToID("_ReflectionProbes");
        private static readonly int ReflectionProbeCountId = Shader.PropertyToID("_ReflectionProbeCount");
        private static readonly int NumCulledLightsGridId = Shader.PropertyToID("_NumCulledLightsGrid");
        private static readonly int CulledLightDataGridId = Shader.PropertyToID("_CulledLightDataGrid");
        private static readonly int NumCulledProbesGridId = Shader.PropertyToID("_NumCulledProbesGrid");
        private static readonly int CulledProbeDataGridId = Shader.PropertyToID("_CulledProbeDataGrid");
        private static readonly int LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");
        private static readonly int ClusterTileSizeId = Shader.PropertyToID("_ClusterTileSize");
        private static readonly int ClusterSliceCountId = Shader.PropertyToID("_ClusterSliceCount");
        private static readonly int ClusterTileCountXId = Shader.PropertyToID("_ClusterTileCountX");
        private static readonly int ClusterTileCountYId = Shader.PropertyToID("_ClusterTileCountY");
        private static readonly int ClusterNearClipId = Shader.PropertyToID("_ClusterNearClip");
        private static readonly int ClusterFarClipId = Shader.PropertyToID("_ClusterFarClip");
        private static readonly int ClusterIsOrthographicId = Shader.PropertyToID("_ClusterIsOrthographic");
        private static readonly int ClusterScaleId = Shader.PropertyToID("g_fClustScale");
        private static readonly int ClusterBaseId = Shader.PropertyToID("g_fClustBase");
        private static readonly int NearPlaneId = Shader.PropertyToID("g_fNearPlane");
        private static readonly int FarPlaneId = Shader.PropertyToID("g_fFarPlane");
        private static readonly int Log2NumClustersId = Shader.PropertyToID("g_iLog2NumClusters");
        private static readonly int IsLogBaseBufferEnabledId = Shader.PropertyToID("g_isLogBaseBufferEnabled");
        private static readonly int NumTileClusteredXId = Shader.PropertyToID("_NumTileClusteredX");
        private static readonly int NumTileClusteredYId = Shader.PropertyToID("_NumTileClusteredY");
        private static readonly int ClusteredPunctualEnabledId = Shader.PropertyToID("_ClusteredPunctualLightGridEnabled");
        private static readonly int ClusteredAreaEnabledId = Shader.PropertyToID("_ClusteredAreaLightGridEnabled");
        private static readonly int ClusteredProbesEnabledId = Shader.PropertyToID("_ClusteredReflectionProbeGridEnabled");
        private static readonly int SkyTextureId = Shader.PropertyToID("_SkyTexture");
        private static readonly int SkyTextureTintId = Shader.PropertyToID("_SkyTextureTint");
        private static readonly int SkyTextureParamsId = Shader.PropertyToID("_SkyTextureParams");

        private static readonly VividLightData.DirectionalLightData[] s_DummyDirLights = { default };
        private static readonly VividLocalLightShadingGpuData[] s_DummyLocalLightShading = { default };
        private static readonly VividLightData.ReflectionProbeData[] s_DummyProbes = { default };
        private static readonly uint[] s_DummyUint2 = { 0u, 0u };
        private static readonly uint[] s_DummyUints = { 0u };

        private GraphicsBuffer m_DummyDirBuffer;
        private GraphicsBuffer m_DummyLocalLightShadingBuffer;
        private GraphicsBuffer m_DummyProbeBuffer;
        private GraphicsBuffer m_DummyUint2Buffer;
        private GraphicsBuffer m_DummyUintBuffer;

        private RenderGraphBuffer m_ResolvedDirBuffer;
        private RenderGraphBuffer m_ResolvedProbeBuffer;
        private RenderGraphBuffer m_ResolvedLayeredOffsetBuffer;
        private RenderGraphBuffer m_ResolvedLayeredLightListBuffer;
        private GraphicsBuffer m_LocalLightShadingBuffer;
        private GraphicsBuffer m_NumCulledProbesGridBuffer;
        private GraphicsBuffer m_CulledProbeDataGridBuffer;

        private int m_DirectionalLightCount;
        private int m_PunctualLightCount;
        private int m_AreaLightCount;
        private int m_ReflectionProbeCount;
        private int m_MainDirectionalLightIndex = -1;
        private int m_ClusterTileSize = LightGridPass.ClusterTileSize;
        private int m_ClusterSliceCount = LightGridPass.ClusterSliceCount;
        private int m_ClusterTileCountX = 1;
        private int m_ClusterTileCountY = 1;
        private float m_ClusterNearClip = 0.1f;
        private float m_ClusterFarClip = 1000.0f;
        private int m_ClusterIsOrthographic;
        private float m_ClusterScale;
        private float m_ClusterBase = LightGridPass.ClusterLogBase;
        private int m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
        private bool m_SupportsClusteredPunctual;
        private bool m_SupportsClusteredArea;
        private bool m_SupportsClusteredProbes;
        private Vector4 m_ClusterZParams;
        private int m_LocalLightTotalCapacity;

        private Color m_SkyTextureTint = Color.white;
        private Vector4 m_SkyTextureParams;
        private TextureHandle m_ImportedSkyHandle;

        internal static RenderGraphTexture CreateSkyCubemapTexture(string name)
        {
            return new RenderGraphTexture
            {
                desc = new RenderGraphTextureDesc
                {
                    Width = 1,
                    Height = 1,
                    Slices = 6,
                    Dimension = TextureDimension.Cube,
                    ColorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                    DepthBufferBits = DepthBits.None,
                    MsaaSamples = MSAASamples.None,
                    FilterMode = FilterMode.Trilinear,
                    WrapMode = TextureWrapMode.Clamp,
                    UseMipMap = true,
                    AutoGenerateMips = false,
                    MipCount = 1,
                    Name = name,
                }
            };
        }

        internal void EnsureDummyBuffers()
        {
            if (m_DummyDirBuffer == null || !m_DummyDirBuffer.IsValid())
            {
                m_DummyDirBuffer?.Dispose();
                m_DummyDirBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    VividLightData.DirectionalLightData.Stride);
                m_DummyDirBuffer.SetData(s_DummyDirLights);
            }

            if (m_DummyLocalLightShadingBuffer == null || !m_DummyLocalLightShadingBuffer.IsValid())
            {
                m_DummyLocalLightShadingBuffer?.Dispose();
                m_DummyLocalLightShadingBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    VividLocalLightShadingGpuData.Stride);
                m_DummyLocalLightShadingBuffer.SetData(s_DummyLocalLightShading);
            }

            if (m_DummyProbeBuffer == null || !m_DummyProbeBuffer.IsValid())
            {
                m_DummyProbeBuffer?.Dispose();
                m_DummyProbeBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    VividLightData.ReflectionProbeData.Stride);
                m_DummyProbeBuffer.SetData(s_DummyProbes);
            }

            if (m_DummyUint2Buffer == null || !m_DummyUint2Buffer.IsValid())
            {
                m_DummyUint2Buffer?.Dispose();
                m_DummyUint2Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint) * 2);
                m_DummyUint2Buffer.SetData(s_DummyUint2);
            }

            if (m_DummyUintBuffer == null || !m_DummyUintBuffer.IsValid())
            {
                m_DummyUintBuffer?.Dispose();
                m_DummyUintBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
                m_DummyUintBuffer.SetData(s_DummyUints);
            }
        }

        internal void Prepare(
            IRenderPass pass,
            ContextContainer frameData,
            Camera camera,
            int viewportWidth,
            int viewportHeight,
            RenderGraphTexture skyIBLCubemap,
            RenderGraphBuffer portDirectionalLights,
            RenderGraphBuffer localDirectionalLights,
            RenderGraphBuffer portReflectionProbes,
            RenderGraphBuffer localReflectionProbes,
            RenderGraphBuffer portLayeredOffset,
            RenderGraphBuffer localLayeredOffset,
            RenderGraphBuffer portLayeredLightList,
            RenderGraphBuffer localLayeredLightList)
        {
            EnsureDummyBuffers();

            // 1. Sky IBL Cubemap
            var skyData = frameData != null && frameData.Contains<VividSkyData>()
                ? frameData.Get<VividSkyData>()
                : null;
            bool hasActiveSky = skyData != null && skyData.activeSkyType != SkyType.None;
            int skyMaxMip = hasActiveSky ? SkyManager.GetSpecularCubemapMaxMip(skyData) : 0;
            float skyIntensity = hasActiveSky ? skyData.exposure : 1.0f;
            float skyRotation = hasActiveSky ? skyData.rotation : 0.0f;
            m_SkyTextureTint = hasActiveSky ? skyData.tint : Color.white;
            m_ImportedSkyHandle = default;
            if (skyIBLCubemap != null)
                SkyManager.ImportSpecularCubemap(skyIBLCubemap, skyData);
            else if (pass != null)
                m_ImportedSkyHandle = SkyManager.ImportSpecularCubemapForPass(pass, skyData);
            m_SkyTextureParams = DeferredLightingPass.BuildSkyTextureParams(skyMaxMip, skyIntensity, skyRotation, hasActiveSky);

            // 2. Reset Clustered LightGrid defaults
            m_DirectionalLightCount = 0;
            m_PunctualLightCount = 0;
            m_AreaLightCount = 0;
            m_ReflectionProbeCount = 0;
            m_MainDirectionalLightIndex = -1;
            m_ClusterTileSize = LightGridPass.ClusterTileSize;
            m_ClusterSliceCount = LightGridPass.ClusterSliceCount;
            m_ClusterTileCountX = Mathf.Max(1, Mathf.CeilToInt(viewportWidth / (float)m_ClusterTileSize));
            m_ClusterTileCountY = Mathf.Max(1, Mathf.CeilToInt(viewportHeight / (float)m_ClusterTileSize));
            m_ClusterNearClip = Mathf.Max(camera != null ? camera.nearClipPlane : 0.1f, 0.01f);
            m_ClusterFarClip = Mathf.Max(camera != null ? camera.farClipPlane : 1000.0f, m_ClusterNearClip + 0.01f);
            m_ClusterIsOrthographic = camera != null && camera.orthographic ? 1 : 0;
            m_ClusterScale = 0.0f;
            m_ClusterBase = LightGridPass.ClusterLogBase;
            m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
            m_SupportsClusteredPunctual = false;
            m_SupportsClusteredArea = false;
            m_SupportsClusteredProbes = false;
            m_ClusterZParams = LightGridPass.ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ClusterSliceCount);
            m_LocalLightTotalCapacity = 0;
            m_LocalLightShadingBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;
            m_ResolvedDirBuffer = localDirectionalLights;
            m_ResolvedProbeBuffer = localReflectionProbes;
            m_ResolvedLayeredOffsetBuffer = localLayeredOffset;
            m_ResolvedLayeredLightListBuffer = localLayeredLightList;

            if (frameData == null || !frameData.Contains<VividClusteredLightingData>())
                return;

            var cl = frameData.Get<VividClusteredLightingData>();
            if (cl == null)
                return;

            m_ResolvedDirBuffer = ResolveBuffer(portDirectionalLights, localDirectionalLights, cl.directionalLights);
            m_ResolvedProbeBuffer = ResolveBuffer(portReflectionProbes, localReflectionProbes, cl.reflectionProbes);
            m_ResolvedLayeredOffsetBuffer = ResolveBuffer(portLayeredOffset, localLayeredOffset, cl.layeredOffset);
            m_ResolvedLayeredLightListBuffer = ResolveBuffer(portLayeredLightList, localLayeredLightList, cl.layeredLightList);

            m_MainDirectionalLightIndex = cl.mainDirectionalLightIndex;
            if (cl.clusterTileSize > 0) m_ClusterTileSize = cl.clusterTileSize;
            if (cl.clusterSliceCount > 0) m_ClusterSliceCount = cl.clusterSliceCount;
            if (cl.clusterTileCountX > 0) m_ClusterTileCountX = cl.clusterTileCountX;
            if (cl.clusterTileCountY > 0) m_ClusterTileCountY = cl.clusterTileCountY;
            if (cl.clusterNearClip > 0.0f) m_ClusterNearClip = cl.clusterNearClip;
            if (cl.clusterFarClip > m_ClusterNearClip) m_ClusterFarClip = cl.clusterFarClip;
            m_ClusterIsOrthographic = cl.clusterIsOrthographic;
            m_ClusterScale = cl.clusterScale;
            if (cl.clusterBase > 0.0f) m_ClusterBase = cl.clusterBase;
            if (cl.clusterLog2SliceCount > 0) m_ClusterLog2SliceCount = cl.clusterLog2SliceCount;
            m_ClusterZParams = cl.clusterZParams.z > 0.0f
                ? cl.clusterZParams
                : LightGridPass.ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ClusterSliceCount);

            m_LocalLightTotalCapacity = Mathf.Max(0, cl.localLightTotalCapacity);
            m_LocalLightShadingBuffer = cl.localLightShadingData;
            m_NumCulledProbesGridBuffer = cl.numCulledProbesGrid;
            m_CulledProbeDataGridBuffer = cl.culledProbeDataGrid;

            if (PassRecorder.IsPassTextureImportActive && pass != null)
            {
                ImportFrameBufferIfFallback(pass, portDirectionalLights, localDirectionalLights, m_ResolvedDirBuffer);
                ImportFrameBufferIfFallback(pass, portReflectionProbes, localReflectionProbes, m_ResolvedProbeBuffer);
                ImportFrameBufferIfFallback(pass, portLayeredOffset, localLayeredOffset, m_ResolvedLayeredOffsetBuffer);
                ImportFrameBufferIfFallback(pass, portLayeredLightList, localLayeredLightList, m_ResolvedLayeredLightListBuffer);

                if (m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(pass, m_LocalLightShadingBuffer, AccessFlags.Read);
                if (m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(pass, m_NumCulledProbesGridBuffer, AccessFlags.Read);
                if (m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(pass, m_CulledProbeDataGridBuffer, AccessFlags.Read);
            }

            bool hasDir = !ReferenceEquals(m_ResolvedDirBuffer, localDirectionalLights);
            bool hasGrid = !ReferenceEquals(m_ResolvedLayeredOffsetBuffer, localLayeredOffset)
                && !ReferenceEquals(m_ResolvedLayeredLightListBuffer, localLayeredLightList);
            bool hasShadingPool = m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid();
            bool hasProbeGrid = m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid()
                && m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid();

            if (hasDir)
                m_DirectionalLightCount = Mathf.Max(0, cl.directionalLightCount);
            else
                m_MainDirectionalLightIndex = -1;

            bool supportsFinite = cl.supportsClusteredPunctualLights && hasGrid && hasShadingPool;
            m_SupportsClusteredPunctual = supportsFinite && cl.punctualLightCount > 0;
            m_PunctualLightCount = m_SupportsClusteredPunctual ? Mathf.Max(0, cl.punctualLightCount) : 0;

            m_SupportsClusteredArea = supportsFinite && cl.areaLightCount > 0;
            m_AreaLightCount = m_SupportsClusteredArea ? Mathf.Max(0, cl.areaLightCount) : 0;

            m_SupportsClusteredProbes = cl.supportsClusteredPunctualLights
                && hasProbeGrid
                && cl.reflectionProbeCount > 0
                && !ReferenceEquals(m_ResolvedProbeBuffer, localReflectionProbes);
            m_ReflectionProbeCount = m_SupportsClusteredProbes ? Mathf.Max(0, cl.reflectionProbeCount) : 0;
        }

        internal void BindGlobal(
            CommandBuffer cmd,
            RenderGraphTexture skyIBLCubemap,
            RenderGraphBuffer localDirectionalLights,
            RenderGraphBuffer localReflectionProbes,
            RenderGraphBuffer localLayeredOffset,
            RenderGraphBuffer localLayeredLightList)
        {
            if (cmd == null)
                return;

            // Sky IBL
            if (skyIBLCubemap != null && skyIBLCubemap.innerHandle.IsValid())
                cmd.SetGlobalTexture(SkyTextureId, skyIBLCubemap.innerHandle);
            else if (m_ImportedSkyHandle.IsValid())
                cmd.SetGlobalTexture(SkyTextureId, m_ImportedSkyHandle);
            cmd.SetGlobalColor(SkyTextureTintId, m_SkyTextureTint);
            cmd.SetGlobalVector(SkyTextureParamsId, m_SkyTextureParams);

            // Light Buffers
            BindLightBuffer(cmd, DirectionalLightsId, m_ResolvedDirBuffer, localDirectionalLights, m_DummyDirBuffer);
            BindLightBuffer(cmd, ReflectionProbesId, m_ResolvedProbeBuffer, localReflectionProbes, m_DummyProbeBuffer);
            BindLightBuffer(cmd, NumCulledLightsGridId, m_ResolvedLayeredOffsetBuffer, localLayeredOffset, m_DummyUint2Buffer);
            BindLightBuffer(cmd, CulledLightDataGridId, m_ResolvedLayeredLightListBuffer, localLayeredLightList, m_DummyUintBuffer);

            cmd.SetGlobalBuffer(
                LocalLightShadingDataId,
                m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid()
                    ? m_LocalLightShadingBuffer
                    : m_DummyLocalLightShadingBuffer);
            cmd.SetGlobalBuffer(
                NumCulledProbesGridId,
                m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid()
                    ? m_NumCulledProbesGridBuffer
                    : m_DummyUintBuffer);
            cmd.SetGlobalBuffer(
                CulledProbeDataGridId,
                m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid()
                    ? m_CulledProbeDataGridBuffer
                    : m_DummyUintBuffer);

            cmd.SetGlobalInt(LocalLightTotalCapacityId, m_LocalLightTotalCapacity);
            cmd.SetGlobalVector(LightGridZParamsId, m_ClusterZParams);

            cmd.SetGlobalInt(DirectionalLightCountId, m_DirectionalLightCount);
            cmd.SetGlobalInt(MainDirectionalLightIndexId, m_MainDirectionalLightIndex);
            cmd.SetGlobalInt(PunctualLightCountId, m_PunctualLightCount);
            cmd.SetGlobalInt(AreaLightCountId, m_AreaLightCount);
            cmd.SetGlobalInt(ReflectionProbeCountId, m_ReflectionProbeCount);

            cmd.SetGlobalInt(ClusterTileSizeId, m_ClusterTileSize);
            cmd.SetGlobalInt(ClusterSliceCountId, m_ClusterSliceCount);
            cmd.SetGlobalInt(ClusterTileCountXId, m_ClusterTileCountX);
            cmd.SetGlobalInt(ClusterTileCountYId, m_ClusterTileCountY);
            cmd.SetGlobalFloat(ClusterNearClipId, m_ClusterNearClip);
            cmd.SetGlobalFloat(ClusterFarClipId, m_ClusterFarClip);
            cmd.SetGlobalInt(ClusterIsOrthographicId, m_ClusterIsOrthographic);

            cmd.SetGlobalFloat(ClusterScaleId, m_ClusterScale);
            cmd.SetGlobalFloat(ClusterBaseId, m_ClusterBase);
            cmd.SetGlobalFloat(NearPlaneId, m_ClusterNearClip);
            cmd.SetGlobalFloat(FarPlaneId, m_ClusterFarClip);
            cmd.SetGlobalInt(Log2NumClustersId, m_ClusterLog2SliceCount);
            cmd.SetGlobalInt(IsLogBaseBufferEnabledId, 0);
            cmd.SetGlobalInt(NumTileClusteredXId, m_ClusterTileCountX);
            cmd.SetGlobalInt(NumTileClusteredYId, m_ClusterTileCountY);
            cmd.SetGlobalInt(ClusteredPunctualEnabledId, m_SupportsClusteredPunctual ? 1 : 0);
            cmd.SetGlobalInt(ClusteredAreaEnabledId, m_SupportsClusteredArea ? 1 : 0);
            cmd.SetGlobalInt(ClusteredProbesEnabledId, m_SupportsClusteredProbes ? 1 : 0);
        }

        public void Dispose()
        {
            m_DummyDirBuffer?.Dispose(); m_DummyDirBuffer = null;
            m_DummyLocalLightShadingBuffer?.Dispose(); m_DummyLocalLightShadingBuffer = null;
            m_DummyProbeBuffer?.Dispose(); m_DummyProbeBuffer = null;
            m_DummyUint2Buffer?.Dispose(); m_DummyUint2Buffer = null;
            m_DummyUintBuffer?.Dispose(); m_DummyUintBuffer = null;
            m_ResolvedDirBuffer = null;
            m_ResolvedProbeBuffer = null;
            m_ResolvedLayeredOffsetBuffer = null;
            m_ResolvedLayeredLightListBuffer = null;
            m_LocalLightShadingBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;
            m_ImportedSkyHandle = default;
        }

        private static RenderGraphBuffer ResolveBuffer(
            RenderGraphBuffer portBuffer,
            RenderGraphBuffer localSentinel,
            RenderGraphBuffer frameBuffer)
        {
            if (portBuffer != null && !ReferenceEquals(portBuffer, localSentinel))
                return portBuffer;

            return frameBuffer ?? localSentinel;
        }

        private static void ImportFrameBufferIfFallback(
            IRenderPass pass,
            RenderGraphBuffer portBuffer,
            RenderGraphBuffer localSentinel,
            RenderGraphBuffer resolvedBuffer)
        {
            if (resolvedBuffer == null
                || ReferenceEquals(resolvedBuffer, localSentinel)
                || ReferenceEquals(resolvedBuffer, portBuffer))
            {
                return;
            }

            if (resolvedBuffer.innerHandle.IsValid())
                PassRecorder.RegisterImportedBufferForPass(pass, resolvedBuffer.innerHandle, AccessFlags.Read);
            else if (resolvedBuffer.ImportedGraphicsBuffer != null && resolvedBuffer.ImportedGraphicsBuffer.IsValid())
                PassRecorder.ImportBufferForPass(pass, resolvedBuffer.ImportedGraphicsBuffer, AccessFlags.Read);
        }

        private static void BindLightBuffer(
            CommandBuffer cmd,
            int propId,
            RenderGraphBuffer resolvedBuffer,
            RenderGraphBuffer localSentinel,
            GraphicsBuffer dummyFallback)
        {
            if (!ReferenceEquals(resolvedBuffer, localSentinel) && resolvedBuffer != null)
            {
                if (resolvedBuffer.innerHandle.IsValid())
                {
                    cmd.SetGlobalBuffer(propId, resolvedBuffer.innerHandle);
                    return;
                }

                if (resolvedBuffer.ImportedGraphicsBuffer != null && resolvedBuffer.ImportedGraphicsBuffer.IsValid())
                {
                    cmd.SetGlobalBuffer(propId, resolvedBuffer.ImportedGraphicsBuffer);
                    return;
                }
            }

            if (dummyFallback != null && dummyFallback.IsValid())
                cmd.SetGlobalBuffer(propId, dummyFallback);
        }
    }
}
