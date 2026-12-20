// @vivid-base "Packages/com.vivid.render-pipelines/Shaders/Material/Templates/SubstrateOpaque.slab.template"
// @vivid-wpo-padding _DisplacementMagnitude + 0.01
//
// VividRP Micro-Polygon Heightfield Displacement Material (.slab.shader, Dual-Target:
// Raster + GPUDriven VisibilityBuffer + VSM ShadowCaster).
// Demonstrates Phase 4 capabilities working together:
//   - Heightmap-driven normal displacement via VIVID_SLAB_SAMPLE_TEX2D_LOD in @vivid-vertex-begin..end
//   - Automatic WPO bounds padding (@vivid-wpo-padding) + _WpoDisableDistance smooth fade-out
//     that hands distant clusters back to the SW micro-polygon rasterizer & normal-cone culling
//   - Optional VertexColor.R seam/mask weighting & UV1 heightmap channel selection
Shader "VividRP/Material/Samples/MicroDisplacementSlab"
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
        [Sub(SurfaceInputs)] _Roughness("Roughness", Range(0.04, 1.0)) = 0.55
        [Sub(SurfaceInputs)] _Metallic("Metallic", Range(0.0, 1.0)) = 0.0

        [Main(Displacement, _, on, off)] _Displacement("Micro-Polygon Height Displacement", Float) = 1
        [Tex(Displacement)] _HeightMap("Height Map (R)", 2D) = "gray" {}
        [Sub(Displacement)] _HeightMap_ST("Height UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Sub(Displacement)] _DisplacementMagnitude("Displacement Magnitude (m)", Range(0.0, 0.5)) = 0.05
        [Sub(Displacement)] _DisplacementMidLevel("Displacement Mid-Level", Range(0.0, 1.0)) = 0.5
        [Sub(Displacement)] _DisplacementMipLevel("Height Sample Mip Bias", Range(0.0, 6.0)) = 0.0
        [Sub(Displacement)] _WpoDisableDistance("Displacement Disable Distance (m, 0=Off)", Float) = 40.0
        [SubToggle(Displacement, _)] _UseVertexColorMask("Mask Displacement by VertexColor.R", Float) = 0.0
        [SubToggle(Displacement, _)] _UseUV1ForHeight("Sample Height Map from UV1", Float) = 0.0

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
    float _Roughness;
    float _Metallic;
    float4 _HeightMap_ST;
    float _DisplacementMagnitude;
    float _DisplacementMidLevel;
    float _DisplacementMipLevel;
    float _WpoDisableDistance;
    float _UseVertexColorMask;
    float _UseUV1ForHeight;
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

        return VividEvaluateHeightDisplacementScalar(
            ctx.instancePositionWS,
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

    float3 VividEvaluateMicroDisplacement(const VividSlabVertexContext ctx)
    {
        const float disp = VividSlabEvaluateDisplacement(ctx);
        return disp != 0.0f ? (SafeNormalize(ctx.normalWS) * disp) : 0.0f.xxx;
    }

    float3 VividSlabEvaluateVertexOffset(const VividSlabVertexContext ctx)
    {
        return VividEvaluateMicroDisplacement(ctx);
    }

    float3 VividSlabEvaluatePreviousVertexOffset(const VividSlabVertexContext ctx)
    {
        return VividEvaluateMicroDisplacement(ctx);
    }
    #endif
    // @vivid-vertex-end

    // @vivid-surface-begin
    #define VIVID_SLAB_HAS_CUSTOM_POST_SURFACE 1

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
        float roughness = clamp(VIVID_SLAB_PARAM(ctx, _Roughness), 0.04f, 1.0f);
        float metallic = saturate(VIVID_SLAB_PARAM(ctx, _Metallic));

        float3 geomN = SafeNormalize(ctx.geometryNormalWS);
        float3 tangentProj = ctx.geometryTangentWS.xyz - geomN * dot(ctx.geometryTangentWS.xyz, geomN);
        float tangentLenSq = dot(tangentProj, tangentProj);
        float tangentSign = ctx.geometryTangentWS.w < 0.0f ? -1.0f : 1.0f;
        float3 T = tangentLenSq > 1e-8f ? tangentProj * rsqrt(tangentLenSq) : float3(1.0f, 0.0f, 0.0f);
        float3 B = cross(geomN, T) * tangentSign;

        float3 normalTS = UnpackNormalScale(packedNormal, bumpScale);
        float3 worldN = SafeNormalize(T * normalTS.x + B * normalTS.y + geomN * normalTS.z);

        v2.core.baseColor = saturate(baseSample.rgb * baseTint);
        v2.core.baseWeight = 1.0f;
        v2.core.baseDiffuseRoughness = 0.0f;
        v2.core.baseMetalness = metallic;
        v2.core.specularWeight = 1.0f;
        v2.core.specularColor = 1.0f.xxx;
        v2.core.specularRoughness = roughness;
        v2.core.specularIor = 1.5f;
        v2.core.normalWS = worldN;
        v2.coatWeight = 0.0f;
        v2.coatNormalWS = worldN;
        v2.hasIndependentCoatNormal = 0u;
        ambientOcclusion = 1.0f;
    }
    // @vivid-surface-end
        ENDHLSL
    }

    CustomEditor "LWGUI.LWGUI"
}
