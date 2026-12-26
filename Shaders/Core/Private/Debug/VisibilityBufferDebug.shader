Shader "Hidden/VividRP/VisibilityBufferDebug"
{
    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividBarycentric.hlsl"

        TYPED_TEXTURE2D(float2, _VisibilityBuffer);
        TEXTURE2D(_VisibilityBufferAttributes0);
        TEXTURE2D(_DepthTexture);
        TEXTURE2D(_OccluderDepthPyramid);
        StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer;
        ByteAddressBuffer _SharedIndexBuffer;
        StructuredBuffer<uint2> _TessDebugMicroTri64Buffer;

        float4 _VisibilityBufferScaleBias;
        float4 _VisibilityBufferAttributes0ScaleBias;
        float4 _DepthTextureScaleBias;
        float4 _OccluderDepthPyramidParams; // x: valid, y: mip, z: uvScaleX, w: uvScaleY
        int _AttributeComparisonMode;
        int _VisualizationMode;
        float _DebugExposure;
        float _WireframeThickness;
        float4 _GPUDrivenDebugViewportSize; // xy: vis size, zw: inv vis size
        float4 _GPUDrivenDebugSwParams;     // x: swEnabled, y: maxClusterPx, z: meshShaderActive, w: naniteTessEnabled
        float4x4 _GPUDrivenDebugViewProjMatrix;
        int _GPUDrivenDebugRasterBinCount;
        float4 _GPUDrivenDebugTessProgramMask; // 4 lanes x 24 exact integer bits
        int _GPUDrivenDebugTessMicroTriEnabled;

        struct Attributes
        {
            uint vertexID : SV_VertexID;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        float2 ApplyScaleBias(float2 uv, float4 scaleBias)
        {
            return uv * scaleBias.xy + scaleBias.zw;
        }

        Varyings Vert(Attributes input)
        {
            Varyings output;
            output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
            output.uv = GetFullScreenTriangleTexCoord(input.vertexID);
            return output;
        }

        float3 HashColor(uint seed)
        {
            float seedValue = (float)(seed + 1u);
            float3 value = float3(seedValue, seedValue + 17.0, seedValue + 37.0);
            value = frac(sin(value * float3(12.9898, 78.233, 39.425)) * 43758.5453);
            return saturate(0.25 + value * 0.75);
        }

        // Exact integer Murmur3 avalanche so all 32 bits of (patchHash, microTriIndex)
        // produce distinct colors without float24 mantissa truncation.
        float3 HashMicroTriColor(uint seed)
        {
            uint h = seed;
            h ^= h >> 16u;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13u;
            h *= 0xC2B2AE35u;
            h ^= h >> 16u;

            uint h2 = h * 0x27D4EB2Du + 0x165667B1u;
            h2 ^= h2 >> 15u;

            float3 c = float3(
                (float)(h & 0xFFu) * (1.0f / 255.0f),
                (float)((h >> 8u) & 0xFFu) * (1.0f / 255.0f),
                (float)((h2 >> 8u) & 0xFFu) * (1.0f / 255.0f));
            return saturate(0.18f + c * 0.82f);
        }

        bool TryLoadTessDebugMicroTriId(float2 uv, out uint microTriId)
        {
            microTriId = 0u;
            if (_GPUDrivenDebugTessMicroTriEnabled == 0)
                return false;

            const uint2 viewportSize = max(uint2(_GPUDrivenDebugViewportSize.xy), uint2(1u, 1u));
            const uint2 pixelCoord = min(
                uint2(floor(saturate(uv) * _GPUDrivenDebugViewportSize.xy)),
                viewportSize - 1u);
            const uint pixelIndex = pixelCoord.y * viewportSize.x + pixelCoord.x;
            const uint2 debug64 = _TessDebugMicroTri64Buffer[pixelIndex];
            microTriId = debug64.x;
            return microTriId != 0u;
        }

        float3 UnavailableStripeColor(float2 pixelPos)
        {
            float stripe = step(0.5, frac((pixelPos.x + pixelPos.y) / 16.0));
            return lerp(float3(0.06, 0.06, 0.08), float3(0.18, 0.14, 0.22), stripe);
        }

        bool TryLoadVisibilityBufferValue(float2 uv, out VividVisibilityBufferValue value)
        {
            float2 visibilityUv = ApplyScaleBias(uv, _VisibilityBufferScaleBias);
            uint2 packedValue = asuint(SAMPLE_TEXTURE2D_LOD(_VisibilityBuffer, sampler_PointClamp, visibilityUv, 0).xy);
            if (!IsPackedVisibilityBufferValueValid(packedValue))
            {
                value = (VividVisibilityBufferValue)0;
                return false;
            }

            value = UnpackVisibilityBufferValue(packedValue);
            return true;
        }

        uint PullDebugIndex(const VividDecodedMeshlet meshlet, const uint indexID)
        {
            const uint absoluteIndexID = meshlet.TriangleOffset + indexID;
            const uint packedIndices = _SharedIndexBuffer.Load((absoluteIndexID / 4u) * 4u);
            const uint shiftAmount = (absoluteIndexID % 4u) * 8u;
            return (packedIndices >> shiftAmount) & 0xFFu;
        }

        float4 PullDebugClipPosition(
            const VividInstanceData instanceData,
            const VividDecodedMeshlet meshlet,
            const uint indexID)
        {
            uint vertexIndex = PullDebugIndex(meshlet, indexID);
            VividDecodedMeshletVertex vertex = DecodeVividMeshletVertex(
                _SharedVertexBuffer[meshlet.VertexOffset + vertexIndex]);
            float3 positionWS = TransformPosition(instanceData.ObjectToWorldMatrix, vertex.Position.xyz);
            return TransformWorldToHClip(positionWS);
        }

        float2 DebugUvToNDC(const float2 uv)
        {
            float2 ndc = uv * 2.0f - 1.0f;
            #if UNITY_UV_STARTS_AT_TOP
            ndc.y = -ndc.y;
            #endif
            return ndc;
        }

        VividBarycentricDerivatives ResolveDebugBarycentricFromUv(
            VividVisibilityBufferValue value,
            float2 uv,
            float2 invViewportSize)
        {
            VividInstanceData instanceData = PullInstanceData(value.InstanceID);
            VividDecodedMeshlet meshlet = PullMeshletData(value.MeshletID);
            float4 clipPosition0 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 0u);
            float4 clipPosition1 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 1u);
            float4 clipPosition2 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 2u);
            float2 pixelNdc = DebugUvToNDC(uv);
            return CalculateFullBarycentric(
                clipPosition0,
                clipPosition1,
                clipPosition2,
                pixelNdc,
                invViewportSize);
        }

        uint ResolveClusterLODLevelRaw(const VividInstanceData instanceData, const uint meshletID)
        {
            if (_MeshLODNodeCount == 0u)
                return 0u;

            uint nodeStart = min(instanceData.TopMeshLODStartIndex, _MeshLODNodeCount);
            uint nodeCount = min(instanceData.TotalMeshLODCount, _MeshLODNodeCount - nodeStart);
            uint nodeEnd = nodeStart + nodeCount;

            UNITY_LOOP
            for (uint nodeIndex = nodeStart; nodeIndex < nodeEnd; ++nodeIndex)
            {
                VividDecodedMeshLODNode node = PullMeshLODNode(nodeIndex);
                uint meshletStart = node.MeshletStartIndex;
                uint meshletEnd = meshletStart + node.MeshletCount;
                if (meshletID >= meshletStart && meshletID < meshletEnd)
                    return node.LevelIndex;
            }

            return 0u;
        }

        uint ResolveClusterLODFromFinest(const VividVisibilityBufferValue value)
        {
            if (value.InstanceID >= _InstanceDataCount || _MeshLODNodeCount == 0u)
                return 0u;

            VividInstanceData instanceData = PullInstanceData(value.InstanceID);
            uint rawLevel = ResolveClusterLODLevelRaw(instanceData, value.MeshletID);
            if (instanceData.MeshLODLevelCount > 0u && rawLevel < instanceData.MeshLODLevelCount)
                return (instanceData.MeshLODLevelCount - 1u) - rawLevel;

            return 0u;
        }

        float3 EvaluateLODColor(uint lodFromFinest)
        {
            if (lodFromFinest == 0u) return float3(0.14, 0.86, 0.28); // LOD0 (Finest) - Green
            if (lodFromFinest == 1u) return float3(0.10, 0.80, 0.92); // LOD1 - Cyan
            if (lodFromFinest == 2u) return float3(0.20, 0.44, 0.98); // LOD2 - Blue
            if (lodFromFinest == 3u) return float3(0.68, 0.24, 0.96); // LOD3 - Purple
            if (lodFromFinest == 4u) return float3(0.98, 0.56, 0.12); // LOD4 - Orange
            if (lodFromFinest == 5u) return float3(0.98, 0.88, 0.16); // LOD5 - Yellow
            return float3(0.96, 0.16, 0.18);                           // LOD6+ (Coarsest) - Red
        }

        bool IsNaniteTessellatedProgram(uint programID)
        {
            if (_GPUDrivenDebugSwParams.w < 0.5f || programID >= 96u)
                return false;

            uint lane = programID / 24u;
            uint bit = 1u << (programID % 24u);
            uint laneMask = 0u;
            if (lane == 0u) laneMask = (uint)round(_GPUDrivenDebugTessProgramMask.x);
            else if (lane == 1u) laneMask = (uint)round(_GPUDrivenDebugTessProgramMask.y);
            else if (lane == 2u) laneMask = (uint)round(_GPUDrivenDebugTessProgramMask.z);
            else if (lane == 3u) laneMask = (uint)round(_GPUDrivenDebugTessProgramMask.w);
            return (laneMask & bit) != 0u;
        }

        bool EvaluateSwRasterClusterSmallEnough(
            const VividInstanceData instanceData,
            const VividDecodedMeshlet meshlet)
        {
            const float maxClusterPixels = _GPUDrivenDebugSwParams.y;
            if (_GPUDrivenDebugSwParams.x < 0.5f || maxClusterPixels <= 0.0f)
                return false;

            const float2 viewportSize = _GPUDrivenDebugViewportSize.xy;
            if (any(viewportSize < 1.0f))
                return false;

            const float3 centerOS = meshlet.BoundingSphere.xyz;
            const float radiusOS = max(meshlet.BoundingSphere.w, 0.0f);
            const float4x4 o2w = instanceData.ObjectToWorldMatrix;
            const float3 centerWS = mul(o2w, float4(centerOS, 1.0f)).xyz;
            const float3 axisX = float3(o2w._m00, o2w._m10, o2w._m20) * radiusOS;
            const float3 axisY = float3(o2w._m01, o2w._m11, o2w._m21) * radiusOS;
            const float3 axisZ = float3(o2w._m02, o2w._m12, o2w._m22) * radiusOS;

            const float4 centerCS = mul(_GPUDrivenDebugViewProjMatrix, float4(centerWS, 1.0f));
            const float4 clipAxisX = mul(_GPUDrivenDebugViewProjMatrix, float4(axisX, 0.0f));
            const float4 clipAxisY = mul(_GPUDrivenDebugViewProjMatrix, float4(axisY, 0.0f));
            const float4 clipAxisZ = mul(_GPUDrivenDebugViewProjMatrix, float4(axisZ, 0.0f));

            float2 minPx = viewportSize;
            float2 maxPx = 0.0f;

            [unroll]
            for (uint cornerIndex = 0u; cornerIndex < 8u; ++cornerIndex)
            {
                const float sx = (cornerIndex & 1u) != 0u ? 1.0f : -1.0f;
                const float sy = (cornerIndex & 2u) != 0u ? 1.0f : -1.0f;
                const float sz = (cornerIndex & 4u) != 0u ? 1.0f : -1.0f;
                const float4 clip = centerCS + sx * clipAxisX + sy * clipAxisY + sz * clipAxisZ;

                if (clip.w <= 1e-4f || clip.z <= 0.0f || clip.z >= clip.w)
                    return false;

                float2 ndc = clip.xy / clip.w;
                #if UNITY_UV_STARTS_AT_TOP
                ndc.y = -ndc.y;
                #endif
                const float2 px = (ndc * 0.5f + 0.5f) * viewportSize;
                minPx = min(minPx, px);
                maxPx = max(maxPx, px);
            }

            const float2 span = maxPx - minPx;
            return max(span.x, span.y) <= maxClusterPixels;
        }

        bool EvaluateSwRasterEligible(
            const VividInstanceData instanceData,
            const VividDecodedMeshlet meshlet,
            const uint rasterBinIndex)
        {
            const float wpoPadWS = VividGetInstanceWpoPaddingWS(instanceData);
            if (wpoPadWS > 0.0f || rasterBinIndex >= VIVIDRENDERERLISTID_ALPHA_TEST)
                return false;

            return EvaluateSwRasterClusterSmallEnough(instanceData, meshlet);
        }

        bool EvaluateSwMaskedRasterEligible(
            const VividInstanceData instanceData,
            const VividDecodedMeshlet meshlet,
            const uint materialIndex,
            const uint rasterBinIndex)
        {
            const float wpoPadWS = VividGetInstanceWpoPaddingWS(instanceData);
            if (wpoPadWS > 0.0f)
                return false;

            const bool fixedFunctionAlphaTest =
                rasterBinIndex >= VIVIDRENDERERLISTID_ALPHA_TEST
                && rasterBinIndex < VIVIDRENDERERLISTID_COUNT;
            const bool slabStaticMaskedFallback =
                VividMaterialAllowsStaticMaskedSwFallback(materialIndex, wpoPadWS);
            if (!fixedFunctionAlphaTest && !slabStaticMaskedFallback)
                return false;

            return EvaluateSwRasterClusterSmallEnough(instanceData, meshlet);
        }

        float RemapDepthPerceptual(float deviceDepth)
        {
            float linearDepth = LinearEyeDepth(deviceDepth, _ZBufferParams);
            return saturate(1.0f - log2(1.0f + max(linearDepth, 0.0f) * 0.25f) / 6.0f);
        }

        float3 EvaluateDepthHeatmap(float perceptualDepth)
        {
            float d = saturate(perceptualDepth);
            float3 dark = float3(0.05, 0.08, 0.20);
            float3 mid = float3(0.15, 0.62, 0.78);
            float3 bright = float3(0.98, 0.96, 0.85);
            return d < 0.5f ? lerp(dark, mid, d * 2.0f) : lerp(mid, bright, (d - 0.5f) * 2.0f);
        }
        ENDHLSL

        // Pass 0: Legacy VisibilityBufferDebugPass compatibility
        Pass
        {
            Name "VisibilityBufferDebug"
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #define VIVID_VISIBILITY_BUFFER_DEBUG_INSTANCE 0
            #define VIVID_VISIBILITY_BUFFER_DEBUG_CLUSTER 1
            #define VIVID_VISIBILITY_BUFFER_DEBUG_CLUSTER_LOD 2
            #define VIVID_VISIBILITY_BUFFER_DEBUG_TRIANGLE 3
            #define VIVID_VISIBILITY_BUFFER_DEBUG_WIREFRAME 4
            #define VIVID_VISIBILITY_BUFFER_DEBUG_BARYCENTRIC 5

            #define VIVID_VISIBILITY_ATTRIBUTE_COMPARISON_DISABLED 0
            #define VIVID_VISIBILITY_ATTRIBUTE_COMPARISON_ATTRIBUTES0_ERROR 1

            VividBarycentricDerivatives ResolveDebugBarycentric(
                VividVisibilityBufferValue value,
                float4 positionCS)
            {
                VividInstanceData instanceData = PullInstanceData(value.InstanceID);
                VividDecodedMeshlet meshlet = PullMeshletData(value.MeshletID);
                float4 clipPosition0 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 0u);
                float4 clipPosition1 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 1u);
                float4 clipPosition2 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 2u);
                float2 pixelNdc = ScreenCoordsToNDC(positionCS);
                return CalculateFullBarycentric(
                    clipPosition0,
                    clipPosition1,
                    clipPosition2,
                    pixelNdc,
                    _ScreenSize.zw);
            }

            float4 ResolveAttributes0Error(
                VividVisibilityBufferValue value,
                float4 positionCS,
                float2 uv)
            {
                const VividBarycentricDerivatives barycentric =
                    ResolveDebugBarycentric(value, positionCS);
                const VividDecodedMeshlet meshlet = PullMeshletData(
                    value.MeshletID);
                const uint3 indices = uint3(
                    PullDebugIndex(meshlet, value.IndexID + 0u),
                    PullDebugIndex(meshlet, value.IndexID + 1u),
                    PullDebugIndex(meshlet, value.IndexID + 2u));
                const VividDecodedMeshletVertex vertex0 =
                    DecodeVividMeshletVertex(
                        _SharedVertexBuffer[meshlet.VertexOffset + indices.x]);
                const VividDecodedMeshletVertex vertex1 =
                    DecodeVividMeshletVertex(
                        _SharedVertexBuffer[meshlet.VertexOffset + indices.y]);
                const VividDecodedMeshletVertex vertex2 =
                    DecodeVividMeshletVertex(
                        _SharedVertexBuffer[meshlet.VertexOffset + indices.z]);
                const float3 reconstructedU = InterpolateWithBarycentric(
                    barycentric,
                    vertex0.UV.x,
                    vertex1.UV.x,
                    vertex2.UV.x);
                const float3 reconstructedV = InterpolateWithBarycentric(
                    barycentric,
                    vertex0.UV.y,
                    vertex1.UV.y,
                    vertex2.UV.y);
                const float4 reconstructedAttributes0 = float4(
                    reconstructedU.x,
                    reconstructedV.x,
                    reconstructedU.y,
                    reconstructedV.y);
                const float2 attributes0Uv = ApplyScaleBias(
                    uv,
                    _VisibilityBufferAttributes0ScaleBias);
                const float4 storedAttributes0 = SAMPLE_TEXTURE2D_LOD(
                    _VisibilityBufferAttributes0,
                    sampler_PointClamp,
                    attributes0Uv,
                    0);
                return abs(reconstructedAttributes0 - storedAttributes0);
            }

            uint ResolveDebugSeed(VividVisibilityBufferValue value)
            {
                if (_VisualizationMode == VIVID_VISIBILITY_BUFFER_DEBUG_INSTANCE)
                    return value.InstanceID;

                if (_VisualizationMode == VIVID_VISIBILITY_BUFFER_DEBUG_CLUSTER_LOD)
                    return ResolveClusterLODFromFinest(value);

                if (_VisualizationMode == VIVID_VISIBILITY_BUFFER_DEBUG_TRIANGLE)
                    return value.IndexID / 3u;

                return value.MeshletID;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                VividVisibilityBufferValue value;
                if (!TryLoadVisibilityBufferValue(input.uv, value))
                    return 0;

                float exposureMultiplier = exp2(_DebugExposure);
                if (_AttributeComparisonMode
                    == VIVID_VISIBILITY_ATTRIBUTE_COMPARISON_ATTRIBUTES0_ERROR)
                {
                    return saturate(
                        ResolveAttributes0Error(
                            value,
                            input.positionCS,
                            input.uv)
                        * exposureMultiplier);
                }
                if (_VisualizationMode == VIVID_VISIBILITY_BUFFER_DEBUG_BARYCENTRIC)
                {
                    VividBarycentricDerivatives barycentric = ResolveDebugBarycentric(
                        value,
                        input.positionCS);
                    return float4(saturate(barycentric.lambda) * exposureMultiplier, 1.0);
                }

                if (_VisualizationMode == VIVID_VISIBILITY_BUFFER_DEBUG_WIREFRAME)
                {
                    VividBarycentricDerivatives barycentric = ResolveDebugBarycentric(
                        value,
                        input.positionCS);
                    float baryMinValue = min(
                        barycentric.lambda.x,
                        min(barycentric.lambda.y, barycentric.lambda.z));
                    float threshold = _ScreenSize.z * _WireframeThickness;
                    float wireBlend = smoothstep(threshold, threshold + 0.01, baryMinValue);
                    float3 faceColor = HashColor(value.MeshletID) * exposureMultiplier;
                    return float4(lerp(1.0.xxx, faceColor, wireBlend), 1.0);
                }

                if (_VisualizationMode == VIVID_VISIBILITY_BUFFER_DEBUG_CLUSTER_LOD)
                    return float4(EvaluateLODColor(ResolveClusterLODFromFinest(value)) * exposureMultiplier, 1.0);

                return float4(HashColor(ResolveDebugSeed(value)) * exposureMultiplier, 1.0);
            }
            ENDHLSL
        }

        // Pass 1: Zero-Graph-Edit GPUDriven Debug Views (owned by VisibilityBufferPass, composited by FinalBlitPass)
        Pass
        {
            Name "GPUDrivenDebugView"
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragGPUDriven

            #define VIVID_GPUDRIVEN_DEBUG_NONE 0
            #define VIVID_GPUDRIVEN_DEBUG_OVERVIEW 1
            #define VIVID_GPUDRIVEN_DEBUG_CLUSTER 2
            #define VIVID_GPUDRIVEN_DEBUG_CLUSTER_LOD 3
            #define VIVID_GPUDRIVEN_DEBUG_INSTANCE 4
            #define VIVID_GPUDRIVEN_DEBUG_TRIANGLE 5
            #define VIVID_GPUDRIVEN_DEBUG_WIREFRAME 6
            #define VIVID_GPUDRIVEN_DEBUG_BARYCENTRIC 7
            #define VIVID_GPUDRIVEN_DEBUG_RASTERIZER_PATH 8
            #define VIVID_GPUDRIVEN_DEBUG_NANITE_TESSELLATION 9
            #define VIVID_GPUDRIVEN_DEBUG_TRIANGLE_DENSITY 10
            #define VIVID_GPUDRIVEN_DEBUG_MATERIAL_ID 11
            #define VIVID_GPUDRIVEN_DEBUG_SLAB_PROGRAM 12
            #define VIVID_GPUDRIVEN_DEBUG_CULL_MODE_ALPHA_TEST 13
            #define VIVID_GPUDRIVEN_DEBUG_OCCLUDER_HZB 14
            #define VIVID_GPUDRIVEN_DEBUG_VISIBILITY_DEPTH 15

            float3 EvaluateOccluderHzb(float2 uv, float2 pixelPos, float exposureMultiplier)
            {
                if (_OccluderDepthPyramidParams.x < 0.5f)
                    return UnavailableStripeColor(pixelPos);

                float2 hzbUv = saturate(uv) * _OccluderDepthPyramidParams.zw;
                float depth = SAMPLE_TEXTURE2D_LOD(
                    _OccluderDepthPyramid,
                    sampler_PointClamp,
                    hzbUv,
                    _OccluderDepthPyramidParams.y).r;
                if (abs(depth - UNITY_RAW_FAR_CLIP_VALUE) <= 1e-6f)
                    return float3(0.02, 0.02, 0.03);

                return EvaluateDepthHeatmap(RemapDepthPerceptual(depth) * exposureMultiplier);
            }

            float3 EvaluateVisibilityDepth(float2 uv, float exposureMultiplier)
            {
                float2 depthUv = ApplyScaleBias(uv, _DepthTextureScaleBias);
                float depth = SAMPLE_TEXTURE2D_LOD(_DepthTexture, sampler_PointClamp, depthUv, 0).r;
                if (abs(depth - UNITY_RAW_FAR_CLIP_VALUE) <= 1e-6f)
                    return float3(0.02, 0.02, 0.03);

                return EvaluateDepthHeatmap(RemapDepthPerceptual(depth) * exposureMultiplier);
            }

            float3 EvaluateTriangleDensity(VividVisibilityBufferValue value)
            {
                VividInstanceData instanceData = PullInstanceData(value.InstanceID);
                VividDecodedMeshlet meshlet = PullMeshletData(value.MeshletID);
                float4 c0 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 0u);
                float4 c1 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 1u);
                float4 c2 = PullDebugClipPosition(instanceData, meshlet, value.IndexID + 2u);

                float2 s0 = (c0.xy / max(abs(c0.w), 1e-5f) * 0.5f + 0.5f) * _GPUDrivenDebugViewportSize.xy;
                float2 s1 = (c1.xy / max(abs(c1.w), 1e-5f) * 0.5f + 0.5f) * _GPUDrivenDebugViewportSize.xy;
                float2 s2 = (c2.xy / max(abs(c2.w), 1e-5f) * 0.5f + 0.5f) * _GPUDrivenDebugViewportSize.xy;

                float2 e0 = s1 - s0;
                float2 e1 = s2 - s0;
                float areaPx = max(0.5f * abs(e0.x * e1.y - e0.y * e1.x), 1e-4f);

                // Map log2(areaPx) across [0..6] -> [1px^2 .. 64px^2]
                float t = saturate(log2(areaPx) / 6.0f);
                if (areaPx < 1.0f)
                {
                    float sub = saturate(1.0f - areaPx);
                    return lerp(float3(0.98, 0.14, 0.14), float3(1.0, 0.92, 0.92), sub);
                }
                if (t < 0.333f) // 1..4 px^2: Red -> Orange
                    return lerp(float3(0.98, 0.16, 0.14), float3(0.98, 0.58, 0.10), t / 0.333f);
                if (t < 0.666f) // 4..16 px^2: Orange -> Yellow -> Green
                    return lerp(float3(0.98, 0.88, 0.16), float3(0.18, 0.86, 0.32), (t - 0.333f) / 0.333f);
                // 16..64+ px^2: Green -> Blue
                return lerp(float3(0.18, 0.86, 0.32), float3(0.16, 0.42, 0.96), (t - 0.666f) / 0.334f);
            }

            float3 EvaluateRasterizerPath(VividVisibilityBufferValue value)
            {
                VividInstanceData instanceData = PullInstanceData(value.InstanceID);
                uint materialIndex = instanceData.MaterialIndex;

                VividMaterialRuntimeHeader runtimeHeader;
                VividMaterialProgramData programData;
                uint programStatus = VividGetMaterialProgramStatus(materialIndex, runtimeHeader, programData);
                float effectiveWpoPadWS = VividGetInstanceWpoPaddingWS(instanceData);
                VividMaterialData materialData = PullMaterialData(materialIndex);
                uint resolvedRendererListID = GetRendererListID(instanceData, materialData);
                uint rasterBinIndex = ResolveMainRasterBin(
                    materialIndex,
                    resolvedRendererListID,
                    (uint)max(_GPUDrivenDebugRasterBinCount, VIVIDRENDERERLISTID_COUNT),
                    effectiveWpoPadWS);
                VividDecodedMeshlet meshlet = PullMeshletData(value.MeshletID);

                if (EvaluateSwMaskedRasterEligible(instanceData, meshlet, materialIndex, rasterBinIndex))
                    return float3(0.10, 0.86, 0.72);     // Teal: Compute SW Masked Raster (Micro-polygon Foliage/AlphaClip)

                bool programmableRaster = programStatus == VIVID_MATERIAL_PROGRAM_KNOWN
                    && (programData.CapabilityFlags & VIVIDMATERIALPROGRAMCAPABILITIES_PROGRAMMABLE_RASTER) != 0u
                    && !VividMaterialAllowsStaticOpaqueFallback(materialIndex, effectiveWpoPadWS);

                if (programmableRaster)
                {
                    if (IsNaniteTessellatedProgram(runtimeHeader.ProgramID))
                        return float3(1.00, 0.18, 0.48); // Magenta: Nanite Tessellation Compute Raster

                    return float3(0.74, 0.26, 0.98);     // Purple: HW Programmable Slab Raster
                }

                if (_GPUDrivenDebugSwParams.w > 0.5f
                    && (materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_NANITE_TESSELLATION) != 0u)
                {
                    return float3(1.00, 0.18, 0.48); // Magenta: Nanite Tessellation Compute Raster (Terrain)
                }

                bool alphaTest = (resolvedRendererListID & VIVIDRENDERERLISTID_ALPHA_TEST) != 0u;
                if (alphaTest)
                    return float3(0.98, 0.82, 0.16);     // Yellow: HW Fixed-Function AlphaTest

                if (EvaluateSwRasterEligible(instanceData, meshlet, rasterBinIndex))
                    return float3(0.14, 0.88, 0.36);     // Green: Compute SW Raster (Micro-polygon)

                if (_GPUDrivenDebugSwParams.z > 0.5f)
                    return float3(0.10, 0.84, 0.82);     // Teal: Experimental Mesh Shader HW Raster

                return float3(0.18, 0.52, 0.98);         // Blue: HW Fixed-Function Opaque
            }

            float3 EvaluateNaniteTessellation(VividVisibilityBufferValue value, float2 uv, float2 pixelPos)
            {
                if (_GPUDrivenDebugSwParams.w < 0.5f)
                    return UnavailableStripeColor(pixelPos);

                VividInstanceData instanceData = PullInstanceData(value.InstanceID);
                uint materialIndex = instanceData.MaterialIndex;
                VividMaterialRuntimeHeader runtimeHeader;
                VividMaterialProgramData programData;
                uint programStatus = VividGetMaterialProgramStatus(materialIndex, runtimeHeader, programData);
                bool programmableRaster = programStatus == VIVID_MATERIAL_PROGRAM_KNOWN
                    && (programData.CapabilityFlags & VIVIDMATERIALPROGRAMCAPABILITIES_PROGRAMMABLE_RASTER) != 0u;

                if (programmableRaster && IsNaniteTessellatedProgram(runtimeHeader.ProgramID))
                {
                    uint microTriId;
                    if (TryLoadTessDebugMicroTriId(uv, microTriId))
                    {
                        float3 microTint = HashMicroTriColor(microTriId);
                        float3 warmHue = lerp(float3(1.0, 0.14, 0.48), float3(1.0, 0.72, 0.14), microTint.x);
                        return saturate(warmHue * lerp(0.55, 1.15, microTint.y));
                    }

                    float3 clusterTint = HashColor(value.MeshletID);
                    return lerp(float3(1.0, 0.18, 0.45), float3(1.0, 0.65, 0.15), clusterTint.x);
                }

                if (materialIndex < _MaterialDataCount)
                {
                    VividMaterialData materialData = PullMaterialData(materialIndex);
                    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_NANITE_TESSELLATION) != 0u)
                    {
                        uint microTriId;
                        if (TryLoadTessDebugMicroTriId(uv, microTriId))
                        {
                            float3 microTint = HashMicroTriColor(microTriId);
                            float3 warmHue = lerp(float3(1.0, 0.14, 0.48), float3(1.0, 0.72, 0.14), microTint.x);
                            return saturate(warmHue * lerp(0.55, 1.15, microTint.y));
                        }

                        float3 clusterTint = HashColor(value.MeshletID);
                        return lerp(float3(1.0, 0.18, 0.45), float3(1.0, 0.65, 0.15), clusterTint.x);
                    }
                }

                if (programmableRaster)
                    return float3(0.24, 0.18, 0.42);

                float2 depthUv = ApplyScaleBias(uv, _DepthTextureScaleBias);
                float depth = SAMPLE_TEXTURE2D_LOD(_DepthTexture, sampler_PointClamp, depthUv, 0).r;
                float lum = 0.08 + 0.24 * RemapDepthPerceptual(depth);
                return lum.xxx;
            }

            float3 EvaluateSlabProgram(VividVisibilityBufferValue value)
            {
                uint materialIndex = PullInstanceMaterialIndex(value.InstanceID);
                VividMaterialRuntimeHeader runtimeHeader;
                VividMaterialProgramData programData;
                uint status = VividGetMaterialProgramStatus(materialIndex, runtimeHeader, programData);

                if (status == VIVID_MATERIAL_PROGRAM_KNOWN_FAILURE)
                    return float3(1.0, 0.05, 0.05);
                if (status == VIVID_MATERIAL_PROGRAM_LEGACY_FALLBACK)
                    return float3(0.45, 0.45, 0.48);

                if (runtimeHeader.ProgramID == VIVIDMATERIALPROGRAMID_STANDARD_SINGLE_SLAB)
                    return float3(0.26, 0.64, 0.96);
                if (runtimeHeader.ProgramID == VIVIDMATERIALPROGRAMID_DUAL_SLAB_HORIZONTAL_MIX)
                    return float3(0.14, 0.84, 0.86);
                if (runtimeHeader.ProgramID == VIVIDMATERIALPROGRAMID_DUAL_SLAB_VERTICAL_LAYER)
                    return float3(0.18, 0.82, 0.56);

                float3 color = HashColor(runtimeHeader.ProgramID * 29u + 7u);
                if ((programData.CapabilityFlags & VIVIDMATERIALPROGRAMCAPABILITIES_PROGRAMMABLE_RASTER) != 0u)
                    color = saturate(color * 1.15f + float3(0.12f, 0.0f, 0.08f));
                return color;
            }

            float3 EvaluateCullModeAndAlphaTest(VividVisibilityBufferValue value)
            {
                VividInstanceData instanceData = PullInstanceData(value.InstanceID);
                VividMaterialData materialData = PullMaterialData(instanceData.MaterialIndex);
                uint resolved = GetRendererListID(instanceData, materialData);
                bool alphaTest = (resolved & VIVIDRENDERERLISTID_ALPHA_TEST) != 0u;
                bool cullOff = (resolved & VIVIDRENDERERLISTID_CULL_OFF) != 0u;
                bool cullFront = (resolved & VIVIDRENDERERLISTID_CULL_FRONT) != 0u;

                if (alphaTest)
                {
                    if (cullOff) return float3(0.96, 0.22, 0.78);   // Magenta: Double-Sided AlphaTest
                    if (cullFront) return float3(0.98, 0.52, 0.14); // Orange: Front-Culled AlphaTest
                    return float3(0.98, 0.86, 0.16);                // Yellow: Back-Culled AlphaTest
                }

                if (cullOff) return float3(0.16, 0.84, 0.36);       // Green: Double-Sided Opaque
                if (cullFront) return float3(0.14, 0.84, 0.94);     // Cyan: Front-Culled Opaque (Flipped)
                return float3(0.20, 0.50, 0.96);                    // Blue: Back-Culled Opaque
            }

            float3 EvaluateSingleMode(int mode, float2 uv, float2 pixelPos, float exposureMultiplier)
            {
                if (mode == VIVID_GPUDRIVEN_DEBUG_OCCLUDER_HZB)
                    return EvaluateOccluderHzb(uv, pixelPos, exposureMultiplier);

                if (mode == VIVID_GPUDRIVEN_DEBUG_VISIBILITY_DEPTH)
                    return EvaluateVisibilityDepth(uv, exposureMultiplier);

                VividVisibilityBufferValue value;
                if (!TryLoadVisibilityBufferValue(uv, value))
                {
                    if (mode == VIVID_GPUDRIVEN_DEBUG_NANITE_TESSELLATION && _GPUDrivenDebugSwParams.w < 0.5f)
                        return UnavailableStripeColor(pixelPos);
                    return float3(0.02, 0.02, 0.03);
                }

                if (mode == VIVID_GPUDRIVEN_DEBUG_CLUSTER)
                    return HashColor(value.MeshletID) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_CLUSTER_LOD)
                    return EvaluateLODColor(ResolveClusterLODFromFinest(value)) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_INSTANCE)
                    return HashColor(value.InstanceID) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_TRIANGLE)
                {
                    if (_GPUDrivenDebugSwParams.w > 0.5f && _GPUDrivenDebugTessMicroTriEnabled != 0)
                    {
                        VividInstanceData triInstance = PullInstanceData(value.InstanceID);
                        uint triMatIndex = triInstance.MaterialIndex;
                        bool isTessPixel = false;
                        if (triMatIndex < _MaterialDataCount
                            && (PullMaterialData(triMatIndex).MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_NANITE_TESSELLATION) != 0u)
                        {
                            isTessPixel = true;
                        }
                        else
                        {
                            VividMaterialRuntimeHeader triHeader;
                            VividMaterialProgramData triProg;
                            uint triStatus = VividGetMaterialProgramStatus(triMatIndex, triHeader, triProg);
                            isTessPixel = triStatus == VIVID_MATERIAL_PROGRAM_KNOWN
                                && (triProg.CapabilityFlags & VIVIDMATERIALPROGRAMCAPABILITIES_PROGRAMMABLE_RASTER) != 0u
                                && IsNaniteTessellatedProgram(triHeader.ProgramID);
                        }

                        uint microTriId;
                        if (isTessPixel && TryLoadTessDebugMicroTriId(uv, microTriId))
                            return HashMicroTriColor(microTriId) * exposureMultiplier;
                    }

                    return HashColor(value.MeshletID * 131u + (value.IndexID / 3u)) * exposureMultiplier;
                }

                if (mode == VIVID_GPUDRIVEN_DEBUG_BARYCENTRIC)
                {
                    VividBarycentricDerivatives bary = ResolveDebugBarycentricFromUv(
                        value,
                        uv,
                        _GPUDrivenDebugViewportSize.zw);
                    return saturate(bary.lambda) * exposureMultiplier;
                }

                if (mode == VIVID_GPUDRIVEN_DEBUG_WIREFRAME)
                {
                    VividBarycentricDerivatives bary = ResolveDebugBarycentricFromUv(
                        value,
                        uv,
                        _GPUDrivenDebugViewportSize.zw);
                    float3 edgeWidth = max(abs(bary.ddx) + abs(bary.ddy), 1e-5f);
                    float3 distPx = bary.lambda / edgeWidth;
                    float minDistPx = min(distPx.x, min(distPx.y, distPx.z));
                    float wireWidthPx = max(_WireframeThickness * 0.05f, 0.2f);
                    float wireBlend = smoothstep(wireWidthPx * 0.5f, wireWidthPx + 0.35f, minDistPx);
                    float3 faceColor = HashColor(value.MeshletID) * 0.85f * exposureMultiplier;
                    float3 wireColor = float3(0.98, 0.98, 1.0);
                    return lerp(wireColor, faceColor, wireBlend);
                }

                if (mode == VIVID_GPUDRIVEN_DEBUG_RASTERIZER_PATH)
                    return EvaluateRasterizerPath(value) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_NANITE_TESSELLATION)
                    return EvaluateNaniteTessellation(value, uv, pixelPos) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_TRIANGLE_DENSITY)
                    return EvaluateTriangleDensity(value) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_MATERIAL_ID)
                    return HashColor(PullInstanceMaterialIndex(value.InstanceID)) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_SLAB_PROGRAM)
                    return EvaluateSlabProgram(value) * exposureMultiplier;

                if (mode == VIVID_GPUDRIVEN_DEBUG_CULL_MODE_ALPHA_TEST)
                    return EvaluateCullModeAndAlphaTest(value) * exposureMultiplier;

                return HashColor(value.MeshletID) * exposureMultiplier;
            }

            float4 FragGPUDriven(Varyings input) : SV_Target
            {
                float exposureMultiplier = exp2(_DebugExposure);

                if (_VisualizationMode == VIVID_GPUDRIVEN_DEBUG_OVERVIEW)
                {
                    // Draw a crisp top border above the 4-panel strip.
                    if (input.positionCS.y < 2.0f)
                        return float4(0.08, 0.08, 0.10, 1.0);

                    float scaledX = saturate(input.uv.x) * 4.0f;
                    uint panelIndex = min(3u, (uint)floor(scaledX));
                    float localX = frac(scaledX);

                    // Crisp dark vertical dividers between panels.
                    if ((panelIndex > 0u && localX < 0.004f) || (panelIndex < 3u && localX > 0.996f))
                        return float4(0.08, 0.08, 0.10, 1.0);

                    float2 panelUv = float2(localX, input.uv.y);
                    int panelMode = VIVID_GPUDRIVEN_DEBUG_CLUSTER;
                    if (panelIndex == 1u)
                        panelMode = VIVID_GPUDRIVEN_DEBUG_CLUSTER_LOD;
                    else if (panelIndex == 2u)
                        panelMode = VIVID_GPUDRIVEN_DEBUG_RASTERIZER_PATH;
                    else if (panelIndex == 3u)
                        panelMode = _OccluderDepthPyramidParams.x > 0.5f
                            ? VIVID_GPUDRIVEN_DEBUG_OCCLUDER_HZB
                            : VIVID_GPUDRIVEN_DEBUG_VISIBILITY_DEPTH;

                    return float4(EvaluateSingleMode(panelMode, panelUv, input.positionCS.xy, exposureMultiplier), 1.0);
                }

                return float4(
                    EvaluateSingleMode(_VisualizationMode, input.uv, input.positionCS.xy, exposureMultiplier),
                    1.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
