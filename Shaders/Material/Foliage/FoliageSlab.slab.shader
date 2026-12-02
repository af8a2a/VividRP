// @vivid-base "Packages/com.vivid.render-pipelines/Shaders/Material/Templates/SubstrateOpaque.slab.template"
//
// VividRP Two-Sided Foliage Material (.slab.shader, Dual-Target: Raster + GPUDriven VisibilityBuffer).
// Aligns with Unreal Engine 5 Two-Sided Foliage shading model via frozen Substrate ABI v1
// (VIVID_SUBSTRATE_FLAG_THIN_WALLED + VIVID_SUBSTRATE_FEATURE_SUBSURFACE):
//   - @vivid-coverage-begin..end: Alpha-test coverage with mip-distance cutoff relaxation to preserve
//                                 distant canopy area and prevent bald thinning.
//   - @vivid-surface-begin..end:  Albedo + macro world-space color variation, tangent normal +
//                                 canopy upward normal softening (reduces cross-card hard creases),
//                                 UV-footprint geometric specular anti-aliasing, ORM/Specular map
//                                 support, waxy cuticle grazing fuzz sheen, and UE 5 TwoSidedBxDF
//                                 backlit transmission payload.
Shader "VividRP/Material/Foliage/FoliageSlab"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Off (Double Sided), 0, Back, 2, Front, 1)] _Cull("Cull Mode", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _AlphaClip("Alpha Clipping", Float) = 1.0
        [Sub(SurfaceOptions)] _Cutoff("Alpha Cutoff", Range(0.01, 0.99)) = 0.5
        [Sub(SurfaceOptions)] _MipAlphaCoverageScale("Mip Alpha Coverage Preservation", Range(0.0, 1.0)) = 0.55
        [SubToggle(SurfaceOptions, _)] _ReceiveShadows("Receive Shadows", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ReceiveSSR("Receive SSR", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0.0

        [Main(FoliageSurface, _, on, off)] _FoliageSurface("Foliage Surface Inputs", Float) = 1
        [Tex(FoliageSurface)] _BaseMap("Base Map (RGB: Albedo, A: Opacity)", 2D) = "white" {}
        [Sub(FoliageSurface)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(FoliageSurface)] _BaseColor("Base Color Tint", Color) = (1.0, 1.0, 1.0, 1.0)
        [Tex(FoliageSurface)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [Sub(FoliageSurface)] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 1.0
        [SubToggle(FoliageSurface, _)] _UseSpecMap("Use ORM / Specular Map (G: Roughness)", Float) = 0.0
        [SubToggle(FoliageSurface, _)] _SpecMapHasAO("Specular Map Has AO in R", Float) = 0.0
        [Tex(FoliageSurface)] _SpecMap("ORM / Specular Map (R: AO, G: Roughness)", 2D) = "white" {}
        [Sub(FoliageSurface)] _Roughness("Roughness", Range(0.08, 1.0)) = 0.55
        [Sub(FoliageSurface)] _RoughnessScale("ORM Roughness Scale", Range(0.1, 2.0)) = 1.0
        [Sub(FoliageSurface)] _OcclusionStrength("Occlusion Strength", Range(0.0, 1.0)) = 0.65
        [Sub(FoliageSurface)] _SpecularIor("Cuticle Specular IOR", Range(1.1, 1.8)) = 1.45
        [Sub(FoliageSurface)] _SpecularAAStrength("Specular Anti-Aliasing", Range(0.0, 1.0)) = 0.50

        [Main(FoliageSubsurface, _, on, off)] _FoliageSubsurface("Two-Sided Transmission (UE5)", Float) = 1
        [Sub(FoliageSubsurface)] _SubsurfaceWeight("Transmission Weight", Range(0.0, 1.0)) = 0.75
        [Sub(FoliageSubsurface)] _SubsurfaceColor("Chlorophyll Transmission Tint", Color) = (0.78, 0.96, 0.24, 1.0)
        [Sub(FoliageSubsurface)] _SubsurfaceColorBlend("Tint Blend", Range(0.0, 1.0)) = 0.85
        [Sub(FoliageSubsurface)] _SubsurfaceTransmission("Shadow Scatter Floor", Range(0.0, 1.0)) = 0.35
        [Tex(FoliageSubsurface)] _ThicknessMap("Thickness / Transmission Mask (R)", 2D) = "white" {}

        [Main(FoliageShaping, _, on, off)] _FoliageShaping("Canopy Shading & Variation", Float) = 1
        [Sub(FoliageShaping)] _CanopyNormalBlend("Canopy Upward Normal Blend", Range(0.0, 1.0)) = 0.22
        [Sub(FoliageShaping)] _FuzzWeight("Waxy Cuticle Fuzz Sheen", Range(0.0, 1.0)) = 0.12
        [Sub(FoliageShaping)] _FuzzRoughness("Cuticle Fuzz Roughness", Range(0.15, 1.0)) = 0.62
        [Sub(FoliageShaping)] _FuzzColor("Cuticle Fuzz Color", Color) = (0.72, 0.82, 0.56, 1.0)
        [Sub(FoliageShaping)] _ColorVariationStrength("World Color Variation", Range(0.0, 0.5)) = 0.12
        [Sub(FoliageShaping)] _ColorVariationScale("World Variation Scale (1/m)", Range(0.05, 5.0)) = 0.65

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
    float _AlphaClip;
    float _Cutoff;
    float _MipAlphaCoverageScale;
    float _ReceiveShadows;
    float _ReceiveSSR;
    float _ReceiveDecals;
    float4 _BaseMap_ST;
    float4 _BaseColor;
    float _BumpScale;
    float _UseSpecMap;
    float _SpecMapHasAO;
    float _Roughness;
    float _RoughnessScale;
    float _OcclusionStrength;
    float _SpecularIor;
    float _SpecularAAStrength;
    float _SubsurfaceWeight;
    float4 _SubsurfaceColor;
    float _SubsurfaceColorBlend;
    float _SubsurfaceTransmission;
    float _CanopyNormalBlend;
    float _FuzzWeight;
    float _FuzzRoughness;
    float4 _FuzzColor;
    float _ColorVariationStrength;
    float _ColorVariationScale;
    // @vivid-cbuffer-end
        CBUFFER_END

    // @vivid-textures-begin
    TEXTURE2D(_BaseMap);
    SAMPLER(sampler_BaseMap);
    TEXTURE2D(_BumpMap);
    SAMPLER(sampler_BumpMap);
    TEXTURE2D(_SpecMap);
    SAMPLER(sampler_SpecMap);
    TEXTURE2D(_ThicknessMap);
    SAMPLER(sampler_ThicknessMap);
    // @vivid-textures-end

    // @vivid-coverage-begin
    #define VIVID_SLAB_HAS_CUSTOM_COVERAGE 1

    void VividSlabEvaluateCoverage(
        const VividSlabEvalContext ctx,
        out float alpha,
        out float cutoff)
    {
        if (VIVID_SLAB_PARAM(ctx, _AlphaClip) < 0.5f)
        {
            alpha = 1.0f;
            cutoff = 0.0f;
            return;
        }

        float4 baseMapST = VIVID_SLAB_PARAM(ctx, _BaseMap_ST);
        float2 uv = ctx.uv0 * baseMapST.xy + baseMapST.zw;
        alpha = VIVID_SLAB_SAMPLE_TEX2D(ctx, _BaseMap, uv).a;

        float baseCutoff = clamp(VIVID_SLAB_PARAM(ctx, _Cutoff), 0.01f, 0.99f);
        float mipCoverageScale = saturate(VIVID_SLAB_PARAM(ctx, _MipAlphaCoverageScale));

        // Preserve foliage canopy coverage across mip levels (inspired by UE bPreserveArea):
        // relax alpha cutoff slightly as UV footprint grows at distance so canopies do not thin out.
        float2 ddxUv = ctx.uv0Ddx * baseMapST.xy;
        float2 ddyUv = ctx.uv0Ddy * baseMapST.xy;
        float uvFootprint = sqrt(max(dot(ddxUv, ddxUv), dot(ddyUv, ddyUv)));
        float approxMip = max(0.0f, log2(max(uvFootprint * 1024.0f, 1.0f)));
        float mipRelax = min(mipCoverageScale * approxMip * 0.065f, 0.55f);

        cutoff = max(0.05f, baseCutoff * (1.0f - mipRelax));
    }
    // @vivid-coverage-end

    // @vivid-surface-begin
    #define VIVID_SLAB_HAS_CUSTOM_POST_SURFACE 1
    #define VIVID_SLAB_THIN_WALLED_TRANSMISSION 1

    float VividFoliageHash31(float3 p)
    {
        p = frac(p * float3(0.1031f, 0.1030f, 0.0973f));
        p += dot(p, p.yxz + 33.33f);
        return frac((p.x + p.y) * p.z);
    }

    float VividFoliageValueNoise3D(float3 p)
    {
        float3 i = floor(p);
        float3 f = frac(p);
        f = f * f * (3.0f - 2.0f * f);

        float n000 = VividFoliageHash31(i + float3(0.0f, 0.0f, 0.0f));
        float n100 = VividFoliageHash31(i + float3(1.0f, 0.0f, 0.0f));
        float n010 = VividFoliageHash31(i + float3(0.0f, 1.0f, 0.0f));
        float n110 = VividFoliageHash31(i + float3(1.0f, 1.0f, 0.0f));
        float n001 = VividFoliageHash31(i + float3(0.0f, 0.0f, 1.0f));
        float n101 = VividFoliageHash31(i + float3(1.0f, 0.0f, 1.0f));
        float n011 = VividFoliageHash31(i + float3(0.0f, 1.0f, 1.0f));
        float n111 = VividFoliageHash31(i + float3(1.0f, 1.0f, 1.0f));

        float nx00 = lerp(n000, n100, f.x);
        float nx10 = lerp(n010, n110, f.x);
        float nx01 = lerp(n001, n101, f.x);
        float nx11 = lerp(n011, n111, f.x);
        return lerp(lerp(nx00, nx10, f.y), lerp(nx01, nx11, f.y), f.z);
    }

    void VividSlabPostEvaluateSurface(
        const VividSlabEvalContext ctx,
        inout VividOpenPBRV2Inputs v2,
        inout float ambientOcclusion)
    {
        float4 baseMapST = VIVID_SLAB_PARAM(ctx, _BaseMap_ST);
        float2 uv = ctx.uv0 * baseMapST.xy + baseMapST.zw;

        float4 baseSample = VIVID_SLAB_SAMPLE_TEX2D(ctx, _BaseMap, uv);
        float4 packedNormal = VIVID_SLAB_SAMPLE_TEX2D(ctx, _BumpMap, uv);
        float3 baseTint = saturate(VIVID_SLAB_PARAM(ctx, _BaseColor).rgb);
        float bumpScale = clamp(VIVID_SLAB_PARAM(ctx, _BumpScale), 0.0f, 2.0f);
        bool useSpecMap = VIVID_SLAB_PARAM(ctx, _UseSpecMap) > 0.5f;
        bool specMapHasAO = VIVID_SLAB_PARAM(ctx, _SpecMapHasAO) > 0.5f;
        float baseRoughness = clamp(VIVID_SLAB_PARAM(ctx, _Roughness), 0.08f, 1.0f);
        float roughnessScale = clamp(VIVID_SLAB_PARAM(ctx, _RoughnessScale), 0.1f, 2.0f);
        float occlusionStrength = saturate(VIVID_SLAB_PARAM(ctx, _OcclusionStrength));
        float specularIor = clamp(VIVID_SLAB_PARAM(ctx, _SpecularIor), 1.1f, 1.8f);
        float specAAStrength = saturate(VIVID_SLAB_PARAM(ctx, _SpecularAAStrength));

        float sssWeight = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceWeight));
        float3 sssTint = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceColor).rgb);
        float sssColorBlend = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceColorBlend));
        float sssTrans = saturate(VIVID_SLAB_PARAM(ctx, _SubsurfaceTransmission));

        float canopyNormalBlend = saturate(VIVID_SLAB_PARAM(ctx, _CanopyNormalBlend));
        float fuzzWeight = saturate(VIVID_SLAB_PARAM(ctx, _FuzzWeight));
        float fuzzRoughness = clamp(VIVID_SLAB_PARAM(ctx, _FuzzRoughness), 0.15f, 1.0f);
        float3 fuzzColor = saturate(VIVID_SLAB_PARAM(ctx, _FuzzColor).rgb);
        float colorVarStrength = saturate(VIVID_SLAB_PARAM(ctx, _ColorVariationStrength));
        float colorVarScale = max(VIVID_SLAB_PARAM(ctx, _ColorVariationScale), 0.05f);

        float3 leafAlbedo = saturate(baseSample.rgb * baseTint);

        // Subtle macro world-space hue/value variation to break up repeated foliage cards.
        float variationSigned = 0.0f;
        if (colorVarStrength > 1e-4f)
        {
            float nMacro = VividFoliageValueNoise3D(ctx.positionWS * colorVarScale);
            float nMid = VividFoliageValueNoise3D(ctx.positionWS * (colorVarScale * 2.3f) + 7.13f);
            variationSigned = (nMacro * 0.7f + nMid * 0.3f) * 2.0f - 1.0f;
            float3 warmShift = float3(1.0f + variationSigned * colorVarStrength * 0.65f,
                                      1.0f + variationSigned * colorVarStrength * 0.35f,
                                      1.0f - variationSigned * colorVarStrength * 0.45f);
            leafAlbedo = saturate(leafAlbedo * warmShift);
        }

        // Tangent-space normal evaluation with canopy upward softening and view-hemisphere guard.
        float3 geomN = SafeNormalize(ctx.geometryNormalWS);
        float3 tangentProj = ctx.geometryTangentWS.xyz - geomN * dot(ctx.geometryTangentWS.xyz, geomN);
        float tangentLenSq = dot(tangentProj, tangentProj);
        float tangentSign = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;
        float3 T = tangentLenSq > 1e-8f ? tangentProj * rsqrt(tangentLenSq) : float3(1.0f, 0.0f, 0.0f);
        float3 B = cross(geomN, T) * tangentSign;

        float3 normalTS = UnpackNormalScale(packedNormal, bumpScale);
        float3 worldN = SafeNormalize(T * normalTS.x + B * normalTS.y + geomN * normalTS.z);

        // Soften harsh cross-card fold discontinuities by blending gently toward an upward-biased canopy normal.
        if (canopyNormalBlend > 1e-4f)
        {
            float3 canopyN = SafeNormalize(geomN + float3(0.0f, 0.85f, 0.0f));
            worldN = SafeNormalize(lerp(worldN, canopyN, canopyNormalBlend));
        }

        // Guard grazing view angles so normal-map / canopy tilt never drops OpenPBR V2 lighting to black.
        float3 viewDirWS = SafeNormalize(_WorldSpaceCameraPos - ctx.positionWS);
        float ndotv = dot(worldN, viewDirWS);
        if (ndotv < 0.05f)
            worldN = SafeNormalize(worldN + viewDirWS * (0.05f - ndotv));

        // Optional ORM / Specular map (Bistro format: G = Roughness, optional R = AO).
        float effectiveRoughness = baseRoughness;
        if (useSpecMap)
        {
            float4 orm = VIVID_SLAB_SAMPLE_TEX2D(ctx, _SpecMap, uv);
            if (specMapHasAO)
                ambientOcclusion *= lerp(1.0f, saturate(orm.r), occlusionStrength);
            effectiveRoughness = clamp(orm.g * roughnessScale, 0.12f, 0.98f);
        }

        // Dual-target geometric Specular AA (works identically in Raster and GPUDriven Compute):
        // increase effective roughness proportional to UV footprint and normal-map tilt variance.
        if (specAAStrength > 1e-4f)
        {
            float2 ddxUv = ctx.uv0Ddx * baseMapST.xy;
            float2 ddyUv = ctx.uv0Ddy * baseMapST.xy;
            float uvFootprint = sqrt(max(dot(ddxUv, ddxUv), dot(ddyUv, ddyUv)));
            float normalTilt = saturate(1.0f - saturate(normalTS.z));
            float variance = saturate(uvFootprint * 24.0f) * (0.18f + 0.55f * normalTilt) * specAAStrength;
            effectiveRoughness = clamp(sqrt(saturate(effectiveRoughness * effectiveRoughness + variance)), 0.12f, 0.98f);
        }

        float thicknessMask = saturate(VIVID_SLAB_SAMPLE_TEX2D(ctx, _ThicknessMap, uv).r);

        // OpenPBR V2 Core (leaf diffuse + waxy cuticle specular)
        v2.core.baseWeight = 1.0f;
        v2.core.baseColor = leafAlbedo;
        v2.core.baseDiffuseRoughness = 0.35f;
        v2.core.baseMetalness = 0.0f;
        v2.core.specularWeight = 1.0f;
        v2.core.specularColor = 1.0f.xxx;
        v2.core.specularRoughness = effectiveRoughness;
        v2.core.specularIor = specularIor;
        v2.core.normalWS = worldN;

        v2.coatWeight = 0.0f;
        v2.coatNormalWS = worldN;
        v2.hasIndependentCoatNormal = 0u;

        // Subtle waxy cuticle / velvet fuzz sheen at grazing leaf edges
        v2.fuzzWeight = fuzzWeight;
        v2.fuzzColor = saturate(lerp(fuzzColor, leafAlbedo, 0.35f));
        v2.fuzzRoughness = fuzzRoughness;

        // UE 5 Two-Sided Foliage subsurface transmission payload (THIN_WALLED + SUBSURFACE).
        // Multiply by leafAlbedo to preserve leaf venation, petal hues, and energy conservation.
        float effectiveSssWeight = saturate(sssWeight * thicknessMask);
        float3 modulatedSssColor = saturate(leafAlbedo * lerp(1.0f.xxx, sssTint, sssColorBlend));
        v2.subsurfaceWeight = effectiveSssWeight;
        v2.subsurfaceColor = modulatedSssColor;
        v2.subsurfaceMfpMeters = 0.002f.xxx;
        v2.subsurfaceTransmissionScale = sssTrans;
    }
    // @vivid-surface-end
        ENDHLSL
    }

    CustomEditor "VividRP.Editor.FoliageShaderGUI"

    FallBack Off
}
