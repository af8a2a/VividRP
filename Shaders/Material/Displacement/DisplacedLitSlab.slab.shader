// @vivid-base "Packages/com.vivid.render-pipelines/Shaders/Material/Templates/SubstrateOpaque.slab.template"
// @vivid-wpo-padding _DisplacementMagnitude + 0.01
//
// VividRP Production Nanite Micro-Displacement PBR Material (.slab.shader, Dual-Target:
// Raster + GPUDriven VisibilityBuffer Nanite Tessellation + VSM ShadowCaster).
// Built for cobblestones, brick, stone pavers, and architectural relief:
//   - Heightmap-driven UE 5.7.4 Nanite Tessellation (@vivid-displacement-begin..end)
//   - SVT Mask layer compatibility (SingleChannelR BC4 or PackedRGBA Mask.R)
//   - Recessed mid-level (default 0.72) so brick tops stay flush with curbs/furniture
//   - Height-driven Cavity AO for deep dark mortar joints
//   - Optional crevice rain puddles (flattens displaced water surface + damp stone rim)
//   - Geometric/normal Specular AA to suppress grazing micro-polygon highlight shimmer
Shader "VividRP/Material/Displacement/DisplacedLitSlab"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _Cull("Cull Mode", Float) = 2.0
        [SubToggle(SurfaceOptions, _)] _ReceiveShadows("Receive Shadows", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ReceiveSSR("Receive SSR", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 1.0

        [Main(SurfaceInputs, _, on, off)] _SurfaceInputs("Surface Inputs", Float) = 1
        [Tex(SurfaceInputs)] _BaseMap("Base Map", 2D) = "white" {}
        [Sub(SurfaceInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(SurfaceInputs)] _BaseColor("Base Color", Color) = (1.0, 1.0, 1.0, 1.0)
        [Tex(SurfaceInputs)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [Sub(SurfaceInputs)] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 1.0
        [SubToggle(SurfaceInputs, _)] _FlipNormalY("Flip Normal Green (DirectX -Y)", Float) = 0.0
        [Sub(SurfaceInputs)] _Roughness("Roughness", Range(0.04, 1.0)) = 0.65
        [Sub(SurfaceInputs)] _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        [Sub(SurfaceInputs)] _SpecularIor("Specular IOR", Range(1.0, 2.5)) = 1.5
        [Sub(SurfaceInputs)] _SpecularAAStrength("Specular AA Strength", Range(0.0, 1.0)) = 0.35

        [Main(Displacement, _, on, off)] _Displacement("Nanite Micro-Displacement", Float) = 1
        [Tex(Displacement)] _HeightMap("Height Map (R)", 2D) = "gray" {}
        [Sub(Displacement)] _HeightMap_ST("Height UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(Displacement)] _DisplacementMagnitude("Displacement Magnitude (m)", Range(0.0, 0.25)) = 0.035
        [Sub(Displacement)] _DisplacementMidLevel("Displacement Mid-Level", Range(0.0, 1.0)) = 0.72
        [Sub(Displacement)] _DisplacementMipLevel("Height Sample Mip Bias", Range(0.0, 6.0)) = 0.5
        [Sub(Displacement)] _WpoDisableDistance("Displacement Disable Distance (m, 0=Off)", Float) = 32.0
        [SubToggle(Displacement, _)] _UseVertexColorMask("Mask Displacement by VertexColor.R", Float) = 0.0
        [SubToggle(Displacement, _)] _UseUV1ForHeight("Sample Height Map from UV1", Float) = 0.0

        [Main(CavityAndWetness, _, on, off)] _CavityAndWetness("Crevice Soil, AO & Puddles", Float) = 1
        [Sub(CavityAndWetness)] _CavityAOStrength("Crevice AO Strength", Range(0.0, 1.0)) = 0.45
        [Sub(CavityAndWetness)] _CavityAORange("Crevice Height Range", Range(0.05, 1.0)) = 0.55
        [Sub(CavityAndWetness)] _CreviceRoughness("Crevice Soil Roughness", Range(0.04, 1.0)) = 0.95
        [Sub(CavityAndWetness)] _CreviceSpecularWeight("Crevice Specular Weight", Range(0.0, 1.0)) = 0.30
        [Sub(CavityAndWetness)] _CreviceSoilTint("Crevice Soil Tint", Color) = (0.42, 0.36, 0.29, 1.0)
        [Sub(CavityAndWetness)] _CreviceSoilBlend("Crevice Soil Tint Blend", Range(0.0, 1.0)) = 0.0
        [Sub(CavityAndWetness)] _CreviceMicroGrain("Crevice Soil Micro-Grain", Range(0.0, 1.0)) = 0.45
        [Sub(CavityAndWetness)] _PuddleLevel("Crevice Puddle Level (0=Dry)", Range(0.0, 0.8)) = 0.0
        [Sub(CavityAndWetness)] _PuddlePorosityDarken("Wet Stone Porosity Darken", Range(0.0, 0.8)) = 0.40
        [Sub(CavityAndWetness)] _PuddleRoughness("Puddle Water Roughness", Range(0.02, 0.25)) = 0.05

        [HideInInspector] _MainTex("MainTex Alias", 2D) = "white" {}
        [HideInInspector] _Color("Color Alias", Color) = (1.0, 1.0, 1.0, 1.0)
    }

    SubShader
    {
        // @vivid-use-base-subshader

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSlabIdeContract.hlsl"

        CBUFFER_START(UnityPerMaterial)
    // @vivid-cbuffer-begin
    float _ReceiveShadows;
    float _ReceiveSSR;
    float _ReceiveDecals;
    float4 _BaseMap_ST;
    float4 _BaseColor;
    float _BumpScale;
    float _FlipNormalY;
    float _Roughness;
    float _Metallic;
    float _SpecularIor;
    float _SpecularAAStrength;
    float4 _HeightMap_ST;
    float _DisplacementMagnitude;
    float _DisplacementMidLevel;
    float _DisplacementMipLevel;
    float _WpoDisableDistance;
    float _UseVertexColorMask;
    float _UseUV1ForHeight;
    float _CavityAOStrength;
    float _CavityAORange;
    float _CreviceRoughness;
    float _CreviceSpecularWeight;
    float4 _CreviceSoilTint;
    float _CreviceSoilBlend;
    float _CreviceMicroGrain;
    float _PuddleLevel;
    float _PuddlePorosityDarken;
    float _PuddleRoughness;
    // @vivid-cbuffer-end
        CBUFFER_END

    // @vivid-textures-begin
    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D(_BumpMap);
    SAMPLER(sampler_BumpMap);
    TEXTURE2D(_HeightMap);
    SAMPLER(sampler_HeightMap);
    // @vivid-textures-end

    // @vivid-displacement-begin
    #define VIVID_SLAB_HAS_DISPLACEMENT 1

    float VividSlabEvaluateDisplacement(const VividSlabVertexContext ctx)
    {
        float magnitude = max(VIVID_SLAB_PARAM(ctx, _DisplacementMagnitude), 0.0f);
        if (magnitude <= 1e-5f)
            return 0.0f;

        float4 heightST = VIVID_SLAB_PARAM(ctx, _HeightMap_ST);
        float2 srcUv = VIVID_SLAB_PARAM(ctx, _UseUV1ForHeight) > 0.5f ? ctx.uv1 : ctx.uv0;
        float2 heightUv = srcUv * heightST.xy + heightST.zw;
        float mipLod = clamp(VIVID_SLAB_PARAM(ctx, _DisplacementMipLevel), 0.0f, 6.0f);
        float heightSample = VIVID_SLAB_SAMPLE_TEX2D_LOD(ctx, _HeightMap, heightUv, mipLod).r;

        float puddleLevel = saturate(VIVID_SLAB_PARAM(ctx, _PuddleLevel));
        if (puddleLevel > 0.001f)
        {
            heightSample = max(heightSample, puddleLevel);
        }

        return VividEvaluateHeightDisplacementScalar(
            ctx.positionWS,
            ctx.vertexColor,
            heightSample,
            magnitude,
            VIVID_SLAB_PARAM(ctx, _DisplacementMidLevel),
            VIVID_SLAB_PARAM(ctx, _WpoDisableDistance),
            VIVID_SLAB_PARAM(ctx, _UseVertexColorMask) > 0.5f);
    }
    // @vivid-displacement-end

    // @vivid-vertex-begin
    #if !defined(VIVID_SLAB_TARGET_TESS_RASTER)
    #define VIVID_SLAB_HAS_VERTEX_OFFSET 1
    #define VIVID_SLAB_HAS_PREV_VERTEX_OFFSET 1

    float3 VividEvaluateDisplacedLitOffset(const VividSlabVertexContext ctx)
    {
        #if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
        // Coarse non-tessellated shadow casters sit at the recessed height floor (-midLevel * mag)
        // so the flat base mesh never self-shadows its own recessed Nanite-tessellated crevices.
        float magnitude = max(VIVID_SLAB_PARAM(ctx, _DisplacementMagnitude), 0.0f);
        float midLevel = saturate(VIVID_SLAB_PARAM(ctx, _DisplacementMidLevel));
        float weight = VividComputeWpoDistanceFade(ctx.positionWS, VIVID_SLAB_PARAM(ctx, _WpoDisableDistance));
        if (VIVID_SLAB_PARAM(ctx, _UseVertexColorMask) > 0.5f)
            weight *= saturate(ctx.vertexColor.r);
        float disp = -midLevel * magnitude * weight;
        return disp != 0.0f ? (SafeNormalize(ctx.normalWS) * disp) : 0.0f.xxx;
        #else
        const float disp = VividSlabEvaluateDisplacement(ctx);
        return disp != 0.0f ? (SafeNormalize(ctx.normalWS) * disp) : 0.0f.xxx;
        #endif
    }

    float3 VividSlabEvaluateVertexOffset(const VividSlabVertexContext ctx)
    {
        return VividEvaluateDisplacedLitOffset(ctx);
    }

    float3 VividSlabEvaluatePreviousVertexOffset(const VividSlabVertexContext ctx)
    {
        return VividEvaluateDisplacedLitOffset(ctx);
    }
    #endif
    // @vivid-vertex-end

    // @vivid-surface-begin
    #define VIVID_SLAB_HAS_CUSTOM_POST_SURFACE 1

    float VividDisplacedSoilHash21(const float2 p)
    {
        float3 p3 = frac(float3(p.xyx) * 0.1031f);
        p3 += dot(p3, p3.yzx + 33.33f);
        return frac((p3.x + p3.y) * p3.z);
    }

    // Smooth 2D value noise returning (value, d/dx, d/dy) for anti-aliased soil micro-grain.
    float3 VividDisplacedSoilNoiseDeriv(const float2 uv)
    {
        float2 i = floor(uv);
        float2 f = frac(uv);
        float2 u = f * f * (3.0f - 2.0f * f);
        float2 du = 6.0f * f * (1.0f - f);

        float a = VividDisplacedSoilHash21(i);
        float b = VividDisplacedSoilHash21(i + float2(1.0f, 0.0f));
        float c = VividDisplacedSoilHash21(i + float2(0.0f, 1.0f));
        float d = VividDisplacedSoilHash21(i + float2(1.0f, 1.0f));

        float k0 = a;
        float k1 = b - a;
        float k2 = c - a;
        float k3 = a - b - c + d;

        float val = k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
        float2 grad = du * float2(k1 + k3 * u.y, k2 + k3 * u.x);
        return float3(val, grad);
    }

    void VividSlabPostEvaluateSurface(
        const VividSlabEvalContext ctx,
        inout VividOpenPBRV2Inputs v2,
        inout float ambientOcclusion)
    {
        float4 baseMapST = VIVID_SLAB_PARAM(ctx, _BaseMap_ST);
        float2 baseUv = ctx.uv0 * baseMapST.xy + baseMapST.zw;

        float4 heightST = VIVID_SLAB_PARAM(ctx, _HeightMap_ST);
        float2 heightSrcUv = ctx.uv0;
        UNITY_BRANCH
        if (VIVID_SLAB_PARAM(ctx, _UseUV1ForHeight) > 0.5f)
            heightSrcUv = ctx.uv1;
        float2 heightUv = heightSrcUv * heightST.xy + heightST.zw;

        float4 baseSample;
        float4 packedNormal;
        float4 heightSampleVec;
        VIVID_SLAB_SAMPLE_TEX2D_TRIPLET(
            ctx,
            _BaseMap, baseUv, baseSample,
            _BumpMap, baseUv, packedNormal,
            _HeightMap, heightUv, heightSampleVec);
        float heightSample = heightSampleVec.r;

        float3 baseTint = saturate(VIVID_SLAB_PARAM(ctx, _BaseColor).rgb);
        float bumpScale = clamp(VIVID_SLAB_PARAM(ctx, _BumpScale), 0.0f, 2.0f);
        float roughness = clamp(VIVID_SLAB_PARAM(ctx, _Roughness), 0.04f, 1.0f);
        float metallic = saturate(VIVID_SLAB_PARAM(ctx, _Metallic));
        float specularIor = clamp(VIVID_SLAB_PARAM(ctx, _SpecularIor), 1.0f, 2.5f);
        float specAAStrength = saturate(VIVID_SLAB_PARAM(ctx, _SpecularAAStrength));

        float3 geomN = SafeNormalize(ctx.geometryNormalWS);
        float3 tangentProj = ctx.geometryTangentWS.xyz - geomN * dot(ctx.geometryTangentWS.xyz, geomN);
        float tangentLenSq = dot(tangentProj, tangentProj);
        float tangentSign = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;
        float3 T = tangentLenSq > 1e-8f ? tangentProj * rsqrt(tangentLenSq) : float3(1.0f, 0.0f, 0.0f);
        float3 B = cross(geomN, T) * tangentSign;

        float3 normalTS = UnpackNormalScale(packedNormal, bumpScale);
        if (VIVID_SLAB_PARAM(ctx, _FlipNormalY) > 0.5f)
            normalTS.y = -normalTS.y;
        float3 worldN = SafeNormalize(T * normalTS.x + B * normalTS.y + geomN * normalTS.z);

        // Crevice AO & matte dry soil response driven by the same heightfield used for Nanite displacement
        float cavityStrength = saturate(VIVID_SLAB_PARAM(ctx, _CavityAOStrength));
        float cavityRange = max(VIVID_SLAB_PARAM(ctx, _CavityAORange), 0.05f);
        float stoneMask = smoothstep(0.0f, cavityRange, heightSample);
        float creviceMask = 1.0f - stoneMask;
        float cavityAO = lerp(1.0f - cavityStrength, 1.0f, stoneMask);

        float3 albedo = saturate(baseSample.rgb * baseTint);

        // Specular AA from UV footprint gradient to suppress grazing cobblestone micro-sparkle
        float uvFootprintSq = dot(ctx.uv0Ddx, ctx.uv0Ddx) + dot(ctx.uv0Ddy, ctx.uv0Ddy);
        float specVariance = saturate(uvFootprintSq * 256.0f * bumpScale) * specAAStrength * 0.25f;
        roughness = sqrt(saturate(roughness * roughness + specVariance));

        // Dry matte soil / mortar inside recessed grooves: raise roughness, suppress dielectric sheen,
        // apply Oren-Nayar diffuse roughness, optional dusty earth tint, and UV-footprint-filtered micro-grain.
        float creviceRoughness = clamp(VIVID_SLAB_PARAM(ctx, _CreviceRoughness), 0.04f, 1.0f);
        float creviceSpecWeight = saturate(VIVID_SLAB_PARAM(ctx, _CreviceSpecularWeight));
        float3 creviceSoilTint = saturate(VIVID_SLAB_PARAM(ctx, _CreviceSoilTint).rgb);
        float creviceSoilBlend = saturate(VIVID_SLAB_PARAM(ctx, _CreviceSoilBlend));
        float creviceMicroGrain = saturate(VIVID_SLAB_PARAM(ctx, _CreviceMicroGrain));

        float specularWeight = lerp(1.0f, creviceSpecWeight, creviceMask);
        float diffuseRoughness = lerp(0.15f, 0.78f, creviceMask);
        roughness = lerp(roughness, max(roughness, creviceRoughness), creviceMask);

        if (creviceSoilBlend > 0.001f && creviceMask > 0.001f)
        {
            albedo = lerp(albedo, creviceSoilTint, creviceMask * creviceSoilBlend);
        }

        if (creviceMicroGrain > 0.001f && creviceMask > 0.001f)
        {
            float uvStep = sqrt(max(uvFootprintSq, 1e-10f));
            float grainFade1 = saturate(1.0f - uvStep * 110.0f);
            if (grainFade1 > 0.0f)
            {
                float grainFade2 = saturate(1.0f - uvStep * 260.0f);
                float3 g1 = VividDisplacedSoilNoiseDeriv(baseUv * 72.0f) * grainFade1;
                float3 g2 = grainFade2 > 0.0f ? (VividDisplacedSoilNoiseDeriv(baseUv * 185.0f) * grainFade2) : 0.0f.xxx;
                float grainVal = (g1.x - 0.5f * grainFade1) * 0.65f + (g2.x - 0.5f * grainFade2) * 0.35f;
                float2 grainGrad = (g1.yz * 0.65f + g2.yz * 0.35f) * (creviceMicroGrain * creviceMask * 0.24f);

                albedo = saturate(albedo * (1.0f + grainVal * creviceMicroGrain * creviceMask * 0.26f));
                worldN = SafeNormalize(worldN - T * grainGrad.x - B * grainGrad.y);
                roughness = saturate(roughness + abs(grainVal) * creviceMicroGrain * creviceMask * 0.08f);
            }
        }

        // Optional crevice rain puddles (off by default when _PuddleLevel == 0)
        float puddleLevel = saturate(VIVID_SLAB_PARAM(ctx, _PuddleLevel));
        if (puddleLevel > 0.001f)
        {
            float puddleMask = smoothstep(puddleLevel + 0.025f, puddleLevel - 0.015f, heightSample);
            float dampMask = smoothstep(puddleLevel + 0.14f, puddleLevel, heightSample);
            float porosity = saturate(VIVID_SLAB_PARAM(ctx, _PuddlePorosityDarken));
            float puddleRough = clamp(VIVID_SLAB_PARAM(ctx, _PuddleRoughness), 0.02f, 0.25f);

            // Damp porous stone darkens & gets slightly glossier around puddle rims
            albedo *= lerp(1.0f, 1.0f - porosity, dampMask);
            roughness = lerp(roughness, roughness * 0.65f, dampMask);

            // Standing water inside crevices flattens normal & drops roughness to mirror water
            worldN = SafeNormalize(lerp(worldN, geomN, puddleMask));
            roughness = lerp(roughness, puddleRough, puddleMask);
            metallic = lerp(metallic, 0.0f, puddleMask);
            specularIor = lerp(specularIor, 1.333f, puddleMask);
            specularWeight = lerp(specularWeight, 1.0f, puddleMask);
            diffuseRoughness = lerp(diffuseRoughness, 0.0f, puddleMask);
            cavityAO = lerp(cavityAO, 1.0f, puddleMask * 0.65f);
        }

        // Guard grazing view angles so steep displaced cobblestone edges never dip below
        // the view horizon (dot(N, V) <= 0 drops OpenPBR V2 deferred lighting to black).
        float3 viewDirWS = SafeNormalize(_WorldSpaceCameraPos - ctx.positionWS);
        float ndotv = dot(worldN, viewDirWS);
        if (ndotv < 0.05f)
            worldN = SafeNormalize(worldN + viewDirWS * (0.05f - ndotv));

        v2.core.baseColor = albedo;
        v2.core.baseWeight = 1.0f;
        v2.core.baseDiffuseRoughness = diffuseRoughness;
        v2.core.baseMetalness = metallic;
        v2.core.specularWeight = specularWeight;
        v2.core.specularColor = 1.0f.xxx;
        v2.core.specularRoughness = roughness;
        v2.core.specularIor = specularIor;
        v2.core.normalWS = worldN;
        v2.coatWeight = 0.0f;
        v2.coatNormalWS = worldN;
        v2.hasIndependentCoatNormal = 0u;
        ambientOcclusion = cavityAO;
    }
    // @vivid-surface-end
        ENDHLSL
    }

    CustomEditor "LWGUI.LWGUI"
}
