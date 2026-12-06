Shader "Hidden/VividRP/HDRISky"
{
    Properties
    {
        [NoScaleOffset] _SkyCubemap("Sky Cubemap", Cube) = "" {}
        [HDR] _SkyTint("Sky Tint", Color) = (1, 1, 1, 1)
        [HideInInspector] _SkyParam("Sky Param", Vector) = (0, 1, 0, 0)
    }

    HLSLINCLUDE
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Sky/SkyUtils.hlsl"
    TEXTURECUBE(_SkyCubemap);
    SAMPLER(sampler_SkyCubemap);
    float4 _SkyCubemap_HDR;
    float4 _SkyTint;
    float4 _SkyParam;
    
    #define _Intensity          _SkyParam.x
    #define _CosPhi             _SkyParam.z
    #define _SinPhi             _SkyParam.w
    #define _CosSinPhi          _SkyParam.zw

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

        output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID, UNITY_RAW_FAR_CLIP_VALUE);

        return output;
    }


    float3 GetSkyColor(float3 dir)
    {
        return DecodeHDREnvironment(SAMPLE_TEXTURECUBE_LOD(_SkyCubemap, sampler_SkyCubemap, dir, 0), _SkyCubemap_HDR);
    }


    float4 GetColorWithRotation(float3 dir, float exposure, float2 cos_sin)
    {
        dir = RotationUp(dir, cos_sin);

        float3 skyColor = GetSkyColor(dir)*_Intensity*exposure;
        skyColor = ClampToFloat16Max(skyColor);

        return float4(skyColor, 1.0);
    }


    float4 RenderSky(Varyings input, float exposure)
    {
        float3 viewDirWS = GetSkyViewDirWS(input.positionCS.xy);

        // Reverse it to point into the scene
        float3 dir = -viewDirWS;

        return GetColorWithRotation(dir, exposure, _CosSinPhi);
    }
    
    
    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "VividRenderPipeline"
        }

        Pass
        {
            Name "HDRISky"
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragRender

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
            float4 FragRender(Varyings input) : SV_Target
            {
                return float4(RenderSky(input,VividGetPreExposure()));
            }
            ENDHLSL
        }

        Pass
        {
            Name "HDRISkyBaking"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragBaking

            float4 FragBaking(Varyings input) : SV_Target
            {
                return float4(RenderSky(input, 1));
            }
            ENDHLSL
        }
    }

    FallBack Off
}
