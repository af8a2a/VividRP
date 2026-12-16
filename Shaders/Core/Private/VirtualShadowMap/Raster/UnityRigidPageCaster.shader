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
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapUnityPageCaster.hlsl"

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

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = float4(-2.0, -2.0, 0.0, 1.0);
                output.virtualPageIndex = 0u;
                output.windowExtent = 1u;
                output.mipAddressing = uint2(0u, 1u);

                VividVSMUnityPageWindow win;
                if (!VividVSMTryUnpackUnityPageWindow(input.instanceID, win))
                    return output;

                float3 positionWS = mul(win.instance.objectToWorld, float4(input.positionOS, 1.0)).xyz;
                output.positionCS = VividVSMProjectToWindowClip(positionWS, win, _ShadowBias);
                output.virtualPageIndex = win.originPage;
                output.windowExtent = win.windowExtent;
                output.mipAddressing = uint2(win.mipBase, win.mipPages);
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
