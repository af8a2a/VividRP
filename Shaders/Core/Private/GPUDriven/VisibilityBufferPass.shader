Shader "Hidden/VividRP/GPUDriven/VisibilityBufferPass"
{
    Properties
    {
        [HideInInspector] _Cull("Cull", Float) = 2
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "VividRenderPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "VisibilityBuffer"
            ZWrite On
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma use_dxc
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_local_fragment _ VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl"
            #if !defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
                #define VIVID_GPU_DRIVEN_TEXTURE_BACKEND_BINDLESS 1
            #endif
            #include_with_pragmas "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSurfaceSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMaterialCoverage.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl"

            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"

            StructuredBuffer<VividMeshletRenderRequestPacked> _VisibleMeshletRenderRequests;
            StructuredBuffer<uint2> _SharedVertexPositionBuffer;
            StructuredBuffer<VividMeshletPositionQuant> _SharedMeshletPositionQuantBuffer;
            #ifdef _ALPHATEST_ON
            StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer;
            #endif
            ByteAddressBuffer _SharedIndexBuffer;


            struct Attributes
            {
                uint vertexID : SV_VertexID;
                uint instanceID : SV_InstanceID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation uint2 visibilityValue : TEXCOORD0;
                #ifdef _ALPHATEST_ON
                float2 uv0 : TEXCOORD1;
                #endif
            };

            uint PullIndex(const VividDecodedMeshlet meshlet, const uint indexID)
            {
                const uint absoluteIndexID = meshlet.TriangleOffset + indexID;
                const uint packedIndices = _SharedIndexBuffer.Load((absoluteIndexID / 4u) * 4u);
                const uint shiftAmount = (absoluteIndexID % 4u) * 8u;
                return (packedIndices >> shiftAmount) & 0xFFu;
            }

            Varyings Vert(Attributes input)
            {
                InitIndirectDrawArgs(0);

                Varyings output;
                output.positionCS = float4(-2.0, -2.0, 0.0, 1.0);
                output.visibilityValue = 0u;
                #ifdef _ALPHATEST_ON
                output.uv0 = 0.0;
                #endif

                const uint instanceID = GetIndirectInstanceID_Base(input.instanceID);
                const uint vertexID = GetIndirectVertexID_Base(input.vertexID);
                const VividMeshletRenderRequestPacked renderRequest = _VisibleMeshletRenderRequests[instanceID];
                float4x4 objectToWorldMatrix;
                float4x4 worldToObjectMatrix;
                uint materialIndex;
                float effectiveWpoPadWS;
                if (!TryPullInstanceMainRasterData(
                        renderRequest.InstanceID_LOD,
                        objectToWorldMatrix,
                        worldToObjectMatrix,
                        materialIndex,
                        effectiveWpoPadWS))
                {
                    return output;
                }
                bool allowStaticOpaqueFallback = false;
                #ifndef _ALPHATEST_ON
                allowStaticOpaqueFallback = VividMaterialAllowsStaticOpaqueFallback(
                    materialIndex,
                    effectiveWpoPadWS);
                #endif
                VividMaterialRuntimeHeader runtimeHeader;
                VividMaterialProgramData programData;
                if (!allowStaticOpaqueFallback
                    && VividGetMaterialProgramStatus(materialIndex, runtimeHeader, programData) == VIVID_MATERIAL_PROGRAM_KNOWN
                    && (programData.CapabilityFlags & VIVIDMATERIALPROGRAMCAPABILITIES_PROGRAMMABLE_RASTER) != 0u)
                {
                    return output;
                }
                const VividDecodedMeshlet meshlet = PullMeshletData(renderRequest.MeshletID);
                const uint indexCount = meshlet.TriangleCount * 3u;

                if (vertexID >= indexCount)
                {
                    return output;
                }

                const uint vertexIndex = PullIndex(meshlet, vertexID);
                const uint sharedVertexIndex = meshlet.VertexOffset + vertexIndex;
                const VividMeshletPositionQuant posQuant = _SharedMeshletPositionQuantBuffer[renderRequest.MeshletID];
                const float3 positionOS = DecodeVividMeshletQuantizedPosition(
                    _SharedVertexPositionBuffer[sharedVertexIndex],
                    posQuant);

                output.positionCS = TransformWorldToHClip(TransformPosition(objectToWorldMatrix, positionOS));

                VividVisibilityBufferValue visibilityBufferValue;
                visibilityBufferValue.InstanceID = renderRequest.InstanceID_LOD;
                visibilityBufferValue.MeshletID = renderRequest.MeshletID;
                visibilityBufferValue.IndexID = vertexID;
                output.visibilityValue = PackVisibilityBufferValue(visibilityBufferValue);
                #ifdef _ALPHATEST_ON
                output.uv0 = DecodeVividMeshletUV(_SharedVertexBuffer[sharedVertexIndex]);
                #endif

                return output;
            }

            #ifndef _ALPHATEST_ON
            [earlydepthstencil]
            #endif
            VividVisibilityBufferFragmentOutput Frag(Varyings input)
            {
                #ifdef _ALPHATEST_ON
                const float2 uv0Ddx = ddx(input.uv0);
                const float2 uv0Ddy = ddy(input.uv0);
                const VividVisibilityBufferValue visibilityBufferValue = UnpackVisibilityBufferValue(input.visibilityValue);
                const uint materialIndex = PullInstanceMaterialIndex(visibilityBufferValue.InstanceID);
                VividMaterialCoverageEvaluation coverage;
                const uint coverageStatus = VividEvaluateCoverageProgram(
                    materialIndex,
                    input.uv0,
                    uv0Ddx,
                    uv0Ddy,
                    coverage);
                if (coverageStatus == VIVID_MATERIAL_COVERAGE_LEGACY_FALLBACK)
                {
                    const VividMaterialData materialData =
                        PullMaterialData(materialIndex);
                    const VividSurfaceBindingData surfaceBindingData =
                        PullSurfaceBindingData(materialData.SurfaceBindingIndex);
                    coverage = VividEvaluateBaseColorAlphaCoverage(
                        materialData,
                        surfaceBindingData,
                        input.uv0,
                        uv0Ddx,
                        uv0Ddy);
                }
                if (coverageStatus == VIVID_MATERIAL_COVERAGE_KNOWN_FAILURE)
                    clip(-1.0f);
                clip(coverage.Coverage - coverage.AlphaClipThreshold);
                #endif

                return PackVividVisibilityBufferOutput(input.visibilityValue);
            }
            ENDHLSL
        }

        Pass
        {
            Name "VisibilityBufferSwMerge"
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex VertMerge
            #pragma fragment FragMerge
            #pragma use_dxc

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSoftwareRaster.hlsl"

            StructuredBuffer<uint> _SwDepthBuffer;
            StructuredBuffer<uint> _SwVisPackedBuffer;
            StructuredBuffer<VividMeshletRenderRequestPacked> _SwVisibleMeshletRenderRequests;
            StructuredBuffer<uint> _SwVisibleMeshletCounter;
            StructuredBuffer<VividMeshletRenderRequestPacked> _SwMaskedVisibleMeshletRenderRequests;
            StructuredBuffer<uint> _SwMaskedVisibleMeshletCounter;
            float4 _SwRasterViewportSize;

            struct MergeVaryings
            {
                float4 positionCS : SV_POSITION;
            };

            struct MergeFragmentOutput
            {
                uint2 visibility : SV_Target0;
                float depth : SV_Depth;
            };

            MergeVaryings VertMerge(uint vertexID : SV_VertexID)
            {
                MergeVaryings output;
                if (_SwVisibleMeshletCounter[0] == 0u && _SwMaskedVisibleMeshletCounter[0] == 0u)
                {
                    output.positionCS = float4(0.0f, 0.0f, 0.0f, 0.0f);
                    return output;
                }
                output.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                return output;
            }

            MergeFragmentOutput FragMerge(MergeVaryings input)
            {
                const uint2 viewportSize = uint2(_SwRasterViewportSize.xy);
                const uint2 pixelCoord = uint2(input.positionCS.xy);
                if (any(pixelCoord >= viewportSize))
                    discard;

                const uint pixelIndex = pixelCoord.y * viewportSize.x + pixelCoord.x;
                const uint packedVis = _SwVisPackedBuffer[pixelIndex];
                if (packedVis == 0u)
                    discard;

                bool isMaskedQueue;
                uint requestIndex, triangleIndex;
                VividUnpackSwVisibility32(packedVis, isMaskedQueue, requestIndex, triangleIndex);
                VividMeshletRenderRequestPacked request;
                if (isMaskedQueue)
                {
                    request = _SwMaskedVisibleMeshletRenderRequests[requestIndex];
                }
                else
                {
                    request = _SwVisibleMeshletRenderRequests[requestIndex];
                }

                VividVisibilityBufferValue value;
                value.InstanceID = request.InstanceID_LOD;
                value.MeshletID = request.MeshletID;
                value.IndexID = triangleIndex * 3u;

                MergeFragmentOutput output;
                output.visibility = PackVisibilityBufferValue(value);
                output.depth = asfloat(_SwDepthBuffer[pixelIndex]);
                return output;
            }
            ENDHLSL
        }

        Pass
        {
            Name "VisibilityBufferSwMerge64"
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex VertMerge64
            #pragma fragment FragMerge64
            #pragma use_dxc

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSoftwareRaster.hlsl"

            StructuredBuffer<uint2> _SwVisDepth64Buffer;
            StructuredBuffer<VividMeshletRenderRequestPacked> _SwVisibleMeshletRenderRequests;
            StructuredBuffer<uint> _SwVisibleMeshletCounter;
            StructuredBuffer<VividMeshletRenderRequestPacked> _SwMaskedVisibleMeshletRenderRequests;
            StructuredBuffer<uint> _SwMaskedVisibleMeshletCounter;
            float4 _SwRasterViewportSize;

            struct Merge64Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            struct Merge64FragmentOutput
            {
                uint2 visibility : SV_Target0;
                float depth : SV_Depth;
            };

            Merge64Varyings VertMerge64(uint vertexID : SV_VertexID)
            {
                Merge64Varyings output;
                if (_SwVisibleMeshletCounter[0] == 0u && _SwMaskedVisibleMeshletCounter[0] == 0u)
                {
                    output.positionCS = float4(0.0f, 0.0f, 0.0f, 0.0f);
                    return output;
                }
                output.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                return output;
            }

            Merge64FragmentOutput FragMerge64(Merge64Varyings input)
            {
                const uint2 viewportSize = uint2(_SwRasterViewportSize.xy);
                const uint2 pixelCoord = uint2(input.positionCS.xy);
                if (any(pixelCoord >= viewportSize))
                    discard;

                const uint pixelIndex = pixelCoord.y * viewportSize.x + pixelCoord.x;
                const uint2 packed64 = _SwVisDepth64Buffer[pixelIndex];
                const uint packedVis = packed64.x;
                if (packedVis == 0u)
                    discard;

                bool isMaskedQueue;
                uint requestIndex, triangleIndex;
                VividUnpackSwVisibility32(packedVis, isMaskedQueue, requestIndex, triangleIndex);
                VividMeshletRenderRequestPacked request;
                if (isMaskedQueue)
                {
                    request = _SwMaskedVisibleMeshletRenderRequests[requestIndex];
                }
                else
                {
                    request = _SwVisibleMeshletRenderRequests[requestIndex];
                }

                VividVisibilityBufferValue value;
                value.InstanceID = request.InstanceID_LOD;
                value.MeshletID = request.MeshletID;
                value.IndexID = triangleIndex * 3u;

                Merge64FragmentOutput output;
                output.visibility = PackVisibilityBufferValue(value);
                output.depth = asfloat(packed64.y);
                return output;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
