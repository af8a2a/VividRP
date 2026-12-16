using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 3: GPU multi-view page-level culling and 4x4 windowed DrawMeshInstancedIndirect
    // rasterizer for opaque rigid Unity MeshRenderers across BOTH Directional Clipmaps
    // and Local VSMs (Point / Spot / Rect / Tube).
    internal sealed class VirtualShadowMapUnityRigidIndirectRenderer : IDisposable
    {
        internal const string ShaderName = "Hidden/VividRP/VirtualShadowMap/UnityRigidPageCaster";
        internal const string TerrainShaderName = "Hidden/VividRP/VirtualShadowMap/TerrainPageCaster";
        private const int MaxActiveViews = 1024;
        private const int MaxJobs = 65536;
        private const int MaxPageRequests = 131072;

        internal struct Kernels
        {
            public int Prepare;
            public int CullAndCount;
            public int PrefixSumArgs;
            public int EmitWindows;

            public bool IsValid => Prepare >= 0 && CullAndCount >= 0 && PrefixSumArgs >= 0 && EmitWindows >= 0;
        }

        private static readonly int CullPropId = Shader.PropertyToID("_Cull");
        private static readonly int IsLocalId = Shader.PropertyToID("_VSMUnityRigidIsLocal");
        private static readonly int InstanceCountId = Shader.PropertyToID("_VSMUnityRigidInstanceCount");
        private static readonly int BatchCountId = Shader.PropertyToID("_VSMUnityRigidBatchCount");
        private static readonly int MaxJobsId = Shader.PropertyToID("_VSMUnityRigidMaxJobs");
        private static readonly int MaxPageRequestsId = Shader.PropertyToID("_VSMUnityRigidMaxPageRequests");
        private static readonly int CameraCullingMaskId = Shader.PropertyToID("_VSMUnityRigidCameraCullingMask");
        private static readonly int BatchIndexId = Shader.PropertyToID("_VSMUnityRigidBatchIndex");

        private static readonly int InstancesId = Shader.PropertyToID("_VSMUnityRigidInstances");
        private static readonly int BatchMeshInfosId = Shader.PropertyToID("_VSMUnityRigidBatchMeshInfos");
        private static readonly int ActiveViewsId = Shader.PropertyToID("_VSMUnityRigidActiveViews");
        private static readonly int ActiveViewsRWId = Shader.PropertyToID("_VSMUnityRigidActiveViewsRW");
        private static readonly int CullDispatchArgsRWId = Shader.PropertyToID("_VSMUnityRigidCullDispatchArgsRW");
        private static readonly int EmitDispatchArgsRWId = Shader.PropertyToID("_VSMUnityRigidEmitDispatchArgsRW");
        private static readonly int BatchWindowCountsId = Shader.PropertyToID("_VSMUnityRigidBatchWindowCounts");
        private static readonly int BatchWindowCountsRWId = Shader.PropertyToID("_VSMUnityRigidBatchWindowCountsRW");
        private static readonly int JobsId = Shader.PropertyToID("_VSMUnityRigidJobs");
        private static readonly int JobsRWId = Shader.PropertyToID("_VSMUnityRigidJobsRW");
        private static readonly int IndirectArgsRWId = Shader.PropertyToID("_VSMUnityRigidIndirectArgsRW");
        private static readonly int BatchOffsetsId = Shader.PropertyToID("_VSMUnityRigidBatchOffsets");
        private static readonly int BatchOffsetsRWId = Shader.PropertyToID("_VSMUnityRigidBatchOffsetsRW");
        private static readonly int PageRequestsId = Shader.PropertyToID("_VSMUnityRigidPageRequests");
        private static readonly int PageRequestsRWId = Shader.PropertyToID("_VSMUnityRigidPageRequestsRW");

        private static readonly int PageSizeId = Shader.PropertyToID("_VSMPrototypePageSize");
        private static readonly int PagesPerAxisId = Shader.PropertyToID("_VSMPrototypePagesPerAxis");
        private static readonly int PageTableEntryCountId = Shader.PropertyToID("_VSMPrototypePageTableEntryCount");
        private static readonly int CasterLayerId = Shader.PropertyToID("_VSMPrototypeCasterLayer");
        private static readonly int RasterWindowPagesId = Shader.PropertyToID("_VSMRasterWindowPages");
        private static readonly int UnityPageWindowScaleId = Shader.PropertyToID("_VSMUnityPageWindowScale");
        private static readonly int CompactStartVSMId = Shader.PropertyToID("_VSMCompactStartVSMId");
        private static readonly int UnifiedMaxActiveViewsId = Shader.PropertyToID("_VSMUnifiedMaxActiveViews");
        private static readonly int UnifiedTotalHierarchyNodesId = Shader.PropertyToID("_VSMUnifiedTotalHierarchyNodes");
        private static readonly int UnifiedTotalBoundRectsId = Shader.PropertyToID("_VSMUnifiedTotalBoundRects");
        private static readonly int PageTableId = Shader.PropertyToID("_VSMPrototypePageTable");
        private static readonly int PageMetadataId = Shader.PropertyToID("_VSMPrototypePageMetadata");
        private static readonly int ShadowBiasId = Shader.PropertyToID("_ShadowBias");
        private static readonly int TerrainHeightmapTexId = Shader.PropertyToID("_VSMTerrainHeightmapTex");
        private static readonly int TerrainHolesTexId = Shader.PropertyToID("_VSMTerrainHolesTex");
        private static readonly int TerrainOriginAndInvSizeId = Shader.PropertyToID("_VSMTerrainOriginAndInvSize");
        private static readonly int TerrainHeightParamsId = Shader.PropertyToID("_VSMTerrainHeightParams");

        private static readonly ProfilingSampler RigidIndirectSampler = new("VSM.UnityRigidIndirect");

        private Shader m_Shader;
        private Shader m_TerrainShader;
        private readonly Material[] m_Materials = new Material[3]; // 0=Off, 1=Front, 2=Back
        private readonly Material[] m_TerrainMaterials = new Material[3]; // 0=Off, 1=Front, 2=Back
        private readonly MaterialPropertyBlock m_DrawProperties = new();

        private GraphicsBuffer m_StaticInstances;
        private GraphicsBuffer m_StaticBatchMeshInfos;
        private uint m_UploadedStaticRevision;

        private GraphicsBuffer m_DynamicInstances;
        private GraphicsBuffer m_DynamicBatchMeshInfos;
        private uint m_UploadedDynamicRevision;

        private GraphicsBuffer m_ActiveViews;
        private GraphicsBuffer m_CullDispatchArgs;
        private GraphicsBuffer m_EmitDispatchArgs;
        private GraphicsBuffer m_BatchWindowCounts;
        private GraphicsBuffer m_BatchOffsets;
        private GraphicsBuffer m_IndirectArgs;
        private GraphicsBuffer m_Jobs;
        private GraphicsBuffer m_PageRequests;

        internal bool IsReady => EnsureMaterials();
        internal int LastDirectionalStaticBatchDraws { get; private set; }
        internal int LastDirectionalDynamicBatchDraws { get; private set; }
        internal int LastLocalStaticBatchDraws { get; private set; }
        internal int LastLocalDynamicBatchDraws { get; private set; }
        internal GraphicsBuffer IndirectArgsBuffer => m_IndirectArgs;
        internal GraphicsBuffer PageRequestsBuffer => m_PageRequests;

        internal static Kernels FindKernels(ComputeShader shader)
        {
            if (shader == null)
                return new Kernels { Prepare = -1, CullAndCount = -1, PrefixSumArgs = -1, EmitWindows = -1 };
            return new Kernels
            {
                Prepare = shader.HasKernel("VSMUnityRigidPrepareCS") ? shader.FindKernel("VSMUnityRigidPrepareCS") : -1,
                CullAndCount = shader.HasKernel("VSMUnityRigidCullAndCountCS") ? shader.FindKernel("VSMUnityRigidCullAndCountCS") : -1,
                PrefixSumArgs = shader.HasKernel("VSMUnityRigidPrefixSumArgsCS") ? shader.FindKernel("VSMUnityRigidPrefixSumArgsCS") : -1,
                EmitWindows = shader.HasKernel("VSMUnityRigidEmitWindowsCS") ? shader.FindKernel("VSMUnityRigidEmitWindowsCS") : -1,
            };
        }

        internal bool EnsureMaterials()
        {
            if (m_Shader == null)
                m_Shader = Shader.Find(ShaderName);
            if (m_Shader == null)
                return false;

            for (int c = 0; c < 3; c++)
            {
                if (m_Materials[c] == null)
                {
                    var mat = new Material(m_Shader)
                    {
                        name = c == 0 ? "VSMUnityRigidPageCaster_CullOff"
                            : (c == 1 ? "VSMUnityRigidPageCaster_CullFront" : "VSMUnityRigidPageCaster_CullBack"),
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                    mat.SetFloat(CullPropId, c);
                    m_Materials[c] = mat;
                }
            }
            return true;
        }

        private bool EnsureTerrainMaterials()
        {
            if (m_TerrainShader == null)
                m_TerrainShader = Shader.Find(TerrainShaderName);
            if (m_TerrainShader == null)
                return false;

            for (int c = 0; c < 3; c++)
            {
                if (m_TerrainMaterials[c] == null)
                {
                    var mat = new Material(m_TerrainShader)
                    {
                        name = c == 0 ? "VSMTerrainPageCaster_CullOff"
                            : (c == 1 ? "VSMTerrainPageCaster_CullFront" : "VSMTerrainPageCaster_CullBack"),
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                    mat.SetFloat(CullPropId, c);
                    m_TerrainMaterials[c] = mat;
                }
            }
            return true;
        }

        internal void ResetFrameStats(bool isLocal)
        {
            if (isLocal)
            {
                LastLocalStaticBatchDraws = 0;
                LastLocalDynamicBatchDraws = 0;
            }
            else
            {
                LastDirectionalStaticBatchDraws = 0;
                LastDirectionalDynamicBatchDraws = 0;
            }
        }

        internal bool PrepareForPass(IRenderPass pass, VirtualShadowMapUnityCasterScene unityScene)
        {
            if (unityScene == null || !EnsureMaterials())
                return false;

            int staticInst = unityScene.StaticIndirectLayer.InstanceCount;
            int staticBatches = unityScene.StaticIndirectLayer.BatchCount;
            int dynInst = unityScene.DynamicIndirectLayer.InstanceCount;
            int dynBatches = unityScene.DynamicIndirectLayer.BatchCount;
            if (staticInst == 0 && dynInst == 0)
                return false;

            EnsureLayerBuffers(ref m_StaticInstances, ref m_StaticBatchMeshInfos, ref m_UploadedStaticRevision,
                Mathf.Max(staticInst, 16), Mathf.Max(staticBatches, 8), "VSMUnityRigidStatic");
            EnsureLayerBuffers(ref m_DynamicInstances, ref m_DynamicBatchMeshInfos, ref m_UploadedDynamicRevision,
                Mathf.Max(dynInst, 16), Mathf.Max(dynBatches, 8), "VSMUnityRigidDynamic");
            EnsureScratchBuffers(Mathf.Max(Mathf.Max(staticBatches, dynBatches), 16));

            if (pass != null)
            {
                PassRecorder.ImportBufferForPass(pass, m_StaticInstances, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_StaticBatchMeshInfos, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_DynamicInstances, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_DynamicBatchMeshInfos, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_ActiveViews, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_CullDispatchArgs, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_EmitDispatchArgs, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_BatchWindowCounts, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_BatchOffsets, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_IndirectArgs, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_Jobs, AccessFlags.ReadWrite);
                PassRecorder.ImportBufferForPass(pass, m_PageRequests, AccessFlags.ReadWrite);
            }

            return true;
        }

        internal int RecordLayer(
            CommandBuffer cmd,
            ComputeShader computeShader,
            in Kernels kernels,
            VSMUnityRigidIndirectLayerData layerData,
            int casterLayer,
            bool isLocal,
            GraphicsBuffer projectionsBuffer,
            int projectionCount,
            int compactStartVsmId,
            int pageTableEntryCount,
            int pagesPerAxis,
            int totalHierarchyNodes,
            int totalBoundRects,
            GraphicsBuffer pageTable,
            GraphicsBuffer pageMetadata,
            GraphicsBuffer pageReceiverMasks,
            GraphicsBuffer uncachedPageRectBounds,
            GraphicsBuffer pageCullHierarchy,
            RTHandle physicalPagePool,
            RTHandle rasterDepth,
            bool receiverMaskEnabled,
            bool pageCullHierarchyEnabled,
            int cameraCullingMask,
            Vector4 shadowBias)
        {
            if (cmd == null || computeShader == null || !kernels.IsValid || !EnsureMaterials()
                || layerData == null || layerData.InstanceCount <= 0 || layerData.BatchCount <= 0
                || projectionsBuffer == null || !projectionsBuffer.IsValid()
                || pageTable == null || !pageTable.IsValid()
                || pageMetadata == null || !pageMetadata.IsValid()
                || uncachedPageRectBounds == null || !uncachedPageRectBounds.IsValid()
                || pageCullHierarchy == null || !pageCullHierarchy.IsValid()
                || physicalPagePool == null || rasterDepth == null || rasterDepth.rt == null)
            {
                return 0;
            }

            bool isStaticLayer = casterLayer == 0;
            int instanceCount = layerData.InstanceCount;
            int batchCount = layerData.BatchCount;

            GraphicsBuffer instancesBuf;
            GraphicsBuffer batchInfosBuf;
            if (isStaticLayer)
            {
                EnsureLayerBuffers(ref m_StaticInstances, ref m_StaticBatchMeshInfos, ref m_UploadedStaticRevision,
                    instanceCount, batchCount, "VSMUnityRigidStatic");
                if (m_UploadedStaticRevision != layerData.Revision)
                {
                    cmd.SetBufferData(m_StaticInstances, layerData.Instances, 0, 0, instanceCount);
                    cmd.SetBufferData(m_StaticBatchMeshInfos, layerData.BatchMeshInfos, 0, 0, batchCount);
                    m_UploadedStaticRevision = layerData.Revision;
                }
                instancesBuf = m_StaticInstances;
                batchInfosBuf = m_StaticBatchMeshInfos;
            }
            else
            {
                EnsureLayerBuffers(ref m_DynamicInstances, ref m_DynamicBatchMeshInfos, ref m_UploadedDynamicRevision,
                    instanceCount, batchCount, "VSMUnityRigidDynamic");
                if (m_UploadedDynamicRevision != layerData.Revision)
                {
                    cmd.SetBufferData(m_DynamicInstances, layerData.Instances, 0, 0, instanceCount);
                    cmd.SetBufferData(m_DynamicBatchMeshInfos, layerData.BatchMeshInfos, 0, 0, batchCount);
                    m_UploadedDynamicRevision = layerData.Revision;
                }
                instancesBuf = m_DynamicInstances;
                batchInfosBuf = m_DynamicBatchMeshInfos;
            }

            EnsureScratchBuffers(batchCount);

            int pageSize = VirtualShadowMapPrototypeRuntime.PageSize;
            int rasterWindowPages = VirtualShadowMapPrototypeRuntime.RasterWindowScale;

            using (new ProfilingScope(cmd, RigidIndirectSampler))
            {
                cmd.SetComputeIntParam(computeShader, IsLocalId, isLocal ? 1 : 0);
                cmd.SetComputeIntParam(computeShader, InstanceCountId, instanceCount);
                cmd.SetComputeIntParam(computeShader, BatchCountId, batchCount);
                cmd.SetComputeIntParam(computeShader, MaxJobsId, MaxJobs);
                cmd.SetComputeIntParam(computeShader, MaxPageRequestsId, MaxPageRequests);
                cmd.SetComputeIntParam(computeShader, CameraCullingMaskId, cameraCullingMask);
                cmd.SetComputeIntParam(computeShader, CasterLayerId, casterLayer);
                cmd.SetComputeIntParam(computeShader, PageSizeId, pageSize);
                cmd.SetComputeIntParam(computeShader, PagesPerAxisId, Mathf.Max(pagesPerAxis, 1));
                cmd.SetComputeIntParam(computeShader, PageTableEntryCountId, pageTableEntryCount);
                cmd.SetComputeIntParam(computeShader, RasterWindowPagesId, rasterWindowPages);
                cmd.SetComputeIntParam(computeShader, VirtualShadowMapProjectionSet.CountId, projectionCount);
                cmd.SetComputeIntParam(computeShader, CompactStartVSMId, compactStartVsmId);
                cmd.SetComputeIntParam(computeShader, UnifiedMaxActiveViewsId, MaxActiveViews);
                cmd.SetComputeIntParam(computeShader, UnifiedTotalHierarchyNodesId, Mathf.Max(totalHierarchyNodes, 1));
                cmd.SetComputeIntParam(computeShader, UnifiedTotalBoundRectsId, Mathf.Max(totalBoundRects, 1));
                cmd.SetComputeIntParam(computeShader, VirtualShadowMapPrototypeRuntime.ReceiverMaskEnabledId, receiverMaskEnabled ? 1 : 0);
                cmd.SetComputeIntParam(computeShader, VirtualShadowMapPrototypeRuntime.PageCullHierarchyEnabledId, pageCullHierarchyEnabled ? 1 : 0);

                // Stage 1: Compact dirty views & reset batch counters/args.
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, VirtualShadowMapProjectionSet.BufferId, projectionsBuffer);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsId, uncachedPageRectBounds);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, BatchMeshInfosId, batchInfosBuf);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, ActiveViewsRWId, m_ActiveViews);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, CullDispatchArgsRWId, m_CullDispatchArgs);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, EmitDispatchArgsRWId, m_EmitDispatchArgs);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, BatchWindowCountsRWId, m_BatchWindowCounts);
                cmd.SetComputeBufferParam(computeShader, kernels.Prepare, IndirectArgsRWId, m_IndirectArgs);
                cmd.DispatchCompute(computeShader, kernels.Prepare, 1, 1, 1);

                // Stage 2: Multi-view page-level culling & exact 4x4 window counting (0 threads if no dirty views).
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, InstancesId, instancesBuf);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, BatchMeshInfosId, batchInfosBuf);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, VirtualShadowMapProjectionSet.BufferId, projectionsBuffer);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, ActiveViewsId, m_ActiveViews);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsId, uncachedPageRectBounds);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, VirtualShadowMapPrototypeRuntime.PageCullHierarchyId, pageCullHierarchy);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, PageTableId, pageTable);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, PageMetadataId, pageMetadata);
                if (pageReceiverMasks != null && pageReceiverMasks.IsValid())
                    cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, pageReceiverMasks);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, BatchWindowCountsRWId, m_BatchWindowCounts);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, JobsRWId, m_Jobs);
                cmd.SetComputeBufferParam(computeShader, kernels.CullAndCount, EmitDispatchArgsRWId, m_EmitDispatchArgs);
                cmd.DispatchCompute(computeShader, kernels.CullAndCount, m_CullDispatchArgs, 0);

                // Stage 3: Exclusive prefix sum -> per-batch request offsets & emit dispatch args.
                cmd.SetComputeBufferParam(computeShader, kernels.PrefixSumArgs, BatchWindowCountsId, m_BatchWindowCounts);
                cmd.SetComputeBufferParam(computeShader, kernels.PrefixSumArgs, BatchMeshInfosId, batchInfosBuf);
                cmd.SetComputeBufferParam(computeShader, kernels.PrefixSumArgs, EmitDispatchArgsRWId, m_EmitDispatchArgs);
                cmd.SetComputeBufferParam(computeShader, kernels.PrefixSumArgs, BatchOffsetsRWId, m_BatchOffsets);
                cmd.SetComputeBufferParam(computeShader, kernels.PrefixSumArgs, IndirectArgsRWId, m_IndirectArgs);
                cmd.DispatchCompute(computeShader, kernels.PrefixSumArgs, 1, 1, 1);

                // Stage 4: Emit 4x4 page windows for surviving jobs only.
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, InstancesId, instancesBuf);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, BatchMeshInfosId, batchInfosBuf);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, VirtualShadowMapProjectionSet.BufferId, projectionsBuffer);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, ActiveViewsId, m_ActiveViews);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, JobsId, m_Jobs);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, BatchOffsetsId, m_BatchOffsets);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, VirtualShadowMapPrototypeRuntime.UncachedPageRectBoundsId, uncachedPageRectBounds);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, VirtualShadowMapPrototypeRuntime.PageCullHierarchyId, pageCullHierarchy);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, PageTableId, pageTable);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, PageMetadataId, pageMetadata);
                if (pageReceiverMasks != null && pageReceiverMasks.IsValid())
                    cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, VirtualShadowMapPrototypeRuntime.PageReceiverMasksId, pageReceiverMasks);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, EmitDispatchArgsRWId, m_EmitDispatchArgs);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, IndirectArgsRWId, m_IndirectArgs);
                cmd.SetComputeBufferParam(computeShader, kernels.EmitWindows, PageRequestsRWId, m_PageRequests);
                cmd.DispatchCompute(computeShader, kernels.EmitWindows, m_EmitDispatchArgs, 0);

                // Stage 5: One DrawMeshInstancedIndirect per unique (Mesh, SubMesh, Material/Terrain, CullMode) batch.
                cmd.SetGlobalInt(CasterLayerId, casterLayer);
                cmd.SetGlobalInt(PageSizeId, pageSize);
                cmd.SetGlobalInt(RasterWindowPagesId, rasterWindowPages);
                cmd.SetGlobalInt(UnityPageWindowScaleId, rasterWindowPages);
                cmd.SetGlobalVector(ShadowBiasId, shadowBias);
                cmd.SetGlobalBuffer(VirtualShadowMapProjectionSet.BufferId, projectionsBuffer);
                cmd.SetGlobalBuffer(PageTableId, pageTable);
                cmd.SetGlobalBuffer(PageMetadataId, pageMetadata);

                CoreUtils.SetRenderTarget(cmd, rasterDepth, ClearFlag.None, Color.black, depthSlice: -1);
                cmd.SetRandomWriteTarget(0, physicalPagePool);

                var batches = layerData.Batches;
                int submittedBatches = 0;
                for (int b = 0; b < batchCount; b++)
                {
                    ref readonly VSMUnityRigidBatchDesc batch = ref batches[b];
                    if (batch.Mesh == null || batch.IndexCount == 0u)
                        continue;

                    Material mat;
                    int passIndex = 0;
                    m_DrawProperties.Clear();
                    m_DrawProperties.SetBuffer(InstancesId, instancesBuf);
                    m_DrawProperties.SetBuffer(PageRequestsId, m_PageRequests);
                    m_DrawProperties.SetBuffer(BatchOffsetsId, m_BatchOffsets);
                    m_DrawProperties.SetInt(BatchIndexId, b);

                    if (batch.TerrainRef != null)
                    {
                        Terrain terrain = batch.TerrainRef;
                        TerrainData td = terrain != null ? terrain.terrainData : null;
                        if (td == null || td.heightmapTexture == null || !EnsureTerrainMaterials())
                            continue;

                        Vector3 tPos = terrain.GetPosition();
                        Vector3 tSize = td.size;
                        Texture holesTex = td.holesTexture;
                        bool hasHoles = holesTex != null;
                        mat = m_TerrainMaterials[Mathf.Clamp(batch.CullMode, 0, 2)];
                        m_DrawProperties.SetTexture(TerrainHeightmapTexId, td.heightmapTexture);
                        m_DrawProperties.SetTexture(TerrainHolesTexId, hasHoles ? holesTex : Texture2D.whiteTexture);
                        m_DrawProperties.SetVector(TerrainOriginAndInvSizeId, new Vector4(
                            tPos.x,
                            tPos.z,
                            tSize.x > 1e-5f ? 1.0f / tSize.x : 0.0f,
                            tSize.z > 1e-5f ? 1.0f / tSize.z : 0.0f));
                        // Unity R16_UNorm heightmap encodes [0..1] height into [0..0.5], matching 2 * size.y.
                        m_DrawProperties.SetVector(TerrainHeightParamsId, new Vector4(
                            tPos.y,
                            tSize.y * 2.0f,
                            Mathf.Max(td.heightmapResolution - 1, 1),
                            hasHoles ? 1.0f : 0.0f));
                    }
                    else if (batch.CustomMaterial != null)
                    {
                        mat = batch.CustomMaterial;
                        passIndex = batch.CustomPassIndex;
                    }
                    else
                    {
                        mat = m_Materials[Mathf.Clamp(batch.CullMode, 0, 2)];
                    }

                    cmd.DrawMeshInstancedIndirect(
                        batch.Mesh,
                        batch.SubMeshIndex,
                        mat,
                        passIndex,
                        m_IndirectArgs,
                        b * 20,
                        m_DrawProperties);
                    submittedBatches++;
                }

                cmd.ClearRandomWriteTargets();

                if (isLocal)
                {
                    if (isStaticLayer) LastLocalStaticBatchDraws = submittedBatches;
                    else LastLocalDynamicBatchDraws = submittedBatches;
                }
                else
                {
                    if (isStaticLayer) LastDirectionalStaticBatchDraws = submittedBatches;
                    else LastDirectionalDynamicBatchDraws = submittedBatches;
                }

                return submittedBatches;
            }
        }

        private static void EnsureLayerBuffers(
            ref GraphicsBuffer instances,
            ref GraphicsBuffer batchInfos,
            ref uint uploadedRevision,
            int minInstances,
            int minBatches,
            string prefix)
        {
            if (instances == null || !instances.IsValid() || instances.count < minInstances)
            {
                instances?.Dispose();
                instances = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    Mathf.NextPowerOfTwo(Mathf.Max(minInstances, 16)),
                    VSMUnityRigidInstanceData.Stride)
                { name = prefix + "Instances" };
                uploadedRevision = 0u;
            }

            if (batchInfos == null || !batchInfos.IsValid() || batchInfos.count < minBatches)
            {
                batchInfos?.Dispose();
                batchInfos = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    Mathf.NextPowerOfTwo(Mathf.Max(minBatches, 8)),
                    VSMUnityRigidBatchMeshInfo.Stride)
                { name = prefix + "BatchMeshInfos" };
                uploadedRevision = 0u;
            }
        }

        private void EnsureScratchBuffers(int minBatches)
        {
            if (m_ActiveViews == null || !m_ActiveViews.IsValid())
            {
                m_ActiveViews?.Dispose();
                m_ActiveViews = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxActiveViews, VividVSMActiveView.Stride)
                { name = "VSMUnityRigidActiveViews" };
            }
            if (m_CullDispatchArgs == null || !m_CullDispatchArgs.IsValid())
            {
                m_CullDispatchArgs?.Dispose();
                m_CullDispatchArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 4, sizeof(uint))
                { name = "VSMUnityRigidCullDispatchArgs" };
            }
            if (m_EmitDispatchArgs == null || !m_EmitDispatchArgs.IsValid())
            {
                m_EmitDispatchArgs?.Dispose();
                m_EmitDispatchArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, 4, sizeof(uint))
                { name = "VSMUnityRigidEmitDispatchArgs" };
            }
            if (m_Jobs == null || !m_Jobs.IsValid())
            {
                m_Jobs?.Dispose();
                m_Jobs = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxJobs, sizeof(uint) * 2)
                { name = "VSMUnityRigidJobs" };
            }
            if (m_PageRequests == null || !m_PageRequests.IsValid())
            {
                m_PageRequests?.Dispose();
                m_PageRequests = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxPageRequests, sizeof(uint) * 4)
                { name = "VSMUnityRigidPageRequests" };
            }

            int batchCap = Mathf.NextPowerOfTwo(Mathf.Max(minBatches, 16));
            if (m_BatchWindowCounts == null || !m_BatchWindowCounts.IsValid() || m_BatchWindowCounts.count < minBatches)
            {
                m_BatchWindowCounts?.Dispose();
                m_BatchWindowCounts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, batchCap, sizeof(uint))
                { name = "VSMUnityRigidBatchWindowCounts" };
            }
            if (m_BatchOffsets == null || !m_BatchOffsets.IsValid() || m_BatchOffsets.count < minBatches)
            {
                m_BatchOffsets?.Dispose();
                m_BatchOffsets = new GraphicsBuffer(GraphicsBuffer.Target.Structured, batchCap, sizeof(uint) * 2)
                { name = "VSMUnityRigidBatchOffsets" };
            }
            if (m_IndirectArgs == null || !m_IndirectArgs.IsValid() || m_IndirectArgs.count < minBatches * 5)
            {
                m_IndirectArgs?.Dispose();
                m_IndirectArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw, batchCap * 5, sizeof(uint))
                { name = "VSMUnityRigidIndirectArgs" };
            }
        }

        public void Dispose()
        {
            for (int c = 0; c < m_Materials.Length; c++)
            {
                if (m_Materials[c] != null)
                {
                    CoreUtils.Destroy(m_Materials[c]);
                    m_Materials[c] = null;
                }
            }
            for (int c = 0; c < m_TerrainMaterials.Length; c++)
            {
                if (m_TerrainMaterials[c] != null)
                {
                    CoreUtils.Destroy(m_TerrainMaterials[c]);
                    m_TerrainMaterials[c] = null;
                }
            }
            m_Shader = null;
            m_TerrainShader = null;

            m_StaticInstances?.Dispose(); m_StaticInstances = null;
            m_StaticBatchMeshInfos?.Dispose(); m_StaticBatchMeshInfos = null;
            m_DynamicInstances?.Dispose(); m_DynamicInstances = null;
            m_DynamicBatchMeshInfos?.Dispose(); m_DynamicBatchMeshInfos = null;
            m_ActiveViews?.Dispose(); m_ActiveViews = null;
            m_CullDispatchArgs?.Dispose(); m_CullDispatchArgs = null;
            m_EmitDispatchArgs?.Dispose(); m_EmitDispatchArgs = null;
            m_BatchWindowCounts?.Dispose(); m_BatchWindowCounts = null;
            m_BatchOffsets?.Dispose(); m_BatchOffsets = null;
            m_IndirectArgs?.Dispose(); m_IndirectArgs = null;
            m_Jobs?.Dispose(); m_Jobs = null;
            m_PageRequests?.Dispose(); m_PageRequests = null;
            m_UploadedStaticRevision = 0u;
            m_UploadedDynamicRevision = 0u;
        }
    }
}
