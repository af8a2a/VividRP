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

        // Pass 3: Analytic top-down height capture for GPUDriven VividTerrain and Unity Terrain.
        //         Writes both world-Y height and matching SV_Depth so ZTest LEqual composes cleanly
        //         with rocks, piers, and structures already rasterized in Pass 0.
        Pass
        {
            Name "OceanShoreTerrainHeightCapture"
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma vertex VertShoreTerrain
            #pragma fragment FragShoreTerrainHeight

            Texture2D<float4> _ShoreTerrainHeightTex;
            Texture2D<float4> _ShoreTerrainHolesTex;
            SamplerState sampler_LinearClamp;
            SamplerState sampler_PointClamp;

            float4 _ShoreTerrainOrigin;          // (originX, originY, originZ, unused)
            float4 _ShoreTerrainSizeAndInvX;     // (sizeX, sizeY, sizeZ, invSizeX)
            float4 _ShoreTerrainHeightTexParams; // (validResMinus1, invTexW, invTexH, isUnityHeightmap)
            float4 _ShoreTerrainInvSizeZAndFlags;// (invSizeZ, hasHoles, unused, unused)

            struct TerrainVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 captureNdc : TEXCOORD0;
            };

            TerrainVaryings VertShoreTerrain(uint vertexID : SV_VertexID)
            {
                TerrainVaryings o;
                float2 uv = float2((vertexID << 1) & 2, vertexID & 2);
                float2 captureNdc = uv * 2.0f - 1.0f;
                float2 clipPos = captureNdc;
                #if UNITY_UV_STARTS_AT_TOP
                    clipPos.y = -clipPos.y;
                #endif
                o.positionCS = float4(clipPos, 0.5f, 1.0f);
                o.captureNdc = captureNdc;
                return o;
            }

            float4 FragShoreTerrainHeight(TerrainVaryings input, out float outDepth : SV_Depth) : SV_Target
            {
                float halfSize = rcp(max(_ShoreCaptureBounds.z, 1e-6f));
                float2 worldXZ = _ShoreCaptureBounds.xy + input.captureNdc * halfSize;
                float2 terrainUV = float2(
                    (worldXZ.x - _ShoreTerrainOrigin.x) * _ShoreTerrainSizeAndInvX.w,
                    (worldXZ.y - _ShoreTerrainOrigin.z) * _ShoreTerrainInvSizeZAndFlags.x);
                if (any(terrainUV < 0.0f) || any(terrainUV > 1.0f))
                    discard;

                if (_ShoreTerrainInvSizeZAndFlags.y > 0.5f)
                {
                    float hole = _ShoreTerrainHolesTex.SampleLevel(sampler_PointClamp, terrainUV, 0).r;
                    if (hole < 0.5f)
                        discard;
                }

                float2 heightSampleUV = (terrainUV * _ShoreTerrainHeightTexParams.x + 0.5f) * _ShoreTerrainHeightTexParams.yz;
                float4 rawH = _ShoreTerrainHeightTex.SampleLevel(sampler_LinearClamp, heightSampleUV, 0);
                // Unity's TerrainData.heightmapTexture encodes normalized height in [0, 0.5] (matching kMaxHeight = 2 * size.y).
                float normH = _ShoreTerrainHeightTexParams.w > 0.5f ? (UnpackHeightmap(rawH) * 2.0f) : rawH.r;
                float worldY = _ShoreTerrainOrigin.y + normH * _ShoreTerrainSizeAndInvX.y;

                float depth01 = saturate((_ShoreCaptureBounds.w - worldY) * _ShoreCaptureDepthRange.y);
                #if UNITY_REVERSED_Z
                    outDepth = 1.0f - depth01;
                #else
                    outDepth = depth01;
                #endif
                return float4(worldY, 0.0f, 0.0f, 1.0f);
            }
            ENDHLSL
        }

        // Pass 4: Analytic waterline-slice terrain height capture underneath suspended pier decks/canopies.
        Pass
        {
            Name "OceanShoreTerrainWaterlineSliceCapture"
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma vertex VertShoreTerrain
            #pragma fragment FragShoreTerrainWaterlineSlice

            Texture2D<float4> _ShoreTerrainHeightTex;
            Texture2D<float4> _ShoreTerrainHolesTex;
            Texture2D<float2> _ShoreUndersideTex;
            SamplerState sampler_LinearClamp;
            SamplerState sampler_PointClamp;

            float4 _ShoreTerrainOrigin;
            float4 _ShoreTerrainSizeAndInvX;
            float4 _ShoreTerrainHeightTexParams;
            float4 _ShoreTerrainInvSizeZAndFlags;

            struct TerrainVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 captureNdc : TEXCOORD0;
            };

            TerrainVaryings VertShoreTerrain(uint vertexID : SV_VertexID)
            {
                TerrainVaryings o;
                float2 uv = float2((vertexID << 1) & 2, vertexID & 2);
                float2 captureNdc = uv * 2.0f - 1.0f;
                float2 clipPos = captureNdc;
                #if UNITY_UV_STARTS_AT_TOP
                    clipPos.y = -clipPos.y;
                #endif
                o.positionCS = float4(clipPos, 0.5f, 1.0f);
                o.captureNdc = captureNdc;
                return o;
            }

            float4 FragShoreTerrainWaterlineSlice(TerrainVaryings input, out float outDepth : SV_Depth) : SV_Target
            {
                float halfSize = rcp(max(_ShoreCaptureBounds.z, 1e-6f));
                float2 worldXZ = _ShoreCaptureBounds.xy + input.captureNdc * halfSize;
                float2 terrainUV = float2(
                    (worldXZ.x - _ShoreTerrainOrigin.x) * _ShoreTerrainSizeAndInvX.w,
                    (worldXZ.y - _ShoreTerrainOrigin.z) * _ShoreTerrainInvSizeZAndFlags.x);
                if (any(terrainUV < 0.0f) || any(terrainUV > 1.0f))
                    discard;

                if (_ShoreTerrainInvSizeZAndFlags.y > 0.5f)
                {
                    float hole = _ShoreTerrainHolesTex.SampleLevel(sampler_PointClamp, terrainUV, 0).r;
                    if (hole < 0.5f)
                        discard;
                }

                float2 heightSampleUV = (terrainUV * _ShoreTerrainHeightTexParams.x + 0.5f) * _ShoreTerrainHeightTexParams.yz;
                float4 rawH = _ShoreTerrainHeightTex.SampleLevel(sampler_LinearClamp, heightSampleUV, 0);
                // Unity's TerrainData.heightmapTexture encodes normalized height in [0, 0.5] (matching kMaxHeight = 2 * size.y).
                float normH = _ShoreTerrainHeightTexParams.w > 0.5f ? (UnpackHeightmap(rawH) * 2.0f) : rawH.r;
                float worldY = _ShoreTerrainOrigin.y + normH * _ShoreTerrainSizeAndInvX.y;

                int2 coord = int2(input.positionCS.xy);
                float hBack = _ShoreUndersideTex.Load(int3(coord, 0)).x;
                uint w, h;
                _ShoreUndersideTex.GetDimensions(w, h);
                int2 maxCoord = int2(max((int)w - 1, 0), max((int)h - 1, 0));
                float hBackMin = min(hBack, min(
                    min(_ShoreUndersideTex.Load(int3(clamp(coord + int2( 1, 0), int2(0, 0), maxCoord), 0)).x,
                        _ShoreUndersideTex.Load(int3(clamp(coord + int2(-1, 0), int2(0, 0), maxCoord), 0)).x),
                    min(_ShoreUndersideTex.Load(int3(clamp(coord + int2(0,  1), int2(0, 0), maxCoord), 0)).x,
                        _ShoreUndersideTex.Load(int3(clamp(coord + int2(0, -1), int2(0, 0), maxCoord), 0)).x)));
                if (hBackMin < 5000.0f && worldY >= hBackMin - 0.05f)
                    discard;

                float depth01 = saturate((_ShoreCaptureBounds.w - worldY) * _ShoreCaptureDepthRange.y);
                #if UNITY_REVERSED_Z
                    outDepth = 1.0f - depth01;
                #else
                    outDepth = depth01;
                #endif
                return float4(worldY, 0.0f, 0.0f, 1.0f);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
