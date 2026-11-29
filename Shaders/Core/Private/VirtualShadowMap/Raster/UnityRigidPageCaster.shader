Shader "Hidden/VividRP/VirtualShadowMap/UnityRigidPageCaster"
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
            Name "VSMUnityRigidPageCaster"

            ZWrite Off
            ZTest Always
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM

            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 5.0
            #pragma require randomwrite
            #pragma use_dxc

            #define VIVID_VSM_PAGE_CASTER 1
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapProjection.hlsl"

            struct VSMUnityRigidInstanceData
            {
                float4x4 objectToWorld;
                float4 localBoundsCenterAndLayer;
                float4 localBoundsExtentAndBatch;
                float4 worldSphere;
            };

            StructuredBuffer<VSMUnityRigidInstanceData> _VSMUnityRigidInstances;
            StructuredBuffer<uint4> _VSMUnityRigidPageRequests;
            StructuredBuffer<uint2> _VSMUnityRigidBatchOffsets;
            int _VSMUnityRigidBatchIndex;
            int _VSMRasterWindowPages;
            float4 _ShadowBias;

            struct Attributes
            {
                float3 positionOS : POSITION;
                uint instanceID : SV_InstanceID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation uint virtualPageIndex : TEXCOORD0;
                nointerpolation uint2 windowExtent : TEXCOORD1;
                nointerpolation uint2 mipAddressing : TEXCOORD2;
            };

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

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = float4(-2.0, -2.0, 0.0, 1.0);
                output.virtualPageIndex = 0u;
                output.windowExtent = 1u;
                output.mipAddressing = uint2(0u, 1u);

                uint2 batchRange = _VSMUnityRigidBatchOffsets[(uint)_VSMUnityRigidBatchIndex];
                if (input.instanceID >= batchRange.y)
                    return output;

                uint4 req = _VSMUnityRigidPageRequests[batchRange.x + input.instanceID];
                uint instanceIdx = req.x;
                uint originPage = req.y;
                uint vsmId = req.z & 0xFFFFu;
                uint mipPages = max((req.z >> 16u) & 0xFFu, 1u);
                uint2 windowExtent = uint2(
                    ((req.z >> 24u) & 0xFu) + 1u,
                    ((req.z >> 28u) & 0xFu) + 1u);
                uint mipBase = req.w;

                VSMUnityRigidInstanceData inst = _VSMUnityRigidInstances[instanceIdx];
                float3 positionWS = mul(inst.objectToWorld, float4(input.positionOS, 1.0)).xyz;
                VividVSMProjection proj = _VSMProjections[vsmId];

                float4 positionCS = mul(proj.worldToClip, float4(positionWS, 1.0));
                if (VividVSMProjectionIsDirectional(proj))
                    positionCS = ApplyVividShadowClamping(positionCS);

                uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
                uint virtualResolution = mipPages * pageSize;
                uint pageInMip = originPage - mipBase;
                uint2 origin = uint2(pageInMip % mipPages, pageInMip / mipPages) * pageSize;

                output.positionCS = VividVSMToRasterClip(
                    positionCS,
                    origin,
                    virtualResolution,
                    pageSize * (uint)max(_VSMRasterWindowPages, 1));
                output.virtualPageIndex = originPage;
                output.windowExtent = windowExtent;
                output.mipAddressing = uint2(mipBase, mipPages);
                return output;
            }

            void Frag(Varyings input)
            {
                uint2 physicalTexel;
                if (!VividTryResolveVSMWindowPhysicalTexelAxis(
                        input.positionCS,
                        input.virtualPageIndex,
                        input.windowExtent,
                        input.mipAddressing.x,
                        input.mipAddressing.y,
                        physicalTexel))
                {
                    return;
                }

                VividInsertVSMDepth(physicalTexel, asuint(saturate(input.positionCS.z)));
            }

            ENDHLSL
        }
    }

    FallBack Off
}
