using System;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Assertions;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    internal static partial class VividMeshletCollectionBuilder
    {
        internal readonly struct RawMeshInput
        {
            public RawMeshInput(
                string sourceMeshName,
                Vector3[] positions,
                Vector3[] normals,
                Vector4[] tangents,
                Vector2[] uvs,
                uint[] indices,
                Bounds bounds)
            {
                SourceMeshName = sourceMeshName ?? string.Empty;
                Positions = positions;
                Normals = normals;
                Tangents = tangents;
                UVs = uvs;
                Indices = indices;
                Bounds = bounds;
            }

            public string SourceMeshName { get; }

            public Vector3[] Positions { get; }

            public Vector3[] Normals { get; }

            public Vector4[] Tangents { get; }

            public Vector2[] UVs { get; }

            public uint[] Indices { get; }

            public Bounds Bounds { get; }
        }

        internal sealed class BuiltPayload
        {
            public string SourceMeshGUID;
            public long SourceMeshLocalFileID;
            public string SourceMeshName;
            public int SourceSubmeshIndex;
            public Bounds Bounds;
            public int LeafMeshletCount;
            public int MeshLODLevelCount;
            public int[] MeshLODLevelNodeCounts;
            public VividMeshLODNodePacked[] MeshLODNodes;
            public VividMeshLODGroup[] MeshLODGroups;
            public VividMeshlet[] Meshlets;
            public VividMeshletVertex[] VertexBuffer;
            public byte[] IndexBuffer;
            public VividMeshletVertexAux[] VertexAuxBuffer;
        }

        internal static void ApplyBuiltPayload(
            VividMeshletCollectionAsset meshletCollection,
            BuiltPayload payload)
        {
            if (meshletCollection == null)
            {
                throw new ArgumentNullException(nameof(meshletCollection));
            }

            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            meshletCollection.SourceMeshGUID = payload.SourceMeshGUID ?? string.Empty;
            meshletCollection.SourceMeshLocalFileID = payload.SourceMeshLocalFileID;
            meshletCollection.SourceMeshName = payload.SourceMeshName ?? string.Empty;
            meshletCollection.SourceSubmeshIndex = payload.SourceSubmeshIndex;
            meshletCollection.Bounds = payload.Bounds;
            meshletCollection.LeafMeshletCount = payload.LeafMeshletCount;
            meshletCollection.MeshLODLevelCount = payload.MeshLODLevelCount;
            meshletCollection.SetMeshData(
                payload.MeshLODLevelNodeCounts,
                payload.MeshLODNodes,
                payload.MeshLODGroups,
                payload.Meshlets,
                payload.VertexBuffer,
                payload.IndexBuffer,
                payload.VertexAuxBuffer);
            meshletCollection.MarkChanged();
        }

        /// <summary>
        /// Thread-safe meshlet LOD builder operating purely on raw CPU arrays (no Unity Mesh or JobHandle.Schedule),
        /// suitable for background worker threads.
        /// </summary>
        internal static unsafe BuiltPayload BuildFromRawData(
            in RawMeshInput input,
            in Parameters parameters)
        {
            if (input.Positions == null || input.Positions.Length == 0)
            {
                throw new ArgumentException("Raw mesh input requires at least one vertex.", nameof(input));
            }

            if (input.Indices == null || input.Indices.Length == 0)
            {
                throw new ArgumentException("Raw mesh input requires at least one index.", nameof(input));
            }

            if (!math.isfinite(parameters.NormalWeight) || parameters.NormalWeight < 0f
                || !math.isfinite(parameters.UVWeight) || parameters.UVWeight < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(parameters), "Attribute weights must be finite and nonnegative.");
            }

            const Allocator allocator = Allocator.Persistent;
            int vertexCount = input.Positions.Length;
            int indexCountTotal = input.Indices.Length;

            using var quantizedPositions = new NativeArray<float>(vertexCount * 3, allocator);
            float3* quantizedPositionPtr = (float3*) quantizedPositions.GetUnsafePtr();
            for (int i = 0; i < vertexCount; i++)
            {
                Vector3 pos = input.Positions[i];
                quantizedPositionPtr[i] = VividMeshletVertexPacking.QuantizePosition(new float3(pos.x, pos.y, pos.z));
            }

            bool hasNormals = input.Normals != null && input.Normals.Length == vertexCount;
            using var normalData = hasNormals
                ? new NativeArray<float>(vertexCount * 3, allocator)
                : default;
            if (hasNormals)
            {
                float3* dstNormal = (float3*) normalData.GetUnsafePtr();
                for (int i = 0; i < vertexCount; i++)
                {
                    Vector3 n = input.Normals[i];
                    dstNormal[i] = new float3(n.x, n.y, n.z);
                }
            }

            bool hasTangents = input.Tangents != null && input.Tangents.Length == vertexCount;
            using var tangentData = hasTangents
                ? new NativeArray<float>(vertexCount * 4, allocator)
                : default;
            if (hasTangents)
            {
                float4* dstTangent = (float4*) tangentData.GetUnsafePtr();
                for (int i = 0; i < vertexCount; i++)
                {
                    Vector4 t = input.Tangents[i];
                    dstTangent[i] = new float4(t.x, t.y, t.z, t.w);
                }
            }

            bool hasUVs = input.UVs != null && input.UVs.Length == vertexCount;
            using var uvData = hasUVs
                ? new NativeArray<float>(vertexCount * 2, allocator)
                : default;
            if (hasUVs)
            {
                float2* dstUV = (float2*) uvData.GetUnsafePtr();
                for (int i = 0; i < vertexCount; i++)
                {
                    Vector2 uv = input.UVs[i];
                    dstUV[i] = new float2(uv.x, uv.y);
                }
            }

            using var allIndexData = new NativeArray<uint>(indexCountTotal, allocator);
            fixed (uint* srcIdx = input.Indices)
            {
                UnsafeUtility.MemCpy(allIndexData.GetUnsafePtr(), srcIdx, (long) indexCountTotal * sizeof(uint));
            }

            NativeArray<uint> workingIndices = allIndexData;
            bool ownsWorkingIndices = false;
            var meshLODLevels = new NativeList<MeshLODNodeLevel>(allocator);

            try
            {
                if (parameters.OptimizeVertexCache)
                {
                    workingIndices = VividMeshOptimizer.OptimizeVertexCache(allocator, allIndexData, (uint) vertexCount);
                    ownsWorkingIndices = true;
                }

                const uint positionOffset = 0u;
                const uint positionStride = 12u;
                uint normalOffset = hasNormals ? 0u : uint.MaxValue;
                uint normalStride = hasNormals ? 12u : 0u;
                uint tangentOffset = hasTangents ? 0u : uint.MaxValue;
                uint tangentStride = hasTangents ? 16u : 0u;
                uint uvOffset = hasUVs ? 0u : uint.MaxValue;
                uint uvStride = hasUVs ? 8u : 0u;

                VividMeshOptimizer.MeshletGenerationParams generationParams = VividMeshletCollectionAsset.MeshletGenerationParams;
                VividMeshOptimizer.MeshletBuildResults mainBuildResults = VividMeshOptimizer.BuildMeshlets(
                    allocator,
                    quantizedPositions,
                    positionOffset,
                    positionStride,
                    workingIndices,
                    generationParams);

                var topLOD = new MeshLODNodeLevel
                {
                    Nodes = new NativeArray<MeshLODNode>(mainBuildResults.Meshlets.Length, allocator),
                    MeshletsNodeLists = new NativeArray<MeshLODNodeLevel.MeshletNodeList>(1, allocator)
                    {
                        [0] = new MeshLODNodeLevel.MeshletNodeList
                        {
                            MeshletBuildResults = mainBuildResults,
                        },
                    },
                };

                for (int meshletIndex = 0; meshletIndex < topLOD.Nodes.Length; meshletIndex++)
                {
                    meshopt_Meshlet meshlet = mainBuildResults.Meshlets[meshletIndex];
                    meshopt_Bounds bounds = VividMeshOptimizer.ComputeMeshletBounds(
                        mainBuildResults,
                        meshletIndex,
                        quantizedPositions,
                        positionOffset,
                        positionStride);

                    topLOD.TriangleCount += meshlet.TriangleCount;
                    topLOD.Nodes[meshletIndex] = new MeshLODNode
                    {
                        MeshletNodeListIndex = 0,
                        MeshletIndex = meshletIndex,
                        ChildGroupIndex = -1,
                        Error = 0.0f,
                        Bounds = math.float4(bounds.Center[0], bounds.Center[1], bounds.Center[2], bounds.Radius),
                    };
                }

                meshLODLevels.Add(topLOD);

                var vertexLayout = new VividMeshOptimizer.VertexLayout
                {
                    Vertices = quantizedPositions,
                    PositionOffset = positionOffset,
                    PositionStride = positionStride,
                    UV = uvData,
                    UVOffset = uvOffset,
                    UVStride = uvStride,
                    Normals = normalData,
                    NormalOffset = normalOffset,
                    NormalStride = normalStride,
                    NormalWeight = parameters.NormalWeight,
                    UVWeight = ComputeUVWeight(allIndexData, uvData, uvOffset, uvStride, parameters.UVWeight),
                };

                if (parameters.MaxMeshLODLevelCount == 1)
                {
                    FinalizeSingleLODLevel(meshLODLevels, allocator);
                }
                else
                {
                    BuildLodGraph(
                        meshLODLevels,
                        allocator,
                        vertexLayout,
                        generationParams,
                        parameters,
                        meshData: default,
                        hasMeshData: false,
                        allIndexData,
                        allIndexData,
                        subMeshIndex: 0);
                }

                int totalMeshLODNodes = 0;
                int totalMeshlets = 0;
                int totalVertices = 0;
                int totalIndices = 0;

                foreach (MeshLODNodeLevel level in meshLODLevels)
                {
                    foreach (NativeList<int> levelGroup in level.Groups)
                    {
                        totalMeshLODNodes += levelGroup.Length;
                        totalMeshlets += levelGroup.Length;
                        foreach (int nodeIndex in levelGroup)
                        {
                            MeshLODNode node = level.Nodes[nodeIndex];
                            VividMeshOptimizer.MeshletBuildResults meshletBuildResults =
                                level.MeshletsNodeLists[node.MeshletNodeListIndex].MeshletBuildResults;
                            meshopt_Meshlet meshlet = meshletBuildResults.Meshlets[node.MeshletIndex];
                            totalVertices += (int) meshlet.VertexCount;
                            totalIndices += (int) (meshlet.TriangleCount * 3);
                        }
                    }
                }

                if (totalMeshLODNodes > VividMeshletComputeShaders.MaxMeshLODNodesPerInstance)
                {
                    parameters.LogErrorHandler?.Invoke(
                        $"Mesh LOD node count exceeds the limit: {totalMeshLODNodes}/{VividMeshletComputeShaders.MaxMeshLODNodesPerInstance}.");
                }

                var meshLODLevelNodeCounts = new int[meshLODLevels.Length];
                var lodTable = new VividMeshLODGroupTable();
                lodTable.Nodes.Capacity = totalMeshLODNodes;
                var meshlets = new VividMeshlet[totalMeshlets];
                var vertexBuffer = new VividMeshletVertex[totalVertices];
                var indexBuffer = new byte[totalIndices];

                fixed (VividMeshlet* pDestinationMeshlets = meshlets)
                fixed (VividMeshletVertex* pDestinationVertices = vertexBuffer)
                fixed (byte* pIndexBuffer = indexBuffer)
                {
                    byte* pPositionData = (byte*) quantizedPositions.GetUnsafeReadOnlyPtr();
                    byte* pNormalData = hasNormals ? (byte*) normalData.GetUnsafeReadOnlyPtr() : null;
                    byte* pTangentData = hasTangents ? (byte*) tangentData.GetUnsafeReadOnlyPtr() : null;
                    byte* pUVData = hasUVs ? (byte*) uvData.GetUnsafeReadOnlyPtr() : null;

                    uint meshletWriteOffset = 0;
                    uint vertexWriteOffset = 0;
                    uint indexWriteOffset = 0;

                    for (int levelIndex = 0; levelIndex < meshLODLevels.Length; levelIndex++)
                    {
                        MeshLODNodeLevel level = meshLODLevels[levelIndex];
                        int levelMeshLODNodeCount = 0;
                        foreach (NativeList<int> group in level.Groups)
                        {
                            levelMeshLODNodeCount += group.Length;
                        }

                        meshLODLevelNodeCounts[levelIndex] = levelMeshLODNodeCount;

                        foreach (NativeList<int> group in level.Groups)
                        {
                            for (int index = 0; index < group.Length; index++)
                            {
                                int nodeIndex = group[index];
                                MeshLODNode node = level.Nodes[nodeIndex];
                                lodTable.Add(VividMeshletMetadataPacking.PackMeshLODNode(
                                    node.Bounds,
                                    node.ParentBounds,
                                    node.ParentError,
                                    node.Error,
                                    meshletWriteOffset + (uint) index,
                                    1u,
                                    (uint) levelIndex));
                            }

                            foreach (int nodeIndex in group)
                            {
                                MeshLODNode node = level.Nodes[nodeIndex];
                                MeshLODNodeLevel.MeshletNodeList meshletNodeList = level.MeshletsNodeLists[node.MeshletNodeListIndex];
                                VividMeshOptimizer.MeshletBuildResults meshletBuildResults = meshletNodeList.MeshletBuildResults;
                                ref readonly meshopt_Meshlet meshoptMeshlet = ref meshletBuildResults.Meshlets.ElementAtRefReadonly(node.MeshletIndex);
                                bool hasPositionOverrides = meshletNodeList.PositionOverrides.IsCreated;
                                meshopt_Bounds meshoptBounds = hasPositionOverrides
                                    ? VividMeshOptimizer.ComputeMeshletBounds(
                                        meshletBuildResults,
                                        node.MeshletIndex,
                                        meshletNodeList.PositionOverrides)
                                    : VividMeshOptimizer.ComputeMeshletBounds(
                                        meshletBuildResults,
                                        node.MeshletIndex,
                                        quantizedPositions,
                                        positionOffset,
                                        positionStride);

                                pDestinationMeshlets[meshletWriteOffset++] = VividMeshletMetadataPacking.PackMeshlet(
                                    vertexWriteOffset,
                                    indexWriteOffset,
                                    meshoptMeshlet.VertexCount,
                                    meshoptMeshlet.TriangleCount,
                                    math.float4(
                                        meshoptBounds.Center[0],
                                        meshoptBounds.Center[1],
                                        meshoptBounds.Center[2],
                                        meshoptBounds.Radius),
                                    math.float3(
                                        meshoptBounds.ConeAxis[0],
                                        meshoptBounds.ConeAxis[1],
                                        meshoptBounds.ConeAxis[2]),
                                    meshoptBounds.ConeCutoff);

                                var writeJob = new WriteVerticesJob
                                {
                                    PositionPtr = pPositionData,
                                    PositionStride = positionStride,
                                    PositionOffset = positionOffset,
                                    PositionOverridePtr = hasPositionOverrides
                                        ? (float3*) meshletNodeList.PositionOverrides.GetUnsafeReadOnlyPtr()
                                        : null,
                                    NormalPtr = pNormalData,
                                    NormalStride = normalStride,
                                    NormalOffset = normalOffset,
                                    TangentPtr = pTangentData,
                                    TangentStride = tangentStride,
                                    TangentOffset = tangentOffset,
                                    UVPtr = pUVData,
                                    UVStride = uvStride,
                                    UVOffset = uvOffset,
                                    ColorPtr = null,
                                    ColorStride = 0u,
                                    ColorOffset = uint.MaxValue,
                                    ColorFormat = VertexAttributeFormat.UNorm8,
                                    ColorDimension = 0,
                                    UV1Ptr = null,
                                    UV1Stride = 0u,
                                    UV1Offset = uint.MaxValue,
                                    UV1Format = VertexAttributeFormat.Float32,
                                    UV1Dimension = 0,
                                    MeshletBuildResults = meshletBuildResults,
                                    MeshletIndex = node.MeshletIndex,
                                    DestinationPtr = pDestinationVertices + vertexWriteOffset,
                                    DestinationAuxPtr = null,
                                };
                                int meshletVertCount = (int) meshoptMeshlet.VertexCount;
                                for (int v = 0; v < meshletVertCount; v++)
                                {
                                    writeJob.Execute(v);
                                }

                                vertexWriteOffset += meshoptMeshlet.VertexCount;

                                uint indexCount = meshoptMeshlet.TriangleCount * 3;
                                UnsafeUtility.MemCpy(
                                    pIndexBuffer + indexWriteOffset,
                                    (byte*) meshletBuildResults.Indices.GetUnsafeReadOnlyPtr() + meshoptMeshlet.TriangleOffset,
                                    indexCount * sizeof(byte));
                                indexWriteOffset += indexCount;
                            }
                        }
                    }
                }

                return new BuiltPayload
                {
                    SourceMeshGUID = parameters.SourceMeshGUID ?? string.Empty,
                    SourceMeshLocalFileID = parameters.SourceMeshLocalFileID,
                    SourceMeshName = input.SourceMeshName,
                    SourceSubmeshIndex = 0,
                    Bounds = VividMeshletVertexPacking.ExpandBoundsForQuantization(input.Bounds),
                    LeafMeshletCount = mainBuildResults.Meshlets.Length,
                    MeshLODLevelCount = meshLODLevels.Length,
                    MeshLODLevelNodeCounts = meshLODLevelNodeCounts,
                    MeshLODNodes = lodTable.Nodes.ToArray(),
                    MeshLODGroups = lodTable.Groups.ToArray(),
                    Meshlets = meshlets,
                    VertexBuffer = vertexBuffer,
                    IndexBuffer = indexBuffer,
                    VertexAuxBuffer = Array.Empty<VividMeshletVertexAux>(),
                };
            }
            finally
            {
                foreach (MeshLODNodeLevel level in meshLODLevels)
                {
                    level.Dispose();
                }

                meshLODLevels.Dispose();
                if (ownsWorkingIndices)
                {
                    workingIndices.Dispose();
                }
            }
        }

        public static unsafe void Generate(VividMeshletCollectionAsset meshletCollection, in Parameters parameters)
        {
            if (meshletCollection == null)
            {
                throw new ArgumentNullException(nameof(meshletCollection));
            }

            if (parameters.Mesh == null)
            {
                throw new ArgumentNullException(nameof(parameters.Mesh));
            }
            if (!math.isfinite(parameters.NormalWeight) || parameters.NormalWeight < 0f
                || !math.isfinite(parameters.UVWeight) || parameters.UVWeight < 0f)
                throw new ArgumentOutOfRangeException(nameof(parameters), "Attribute weights must be finite and nonnegative.");

            if (parameters.Mesh.subMeshCount <= 0)
            {
                throw new InvalidOperationException($"Mesh '{parameters.Mesh.name}' has no submeshes.");
            }

            int subMeshIndex = math.clamp(parameters.SubMeshIndex, 0, parameters.Mesh.subMeshCount - 1);

            meshletCollection.SourceMeshGUID = parameters.SourceMeshGUID ?? string.Empty;
            meshletCollection.SourceMeshLocalFileID = parameters.SourceMeshLocalFileID;
            meshletCollection.SourceMeshName = parameters.Mesh.name;
            meshletCollection.SourceSubmeshIndex = subMeshIndex;

            using Mesh.MeshDataArray dataArray = Mesh.AcquireReadOnlyMeshData(parameters.Mesh);
            Mesh.MeshData data = dataArray[0];
            SubMeshDescriptor subMeshDescriptor = data.GetSubMesh(subMeshIndex);
            if (subMeshDescriptor.indexCount <= 0)
            {
                throw new InvalidOperationException($"Submesh {subMeshIndex} on mesh '{parameters.Mesh.name}' has no indices.");
            }

            meshletCollection.Bounds = VividMeshletVertexPacking.ExpandBoundsForQuantization(subMeshDescriptor.bounds);

            int positionStream = data.GetVertexAttributeStream(VertexAttribute.Position);
            if (positionStream < 0)
            {
                throw new InvalidOperationException($"Mesh '{parameters.Mesh.name}' is missing position data.");
            }

            uint positionStride = (uint) data.GetVertexBufferStride(positionStream);
            uint positionOffset = (uint) data.GetVertexAttributeOffset(VertexAttribute.Position);
            NativeArray<float> positionData = data.GetVertexData<float>(positionStream);

            using var quantizedPositions = new NativeArray<float>(data.vertexCount * 3, Allocator.TempJob);
            float3* quantizedPositionPtr = (float3*) quantizedPositions.GetUnsafePtr();
            byte* originalPositionPtr = (byte*) positionData.GetUnsafeReadOnlyPtr() + positionOffset;
            for (int i = 0; i < data.vertexCount; i++)
            {
                quantizedPositionPtr[i] = VividMeshletVertexPacking.QuantizePosition(
                    *(float3*) (originalPositionPtr + i * positionStride));
            }
            positionData = quantizedPositions;
            positionOffset = 0;
            positionStride = 12;

            int normalStream = data.GetVertexAttributeStream(VertexAttribute.Normal);
            NativeArray<float> normalData = normalStream >= 0 ? data.GetVertexData<float>(normalStream) : default;
            uint normalStride = normalStream >= 0 ? (uint) data.GetVertexBufferStride(normalStream) : 0u;
            uint normalOffset = GetVertexAttributeOffsetOrMax(data, VertexAttribute.Normal);

            int tangentStream = data.GetVertexAttributeStream(VertexAttribute.Tangent);
            NativeArray<float> tangentData = tangentStream >= 0 ? data.GetVertexData<float>(tangentStream) : default;
            uint tangentStride = tangentStream >= 0 ? (uint) data.GetVertexBufferStride(tangentStream) : 0u;
            uint tangentOffset = GetVertexAttributeOffsetOrMax(data, VertexAttribute.Tangent);

            int uvStream = data.GetVertexAttributeStream(VertexAttribute.TexCoord0);
            NativeArray<float> uvData = uvStream >= 0 ? data.GetVertexData<float>(uvStream) : default;
            uint uvStride = uvStream >= 0 ? (uint) data.GetVertexBufferStride(uvStream) : 0u;
            uint uvOffset = GetVertexAttributeOffsetOrMax(data, VertexAttribute.TexCoord0);

            int colorStream = data.GetVertexAttributeStream(VertexAttribute.Color);
            NativeArray<byte> colorData = colorStream >= 0 ? data.GetVertexData<byte>(colorStream) : default;
            uint colorStride = colorStream >= 0 ? (uint) data.GetVertexBufferStride(colorStream) : 0u;
            uint colorOffset = GetVertexAttributeOffsetOrMax(data, VertexAttribute.Color);
            VertexAttributeFormat colorFormat = colorStream >= 0
                ? data.GetVertexAttributeFormat(VertexAttribute.Color)
                : VertexAttributeFormat.UNorm8;
            int colorDimension = colorStream >= 0
                ? data.GetVertexAttributeDimension(VertexAttribute.Color)
                : 0;

            int uv1Stream = data.GetVertexAttributeStream(VertexAttribute.TexCoord1);
            NativeArray<byte> uv1Data = uv1Stream >= 0 ? data.GetVertexData<byte>(uv1Stream) : default;
            uint uv1Stride = uv1Stream >= 0 ? (uint) data.GetVertexBufferStride(uv1Stream) : 0u;
            uint uv1Offset = GetVertexAttributeOffsetOrMax(data, VertexAttribute.TexCoord1);
            VertexAttributeFormat uv1Format = uv1Stream >= 0
                ? data.GetVertexAttributeFormat(VertexAttribute.TexCoord1)
                : VertexAttributeFormat.Float32;
            int uv1Dimension = uv1Stream >= 0
                ? data.GetVertexAttributeDimension(VertexAttribute.TexCoord1)
                : 0;
            bool hasVertexAuxData = (colorStream >= 0 && colorDimension >= 3) || (uv1Stream >= 0 && uv1Dimension >= 2);

            NativeArray<uint> allIndexData = CopyIndexDataToUInt32(data, Allocator.TempJob);
            NativeArray<uint> subMeshIndices = allIndexData.GetSubArray(subMeshDescriptor.indexStart, subMeshDescriptor.indexCount);
            if (subMeshDescriptor.baseVertex != 0)
            {
                uint baseVertex = (uint) subMeshDescriptor.baseVertex;
                for (int index = 0; index < subMeshIndices.Length; index++)
                {
                    subMeshIndices[index] += baseVertex;
                }
            }

            NativeArray<uint> workingIndices = subMeshIndices;
            bool ownsWorkingIndices = false;
            if (parameters.OptimizeVertexCache)
            {
                workingIndices = VividMeshOptimizer.OptimizeVertexCache(Allocator.TempJob, subMeshIndices, (uint) data.vertexCount);
                ownsWorkingIndices = true;
            }

            VividMeshOptimizer.MeshletGenerationParams generationParams = VividMeshletCollectionAsset.MeshletGenerationParams;
            const Allocator allocator = Allocator.TempJob;
            VividMeshOptimizer.MeshletBuildResults mainBuildResults = VividMeshOptimizer.BuildMeshlets(
                allocator,
                positionData,
                positionOffset,
                positionStride,
                workingIndices,
                generationParams
            );

            var meshLODLevels = new NativeList<MeshLODNodeLevel>(allocator);
            var topLOD = new MeshLODNodeLevel
            {
                Nodes = new NativeArray<MeshLODNode>(mainBuildResults.Meshlets.Length, allocator),
                MeshletsNodeLists = new NativeArray<MeshLODNodeLevel.MeshletNodeList>(1, allocator)
                {
                    [0] = new MeshLODNodeLevel.MeshletNodeList
                    {
                        MeshletBuildResults = mainBuildResults,
                    },
                },
            };

            for (int meshletIndex = 0; meshletIndex < topLOD.Nodes.Length; meshletIndex++)
            {
                VividMeshOptimizer.MeshletBuildResults meshletBuildResults = topLOD.MeshletsNodeLists[0].MeshletBuildResults;
                meshopt_Meshlet meshlet = meshletBuildResults.Meshlets[meshletIndex];
                meshopt_Bounds bounds = VividMeshOptimizer.ComputeMeshletBounds(
                    meshletBuildResults,
                    meshletIndex,
                    positionData,
                    positionOffset,
                    positionStride
                );

                topLOD.TriangleCount += meshlet.TriangleCount;
                topLOD.Nodes[meshletIndex] = new MeshLODNode
                {
                    MeshletNodeListIndex = 0,
                    MeshletIndex = meshletIndex,
                    ChildGroupIndex = -1,
                    Error = 0.0f,
                    Bounds = math.float4(bounds.Center[0], bounds.Center[1], bounds.Center[2], bounds.Radius),
                };
            }

            meshLODLevels.Add(topLOD);

            var vertexLayout = new VividMeshOptimizer.VertexLayout
            {
                Vertices = positionData,
                PositionOffset = positionOffset,
                PositionStride = positionStride,
                UV = uvData,
                UVOffset = uvOffset,
                UVStride = uvStride,
                Normals = normalData,
                NormalOffset = normalOffset,
                NormalStride = normalStride,
                NormalWeight = parameters.NormalWeight,
                // One density normalization per source submesh, reused at every LOD.
                UVWeight = ComputeUVWeight(subMeshIndices, uvData, uvOffset, uvStride, parameters.UVWeight),
            };
            if (parameters.MaxMeshLODLevelCount == 1)
            {
                FinalizeSingleLODLevel(meshLODLevels, allocator);
            }
            else
            {
                BuildLodGraph(
                    meshLODLevels,
                    allocator,
                    vertexLayout,
                    generationParams,
                    parameters,
                    data,
                    hasMeshData: true,
                    allIndexData,
                    subMeshIndices,
                    subMeshIndex);
            }

            int totalMeshLODNodes = 0;
            int totalMeshlets = 0;
            int totalVertices = 0;
            int totalIndices = 0;

            foreach (MeshLODNodeLevel level in meshLODLevels)
            {
                foreach (NativeList<int> levelGroup in level.Groups)
                {
                    totalMeshLODNodes += levelGroup.Length;
                    totalMeshlets += levelGroup.Length;

                    foreach (int nodeIndex in levelGroup)
                    {
                        MeshLODNode node = level.Nodes[nodeIndex];
                        MeshLODNodeLevel.MeshletNodeList meshletNodeList = level.MeshletsNodeLists[node.MeshletNodeListIndex];
                        VividMeshOptimizer.MeshletBuildResults meshletBuildResults = meshletNodeList.MeshletBuildResults;
                        meshopt_Meshlet meshlet = meshletBuildResults.Meshlets[node.MeshletIndex];
                        totalVertices += (int) meshlet.VertexCount;
                        totalIndices += (int) (meshlet.TriangleCount * 3);
                    }
                }
            }

            if (totalMeshLODNodes > VividMeshletComputeShaders.MaxMeshLODNodesPerInstance)
            {
                parameters.LogErrorHandler?.Invoke(
                    $"Mesh LOD node count exceeds the limit: {totalMeshLODNodes}/{VividMeshletComputeShaders.MaxMeshLODNodesPerInstance}."
                );
            }

            meshletCollection.LeafMeshletCount = mainBuildResults.Meshlets.Length;
            meshletCollection.MeshLODLevelCount = meshLODLevels.Length;

            var meshLODLevelNodeCounts = new int[meshLODLevels.Length];
            var lodTable = new VividMeshLODGroupTable();
            lodTable.Nodes.Capacity = totalMeshLODNodes;
            var meshlets = new VividMeshlet[totalMeshlets];
            var vertexBuffer = new VividMeshletVertex[totalVertices];
            var vertexAuxBuffer = hasVertexAuxData
                ? new VividMeshletVertexAux[totalVertices]
                : Array.Empty<VividMeshletVertexAux>();
            var indexBuffer = new byte[totalIndices];

            var jobHandles = new NativeList<JobHandle>(Allocator.Temp);

            fixed (VividMeshlet* pDestinationMeshlets = meshlets)
            fixed (VividMeshletVertex* pDestinationVertices = vertexBuffer)
            fixed (VividMeshletVertexAux* pDestinationAux = vertexAuxBuffer)
            fixed (byte* pIndexBuffer = indexBuffer)
            {
                byte* pPositionData = (byte*) positionData.GetUnsafeReadOnlyPtr();
                byte* pNormalData = normalData.IsCreated ? (byte*) normalData.GetUnsafeReadOnlyPtr() : null;
                byte* pTangentData = tangentData.IsCreated ? (byte*) tangentData.GetUnsafeReadOnlyPtr() : null;
                byte* pUVData = uvData.IsCreated ? (byte*) uvData.GetUnsafeReadOnlyPtr() : null;
                byte* pColorData = colorData.IsCreated ? (byte*) colorData.GetUnsafeReadOnlyPtr() : null;
                byte* pUV1Data = uv1Data.IsCreated ? (byte*) uv1Data.GetUnsafeReadOnlyPtr() : null;

                uint meshletWriteOffset = 0;
                uint vertexWriteOffset = 0;
                uint indexWriteOffset = 0;

                for (int levelIndex = 0; levelIndex < meshLODLevels.Length; levelIndex++)
                {
                    MeshLODNodeLevel level = meshLODLevels[levelIndex];
                    int levelMeshLODNodeCount = 0;
                    foreach (NativeList<int> group in level.Groups)
                    {
                        levelMeshLODNodeCount += group.Length;
                    }

                    meshLODLevelNodeCounts[levelIndex] = levelMeshLODNodeCount;

                    foreach (NativeList<int> group in level.Groups)
                    {
                        foreach (int nodeIndex in group)
                        {
                            if (levelIndex != 0)
                            {
                                Assert.IsTrue(level.Nodes[nodeIndex].Error <= level.Nodes[nodeIndex].ParentError);
                            }
                        }

                        for (int index = 0; index < group.Length; index++)
                        {
                            int nodeIndex = group[index];
                            MeshLODNode node = level.Nodes[nodeIndex];

                            lodTable.Add(VividMeshletMetadataPacking.PackMeshLODNode(
                                node.Bounds,
                                node.ParentBounds,
                                node.ParentError,
                                node.Error,
                                meshletWriteOffset + (uint) index,
                                1u,
                                (uint) levelIndex));
                        }

                        foreach (int nodeIndex in group)
                        {
                            MeshLODNode node = level.Nodes[nodeIndex];
                            MeshLODNodeLevel.MeshletNodeList meshletNodeList = level.MeshletsNodeLists[node.MeshletNodeListIndex];
                            VividMeshOptimizer.MeshletBuildResults meshletBuildResults = meshletNodeList.MeshletBuildResults;
                            ref readonly meshopt_Meshlet meshoptMeshlet = ref meshletBuildResults.Meshlets.ElementAtRefReadonly(node.MeshletIndex);
                            bool hasPositionOverrides = meshletNodeList.PositionOverrides.IsCreated;
                            meshopt_Bounds meshoptBounds = hasPositionOverrides
                                ? VividMeshOptimizer.ComputeMeshletBounds(
                                    meshletBuildResults,
                                    node.MeshletIndex,
                                    meshletNodeList.PositionOverrides)
                                : VividMeshOptimizer.ComputeMeshletBounds(
                                    meshletBuildResults,
                                    node.MeshletIndex,
                                    positionData,
                                    positionOffset,
                                    positionStride
                                );

                            pDestinationMeshlets[meshletWriteOffset++] = VividMeshletMetadataPacking.PackMeshlet(
                                vertexWriteOffset,
                                indexWriteOffset,
                                meshoptMeshlet.VertexCount,
                                meshoptMeshlet.TriangleCount,
                                math.float4(
                                    meshoptBounds.Center[0],
                                    meshoptBounds.Center[1],
                                    meshoptBounds.Center[2],
                                    meshoptBounds.Radius
                                ),
                                math.float3(
                                    meshoptBounds.ConeAxis[0],
                                    meshoptBounds.ConeAxis[1],
                                    meshoptBounds.ConeAxis[2]
                                ),
                                meshoptBounds.ConeCutoff);

                            jobHandles.Add(new WriteVerticesJob
                            {
                                PositionPtr = pPositionData,
                                PositionStride = positionStride,
                                PositionOffset = positionOffset,
                                PositionOverridePtr = hasPositionOverrides
                                    ? (float3*) meshletNodeList.PositionOverrides.GetUnsafeReadOnlyPtr()
                                    : null,
                                NormalPtr = pNormalData,
                                NormalStride = normalStride,
                                NormalOffset = normalOffset,
                                TangentPtr = pTangentData,
                                TangentStride = tangentStride,
                                TangentOffset = tangentOffset,
                                UVPtr = pUVData,
                                UVStride = uvStride,
                                UVOffset = uvOffset,
                                ColorPtr = pColorData,
                                ColorStride = colorStride,
                                ColorOffset = colorOffset,
                                ColorFormat = colorFormat,
                                ColorDimension = colorDimension,
                                UV1Ptr = pUV1Data,
                                UV1Stride = uv1Stride,
                                UV1Offset = uv1Offset,
                                UV1Format = uv1Format,
                                UV1Dimension = uv1Dimension,
                                MeshletBuildResults = meshletBuildResults,
                                MeshletIndex = node.MeshletIndex,
                                DestinationPtr = pDestinationVertices + vertexWriteOffset,
                                DestinationAuxPtr = hasVertexAuxData ? pDestinationAux + vertexWriteOffset : null,
                            }.Schedule((int) meshoptMeshlet.VertexCount, WriteVerticesJob.BatchSize));

                            vertexWriteOffset += meshoptMeshlet.VertexCount;

                            uint indexCount = meshoptMeshlet.TriangleCount * 3;
                            UnsafeUtility.MemCpy(
                                pIndexBuffer + indexWriteOffset,
                                (byte*) meshletBuildResults.Indices.GetUnsafeReadOnlyPtr() + meshoptMeshlet.TriangleOffset,
                                indexCount * sizeof(byte)
                            );
                            indexWriteOffset += indexCount;
                        }
                    }
                }
                if (jobHandles.Length > 0)
                {
                    JobHandle.CombineDependencies(jobHandles.AsArray()).Complete();
                }
            }
            jobHandles.Dispose();

            meshletCollection.SetMeshData(
                meshLODLevelNodeCounts,
                lodTable.Nodes.ToArray(),
                lodTable.Groups.ToArray(),
                meshlets,
                vertexBuffer,
                indexBuffer,
                vertexAuxBuffer
            );
            meshletCollection.MarkChanged();

            if (ownsWorkingIndices)
            {
                workingIndices.Dispose();
            }
            allIndexData.Dispose();

            foreach (MeshLODNodeLevel level in meshLODLevels)
            {
                level.Dispose();
            }
            meshLODLevels.Dispose();
        }

        private static NativeArray<uint> CopyIndexDataToUInt32(Mesh.MeshData data, Allocator allocator)
        {
            if (data.indexFormat == IndexFormat.UInt16)
            {
                NativeArray<ushort> sourceIndices = data.GetIndexData<ushort>();
                var result = new NativeArray<uint>(sourceIndices.Length, allocator);
                for (int index = 0; index < sourceIndices.Length; index++)
                {
                    result[index] = sourceIndices[index];
                }

                return result;
            }

            NativeArray<uint> sourceIndexData = data.GetIndexData<uint>();
            var copiedIndices = new NativeArray<uint>(sourceIndexData.Length, allocator, NativeArrayOptions.UninitializedMemory);
            copiedIndices.CopyFrom(sourceIndexData);
            return copiedIndices;
        }

        private static uint GetVertexAttributeOffsetOrMax(Mesh.MeshData data, VertexAttribute attribute)
        {
            return data.GetVertexAttributeStream(attribute) >= 0 ? (uint) data.GetVertexAttributeOffset(attribute) : uint.MaxValue;
        }

        private static void FinalizeSingleLODLevel(NativeList<MeshLODNodeLevel> levels, Allocator allocator)
        {
            Assert.IsTrue(levels.Length == 1);
            ref MeshLODNodeLevel level = ref levels.ElementAtRef(0);
            level.Groups = new NativeArray<NativeList<int>>(1, allocator);
            var group = new NativeList<int>(level.Nodes.Length, allocator);
            for (int nodeIndex = 0; nodeIndex < level.Nodes.Length; nodeIndex++)
            {
                group.Add(nodeIndex);
                ref MeshLODNode node = ref level.Nodes.ElementAtRef(nodeIndex);
                node.ParentError = -1.0f;
                node.ParentBounds = default;
            }

            level.Groups[0] = group;
        }

        private static void BuildLodGraph(
            NativeList<MeshLODNodeLevel> levels,
            Allocator allocator,
            in VividMeshOptimizer.VertexLayout vertexLayout,
            VividMeshOptimizer.MeshletGenerationParams meshletGenerationParams,
            in Parameters parameters,
            Mesh.MeshData meshData,
            bool hasMeshData,
            NativeArray<uint> allIndexData,
            NativeArray<uint> subMeshIndices,
            int subMeshIndex)
        {
            Allocator scratchAllocator = allocator == Allocator.Persistent ? Allocator.Persistent : Allocator.Temp;
            using NativeArray<uint> positionRemap = CreatePositionRemap(vertexLayout, scratchAllocator);
            bool lockCrossSubmesh = hasMeshData && parameters.PreserveSubmeshSeams && meshData.subMeshCount > 1;
            using NativeArray<byte> crossSubmeshLocks = lockCrossSubmesh
                ? ComputeCrossSubmeshLocks(meshData, allIndexData, subMeshIndices, subMeshIndex, positionRemap, scratchAllocator)
                : default;
            VividMeshOptimizer.SimplifyMode simplifyMode = VividMeshOptimizer.SimplifyMode.Normal;

            while (levels[^1].Nodes.Length > 1)
            {
                ref MeshLODNodeLevel previousLevel = ref levels.ElementAt(levels.Length - 1);
                if (previousLevel.Nodes.Length < 2)
                {
                    break;
                }

                var newLevelNodes = new NativeList<MeshLODNode>(previousLevel.Nodes.Length / 2, allocator);
                var meshletNodeLists = new NativeList<MeshLODNodeLevel.MeshletNodeList>(previousLevel.MeshletsNodeLists.Length / 2, allocator);
                uint newTriangleCount = 0;
                const int meshletsPerGroup = 4;

                NativeArray<NativeList<int>> childMeshletGroups = GroupMeshlets(previousLevel, meshletsPerGroup, vertexLayout, positionRemap, allocator);
                using NativeArray<byte> vertexLocks = LockGroupBoundaries(previousLevel, childMeshletGroups, positionRemap, crossSubmeshLocks, scratchAllocator);

                for (int childGroupIndex = 0; childGroupIndex < childMeshletGroups.Length; childGroupIndex++)
                {
                    NativeList<int> sourceMeshletGroup = childMeshletGroups[childGroupIndex];
                    var sourceMeshlets = new NativeList<VividMeshOptimizer.MeshletBuildResults>(sourceMeshletGroup.Length, scratchAllocator);
                    float sourceError = 0.0f;
                    using var sourceBoundsStorage = new NativeArray<float4>(sourceMeshletGroup.Length, scratchAllocator);
                    NativeArray<float4> sourceBounds = sourceBoundsStorage;
                    int sphereIndex = 0;

                    foreach (int nodeIndex in sourceMeshletGroup)
                    {
                        MeshLODNode node = previousLevel.Nodes[nodeIndex];
                        sourceError = math.max(sourceError, node.Error);

                        VividMeshOptimizer.MeshletBuildResults meshletBuildResults = previousLevel.MeshletsNodeLists[node.MeshletNodeListIndex].MeshletBuildResults;
                        meshletBuildResults.Meshlets = meshletBuildResults.Meshlets.GetSubArray(node.MeshletIndex, 1);
                        sourceMeshlets.Add(meshletBuildResults);

                        sourceBounds[sphereIndex++] = node.Bounds;
                    }

                    float4 bounds = ComputeGroupBounds(sourceBounds);
                    float targetError = simplifyMode == VividMeshOptimizer.SimplifyMode.Sloppy ? parameters.TargetErrorSloppy : parameters.TargetError;
                    float areaBefore = parameters.PreserveArea
                        ? ComputeGroupSurfaceArea(sourceMeshlets.AsArray(), vertexLayout)
                        : 0.0f;

                    VividMeshOptimizer.MeshletBuildResults simplifiedMeshlets = VividMeshOptimizer.SimplifyMeshlets(
                        allocator,
                        sourceMeshlets.AsArray(),
                        vertexLayout,
                        meshletGenerationParams,
                        simplifyMode,
                        targetError,
                        out float localError,
                        vertexLocks,
                        parameters.PreserveArea
                    );
                    Assert.IsTrue(localError >= 0.0f);
                    sourceMeshlets.Dispose();

                    NativeArray<float3> positionOverrides = default;
                    if (parameters.PreserveArea && areaBefore > 1e-10f)
                    {
                        float areaAfter = ComputeMeshletResultsSurfaceArea(simplifiedMeshlets, vertexLayout);
                        float areaScale = ComputeAreaPreservationScale(areaBefore, areaAfter);
                        if (areaScale > 1.005f)
                        {
                            positionOverrides = BuildAreaPreservedPositions(
                                simplifiedMeshlets,
                                vertexLayout,
                                positionRemap,
                                vertexLocks,
                                areaScale,
                                allocator,
                                out float maxDisplacement);
                            if (maxDisplacement > 0.0f)
                            {
                                localError += maxDisplacement;
                                bounds.w += maxDisplacement;
                            }
                        }
                    }

                    float error = AccumulateError(sourceError, localError);
                    Assert.IsTrue(error >= sourceError);

                    for (int meshletIndex = 0; meshletIndex < simplifiedMeshlets.Meshlets.Length; meshletIndex++)
                    {
                        newTriangleCount += simplifiedMeshlets.Meshlets[meshletIndex].TriangleCount;
                        newLevelNodes.Add(new MeshLODNode
                        {
                            MeshletNodeListIndex = meshletNodeLists.Length,
                            MeshletIndex = meshletIndex,
                            ChildGroupIndex = childGroupIndex,
                            Error = error,
                            Bounds = bounds,
                        });
                    }

                    foreach (int nodeIndex in sourceMeshletGroup)
                    {
                        ref MeshLODNode childNode = ref previousLevel.Nodes.ElementAtRef(nodeIndex);
                        childNode.ParentError = error;
                        childNode.ParentBounds = bounds;
                    }

                    meshletNodeLists.Add(new MeshLODNodeLevel.MeshletNodeList
                    {
                        MeshletBuildResults = simplifiedMeshlets,
                        PositionOverrides = positionOverrides,
                    });
                }

                var newMeshLODNodeLevel = new MeshLODNodeLevel
                {
                    TriangleCount = newTriangleCount,
                    Nodes = newLevelNodes.ToArray(allocator),
                    MeshletsNodeLists = meshletNodeLists.ToArray(allocator),
                };

                newLevelNodes.Dispose();
                meshletNodeLists.Dispose();

                // A failed normal pass can retry this level in sloppy mode. Release the old partition first.
                if (previousLevel.Groups.IsCreated)
                {
                    foreach (NativeList<int> group in previousLevel.Groups)
                    {
                        group.Dispose();
                    }
                    previousLevel.Groups.Dispose();
                }
                previousLevel.Groups = childMeshletGroups;

                if (newTriangleCount < previousLevel.TriangleCount * parameters.MinTriangleReductionPerStep)
                {
                    levels.Add(newMeshLODNodeLevel);
                }
                else
                {
                    newMeshLODNodeLevel.Dispose();

                    if (simplifyMode == VividMeshOptimizer.SimplifyMode.Normal
                        && !parameters.DisableSloppySimplification && !vertexLayout.HasWeightedAttributes)
                    {
                        simplifyMode = VividMeshOptimizer.SimplifyMode.Sloppy;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            for (int index = 0; index < levels.Length / 2; index++)
            {
                ref MeshLODNodeLevel left = ref levels.ElementAtRef(index);
                ref MeshLODNodeLevel right = ref levels.ElementAtRef(levels.Length - 1 - index);
                (left, right) = (right, left);
            }

            for (int levelIndex = 0; levelIndex < levels.Length; levelIndex++)
            {
                ref MeshLODNodeLevel nodeLevel = ref levels.ElementAtRef(levelIndex);
                if (!nodeLevel.Groups.IsCreated)
                {
                    nodeLevel.Groups = new NativeArray<NativeList<int>>(1, allocator);
                    var group = new NativeList<int>(nodeLevel.Nodes.Length, allocator);
                    for (int nodeIndex = 0; nodeIndex < nodeLevel.Nodes.Length; nodeIndex++)
                    {
                        group.Add(nodeIndex);
                    }

                    nodeLevel.Groups[0] = group;
                }
            }

            if (parameters.MaxMeshLODLevelCount > 0)
            {
                while (levels.Length > parameters.MaxMeshLODLevelCount)
                {
                    int removalIndex = parameters.PreserveFinestLODLevels
                        ? 0
                        : levels.Length - 1;
                    MeshLODNodeLevel level = levels[removalIndex];
                    level.Dispose();
                    levels.RemoveAt(removalIndex);
                }
            }

            // A truncated graph still needs an unconditional finest cut. Its
            // retained geometry is the source of truth for this asset's LODs.
            ref MeshLODNodeLevel finestLevel = ref levels.ElementAtRef(levels.Length - 1);
            for (int index = 0; index < finestLevel.Nodes.Length; index++)
                finestLevel.Nodes.ElementAtRef(index).Error = 0.0f;

            MeshLODNodeLevel firstLevel = levels[0];
            for (int index = 0; index < firstLevel.Nodes.Length; index++)
            {
                ref MeshLODNode node = ref firstLevel.Nodes.ElementAtRef(index);
                node.ParentError = -1.0f;
                node.ParentBounds = default;
            }
        }

        public struct Parameters
        {
            public Mesh Mesh;
            public string SourceMeshGUID;
            public long SourceMeshLocalFileID;
            public int SubMeshIndex;
            public Action<string> LogErrorHandler;
            public bool OptimizeVertexCache;
            public int MaxMeshLODLevelCount;
            public float TargetError;
            public float TargetErrorSloppy;
            public float NormalWeight;
            public float UVWeight;
            public float MinTriangleReductionPerStep;
            public bool DisableSloppySimplification;
            public bool PreserveFinestLODLevels;
            public bool PreserveArea;
            public bool PreserveSubmeshSeams;
        }

        private struct MeshLODNode
        {
            public int MeshletNodeListIndex;
            public int MeshletIndex;
            public int ChildGroupIndex;
            public float4 Bounds;
            public float Error;
            public float4 ParentBounds;
            public float ParentError;
        }

        private struct MeshLODNodeLevel : IDisposable
        {
            public NativeArray<MeshLODNode> Nodes;
            public NativeArray<MeshletNodeList> MeshletsNodeLists;
            public NativeArray<NativeList<int>> Groups;
            public uint TriangleCount;

            public void Dispose()
            {
                if (MeshletsNodeLists.IsCreated)
                {
                    foreach (MeshletNodeList meshletNodeList in MeshletsNodeLists)
                    {
                        MeshletNodeList copy = meshletNodeList;
                        copy.MeshletBuildResults.Dispose();
                        if (copy.PositionOverrides.IsCreated)
                        {
                            copy.PositionOverrides.Dispose();
                        }
                    }

                    MeshletsNodeLists.Dispose();
                }

                if (Nodes.IsCreated)
                {
                    Nodes.Dispose();
                }

                if (Groups.IsCreated)
                {
                    foreach (NativeList<int> group in Groups)
                    {
                        if (group.IsCreated)
                        {
                            group.Dispose();
                        }
                    }

                    Groups.Dispose();
                }
            }

            public struct MeshletNodeList
            {
                public VividMeshOptimizer.MeshletBuildResults MeshletBuildResults;
                public NativeArray<float3> PositionOverrides;
            }
        }

        [BurstCompile]
        private unsafe struct WriteVerticesJob : IJobParallelFor
        {
            public const int BatchSize = 32;

            [NativeDisableUnsafePtrRestriction]
            public byte* PositionPtr;
            public uint PositionStride;
            public uint PositionOffset;

            [NativeDisableUnsafePtrRestriction]
            public float3* PositionOverridePtr;

            [NativeDisableUnsafePtrRestriction]
            public byte* NormalPtr;
            public uint NormalStride;
            public uint NormalOffset;

            [NativeDisableUnsafePtrRestriction]
            public byte* TangentPtr;
            public uint TangentStride;
            public uint TangentOffset;

            [NativeDisableUnsafePtrRestriction]
            public byte* UVPtr;
            public uint UVStride;
            public uint UVOffset;

            [NativeDisableUnsafePtrRestriction]
            public byte* ColorPtr;
            public uint ColorStride;
            public uint ColorOffset;
            public VertexAttributeFormat ColorFormat;
            public int ColorDimension;

            [NativeDisableUnsafePtrRestriction]
            public byte* UV1Ptr;
            public uint UV1Stride;
            public uint UV1Offset;
            public VertexAttributeFormat UV1Format;
            public int UV1Dimension;

            [NativeDisableContainerSafetyRestriction]
            public VividMeshOptimizer.MeshletBuildResults MeshletBuildResults;

            [NativeDisableUnsafePtrRestriction]
            public VividMeshletVertex* DestinationPtr;

            [NativeDisableUnsafePtrRestriction]
            public VividMeshletVertexAux* DestinationAuxPtr;
            public int MeshletIndex;

            public void Execute(int index)
            {
                meshopt_Meshlet meshlet = MeshletBuildResults.Meshlets[MeshletIndex];
                uint localVertexIndex = meshlet.VertexOffset + (uint) index;
                uint sourceVertexIndex = MeshletBuildResults.Vertices[(int) localVertexIndex];

                DestinationPtr[index] = VividMeshletVertexPacking.Pack(
                    PositionOverridePtr != null ? PositionOverridePtr[localVertexIndex] : ReadPosition(sourceVertexIndex),
                    ReadNormal(sourceVertexIndex),
                    ReadTangent(sourceVertexIndex),
                    ReadUV(sourceVertexIndex)
                );

                if (DestinationAuxPtr != null)
                {
                    DestinationAuxPtr[index] = new VividMeshletVertexAux
                    {
                        ColorRGBA8 = ReadColorRGBA8(sourceVertexIndex),
                        PackedUV1 = VividMeshletVertexAuxPacking.PackUV1(ReadUV1(sourceVertexIndex)),
                    };
                }
            }

            private float3 ReadPosition(uint sourceVertexIndex)
            {
                byte* source = PositionPtr + sourceVertexIndex * PositionStride;
                return *(float3*) (source + PositionOffset);
            }

            private float3 ReadNormal(uint sourceVertexIndex)
            {
                if (NormalPtr == null || NormalOffset == uint.MaxValue)
                {
                    return default;
                }

                byte* source = NormalPtr + sourceVertexIndex * NormalStride;
                return *(float3*) (source + NormalOffset);
            }

            private float4 ReadTangent(uint sourceVertexIndex)
            {
                if (TangentPtr == null || TangentOffset == uint.MaxValue)
                {
                    return default;
                }

                byte* source = TangentPtr + sourceVertexIndex * TangentStride;
                return *(float4*) (source + TangentOffset);
            }

            private float2 ReadUV(uint sourceVertexIndex)
            {
                if (UVPtr == null || UVOffset == uint.MaxValue)
                {
                    return default;
                }

                byte* source = UVPtr + sourceVertexIndex * UVStride;
                return *(float2*) (source + UVOffset);
            }

            private uint ReadColorRGBA8(uint sourceVertexIndex)
            {
                if (ColorPtr == null || ColorOffset == uint.MaxValue || ColorDimension < 3)
                {
                    return 0xFFFFFFFFu;
                }

                byte* source = ColorPtr + sourceVertexIndex * ColorStride + ColorOffset;
                switch (ColorFormat)
                {
                    case VertexAttributeFormat.UNorm8:
                    {
                        byte r = source[0];
                        byte g = source[1];
                        byte b = source[2];
                        byte a = ColorDimension >= 4 ? source[3] : (byte) 255;
                        return r | ((uint) g << 8) | ((uint) b << 16) | ((uint) a << 24);
                    }
                    case VertexAttributeFormat.Float32:
                    {
                        float* f = (float*) source;
                        float4 c = new float4(f[0], f[1], f[2], ColorDimension >= 4 ? f[3] : 1.0f);
                        return VividMeshletVertexAuxPacking.PackColor(c);
                    }
                    case VertexAttributeFormat.Float16:
                    {
                        ushort* h = (ushort*) source;
                        float4 c = new float4(
                            math.f16tof32(h[0]),
                            math.f16tof32(h[1]),
                            math.f16tof32(h[2]),
                            ColorDimension >= 4 ? math.f16tof32(h[3]) : 1.0f);
                        return VividMeshletVertexAuxPacking.PackColor(c);
                    }
                    default:
                        return 0xFFFFFFFFu;
                }
            }

            private float2 ReadUV1(uint sourceVertexIndex)
            {
                if (UV1Ptr == null || UV1Offset == uint.MaxValue || UV1Dimension < 2)
                {
                    return default;
                }

                byte* source = UV1Ptr + sourceVertexIndex * UV1Stride + UV1Offset;
                switch (UV1Format)
                {
                    case VertexAttributeFormat.Float32:
                        return *(float2*) source;
                    case VertexAttributeFormat.Float16:
                    {
                        ushort* h = (ushort*) source;
                        return new float2(math.f16tof32(h[0]), math.f16tof32(h[1]));
                    }
                    default:
                        return default;
                }
            }
        }
    }
}
