// VividRP Physically-Based Sheer Fabric / Chiffon / Organza / Veil Shader (Phase 2).
// - Runs in ForwardRefractionPass (LightMode = "VividRefraction") with back-face-first two-pass
//   self-sorting (Cull Front -> Cull Back) and physical premultiplied-alpha blending (Blend One OneMinusSrcAlpha)
//   so overlapping sheer pleats naturally double-thicken (T_total = (1 - a_back) * (1 - a_front)) while keeping
//   anisotropic silk specular and iridescent grazing sheen crisp and unattenuated.
// - Features:
//     * View-dependent grazing opacity thickening: alpha(NdotV) = 1 - (1 - alpha0)^(1 / pow(NdotV, rimPower))
//     * Anisotropic GGX silk specular across Directional, Clustered Punctual, Clustered Area Lights, and Sky IBL
//     * Backlit forward-scattering translucency (wrap + Henyey-Greenstein) for glowing backlit gossamer folds
//     * Grazing micro-filament sheen (Charlie/Fuzz lobe) for Bridal Organza & Iridescent Shot Organza
//     * Distance-aware background micro-scatter blur & subtle transmission tint via _OpaqueColorPyramid
//     * Stochastic IGN dithered translucent shadows in ShadowCaster pass
Shader "VividRP/Material/Fabric/SheerFabric"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [Sub(SurfaceOptions)] _BaseOpacity("Base Opacity (Front View)", Range(0.02, 0.90)) = 0.16
        [Sub(SurfaceOptions)] _RimOpacityPower("Grazing Thickening Power", Range(0.4, 2.5)) = 1.25
        [Sub(SurfaceOptions)] _MaxOpacity("Max Grazing Opacity", Range(0.20, 0.98)) = 0.92
        [Sub(SurfaceOptions)] _ShadowOpacityScale("Translucent Shadow Density", Range(0.0, 1.5)) = 0.65

        [Main(SurfaceInputs, _, on, off)] _SurfaceInputs("Fabric Albedo & Silk Specular", Float) = 1
        [AdvancedHeaderProperty] [MainTexture] [Tex(SurfaceInputs, _BaseColor)] _BaseMap("Base Map (RGB: Color, A: Opacity)", 2D) = "white" {}
        [Advanced] [HideInInspector] [MainColor] _BaseColor("Base Color", Color) = (0.94, 0.92, 0.88, 1.0)
        [Advanced] [TilingOffset(SurfaceInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Tex(SurfaceInputs, _BumpScale)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Float) = 1.0
        [Sub(SurfaceInputs)] _Smoothness("Fiber Smoothness", Range(0.05, 0.95)) = 0.78
        [Sub(SurfaceInputs)] _SilkSpecularBoost("Silk Specular Boost", Range(0.0, 1.0)) = 0.75
        [Sub(SurfaceInputs)] _Anisotropy("Silk Anisotropy", Range(-0.95, 0.95)) = 0.70
        [Sub(SurfaceInputs)] _AnisotropyRotation("Anisotropy Rotation (Rad)", Range(0.0, 6.2831853)) = 0.0
        [Sub(SurfaceInputs)] _SheenColor("Specular & Grazing Sheen Tint", Color) = (1.0, 0.98, 0.95, 1.0)
        [Sub(SurfaceInputs)] _FuzzWeight("Grazing Sheen / Iridescence", Range(0.0, 1.5)) = 0.55
        [Sub(SurfaceInputs)] _FuzzRoughness("Grazing Sheen Roughness", Range(0.12, 1.0)) = 0.35

        [Main(Translucency, _, on, off)] _Translucency("Backlit Translucency & Micro-Scatter", Float) = 1
        [Sub(Translucency)] _TranslucencyStrength("Backlit Translucency", Range(0.0, 2.5)) = 0.95
        [Sub(Translucency)] _TranslucencyTint("Backlit Scatter Tint", Color) = (1.0, 0.96, 0.90, 1.0)
        [Sub(Translucency)] _TranslucencyFocus("Forward Scatter Focus", Range(0.0, 0.85)) = 0.45
        [Sub(Translucency)] _BackgroundBlur("Background Micro-Scatter Blur", Range(0.0, 1.0)) = 0.22
        [Sub(Translucency)] _TransmissionTint("Transmitted Background Tint", Color) = (1.0, 0.98, 0.96, 1.0)
        [Sub(Translucency)] _TransmissionTintStrength("Background Tint Strength", Range(0.0, 1.0)) = 0.25
        [HDR] [Sub(Translucency)] _EmissionColor("Emission Color", Color) = (0, 0, 0, 0)

        [Main(WeaveAndPattern, _, on, off)] _WeaveAndPattern("Organza Weave & Embroidery Pattern", Float) = 1
        [SubToggle(WeaveAndPattern, _)] _UseProceduralWeave("Procedural Organza Weave", Float) = 1.0
        [Sub(WeaveAndPattern)] _ProceduralWeaveScale("Organza Weave Scale", Range(24.0, 260.0)) = 185.0
        [Sub(WeaveAndPattern)] _ProceduralWeaveStrength("Organza Weave Strength", Range(0.0, 1.0)) = 0.08
        [SubEnum(WeaveAndPattern, None (Plain Sheer), 0, Swiss Dot, 1, Fine Tulle Grid, 2, Embroidered Floral Veil, 3)] _ProceduralPatternMode("Procedural Embroidery", Float) = 0.0
        [Sub(WeaveAndPattern)] _ProceduralPatternScale("Pattern Scale", Range(4.0, 48.0)) = 14.0
        [Sub(WeaveAndPattern)] _ProceduralPatternOpacity("Pattern Opacity", Range(0.0, 1.0)) = 0.92
        [Sub(WeaveAndPattern)] _PatternColor("Pattern Color", Color) = (0.95, 0.93, 0.90, 1.0)
        [Tex(WeaveAndPattern)] _PatternMap("Pattern Mask (R: Opaque Embroidery)", 2D) = "black" {}
        [Sub(WeaveAndPattern)] _PatternMap_ST("Pattern UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(WeaveAndPattern)] _PatternMapStrength("Pattern Map Strength", Range(0.0, 1.0)) = 0.0
        [Toggle] _ReceiveDecals("Receive Decals", Float) = 1.0

        [HideInInspector] _MainTex("BaseMap", 2D) = "white" {}
        [HideInInspector] _Color("Base Color", Color) = (0.94, 0.92, 0.88, 1.0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "VividRenderPipeline"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/BakedGI.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/PunctualLightCommon.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividAreaLightCommon.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/ClusteredLighting.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSkyLighting.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Decal/VividClusteredDecalForward.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Packing.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float _BaseOpacity;
            float _RimOpacityPower;
            float _MaxOpacity;
            float _ShadowOpacityScale;
            float4 _BaseColor;
            float4 _BaseMap_ST;
            float _BumpScale;
            float _Smoothness;
            float _SilkSpecularBoost;
            float _Anisotropy;
            float _AnisotropyRotation;
            float4 _SheenColor;
            float _FuzzWeight;
            float _FuzzRoughness;
            float _TranslucencyStrength;
            float4 _TranslucencyTint;
            float _TranslucencyFocus;
            float _BackgroundBlur;
            float4 _TransmissionTint;
            float _TransmissionTintStrength;
            float4 _EmissionColor;
            float _UseProceduralWeave;
            float _ProceduralWeaveScale;
            float _ProceduralWeaveStrength;
            float _ProceduralPatternMode;
            float _ProceduralPatternScale;
            float _ProceduralPatternOpacity;
            float4 _PatternColor;
            float4 _PatternMap_ST;
            float _PatternMapStrength;
            float _ReceiveDecals;
        CBUFFER_END

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);
        SAMPLER(sampler_BumpMap);
        TEXTURE2D(_PatternMap);
        SAMPLER(sampler_PatternMap);

        // Global transparent resources bound by ForwardRefractionPass
        Texture2D<float4> _OpaqueColorPyramid;
        Texture2D<float> _OpaqueDepthTexture;
        Texture2D<float> _DirectionalShadowTexture;

        float4 _RefractionScreenSize;
        float _OpaqueColorPyramidMaxMip;
        uint _PunctualLightCount;
        uint _AreaLightCount;

        struct SheerAttributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 tangentOS : TANGENT;
            float2 uv0 : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct SheerVaryings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            float3 normalWS : TEXCOORD1;
            float4 tangentWS : TEXCOORD2;
            float2 uv0 : TEXCOORD3;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        float3 VividSheerBlendNormalRNM(float3 n1, float3 n2)
        {
            float3 t = n1 + float3(0.0f, 0.0f, 1.0f);
            float3 u = n2 * float3(-1.0f, -1.0f, 1.0f);
            return SafeNormalize(t * dot(t, u) - u * t.z);
        }

        float VividSheerEvaluatePattern(
            float2 uv0,
            float2 uvDdx,
            float2 uvDdy,
            uint patternMode,
            float patternScale,
            float patternOpacity,
            inout float3 normalTS)
        {
            if (patternMode == 0u || patternOpacity <= 1e-4f)
                return 0.0f;

            float mask = 0.0f;
            float2 gradTS = 0.0f.xx;

            if (patternMode == 1u)
            {
                // Swiss Dot / Point d'Esprit: staggered raised silk chenille dots
                float2 uvScale = float2(1.4f, 1.4f) * max(patternScale, 4.0f);
                float2 p = uv0 * uvScale;
                float fw = max(max(length(uvDdx * uvScale), length(uvDdy * uvScale)), 1e-3f);
                float aa = max(fw * 1.15f, 0.02f);

                float row = floor(p.y);
                float2 cell = float2(frac(p.x + 0.5f * frac(row * 0.5f) * 2.0f), frac(p.y)) - 0.5f;
                float r = length(cell);
                const float dotRadius = 0.135f;
                mask = 1.0f - smoothstep(dotRadius - aa, dotRadius + aa, r);
                if (r > 1e-4f)
                    gradTS = (cell / r) * (mask * 0.22f);
            }
            else if (patternMode == 2u)
            {
                // Fine Hexagonal / Diamond Tulle Grid
                float2 uvScale = float2(1.5f, 1.5f) * max(patternScale, 4.0f);
                float2 p = uv0 * uvScale;
                float fw = max(max(length(uvDdx * uvScale), length(uvDdy * uvScale)), 1e-3f);
                float aa = max(fw * 1.1f, 0.02f);

                float d1 = abs(frac(p.x + p.y) - 0.5f) * 2.0f;
                float d2 = abs(frac(p.x - p.y) - 0.5f) * 2.0f;
                float dLine = min(d1, d2);
                mask = 1.0f - smoothstep(0.085f - aa, 0.085f + aa, dLine);
            }
            else if (patternMode == 3u)
            {
                // Embroidered Floral Veil (delicate diamond tulle + embroidered 6-petal rosette)
                float2 uvScale = float2(1.3f, 1.5f) * max(patternScale, 4.0f);
                float2 p = uv0 * uvScale;
                float fw = max(max(length(uvDdx * uvScale), length(uvDdy * uvScale)), 1e-3f);
                float aa = max(fw * 1.15f, 0.025f);

                float d1 = abs(frac(p.x + p.y) - 0.5f) * 2.0f;
                float d2 = abs(frac(p.x - p.y) - 0.5f) * 2.0f;
                float trellis = 1.0f - smoothstep(0.065f - aa, 0.065f + aa, min(d1, d2));

                float2 cell = frac(p) - 0.5f;
                float r = length(cell);
                float ang = atan2(cell.y, cell.x);
                float petalR = 0.20f + 0.065f * cos(ang * 6.0f);
                float petal = 1.0f - smoothstep(petalR - aa, petalR + aa, r);
                float cutout = 1.0f - smoothstep(0.07f - aa, 0.07f + aa, r);
                float floral = saturate(petal - cutout * 0.65f);
                float centerDot = 1.0f - smoothstep(0.038f - aa, 0.038f + aa, r);

                mask = saturate(max(trellis * 0.72f, max(floral, centerDot)));
                if (r > 1e-4f)
                    gradTS = (cell / r) * (floral * 0.14f);
            }

            mask *= saturate(patternOpacity);
            if (mask > 1e-3f && dot(gradTS, gradTS) > 1e-6f)
            {
                normalTS = VividSheerBlendNormalRNM(normalTS, SafeNormalize(float3(gradTS, 1.0f)));
            }
            return mask;
        }

        void VividSheerApplyOrganzaWeave(
            float2 uv0,
            float2 uvDdx,
            float2 uvDdy,
            float weaveScale,
            float weaveStrength,
            inout float3 normalTS,
            inout float opacityMod)
        {
            float strength = saturate(weaveStrength);
            if (strength <= 1e-4f)
                return;

            float2 uvScale = float2(1.6f, 1.0f) * max(weaveScale, 16.0f);
            float2 grid = uv0 * uvScale;
            float fw = max(length(uvDdx * uvScale), length(uvDdy * uvScale));
            float aaAtten = 1.0f - smoothstep(0.28f, 1.15f, fw);
            float eff = strength * aaAtten;
            if (eff <= 1e-4f)
                return;

            float2 f = frac(grid);
            float warp = sin(f.x * TWO_PI);
            float weft = sin(f.y * TWO_PI);
            float yarn = saturate(0.5f + 0.25f * (warp + weft));
            float3 weaveN = SafeNormalize(float3(-cos(f.x * TWO_PI) * 0.45f * eff, -cos(f.y * TWO_PI) * 0.45f * eff, 1.0f));
            normalTS = VividSheerBlendNormalRNM(normalTS, weaveN);
            opacityMod *= lerp(1.0f, lerp(0.84f, 1.16f, yarn), eff);
        }

        float VividSheerComputeGrazingOpacity(
            float baseOpacity,
            float NdotV,
            float rimPower,
            float maxOpacity,
            float patternMask)
        {
            float a0 = clamp(baseOpacity, 0.01f, 0.98f);
            float cosTerm = max(pow(max(saturate(NdotV), 1e-4f), clamp(rimPower, 0.4f, 2.5f)), 0.10f);
            float sheerAlpha = 1.0f - pow(max(1.0f - a0, 1e-4f), rcp(cosTerm));
            return clamp(max(sheerAlpha, saturate(patternMask)), 0.0f, saturate(maxOpacity));
        }

        float VividSheerHenyeyGreenstein(float cosTheta, float g)
        {
            float g2 = g * g;
            float denom = max(1.0f + g2 - 2.0f * g * cosTheta, 0.05f);
            return (1.0f - g2) / (4.0f * PI * denom * sqrt(denom));
        }

        // Anisotropic GGX NDF + Smith correlated visibility + tinted Schlick Fresnel
        float3 VividSheerEvaluateAnisoSpec(
            float3 N,
            float3 T,
            float3 B,
            float3 V,
            float3 L,
            float ax,
            float ay,
            float3 F0)
        {
            float NdotL = dot(N, L);
            float NdotV = dot(N, V);
            if (NdotL <= 1e-4f || NdotV <= 1e-4f)
                return 0.0f.xxx;

            float3 H = SafeNormalize(V + L);
            float NdotH = saturate(dot(N, H));
            float TdotH = dot(T, H);
            float BdotH = dot(B, H);
            float VdotH = saturate(dot(V, H));

            // Burley / Heitz Anisotropic GGX NDF
            float a2 = ax * ay;
            float3 vNdf = float3(ay * TdotH, ax * BdotH, a2 * NdotH);
            float v2 = dot(vNdf, vNdf);
            float w2 = a2 / max(v2, 1e-6f);
            float D = a2 * w2 * w2 * INV_PI;

            // Heitz Anisotropic Smith Joint Visibility
            float TdotV = dot(T, V);
            float BdotV = dot(B, V);
            float TdotL = dot(T, L);
            float BdotL = dot(B, L);
            float lambdaV = NdotL * length(float3(ax * TdotV, ay * BdotV, NdotV));
            float lambdaL = NdotV * length(float3(ax * TdotL, ay * BdotL, NdotL));
            float Vis = 0.5f / max(lambdaV + lambdaL, 1e-5f);

            float3 F = F0 + (1.0f.xxx - F0) * pow(1.0f - VdotH, 5.0f);
            return max(D * Vis * F * NdotL, 0.0f.xxx);
        }

        // Charlie / Estevez-Kulla micro-filament grazing sheen BRDF
        float3 VividSheerEvaluateGrazingSheen(
            float3 N,
            float3 V,
            float3 L,
            float sheenRoughness,
            float3 sheenColor)
        {
            float NdotL = saturate(dot(N, L));
            float NdotV = saturate(dot(N, V));
            if (NdotL <= 1e-4f)
                return 0.0f.xxx;

            float3 H = SafeNormalize(V + L);
            float NdotH = saturate(dot(N, H));
            float sin2H = max(1.0f - NdotH * NdotH, 1e-4f);
            float invR = rcp(max(sheenRoughness * sheenRoughness, 0.04f));
            float D = (2.0f + invR) * pow(sin2H, invR * 0.5f) * (0.5f * INV_PI);
            float rimBoost = 0.35f + 0.65f * pow(1.0f - NdotV, 2.2f);
            return sheenColor * (D * rimBoost * NdotL * 0.45f);
        }

        float3 VividSheerEvaluateEnvironment(float3 dirWS, float roughness)
        {
            if (!HasSkyTexture())
                return 0.0f.xxx;

            float mip = saturate(roughness) * _SkyTextureParams.z;
            return max(SampleSkyTexture(dirWS, mip), 0.0f.xxx);
        }

        float3 VividSheerSampleOpaquePyramidFiltered(float2 uv, float mipLevel)
        {
            if (mipLevel <= 0.35f)
                return _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, uv, mipLevel).rgb;

            float2 texel = _RefractionScreenSize.zw * exp2(min(mipLevel, 4.0f)) * 0.65f;
            float3 c0 = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(uv + float2( texel.x,  texel.y * 0.5f), 0.002f.xx, 0.998f.xx), mipLevel).rgb;
            float3 c1 = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(uv + float2(-texel.x, -texel.y * 0.5f), 0.002f.xx, 0.998f.xx), mipLevel).rgb;
            float3 c2 = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(uv + float2(-texel.x * 0.5f,  texel.y), 0.002f.xx, 0.998f.xx), mipLevel).rgb;
            float3 c3 = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(uv + float2( texel.x * 0.5f, -texel.y), 0.002f.xx, 0.998f.xx), mipLevel).rgb;
            return (c0 + c1 + c2 + c3) * 0.25f;
        }

        void AccumulateSheerLightContribution(
            float3 N,
            float3 T,
            float3 B,
            float3 V,
            float3 L,
            float3 radiance,
            float3 diffuseAlbedo,
            float3 F0,
            float ax,
            float ay,
            float sheenWeight,
            float sheenRoughness,
            float3 sheenColor,
            float translucencyStrength,
            float3 translucencyTint,
            float translucencyFocus,
            inout float3 outDiffuse,
            inout float3 outSpecular,
            inout float3 outTranslucency)
        {
            float NdotL = dot(N, L);
            // Front-facing fiber diffuse + anisotropic silk specular + grazing sheen
            if (NdotL > 0.0f)
            {
                outDiffuse += diffuseAlbedo * (NdotL * INV_PI) * radiance;
                outSpecular += VividSheerEvaluateAnisoSpec(N, T, B, V, L, ax, ay, F0) * radiance;
                if (sheenWeight > 1e-3f)
                    outSpecular += sheenWeight * VividSheerEvaluateGrazingSheen(N, V, L, sheenRoughness, sheenColor) * radiance;
            }

            // Backlit forward-scattering translucency (light passing through gossamer fibers toward camera)
            if (translucencyStrength > 1e-3f)
            {
                float backNdotL = saturate((-NdotL + 0.28f) / 1.28f);
                float cosTheta = dot(V, -L);
                float phase = VividSheerHenyeyGreenstein(cosTheta, clamp(translucencyFocus, 0.0f, 0.85f));
                float scatterWeight = lerp(backNdotL * INV_PI, backNdotL * phase * 1.85f, 0.65f);
                outTranslucency += (diffuseAlbedo * translucencyTint) * (scatterWeight * translucencyStrength) * radiance;
            }
        }

        SheerVaryings VertSheerFabric(SheerAttributes input)
        {
            SheerVaryings o;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, o);
            float3 posWS = TransformObjectToWorld(input.positionOS);
            o.positionWS = posWS;
            o.positionCS = TransformWorldToHClip(posWS);
            o.normalWS = TransformObjectToWorldNormal(input.normalOS);
            o.tangentWS = float4(
                TransformObjectToWorldDir(input.tangentOS.xyz),
                input.tangentOS.w * GetOddNegativeScale());
            o.uv0 = input.uv0;
            return o;
        }

        float4 EvaluateSheerFabricFragment(SheerVaryings input, float faceSign)
        {
            UNITY_SETUP_INSTANCE_ID(input);

            float2 uv0 = input.uv0;
            float2 uvDdx = ddx(uv0);
            float2 uvDdy = ddy(uv0);
            float2 baseUv = uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;

            float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, baseUv);
            float3 baseColor = saturate(baseSample.rgb * _BaseColor.rgb);
            float opacityTex = saturate(baseSample.a);

            float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, baseUv), _BumpScale);
            float weaveOpacityMod = 1.0f;
            if (_UseProceduralWeave > 0.5f)
            {
                VividSheerApplyOrganzaWeave(
                    uv0, uvDdx, uvDdy,
                    _ProceduralWeaveScale, _ProceduralWeaveStrength,
                    normalTS, weaveOpacityMod);
            }

            uint patternMode = (uint)round(_ProceduralPatternMode);
            float patternMask = VividSheerEvaluatePattern(
                uv0, uvDdx, uvDdy,
                patternMode, _ProceduralPatternScale, _ProceduralPatternOpacity,
                normalTS);

            float patternMapStr = saturate(_PatternMapStrength);
            if (patternMapStr > 1e-4f)
            {
                float2 patternUv = uv0 * _PatternMap_ST.xy + _PatternMap_ST.zw;
                float mapMask = SAMPLE_TEXTURE2D(_PatternMap, sampler_PatternMap, patternUv).r;
                patternMask = max(patternMask, saturate(mapMask * patternMapStr));
            }
            patternMask = saturate(patternMask);

            // Flip geometric normal on back-facing pass so interior folds receive physically correct shading
            float3 geomN = SafeNormalize(input.normalWS * faceSign);
            float3 geomT = input.tangentWS.xyz - geomN * dot(input.tangentWS.xyz, geomN);
            float tLenSq = dot(geomT, geomT);
            float tSign = (input.tangentWS.w < 0.0f ? -1.0f : 1.0f) * faceSign;
            float3 T = tLenSq > 1e-8f ? geomT * rsqrt(tLenSq) : float3(1.0f, 0.0f, 0.0f);
            float3 B = cross(geomN, T) * tSign;
            float3 N = SafeNormalize(normalTS.x * T + normalTS.y * B + normalTS.z * geomN);

            // Re-orthogonalize tangent frame around perturbed normal & apply anisotropy rotation
            T = SafeNormalize(T - N * dot(T, N));
            B = cross(N, T) * tSign;
            float anisoClamped = clamp(_Anisotropy, -0.95f, 0.95f);
            float anisoRot = (anisoClamped < 0.0f ? (PI * 0.5f) : 0.0f) + _AnisotropyRotation;
            float sinR, cosR;
            sincos(anisoRot, sinR, cosR);
            float3 anisoT = SafeNormalize(T * cosR + B * sinR);
            float3 anisoB = cross(N, anisoT) * tSign;

            float3 V = SafeNormalize(_WorldSpaceCameraPos - input.positionWS);
            float NdotV = saturate(dot(N, V));

            // View-dependent grazing opacity thickening
            float effectiveAlpha = VividSheerComputeGrazingOpacity(
                _BaseOpacity * opacityTex * weaveOpacityMod,
                NdotV,
                _RimOpacityPower,
                _MaxOpacity,
                patternMask);

            float3 diffuseAlbedo = lerp(baseColor, saturate(_PatternColor.rgb), patternMask);

            // Silk anisotropic GGX roughness & tinted dielectric F0
            float smoothness = saturate(_Smoothness);
            float perceptualRough = clamp(1.0f - smoothness, 0.12f, 0.92f);
            perceptualRough = lerp(perceptualRough, max(perceptualRough, 0.62f), patternMask * 0.85f);

            float3 decalEmissive = 0.0f.xxx;
            if (_ReceiveDecals > 0.5f)
            {
                VividDecalAccumulator decalAcc;
                VividEvaluateClusteredDecalsForward(input.positionCS.xy, input.positionWS, N, 0xFFu, decalAcc);
                if (decalAcc.hasAnyEffect)
                {
                    VividApplyClusteredDecalsToForwardSurface(
                        decalAcc,
                        diffuseAlbedo,
                        N,
                        perceptualRough,
                        decalEmissive,
                        effectiveAlpha);
                    perceptualRough = clamp(perceptualRough, 0.04f, 1.0f);
                }
            }

            float roughAlpha = max(perceptualRough * perceptualRough, 0.014f);
            float anisoAmt = abs(anisoClamped) * (1.0f - patternMask * 0.70f);
            float aspect = sqrt(max(1.0f - 0.9f * anisoAmt, 0.05f));
            float ax = max(roughAlpha / aspect, 0.010f);
            float ay = max(roughAlpha * aspect, 0.010f);

            float3 sheenColor = saturate(_SheenColor.rgb);
            float sheenMax = max(sheenColor.r, max(sheenColor.g, sheenColor.b));
            float3 specTint = sheenMax > 1e-4f ? saturate(sheenColor / sheenMax) : 1.0f.xxx;
            float f0Scalar = lerp(0.04f, 0.16f, saturate(_SilkSpecularBoost)) * max(sheenMax, 0.30f);
            float3 F0 = lerp(specTint * f0Scalar, float3(0.04f, 0.04f, 0.04f), patternMask * 0.75f);

            float sheenWeight = max(_FuzzWeight, 0.0f);
            float sheenRough = clamp(_FuzzRoughness, 0.12f, 1.0f);
            float transStrength = max(_TranslucencyStrength, 0.0f) * (1.0f - patternMask * 0.82f);
            float3 transTint = saturate(_TranslucencyTint.rgb);

            // Screen coordinates & linear depth for clustered lights and background pyramid
            float2 screenUV = clamp(input.positionCS.xy * _RefractionScreenSize.zw, 0.001f.xx, 0.999f.xx);
            uint2 pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, _RefractionScreenSize.xy - 1.0f.xx);
            float fragViewZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);

            float3 directDiffuse = 0.0f.xxx;
            float3 directSpec = 0.0f.xxx;
            float3 directTranslucency = 0.0f.xxx;

            // 1. Directional Lights + CSM Shadow
            float mainShadow = _DirectionalShadowTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r;
            [loop]
            for (uint di = 0u; di < _DirectionalLightCount; ++di)
            {
                DirectionalLightData dl = _DirectionalLights[di];
                float3 L = SafeNormalize(dl.directionWS);
                float shadow = ((int)di == _MainDirectionalLightIndex) ? saturate(mainShadow) : 1.0f;
                float3 radiance = max(dl.color, 0.0f.xxx) * shadow;
                AccumulateSheerLightContribution(
                    N, anisoT, anisoB, V, L, radiance,
                    diffuseAlbedo, F0, ax, ay, sheenWeight, sheenRough, sheenColor,
                    transStrength, transTint, _TranslucencyFocus,
                    directDiffuse, directSpec, directTranslucency);
            }

            // 2. Clustered Punctual Lights (Spot & Point)
            if (_ClusteredPunctualLightGridEnabled != 0u && _PunctualLightCount > 0u)
            {
                VividClusteredLightCell cell = VividClusteredLighting::LoadPunctualLightCell(pixelCoord, fragViewZ);
                [loop]
                for (uint i = 0u; i < cell.count; ++i)
                {
                    uint lightIdx = VividClusteredLighting::LoadLightIndex(cell, i);
                    if (_VividLocalLightTotalCapacity > 0u && lightIdx >= _VividLocalLightTotalCapacity)
                        continue;
                    PunctualLightData pl = GetPunctualLight(lightIdx);
                    float3 L;
                    float4 distances;
                    GetVividPunctualLightVectors(input.positionWS, pl, L, distances);
                    if (distances.y <= 1e-6f)
                        continue;
                    float atten = VividPunctualLightAttenuationWithDistanceModification(pl, input.positionWS - pl.positionWS, distances);
                    if (atten <= 0.0f)
                        continue;
                    float3 radiance = max(pl.color, 0.0f.xxx) * atten;
                    AccumulateSheerLightContribution(
                        N, anisoT, anisoB, V, L, radiance,
                        diffuseAlbedo, F0, ax, ay, sheenWeight, sheenRough, sheenColor,
                        transStrength, transTint, _TranslucencyFocus,
                        directDiffuse, directSpec, directTranslucency);
                }
            }

            // 3. Clustered Area Lights (Representative-point specular + diffuse/backlit)
            if (_ClusteredAreaLightGridEnabled != 0u && _AreaLightCount > 0u)
            {
                VividClusteredLightCell areaCell = VividClusteredLighting::LoadAreaLightCell(pixelCoord, fragViewZ);
                float3 R = reflect(-V, N);
                [loop]
                for (uint i = 0u; i < areaCell.count; ++i)
                {
                    uint areaIdx = VividClusteredLighting::LoadLightIndex(areaCell, i);
                    if (_VividLocalLightTotalCapacity > 0u && areaIdx >= _VividLocalLightTotalCapacity)
                        continue;
                    AreaLightData al = GetAreaLight(areaIdx);
                    float3 toCenter = al.positionWS - input.positionWS;
                    float centerDist = length(toCenter);
                    if (centerDist <= 1e-4f || centerDist > max(al.range, 1e-3f))
                        continue;

                    float3 planeN = SafeNormalize(al.forwardWS);
                    float denom = dot(R, planeN);
                    float3 closest = al.positionWS;
                    if (abs(denom) > 1e-4f)
                    {
                        float tHit = dot(toCenter, planeN) / denom;
                        if (tHit > 0.0f)
                        {
                            float3 hitOffset = (input.positionWS + R * tHit) - al.positionWS;
                            float halfW = max(al.width * 0.5f, 1e-3f);
                            float halfH = max(al.height * 0.5f, 1e-3f);
                            float px = clamp(dot(hitOffset, al.rightWS), -halfW, halfW);
                            float py = al.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE
                                ? clamp(dot(hitOffset, al.upWS), -halfH, halfH)
                                : 0.0f;
                            closest = al.positionWS + al.rightWS * px + al.upWS * py;
                        }
                    }

                    float3 L = SafeNormalize(closest - input.positionWS);
                    float distSq = max(dot(closest - input.positionWS, closest - input.positionWS), 1e-4f);
                    float atten = rcp(distSq) * saturate(1.0f - pow(centerDist / max(al.range, 1e-3f), 4.0f));
                    float solidAngle = max(al.width * max(al.height, 0.05f), 0.01f);
                    float3 radiance = max(al.color, 0.0f.xxx) * (atten * min(solidAngle, 4.0f));
                    AccumulateSheerLightContribution(
                        N, anisoT, anisoB, V, L, radiance,
                        diffuseAlbedo, F0, max(ax, 0.04f), max(ay, 0.04f), sheenWeight, sheenRough, sheenColor,
                        transStrength, transTint, _TranslucencyFocus,
                        directDiffuse, directSpec, directTranslucency);
                }
            }

            // 4. Indirect Diffuse (Sky Ambient Probe) + Anisotropic Bent-Normal Sky IBL Specular + Grazing Rim Sheen
            float3 ambientFront = max(VividSampleAmbientProbe(N), 0.0f.xxx);
            float3 ambientBack = max(VividSampleAmbientProbe(-N), 0.0f.xxx);
            float3 indirectDiffuse = diffuseAlbedo * ambientFront * INV_PI;
            float3 indirectTranslucency = (diffuseAlbedo * transTint) * ambientBack * (INV_PI * 0.45f * transStrength);

            // Anisotropic bent normal for elongated IBL silk reflections
            float3 anisoDir = anisoB;
            float3 anisoTangent = cross(anisoDir, V);
            float anisoLenSq = dot(anisoTangent, anisoTangent);
            float3 bentN = N;
            if (anisoLenSq > 1e-6f && anisoAmt > 1e-3f)
            {
                float3 bentBitangent = cross(anisoTangent * rsqrt(anisoLenSq), anisoDir);
                bentN = SafeNormalize(lerp(N, bentBitangent, anisoAmt * 0.5f));
            }
            float3 Renv = reflect(-V, bentN);
            float3 Fenv = F0 + (max(1.0f - perceptualRough, F0) - F0) * pow(1.0f - NdotV, 5.0f);
            float3 envSpec = VividSheerEvaluateEnvironment(Renv, perceptualRough) * Fenv;

            // Grazing micro-filament ambient rim glow (luminous bridal organza / iridescent edge)
            float grazingRim = pow(1.0f - NdotV, lerp(2.2f, 3.8f, 1.0f - sheenRough));
            float3 envSheen = sheenColor * (ambientFront * INV_PI * 0.85f + VividSheerEvaluateEnvironment(Renv, min(perceptualRough + 0.25f, 0.95f)) * 0.35f) * (grazingRim * sheenWeight);

            // 5. Physical Premultiplied-Alpha Composition:
            //    - Fiber diffuse is weighted by effectiveAlpha (covered fiber fraction)
            //    - Backlit translucency scales physically with fiber density (thicker folds catch more backlit scatter)
            //    - Silk specular & grazing sheen stay crisp even at low alpha
            float specCoverage = lerp(0.45f, 1.0f, effectiveAlpha);
            float translucencyCoverage = lerp(0.18f, 0.62f, effectiveAlpha);
            float3 surfaceRadiance =
                (directDiffuse + indirectDiffuse) * effectiveAlpha
                + (directTranslucency + indirectTranslucency) * translucencyCoverage
                + (directSpec + envSpec + envSheen) * specCoverage
                + max(_EmissionColor.rgb, 0.0f.xxx) * effectiveAlpha;

            float3 surfacePreExposed = VividApplyPreExposure(max(surfaceRadiance, 0.0f.xxx));

            // 6. Optional Distance-Aware Micro-Scatter Background Blur & Subtle Transmission Tint
            //    Applied as a non-destructive delta over Blend One OneMinusSrcAlpha so multi-layer
            //    back-to-front folds still accumulate cleanly!
            float transmittance = 1.0f - effectiveAlpha;
            float blurAmt = saturate(_BackgroundBlur);
            float tintAmt = saturate(_TransmissionTintStrength);
            if (transmittance > 1e-3f && (blurAmt > 1e-3f || tintAmt > 1e-3f))
            {
                float3 sharpBg = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, screenUV, 0).rgb;
                float3 modifiedBg = sharpBg;

                if (blurAmt > 1e-3f)
                {
                    float rawOpaqueDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                    float opaqueViewZ = LinearEyeDepth(rawOpaqueDepth, _ZBufferParams);
                    float depthGap = max(opaqueViewZ - fragViewZ, 0.0f);
                    float distWeight = saturate(depthGap * 1.6f);
                    float mipLevel = clamp(blurAmt * distWeight * min(_OpaqueColorPyramidMaxMip, 3.2f), 0.0f, _OpaqueColorPyramidMaxMip * 0.7f);
                    float3 blurredBg = VividSheerSampleOpaquePyramidFiltered(screenUV, mipLevel);
                    modifiedBg = lerp(sharpBg, blurredBg, blurAmt * distWeight * 0.75f);
                }

                if (tintAmt > 1e-3f)
                {
                    float3 transColor = lerp(1.0f.xxx, saturate(_TransmissionTint.rgb), tintAmt * (0.35f + 0.65f * effectiveAlpha));
                    modifiedBg *= transColor;
                }

                // Only add positive/bounded delta so overlapping folds never underflow negative energy
                float3 bgDelta = (modifiedBg - sharpBg) * transmittance;
                surfacePreExposed = max(surfacePreExposed + bgDelta, 0.0f.xxx);
            }

            float3 finalSheer = VividApplyEnvironmentAerialPerspectiveAndFogPremultiplied(
                surfacePreExposed + VividApplyPreExposure(decalEmissive),
                effectiveAlpha,
                input.positionWS,
                input.positionCS.xy);
            return float4(finalSheer, effectiveAlpha);
        }
        ENDHLSL

        // =========================================================================
        // Pass 1: Back-Face First (interior folds rendered before front folds)
        // =========================================================================
        Pass
        {
            Name "VividSheerFabricBack"
            Tags { "LightMode" = "VividRefractionBack" }

            Cull Front
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma vertex VertSheerFabric
            #pragma fragment FragSheerBack

            float4 FragSheerBack(SheerVaryings input) : SV_Target
            {
                return EvaluateSheerFabricFragment(input, -1.0f);
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 2: Front-Face Second (outer folds composited over back folds)
        // =========================================================================
        Pass
        {
            Name "VividSheerFabricFront"
            Tags { "LightMode" = "VividRefraction" }

            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma vertex VertSheerFabric
            #pragma fragment FragSheerFront

            float4 FragSheerFront(SheerVaryings input) : SV_Target
            {
                return EvaluateSheerFabricFragment(input, 1.0f);
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 3: Stochastic IGN Dithered Translucent ShadowCaster
        // =========================================================================
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" "VividVSMCaster" = "2" "VividVSMConservativeBounds" = "1" }

            Cull Off
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ VIVID_VSM_CASTER
            #pragma require randomwrite : VIVID_VSM_CASTER
            #pragma vertex VertSheerShadow
            #pragma fragment FragSheerShadow

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"

            float4 _ShadowBias;

            struct ShadowVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv0 : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float InterleavedGradientNoiseShadow(float2 pixelPos)
            {
                float3 magic = float3(0.06711056f, 0.00583715f, 52.9829189f);
                return frac(magic.z * frac(dot(pixelPos, magic.xy)));
            }

            ShadowVaryings VertSheerShadow(SheerAttributes input)
            {
                ShadowVaryings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 posWS = TransformObjectToWorld(input.positionOS);
                o.positionWS = posWS;
                float4 posCS = TransformWorldToHClip(posWS);
            #if UNITY_REVERSED_Z
                float clampedZ = min(posCS.z, posCS.w * UNITY_NEAR_CLIP_VALUE);
            #else
                float clampedZ = max(posCS.z, posCS.w * UNITY_NEAR_CLIP_VALUE);
            #endif
                posCS.z = lerp(posCS.z, clampedZ, round(_ShadowBias.z) == 1.0 ? 1.0 : 0.0);
                o.positionCS = posCS;
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.uv0 = input.uv0;
                return o;
            }

            void FragSheerShadow(ShadowVaryings input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float2 baseUv = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                float opacityTex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, baseUv).a;
                float3 dummyN = float3(0.0f, 0.0f, 1.0f);
                uint patternMode = (uint)round(_ProceduralPatternMode);
                float patternMask = VividSheerEvaluatePattern(
                    input.uv0, ddx(input.uv0), ddy(input.uv0),
                    patternMode, _ProceduralPatternScale, _ProceduralPatternOpacity,
                    dummyN);

                float3 viewDir = SafeNormalize(_WorldSpaceCameraPos - input.positionWS);
                float NdotV = abs(dot(SafeNormalize(input.normalWS), viewDir));
                float alpha = VividSheerComputeGrazingOpacity(
                    _BaseOpacity * opacityTex,
                    NdotV,
                    _RimOpacityPower,
                    _MaxOpacity,
                    patternMask);
                float shadowOpacity = saturate(alpha * _ShadowOpacityScale);
            #if defined(VIVID_VSM_CASTER)
                float noise = InterleavedGradientNoiseShadow(input.positionCS.xy + _VSMRasterOrigin.xy);
                clip(shadowOpacity - noise);
                VividWriteVSMDepth(input.positionCS);
            #else
                float noise = InterleavedGradientNoiseShadow(input.positionCS.xy);
                clip(shadowOpacity - noise);
            #endif
            }
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.SheerFabricShaderGUI"
    FallBack Off
}
