#ifndef VIVIDRP_TOON_HAIR_CORE_INCLUDED
#define VIVIDRP_TOON_HAIR_CORE_INCLUDED

// Shared forward shading core for both ToonBang.shader (front bangs) and ToonHair.shader (general/back hair).
// Both shaders use identical CBUFFER & texture declarations so bang and back hair stay 100% look-matched
// while differing only in VividToonBangDepth pass participation and Stencil Ref (192 vs 128).
//
// GFL2-style PBR + Stylized Cel-Hybrid Hair Architecture:
//   1. Dual-Track Normal Decoupling: sphere-blended smooth normal for clean anime diffuse volume,
//      full geometric + micro normal for anisotropic specular & metallic hair ornaments.
//   2. Flow-Robust Strand Tangents: UV Bitangent, UV Tangent, or HeadUp-Projected tangent flow
//      (works seamlessly even on fragmented/non-straightened hair UVs).
//   3. Silk Dual-Lobe Anisotropy with Combed High-Frequency Fiber Breakup: combines soft continuous
//      silk sheen + crisp strand-carved core glints + rich hair-tinted TRT secondary scattering,
//      strictly suppressed inside lock grooves and cast/contact shadows.
//   4. 4-Tap Screen-Space Hair Lock Contact Shadows + High-Chroma Strand Crevice Lines.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonSurfaceInk.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

struct VividToonHairAttributes
{
    float3 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float4 tangentOS  : TANGENT;
    float2 uv0        : TEXCOORD0;
    float2 uv1        : TEXCOORD1; // Optional dedicated Angel-Ring Spec Map / Bang Mask UV1
#if defined(_TOON_SURFACE_INK)
    float3 positionOld : TEXCOORD4; // Previous skinned position when supplied by Unity
    float4 ink        : TEXCOORD5;
    float3 inkCurve   : TEXCOORD6;
#endif
    float4 color      : COLOR;     // R: Outline width, G: Outline Z-offset, B: Hair AO, A: Tip blend weight
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct VividToonHairVaryings
{
    float4 positionCS : SV_POSITION;
    float3 positionWS : TEXCOORD0;
    float3 normalWS   : TEXCOORD1;
    float4 tangentWS  : TEXCOORD2;
    float4 uv01       : TEXCOORD3; // xy = UV0 (Base/Mask/RMO/Bump), zw = UV1 (GFL2 HairSpecMap)
#if defined(_TOON_SURFACE_INK)
    float4 ink        : TEXCOORD7;
    float4 inkCurve   : TEXCOORD8; // xyz: curve fit, w: slow rigid motion under upscaling
    float4 inkMotion  : TEXCOORD9; // xy: lead in render pixels, z: tent weight, w: inverse tent radius
#endif
    float4 color      : TEXCOORD4;
    float3 positionOS : TEXCOORD5;
#if defined(VIVID_BANG_MASK_UV1)
    float2 hairMaskUV : TEXCOORD6;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

#if defined(_TOON_SURFACE_INK)
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"

float4 VividToonHairInkMotion(VividToonHairAttributes input, float3 positionWS, float effDist,
    out float slide)
{
    slide = 0.0f;
    float strength = saturate(_InkMotionStability) * VividToonInkCloseupWeight(effDist);
    if (strength <= 0.0f || !any(_JitterParams.xy != 0.0f) || ForceNoMotionVector())
        return float4(0.0f, 0.0f, 0.0f, 1.0f);

    // Project the same material point through both poses. Camera and object motion
    // cancel during tracking. Rigid meshes only need the previous object transform.
    float3 prevOS = unity_MotionVectorsParams.x == 1.0f ? input.positionOld : input.positionOS;
    float4 now = mul(_NonJitteredViewProjMatrix, float4(positionWS, 1.0f));
    float4 prev = mul(_PrevViewProjMatrix, float4(TransformPreviousObjectToWorld(prevOS), 1.0f));
    if (min(now.w, prev.w) <= 1e-5f)
        return float4(0.0f, 0.0f, 0.0f, 1.0f);
    float2 velocity = (now.xy / now.w - prev.xy / prev.w) * (0.5f * VividToonGetScreenDimensions());
#if UNITY_UV_STARTS_AT_TOP
    velocity.y = -velocity.y;
#endif
    // Scale the slow-pan lead with the output/render ratio. Attenuate it sooner
    // when upscaling so a swinging tip cannot carry the lead into fast motion.
    float upscale = VividToonInkUpscaleWeight();
    float speedSq = dot(velocity, velocity);
    float fade = saturate(1.0f - lerp(9.0f, 24.0f, upscale) * speedSq);
    float2 offset = velocity * (lerp(2.5f, 3.25f, upscale) * strength * fade * fade);

    // Keep the tent active as the lead falls off. When upscaling, taper its
    // radius instead of switching back to box coverage at every reversal.
    // Ignore tracking round-off below 0.002 render px, reach full weight by 0.045 px.
    float moving = smoothstep(0.000004f, 0.002f, speedSq);
    float leadWeight = smoothstep(0.0f, 1.0f / 32.0f, dot(offset, offset));
    float weight = max(leadWeight, strength * lerp(0.8f * moving, 1.0f, upscale));

    // Widen the footprint again as the slow-motion lead fades on fast swings.
    float fast = smoothstep(0.002f, 0.04f, speedSq);
    float taper = moving * (1.0f - fast);
    float invRadius = lerp(1.0f, lerp(1.0f / 0.84f, 1.0f / 0.75f, taper), upscale);

    // Ramp in speed so the lead stays monotonic during tiny translations.
    // Return to the usual response before sustained motion.
    const float fullLeadSq = 0.0009f; // (0.03 render pixels per frame)^2
    slide = strength * upscale * smoothstep(0.002f, 0.006f, sqrt(speedSq))
                               * (1.0f - smoothstep(fullLeadSq, 0.002f, speedSq));

    // Exclude local deformation, even when a swinging tip reverses direction.
    if (unity_MotionVectorsParams.x == 1.0f)
    {
        float3 deltaWS = mul((float3x3)UNITY_PREV_MATRIX_M, input.positionOS - prevOS);
        float pxPerUnit = 0.5f * VividToonGetScreenDimensions().y * _ProjMatrix[1][1] / now.w;
        float deformSq = dot(deltaWS, deltaWS) * (pxPerUnit * pxPerUnit);
        const float tolerance = 0.000125f; // 1/16 of the tracking dead zone, in render pixels
        slide *= 1.0f - smoothstep(0.0625f, 1.0f, deformSq / (tolerance * tolerance));
    }

    // Reach the usual slow-motion radius before applying the full lead.
    invRadius = lerp(invRadius, 1.0f / 0.75f, slide);
    float leadScale = lerp(0.625f, 1.0f, smoothstep(0.000144f, fullLeadSq, speedSq));
    offset *= lerp(1.0f, leadScale, slide);
    return float4(offset, weight, invRadius);
}
#endif

VividToonHairVaryings VertToonHair(VividToonHairAttributes input)
{
    VividToonHairVaryings o = (VividToonHairVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

    o.positionOS = input.positionOS;
    o.positionWS = TransformObjectToWorld(input.positionOS);
    o.positionCS = TransformWorldToHClip(o.positionWS);
    o.normalWS = TransformObjectToWorldNormal(input.normalOS);
    o.tangentWS = float4(
        TransformObjectToWorldDir(input.tangentOS.xyz),
        input.tangentOS.w * GetOddNegativeScale());
    float2 uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
    o.uv01 = float4(uv0, input.uv1);
#if defined(VIVID_BANG_MASK_UV1)
    // The strand atlas is packed independently from the tiled base maps.
    o.hairMaskUV = _HairMaskUseUV1 > 0.5f ? input.uv1 : uv0;
#endif
#if defined(_TOON_SURFACE_INK)
    float effDist;
    o.ink = VividToonPrepareInk(input.ink, o.positionCS.w, effDist);
    o.inkCurve.xyz = _InkCurveFit > 0.5f ? input.inkCurve : 0.0f;
    o.inkMotion = VividToonHairInkMotion(input, o.positionWS, effDist, o.inkCurve.w);
#endif
    o.color = input.color;
    return o;
}

float VividToonHairKajiyaKayLobe(float3 strandTangentWS, float3 normalWS, float3 halfVecWS, float shift, float exponent)
{
    float3 shiftedT = SafeNormalize(strandTangentWS + normalWS * shift);
    float tDotH = dot(shiftedT, halfVecWS);
    float sinTH = sqrt(max(1.0f - tDotH * tDotH, 0.0f));
    return pow(sinTH, max(exponent, 4.0f));
}

// 4-tap screen-space short-range contact shadow using pre-outline _OpaqueDepthTexture.
// Captures crisp lock-over-lock bang/curl self-shadowing with zero extra passes.
float VividToonEvaluateHairContactShadow(
    float2 screenUV,
    float3 geomNormalWS,
    float linearEyeZ,
    float3 mainLightDirWS,
    float reachMeters,
    float strength)
{
    if (_ToonHasOpaqueDepth == 0u || strength <= 1e-4f || reachMeters <= 1e-4f)
        return 1.0f;

    float lightFade = smoothstep(-0.08f, 0.22f, dot(geomNormalWS, mainLightDirWS));
    if (lightFade <= 1e-4f)
        return 1.0f;

    float3 lightVS = SafeNormalize(TransformWorldToViewDir(mainLightDirWS, true));
    float2 screenDir = VividToonViewDirXYToScreenOffsetDir(lightVS.xy);
    if (dot(screenDir, screenDir) <= 1e-5f)
        return 1.0f;

    float projX = abs(UNITY_MATRIX_P[0][0]);
    float projY = abs(UNITY_MATRIX_P[1][1]);
    float invZ = rcp(max(linearEyeZ, 0.15f));
    float2 maxOffsetUV = float2(
        screenDir.x * reachMeters * projX * 0.5f * invZ,
        screenDir.y * reachMeters * projY * 0.5f * invZ);

    float2 screenDims = VividToonGetScreenDimensions();
    float pxLen = length(maxOffsetUV * screenDims);
    if (pxLen < 0.75f)
        return 1.0f;

    float clampedPxLen = clamp(pxLen, 1.5f, 18.0f);
    float scale = clampedPxLen * rcp(pxLen);
    maxOffsetUV *= scale;
    float effectiveReach = reachMeters * scale;

    float depthBias = max(0.0028f, linearEyeZ * 0.0022f);
    float maxThickness = max(effectiveReach * 1.9f, 0.045f);

    float occlusion = 0.0f;
    [unroll]
    for (int i = 1; i <= 4; i++)
    {
        float t = (float)i * 0.25f;
        float2 tapUV = screenUV + maxOffsetUV * t;
        if (tapUV.x <= 0.001f || tapUV.x >= 0.999f || tapUV.y <= 0.001f || tapUV.y >= 0.999f)
            break;

        float sampleLinearZ = VividToonSampleOpaqueLinearEyeDepth(tapUV);
        float rayLinearZ = linearEyeZ - lightVS.z * (effectiveReach * t);
        float deltaZ = rayLinearZ - sampleLinearZ;

        float hitNear = smoothstep(depthBias, depthBias * 2.5f, deltaZ);
        float hitFar = 1.0f - smoothstep(maxThickness * 0.55f, maxThickness, deltaZ);
        float tapWeight = lerp(1.0f, 0.65f, t);
        occlusion = max(occlusion, hitNear * hitFar * tapWeight);
    }

    return 1.0f - saturate(occlusion) * saturate(strength) * lightFade;
}

float4 FragToonHair(VividToonHairVaryings input, FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    VividToonSetupPerObject();

    float2 uv0 = input.uv01.xy;
    float2 uv1 = input.uv01.zw;

    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv0) * _BaseColor;
#if defined(_ALPHATEST_ON)
    clip(baseSample.a - _Cutoff);
#else
    if (_AlphaClip > 0.5f)
        clip(baseSample.a - _Cutoff);
#endif

    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);
    float3 geomN = SafeNormalize(input.normalWS) * faceSign;
    float3 geomT = SafeNormalize(input.tangentWS.xyz);
    float3 geomB = SafeNormalize(cross(geomN, geomT) * input.tangentWS.w);

    float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv0), _BumpScale);
    float3 N = SafeNormalize(geomT * normalTS.x + geomB * normalTS.y + geomN * normalTS.z);
    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));

    // Hair mask: R = Specular/AngelRing shift noise, G = Strand AO, B = AngelRing vertical mask, A = Tip softness mask
    float2 maskUV = uv0;
#if defined(VIVID_BANG_MASK_UV1)
    maskUV = input.hairMaskUV;
#endif
    float4 hairMask = SAMPLE_TEXTURE2D(_HairMaskMap, sampler_HairMaskMap, maskUV);

    // Optional hair tip tinting (blends forehead/skin warmth into bang tips or gradient color into long hair tips)
    float tipFactor = saturate(hairMask.a * _HairTipTintStrength * input.color.a);
    float3 albedo = lerp(saturate(baseSample.rgb), _HairTipTintColor.rgb, tipFactor);

    // Unpack RMO early so hairclip metallic ornaments & strand AO inform both diffuse normal decoupling and specular.
    float hairRoughness = clamp(_Roughness, 0.12f, 0.90f);
    float hairMetallic = 0.0f;
    float rmoAO = 1.0f;
#if defined(_RMOMAP)
    float4 rmoSample = SAMPLE_TEXTURE2D(_RMOMap, sampler_RMOMap, uv0);
    VividToonRMOData rmo = VividToonUnpackRMO(
        rmoSample,
        _RoughnessRemapMin, _RoughnessRemapMax,
        _MetallicRemapMin, _MetallicRemapMax,
        _AORemapMin, _AORemapMax);
    hairRoughness = rmo.perceptualRoughness;
    hairMetallic = rmo.metallic;
    rmoAO = rmo.occlusion;
    // rmo.reservedAlpha is intentionally reserved for future channel expansion.
#endif

    // 1. Dual-Track Spherical Diffuse Normal: smooth broad anime form for hair diffuse,
    //    while keeping full geometric + micro normal on specular and metallic hairclips.
    float3 relOS = input.positionOS - _HairSphereCenterOS.xyz;
    float relLenSq = dot(relOS, relOS);
    float3 sphereNWS = relLenSq > 1e-6f
        ? SafeNormalize(TransformObjectToWorldNormal(relOS * rsqrt(relLenSq)))
        : geomN;
    if (dot(sphereNWS, geomN) < -0.15f)
        sphereNWS = geomN;

    float sphereBlend = saturate(_HairSphereNormalBlend) * (1.0f - saturate(hairMetallic * 2.0f));
    float3 diffuseN = SafeNormalize(lerp(geomN, sphereNWS, sphereBlend));
    float3 effectiveDiffuseN = SafeNormalize(lerp(diffuseN, N, saturate(hairMetallic * 2.0f)));

    // 2. High-Chroma Strand Crevice Lines (deep lock valleys from vertex AO + mask AO + geometric concavity)
    float combinedStrandAO = saturate(rmoAO * hairMask.g * input.color.b);
    float geomConcavity = smoothstep(0.18f, 0.68f, 1.0f - saturate(dot(geomN, diffuseN)));
    float cavityMetric = saturate((1.0f - combinedStrandAO) * 0.78f + geomConcavity * 0.35f * saturate(_HairSphereNormalBlend + 0.35f));
    float creviceMask = smoothstep(_HairCreviceThreshold, _HairCreviceThreshold + 0.32f, cavityMetric)
        * saturate(_HairCreviceStrength)
        * (1.0f - saturate(hairMetallic * 2.0f));
    albedo = lerp(albedo, albedo * _HairCreviceColor.rgb, creviceMask);

    // 3. Main Light + Flow-Robust Tangent + GFL2 Silk Dual-Lobe Specular with Combed Fiber Breakup
    float3 mainL, mainLCol;
    float unusedShadow;
    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadow);
    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);

    float3 headFwdWS, headRightWS, headUpWS;
    VividToonGetHeadBasisWS(headFwdWS, headRightWS, headUpWS);

    // Strand direction: 0 = UV_Y Bitangent, 1 = UV_X Tangent, 2 = HeadUp projected onto surface tangent plane.
    float3 projUp = headUpWS - N * dot(headUpWS, N);
    float projUpLenSq = dot(projUp, projUp);
    float3 headStrandDir = projUpLenSq > 1e-5f ? projUp * rsqrt(projUpLenSq) : geomB;
    float3 strandDir = (_HairStrandAxis > 1.5f)
        ? headStrandDir
        : ((_HairStrandAxis > 0.5f) ? geomT : geomB);

    // Seamless periodic multi-octave combed strand signal (0 UV seam around full 360 deg head in HeadUp mode).
    float strandAngle;
    float strandHeightPhase;
    if (_HairStrandAxis > 1.5f)
    {
        strandAngle = atan2(relOS.x, relOS.z);
        strandHeightPhase = relOS.y * 12.0f;
    }
    else
    {
        float acrossCoord = (_HairStrandAxis > 0.5f) ? uv0.y : uv0.x;
        float alongCoord = (_HairStrandAxis > 0.5f) ? uv0.x : uv0.y;
        strandAngle = acrossCoord * (2.0f * PI);
        strandHeightPhase = alongCoord * 6.0f;
    }

    // Quantize integer harmonics so sin/cos wrap with C-infinity continuity across phi = +/-PI
    float fLock = max(round(_HairStrandFreq * 0.45f), 4.0f);
    float fLock2 = max(round(_HairStrandFreq * 0.78f), 7.0f);
    float fFine1 = max(round(_HairStrandFreq * 2.15f), 16.0f);
    float fFine2 = max(round(_HairStrandFreq * 3.65f), 28.0f);

    float lockWave = sin(strandAngle * fLock + 0.65f * cos(strandAngle * 11.0f)) * 0.56f
        + cos(strandAngle * fLock2 - 1.15f) * 0.44f;
    float fineFibers = sin(strandAngle * fFine1 + lockWave * 1.35f + strandHeightPhase * 0.35f) * 0.58f
        + sin(strandAngle * fFine2 + 2.05f - strandHeightPhase * 0.22f) * 0.42f;

    // Combine authored HairMask.r shift with combed strand harmonics
    float proceduralShift = (lockWave * 0.48f + fineFibers * 0.32f) * _HairShiftNoiseScale;
    float shiftJitter = (hairMask.r - 0.5f) * _HairShiftNoiseScale + proceduralShift;

    // High-frequency vertical fiber carve breaks broad bands into silky individual combed hair threads
    float fiberSignal = saturate(fineFibers * 0.5f + 0.5f);
    float lockSignal = saturate(lockWave * 0.5f + 0.5f);
    float carvedFibers = smoothstep(0.20f, 0.78f, fiberSignal * 0.72f + lockSignal * 0.28f);
    float strandBreakup = lerp(1.0f, carvedFibers, saturate(_HairStrandCarve));

    // Groove & light-side gating prevents highlights from bleeding across crevices or backlit undersides
    float grooveSpecMask = smoothstep(0.22f, 0.72f, combinedStrandAO) * (1.0f - creviceMask * 0.85f);
    float lightSideGate = smoothstep(-0.14f, 0.42f, dot(effectiveDiffuseN, mainL));

    // Use a gentle blend of geometric & smooth normal in Kajiya-Kay so the band arcs cleanly without lumpy breaks
    float3 specN = SafeNormalize(lerp(N, diffuseN, sphereBlend * 0.45f));
    float3 H = SafeNormalize(mainL + V);

    float primaryLobe = VividToonHairKajiyaKayLobe(
        strandDir, specN, H, _HairPrimaryShift + shiftJitter, _HairPrimaryPower);
    float secondaryLobe = VividToonHairKajiyaKayLobe(
        strandDir, specN, H, _HairSecondaryShift + shiftJitter * 1.35f, _HairSecondaryPower);

    float primaryStep = smoothstep(
        _HairSpecThreshold - _HairSpecSoftness,
        _HairSpecThreshold + _HairSpecSoftness,
        primaryLobe);
    float secondaryStep = smoothstep(
        _HairSpecThreshold * 0.72f - _HairSpecSoftness * 1.45f,
        _HairSpecThreshold * 0.72f + _HairSpecSoftness * 1.45f,
        secondaryLobe);

    // Hybrid silk response: blends smooth continuous physical silk sheen with crisp carved anime core threads
    float silkBlend = saturate(_HairSilkSheenWeight);
    float primaryShape = lerp(primaryStep, primaryLobe * 0.38f + primaryStep * 0.75f, silkBlend) * strandBreakup;
    float secondaryShape = lerp(secondaryStep, secondaryLobe * 0.65f + secondaryStep * 0.35f, silkBlend)
        * lerp(0.50f, 1.0f, strandBreakup);

    // Harmonize highlight chroma with hair albedo so silk specular feels luminous rather than chalky white
    float3 silkPrimaryTint = lerp(_HairSpecularColor.rgb, _HairSpecularColor.rgb * saturate(albedo * 1.35f + 0.22f), silkBlend * 0.55f);
    float3 trtSecondaryTint = _HairSecondarySpecColor.rgb * lerp(1.0f.xxx, saturate(albedo * albedo * 1.45f + albedo * 0.38f), 0.72f);

    float viewFrontMask = saturate(dot(specN, V) * 1.35f);
    float angelRingMask = hairMask.b * viewFrontMask * lightSideGate * grooveSpecMask;
    float3 primarySpec = silkPrimaryTint * (primaryShape * _HairPrimaryIntensity);
    float3 secondarySpec = trtSecondaryTint * (secondaryShape * _HairSecondaryIntensity);
    float3 directSpec = (primarySpec + secondarySpec) * angelRingMask * clampedMainLCol;

    // 3b. GFL2-faithful UV1 Sliding Angel-Ring Specular Map (_HairSpecMap / hair_spc, PS 6786 / 6290):
    //     1) Vertical pitch & perspective slide: shifts UV1.y by -dot(V, headUpWS) * _HairSpecMapSlideV
    //        (exact GFL2 DXBC line 184: `mad r8.y, -r2.y, cb2[16].w, r0.w`), so raising the camera
    //        lifts the highlight toward the crown and lowering the camera drops it toward the tips,
    //        while per-pixel V creates a natural 3D perspective arc up close.
    //     2) Horizontal orbit spotlight sweep: evaluates saturate(dot(V, crownN))^power on a
    //        cylindrical-dome crown normal (matching GFL2's sphericalized hair vertex normals even on
    //        raw-normal imported meshes), sweeping the highlight smoothly across camera-facing locks
    //        without shifting UV1.x across hand-painted strand notches.
    //     3) Shadow-side energy retention: preserves GFL2's (0.9 * d + 0.1) subtle sheen on shadowed locks.
    if (_HairSpecMapIntensity > 1e-4f)
    {
        float2 specMapBaseUV = (_HairSpecMapUseUV1 > 0.5f) ? uv1 : uv0;
        float vUp = dot(V, headUpWS);
        float vRight = dot(V, headRightWS);
        float2 specMapUV = saturate(specMapBaseUV + float2(
            vRight * _HairSpecMapSlideU,
            _HairSpecMapOffsetV - vUp * _HairSpecMapSlideV));
        float3 specMapRaw = SAMPLE_TEXTURE2D(_HairSpecMap, sampler_HairSpecMap, specMapUV).rgb;
        float specMapLum = dot(specMapRaw, float3(0.2126f, 0.7152f, 0.0722f));
        float3 specMapColored = lerp(specMapLum.xxx, specMapRaw, saturate(_HairSpecMapColorPreserve)) * _HairSpecularColor.rgb;

        // Cylindrical-dome crown normal around _HairSphereCenterOS: dome above head center,
        // gentle vertical damping below center so hanging bangs & long back hair keep outward
        // cylindrical normals for clean 360-degree horizontal NdotV spotlight tracking.
        // Smooth hemisphere gate prevents hard snaps on thin lock bevels or uncalibrated sphere centers.
        float3 crownRelOS = float3(relOS.x, relOS.y >= 0.0f ? relOS.y : relOS.y * 0.25f, relOS.z);
        float crownLenSq = dot(crownRelOS, crownRelOS);
        float3 crownNWS = crownLenSq > 1e-6f
            ? SafeNormalize(TransformObjectToWorldNormal(crownRelOS * rsqrt(crownLenSq)))
            : specN;
        float crownAlignGate = smoothstep(0.05f, 0.45f, dot(crownNWS, geomN));

        float3 specMapCrownN = SafeNormalize(lerp(specN, crownNWS, saturate(_HairSpecMapSphereNormalBlend) * crownAlignGate));
        float specMapNdotV = pow(saturate(dot(specMapCrownN, V)), max(_HairSpecMapViewPower, 0.5f));
        float specMapLightMod = lerp(0.10f, 1.0f, lightSideGate);
        float specMapGate = specMapNdotV * specMapLightMod * (1.0f - creviceMask * 0.65f);
        directSpec += specMapColored * (_HairSpecMapIntensity * specMapGate) * clampedMainLCol;
    }

    // 3c. Optional Hair Studio MatCap (e.g. GFL2 hair-a.bmp warm-crown / cool-underside silk bounce)
    if (_HairMatCapIntensity > 1e-4f)
    {
        float3 hairNormalVS = TransformWorldToViewDir(specN, true);
        float2 hairMatCapUV = clamp(hairNormalVS.xy * 0.48f + 0.5f, 0.01f.xx, 0.99f.xx);
        float3 hairMatCap = SAMPLE_TEXTURE2D(_HairMatCapMap, sampler_HairMatCapMap, hairMatCapUV).rgb;
        float3 hairMatCapTinted = lerp(hairMatCap, hairMatCap * saturate(albedo * 1.25f + 0.18f), saturate(_HairMatCapTintBlend));
        float3 matCapLightScale = max(clampedMainLCol * 0.75f, 0.35f.xxx);
        directSpec += hairMatCapTinted * (_HairMatCapIntensity * lerp(0.45f, 1.0f, combinedStrandAO)) * matCapLightScale;
    }

    // Dampen hair Angel Ring on metallic hairclips/ornaments so GGX + Sky IBL shine cleanly on metal parts.
    directSpec *= (1.0f - hairMetallic);

    // 4. Screen-Space 4-Tap Hair Lock Contact Shadow
    float2 screenUV = VividToonComputeScreenUV(input.positionCS.xy);
    float linearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
    float hairContactShadow = VividToonEvaluateHairContactShadow(
        screenUV,
        geomN,
        linearEyeZ,
        mainL,
        _HairContactShadowLength,
        _HairContactShadowStrength * (1.0f - hairMetallic));

    VividToonSurfaceData s = VividCreateDefaultToonSurfaceData();
    s.baseColor = albedo;
    s.shadowTint = _ShadowTint.rgb;
    s.normalWS = effectiveDiffuseN;
    s.envNormalWS = N;
    s.viewDirWS = V;
    s.positionWS = input.positionWS;
    s.screenUV = screenUV;
    s.pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
    s.linearEyeZ = linearEyeZ;
    s.metallic = hairMetallic;
    s.perceptualRoughness = hairRoughness;
    s.occlusion = rmoAO * lerp(0.55f, 1.0f, hairMask.g) * lerp(0.55f, 1.0f, input.color.b);
    s.celDiffuseBlend = _CelDiffuseBlend;
    s.pbrDiffuseWrap = _PbrDiffuseWrap;
    s.pbrSpecularIntensity = lerp(_PbrSpecularIntensity, max(_PbrSpecularIntensity, 0.95f), hairMetallic);
    s.specularStylize = _SpecularStylize;
    s.envSpecIntensity = lerp(_EnvSpecIntensity, max(_EnvSpecIntensity, 0.95f), hairMetallic);
    s.gtaoWeight = _GTAOWeight;
    s.lumenGiWeight = _LumenGIWeight;
    s.indirectChromaPreserve = _IndirectChromaPreserve;
    s.ambientShDcLock = saturate(_AmbientShDcLock);
    s.useRampAtlas = _UseRampAtlas;
    s.rampRowUV = _RampRowIndex;
    s.rampOffset = _RampOffset + (rmoAO - 1.0f) * 0.20f + (hairMask.g - 0.5f) * 0.35f + (input.color.b - 1.0f) * 0.28f;
    s.rampSoftness = _RampSoftness;
    s.envShadowWeight = _EnvShadowWeight;
    s.dirShadowLightOffset = _DirShadowLightOffset;
    s.contactShadow = hairContactShadow;
    s.directSpecular = directSpec;
    s.directSpecShadowWeight = _HairSpecShadowSuppress;
    s.rimColor = _RimColor.rgb;
    s.rimWidthPx = _RimWidthPx;
    s.rimDepthThreshold = _RimDepthThreshold;
    s.rimDistanceFalloff = _RimDistanceFalloff;
    s.rimIntensity = _RimIntensity;
    s.rimLightDirMask = _RimLightDirMask;
    s.fresnelRimPower = _FresnelRimPower;
    s.fresnelRimWeight = _FresnelRimWeight;
    s.emission = 0.0f.xxx;
    s.minAmbientFloor = _MinAmbientFloor;
    s.ambientWeight = _AmbientWeight;
    s.fogWeight = _FogWeight;

#if defined(_TOON_SURFACE_INK)
    // For a quadratic f, interpolating f(u) alone gives a chord. The covariance
    // of u and f'(u) cancels that chord error before the pixel derivatives.
    float3 curve = input.inkCurve.xyz;
    float4 ink = input.ink;
    ink.y += 0.5f * (curve.z - curve.x * curve.y);
    s.surfaceInk = VividToonEvaluateInk(ink, input.color.r, input.inkMotion, input.inkCurve.w);
#endif
#if defined(VIVID_TOON_SURFACE_INK_DEBUG)
    #if defined(_TOON_SURFACE_INK)
        return float4(0.0f, s.surfaceInk.a, 0.0f, 0.0f);
    #else
        return 0.0f;
    #endif
#else
    float3 finalColor = VividToonEvaluateLighting(s, TEXTURE2D_ARGS(_RampAtlas, sampler_RampAtlas));
    return float4(finalColor, 1.0f);
#endif
}

#endif // VIVIDRP_TOON_HAIR_CORE_INCLUDED
