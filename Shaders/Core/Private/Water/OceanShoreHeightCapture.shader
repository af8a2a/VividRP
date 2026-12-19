Shader "Hidden/VividRP/OceanShoreHeightCapture"
{
    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" "RenderType" = "Opaque" }

        HLSLINCLUDE
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"

            float4 _ShoreCaptureBounds;     // (centerX, centerZ, invHalfSize, topY)
            float4 _ShoreCaptureDepthRange; // (topY, invSpanY, seaLevelY, waterlineSliceCeilingY)

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float  worldY     : TEXCOORD0;
                float  normalWSY  : TEXCOORD1;
            };

            Varyings VertShoreHeight(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 posWS = TransformObjectToWorld(input.positionOS);
                float3 nrmWS = TransformObjectToWorldNormal(input.normalOS);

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
                o.normalWSY = nrmWS.y;
                return o;
            }
        ENDHLSL

        // Pass 0: Highest world-Y surface height (terrain, rocks, grounded structures)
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

            float4 FragShoreHeight(Varyings input) : SV_Target
            {
                return float4(input.worldY, 0.0f, 0.0f, 1.0f);
            }
            ENDHLSL
        }

        // Pass 1: Lowest downward-facing underside above seaLevel + 0.55m (detects suspended pier decks,
        //         bridges, and overhanging tree canopies via BlendOp Min so stacked canopies/ropes
        //         resolve cleanly to the bottom-most underside above ground/water).
        Pass
        {
            Name "OceanShoreUndersideCapture"
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One One
            BlendOp Min

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma vertex VertShoreHeight
            #pragma fragment FragShoreUnderside

            float4 FragShoreUnderside(Varyings input) : SV_Target
            {
                if (input.normalWSY > -0.55f || input.worldY <= _ShoreCaptureDepthRange.z + 0.55f)
                    discard;
                return float4(input.worldY, 10000.0f, 0.0f, 1.0f);
            }
            ENDHLSL
        }

        // Pass 2: True grounded surface strictly below any detected suspended underside (per-texel hBack).
        //         Preserves high dry inland beach/terrain under overhanging tree canopies (zero sinkholes!)
        //         while capturing exact seabed/beach height underneath suspended wooden pier decks.
        Pass
        {
            Name "OceanShoreWaterlineSliceCapture"
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma vertex VertShoreHeight
            #pragma fragment FragShoreWaterlineSlice

            Texture2D<float2> _ShoreUndersideTex;

            float4 FragShoreWaterlineSlice(Varyings input) : SV_Target
            {
                int2 coord = int2(input.positionCS.xy);
                float hBack = _ShoreUndersideTex.Load(int3(coord, 0)).x;
                // Only clip fragments belonging to or above the detected suspended underside.
                // Checking 1-texel orthogonal neighbors strips beveled plank/beam rims cleanly as well.
                uint w, h;
                _ShoreUndersideTex.GetDimensions(w, h);
                int2 maxCoord = int2(max((int)w - 1, 0), max((int)h - 1, 0));
                float hBackMin = min(hBack, min(
                    min(_ShoreUndersideTex.Load(int3(clamp(coord + int2( 1, 0), int2(0, 0), maxCoord), 0)).x,
                        _ShoreUndersideTex.Load(int3(clamp(coord + int2(-1, 0), int2(0, 0), maxCoord), 0)).x),
                    min(_ShoreUndersideTex.Load(int3(clamp(coord + int2(0,  1), int2(0, 0), maxCoord), 0)).x,
                        _ShoreUndersideTex.Load(int3(clamp(coord + int2(0, -1), int2(0, 0), maxCoord), 0)).x)));
                if (hBackMin < 5000.0f && input.worldY >= hBackMin - 0.05f)
                    discard;
                return float4(input.worldY, 0.0f, 0.0f, 1.0f);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
