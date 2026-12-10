// Lightweight zero-dependency additive weather shader for OceanStormLookDevDemo
// (slanted gale rain streaks & forked HDR lightning bolts in VividForward pass).
Shader "VividRP/Samples/StormWeatherStreak"
{
    Properties
    {
        [HDR] _Color ("Streak HDR Color", Color) = (0.75, 0.88, 0.94, 0.45)
        _Softness ("Edge Taper Softness", Range(0.5, 4.0)) = 1.6
        _WriteDepth ("Write Depth (Keep Over SkyAtmosphere)", Float) = 0.0
        _AlphaClip ("Optional Alpha Clip", Range(0.0, 0.5)) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent+60"
            "RenderPipeline" = "VividRenderPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "VividForward"
            Tags { "LightMode" = "VividForward" }

            Blend SrcAlpha One
            ZWrite [_WriteDepth]
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma multi_compile_instancing
            #pragma vertex VertStreak
            #pragma fragment FragStreak

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float _Softness;
                float _WriteDepth;
                float _AlphaClip;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            Varyings VertStreak(Attributes input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                Varyings output;
                float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(posWS);
                output.uv = input.uv;
                output.color = input.color;
                return output;
            }

            float4 FragStreak(Varyings input) : SV_Target
            {
                // Soft elliptical/linear streak taper along UV width & length
                float2 centered = abs(input.uv * 2.0f - 1.0f);
                float acrossFade = pow(saturate(1.0f - centered.y), max(_Softness, 0.5f));
                float alongFade  = pow(saturate(1.0f - centered.x), 0.75f);
                float alpha = saturate(_Color.a * input.color.a * acrossFade * (0.35f + 0.65f * alongFade));
                if (_AlphaClip > 1e-4f)
                    clip(alpha - _AlphaClip);
                float3 hdrRgb = _Color.rgb * input.color.rgb;
                return float4(VividApplyPreExposure(hdrRgb), alpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
