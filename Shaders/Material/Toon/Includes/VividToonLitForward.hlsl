#ifndef VIVIDRP_TOON_LIT_FORWARD_INCLUDED
#define VIVIDRP_TOON_LIT_FORWARD_INCLUDED

// Shared forward shading body for VividRP/Material/Toon/ToonLit:
//   - Pass VividToonForward         (default): Opaque / AlphaTest dense core (Blend One Zero, ZTest Equal).
//   - Pass VividToonAlphaFringeBack (VIVID_TOON_LIT_ALPHA_FRINGE_BACK = 1): Optional Cull-Front inner-lining pass
//     for double-sided FullTranslucent overlays (sheer skirts / lace) rendered strictly after ToonOutlinePass.
//   - Pass VividToonAlphaFringe     (VIVID_TOON_LIT_ALPHA_FRINGE = 1): Post-outline soft-alpha fringe (fur cards)
//     or front-face FullTranslucent overlay (sheer stockings over BodySkin / chiffon lace skirts).
// Sharing 100% of lighting evaluation guarantees zero color/specular discontinuity at alpha == _Cutoff.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"
#if defined(_TOONMATERIALTYPE_STOCKING)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonStocking.hlsl"
#endif
#include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonSurfaceInk.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

struct ToonLitAttributes
{
    float3 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 tangentOS  : TANGENT;
    float2 uv0        : TEXCOORD0;
#if defined(_TOON_SURFACE_INK)
    float4 ink        : TEXCOORD5;
#endif
    float4 color      : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct ToonLitVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS   : TEXCOORD1;
    float4 tangentWS  : TEXCOORD2;
    float2 uv0        : TEXCOORD3;
#if defined(_TOON_SURFACE_INK)
    float4 ink        : TEXCOORD7;
#endif
    float4 color      : TEXCOORD4;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

ToonLitVaryings VertToonLit(ToonLitAttributes input)
{
    ToonLitVaryings o = (ToonLitVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
#if defined(VIVID_TOON_LIT_ALPHA_FRINGE_BACK)
    if (_SoftAlphaFringe < 1.5f || _Cull > 0.5f)
    {
        o.positionCS = float4(2.0f, 2.0f, 0.0f, 1.0f);
        return o;
    }
#elif defined(VIVID_TOON_LIT_ALPHA_FRINGE)
    if (_SoftAlphaFringe < 0.5f)
    {
        o.positionCS = float4(2.0f, 2.0f, 0.0f, 1.0f);
        return o;
    }
#else
    if (_SoftAlphaFringe > 1.5f)
    {
        o.positionCS = float4(2.0f, 2.0f, 0.0f, 1.0f);
        return o;
    }
#endif

    o.positionWS = TransformObjectToWorld(input.positionOS);
    o.positionCS = TransformWorldToHClip(o.positionWS);
    o.normalWS = TransformObjectToWorldNormal(input.normalOS);
    o.tangentWS = float4(
        TransformObjectToWorldDir(input.tangentOS.xyz),
        input.tangentOS.w * GetOddNegativeScale());
    o.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
#if defined(_TOON_SURFACE_INK)
    o.ink = VividToonPrepareInk(input.ink, o.positionCS.w);
#endif
    o.color = input.color;
    return o;
}

float4 FragToonLit(ToonLitVaryings input, FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    VividToonSetupPerObject();

    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv0) * _BaseColor;
    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);

#if defined(VIVID_TOON_LIT_ALPHA_FRINGE) || defined(VIVID_TOON_LIT_ALPHA_FRINGE_BACK)
    if (_SoftAlphaFringe < 0.5f)
        discard;

    bool isFullTranslucent = (_SoftAlphaFringe > 1.5f);
    #if defined(VIVID_TOON_LIT_ALPHA_FRINGE_BACK)
        if (!isFullTranslucent || _Cull > 0.5f)
            discard;
    #else
        // In double-sided FullTranslucent mode (_Cull == 0), backfaces already rendered in VividToonAlphaFringeBack.
        if (isFullTranslucent && _Cull < 0.5f && faceSign < 0.0f)
            discard;
    #endif

    float outAlpha = 0.0f;
    if (isFullTranslucent)
    {
        if (baseSample.a <= 0.004f)
            discard;
        outAlpha = saturate(pow(saturate(baseSample.a), max(_AlphaFringePower, 0.25f)) * max(_AlphaFringeBoost, 0.05f));
    }
    else
    {
        if (baseSample.a >= _Cutoff || baseSample.a <= 0.004f)
            discard;
        float normAlpha = saturate(baseSample.a * rcp(max(_Cutoff, 0.05f)));
        outAlpha = saturate(pow(normAlpha, max(_AlphaFringePower, 0.25f)) * max(_AlphaFringeBoost, 0.05f));
    }
    if (outAlpha <= 0.004f)
        discard;
#else
    if (_SoftAlphaFringe > 1.5f)
        discard;
    #if defined(_ALPHATEST_ON)
        clip(baseSample.a - _Cutoff);
    #else
        if (_AlphaClip > 0.5f)
            clip(baseSample.a - _Cutoff);
    #endif
    float outAlpha = 1.0f;
#endif

    float3 rawN = SafeNormalize(input.normalWS);
    float3 geomN = rawN * faceSign;
    if (_SoftAlphaFringe > 0.5f && faceSign < 0.0f)
    {
        // Thin double-sided fur/hair cards transmit light through both sides of a tuft;
        // keep gentle upward-Y continuity on backfaces (paired with SH-DC lock for ambient)
        // so neighboring front/back cards never form checkerboard direct-light patches.
        geomN = SafeNormalize(float3(geomN.x, lerp(geomN.y, abs(rawN.y), 0.65f), geomN.z));
    }
    float3 geomT = SafeNormalize(input.tangentWS.xyz - geomN * dot(input.tangentWS.xyz, geomN));
    float3 geomB = SafeNormalize(cross(geomN, geomT) * input.tangentWS.w);

    float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv0), _BumpScale);
#if !defined(_TOONMATERIALTYPE_STOCKING) && defined(_DETAIL_NORMALMAP)
    if (_DetailNormalScale > 1e-4f)
    {
        float3 detailTS = UnpackNormalScale(
            SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, input.uv0 * _DetailNormalTiling),
            _DetailNormalScale);
        normalTS = VividToonBlendDetailNormalTS(normalTS, detailTS);
    }
#endif
    float3 N = SafeNormalize(geomT * normalTS.x + geomB * normalTS.y + geomN * normalTS.z);
    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));
    float NdotV = saturate(dot(N, V));

    // ILM packing: R = Specular/Metal mask, G = Intrinsic AO (0.5 neutral), B = Spec threshold/roughness, A = Ramp row ID
    // Compiled out in Stocking mode (Stocking uses RMO.A sheer mask, never ILM).
    float4 ilm = float4(1.0f, 0.5f, 0.5f, _RampRowIndex);
    bool hasIlm = false;
#if !defined(_TOONMATERIALTYPE_STOCKING)
    #if defined(_USE_ILM_MAP)
        ilm = SAMPLE_TEXTURE2D(_LightMap, sampler_LightMap, input.uv0);
        hasIlm = true;
    #else
        if (_UseLightMap > 0.5f)
        {
            ilm = SAMPLE_TEXTURE2D(_LightMap, sampler_LightMap, input.uv0);
            hasIlm = true;
        }
    #endif
#endif

    // Derive energy-conserving Stylized PBR parameters: RMO map (R:Rough G:Metal B:AO A:Sheer/MatCapMask) takes priority when assigned.
#if defined(_TOONMATERIALTYPE_STOCKING)
    float metallic = 0.0f;
#else
    float metallic = hasIlm ? saturate(_Metallic * saturate(ilm.r * 1.25f)) : saturate(_Metallic);
#endif
    float perceptualRoughness = hasIlm
        ? clamp(_Roughness * lerp(1.30f, 0.68f, ilm.b), 0.06f, 0.96f)
        : clamp(_Roughness, 0.06f, 0.96f);
    float rmoAO = 1.0f;
    float rmoAlphaMask = 1.0f;
    bool hasRmo = false;
#if defined(_RMOMAP)
    float4 rmoSample = SAMPLE_TEXTURE2D(_RMOMap, sampler_RMOMap, input.uv0);
    VividToonRMOData rmo = VividToonUnpackRMO(
        rmoSample,
        _RoughnessRemapMin, _RoughnessRemapMax,
        _MetallicRemapMin, _MetallicRemapMax,
        _AORemapMin, _AORemapMax);
    perceptualRoughness = rmo.perceptualRoughness;
#if !defined(_TOONMATERIALTYPE_STOCKING)
    metallic = rmo.metallic;
#endif
    rmoAO = rmo.occlusion;
    if (_UseRmoAlphaMask > 0.5f)
        rmoAlphaMask = rmo.alphaMask;
    hasRmo = true;
#endif

    float3 albedo = saturate(baseSample.rgb);
    float fabricCoverage = 1.0f;

    float intrinsicAO = rmoAO * lerp(1.0f, saturate(ilm.g * 1.85f), hasIlm ? 0.65f : 0.0f) * lerp(0.55f, 1.0f, input.color.b);
    float sheenWeight = _SheenWeight * (1.0f - metallic);

    // Main light vector for bespoke silk anisotropy / stocking / full-preset MatCap accent
    float3 mainL, mainLCol;
    float unusedShadowStr;
    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadowStr);
    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);
    float3 H = SafeNormalize(mainL + V);

    float3 directSpec = 0.0f.xxx;
    float specMask = ilm.r * _SpecularIntensity;
#if defined(_TOONMATERIALTYPE_METAL)
    sheenWeight = 0.0f;
#elif defined(_TOONMATERIALTYPE_SILK)
    float3 shiftedB = SafeNormalize(geomB + N * _SilkAnisoShift);
    float bDotH = dot(shiftedB, H);
    float sinTH = sqrt(max(1.0f - bDotH * bDotH, 0.0f));
    float anisoSpec = pow(sinTH, max(_SpecularPower, 4.0f));
    float specStep = smoothstep(
        _SpecularStepThreshold - _SpecularStepSoftness,
        _SpecularStepThreshold + _SpecularStepSoftness,
        anisoSpec);
    directSpec += _SpecularColor.rgb * lerp(1.0f.xxx, albedo, 0.45f) * (specStep * specMask) * clampedMainLCol;
#elif defined(_TOONMATERIALTYPE_STOCKING)
    // Shared physically-informed anime sheer nylon model (Beer-Lambert + dual-lobe sheen + knit + glints).
    // RMO.A encodes sheer openness (1 = full sheer, 0 = opaque cuff/welt/reinforcement).
    VividToonStockingParams sp = (VividToonStockingParams)0;
    sp.baseAlbedo = albedo;
    sp.skinColor = _StockingSkinColor.rgb;
    sp.fiberColor = _StockingFiberColor.rgb;
    sp.sheenColor = _StockingSheenColor.rgb;
    sp.localOpenness = rmoAlphaMask;
    sp.denier = _StockingDenier;
    sp.grazingPower = _StockingPower;
    sp.sssLift = _StockingSssLift;
    sp.sheenIntensity = _StockingSheenIntensity;
    sp.sheenRoughness = _StockingSheenRoughness;
    sp.sheenAnisotropy = _StockingSheenAniso;
    sp.knitScale = _StockingKnitScale;
    sp.knitAspect = _StockingKnitAspect;
    sp.knitStrength = _StockingKnitStrength;
    sp.glintIntensity = _StockingGlintIntensity;
    sp.glintDensity = _StockingGlintDensity;
    sp.glintSharpness = _StockingGlintSharpness;
    sp.uv = input.uv0;
    sp.uvDdx = ddx_fine(input.uv0);
    sp.uvDdy = ddy_fine(input.uv0);
    sp.geomN = geomN;
    sp.shadedN = N;
    sp.T = geomT;
    sp.B = geomB;
    sp.V = V;
    sp.mainL = mainL;
    sp.mainLCol = clampedMainLCol;

    VividToonStockingResult sr = VividToonEvaluateStocking(sp);
#if defined(VIVID_TOON_LIT_ALPHA_FRINGE) || defined(VIVID_TOON_LIT_ALPHA_FRINGE_BACK)
    if (isFullTranslucent)
    {
        // Hardware AlphaBlend composites over real underlying BodySkin:
        // drive effective opacity via Beer-Lambert fiber coverage * authored texture alpha
        // (sheer warm-skin center -> creamy opaque nylon flanks) and shade pure dyed fibers
        // with subtle frontal translucency tint (matching GFL2 EID 4178).
        float3 frontFiberTint = lerp(_StockingFiberColor.rgb, _StockingSkinColor.rgb, saturate(_StockingSssLift));
        float frontBias = pow(saturate(dot(geomN, V)), max(_StockingPower, 0.5f));
        albedo = saturate(baseSample.rgb * lerp(_StockingFiberColor.rgb, frontFiberTint, frontBias * 0.45f));
        float effectiveCoverage = saturate(lerp(sr.fabricCoverage, 1.0f, saturate((_StockingDenier - 0.75f) * 4.0f)));
        outAlpha = saturate(outAlpha * effectiveCoverage);
        if (outAlpha <= 0.004f)
            discard;
    }
    else
#endif
    {
        albedo = sr.albedo;
    }
    N = sr.normalWS;
    fabricCoverage = sr.fabricCoverage;
    perceptualRoughness = sr.roughnessOverride;
    directSpec += sr.directSpecular;
    sheenWeight = 0.0f;
#else
    // Legacy cel specular fallback only when PBR GGX is explicitly disabled.
    if (_PbrSpecularIntensity <= 0.01f && specMask > 1e-4f)
    {
        float ndh = saturate(dot(N, H));
        float specVal = pow(ndh, max(_SpecularPower, 4.0f));
        float specThreshold = saturate(_SpecularStepThreshold + (0.5f - ilm.b) * 0.35f);
        float specStep = smoothstep(
            specThreshold - _SpecularStepSoftness,
            specThreshold + _SpecularStepSoftness,
            specVal);
        directSpec += _SpecularColor.rgb * (specStep * specMask * saturate(dot(N, mainL) + 0.25f)) * clampedMainLCol;
    }
#endif

    // Continuous plush backlit / grazing fuzz scatter on soft alpha cards (evaluated identically
    // across Core and Fringe as a smooth function of baseSample.a for zero boundary seam).
    if (_SoftAlphaFringe > 0.5f && _AlphaFringeBacklit > 1e-4f)
    {
        float tipWeight = saturate(1.05f - baseSample.a * 0.72f);
        // Dampen extreme edge-on cards (NdotV -> 0) so flat open cards never flash bright slivers.
        float edgeGuard = smoothstep(0.04f, 0.28f, NdotV);
        float grazingFuzz = pow(saturate(1.0f - NdotV), 2.6f) * edgeGuard;
        float backScatter = pow(saturate(dot(V, -mainL) * 0.5f + 0.5f), 1.8f);
        float topCatch = saturate(dot(N, float3(0.0f, 1.0f, 0.0f)) * 0.5f + 0.5f);
        float fuzzFactor = (grazingFuzz * 0.55f + backScatter * 0.30f + topCatch * 0.15f)
            * tipWeight * _AlphaFringeBacklit * lerp(0.55f, 1.0f, intrinsicAO);
        directSpec += _SheenColor.rgb * lerp(0.45f.xxx, max(albedo, 0.14f.xxx), 0.55f) * fuzzFactor * clampedMainLCol;
    }

    // Full-preset spherical MatCap for Metal chrome/pearl and Cloth/Silk holographic accents.
    // Compiled out in Stocking mode (Stocking uses analytical dual-lobe silk sheen + micro-glints).
#if !defined(_TOONMATERIALTYPE_STOCKING)
    if (_MatCapIntensity > 1e-4f)
    {
        float2 matCapUV = VividToonComputeMatCapUV(N);
        float3 matCap = SAMPLE_TEXTURE2D(_MatCapMap, sampler_MatCapMap, matCapUV).rgb * _MatCapIntensity;
        float matCapFresnel = (_MatCapFresnelPower > 1e-3f)
            ? pow(saturate(1.0f - NdotV), _MatCapFresnelPower)
            : 1.0f;
        float matCapRmoMask = (_MatCapUseRmoAlpha > 0.5f) ? rmoAlphaMask : 1.0f;
    #if defined(_TOONMATERIALTYPE_METAL)
        directSpec += matCap * lerp(0.25f.xxx, albedo, metallic) * (hasIlm ? ilm.r : 1.0f) * matCapFresnel * matCapRmoMask * clampedMainLCol;
    #else
        directSpec += matCap * lerp(1.0f.xxx, albedo, _MatCapAlbedoTint) * matCapFresnel * matCapRmoMask * clampedMainLCol;
    #endif
    }
#endif

    float3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv0).rgb * _EmissionColor.rgb;

    VividToonSurfaceData s = VividCreateDefaultToonSurfaceData();
    s.baseColor = albedo;
    s.shadowTint = _ShadowTint.rgb;
    s.normalWS = N;
    s.viewDirWS = V;
    s.positionWS = input.positionWS;
    s.screenUV = VividToonComputeScreenUV(input.positionCS.xy);
    s.pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
    s.linearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
    s.metallic = metallic;
    s.perceptualRoughness = perceptualRoughness;
    s.occlusion = intrinsicAO;
    s.celDiffuseBlend = _CelDiffuseBlend;
    s.pbrDiffuseWrap = _PbrDiffuseWrap;
    s.pbrSpecularIntensity = _PbrSpecularIntensity * ((hasIlm && !hasRmo) ? lerp(0.35f, 1.0f, ilm.r) : 1.0f);
    s.specularStylize = _SpecularStylize;
    s.specularAnisotropy = _SpecularAnisotropy;
    s.specularTint = lerp(1.0f.xxx, _SpecularColor.rgb, saturate(abs(_SpecularAnisotropy) * 2.0f));
    s.tangentWS = geomT;
    s.bitangentWS = geomB;
    s.sheenColor = _SheenColor.rgb * lerp(1.0f.xxx, albedo, 0.35f);
    s.sheenWeight = sheenWeight;
    s.envSpecIntensity = _EnvSpecIntensity * ((hasIlm && !hasRmo) ? lerp(0.45f, 1.0f, ilm.r) : 1.0f);
    s.litGrazingIblIntensity = max(_LitGrazingIbl, 0.0f);
    s.gtaoWeight = _GTAOWeight;
    s.lumenGiWeight = _LumenGIWeight;
    s.indirectChromaPreserve = _IndirectChromaPreserve;
    s.useRampAtlas = _UseRampAtlas;
    s.rampRowUV = hasIlm ? ilm.a : _RampRowIndex;
    // Combine material terminator offset, RMO baked AO, ILM intrinsic AO, and vertex AO (B channel, 1.0 = neutral)
    s.rampOffset = _RampOffset + (rmoAO - 1.0f) * 0.22f + (ilm.g - 0.5f) * 0.55f + (input.color.b - 1.0f) * 0.25f;
    s.rampSoftness = _RampSoftness;
    s.envShadowWeight = _EnvShadowWeight;
    s.dirShadowLightOffset = _DirShadowLightOffset;
    s.directSpecular = directSpec;
#if defined(_TOONMATERIALTYPE_STOCKING)
    s.directSpecShadowWeight = 0.65f;
    s.pbrSpecularIntensity *= 0.25f;
    float stockingHighD = saturate((_StockingDenier - 0.50f) * 2.0f);
    float stockingEnvMask = lerp(0.15f, 1.0f, smoothstep(0.08f, 0.45f, NdotV));
    // Suppress Schlick EnvBRDF grazing Fresnel rise on dark high-D velvet tights to prevent cold edge rebound.
    stockingEnvMask *= lerp(1.0f, NdotV * NdotV, stockingHighD);
    s.envSpecIntensity *= stockingEnvMask;
    s.rimIntensity = _RimIntensity * saturate(_StockingRimScale);
#else
    s.rimIntensity = _RimIntensity;
#endif
    s.rimColor = _RimColor.rgb;
    s.rimWidthPx = (_SoftAlphaFringe > 0.5f) ? 0.0f : _RimWidthPx;
    s.rimDepthThreshold = _RimDepthThreshold;
    s.rimDistanceFalloff = _RimDistanceFalloff;
    s.rimLightDirMask = _RimLightDirMask;
    s.fresnelRimPower = _FresnelRimPower;
    s.fresnelRimWeight = _FresnelRimWeight;
    s.emission = emission;
    s.minAmbientFloor = _MinAmbientFloor;
    s.ambientWeight = _AmbientWeight;
    s.fogWeight = _FogWeight;

    if (_SoftAlphaFringe > 0.5f)
    {
        // Dual-Pass Soft-Alpha Cards evaluate 100% 3D world-space shadow & indirect lighting
        // identically across Core (Pass 1) and Fringe (Pass 2), eliminating both background-depth
        // shadow/GTAO/LumenGI bleed onto overhanging wisps and any brightness cliff at alpha == _Cutoff.
        float3 fringeShadowPosWS = input.positionWS + mainL * max(_DirShadowLightOffset, 0.0f);
        float worldVsm = VividSampleDirectionalVSMWorldSpace(fringeShadowPosWS, geomN, 2.0f, 2.0f / 65536.0f);
        float cleanWorldVis = smoothstep(0.18f, 0.82f, worldVsm);
        s.contactShadow = lerp(1.0f, cleanWorldVis, saturate(_EnvShadowWeight));
        s.envShadowWeight = 0.0f;
        s.lumenGiWeight = 0.0f;
        s.gtaoWeight = 0.0f;
        s.rimWidthPx = 0.0f;
        s.ambientShDcLock = saturate(_AlphaFringeShDcLock);
        s.litGrazingIblIntensity = max(_AlphaFringeLitGrazingIbl, max(_LitGrazingIbl, 0.0f));
        s.alphaSpecPreserve = saturate(_AlphaFringeSpecPreserve);
        s.alphaCoverage = outAlpha;
    }

#if defined(_TOON_SURFACE_INK)
    s.surfaceInk = VividToonEvaluateInk(input.ink, input.color.r, 0.0f, 0.0f);
#endif
    float3 finalColor = VividToonEvaluateLighting(s, TEXTURE2D_ARGS(_RampAtlas, sampler_RampAtlas));
    return float4(finalColor, outAlpha);
}

#endif // VIVIDRP_TOON_LIT_FORWARD_INCLUDED
