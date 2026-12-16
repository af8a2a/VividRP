Shader "Hidden/VividRP/VirtualShadowMap/TerrainPageCaster"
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
            Name "VSMTerrainPageCaster"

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

            TEXTURE2D(_VSMTerrainHeightmapTex);
            TEXTURE2D(_VSMTerrainHolesTex);
            SAMPLER(sampler_VSMTerrainHolesTex);

            // xy = terrainOriginWS.xz, zw = 1 / terrainSize.xz
            float4 _VSMTerrainOriginAndInvSize;
            // x = terrainOriginWS.y, y = 2 * terrainSize.y (matches R16_UNorm UnpackHeightmap), z = heightmapRes - 1, w = hasHoles
            float4 _VSMTerrainHeightParams;
            float4 _ShadowBias;

            struct Attributes
            {
                // Unit 16x16 grid in [0, 1] x {0} x [0, 1]
                float3 positionOS : POSITION;
                uint instanceID : SV_InstanceID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 terrainUV : TEXCOORD0;
                nointerpolation uint virtualPageIndex : TEXCOORD1;
                nointerpolation uint2 windowExtent : TEXCOORD2;
                nointerpolation uint2 mipAddressing : TEXCOORD3;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                output.positionCS = float4(-2.0, -2.0, 0.0, 1.0);

                VividVSMUnityPageWindow win;
                if (!VividVSMTryUnpackUnityPageWindow(input.instanceID, win))
                    return output;

                float3 chunkPosWS = mul(win.instance.objectToWorld, float4(input.positionOS.x, 0.0, input.positionOS.z, 1.0)).xyz;
                float2 terrainUV = saturate((chunkPosWS.xz - _VSMTerrainOriginAndInvSize.xy) * _VSMTerrainOriginAndInvSize.zw);

                int maxSample = max((int)round(_VSMTerrainHeightParams.z), 1);
                int2 sampleCoords = clamp((int2)round(terrainUV * (float)maxSample), int2(0, 0), int2(maxSample, maxSample));
                float height = UnpackHeightmap(_VSMTerrainHeightmapTex.Load(int3(sampleCoords, 0)));
                float worldY = _VSMTerrainHeightParams.x + height * _VSMTerrainHeightParams.y;

                float3 positionWS = float3(chunkPosWS.x, worldY, chunkPosWS.z);
                output.positionCS = VividVSMProjectToWindowClip(positionWS, win, _ShadowBias);
                output.terrainUV = terrainUV;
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

                if (_VSMTerrainHeightParams.w > 0.5)
                {
                    float hole = SAMPLE_TEXTURE2D_LOD(_VSMTerrainHolesTex, sampler_VSMTerrainHolesTex, input.terrainUV, 0).r;
                    clip(hole < 0.5 ? -1.0 : 1.0);
                }

                VividInsertVSMDepth(physicalTexel, asuint(saturate(input.positionCS.z)));
            }

            ENDHLSL
        }
    }

    FallBack Off
}
