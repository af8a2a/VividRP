#ifndef VIVIDRP_TOON_SKIN_FORWARD_INCLUDED
#define VIVIDRP_TOON_SKIN_FORWARD_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"
#if !defined(_TOONSKINMODE_BODY) && !defined(_TOONSKINMODE_STOCKING)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonBangShadow.hlsl"
#endif
#if defined(_TOONSKINMODE_STOCKING)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonStocking.hlsl"
#endif
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

struct ToonSkinAttributes
{
    float3 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 tangentOS  : TANGENT;
    float2 uv0        : TEXCOORD0;
    float2 uv1        : TEXCOORD1;
    float4 color      : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct ToonSkinVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS   : TEXCOORD1;
    float4 tangentWS  : TEXCOORD2;
    float4 uv01       : TEXCOORD3;
    float4 color      : TEXCOORD4;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

ToonSkinVaryings VertToonSkin(ToonSkinAttributes input)
{
    ToonSkinVaryings o = (ToonSkinVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

#if defined(CHAR_FACE_SHADOW_PASS)
    // ToonSkin covers two material types. Only face materials receive the shadow.
    if (_ToonSkinMode >= 0.5f)
    {
        o.positionCS = float4(2, 2, 2, 1);
        return o;
    }
#endif
    o.positionWS = TransformObjectToWorld(input.positionOS);
    o.positionCS = TransformWorldToHClip(o.positionWS);
#if defined(CHAR_FACE_SHADOW_PASS)
    o.positionCS.z += 1e-7;
#endif
    o.normalWS = TransformObjectToWorldNormal(input.normalOS);
    o.tangentWS = float4(
        TransformObjectToWorldDir(input.tangentOS.xyz),
        input.tangentOS.w * GetOddNegativeScale());
    o.uv01.xy = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
    o.uv01.zw = input.uv1;
    o.color = input.color;
    return o;
}

float4 FragToonSkin(ToonSkinVaryings input, FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    VividToonSetupPerObject();

    float2 uv = input.uv01.xy;
    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
#if defined(_ALPHATEST_ON)
    clip(baseSample.a - _Cutoff);
#else
    if (_AlphaClip > 0.5f)
        clip(baseSample.a - _Cutoff);
#endif

    float skinRoughness = clamp(_Roughness, 0.15f, 0.95f);
    float skinMetallic = 0.0f;
    float rmoAO = 1.0f;
    float rmoAlphaMask = 1.0f;
#if defined(_RMOMAP)
    float4 rmoSample = SAMPLE_TEXTURE2D(_RMOMap, sampler_RMOMap, uv);
    VividToonRMOData rmo = VividToonUnpackRMO(
        rmoSample,
        _RoughnessRemapMin, _RoughnessRemapMax,
        _MetallicRemapMin, _MetallicRemapMax,
        _AORemapMin, _AORemapMax);
    skinRoughness = rmo.perceptualRoughness;
#if defined(_TOONSKINMODE_BODY)
    skinMetallic = rmo.metallic;
#endif
    rmoAO = rmo.occlusion;
    if (_UseRmoAlphaMask > 0.5f)
        rmoAlphaMask = rmo.alphaMask;
#endif

    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);
    float3 geomN = SafeNormalize(input.normalWS) * faceSign;
    float3 geomT = SafeNormalize(input.tangentWS.xyz);
    float3 geomB = SafeNormalize(cross(geomN, geomT) * input.tangentWS.w);

    float3 N = geomN;
#if defined(_TOONSKINMODE_BODY) || defined(_TOONSKINMODE_STOCKING)
    float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv), _BumpScale);
#if defined(_TOONSKINMODE_BODY) && defined(_DETAIL_NORMALMAP)
    if (_DetailNormalScale > 1e-4f)
    {
        float detailMask = (_DetailNormalMaskMode > 0.5f) ? saturate(1.0f - rmoAlphaMask) : 1.0f;
        float effDetailScale = _DetailNormalScale * detailMask;
        if (effDetailScale > 1e-4f)
        {
            float3 detailTS = UnpackNormalScale(
                SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uv * _DetailNormalTiling),
                effDetailScale);
            normalTS = VividToonBlendDetailNormalTS(normalTS, detailTS);
        }
    }
#endif
    N = SafeNormalize(geomT * normalTS.x + geomB * normalTS.y + geomN * normalTS.z);
#endif
    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));

    // Skin mask: R = Blush mask, G = Lip / Skin specular mask, B = Intrinsic AO, A = Rim mask.
    // Compiled out completely in Stocking mode so _SkinMaskMap is never fetched or evaluated.
    float4 skinMask = float4(0.0f, 0.0f, 1.0f, 1.0f);
#if !defined(_TOONSKINMODE_STOCKING)
    #if defined(_USE_SKIN_MASK)
        skinMask = SAMPLE_TEXTURE2D(_SkinMaskMap, sampler_SkinMaskMap, uv);
    #else
        if (_UseSkinMask > 0.5f)
            skinMask = SAMPLE_TEXTURE2D(_SkinMaskMap, sampler_SkinMaskMap, uv);
    #endif
#endif
    float3 albedo = saturate(baseSample.rgb);
#if !defined(_TOONSKINMODE_BODY) && !defined(_TOONSKINMODE_STOCKING)
    albedo = lerp(albedo, albedo * _BlushColor.rgb, saturate(skinMask.r * _BlushStrength));
#endif

    float2 screenUV = VividToonComputeScreenUV(input.positionCS.xy);
    float linearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);

    float3 mainL, mainLCol;
    float unusedShadowStr;
    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadowStr);
    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);

#if defined(_TOONSKINMODE_STOCKING)
    // Hoist fine UV derivatives outside dynamic branch for uniform quad-lane AA across the welt border.
    float2 stockingUvDdx = ddx_fine(uv);
    float2 stockingUvDdy = ddy_fine(uv);

    float bodySheerNonSkinMask = 0.0f;
    float bodyStockingMask = 0.0f;
    float bodyStockingRoughness = skinRoughness;
    float3 bodyStockingDirectSpec = 0.0f.xxx;
    if (_UseRmoAlphaMask > 0.5f)
    {
        bodySheerNonSkinMask = saturate(1.0f - rmoAlphaMask);
        if (_BodySheerStrength > 1e-4f && bodySheerNonSkinMask > 1e-4f)
        {
            // Unified Body+Stocking sheer region strictly isolated from bare skin (RMO.A >= 0.99 stays 100% untouched).
            // Smooth cubic feather across [0.99 -> 0.50] matches bilinear welt texture blending 1:1 with zero seam halo.
            float rawWeltT = saturate((0.99f - rmoAlphaMask) * rcp(0.99f - 0.50f));
            bodyStockingMask = rawWeltT * rawWeltT * (3.0f - 2.0f * rawWeltT) * saturate(_BodySheerStrength);
            if (bodyStockingMask > 1e-4f)
            {
                VividToonStockingParams sp = (VividToonStockingParams)0;
                sp.baseAlbedo = albedo;
                sp.skinColor = _BodySheerSkinColor.rgb;
                sp.fiberColor = _BodySheerFiberColor.rgb;
                sp.sheenColor = _BodySheerSheenColor.rgb;
                // Clamp openness at stocking welt ceiling (0.56) so bilinear border pixels never spike brighter than welt.
                sp.localOpenness = saturate(min(rmoAlphaMask, 0.56f) * 1.95f);
                sp.denier = _BodySheerDenier;
                sp.grazingPower = _BodySheerPower;
                sp.sssLift = _BodySheerSssLift;
                sp.sheenIntensity = _BodySheerSheenIntensity;
                sp.sheenRoughness = _BodySheerSheenRoughness;
                sp.sheenAnisotropy = _BodySheerSheenAniso;
                sp.knitScale = _BodySheerKnitScale;
                sp.knitAspect = _BodySheerKnitAspect;
                sp.knitStrength = _BodySheerKnitStrength;
                sp.glintIntensity = _BodySheerGlintIntensity;
                sp.glintDensity = _BodySheerGlintDensity;
                sp.glintSharpness = _BodySheerGlintSharpness;
                sp.uv = uv;
                sp.uvDdx = stockingUvDdx;
                sp.uvDdy = stockingUvDdy;
                sp.geomN = geomN;
                sp.shadedN = N;
                sp.T = geomT;
                sp.B = geomB;
                sp.V = V;
                sp.mainL = mainL;
                sp.mainLCol = clampedMainLCol;

                VividToonStockingResult sr = VividToonEvaluateStocking(sp);
                albedo = lerp(albedo, sr.albedo, bodyStockingMask);
                N = SafeNormalize(lerp(N, sr.normalWS, bodyStockingMask));
                bodyStockingDirectSpec = sr.directSpecular * bodyStockingMask;
                bodyStockingRoughness = lerp(skinRoughness, sr.roughnessOverride, bodyStockingMask);
            }
        }
    }
#endif

    float customMainShadow = -1.0f;
    float bangShadowTintWeight = 0.0f;
    float terminatorSignal = dot(N, mainL) * 0.5f + 0.5f;
    float faceSdfSpecMask = 0.0f;
    float3 faceDiffuseNormalWS = 0.0f.xxx;

#if !defined(_TOONSKINMODE_BODY) && !defined(_TOONSKINMODE_STOCKING)
    // Face Mode: Head-space Face SDF + GFL2 Dual-Channel Nose/Lip SDF Specular + Screen-Space Bang Shadow
    float3 headF, headR, headU;
    VividToonGetHeadBasisWS(headF, headR, headU);
    float2 sdfUV = (_FaceSDFUseUV1 > 0.5f) ? input.uv01.zw : uv;

    bool useFaceSdf = (_UseFaceSDF > 0.5f);
    bool needFaceSpec = (useFaceSdf && _UseFaceSDFSpecular > 0.5f && _FaceSpecIntensity > 1e-4f);
    bool needFaceNose = (_UseFaceNoseLine > 0.5f && (_NoseLineStrength > 1e-4f || _NoseSideShadowStrength > 1e-4f));
    bool needFaceDiffuseNormal = (useFaceSdf && _FaceLocalLightEllipsoidBlend > 1e-4f);
    // Hoist a single unflipped _FaceSDFMap sample shared across Face SDF, G/B Specular, Nose-Flank Shadow, and diffuse proxy mask.
    bool hasUnflippedSdf = needFaceSpec || (needFaceNose && _NoseSideShadowStrength > 1e-4f) || needFaceDiffuseNormal || (useFaceSdf && _FaceSDFAlphaMode > 0.5f);
    float4 sdfSampleUnflipped = float4(1.0f, 0.0f, 0.0f, 1.0f);
    if (hasUnflippedSdf)
        sdfSampleUnflipped = SAMPLE_TEXTURE2D(_FaceSDFMap, sampler_FaceSDFMap, sdfUV);

    float faceMask = hasUnflippedSdf ? saturate(sdfSampleUnflipped.a) : 1.0f;
#if defined(_FACE_SDF_OMNI)
    float3 omniBentNormalHS = float3(0.0f, 0.0f, 1.0f);
#endif

#if defined(CHAR_FACE_SHADOW_PASS)
    // VividCharFaceShadow forces shadowAttenuation to 0 as the face ramp input in the receiver pass.
    customMainShadow = 0.0f;
#if defined(_FACE_SDF_OMNI)
    if (needFaceDiffuseNormal)
    {
        float4 omniSample = SAMPLE_TEXTURE2D(_FaceSDFOmniMap, sampler_FaceSDFMap, sdfUV);
        omniBentNormalHS = VividToonOctDecodeNormal(omniSample.ba);
    }
#endif
#else
    float faceLit = terminatorSignal;
    if (useFaceSdf)
    {
        float evalShadowMask = faceMask;
#if defined(_FACE_SDF_OMNI)
        float4 omniSample = SAMPLE_TEXTURE2D(_FaceSDFOmniMap, sampler_FaceSDFMap, sdfUV);
        faceLit = VividToonEvaluateFaceSDFOmni(
            sdfUV,
            mainL,
            headF,
            headR,
            headU,
            _FaceSDFSoftness,
            _FaceSDFFlipX,
            _FaceSDFPitchStrength,
            _FaceSDFMaxUpSin,
            _FaceSDFMaxDownSin,
            hasUnflippedSdf,
            sdfSampleUnflipped,
            omniSample,
            omniBentNormalHS,
            evalShadowMask,
            TEXTURE2D_ARGS(_FaceSDFMap, sampler_FaceSDFMap),
            _FaceSDFAlphaMode);
#else
        faceLit = VividToonEvaluateFaceSDF(
            sdfUV,
            mainL,
            headF,
            headR,
            headU,
            _FaceSDFSoftness,
            _FaceSDFFlipX,
            _FaceSDFPitchStrength,
            _FaceSDFMaxUpSin,
            _FaceSDFMaxDownSin,
            hasUnflippedSdf,
            sdfSampleUnflipped,
            evalShadowMask,
            TEXTURE2D_ARGS(_FaceSDFMap, sampler_FaceSDFMap),
            _FaceSDFAlphaMode);
#endif
        if (!hasUnflippedSdf)
            faceMask = saturate(evalShadowMask);
    }

    float rawBangVis = VividToonEvaluateScreenSpaceBangShadow(
        screenUV,
        linearEyeZ,
        mainL,
        headU,
        _BangShadowOffset,
        _BangShadowDepthBias,
        _BangShadowMaxThickness,
        _BangShadowFilterRadius,
        _BangShadowMaxElevation);
    float bangVis = lerp(1.0f, rawBangVis, saturate(_BangShadowStrength));

    customMainShadow = min(faceLit, bangVis);
    // Apply dedicated translucent bang shadow tint where bangs cast shadow onto lit skin.
    bangShadowTintWeight = saturate((1.0f - bangVis) * faceLit);
#endif
    terminatorSignal = customMainShadow;

    if (needFaceDiffuseNormal)
    {
#if defined(_FACE_SDF_OMNI)
        // Canonical head-space N_bentHS from _FaceSDFOmniMap.ba already uses (+headR, +headU, +headF),
        // independent of _FaceSDFFlipX; feeds Punctuals()/Areas()/secondary/indirect diffuse at 0 taps/light.
        float3 nProxyHS = omniBentNormalHS;
#else
        float3 nProxyHS = VividToonComputeFaceEllipsoidNormalHS(sdfUV, _FaceSDFFlipX);
#endif
        float3 nProxyWS = SafeNormalize(headR * nProxyHS.x + headU * nProxyHS.y + headF * nProxyHS.z);
        faceDiffuseNormalWS = SafeNormalize(lerp(N, nProxyWS, saturate(_FaceLocalLightEllipsoidBlend) * faceMask));
    }

    if (needFaceSpec)
    {
        float rawFaceSpec = VividToonEvaluateFaceSDFSpecular(
            mainL,
            V,
            headF,
            headR,
            headU,
            _FaceSpecViewBlend,
            _FaceSpecShiftScale,
            _FaceSpecWidth,
            _FaceSpecSoftness,
            _FaceSDFFlipX,
            _FaceSpecPitchFade,
            sdfSampleUnflipped.gb);
        float specShadowVis = lerp(1.0f, saturate(customMainShadow), saturate(_FaceSpecShadowMask));
        faceSdfSpecMask = rawFaceSpec * specShadowVis;
    }

    if (needFaceNose)
    {
        float2 noseShadow = VividToonEvaluateFaceNoseShadow(
            sdfUV,
            mainL,
            V,
            headF,
            headR,
            headU,
            _NoseLineCenterUV,
            _NoseLineViewShift,
            _NoseLineViewFade,
            _NoseLineSoftness,
            _FaceSDFFlipX,
            faceSdfSpecMask,
            sdfSampleUnflipped.gb);
        // Soft translucent nose-flank shadow wedge on the side opposite the lit highlight
        albedo = lerp(albedo, albedo * _ShadowTint.rgb, saturate(noseShadow.y * _NoseSideShadowStrength));
        // Delicate crisp anime nose-tip vertical shadow slit (harmonized with skin albedo)
        albedo = lerp(albedo, albedo * _NoseLineColor.rgb, saturate(noseShadow.x * _NoseLineStrength));
        // Keep specular cleanly suppressed right on the dark nose-tip underside slit
        faceSdfSpecMask *= (1.0f - saturate(noseShadow.x * _NoseLineStrength));
    }
#endif

    // Zero-bandwidth stylized subsurface warmth along the skin light/shadow terminator.
    // Bare skin gets full SSS; Stocking zones use VividToonStocking's sheer skin lift.
    float sssBand = saturate(1.0f - abs(terminatorSignal - 0.5f) * 5.0f);
#if defined(_TOONSKINMODE_STOCKING)
    float3 warmSssGlow = albedo * _SkinSssBandColor.rgb
        * (sssBand * _SkinSssBandStrength * rmoAlphaMask * (1.0f - bodyStockingMask) * 0.65f) * clampedMainLCol;
#else
    float3 warmSssGlow = albedo * _SkinSssBandColor.rgb
        * (sssBand * _SkinSssBandStrength * rmoAlphaMask * 0.65f) * clampedMainLCol;
#endif

    float3 directSpec = warmSssGlow;
#if !defined(_TOONSKINMODE_STOCKING)
    // Soft masked lip / clavicle glossy sheen + GFL2 dual-SDF nose/lip moving specular highlight.
    float3 H = SafeNormalize(mainL + V);
    float lipSpec = pow(saturate(dot(N, H)), max(_LipSpecularPower, 8.0f)) * smoothstep(0.0f, 0.35f, dot(N, mainL));
    directSpec += _LipSpecularColor.rgb * (lipSpec * skinMask.g * _LipSpecularIntensity) * clampedMainLCol;
    #if !defined(_TOONSKINMODE_BODY)
        directSpec += _FaceSpecColor.rgb * (faceSdfSpecMask * _FaceSpecIntensity) * clampedMainLCol;
    #endif
#else
    directSpec += bodyStockingDirectSpec;
    #if defined(_BODY_SHEER_MATCAP)
        if (_BodySheerMatCapIntensity > 1e-4f && bodySheerNonSkinMask > 1e-4f)
        {
            float2 matCapUV = VividToonComputeMatCapUV(N);
            directSpec += SAMPLE_TEXTURE2D(_BodySheerMatCapMap, sampler_BodySheerMatCapMap, matCapUV).rgb
                * (_BodySheerMatCapIntensity * bodySheerNonSkinMask) * clampedMainLCol;
        }
    #endif
#endif

    VividToonSurfaceData s = VividCreateDefaultToonSurfaceData();
    s.baseColor = albedo;
    s.normalWS = N;
    s.diffuseNormalWS = faceDiffuseNormalWS;
    s.viewDirWS = V;
    s.positionWS = input.positionWS;
    s.screenUV = screenUV;
    s.pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
    s.linearEyeZ = linearEyeZ;
    s.metallic = skinMetallic;
    s.occlusion = rmoAO * saturate(skinMask.b) * lerp(0.65f, 1.0f, input.color.b);
    s.gtaoWeight = _GTAOWeight;
    s.lumenGiWeight = _LumenGIWeight;
    s.ambientShDcLock = saturate(_AmbientShDcLock);
    s.useRampAtlas = _UseRampAtlas;
    s.rampRowUV = _RampRowIndex;
    s.rampOffset = _RampOffset + (rmoAO - 1.0f) * 0.18f + (skinMask.b - 1.0f) * 0.20f + (input.color.b - 1.0f) * 0.20f;
    s.customMainShadow = customMainShadow;
    s.customShadowTint = _BangShadowTint.rgb;
    s.customShadowTintWeight = bangShadowTintWeight;
    s.directSpecular = directSpec;
    s.rimColor = _RimColor.rgb;
    s.rimWidthPx = _RimWidthPx;
    s.rimDepthThreshold = _RimDepthThreshold;
    s.rimDistanceFalloff = _RimDistanceFalloff;
    s.rimLightDirMask = _RimLightDirMask;
    s.fresnelRimPower = _FresnelRimPower;
    s.fresnelRimWeight = _FresnelRimWeight;
    s.emission = 0.0f.xxx;
    s.fogWeight = _FogWeight;

#if defined(_TOONSKINMODE_STOCKING)
    float bodyNdotVSil = saturate(dot(geomN, V));
    float bodyStockingHighD = saturate((_BodySheerDenier - 0.50f) * 2.0f);
    float stockingEdgeIblMask = smoothstep(0.08f, 0.45f, bodyNdotVSil);
    // Suppress Schlick EnvBRDF grazing Fresnel rise on dark high-D velvet tights (strictly untouched at highD == 0).
    float stockingEnvScale = lerp(0.12f, 0.65f, stockingEdgeIblMask) * lerp(1.0f, bodyNdotVSil * bodyNdotVSil, bodyStockingHighD);
    s.shadowTint = lerp(_ShadowTint.rgb, _BodySheerShadowTint.rgb, bodyStockingMask);
    s.perceptualRoughness = bodyStockingRoughness;
    s.celDiffuseBlend = lerp(_CelDiffuseBlend, _CelDiffuseBlend * 0.25f, bodyStockingMask);
    s.pbrDiffuseWrap = lerp(_PbrDiffuseWrap * lerp(0.35f, 1.0f, rmoAlphaMask), 0.34f, bodyStockingMask);
    s.pbrSpecularIntensity = lerp(_PbrSpecularIntensity, _PbrSpecularIntensity * 0.15f, bodyStockingMask);
    s.specularStylize = lerp(_SpecularStylize, 0.05f, bodyStockingMask);
    s.envSpecIntensity = lerp(_EnvSpecIntensity, _EnvSpecIntensity * stockingEnvScale, bodyStockingMask);
    s.indirectChromaPreserve = lerp(_IndirectChromaPreserve, 0.42f, bodyStockingMask);
    s.rampSoftness = lerp(_RampSoftness, max(_RampSoftness, 0.28f), bodyStockingMask);
    s.envShadowWeight = lerp(_EnvShadowWeight, max(_EnvShadowWeight, 0.45f), bodyStockingMask);
    s.directSpecShadowWeight = lerp(0.0f, 0.65f, bodyStockingMask);
    s.rimIntensity = _RimIntensity * lerp(1.0f, saturate(_BodySheerRimScale), bodyStockingMask);
    s.minAmbientFloor = lerp(_MinAmbientFloor, _MinAmbientFloor * 0.28f, bodyStockingMask);
    s.ambientWeight = lerp(_AmbientWeight, _AmbientWeight * 0.84f, bodyStockingMask);
#else
    s.shadowTint = _ShadowTint.rgb;
    s.perceptualRoughness = skinRoughness;
    s.celDiffuseBlend = _CelDiffuseBlend;
    s.pbrDiffuseWrap = _PbrDiffuseWrap * lerp(0.35f, 1.0f, rmoAlphaMask);
    #if !defined(_TOONSKINMODE_BODY)
        // Keep anime face skin smooth and luminous with gentle pearlescent response.
        s.pbrSpecularIntensity = _PbrSpecularIntensity * 0.55f;
    #else
        s.pbrSpecularIntensity = _PbrSpecularIntensity;
    #endif
    s.specularStylize = _SpecularStylize;
    s.envSpecIntensity = _EnvSpecIntensity;
    s.indirectChromaPreserve = _IndirectChromaPreserve;
    s.rampSoftness = _RampSoftness;
    s.envShadowWeight = _EnvShadowWeight;
    s.dirShadowLightOffset = _DirShadowLightOffset;
    s.rimIntensity = _RimIntensity * skinMask.a;
    s.minAmbientFloor = _MinAmbientFloor;
    s.ambientWeight = _AmbientWeight;
#endif

    float3 finalColor = VividToonEvaluateLighting(s, TEXTURE2D_ARGS(_RampAtlas, sampler_RampAtlas));
    return float4(finalColor, 1.0f);
}

#endif // VIVIDRP_TOON_SKIN_FORWARD_INCLUDED
