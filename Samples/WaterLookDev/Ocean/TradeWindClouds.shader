Shader "VividRP/Samples/Trade Wind Clouds"
{
    Properties
    {
        [NoScaleOffset] _CloudAtlas ("Directional cloud atlas", 2D) = "black" {}
        [HideInInspector] _CloudPan ("Travel", Vector) = (0,0,1440,0)
        [HideInInspector] _CloudSun ("Light", Vector) = (0.4,0.75,0.49,110)
    }

    SubShader
    {
        Tags { "Queue"="Transparent+10" "RenderType"="Transparent" "RenderPipeline"="VividRenderPipeline" }
        Pass
        {
            Name "VividForward"
            Tags { "LightMode"="VividForward" }
            Cull Off
            // Keep visible cloud texels through the sky composite. Empty atlas pixels clip below.
            ZWrite On
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
            TEXTURE2D(_CloudAtlas);
            SAMPLER(sampler_CloudAtlas);
            float4 _CloudPan; // XZ travel in metres, period, squall blend
            float4 _CloudSun; // Direction toward the sun and cloud base altitude

            struct Attributes
            {
                float3 center : POSITION;
                float2 uv : TEXCOORD0;
                float4 bank : TEXCOORD1;
            };

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 light : TEXCOORD1;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                float size = max(_CloudPan.z, 1.0f);
                float2 local = (v.center.xz + _CloudPan.xy - _WorldSpaceCameraPos.xz) / size;
                float2 delta = (frac(local + 0.5f) - 0.5f + v.bank.zw) * size;
                float dist = max(length(delta), 0.01f);
                float2 axis = delta / dist;
                float2 side = float2(axis.y, -axis.x);
                float2 xz = _WorldSpaceCameraPos.xz + delta + side * v.bank.x * (1.0f + _CloudPan.w * 0.21f);
                float y = _CloudSun.w + v.center.y + v.bank.y * (1.0f + _CloudPan.w * 0.42f);
                o.pos = TransformWorldToHClip(float3(xz.x, y, xz.y));
                o.uv = v.uv;
                float fade = smoothstep(290.0f, 510.0f, dist) * (1.0f - smoothstep(1200.0f, size * 1.47f, dist));
                o.light = float4(dot(side, _CloudSun.xz), dot(axis, _CloudSun.xz), fade, dist / size);
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float4 puff = SAMPLE_TEXTURE2D(_CloudAtlas, sampler_CloudAtlas, i.uv);
                float storm = _CloudPan.w;
                float warm = 1.0f - smoothstep(0.18f, 0.60f, _CloudSun.y);
                float silver = pow(saturate(i.light.y), 8.0f);
                float lit = saturate(0.035f + puff.g * 0.87f + lerp(puff.r, puff.b, i.light.x * 0.5f + 0.5f) * 0.43f);
                float3 underside = lerp(float3(0.26f, 0.38f, 0.55f), float3(0.38f, 0.20f, 0.15f), warm);
                float3 sunlit = lerp(float3(1.55f, 1.58f, 1.62f), float3(2.05f, 1.19f, 0.56f), warm);
                float3 radiance = lerp(underside, sunlit, lit);
                radiance *= lerp(1.0f, 0.65f + 0.33f * lit, warm);
                radiance += silver * (1.0f - puff.a) * sunlit * 0.86f;
                radiance = lerp(radiance, float3(0.084f, 0.108f, 0.145f) * (0.65f + lit), storm);
                float opacity = saturate(puff.a * 1.32f) * i.light.z * (0.97f - 0.52f * saturate(i.light.w));
                clip(opacity - 0.08f);
                return float4(VividApplyPreExposure(radiance), opacity);
            }
            ENDHLSL
        }
    }
}
