Shader "Hidden/VividRP/OceanShoreHeightCapture"
{
    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" "RenderType" = "Opaque" }

        Pass
        {
            Name "OceanShoreHeightCapture"
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma vertex VertShoreHeight
            #pragma fragment FragShoreHeight

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"

            float4 _ShoreCaptureBounds;     // (centerX, centerZ, invHalfSize, topY)
            float4 _ShoreCaptureDepthRange; // (topY, invSpanY, 0, 0)

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float worldY      : TEXCOORD0;
            };

            Varyings VertShoreHeight(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = TransformObjectToWorld(input.positionOS);

                // Exact camera-independent world-XZ -> clip-space projection so RT UV (0,0) = (minX, minZ)
                // and UV (1,1) = (maxX, maxZ) identically across all graphics APIs without touching unity_MatrixVP.
                float ndcX = (posWS.x - _ShoreCaptureBounds.x) * _ShoreCaptureBounds.z;
                float ndcY = (posWS.z - _ShoreCaptureBounds.y) * _ShoreCaptureBounds.z;
                #if UNITY_UV_STARTS_AT_TOP
                    ndcY = -ndcY;
                #endif

                float depth01 = saturate((_ShoreCaptureBounds.w - posWS.y) * _ShoreCaptureDepthRange.y);
                #if UNITY_REVERSED_Z
                    float clipZ = 1.0f - depth01;
                #else
                    float clipZ = depth01;
                #endif

                o.positionCS = float4(ndcX, ndcY, clipZ, 1.0f);
                o.worldY = posWS.y;
                return o;
            }

            float4 FragShoreHeight(Varyings input) : SV_Target
            {
                return float4(input.worldY, 0.0f, 0.0f, 1.0f);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
