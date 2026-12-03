using System;
using System.Collections.Generic;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven
{
    internal sealed class VividGPUDrivenBufferSet : IDisposable
    {
        private const int RawBufferStride = sizeof(uint);

        private GraphicsBuffer m_InstanceDataBuffer;
        private GraphicsBuffer m_MaterialDataBuffer;
        private GraphicsBuffer m_DualSlabMaterialDataBuffer;
        private GraphicsBuffer m_MaterialParameterDataBuffer;
        private GraphicsBuffer m_MaterialResourceDataBuffer;
        private GraphicsBuffer m_MaterialRuntimeHeaderBuffer;
        private GraphicsBuffer m_MaterialProgramBuffer;
        private GraphicsBuffer m_MaterialRasterBinBaseBuffer;
        private GraphicsBuffer m_SurfaceBindingDataBuffer;
        private GraphicsBuffer m_TerrainMaterialDataBuffer;
        private GraphicsBuffer m_TerrainLayerDataBuffer;
        private GraphicsBuffer m_MeshLODNodesBuffer;
        private GraphicsBuffer m_MeshLODStreamingFeedbackMapBuffer;
        private GraphicsBuffer m_MeshLODGroupsBuffer;
        private GraphicsBuffer m_MeshLODGroupOverflowBuffer;
        private GraphicsBuffer m_MeshletsBuffer;
        private GraphicsBuffer m_SharedVertexBuffer;
        private GraphicsBuffer m_SharedVertexPositionBuffer;
        private GraphicsBuffer m_SharedMeshletPositionQuantBuffer;
        private GraphicsBuffer m_SharedVertexAuxBuffer;
        private GraphicsBuffer m_SharedIndexBuffer;
        private byte[] m_PaddedIndexUploadData = Array.Empty<byte>();
        private readonly List<uint2> m_ScratchPackedPositions = new();
        private readonly List<VividMeshletPositionQuant> m_ScratchMeshletPositionQuants = new();
        private readonly List<VividMeshletVertexAux> m_ScratchDefaultVertexAux = new() { VividMeshletVertexAux.Default };
        private bool m_IsDisposed;
        internal readonly VirtualShadowMap.VirtualShadowMapLODHierarchy VSMLODHierarchy = new();
        internal readonly VirtualShadowMap.VirtualShadowMapGeometryBounds VSMGeometryBounds = new();

        public GraphicsBuffer InstanceDataBuffer => m_InstanceDataBuffer;

        public GraphicsBuffer MaterialDataBuffer => m_MaterialDataBuffer;

        public GraphicsBuffer DualSlabMaterialDataBuffer => m_DualSlabMaterialDataBuffer;

        public GraphicsBuffer MaterialParameterDataBuffer =>
            m_MaterialParameterDataBuffer;

        public GraphicsBuffer MaterialResourceDataBuffer =>
            m_MaterialResourceDataBuffer;

        public GraphicsBuffer MaterialRuntimeHeaderBuffer => m_MaterialRuntimeHeaderBuffer;

        public GraphicsBuffer MaterialProgramBuffer => m_MaterialProgramBuffer;

        public GraphicsBuffer MaterialRasterBinBaseBuffer => m_MaterialRasterBinBaseBuffer;

        public GraphicsBuffer SurfaceBindingDataBuffer => m_SurfaceBindingDataBuffer;

        public GraphicsBuffer TerrainMaterialDataBuffer => m_TerrainMaterialDataBuffer;

        public GraphicsBuffer TerrainLayerDataBuffer => m_TerrainLayerDataBuffer;

        public GraphicsBuffer MeshLODNodesBuffer => m_MeshLODNodesBuffer;

        public GraphicsBuffer MeshLODStreamingFeedbackMapBuffer => m_MeshLODStreamingFeedbackMapBuffer;

        public GraphicsBuffer MeshLODGroupsBuffer => m_MeshLODGroupsBuffer;
        public GraphicsBuffer MeshLODGroupOverflowBuffer => m_MeshLODGroupOverflowBuffer;

        public int MeshLODGroupCount { get; private set; }

        public GraphicsBuffer MeshletsBuffer => m_MeshletsBuffer;

        public GraphicsBuffer SharedVertexBuffer => m_SharedVertexBuffer;

        public GraphicsBuffer SharedVertexPositionBuffer => m_SharedVertexPositionBuffer;

        public GraphicsBuffer SharedMeshletPositionQuantBuffer => m_SharedMeshletPositionQuantBuffer;

        public GraphicsBuffer SharedVertexAuxBuffer => m_SharedVertexAuxBuffer;

        public GraphicsBuffer SharedIndexBuffer => m_SharedIndexBuffer;

        public int InstanceCount { get; private set; }

        public int MaterialCount { get; private set; }

        public int DualSlabMaterialCount { get; private set; }

        public int MaterialParameterLaneCount { get; private set; }

        public int MaterialResourceCount { get; private set; }

        public int MaterialRuntimeHeaderCount { get; private set; }

        public int MaterialProgramCount { get; private set; }

        public int MaterialRasterBinBaseCount { get; private set; }

        public int SurfaceBindingCount { get; private set; }

        public int TerrainMaterialCount { get; private set; }

        public int TerrainLayerCount { get; private set; }

        public int MeshLODNodeCount { get; private set; }

        public int MeshletCount { get; private set; }

        public int SharedVertexCount { get; private set; }

        public int SharedVertexAuxCount { get; private set; }

        public int SharedIndexCount { get; private set; }

        public void Upload(
            VividGPUDrivenSceneData sceneData,
            bool uploadInstanceData = true,
            bool uploadMaterialData = true,
            bool uploadStaticData = true,
            bool skipInstanceBufferUpload = false
        )
        {
            ThrowIfDisposed();

            if (sceneData == null)
            {
                throw new ArgumentNullException(nameof(sceneData));
            }

            InstanceCount = sceneData.InstanceCount;
            MaterialCount = sceneData.MaterialCount;
            DualSlabMaterialCount = sceneData.DualSlabMaterialCount;
            MaterialParameterLaneCount = sceneData.MaterialParameterLaneCount;
            MaterialResourceCount = sceneData.MaterialResourceCount;
            MaterialRuntimeHeaderCount = sceneData.MaterialRuntimeHeaderCount;
            MaterialProgramCount = sceneData.MaterialProgramCount;
            MaterialRasterBinBaseCount = sceneData.MaterialRasterBinBaseCount;
            SurfaceBindingCount = sceneData.SurfaceBindingCount;
            TerrainMaterialCount = sceneData.TerrainMaterialCount;
            TerrainLayerCount = sceneData.TerrainLayerCount;
            MeshLODNodeCount = sceneData.MeshLODNodeCount;
            MeshletCount = sceneData.MeshletCount;
            SharedVertexCount = sceneData.VertexCount;
            SharedVertexAuxCount = sceneData.VertexAuxCount;
            SharedIndexCount = sceneData.IndexCount;

            bool shouldUploadInstanceData = !skipInstanceBufferUpload
                && (uploadInstanceData || RequiresInstanceBufferUpload(sceneData));
            bool shouldUploadMaterialData = uploadMaterialData || RequiresMaterialBufferUpload(sceneData);
            bool shouldUploadStaticData = uploadStaticData || RequiresStaticBufferUpload(sceneData);

            if (shouldUploadInstanceData)
            {
                UploadStructuredBuffer(
                    ref m_InstanceDataBuffer,
                    sceneData.MutableInstances,
                    UnsafeUtility.SizeOf<VividInstanceData>(),
                    "VividGPUDriven_InstanceData"
                );
            }
            else if (skipInstanceBufferUpload && (m_InstanceDataBuffer == null || !m_InstanceDataBuffer.IsValid()))
            {
                EnsureStructuredBuffer(
                    ref m_InstanceDataBuffer,
                    1,
                    UnsafeUtility.SizeOf<VividInstanceData>(),
                    "VividGPUDriven_InstanceData"
                );
            }
            if (shouldUploadMaterialData)
            {
                UploadStructuredBuffer(
                    ref m_MaterialDataBuffer,
                    sceneData.MutableMaterials,
                    UnsafeUtility.SizeOf<VividMaterialData>(),
                    "VividGPUDriven_MaterialData"
                );
                UploadStructuredBuffer(
                    ref m_DualSlabMaterialDataBuffer,
                    sceneData.MutableDualSlabMaterials,
                    UnsafeUtility.SizeOf<VividDualSlabMaterialData>(),
                    "VividGPUDriven_DualSlabMaterialData"
                );
                UploadStructuredBuffer(
                    ref m_MaterialParameterDataBuffer,
                    sceneData.MutableMaterialParameterLanes,
                    UnsafeUtility.SizeOf<uint4>(),
                    "VividGPUDriven_MaterialParameterData"
                );
                UploadStructuredBuffer(
                    ref m_MaterialResourceDataBuffer,
                    sceneData.MutableMaterialResources,
                    UnsafeUtility.SizeOf<VividMaterialResourceData>(),
                    "VividGPUDriven_MaterialResourceData"
                );
                UploadStructuredBuffer(
                    ref m_MaterialRuntimeHeaderBuffer,
                    sceneData.MutableMaterialRuntimeHeaders,
                    UnsafeUtility.SizeOf<VividMaterialRuntimeHeader>(),
                    "VividGPUDriven_MaterialRuntimeHeaders"
                );
                UploadStructuredBuffer(
                    ref m_MaterialProgramBuffer,
                    sceneData.MutableMaterialPrograms,
                    UnsafeUtility.SizeOf<VividMaterialProgramData>(),
                    "VividGPUDriven_MaterialPrograms"
                );
                UploadStructuredBuffer(
                    ref m_MaterialRasterBinBaseBuffer,
                    sceneData.MutableMaterialRasterBinBases,
                    sizeof(uint),
                    "VividGPUDriven_MaterialRasterBinBase"
                );
                UploadStructuredBuffer(
                    ref m_SurfaceBindingDataBuffer,
                    sceneData.MutableSurfaceBindings,
                    UnsafeUtility.SizeOf<VividSurfaceBindingData>(),
                    "VividGPUDriven_SurfaceBindingData"
                );
                UploadStructuredBuffer(
                    ref m_TerrainMaterialDataBuffer,
                    sceneData.MutableTerrainMaterials,
                    UnsafeUtility.SizeOf<VividTerrainMaterialData>(),
                    "VividGPUDriven_TerrainMaterialData"
                );
                UploadStructuredBuffer(
                    ref m_TerrainLayerDataBuffer,
                    sceneData.MutableTerrainLayers,
                    UnsafeUtility.SizeOf<VividTerrainLayerGPUData>(),
                    "VividGPUDriven_TerrainLayerData"
                );
            }

            if (shouldUploadStaticData)
            {
                if (sceneData.PackedMeshLODGroups.Count != sceneData.MeshLODGroupCount)
                    throw new InvalidOperationException("Scene LOD groups must be quantized before upload.");
                MeshLODGroupCount = sceneData.MeshLODGroupCount;
                UploadStructuredBuffer(
                    ref m_MeshLODGroupsBuffer,
                    sceneData.MutablePackedMeshLODGroups,
                    UnsafeUtility.SizeOf<VividMeshLODGroupPacked>(),
                    "VividGPUDriven_MeshLODGroups"
                );
                UploadStructuredBuffer(
                    ref m_MeshLODGroupOverflowBuffer,
                    sceneData.MutableMeshLODGroupOverflow,
                    UnsafeUtility.SizeOf<VividMeshLODGroupOverflow>(),
                    "VividGPUDriven_MeshLODGroupOverflow"
                );
                UploadStructuredBuffer(
                    ref m_MeshLODNodesBuffer,
                    sceneData.MutableMeshLODNodes,
                    UnsafeUtility.SizeOf<VividMeshLODNodePacked>(),
                    "VividGPUDriven_MeshLODNodes"
                );
                UploadStructuredBuffer(
                    ref m_MeshLODStreamingFeedbackMapBuffer,
                    sceneData.MutableMeshLODStreamingFeedbackMap,
                    sizeof(uint),
                    "VividGPUDriven_MeshLODStreamingFeedbackMap"
                );
                UploadStructuredBuffer(
                    ref m_MeshletsBuffer,
                    sceneData.MutableMeshlets,
                    UnsafeUtility.SizeOf<VividMeshlet>(),
                    "VividGPUDriven_Meshlets"
                );
                UploadStructuredBuffer(
                    ref m_SharedVertexBuffer,
                    sceneData.MutableVertices,
                    UnsafeUtility.SizeOf<VividMeshletVertex>(),
                    "VividGPUDriven_SharedVertices"
                );
                VividMeshletPositionQuantizer.Build(
                    sceneData.MutableMeshlets,
                    sceneData.MutableVertices,
                    m_ScratchPackedPositions,
                    m_ScratchMeshletPositionQuants);
                UploadStructuredBuffer(
                    ref m_SharedVertexPositionBuffer,
                    m_ScratchPackedPositions,
                    UnsafeUtility.SizeOf<uint2>(),
                    "VividGPUDriven_SharedVertexPositions"
                );
                UploadStructuredBuffer(
                    ref m_SharedMeshletPositionQuantBuffer,
                    m_ScratchMeshletPositionQuants,
                    UnsafeUtility.SizeOf<VividMeshletPositionQuant>(),
                    "VividGPUDriven_SharedMeshletPositionQuants"
                );
                UploadStructuredBuffer(
                    ref m_SharedVertexAuxBuffer,
                    sceneData.VertexAuxCount > 0 ? sceneData.MutableVertexAux : m_ScratchDefaultVertexAux,
                    UnsafeUtility.SizeOf<VividMeshletVertexAux>(),
                    "VividGPUDriven_SharedVertexAux"
                );
                UploadRawIndexBuffer(sceneData.MutableIndices);
            }
            bool boundsChanged = VSMGeometryBounds.Update(sceneData, shouldUploadStaticData);
            if (boundsChanged
                || shouldUploadInstanceData
                || shouldUploadStaticData
                || VSMLODHierarchy.Nodes?.IsValid() != true
                || VSMLODHierarchy.Roots?.IsValid() != true)
            {
                VSMLODHierarchy.Update(sceneData.MeshLODNodes, sceneData.MeshLODGroups, sceneData.Instances, boundsChanged, VSMGeometryBounds.CpuLodNodes);
            }
        }

        public void BindGlobals(CommandBuffer cmd)
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._InstanceData, InstanceDataBuffer);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._VividPrimitiveSceneDirectEnabled, 0);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MaterialData, MaterialDataBuffer);
            cmd.SetGlobalBuffer(
                VividGPUDrivenShaderIDs._DualSlabMaterialData,
                DualSlabMaterialDataBuffer);
            cmd.SetGlobalBuffer(
                VividGPUDrivenShaderIDs._MaterialParameterData,
                MaterialParameterDataBuffer);
            cmd.SetGlobalBuffer(
                VividGPUDrivenShaderIDs._MaterialResourceData,
                MaterialResourceDataBuffer);
            cmd.SetGlobalBuffer(
                VividGPUDrivenShaderIDs._MaterialRuntimeHeaders,
                MaterialRuntimeHeaderBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MaterialPrograms, MaterialProgramBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MaterialRasterBinBase, MaterialRasterBinBaseBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._SurfaceBindingData, SurfaceBindingDataBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._TerrainMaterialData, TerrainMaterialDataBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._TerrainLayerData, TerrainLayerDataBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MeshLODNodes, MeshLODNodesBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MeshLODGroups, MeshLODGroupsBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MeshLODGroupOverflow, MeshLODGroupOverflowBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._Meshlets, MeshletsBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._SharedVertexBuffer, SharedVertexBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._SharedVertexPositionBuffer, SharedVertexPositionBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._SharedMeshletPositionQuantBuffer, SharedMeshletPositionQuantBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._SharedVertexAuxBuffer, SharedVertexAuxBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._SharedIndexBuffer, SharedIndexBuffer);

            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._InstanceDataCount, InstanceCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._MaterialDataCount, MaterialCount);
            cmd.SetGlobalInteger(
                VividGPUDrivenShaderIDs._DualSlabMaterialDataCount,
                DualSlabMaterialCount);
            cmd.SetGlobalInteger(
                VividGPUDrivenShaderIDs._MaterialParameterDataCount,
                MaterialParameterLaneCount);
            cmd.SetGlobalInteger(
                VividGPUDrivenShaderIDs._MaterialResourceDataCount,
                MaterialResourceCount);
            cmd.SetGlobalInteger(
                VividGPUDrivenShaderIDs._MaterialRuntimeHeaderCount,
                MaterialRuntimeHeaderCount);
            cmd.SetGlobalInteger(
                VividGPUDrivenShaderIDs._MaterialProgramCount,
                MaterialProgramCount);
            cmd.SetGlobalInteger(
                VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                MaterialRasterBinBaseCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._SurfaceBindingDataCount, SurfaceBindingCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._TerrainMaterialDataCount, TerrainMaterialCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._TerrainLayerDataCount, TerrainLayerCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._MeshLODNodeCount, MeshLODNodeCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._MeshletCount, MeshletCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._SharedVertexCount, SharedVertexCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._SharedVertexAuxCount, SharedVertexAuxCount);
            cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._SharedIndexCount, SharedIndexCount);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
            {
                return;
            }

            VSMLODHierarchy.Dispose();
            VSMGeometryBounds.Dispose();
            m_InstanceDataBuffer?.Dispose();
            m_MaterialDataBuffer?.Dispose();
            m_DualSlabMaterialDataBuffer?.Dispose();
            m_MaterialParameterDataBuffer?.Dispose();
            m_MaterialResourceDataBuffer?.Dispose();
            m_MaterialRuntimeHeaderBuffer?.Dispose();
            m_MaterialProgramBuffer?.Dispose();
            m_MaterialRasterBinBaseBuffer?.Dispose();
            m_SurfaceBindingDataBuffer?.Dispose();
            m_TerrainMaterialDataBuffer?.Dispose();
            m_TerrainLayerDataBuffer?.Dispose();
            m_MeshLODNodesBuffer?.Dispose();
            m_MeshLODStreamingFeedbackMapBuffer?.Dispose();
            m_MeshLODGroupsBuffer?.Dispose();
            m_MeshLODGroupOverflowBuffer?.Dispose();
            MeshLODGroupCount = 0;
            m_MeshletsBuffer?.Dispose();
            m_SharedVertexBuffer?.Dispose();
            m_SharedVertexPositionBuffer?.Dispose();
            m_SharedMeshletPositionQuantBuffer?.Dispose();
            m_SharedVertexAuxBuffer?.Dispose();
            m_SharedIndexBuffer?.Dispose();

            m_InstanceDataBuffer = null;
            m_MaterialDataBuffer = null;
            m_DualSlabMaterialDataBuffer = null;
            m_MaterialParameterDataBuffer = null;
            m_MaterialResourceDataBuffer = null;
            m_MaterialRuntimeHeaderBuffer = null;
            m_MaterialProgramBuffer = null;
            m_MaterialRasterBinBaseBuffer = null;
            m_SurfaceBindingDataBuffer = null;
            m_TerrainMaterialDataBuffer = null;
            m_TerrainLayerDataBuffer = null;
            m_MeshLODNodesBuffer = null;
            m_MeshLODStreamingFeedbackMapBuffer = null;
            m_MeshLODGroupsBuffer = null;
            m_MeshLODGroupOverflowBuffer = null;
            m_MeshletsBuffer = null;
            m_SharedVertexBuffer = null;
            m_SharedVertexPositionBuffer = null;
            m_SharedMeshletPositionQuantBuffer = null;
            m_SharedVertexAuxBuffer = null;
            m_SharedIndexBuffer = null;
            m_ScratchPackedPositions.Clear();
            m_ScratchMeshletPositionQuants.Clear();
            m_PaddedIndexUploadData = Array.Empty<byte>();
            m_IsDisposed = true;
        }

        private void UploadRawIndexBuffer(List<byte> indices)
        {
            int indexCount = indices.Count;
            int alignedByteCount = AlignUp(Mathf.Max(1, indexCount), RawBufferStride);
            int rawBufferCount = alignedByteCount / RawBufferStride;
            EnsureRawBuffer(ref m_SharedIndexBuffer, rawBufferCount, "VividGPUDriven_SharedIndices");

            if (indexCount == 0)
            {
                return;
            }

            if (m_PaddedIndexUploadData.Length < alignedByteCount)
            {
                m_PaddedIndexUploadData = new byte[alignedByteCount];
            }

            indices.CopyTo(m_PaddedIndexUploadData, 0);
            if (indexCount < alignedByteCount)
            {
                Array.Clear(m_PaddedIndexUploadData, indexCount, alignedByteCount - indexCount);
            }

            SharedIndexBuffer.SetData(m_PaddedIndexUploadData, 0, 0, alignedByteCount);
        }

        private static void UploadStructuredBuffer<T>(
            ref GraphicsBuffer buffer,
            List<T> data,
            int stride,
            string bufferName
        )
            where T : struct
        {
            int count = Mathf.Max(1, data.Count);
            EnsureStructuredBuffer(ref buffer, count, stride, bufferName);

            if (data.Count > 0)
            {
                buffer.SetData(data, 0, 0, data.Count);
            }
        }

        private static void EnsureStructuredBuffer(
            ref GraphicsBuffer buffer,
            int count,
            int stride,
            string bufferName
        )
        {
            if (buffer != null && buffer.count == count && buffer.stride == stride)
            {
                return;
            }

            buffer?.Dispose();
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, stride)
            {
                name = bufferName,
            };
        }

        private static void EnsureRawBuffer(
            ref GraphicsBuffer buffer,
            int count,
            string bufferName
        )
        {
            if (buffer != null && buffer.count == count && buffer.stride == RawBufferStride)
            {
                return;
            }

            buffer?.Dispose();
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Raw, count, RawBufferStride)
            {
                name = bufferName,
            };
        }

        private static int AlignUp(int value, int alignment)
        {
            return ((value + alignment - 1) / alignment) * alignment;
        }

        private bool RequiresStaticBufferUpload(VividGPUDrivenSceneData sceneData)
        {
            return !IsStructuredBufferCompatible(m_MeshLODNodesBuffer, sceneData.MeshLODNodeCount, UnsafeUtility.SizeOf<VividMeshLODNodePacked>()) ||
                   !IsStructuredBufferCompatible(m_MeshLODGroupsBuffer, sceneData.MeshLODGroupCount, UnsafeUtility.SizeOf<VividMeshLODGroupPacked>()) ||
                   !IsStructuredBufferCompatible(m_MeshLODGroupOverflowBuffer, sceneData.MeshLODGroupOverflow.Count, UnsafeUtility.SizeOf<VividMeshLODGroupOverflow>()) ||
                   !IsStructuredBufferCompatible(m_MeshletsBuffer, sceneData.MeshletCount, UnsafeUtility.SizeOf<VividMeshlet>()) ||
                   !IsStructuredBufferCompatible(m_SharedVertexBuffer, sceneData.VertexCount, UnsafeUtility.SizeOf<VividMeshletVertex>()) ||
                   !IsStructuredBufferCompatible(m_SharedVertexPositionBuffer, sceneData.VertexCount, UnsafeUtility.SizeOf<uint2>()) ||
                   !IsStructuredBufferCompatible(m_SharedMeshletPositionQuantBuffer, sceneData.MeshletCount, UnsafeUtility.SizeOf<VividMeshletPositionQuant>()) ||
                   !IsStructuredBufferCompatible(m_SharedVertexAuxBuffer, sceneData.VertexAuxCount > 0 ? sceneData.VertexAuxCount : 1, UnsafeUtility.SizeOf<VividMeshletVertexAux>()) ||
                   !IsRawBufferCompatible(m_SharedIndexBuffer, sceneData.IndexCount);
        }

        private bool RequiresInstanceBufferUpload(VividGPUDrivenSceneData sceneData)
        {
            return !IsStructuredBufferCompatible(m_InstanceDataBuffer, sceneData.InstanceCount, UnsafeUtility.SizeOf<VividInstanceData>());
        }

        private bool RequiresMaterialBufferUpload(VividGPUDrivenSceneData sceneData)
        {
            return !IsStructuredBufferCompatible(m_MaterialDataBuffer, sceneData.MaterialCount, UnsafeUtility.SizeOf<VividMaterialData>()) ||
                   !IsStructuredBufferCompatible(
                       m_DualSlabMaterialDataBuffer,
                       sceneData.DualSlabMaterialCount,
                       UnsafeUtility.SizeOf<VividDualSlabMaterialData>()) ||
                   !IsStructuredBufferCompatible(
                       m_MaterialParameterDataBuffer,
                       sceneData.MaterialParameterLaneCount,
                       UnsafeUtility.SizeOf<uint4>()) ||
                   !IsStructuredBufferCompatible(
                       m_MaterialResourceDataBuffer,
                       sceneData.MaterialResourceCount,
                       UnsafeUtility.SizeOf<VividMaterialResourceData>()) ||
                   !IsStructuredBufferCompatible(
                       m_MaterialRuntimeHeaderBuffer,
                       sceneData.MaterialRuntimeHeaderCount,
                       UnsafeUtility.SizeOf<VividMaterialRuntimeHeader>()) ||
                   !IsStructuredBufferCompatible(
                       m_MaterialProgramBuffer,
                       sceneData.MaterialProgramCount,
                       UnsafeUtility.SizeOf<VividMaterialProgramData>()) ||
                   !IsStructuredBufferCompatible(
                       m_MaterialRasterBinBaseBuffer,
                       sceneData.MaterialRasterBinBaseCount,
                       sizeof(uint)) ||
                   !IsStructuredBufferCompatible(
                       m_SurfaceBindingDataBuffer,
                       sceneData.SurfaceBindingCount,
                       UnsafeUtility.SizeOf<VividSurfaceBindingData>()) ||
                   !IsStructuredBufferCompatible(
                       m_TerrainMaterialDataBuffer,
                       sceneData.TerrainMaterialCount,
                       UnsafeUtility.SizeOf<VividTerrainMaterialData>()) ||
                   !IsStructuredBufferCompatible(
                       m_TerrainLayerDataBuffer,
                       sceneData.TerrainLayerCount,
                       UnsafeUtility.SizeOf<VividTerrainLayerGPUData>());
        }

        private static bool IsStructuredBufferCompatible(GraphicsBuffer buffer, int count, int stride)
        {
            return buffer != null &&
                   buffer.target == GraphicsBuffer.Target.Structured &&
                   buffer.count == Mathf.Max(1, count) &&
                   buffer.stride == stride;
        }

        private static bool IsRawBufferCompatible(GraphicsBuffer buffer, int byteCount)
        {
            int alignedByteCount = AlignUp(Mathf.Max(1, byteCount), RawBufferStride);
            int rawBufferCount = alignedByteCount / RawBufferStride;
            return buffer != null &&
                   buffer.target == GraphicsBuffer.Target.Raw &&
                   buffer.count == rawBufferCount &&
                   buffer.stride == RawBufferStride;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
            {
                throw new ObjectDisposedException(nameof(VividGPUDrivenBufferSet));
            }
        }
    }
}
