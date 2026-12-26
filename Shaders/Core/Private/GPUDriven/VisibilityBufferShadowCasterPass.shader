Shader "Hidden/VividRP/GPUDriven/VisibilityBufferShadowCasterPass"
{
    Properties
    {
        [HideInInspector] _Cull("Cull", Float) = 2
        [HideInInspector] _VSMRasterWindowPages("Raster Window Pages", Integer) = 1
        [HideInInspector] _ZWrite("ZWrite", Float) = 1
        [HideInInspector] _ZTest("ZTest", Float) = 4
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
            Name "ShadowCaster"
            Tags
            {
                "LightMode" = "ShadowCaster"
            }

            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM

            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 5.0
            #pragma require randomwrite
            #pragma require wavebasic : VIVID_VSM_PAGE_CASTER
            #pragma use_dxc
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma multi_compile_local_fragment _ VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE
            #pragma multi_compile_local_fragment _ VIVID_VSM_CASTER
            #pragma multi_compile_local _ VIVID_VSM_PAGE_CASTER

            #define VIVIDRP_SHADERPASS_SHADOW_CASTER 1
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividGPUDrivenCommon.hlsl"
            #if !defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
                #define VIVID_GPU_DRIVEN_TEXTURE_BACKEND_BINDLESS 1
            #endif
            #include_with_pragmas "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividSurfaceSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMaterialCoverage.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapProjection.hlsl"

            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"

            StructuredBuffer<VividMeshletRenderRequestPacked> _VisibleMeshletRenderRequests;
#if defined(VIVID_VSM_PAGE_CASTER)
            int _VSMRasterWindowPages;
            int _VSMUnifiedViewMode;
            StructuredBuffer<uint4> _VSMPrototypeMeshletPageRequests;
            StructuredBuffer<uint> _VSMPrototypeMeshletRasterPages;
            StructuredBuffer<VividVSMActiveView> _VSMUnifiedActiveViews;
#endif
            StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer;
            ByteAddressBuffer _SharedIndexBuffer;
            float4 _ShadowBias;

            struct Attributes
            {
                uint vertexID : SV_VertexID;
                uint instanceID : SV_InstanceID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation uint instanceIndex : TEXCOORD0;
                float2 uv0 : TEXCOORD1;
#if defined(VIVID_VSM_PAGE_CASTER)
                float4 pageClipDistances : SV_ClipDistance0;
                nointerpolation uint virtualPageIndex : TEXCOORD2;
                nointerpolation uint2 windowExtent : TEXCOORD3;
                nointerpolation uint2 mipAddressing : TEXCOORD4;
                uint renderTargetArrayIndex : SV_RenderTargetArrayIndex;
#endif
            };

            uint PullIndex(const VividDecodedMeshlet meshlet, const uint indexID)
            {
                const uint absoluteIndexID = meshlet.TriangleOffset + indexID;
                const uint packedIndices = _SharedIndexBuffer.Load((absoluteIndexID / 4u) * 4u);
                const uint shiftAmount = (absoluteIndexID % 4u) * 8u;
                return (packedIndices >> shiftAmount) & 0xFFu;
            }

            VividDecodedMeshletVertex PullVertex(const VividDecodedMeshlet meshlet, const uint index)
            {
                return DecodeVividMeshletVertex(_SharedVertexBuffer[meshlet.VertexOffset + index]);
            }

            float4 ApplyVividShadowClamping(float4 positionCS)
            {
            #if UNITY_REVERSED_Z
                float clampedZ = min(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
            #else
                float clampedZ = max(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
            #endif

                positionCS.z = lerp(positionCS.z, clampedZ, round(_ShadowBias.z) == 1.0 ? 1.0 : 0.0);
                return positionCS;
            }

#if defined(VIVID_VSM_PAGE_CASTER)
            float4 GetVSMPageClipDistances(
                float4 positionCS,
                uint virtualPageIndex,
                uint cascadeIndex,
                uint2 windowExtent)
            {
                const uint pagesPerAxis = (uint)max(
                    _VSMPrototypePagesPerAxis,
                    1);
                const uint pagesPerCascade = pagesPerAxis * pagesPerAxis;
                const uint cascadePageIndex = virtualPageIndex
                    - cascadeIndex * pagesPerCascade;
                const uint2 pageCoord = uint2(
                    cascadePageIndex % pagesPerAxis,
                    cascadePageIndex / pagesPerAxis);
                const float2 pageMinUV = (float2)pageCoord
                    / (float)pagesPerAxis;
                const float2 pageMaxUV = (float2)(pageCoord + windowExtent)
                    / (float)pagesPerAxis;
                const float minNdcX = pageMinUV.x * 2.0 - 1.0;
                const float maxNdcX = pageMaxUV.x * 2.0 - 1.0;
#if UNITY_UV_STARTS_AT_TOP
                const float minNdcY = 1.0 - pageMaxUV.y * 2.0;
                const float maxNdcY = 1.0 - pageMinUV.y * 2.0;
#else
                const float minNdcY = pageMinUV.y * 2.0 - 1.0;
                const float maxNdcY = pageMaxUV.y * 2.0 - 1.0;
#endif
                return float4(
                    positionCS.x - minNdcX * positionCS.w,
                    maxNdcX * positionCS.w - positionCS.x,
                    positionCS.y - minNdcY * positionCS.w,
                    maxNdcY * positionCS.w - positionCS.y);
            }
#endif

            Varyings Vert(Attributes input)
            {
                InitIndirectDrawArgs(0);

                Varyings output;
                output.positionCS = float4(-2.0, -2.0, 0.0, 1.0);
                output.instanceIndex = 0u;
                output.uv0 = 0.0;
#if defined(VIVID_VSM_PAGE_CASTER)
                output.pageClipDistances = -1.0;
                output.virtualPageIndex = 0u;
                output.windowExtent = 1u;
                output.mipAddressing = uint2(0u, 1u);
                output.renderTargetArrayIndex = 0u;
#endif

                const uint instanceID = GetIndirectInstanceID_Base(input.instanceID);
                const uint vertexID = GetIndirectVertexID_Base(input.vertexID);
#if defined(VIVID_VSM_PAGE_CASTER)
                uint4 pageRequest;
                uint virtualPageIndex;
                uint cascadeIndex;
                uint2 windowExtent = 1u;
                uint unifiedMipBase = 0u;
                uint unifiedMipPages = 1u;
                uint unifiedVirtualResolution = (uint)max(_VSMPrototypeVirtualResolution, 1);
                if (_VSMUnifiedViewMode != 0)
                {
                    pageRequest = _VSMPrototypeMeshletPageRequests[instanceID];
                    virtualPageIndex = pageRequest.z;
                    uint activeViewIndex = VividVSMDecodeUnifiedActiveView(pageRequest.w);
                    windowExtent = VividVSMDecodeUnifiedWindowExtent(pageRequest.w);
                    VividVSMActiveView activeView = _VSMUnifiedActiveViews[activeViewIndex];
                    cascadeIndex = activeView.vsmId;
                    VividVSMProjection activeProj = _VSMProjections[cascadeIndex];
                    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
                    unifiedVirtualResolution = max(activeView.virtualResolution, pageSize);
                    unifiedMipPages = max(unifiedVirtualResolution / pageSize, 1u);
                    unifiedMipBase = VividVSMCalcProjectionPageIndex(activeProj, activeView.mipLevel, 0u);
                }
                else if (GetCommandID(0) >= VIVIDRENDERERLISTID_COUNT)
                {
                    const uint pageCount = _VSMPrototypeMeshletRasterPages[0];
                    if (pageCount == 0u)
                        return output;
                    const uint localInstance = GetIndirectInstanceID(input.instanceID);
                    const uint requestEnd = instanceID - localInstance;
                    pageRequest = _VSMPrototypeMeshletPageRequests[
                        requestEnd - 1u - localInstance / pageCount];
                    const uint pagesPerAxis = (uint)max(_VSMPrototypePagesPerAxis, 1);
                    const uint pagesPerCascade = pagesPerAxis * pagesPerAxis;
                    cascadeIndex = pageRequest.w / pagesPerCascade;
                    uint pageOrdinal = localInstance % pageCount;
                    if (pageOrdinal >= _VSMPrototypeMeshletRasterPages[1u + cascadeIndex])
                        return output;
                    uint pageOffset = _VSMPrototypeMeshletRasterPages[1u + VIVID_VSM_RASTER_MAX_LEVELS + cascadeIndex];
                    virtualPageIndex = _VSMPrototypeMeshletRasterPages[pageOffset + pageOrdinal];
                    uint2 windowMin = uint2(virtualPageIndex % pagesPerAxis,
                        (virtualPageIndex / pagesPerAxis) % pagesPerAxis);
                    uint2 boundsMin = uint2(pageRequest.z % pagesPerAxis,
                        (pageRequest.z / pagesPerAxis) % pagesPerAxis);
                    uint2 boundsMax = uint2(pageRequest.w % pagesPerAxis,
                        (pageRequest.w / pagesPerAxis) % pagesPerAxis);
                    uint2 low = max(windowMin, boundsMin);
                    uint2 high = min(windowMin + (uint)max(_VSMRasterWindowPages, 1) - 1u, boundsMax);
                    if (any(low > high)) return output;
                    virtualPageIndex = cascadeIndex * pagesPerCascade + low.y * pagesPerAxis + low.x;
                    windowExtent = high - low + 1u;
                }
                else
                {
                    pageRequest = _VSMPrototypeMeshletPageRequests[instanceID];
                    virtualPageIndex = pageRequest.z;
                    cascadeIndex = pageRequest.w & 0xffu;
                    windowExtent = VividVSMDecodePageWindow(pageRequest.w);
                }
                VividMeshletRenderRequestPacked renderRequest;
                renderRequest.InstanceID_LOD = pageRequest.x;
                renderRequest.MeshletID = pageRequest.y;
#else
                const VividMeshletRenderRequestPacked renderRequest = _VisibleMeshletRenderRequests[instanceID];
#endif
                float4x4 objectToWorldMatrix;
                uint materialIndex;
                float effectiveWpoPadWS;
                if (!TryPullInstanceShadowRasterData(
                        renderRequest.InstanceID_LOD,
                        objectToWorldMatrix,
                        materialIndex,
                        effectiveWpoPadWS))
                {
                    return output;
                }
                bool allowStaticFallback = false;
                #ifdef _ALPHATEST_ON
                allowStaticFallback = VividMaterialAllowsStaticMaskedSwFallback(
                    materialIndex,
                    effectiveWpoPadWS);
                #else
                allowStaticFallback = VividMaterialAllowsStaticOpaqueFallback(
                    materialIndex,
                    effectiveWpoPadWS);
                #endif
                VividMaterialRuntimeHeader runtimeHeader;
                VividMaterialProgramData programData;
                if (!allowStaticFallback
                    && VividGetMaterialProgramStatus(materialIndex, runtimeHeader, programData) == VIVID_MATERIAL_PROGRAM_KNOWN
                    && (programData.CapabilityFlags & VIVIDMATERIALPROGRAMCAPABILITIES_PROGRAMMABLE_RASTER) != 0u)
                {
                    return output;
                }
                const VividDecodedMeshlet meshlet = PullMeshletData(renderRequest.MeshletID);
#if defined(VIVID_VSM_PAGE_CASTER)
                // Large records fan out over all relevant pages. Recheck this
                // particular page before vertex pulling, as well as in compute.
                if (_VSMUnifiedViewMode == 0 && all(windowExtent == 1u) && !VividVSMCasterReceiverSphere(virtualPageIndex,
                        TransformSphere(meshlet.BoundingSphere, objectToWorldMatrix),
                        _VSMProjections[cascadeIndex].worldToShadow)) return output;
#endif
                const uint indexCount = meshlet.TriangleCount * 3u;

                if (vertexID >= indexCount)
                {
                    return output;
                }

                const uint vertexIndex = PullIndex(meshlet, vertexID);
                const VividDecodedMeshletVertex vertex = PullVertex(meshlet, vertexIndex);

                const float3 positionWS = TransformPosition(
                    objectToWorldMatrix,
                    vertex.Position.xyz);
#if defined(VIVID_VSM_PAGE_CASTER)
                output.positionCS = mul(
                    _VSMProjections[cascadeIndex].worldToClip,
                    float4(positionWS, 1.0));
                if (_VSMUnifiedViewMode == 0)
                    output.positionCS = ApplyVividShadowClamping(output.positionCS);
#else
                output.positionCS = TransformWorldToHClip(positionWS);
                output.positionCS = ApplyVividShadowClamping(output.positionCS);
#endif

                output.instanceIndex = renderRequest.InstanceID_LOD;
                output.uv0 = vertex.UV.xy;
#if defined(VIVID_VSM_PAGE_CASTER)
                if (_VSMUnifiedViewMode != 0)
                {
                    output.pageClipDistances = 1.0;
                    const uint pageInMip = virtualPageIndex - unifiedMipBase;
                    const uint2 origin = uint2(pageInMip % unifiedMipPages, pageInMip / unifiedMipPages)
                        * (uint)_VSMPrototypePageSize;
                    output.positionCS = VividVSMToRasterClip(output.positionCS, origin,
                        unifiedVirtualResolution,
                        (uint)_VSMPrototypePageSize * (uint)max(_VSMRasterWindowPages, 1));
                    output.virtualPageIndex = virtualPageIndex;
                    output.windowExtent = windowExtent;
                    output.mipAddressing = uint2(unifiedMipBase, unifiedMipPages);
                    output.renderTargetArrayIndex = 0u;
                }
                else
                {
                    // UE HW VSM uses viewport clipping plus a fragment ViewRect.
                    // Keep page clip planes only for the diagnostic per-page path.
                    output.pageClipDistances = _VSMRasterWindowPages > 1 ? 1.0
                        : GetVSMPageClipDistances(output.positionCS, virtualPageIndex,
                            cascadeIndex, windowExtent);
                    const uint pagesPerAxis = (uint)_VSMPrototypePagesPerAxis;
                    const uint pageInProjection = virtualPageIndex % (pagesPerAxis * pagesPerAxis);
                    const uint2 origin = uint2(pageInProjection % pagesPerAxis,
                        pageInProjection / pagesPerAxis) * (uint)_VSMPrototypePageSize;
                    output.positionCS = VividVSMToRasterClip(output.positionCS, origin,
                        (uint)_VSMPrototypeVirtualResolution,
                        (uint)_VSMPrototypePageSize * (uint)max(_VSMRasterWindowPages, 1));
                    output.virtualPageIndex = virtualPageIndex;
                    output.windowExtent = windowExtent;
                    output.mipAddressing = uint2(0u, pagesPerAxis);
                    output.renderTargetArrayIndex = _VSMRasterWindowPages > 1
                        ? 0u : VividVSMPageTableSlot(_VSMPrototypePageTable[virtualPageIndex],
                            (uint)_VSMPrototypePhysicalPagesPerRow);
                }
#endif

                return output;
            }

            void Frag(Varyings input)
            {
                #ifdef _ALPHATEST_ON
                const float2 uv0Ddx = ddx(input.uv0);
                const float2 uv0Ddy = ddy(input.uv0);
                #endif
#if defined(VIVID_VSM_PAGE_CASTER)
                // Capture derivatives before the receiver mask can split a quad.
                // Resolve once before material/VT coverage and the depth atomic.
                uint2 physicalTexel;
                bool validTexel;
                if (_VSMUnifiedViewMode != 0)
                    validTexel = VividTryResolveVSMWindowPhysicalTexelAxis(input.positionCS,
                        input.virtualPageIndex, input.windowExtent, input.mipAddressing.x,
                        input.mipAddressing.y, physicalTexel);
                else if (_VSMRasterWindowPages > 1)
                    validTexel = VividTryResolveVSMWindowPhysicalTexel(input.positionCS,
                        input.virtualPageIndex, input.windowExtent, physicalTexel);
                else
                {
                    validTexel = VividTryResolveVSMPagePhysicalTexel(input.positionCS,
                        input.virtualPageIndex, physicalTexel);
                }
                if (!validTexel)
                    return;
                #ifdef _ALPHATEST_ON
                // UE ENABLE_EARLY_Z_TEST is enabled for programmable pixels.
                // Keep the entire quad active if any lane can still contribute,
                // preserving material derivative behavior. A stale UAV read can
                // only cause extra work: depth is monotonically increased by max.
                [branch] if (_VSMRasterWindowPages > 1)
                {
                    uint slice = _VSMPrototypeCasterLayer == 0
                        ? VIVID_VSM_STATIC_DEPTH_SLICE : VIVID_VSM_FINAL_DEPTH_SLICE;
                    uint depthPassed = (uint)(_VSMPrototypePhysicalPage[uint3(physicalTexel, slice)]
                        < asuint(saturate(input.positionCS.z)));
                    uint quadPassed = depthPassed | QuadReadAcrossX(depthPassed)
                        | QuadReadAcrossY(depthPassed) | QuadReadAcrossDiagonal(depthPassed);
                    [branch] if (quadPassed == 0u) return;
                }
                #endif
#endif
                #ifdef _ALPHATEST_ON
                const uint materialIndex = PullInstanceMaterialIndex(input.instanceIndex);
                const VividMaterialData materialData = PullMaterialData(materialIndex);
                VividMaterialCoverageEvaluation coverage;
                const uint coverageStatus = VividEvaluateCoverageProgram(
                    materialIndex,
                    input.uv0,
                    uv0Ddx,
                    uv0Ddy,
                    coverage);
                if (coverageStatus == VIVID_MATERIAL_COVERAGE_LEGACY_FALLBACK)
                {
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
                float effectiveCutoff = coverage.AlphaClipThreshold;
                if (VividMaterialAllowsStaticMaskedSwFallback(materialIndex, 0.0f) && effectiveCutoff > 0.0f)
                {
                    const float2 tiledDdx = uv0Ddx * materialData.TextureTilingOffset.xy;
                    const float2 tiledDdy = uv0Ddy * materialData.TextureTilingOffset.xy;
                    const float uvFootprint = sqrt(max(dot(tiledDdx, tiledDdx), dot(tiledDdy, tiledDdy)));
                    const float approxMip = max(0.0f, log2(max(uvFootprint * 1024.0f, 1.0f)));
                    const float mipRelax = min(0.55f * approxMip * 0.065f, 0.55f);
                    effectiveCutoff = max(0.05f, effectiveCutoff * (1.0f - mipRelax));
                }
                clip(coverage.Coverage - effectiveCutoff);
                #endif

#if defined(VIVID_VSM_PAGE_CASTER)
                // Nanite HW raster: use interpolated SV_Position.z directly.
                VividInsertVSMDepth(physicalTexel, asuint(saturate(input.positionCS.z)));
#else
                VividWriteVSMDepth(input.positionCS);
#endif
            }
            ENDHLSL
        }
    }

    FallBack Off
}
