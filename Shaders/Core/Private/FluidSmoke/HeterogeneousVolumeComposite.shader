Shader "Hidden/VividRP/HeterogeneousVolumeComposite"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "VividRenderPipeline"
        }

        // Pass 0: In-place hardware Blend One SrcAlpha matching UE HeterogeneousVolumesCompositeCS:
        //   Out.rgb = Radiance.rgb * 1 + SceneColor.rgb * Transmittance
        Pass
        {
            Name "HeterogeneousVolumeComposite"
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One SrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"

            Texture2D<float4> _HVCompositeRadianceTex;

            struct Attributes
            {
                uint vertexID : SV_VertexID;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                uint texW, texH;
                _HVCompositeRadianceTex.GetDimensions(texW, texH);

                // Match RWTexture2D pixel indexing directly (same convention as HeightFogComposite.shader)
                float2 px = input.positionCS.xy;
                float4 rad;
                if (abs(_ScreenParams.x - (float)texW) < 1.5f && abs(_ScreenParams.y - (float)texH) < 1.5f)
                {
                    int2 coord = clamp((int2)px, int2(0, 0), int2((int)texW - 1, (int)texH - 1));
                    rad = _HVCompositeRadianceTex.Load(int3(coord, 0));
                }
                else
                {
                    float2 uv = px * rcp(max(_ScreenParams.xy, 1.0f));
                    rad = _HVCompositeRadianceTex.SampleLevel(sampler_LinearClamp, uv, 0.0f);
                }

                float3 rgb = all(isfinite(rad.rgb)) ? max(rad.rgb, 0.0f) : 0.0f;
                float transmittance = isfinite(rad.a) ? saturate(rad.a) : 1.0f;
                return float4(rgb, transmittance);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
