// Standalone DXC mesh-shader program. This source intentionally avoids
// ShaderLab and Unity's shader-library globals; its resource layout is owned by
// VividMeshShader.dll.

#include "Packages/com.vivid.render-pipelines/Runtime/SubSystem/GPUDriven/VividGPUDrivenStructs.cs.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMeshletDecode.hlsli"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl"

#define VIVID_MESH_SHADER_INDIRECT_ARGS_STRIDE 16u
#define VIVID_MESH_SHADER_INSTANCE_COUNT_OFFSET 4u
#define VIVID_MESH_SHADER_START_INSTANCE_OFFSET 12u
#define VIVID_DISPATCH_MESH_MAX_GROUPS_PER_DIMENSION 65535u
// 65,535 x 64 stays below D3D12's 2^22 total mesh-group limit.
#define VIVID_DISPATCH_MESH_MAX_TOTAL_GROUPS 4194240u

struct VividMeshDispatchPayload
{
    uint StartInstance;
    uint InstanceCount;
    uint DispatchGroupCountX;
};

struct VividMeshVertexOutput
{
    float4 positionCS : SV_Position;
};

struct VividMeshPrimitiveOutput
{
    uint2 visibilityValue : TEXCOORD2;
    bool cullPrimitive : SV_CullPrimitive;
};

cbuffer VividMeshDispatchConstants : register(b0)
{
    float4x4 _ViewProjectionMatrix;
    uint _RendererListIndex;
    uint _MaxRequestCount;
    uint _DispatchPadding0;
    uint _DispatchPadding1;
};

StructuredBuffer<VividMeshletRenderRequestPacked> _VisibleMeshletRenderRequests : register(t0);
ByteAddressBuffer _VisibleMeshletIndirectArgs : register(t1);
StructuredBuffer<VividInstanceData> _InstanceData : register(t2);
StructuredBuffer<VividMeshlet> _Meshlets : register(t3);
StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer : register(t4);
ByteAddressBuffer _SharedIndexBuffer : register(t5);

groupshared VividMeshDispatchPayload g_MeshDispatchPayload;
groupshared float4 g_MeshClipPositions[MAX_MESHLET_VERTICES];

uint PullMeshletIndex(const VividDecodedMeshlet meshlet, const uint indexID)
{
    const uint absoluteIndexID = meshlet.TriangleOffset + indexID;
    const uint packedIndices = _SharedIndexBuffer.Load((absoluteIndexID / 4u) * 4u);
    return (packedIndices >> ((absoluteIndexID % 4u) * 8u)) & 0xFFu;
}

[numthreads(1, 1, 1)]
void AmplificationMain()
{
    const uint argsAddress = _RendererListIndex * VIVID_MESH_SHADER_INDIRECT_ARGS_STRIDE;
    const uint startInstance = _VisibleMeshletIndirectArgs.Load(
        argsAddress + VIVID_MESH_SHADER_START_INSTANCE_OFFSET);
    const uint availableRequestCount = startInstance < _MaxRequestCount
        ? _MaxRequestCount - startInstance
        : 0u;
    const uint instanceCount = min(
        _VisibleMeshletIndirectArgs.Load(
            argsAddress + VIVID_MESH_SHADER_INSTANCE_COUNT_OFFSET),
        min(availableRequestCount, VIVID_DISPATCH_MESH_MAX_TOTAL_GROUPS));
    const uint dispatchGroupCountX = min(
        instanceCount,
        VIVID_DISPATCH_MESH_MAX_GROUPS_PER_DIMENSION);
    const uint dispatchGroupCountY = dispatchGroupCountX == 0u
        ? 1u
        : (instanceCount + dispatchGroupCountX - 1u) / dispatchGroupCountX;

    g_MeshDispatchPayload.StartInstance = startInstance;
    g_MeshDispatchPayload.InstanceCount = instanceCount;
    g_MeshDispatchPayload.DispatchGroupCountX = max(dispatchGroupCountX, 1u);
    DispatchMesh(dispatchGroupCountX, dispatchGroupCountY, 1u, g_MeshDispatchPayload);
}

[numthreads(128, 1, 1)]
[outputtopology("triangle")]
void MeshMain(
    in payload VividMeshDispatchPayload meshPayload,
    const uint3 groupID : SV_GroupID,
    const uint groupThreadID : SV_GroupThreadID,
    out vertices VividMeshVertexOutput outputVertices[MAX_MESHLET_VERTICES],
    out indices uint3 outputTriangles[MAX_MESHLET_TRIANGLES],
    out primitives VividMeshPrimitiveOutput outputPrimitives[MAX_MESHLET_TRIANGLES])
{
    const uint requestOffset = groupID.x + groupID.y * meshPayload.DispatchGroupCountX;
    const bool requestIsValid = requestOffset < meshPayload.InstanceCount;
    const uint safeRequestOffset = requestIsValid ? requestOffset : 0u;
    const VividMeshletRenderRequestPacked renderRequest =
        _VisibleMeshletRenderRequests[meshPayload.StartInstance + safeRequestOffset];
    const VividInstanceData instanceData = _InstanceData[renderRequest.InstanceID_LOD];
    const VividDecodedMeshlet meshlet = DecodeVividMeshlet(_Meshlets[renderRequest.MeshletID]);
    const uint vertexCount = requestIsValid ? meshlet.VertexCount : 0u;
    const uint triangleCount = requestIsValid ? meshlet.TriangleCount : 0u;

    SetMeshOutputCounts(vertexCount, triangleCount);

    if (!requestIsValid)
        return;

    if (groupThreadID < vertexCount)
    {
        const float3 positionOS = DecodeVividMeshletPosition(
            _SharedVertexBuffer[meshlet.VertexOffset + groupThreadID]);
        const float3 positionWS = mul(
            instanceData.ObjectToWorldMatrix,
            float4(positionOS, 1.0f)).xyz;

        const float4 positionCS = mul(_ViewProjectionMatrix, float4(positionWS, 1.0f));
        VividMeshVertexOutput output;
        output.positionCS = positionCS;
        outputVertices[groupThreadID] = output;
        g_MeshClipPositions[groupThreadID] = positionCS;
    }

    GroupMemoryBarrierWithGroupSync();

    if (groupThreadID < triangleCount)
    {
        const uint firstIndex = groupThreadID * 3u;
        const uint3 tri = uint3(
            PullMeshletIndex(meshlet, firstIndex),
            PullMeshletIndex(meshlet, firstIndex + 1u),
            PullMeshletIndex(meshlet, firstIndex + 2u));
        outputTriangles[groupThreadID] = tri;

        const float4 c0 = g_MeshClipPositions[tri.x];
        const float4 c1 = g_MeshClipPositions[tri.y];
        const float4 c2 = g_MeshClipPositions[tri.z];

        // Conservative clip-space frustum rejection (all 3 vertices outside one plane).
        bool cull = (c0.x < -c0.w && c1.x < -c1.w && c2.x < -c2.w)
            || (c0.x > c0.w && c1.x > c1.w && c2.x > c2.w)
            || (c0.y < -c0.w && c1.y < -c1.w && c2.y < -c2.w)
            || (c0.y > c0.w && c1.y > c1.w && c2.y > c2.w)
            || (c0.z < 0.0f && c1.z < 0.0f && c2.z < 0.0f)
            || (c0.z > c0.w && c1.z > c1.w && c2.z > c2.w);

        // Clip-space homogeneous backface/degenerate culling matching FrontCounterClockwise = 1.
        if (!cull && c0.w > 0.0f && c1.w > 0.0f && c2.w > 0.0f)
        {
            const float2 ndc0 = c0.xy / c0.w;
            const float2 ndc1 = c1.xy / c1.w;
            const float2 ndc2 = c2.xy / c2.w;
            const float det = (ndc1.x - ndc0.x) * (ndc2.y - ndc0.y)
                - (ndc1.y - ndc0.y) * (ndc2.x - ndc0.x);
            const bool cullOff = (_RendererListIndex & VIVIDRENDERERLISTID_CULL_OFF) != 0u;
            const bool cullFront = (_RendererListIndex & VIVIDRENDERERLISTID_CULL_FRONT) != 0u;
            if (det == 0.0f)
            {
                cull = true;
            }
            else if (!cullOff)
            {
                // FrontCounterClockwise = 1 in clip space (+Y up): CCW has det > 0.
                cull = cullFront ? (det > 0.0f) : (det < 0.0f);
            }
        }

        VividVisibilityBufferValue visibilityBufferValue;
        visibilityBufferValue.InstanceID = renderRequest.InstanceID_LOD;
        visibilityBufferValue.MeshletID = renderRequest.MeshletID;
        visibilityBufferValue.IndexID = firstIndex;
        outputPrimitives[groupThreadID].visibilityValue =
            PackVisibilityBufferValue(visibilityBufferValue);
        outputPrimitives[groupThreadID].cullPrimitive = cull;
    }
}

[earlydepthstencil]
VividVisibilityBufferFragmentOutput PixelMain(
    VividMeshVertexOutput input,
    nointerpolation uint2 visibilityValue : TEXCOORD2)
{
    return PackVividVisibilityBufferOutput(visibilityValue);
}
