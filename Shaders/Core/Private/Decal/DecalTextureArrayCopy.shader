Shader "Hidden/VividRP/DecalTextureArrayCopy"
{
    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"

        TEXTURE2D(_DecalCopySourceTex);

        struct CopyVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        CopyVaryings VertDecalCopy(uint vertexID : SV_VertexID)
        {
            CopyVaryings output;
            output.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
            output.uv = GetFullScreenTriangleTexCoord(vertexID);
            return output;
        }
        ENDHLSL

        // Pass 0: Copy Color (sRGB->sRGB via hardware RTV) or Linear (ORM / Metallic / Roughness)
        Pass
        {
            Name "CopyColorOrLinear"

            HLSLPROGRAM
            #pragma vertex VertDecalCopy
            #pragma fragment FragCopyColorOrLinear

            float4 FragCopyColorOrLinear(CopyVaryings input) : SV_Target
            {
                return SAMPLE_TEXTURE2D_LOD(_DecalCopySourceTex, sampler_LinearClamp, input.uv, 0.0f);
            }
            ENDHLSL
        }

        // Pass 1: Normalize any Unity NormalMap (BC5 / DXT5nm / RGB) into .wy = n.xy * 0.5 + 0.5
        Pass
        {
            Name "CopyNormal"

            HLSLPROGRAM
            #pragma vertex VertDecalCopy
            #pragma fragment FragCopyNormal

            float4 FragCopyNormal(CopyVaryings input) : SV_Target
            {
                float4 rawSample = SAMPLE_TEXTURE2D_LOD(_DecalCopySourceTex, sampler_LinearClamp, input.uv, 0.0f);
                float3 normalTS = UnpackNormal(rawSample);
                float2 encXY = saturate(normalTS.xy * 0.5f + 0.5f);
                return float4(0.5f, encXY.y, 1.0f, encXY.x);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
