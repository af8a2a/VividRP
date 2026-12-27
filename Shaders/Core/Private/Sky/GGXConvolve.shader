Shader "Hidden/VividRP/Sky/GGXConvolve"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "VividRenderPipeline"
        }

        Pass
        {
            Cull Off
            ZTest Always
            ZWrite Off
            Blend Off

            HLSLPROGRAM
            #pragma editor_sync_compilation
            #pragma target 4.5

            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"

            SAMPLER(s_trilinear_clamp_sampler);

            TEXTURECUBE(_MainTex);
            TEXTURE2D(_GgxIblSamples);

            float _Level;
            float _InvOmegaP;
            float _CopySupersampleOffset;
            float4x4 _PixelCoordToViewDirWS;

            struct Attributes
            {
                uint vertexID : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float3 viewDirWS = normalize(mul(float3(input.positionCS.xy, 1.0), (float3x3)_PixelCoordToViewDirWS));
                float3 N = -viewDirWS;
                float3 V = N;

                float perceptualRoughness = MipmapLevelToPerceptualRoughness(_Level);
                float roughness = PerceptualRoughnessToRoughness(perceptualRoughness);
                uint sampleCount = GetIBLRuntimeFilterSampleCount((uint)_Level);

                return IntegrateLD(
                    TEXTURECUBE_ARGS(_MainTex, s_trilinear_clamp_sampler),
                    _GgxIblSamples,
                    V,
                    N,
                    roughness,
                    _Level - 1.0,
                    _InvOmegaP,
                    sampleCount,
                    true,
                    true);
            }
            ENDHLSL
        }

        Pass
        {
            Cull Off
            ZTest Always
            ZWrite Off
            Blend Off

            HLSLPROGRAM
            #pragma editor_sync_compilation
            #pragma target 4.5

            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ImageBasedLighting.hlsl"

            SAMPLER(s_trilinear_clamp_sampler);

            TEXTURECUBE(_MainTex);
            TEXTURE2D(_GgxIblSamples);

            float _Level;
            float _InvOmegaP;
            float _CopySupersampleOffset;
            float4x4 _PixelCoordToViewDirWS;

            struct Attributes
            {
                uint vertexID : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                if (_CopySupersampleOffset > 1e-4)
                {
                    float2 baseCoord = input.positionCS.xy;
                    float o = _CopySupersampleOffset;
                    float3 dir0 = -normalize(mul(float3(baseCoord + float2(-o, -o), 1.0), (float3x3)_PixelCoordToViewDirWS));
                    float3 dir1 = -normalize(mul(float3(baseCoord + float2( o, -o), 1.0), (float3x3)_PixelCoordToViewDirWS));
                    float3 dir2 = -normalize(mul(float3(baseCoord + float2(-o,  o), 1.0), (float3x3)_PixelCoordToViewDirWS));
                    float3 dir3 = -normalize(mul(float3(baseCoord + float2( o,  o), 1.0), (float3x3)_PixelCoordToViewDirWS));
                    float4 sum = SAMPLE_TEXTURECUBE_LOD(_MainTex, s_trilinear_clamp_sampler, dir0, 0.0)
                               + SAMPLE_TEXTURECUBE_LOD(_MainTex, s_trilinear_clamp_sampler, dir1, 0.0)
                               + SAMPLE_TEXTURECUBE_LOD(_MainTex, s_trilinear_clamp_sampler, dir2, 0.0)
                               + SAMPLE_TEXTURECUBE_LOD(_MainTex, s_trilinear_clamp_sampler, dir3, 0.0);
                    return sum * 0.25;
                }

                float3 viewDirWS = normalize(mul(float3(input.positionCS.xy, 1.0), (float3x3)_PixelCoordToViewDirWS));
                float3 directionWS = -viewDirWS;
                return SAMPLE_TEXTURECUBE_LOD(_MainTex, s_trilinear_clamp_sampler, directionWS, 0.0);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
