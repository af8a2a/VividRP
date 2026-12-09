Shader "Hidden/VividRP/OceanSprayParticle"
{
    Properties
    {
    }

    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }

        Pass
        {
            Name "OceanSprayRender"
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma vertex VertSpray
            #pragma fragment FragSpray

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"

            struct OceanSprayParticle
            {
                float4 posAndAge;
                float4 velAndMaxAge;
                float4 sizeSeedKind;
                float4 spinAndDensity;
            };

            StructuredBuffer<OceanSprayParticle> _SprayParticles;
            StructuredBuffer<uint> _SprayAliveIndices;
            Texture2D<float> _SpraySceneDepth;

            float4 _SprayRenderViewport;   // (width, height, 1/width, 1/height)
            float4 _SpraySunDirAndElev;    // (sunDirWS.xyz, sunElevation)
            float4 _SpraySunRadiance;      // (sunColor.rgb, globalOpacity)
            float4 _SprayAmbientAndTint;   // (ambientSkyRGB, softDepthInvRange)

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float4 particleInfo : TEXCOORD2; // (age01, seed01, kind, opacity)
                float viewZ : TEXCOORD3;
            };

            static const float2 kQuadCorners[6] =
            {
                float2(-0.5f, -0.5f),
                float2( 0.5f, -0.5f),
                float2( 0.5f,  0.5f),
                float2(-0.5f, -0.5f),
                float2( 0.5f,  0.5f),
                float2(-0.5f,  0.5f)
            };

            Varyings VertSpray(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                Varyings o;
                uint pIdx = _SprayAliveIndices[instanceID];
                OceanSprayParticle p = _SprayParticles[pIdx];

                float age = p.posAndAge.w;
                float maxAge = max(p.velAndMaxAge.w, 0.05f);
                float age01 = saturate(age / maxAge);

                // Billowing sea-mist expansion over lifetime
                float baseSize = p.sizeSeedKind.x;
                float expand = p.spinAndDensity.w;
                float size = baseSize * lerp(0.55f, expand, pow(age01, 0.65f));

                // Velocity-stretch slightly at birth for dynamic bow splash sheets
                float2 corner = kQuadCorners[vertexID % 6u];
                float sn, cs;
                sincos(p.spinAndDensity.x, sn, cs);
                float2 rotCorner = float2(
                    corner.x * cs - corner.y * sn,
                    corner.x * sn + corner.y * cs);

                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 camUp = UNITY_MATRIX_V[1].xyz;
                float3 worldPos = p.posAndAge.xyz + (camRight * rotCorner.x + camUp * rotCorner.y) * size;

                o.positionCS = TransformWorldToHClip(worldPos);
                o.uv = corner + 0.5f;
                o.worldPos = worldPos;
                o.particleInfo = float4(age01, p.sizeSeedKind.y, p.sizeSeedKind.z, p.sizeSeedKind.w * p.spinAndDensity.z);
                o.viewZ = max(-TransformWorldToView(worldPos).z, 0.01f);
                return o;
            }

            float SprayHash21(float2 p)
            {
                p = frac(p * float2(123.34f, 456.21f));
                p += dot(p, p + 45.32f);
                return frac(p.x * p.y);
            }

            float SprayValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0f - 2.0f * f);
                float a = SprayHash21(i);
                float b = SprayHash21(i + float2(1.0f, 0.0f));
                float c = SprayHash21(i + float2(0.0f, 1.0f));
                float d = SprayHash21(i + float2(1.0f, 1.0f));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            // Procedural wispy sea-spray & sparkling droplet breakup (eliminates circular sprite look)
            float EvaluateSprayMask(float2 uv, float seed, float age01, float kind)
            {
                float2 centered = uv * 2.0f - 1.0f;
                float r2 = dot(centered, centered);
                if (r2 >= 1.0f)
                    return 0.0f;

                float radial = pow(saturate(1.0f - r2), 1.85f);
                float2 nCoord = uv * 5.2f + float2(seed * 17.3f, seed * 31.7f);
                float n0 = SprayValueNoise(nCoord);
                float n1 = SprayValueNoise(nCoord * 2.45f + float2(3.7f, 1.9f));
                float n2 = SprayValueNoise(nCoord * 5.10f - float2(5.1f, 2.3f));
                float fbm = n0 * 0.48f + n1 * 0.34f + n2 * 0.18f;

                // Young bow/reef particles show fine sparkling water droplets; older mist softens into airy wispy veil
                float dropletThreshold = lerp(0.46f, 0.30f, age01);
                float wispy = smoothstep(dropletThreshold, 0.86f, fbm * 0.82f + radial * 0.46f);
                float sparkle = smoothstep(0.68f, 0.92f, n2) * (1.0f - age01) * 0.55f;
                return saturate(radial * (wispy + sparkle) * 1.15f);
            }

            float4 FragSpray(Varyings input) : SV_Target
            {
                float age01 = input.particleInfo.x;
                float seed = input.particleInfo.y;
                float kind = input.particleInfo.z;
                float particleOpacity = input.particleInfo.w;

                float shape = EvaluateSprayMask(input.uv, seed, age01, kind);
                if (shape <= 1e-3f)
                    discard;

                // Smooth fade-in on birth and long airy dissipation tail
                float lifeAlpha = smoothstep(0.0f, 0.14f, age01) * pow(saturate(1.0f - age01), 1.45f);

                // Soft depth particle intersection fade against hull, rocks & ocean surface
                float2 screenUV = input.positionCS.xy * _SprayRenderViewport.zw;
                float sceneRawDepth = _SpraySceneDepth.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                float softFade = 1.0f;
                if (sceneRawDepth != UNITY_RAW_FAR_CLIP_VALUE)
                {
                    float sceneViewZ = LinearEyeDepth(sceneRawDepth, _ZBufferParams);
                    softFade = saturate((sceneViewZ - input.viewZ) * _SprayAmbientAndTint.w);
                    if (softFade <= 1e-3f)
                        discard;
                }

                float alpha = saturate(shape * lifeAlpha * softFade * particleOpacity * _SpraySunRadiance.w);
                if (alpha <= 1e-3f)
                    discard;

                // Physically-inspired translucent sea-mist lighting: HG forward scattering + cool sky shadow contrast
                float3 V = SafeNormalize(_WorldSpaceCameraPos - input.worldPos);
                float3 L = SafeNormalize(_SpraySunDirAndElev.xyz);
                float sunElev = _SpraySunDirAndElev.w;
                float3 sunRad = min(max(_SpraySunRadiance.rgb, 0.0f.xxx), 2.8f.xxx);

                float cosTheta = dot(-V, L);
                const float g = 0.58f;
                float g2 = g * g;
                float hg = (1.0f - g2) / max(4.0f * PI * pow(max(1.0f + g2 - 2.0f * g * cosTheta, 0.12f), 1.5f), 0.08f);

                // Subtle 3D puff normal shading across the quad so plumes show delicate sunlit rim & cool underside
                float2 c = input.uv * 2.0f - 1.0f;
                float3 puffN = SafeNormalize(
                    UNITY_MATRIX_V[0].xyz * c.x +
                    UNITY_MATRIX_V[1].xyz * c.y +
                    V * sqrt(max(1.0f - dot(c, c), 0.15f)));
                float wrapDiffuse = saturate(dot(puffN, L) * 0.55f + 0.45f);

                float3 mistAlbedo = lerp(float3(0.74f, 0.84f, 0.90f), float3(0.95f, 0.97f, 0.99f), wrapDiffuse);
                float3 directLit = sunRad * (wrapDiffuse * 0.28f + min(hg, 1.35f) * 0.38f) * sunElev;
                float3 ambientLit = _SprayAmbientAndTint.rgb * 0.42f;
                float3 sprayPreExposed = VividApplyPreExposure(mistAlbedo * (directLit + ambientLit));

                // Blend with UE5 aerial perspective so distant breaking spindrift sits naturally in atmosphere
                float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.worldPos, input.positionCS.xy);
                float3 finalRgb = sprayPreExposed * envFog.a + envFog.rgb;

                // Premultiplied alpha output
                return float4(max(finalRgb, 0.0f.xxx) * alpha, alpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
