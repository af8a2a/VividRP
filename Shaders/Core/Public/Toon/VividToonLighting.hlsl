#ifndef VIVIDRP_TOON_LIGHTING_INCLUDED
#define VIVIDRP_TOON_LIGHTING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/BakedGI.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/PunctualLightCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividAreaLightCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightFetch.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSkyLighting.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividProbeVolume.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"

// Unified VSM One-Pass Local Light Shadow Mask (4-bit x 32 lights/pixel, bound by ToonCharacterForwardPass).
Texture2D<uint4> _VSMLocalShadowMaskBits;
StructuredBuffer<uint> _VSMPrunedLightOffsetCount;
StructuredBuffer<uint> _VSMPrunedLightIndices;
uint _VSMLocalShadowMaskEnabled;

struct VividToonSurfaceData
{
#if defined(_TOON_SURFACE_INK)
    float4 surfaceInk;
#endif
    float3 baseColor;
    float3 shadowTint;          // Shadow color tint (multiplied with baseColor in shadow zone)
    float3 normalWS;
    float3 viewDirWS;
    float3 positionWS;
    float2 screenUV;
    uint2  pixelCoord;
    float  linearEyeZ;

    // Stylized PBR core material parameters (energy-conserving)
    float  metallic;                // [0..1]: splits diffuseAlbedo = baseColor*(1-m) and F0 = lerp(0.04, baseColor, m)
    float  perceptualRoughness;     // [0.06..0.98]: drives GGX direct specular & Sky/Probe IBL mip selection
    float  occlusion;               // [0..1]: intrinsic material / vertex AO
    float  celDiffuseBlend;         // 0 = smooth wrapped PBR diffuse (tinted), 1 = crisp Cel Ramp
    float  pbrDiffuseWrap;          // [0..1]: wrap factor for smooth anime form curvature in PBR diffuse
    float  pbrSpecularIntensity;    // > 0 enables built-in Cook-Torrance Stylized GGX direct specular
    float  specularStylize;         // 0 = smooth physical GGX, 1 = focused stylized anime specular
    float  specularAnisotropy;      // [-0.9..0.9]: 0 = isotropic GGX; >0 stretches along bitangentWS, <0 along tangentWS
    float3 specularTint;            // Direct GGX specular color tint (default 1.0 = neutral)
    float3 tangentWS;               // Optional world tangent for anisotropic GGX (0 -> isotropic fallback)
    float3 bitangentWS;             // Optional world bitangent for anisotropic GGX (0 -> isotropic fallback)
    float3 sheenColor;              // Fabric / stocking micro-fuzz tint (Charlie sheen)
    float  sheenWeight;             // > 0 enables Charlie fabric sheen lobe
    float  envSpecIntensity;        // Sky IBL + Clustered ReflectionProbe specular intensity
    float  gtaoWeight;              // Per-part GTAO strength (Face~0.05, Body~0.35, Hair~0.45, Cloth/Metal~0.75)
    float  lumenGiWeight;           // Per-part Lumen real-time indirect diffuse GI weight
    float  indirectChromaPreserve;  // Preserves anime palette saturation in real-time GI/Sky ambient
    float  ambientShDcLock;         // [0..1]: Hue-preserving SH luminance lock to isotropic DC (eliminates dark ground-hemisphere spots on double-sided cards)
    float  litGrazingIblIntensity;  // >= 0: Stylized lit-side directional grazing IBL rim (fur/hair cards)
    float  alphaSpecPreserve;       // [0..1]: Premultiplied-diffuse transparent specular retention for soft-alpha tips
    float  alphaCoverage;           // (0..1]: Effective output alpha of current pass (1.0 in opaque Core)
    float3 envNormalWS;             // Optional dedicated reflection normal (e.g. convex eye cornea); 0 -> normalWS
    float3 diffuseNormalWS;         // Optional smoothed diffuse normal (e.g. anime face ellipsoid proxy); 0 -> normalWS

    // Stylized Ramp & Shadow controls
    float  useRampAtlas;            // > 0.5 samples rampAtlas; <= 0.5 uses analytic smoothstep ramp
    float  rampRowUV;               // V coordinate in rampAtlas [0..1]
    float  rampOffset;              // Shifts terminator / intrinsic AO bias
    float  rampSoftness;            // Width of the terminator transition when analytic or blending
    float  customMainShadow;        // >= 0 overrides main light lit factor (e.g. min(FaceSDF, BangShadow)); < 0 uses NdotL
    float3 customShadowTint;        // Optional secondary tint (e.g. BangShadow color) blended by customShadowTintWeight
    float  customShadowTintWeight;
    float  envShadowWeight;         // Weight of _DirectionalShadowTexture on this material
    float  dirShadowLightOffset;    // >= 0: GFL2-style world-space offset (m) along mainLightDirWS for directional VSM (skips near hat/hair self-shadows)

    // Custom specular / Rim / Emission
    float3 directSpecular;          // Additional bespoke specular response (Hair AngelRing / Eye Caustic / MatCap)
    float  directSpecShadowWeight;  // [0..1]: how strongly cast/contact shadows & AO^2 suppress directSpecular (0 = legacy)
    float  contactShadow;           // [0..1]: short-range screen-space contact shadow visibility (1 = unoccluded)
    float3 rimColor;
    float  rimWidthPx;
    float  rimDepthThreshold;
    float  rimDistanceFalloff;
    float  rimIntensity;
    float  rimLightDirMask;         // 0 = omnidirectional, >0 = lit side, <0 = backlit side
    float  fresnelRimPower;
    float  fresnelRimWeight;

    float3 emission;
    float  minAmbientFloor;
    float  ambientWeight;
    float  fogWeight;
};

VividToonSurfaceData VividCreateDefaultToonSurfaceData()
{
    VividToonSurfaceData s = (VividToonSurfaceData)0;
    s.baseColor = 1.0f.xxx;
    s.shadowTint = float3(0.62f, 0.56f, 0.66f);
    s.normalWS = float3(0.0f, 1.0f, 0.0f);
    s.viewDirWS = float3(0.0f, 0.0f, 1.0f);
    s.metallic = 0.0f;
    s.perceptualRoughness = 0.55f;
    s.occlusion = 1.0f;
    s.celDiffuseBlend = 0.55f;
    s.pbrDiffuseWrap = 0.35f;
    s.pbrSpecularIntensity = 0.0f;
    s.specularStylize = 0.35f;
    s.specularAnisotropy = 0.0f;
    s.specularTint = 1.0f.xxx;
    s.tangentWS = 0.0f.xxx;
    s.bitangentWS = 0.0f.xxx;
    s.sheenColor = 1.0f.xxx;
    s.sheenWeight = 0.0f;
    s.envSpecIntensity = 0.35f;
    s.gtaoWeight = 0.45f;
    s.lumenGiWeight = 0.85f;
    s.indirectChromaPreserve = 0.65f;
    s.ambientShDcLock = 0.0f;
    s.litGrazingIblIntensity = 0.0f;
    s.alphaSpecPreserve = 0.0f;
    s.alphaCoverage = 1.0f;
    s.envNormalWS = 0.0f.xxx;
    s.diffuseNormalWS = 0.0f.xxx;
    s.useRampAtlas = 0.0f;
    s.rampRowUV = 0.5f;
    s.rampOffset = 0.0f;
    s.rampSoftness = 0.06f;
    s.customMainShadow = -1.0f;
    s.customShadowTint = float3(0.62f, 0.56f, 0.66f);
    s.customShadowTintWeight = 0.0f;
    s.envShadowWeight = 1.0f;
    s.dirShadowLightOffset = 0.0f;
    s.directSpecShadowWeight = 0.0f;
    s.contactShadow = 1.0f;
    s.rimColor = 1.0f.xxx;
    s.rimWidthPx = 2.0f;
    s.rimDepthThreshold = 0.08f;
    s.rimDistanceFalloff = 0.65f;
    s.rimIntensity = 0.0f;
    s.rimLightDirMask = 0.5f;
    s.fresnelRimPower = 4.0f;
    s.fresnelRimWeight = 0.25f;
    s.minAmbientFloor = 0.03f;
    s.ambientWeight = 0.85f;
    s.fogWeight = 1.0f;
    return s;
}

void VividToonGetMainDirectionalLight(out float3 lightDirWS, out float3 lightColor, out float shadowStrength)
{
    lightDirWS = float3(0.35f, 0.80f, 0.48f);
    lightColor = 1.0f.xxx;
    shadowStrength = 1.0f;

    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dl;
    uint di;
    [loop]
    while (dirLights.Next(dl, di))
    {
        if (dirLights.IsMain(di) || di == 0u)
        {
            lightDirWS = SafeNormalize(dl.directionWS);
            lightColor = max(dl.color, 0.0f.xxx);
            shadowStrength = saturate(dl.shadowStrength);
            if (dirLights.IsMain(di))
                break;
        }
    }
}

float3 VividToonSampleRampColor(
    float litFactor,
    float useRampAtlas,
    float rampRowUV,
    float rampSoftness,
    float3 shadowTint,
    TEXTURE2D_PARAM(rampAtlas, sampler_rampAtlas))
{
    if (useRampAtlas > 0.5f)
    {
        float u = clamp(litFactor, 0.005f, 0.995f);
        float v = clamp(rampRowUV, 0.005f, 0.995f);
        float3 rampSample = SAMPLE_TEXTURE2D_LOD(rampAtlas, sampler_rampAtlas, float2(u, v), 0.0f).rgb;
        return lerp(rampSample * shadowTint, rampSample, saturate(litFactor));
    }

    float halfSoft = max(rampSoftness, 0.004f) * 0.5f;
    float toonStep = smoothstep(0.5f - halfSoft, 0.5f + halfSoft, litFactor);
    return lerp(shadowTint, 1.0f.xxx, toonStep);
}

// Karis / UE4 analytic split-sum EnvBRDF (scale, bias) factors for Sky IBL & Reflection Probes.
float2 VividToonEnvBRDFApproxAB(float perceptualRoughness, float ndotv)
{
    const float4 c0 = float4(-1.0f, -0.0275f, -0.572f, 0.022f);
    const float4 c1 = float4( 1.0f,  0.0425f,  1.04f, -0.04f);
    float4 r = perceptualRoughness * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28f * ndotv)) * r.x + r.y;
    return float2(-1.04f, 1.04f) * a004 + r.zw;
}

float3 VividToonEnvBRDFApprox(float3 f0, float perceptualRoughness, float ndotv)
{
    float2 ab = VividToonEnvBRDFApproxAB(perceptualRoughness, ndotv);
    float f90 = saturate(50.0f * f0.g);
    return f0 * ab.x + f90 * ab.y;
}

// Lagarde specular occlusion prevents deep GTAO folds from leaking bright sky reflections.
float VividToonComputeSpecularOcclusion(float ndotv, float ao, float roughness)
{
    return saturate(pow(max(ndotv + ao, 1e-4f), exp2(-16.0f * roughness - 1.0f)) - 1.0f + ao);
}

// Energy-conserving Cook-Torrance GGX direct specular with optional Burley/GFL2 anisotropy & anime stylization.
float3 VividToonEvalStylizedGGX(
    float3 N,
    float3 V,
    float3 L,
    float3 f0,
    float roughness,
    float stylize,
    float3 T = float3(0.0f, 0.0f, 0.0f),
    float3 B = float3(0.0f, 0.0f, 0.0f),
    float anisotropy = 0.0f)
{
    float ndotl = saturate(dot(N, L));
    float ndotv = max(dot(N, V), 1e-4f);
    if (ndotl <= 1e-4f)
        return 0.0f.xxx;

    float3 H = SafeNormalize(L + V);
    float ndoth = saturate(dot(N, H));
    float ldoth = saturate(dot(L, H));

    float D;
    float peakD;
    float aniso = clamp(anisotropy, -0.9f, 0.9f);
    float tLenSq = dot(T, T);
    float bLenSq = dot(B, B);
    if (abs(aniso) > 1e-3f && tLenSq > 0.25f && bLenSq > 0.25f)
    {
        // Orthonormalize T/B around shading normal N so normal-mapped leather/satin creases remain artifact-free.
        float3 tN = T - N * dot(T, N);
        float tNLenSq = dot(tN, tN);
        tN = tNLenSq > 1e-5f ? tN * rsqrt(tNLenSq) : (T * rsqrt(tLenSq));
        float3 bN = SafeNormalize(cross(N, tN));
        if (dot(bN, B) < 0.0f)
            bN = -bN;

        // aniso > 0 widens roughness along bitangent (e.g. vertical boot/leg shaft) while keeping circumferential highlight sleek.
        float at = max(roughness * (1.0f - aniso), 0.015f);
        float ab = max(roughness * (1.0f + aniso), 0.015f);
        float aProd = at * ab;
        float tDotH = dot(tN, H);
        float bDotH = dot(bN, H);
        float3 hScaled = float3(tDotH * ab, bDotH * at, ndoth * aProd);
        float denom = max(dot(hScaled, hScaled), 1e-6f);
        float dRatio = aProd * rcp(denom);
        D = min(dRatio * dRatio * aProd * INV_PI, 2048.0f);
        peakD = min(rcp(PI * max(aProd, 1e-5f)), 2048.0f);
    }
    else
    {
        float a2 = max(roughness * roughness, 1e-4f);
        float dDenom = ndoth * ndoth * (a2 - 1.0f) + 1.0f;
        D = a2 * rcp(PI * max(dDenom * dDenom, 1e-6f));
        peakD = rcp(PI * a2);
    }

    // Optional anime focus shaping: tightens lobe tail cleanly while keeping physical roughness/angle response.
    if (stylize > 1e-4f)
    {
        float normD = saturate(D * rcp(max(peakD, 1e-4f)));
        float shapedD = smoothstep(0.18f, 0.62f, normD) * peakD * 0.72f;
        D = lerp(D, shapedD, saturate(stylize));
    }

    float k = (roughness + 1.0f);
    k = (k * k) * 0.125f;
    float gV = ndotv * rcp(ndotv * (1.0f - k) + k);
    float gL = ndotl * rcp(ndotl * (1.0f - k) + k);
    float vis = (gV * gL) * rcp(max(4.0f * ndotv * ndotl, 1e-4f));

    float3 F = f0 + (1.0f.xxx - f0) * pow(1.0f - ldoth, 5.0f);
    return (D * vis) * F * ndotl;
}

// Charlie micro-fuzz sheen for anime cloth, velvet, and stockings.
float3 VividToonEvalCharlieSheen(
    float3 N,
    float3 V,
    float3 L,
    float3 sheenColor,
    float perceptualRoughness)
{
    float ndotl = saturate(dot(N, L) * 0.65f + 0.35f);
    float ndotv = saturate(dot(N, V));
    float3 H = SafeNormalize(L + V);
    float ndoth = saturate(dot(N, H));

    float sheenRough = clamp(perceptualRoughness, 0.25f, 0.95f);
    float invR = rcp(sheenRough);
    float cos2h = ndoth * ndoth;
    float sin2h = max(1.0f - cos2h, 0.0078125f);
    float D = (2.0f + invR) * pow(sin2h, invR * 0.5f) * (0.5f * INV_PI);
    float grazing = pow(1.0f - ndotv, 2.2f) * 0.65f + 0.35f;
    return sheenColor * (D * grazing * ndotl * 0.28f);
}

// Depth-aware 9-tap bilateral sample of _DirectionalShadowTexture to remove raw VSM/SMRT
// stochastic penumbra stippling while preventing cast-shadow bleed across depth silhouettes.
float VividToonSampleFilteredDirShadow(float2 screenUV, float centerLinearZ, float envShadowWeight)
{
    if (envShadowWeight <= 1e-4f)
        return 1.0f;

    float centerShadow = saturate(_DirectionalShadowTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r);
    if (_ToonHasOpaqueDepth == 0u)
        return centerShadow;

    float2 invScreen = VividToonGetInvScreenSize();
    float depthTol = max(centerLinearZ * 0.015f, 0.012f);
    float invDepthTol = rcp(depthTol);

    static const float2 kOffsets[8] =
    {
        float2( 1.0f,  0.0f), float2(-1.0f,  0.0f),
        float2( 0.0f,  1.0f), float2( 0.0f, -1.0f),
        float2( 1.0f,  1.0f), float2(-1.0f,  1.0f),
        float2( 1.0f, -1.0f), float2(-1.0f, -1.0f),
    };
    static const float kWeights[8] =
    {
        0.85f, 0.85f, 0.85f, 0.85f,
        0.60f, 0.60f, 0.60f, 0.60f,
    };

    float shadowSum = centerShadow;
    float weightSum = 1.0f;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float2 sampleUV = saturate(screenUV + kOffsets[i] * invScreen);
        float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, sampleUV, 0).r;
        if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
            continue;

        float sampleLinearZ = VividToonRawDepthToLinearEyeDepth(rawDepth);
        float depthDelta = abs(sampleLinearZ - centerLinearZ) * invDepthTol;
        float bilateralWeight = exp(-depthDelta * depthDelta) * kWeights[i];
        float sampleShadow = saturate(_DirectionalShadowTexture.SampleLevel(sampler_PointClamp, sampleUV, 0).r);
        shadowSum += sampleShadow * bilateralWeight;
        weightSum += bilateralWeight;
    }

    return saturate(shadowSum * rcp(max(weightSum, 1e-4f)));
}

// GFL2-style world-space directional VSM lookup shifted along the VSM directional light axis
// (e.g. +0.10 m on Face/HairBangs). Cleanly bypasses close-range occluders (5-7 cm hat brims & hair slivers)
// while preserving >10 cm real scene shadows (walls, pillars, doorways) across all clipmap levels via a
// level-invariant 2-texel depth bias (~2.5e-7) and an 8-tap light-plane Vogel-disk PCF.
float VividToonSampleOffsetDirShadowVSM(
    float3 positionWS,
    float3 mainLightDirWS,
    uint2 pixelCoord,
    float lightOffsetMeters,
    out bool outValid)
{
    outValid = false;
    if (_VSMWorldSampleEnabled == 0 || _VSMWorldProjectionCount <= 0 || _VSMWorldVirtualResolution <= 0)
        return 1.0f;

    VividVSMProjection baseProj = _VSMProjections[0];
    if (!VividVSMProjectionIsDirectional(baseProj))
        return 1.0f;

    // Shift strictly along the VSM directional light axis so uvz.xy stays locked to the pixel's marked
    // VSM page and 8x8 receiver-mask cell while advancing uvz.z toward the light by lightOffsetMeters.
    float3 vsmLightVec = baseProj.lightDirectionAndSpot.xyz;
    float vsmLightLenSq = dot(vsmLightVec, vsmLightVec);
    float3 offsetDirWS = (vsmLightLenSq > 1e-6f)
        ? (vsmLightVec * rsqrt(vsmLightLenSq))
        : SafeNormalize(mainLightDirWS);
    float3 offsetPosWS = positionWS + offsetDirWS * lightOffsetMeters;

    uint pageSize = (uint)max(_VSMWorldPageSize, 1);
    uint pagesPerAxis = (uint)max(_VSMWorldPagesPerAxis, 1);
    uint pagesPerLevel = pagesPerAxis * pagesPerAxis;
    uint resolution = (uint)max(_VSMWorldVirtualResolution, 1);
    uint physPagesPerRow = (uint)max(_VSMWorldPhysicalPagesPerRow, 0);

    int startLevel = VividVSMComputeWorldStartLevel(offsetPosWS, 0.0f);
    int lastLevel = _VSMWorldProjectionCount - 1;

    bool resolved = false;
    int hitLevel = -1;
    uint2 hitVPage = 0u.xx;
    uint2 hitPhysOrigin = 0u.xx;
    uint2 hitReceiverMask = 0xFFFFFFFFu.xx;
    bool hitUseReceiverMask = false;
    float hitDepthBias = 2.5e-7f;
    float3 uvzCenter = 0.0f.xxx;
    float invWCenter = 1.0f;
    float tap0 = 1.0f;
    VividVSMProjection hitProj = baseProj;

    [loop]
    for (int level = startLevel; level <= lastLevel; level++)
    {
        VividVSMProjection proj = _VSMProjections[level];
        // Stop before local spot/point VSM projections appended after directional clipmaps.
        if (!VividVSMProjectionIsDirectional(proj))
            break;

        float4 p = mul(proj.worldToShadow, float4(offsetPosWS, 1.0f));
        float invW = rcp(max(abs(p.w), 1e-6f));
        float3 uvz = p.xyz * invW;
        if (any(uvz.xy < 0.0f) || any(uvz.xy >= 1.0f) || uvz.z <= 0.0f || uvz.z >= 1.0f)
            continue;

        uint2 vTexel = min((uint2)(uvz.xy * (float)resolution), resolution - 1u);
        uint2 vPage = vTexel / pageSize;
        uint pageIdx = (uint)level * pagesPerLevel + vPage.y * pagesPerAxis + vPage.x;
        uint entry = _VSMWorldPageTable[pageIdx];

        if ((entry & VIVID_VSM_PAGE_TABLE_VALID) == 0u)
            break;

        if (!VividVSMPageTableIsNative(entry))
        {
            uint lodOffset = VividVSMPageTableLOD(entry);
            level += max((int)lodOffset, 1) - 1;
            continue;
        }

        uint2 texelInPage = vTexel % pageSize;
        uint2 physOrigin = VividVSMPageTableAddress(entry) * pageSize;
        uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(physOrigin + texelInPage, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
        bool useReceiverMask = (proj.meta.y & VIVID_VSM_PROJ_FLAG_USE_RECEIVER_MASK) != 0u;
        uint2 receiverMask = 0xFFFFFFFFu.xx;

        if (storedDepthBits == 0u && useReceiverMask)
        {
            if (physPagesPerRow > 0u)
            {
                uint slot = VividVSMPageTableSlot(entry, physPagesPerRow);
                receiverMask = _VSMWorldPhysicalReceiverMasks[slot];
                if (!VividVSMReceiverMaskTexel(receiverMask, texelInPage, pageSize))
                    continue;
            }
            else
            {
                continue;
            }
        }
        else if (useReceiverMask && physPagesPerRow > 0u)
        {
            uint slot = VividVSMPageTableSlot(entry, physPagesPerRow);
            receiverMask = _VSMWorldPhysicalReceiverMasks[slot];
        }

        // Level-invariant ~2-texel depth bias (~2.5e-7 = 4 float32 ULPs at 0.5) so coarser clipmaps
        // never inflate bias into meters and swallow real >10 cm walls/pillars.
        float worldTexelSize = max(proj.parameters.x, 1e-4f);
        float zScale = length(proj.worldToShadow[2].xyz);
        float levelDepthBias = max(worldTexelSize * zScale * 2.0f, 2.5e-7f);

        resolved = true;
        hitLevel = level;
        hitVPage = vPage;
        hitPhysOrigin = physOrigin;
        hitReceiverMask = receiverMask;
        hitUseReceiverMask = useReceiverMask;
        hitDepthBias = levelDepthBias;
        hitProj = proj;
        uvzCenter = uvz;
        invWCenter = invW;
        uint receiverDepthBits = asuint(saturate(uvz.z + levelDepthBias));
        tap0 = (storedDepthBits == 0u || receiverDepthBits >= storedDepthBits) ? 1.0f : 0.0f;
        break;
    }

    if (!resolved || hitLevel < 0)
        return 1.0f;

    outValid = true;
    float worldTexelSize = max(hitProj.parameters.x, 1e-4f);
    float filterRadius = max(worldTexelSize * 4.5f, 0.012f);

    float3 upRef = (abs(offsetDirWS.y) < 0.92f) ? float3(0.0f, 1.0f, 0.0f) : float3(1.0f, 0.0f, 0.0f);
    float3 lightT = SafeNormalize(cross(upRef, offsetDirWS));
    float3 lightB = cross(offsetDirWS, lightT);

    float baseAngle = frac(52.9829189f * frac(dot((float2)pixelCoord, float2(0.06711056f, 0.00583715f)))) * (2.0f * PI);
    float3 dUvzT = mul((float3x3)hitProj.worldToShadow, lightT) * invWCenter;
    float3 dUvzB = mul((float3x3)hitProj.worldToShadow, lightB) * invWCenter;

    float sumVis = tap0;
    [unroll]
    for (int s = 1; s < 8; s++)
    {
        float r = sqrt(((float)s + 0.5f) * 0.125f) * filterRadius;
        float ang = baseAngle + (float)s * 2.3999632f;
        float sa, ca;
        sincos(ang, sa, ca);
        float3 uvz = uvzCenter + dUvzT * (ca * r) + dUvzB * (sa * r);

        float tapVis = tap0;
        if (all(uvz.xy >= 0.0f) && all(uvz.xy < 1.0f) && uvz.z > 0.0f && uvz.z < 1.0f)
        {
            uint2 vTexel = min((uint2)(uvz.xy * (float)resolution), resolution - 1u);
            uint2 vPage = vTexel / pageSize;
            uint2 texelInPage = vTexel % pageSize;
            if (all(vPage == hitVPage))
            {
                uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(hitPhysOrigin + texelInPage, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
                if (storedDepthBits != 0u)
                {
                    uint receiverDepthBits = asuint(saturate(uvz.z + hitDepthBias));
                    tapVis = receiverDepthBits >= storedDepthBits ? 1.0f : 0.0f;
                }
                else if (!hitUseReceiverMask || VividVSMReceiverMaskTexel(hitReceiverMask, texelInPage, pageSize))
                {
                    tapVis = 1.0f;
                }
            }
            else
            {
                uint pageIdx = (uint)hitLevel * pagesPerLevel + vPage.y * pagesPerAxis + vPage.x;
                uint entry = _VSMWorldPageTable[pageIdx];
                if (VividVSMPageTableIsNative(entry))
                {
                    uint2 physTexel = VividVSMPageTableAddress(entry) * pageSize + texelInPage;
                    uint storedDepthBits = _VSMWorldPhysicalPagePool.Load(int4(physTexel, VIVID_VSM_FINAL_DEPTH_SLICE, 0));
                    if (storedDepthBits != 0u)
                    {
                        uint receiverDepthBits = asuint(saturate(uvz.z + hitDepthBias));
                        tapVis = receiverDepthBits >= storedDepthBits ? 1.0f : 0.0f;
                    }
                    else if (!hitUseReceiverMask
                        || (physPagesPerRow > 0u
                            && VividVSMReceiverMaskTexel(
                                _VSMWorldPhysicalReceiverMasks[VividVSMPageTableSlot(entry, physPagesPerRow)],
                                texelInPage,
                                pageSize)))
                    {
                        tapVis = 1.0f;
                    }
                }
            }
        }
        sumVis += tapVis;
    }

    return sumVis * 0.125f;
}

float VividToonSampleDirectionalShadow(
    float2 screenUV,
    float centerLinearZ,
    float3 positionWS,
    float3 mainLightDirWS,
    uint2 pixelCoord,
    float envShadowWeight,
    float dirShadowLightOffset)
{
    if (envShadowWeight <= 1e-4f)
        return 1.0f;

    if (dirShadowLightOffset > 1e-4f)
    {
        bool vsmValid = false;
        float vsmVis = VividToonSampleOffsetDirShadowVSM(
            positionWS, mainLightDirWS, pixelCoord, dirShadowLightOffset, vsmValid);
        if (vsmValid)
            return vsmVis;
    }

    return VividToonSampleFilteredDirShadow(screenUV, centerLinearZ, envShadowWeight);
}

struct VividToonLocalShadowContext
{
    bool  active;
    bool  hasBilateral;
    uint4 maskBits;
    uint4 nbMaskBits[8];
    float nbWeights[8];
    float bilateralWeightSum;
    uint  prunedOffset;
    uint  prunedCount;
    uint  rawPrunedCount;
    uint  areaPrunedOffset;
    uint  areaPrunedCount;
};

VividToonLocalShadowContext VividToonCreateLocalShadowContext(
    uint2 pixelCoord,
    float centerLinearZ,
    VividLightCluster cluster,
    float envShadowWeight)
{
    VividToonLocalShadowContext ctx = (VividToonLocalShadowContext)0;
    if (_VSMLocalShadowMaskEnabled == 0u
        || envShadowWeight <= 1e-4f
        || !cluster.HasShadowedLocalLights()
        || (_ClusteredPunctualLightGridEnabled == 0u && _ClusteredAreaLightGridEnabled == 0u))
        return ctx;

    uint punctualCount = 0u;
    uint rawPunctualCount = 0u;
    uint punctualOffset = 0u;
    if (_ClusteredPunctualLightGridEnabled != 0u)
    {
        uint clusterIndex = VividClusteredLighting::GetLayeredOffsetBufferIndex(
            LIGHTCATEGORY_PUNCTUAL, cluster.tileCoord, cluster.sliceIndex);
        uint packed = _VSMPrunedLightOffsetCount[clusterIndex];
        punctualOffset = packed & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        rawPunctualCount = (packed >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
        punctualCount = min(rawPunctualCount, VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS);
    }

    uint areaCount = 0u;
    uint areaOffset = 0u;
    if (_ClusteredAreaLightGridEnabled != 0u && cluster.Areas().HasShadowed()
        && punctualCount < VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS)
    {
        uint areaClusterIndex = VividClusteredLighting::GetLayeredOffsetBufferIndex(
            LIGHTCATEGORY_AREA, cluster.tileCoord, cluster.sliceIndex);
        uint areaPacked = _VSMPrunedLightOffsetCount[areaClusterIndex];
        areaOffset = areaPacked & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        areaCount = min(
            (areaPacked >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK,
            VIVID_VSM_MAX_PACKED_LOCAL_LIGHTS - punctualCount);
    }

    if (punctualCount == 0u && areaCount == 0u)
        return ctx;

    ctx.active = true;
    ctx.maskBits = _VSMLocalShadowMaskBits.Load(int3(pixelCoord, 0));
    ctx.prunedOffset = punctualOffset;
    ctx.prunedCount = punctualCount;
    ctx.rawPrunedCount = rawPunctualCount;
    ctx.areaPrunedOffset = areaOffset;
    ctx.areaPrunedCount = areaCount;

    // Depth-aware & cluster-exact 3x3 bilateral prefetch: removes 4-bit blue-noise/SMRT stippling
    // on stylized anime cloth/skin while strictly preserving depth silhouettes and pruned slot bijection.
    ctx.bilateralWeightSum = 1.0f;
    if (_ToonHasOpaqueDepth != 0u)
    {
        static const int2 kOffsets[8] =
        {
            int2( 1,  0), int2(-1,  0),
            int2( 0,  1), int2( 0, -1),
            int2( 1,  1), int2(-1,  1),
            int2( 1, -1), int2(-1, -1),
        };
        static const float kWeights[8] =
        {
            0.85f, 0.85f, 0.85f, 0.85f,
            0.60f, 0.60f, 0.60f, 0.60f,
        };

        int2 screenLimit = max(int2(VividToonGetScreenDimensions()) - 1, int2(0, 0));
        float depthTol = max(centerLinearZ * 0.015f, 0.012f);
        float invDepthTol = rcp(depthTol);
        float weightSum = 1.0f;

        [unroll]
        for (int i = 0; i < 8; i++)
        {
            int2 nbInt = int2(pixelCoord) + kOffsets[i];
            if (any(nbInt < 0) || any(nbInt > screenLimit))
                continue;

            uint2 nbCoord = uint2(nbInt);
            if (any(VividClusteredLighting::GetTileCoord(nbCoord) != cluster.tileCoord))
                continue;

            float rawDepth = _OpaqueDepthTexture.Load(int3(nbCoord, 0)).r;
            if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
                continue;

            float nbLinearZ = VividToonRawDepthToLinearEyeDepth(rawDepth);
            if (VividClusteredLighting::GetSliceIndex(nbLinearZ) != cluster.sliceIndex)
                continue;

            float depthDelta = abs(nbLinearZ - centerLinearZ) * invDepthTol;
            float w = exp(-depthDelta * depthDelta) * kWeights[i];
            if (w > 0.02f)
            {
                ctx.nbWeights[i] = w;
                ctx.nbMaskBits[i] = _VSMLocalShadowMaskBits.Load(int3(nbCoord, 0));
                weightSum += w;
            }
        }

        ctx.hasBilateral = (weightSum > 1.01f);
        ctx.bilateralWeightSum = weightSum;
    }

    return ctx;
}

float VividToonSampleFilteredLocalShadowMask(VividToonLocalShadowContext ctx, uint slot)
{
    float shadowSum = VividVSMUnpackShadowMask4Bit(ctx.maskBits, slot);
    if (!ctx.hasBilateral)
        return shadowSum;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float w = ctx.nbWeights[i];
        if (w > 0.0f)
            shadowSum += VividVSMUnpackShadowMask4Bit(ctx.nbMaskBits[i], slot) * w;
    }

    return saturate(shadowSum * rcp(max(ctx.bilateralWeightSum, 1e-4f)));
}

float VividToonEvaluateLocalPunctualShadow(
    VividToonLocalShadowContext ctx,
    bool directPruned,
    uint directSlot,
    uint punctualLightIndex,
    float shadowStrength,
    float envShadowWeight)
{
    if (!ctx.active || ctx.prunedCount == 0u || shadowStrength <= 0.0f)
        return 1.0f;

    float rawShadow = 1.0f;
    if (directPruned)
    {
        rawShadow = VividToonSampleFilteredLocalShadowMask(ctx, directSlot);
    }
    else
    {
        [loop]
        for (uint slot = 0u; slot < ctx.prunedCount; ++slot)
        {
            if (_VSMPrunedLightIndices[ctx.prunedOffset + slot] == punctualLightIndex)
            {
                rawShadow = VividToonSampleFilteredLocalShadowMask(ctx, slot);
                break;
            }
        }
    }

    // Additive local lights never darken below key/IBL baseline, so occluded local light must be
    // blocked cleanly by shadowStrength rather than weakened by directional face envShadowWeight
    // (otherwise rear/overhead spots bleed through hats, skulls, and walls onto anime skin/eyes).
    float attenuated = lerp(1.0f, rawShadow, saturate(shadowStrength));
    return smoothstep(0.14f, 0.86f, attenuated);
}

float VividToonEvaluateLocalAreaShadow(
    VividToonLocalShadowContext ctx,
    uint areaLightIndex,
    float envShadowWeight)
{
    if (!ctx.active || ctx.areaPrunedCount == 0u)
        return 1.0f;

    [loop]
    for (uint a = 0u; a < ctx.areaPrunedCount; ++a)
    {
        if (_VSMPrunedLightIndices[ctx.areaPrunedOffset + a] == areaLightIndex)
        {
            // AreaLight shadowStrength is pre-applied during VSMResolveLocalShadows packing.
            float rawShadow = VividToonSampleFilteredLocalShadowMask(ctx, ctx.prunedCount + a);
            return smoothstep(0.14f, 0.86f, rawShadow);
        }
    }

    return 1.0f;
}

float3 VividToonEvaluateLighting(
    VividToonSurfaceData s,
    TEXTURE2D_PARAM(rampAtlas, sampler_rampAtlas))
{
    float3 N = SafeNormalize(s.normalWS);
    float3 diffuseN = dot(s.diffuseNormalWS, s.diffuseNormalWS) > 1e-4f ? SafeNormalize(s.diffuseNormalWS) : N;
    float3 V = SafeNormalize(s.viewDirWS);
    float NdotV = saturate(dot(N, V));

    float metallic = saturate(s.metallic);
    float perceptualRoughness = clamp(s.perceptualRoughness, 0.06f, 0.98f);
    float roughness = max(perceptualRoughness * perceptualRoughness, 0.004f);

    // Energy-conserving diffuse/specular albedo split
    float3 diffuseAlbedo = s.baseColor * (1.0f - metallic);
    float3 F0 = lerp(0.04f.xxx, s.baseColor, metallic);
    float3 envBRDF = VividToonEnvBRDFApprox(F0, perceptualRoughness, NdotV);
    float3 kD = saturate(1.0f.xxx - envBRDF * lerp(0.30f, 1.0f, metallic));

    float maxDirectLum = _ToonGlobalParams0.x;
    float globalMinAmbient = _ToonGlobalParams0.y;
    float globalRimScale = _ToonGlobalParams0.w;
    float maxLocalLum = _ToonGlobalParams1.w;

    // 1. Main Directional Light + Secondary Directional Lights
    float3 mainLightDirWS = float3(0.35f, 0.80f, 0.48f);
    float3 mainLightColor = 0.0f.xxx;
    float3 extraDirDiffuse = 0.0f.xxx;
    float3 extraDirSpec = 0.0f.xxx;
    bool foundMainLight = false;

    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dl;
    uint di;
    [loop]
    while (dirLights.Next(dl, di))
    {
        float3 L = SafeNormalize(dl.directionWS);
        float3 clampedCol = VividToonSoftClampRadiance(dl.color, maxDirectLum);
        if (!foundMainLight && (dirLights.IsMain(di) || di == 0u))
        {
            mainLightDirWS = L;
            mainLightColor = clampedCol;
            foundMainLight = true;
            if (!dirLights.IsMain(di))
                continue;
        }
        else
        {
            float wrapL = saturate((dot(diffuseN, L) + s.pbrDiffuseWrap) * rcp(1.0f + s.pbrDiffuseWrap));
            float celL = smoothstep(0.45f, 0.65f, dot(diffuseN, L) * 0.5f + 0.5f);
            extraDirDiffuse += clampedCol * (lerp(wrapL, celL, saturate(s.celDiffuseBlend)) * 0.55f);
            if (s.pbrSpecularIntensity > 1e-4f)
            {
                extraDirSpec += VividToonEvalStylizedGGX(N, V, L, F0, roughness, s.specularStylize, s.tangentWS, s.bitangentWS, s.specularAnisotropy)
                    * (clampedCol * s.specularTint * s.pbrSpecularIntensity * 0.65f);
            }
        }
    }

    float sceneDirShadow = VividToonSampleDirectionalShadow(
        s.screenUV,
        max(s.linearEyeZ, 1e-4f),
        s.positionWS,
        mainLightDirWS,
        s.pixelCoord,
        s.envShadowWeight,
        s.dirShadowLightOffset);

    float smoothNdotL = dot(N, mainLightDirWS);

    // Intrinsic cel terminator (Half-Lambert or custom FaceSDF/BangShadow)
    float intrinsicLitFactor;
    if (s.customMainShadow >= 0.0f)
    {
        intrinsicLitFactor = saturate(s.customMainShadow + s.rampOffset);
    }
    else
    {
        float halfLambert = smoothNdotL * 0.5f + 0.5f;
        intrinsicLitFactor = saturate(halfLambert + s.rampOffset);
    }

    float3 effectiveShadowTint = lerp(s.shadowTint, s.customShadowTint, saturate(s.customShadowTintWeight));
    float3 celRamp = VividToonSampleRampColor(
        intrinsicLitFactor,
        s.useRampAtlas,
        s.rampRowUV,
        s.rampSoftness,
        effectiveShadowTint,
        TEXTURE2D_ARGS(rampAtlas, sampler_rampAtlas));

    float3 shadowFloorRamp = VividToonSampleRampColor(
        0.0f,
        s.useRampAtlas,
        s.rampRowUV,
        s.rampSoftness,
        effectiveShadowTint,
        TEXTURE2D_ARGS(rampAtlas, sampler_rampAtlas));

    // Hybrid PBR-Wrapped Diffuse x Cel Ramp: keeps physical 3D form curvature while preserving anime shadow chroma
    float wrappedPbrLit = (s.customMainShadow >= 0.0f)
        ? saturate(s.customMainShadow + s.rampOffset * 0.5f)
        : saturate((smoothNdotL + s.pbrDiffuseWrap) * rcp(1.0f + s.pbrDiffuseWrap) + s.rampOffset * 0.5f);
    float3 pbrDiffuseResponse = lerp(shadowFloorRamp, 1.0f.xxx, wrappedPbrLit);
    float3 intrinsicResponse = lerp(pbrDiffuseResponse, celRamp, saturate(s.celDiffuseBlend));

    // Decoupled stylized cast shadow + optional short-range screen-space contact shadow (e.g. hair locks).
    // Apply uniform C1-smooth weight (avoid per-triangle flat-normal ddx/ddy gating, which stamps
    // bright faceted triangles across curved low-poly cloth folds inside real cast shadows).
    float castShadowWeight = saturate(s.envShadowWeight);
    float castShadowMix = 1.0f;
    if (castShadowWeight > 1e-4f)
    {
        float cleanCastVis = smoothstep(0.18f, 0.82f, sceneDirShadow);
        castShadowMix = lerp(1.0f, cleanCastVis, castShadowWeight);
    }
    castShadowMix *= saturate(s.contactShadow);
    float3 diffuseResponse = lerp(shadowFloorRamp, intrinsicResponse, castShadowMix);

    // Match VividRP physical PBR radiometric light units (1/PI Lambertian diffuse) with subtle stylized anime clarity lift.
    float diffuseEnergyScale = INV_PI * lerp(1.0f, 1.24f, saturate(s.celDiffuseBlend));
    float3 directColor = diffuseAlbedo * kD * diffuseResponse * mainLightColor * diffuseEnergyScale;
    directColor += diffuseAlbedo * kD * extraDirDiffuse * diffuseEnergyScale;

    // Built-in energy-conserving Stylized GGX + Charlie fabric sheen for main directional light
    float3 pbrDirectSpec = extraDirSpec;
    float specVis = lerp(0.25f, 1.0f, castShadowMix);
    if (s.pbrSpecularIntensity > 1e-4f && foundMainLight)
    {
        pbrDirectSpec += VividToonEvalStylizedGGX(N, V, mainLightDirWS, F0, roughness, s.specularStylize, s.tangentWS, s.bitangentWS, s.specularAnisotropy)
            * (mainLightColor * s.specularTint * s.pbrSpecularIntensity * specVis);
    }
    if (s.sheenWeight > 1e-4f && foundMainLight)
    {
        pbrDirectSpec += VividToonEvalCharlieSheen(N, V, mainLightDirWS, s.sheenColor, perceptualRoughness)
            * (mainLightColor * s.sheenWeight * specVis);
    }

    // 2. Clustered Punctual & Area Local Lights (Hybrid PBR Diffuse + Stylized GGX Specular + Unified Local VSM Shadows)
    float3 localDiffuseAccum = 0.0f.xxx;
    float3 localSpecAccum = 0.0f.xxx;
    VividLightCluster cluster = VividLight::Cluster(s.pixelCoord, max(s.linearEyeZ, 1e-4f));
    VividToonLocalShadowContext localShadowCtx = VividToonCreateLocalShadowContext(
        s.pixelCoord, max(s.linearEyeZ, 1e-4f), cluster, s.envShadowWeight);

    VividLocalLightRange punctuals = cluster.Punctuals();
    bool directPrunedPunctual = localShadowCtx.active
        && punctuals.shadowedCount > 0u
        && localShadowCtx.prunedOffset == punctuals.shadowedOffset
        && localShadowCtx.rawPrunedCount == punctuals.shadowedCount
        && localShadowCtx.prunedCount == punctuals.shadowedCount;
    PunctualLightData pl;
    uint punctualSlot;
    bool punctualIsShadowed;
    [loop]
    while (punctuals.NextPunctual(pl, punctualSlot, punctualIsShadowed))
    {
        float3 L;
        float4 distances;
        GetVividPunctualLightVectors(s.positionWS, pl, L, distances);
        if (distances.y <= 1e-6f)
            continue;
        float atten = VividPunctualLightAttenuationWithDistanceModification(pl, s.positionWS - pl.positionWS, distances);
        if (atten <= 0.0f)
            continue;

        float localShadowVis = 1.0f;
        if (punctualIsShadowed && localShadowCtx.active)
        {
            uint directSlot = punctuals.cursor - 1u;
            localShadowVis = VividToonEvaluateLocalPunctualShadow(
                localShadowCtx, directPrunedPunctual, directSlot, punctualSlot, pl.shadowStrength, s.envShadowWeight);
        }

        float3 pCol = max(pl.color, 0.0f.xxx) * (atten * localShadowVis);
        float wrapLocal = saturate((dot(diffuseN, L) + s.pbrDiffuseWrap) * rcp(1.0f + s.pbrDiffuseWrap));
        float celLocal = smoothstep(0.28f, 0.72f, dot(diffuseN, L) * 0.5f + 0.5f);
        localDiffuseAccum += pCol * lerp(wrapLocal, celLocal, saturate(s.celDiffuseBlend));

        if (s.pbrSpecularIntensity > 1e-4f)
            localSpecAccum += VividToonEvalStylizedGGX(N, V, L, F0, roughness, s.specularStylize, s.tangentWS, s.bitangentWS, s.specularAnisotropy) * (pCol * s.specularTint * s.pbrSpecularIntensity);
    }

    VividLocalLightRange areas = cluster.Areas();
    if (areas.HasAny())
    {
        AreaLightData al;
        uint areaSlot;
        bool areaIsShadowed;
        [loop]
        while (areas.NextArea(al, areaSlot, areaIsShadowed))
        {
            float3 toCenter = al.positionWS - s.positionWS;
            float centerDist = length(toCenter);
            if (centerDist <= 1e-4f || centerDist > max(al.range, 1e-3f))
                continue;

            float3 L = toCenter * rcp(centerDist);
            float distSq = max(centerDist * centerDist, 1e-4f);
            float atten = rcp(distSq) * saturate(1.0f - pow(centerDist / max(al.range, 1e-3f), 4.0f));
            float solidAngle = max(al.width * max(al.height, 0.05f), 0.01f);
            float areaShadowVis = (areaIsShadowed && localShadowCtx.active)
                ? VividToonEvaluateLocalAreaShadow(localShadowCtx, areaSlot, s.envShadowWeight)
                : 1.0f;
            float3 aCol = max(al.color, 0.0f.xxx) * (atten * min(solidAngle, 4.0f) * areaShadowVis);
            float wrapArea = saturate((dot(diffuseN, L) + s.pbrDiffuseWrap) * rcp(1.0f + s.pbrDiffuseWrap));
            float celArea = smoothstep(0.25f, 0.75f, dot(diffuseN, L) * 0.5f + 0.5f);
            localDiffuseAccum += aCol * lerp(wrapArea, celArea, saturate(s.celDiffuseBlend));

            if (s.pbrSpecularIntensity > 1e-4f)
                localSpecAccum += VividToonEvalStylizedGGX(N, V, L, F0, roughness, s.specularStylize, s.tangentWS, s.bitangentWS, s.specularAnisotropy) * (aCol * s.specularTint * s.pbrSpecularIntensity);
        }
    }

    localDiffuseAccum = VividToonSoftClampRadiance(localDiffuseAccum, maxLocalLum);
    localSpecAccum = VividToonSoftClampRadiance(localSpecAccum, maxLocalLum * 1.25f);
    float3 localDiffuseColor = diffuseAlbedo * kD * localDiffuseAccum * diffuseEnergyScale;

    // 3. Indirect Lighting: Material AO + Lumen Real-Time Diffuse GI + APV / Sky SH + Real Sky/Probe Specular IBL
    float effectiveAO = saturate(s.occlusion);

    // 3a. Indirect Diffuse (Lumen Screen-Probe GI -> APV -> Sky SH; all already PI-normalized in VividRP!)
    float3 fallbackIrradiance = VividHasProbeVolumeGI()
        ? SampleVividProbeVolume(s.positionWS, diffuseN, V, 0xFFFFFFFFu, true)
        : max(VividSampleAmbientProbe(diffuseN), 0.0f.xxx);

    // Hue-preserving SH luminance lock to isotropic DC:
    // Keeps subtle directional SH chromaticity while preventing flipped double-sided cards
    // from collapsing into the dark ground hemisphere.
    if (s.ambientShDcLock > 1e-4f)
    {
        float3 shSafe = max(fallbackIrradiance, 0.001f.xxx);
        float shLum = dot(shSafe, float3(0.212673f, 0.715152f, 0.072175f));
        float3 shDC = VividHasProbeVolumeGI()
            ? 0.5f * (max(fallbackIrradiance, 0.0f.xxx) + max(SampleVividProbeVolume(s.positionWS, -diffuseN, V, 0xFFFFFFFFu, true), 0.0f.xxx))
            : VividSampleAmbientProbeDC();
        float dcLum = max(dot(shDC, float3(0.212673f, 0.715152f, 0.072175f)), 0.001f);
        float3 shLocked = shSafe * (dcLum * rcp(max(shLum, 1e-4f)));
        fallbackIrradiance = lerp(fallbackIrradiance, shLocked, saturate(s.ambientShDcLock));
    }

    float3 diffuseIrradiance = fallbackIrradiance;
    if (s.lumenGiWeight > 1e-4f)
    {
        float4 lumenGI = VividToonSampleRealtimeDiffuseGI(s.screenUV);
        float lumenBlend = saturate(lumenGI.a * saturate(s.lumenGiWeight));
        diffuseIrradiance = lerp(fallbackIrradiance, lumenGI.rgb, lumenBlend);
    }
    diffuseIrradiance = VividToonSoftClampRadiance(diffuseIrradiance, max(maxDirectLum * 0.65f, 1.0f));
    diffuseIrradiance = VividToonStylizeIndirectIrradiance(diffuseIrradiance, effectiveShadowTint, s.indirectChromaPreserve);

    // Subtle colored AO tinting so occluded cloth folds & hair pockets stay chromatically rich rather than charcoal black.
    float3 coloredAO = lerp(effectiveShadowTint * 0.45f, 1.0f.xxx, effectiveAO);
    float ambientFloor = max(s.minAmbientFloor, globalMinAmbient * 0.35f);
    float3 ambientTerm = max(diffuseIrradiance * s.ambientWeight * coloredAO, ambientFloor.xxx * effectiveShadowTint * effectiveAO);
    float3 indirectDiffuseColor = diffuseAlbedo * kD * ambientTerm;

    // 3b. Indirect Specular (Pre-Filtered Sky IBL + Clustered Reflection Probes via Split-Sum EnvBRDF!)
    float3 indirectSpecularColor = 0.0f.xxx;
    float3 litGrazingIblColor = 0.0f.xxx;
    if (s.envSpecIntensity > 1e-4f || s.litGrazingIblIntensity > 1e-4f)
    {
        float3 reflN = dot(s.envNormalWS, s.envNormalWS) > 0.25f ? SafeNormalize(s.envNormalWS) : N;
        float reflNdotV = saturate(dot(reflN, V));
        float3 R = reflect(-V, reflN);
        float3 envRadiance = VividSampleSkyIBL(R, perceptualRoughness);

        float3 probeRadiance;
        float probeWeight;
        if (cluster.TryEvaluateReflectionProbes(s.positionWS, reflN, R, perceptualRoughness, probeRadiance, probeWeight))
        {
            float pw = saturate(probeWeight);
            envRadiance = envRadiance * (1.0f - pw) + probeRadiance;
        }

        // Keep metallic bevels & dark crevices luminous by blending a gentle studio GI bounce floor on grazing/downward reflections.
        if (dot(envRadiance, envRadiance) <= 1e-6f)
            envRadiance = diffuseIrradiance * 0.55f;
        else
            envRadiance = lerp(envRadiance, max(envRadiance, diffuseIrradiance * 0.65f), metallic * 0.50f);

        envRadiance = VividToonSoftClampRadiance(envRadiance, max(maxDirectLum * 1.15f, 1.5f));
        float rawSpecAO = VividToonComputeSpecularOcclusion(reflNdotV, effectiveAO, roughness);
        float specAO = lerp(0.45f, 1.0f, rawSpecAO);

        if (s.envSpecIntensity > 1e-4f)
        {
            float3 reflBRDF = dot(s.envNormalWS, s.envNormalWS) > 0.25f
                ? VividToonEnvBRDFApprox(F0, perceptualRoughness, reflNdotV)
                : envBRDF;
            indirectSpecularColor = envRadiance * reflBRDF * (specAO * saturate(s.envSpecIntensity));
        }

        if (s.litGrazingIblIntensity > 1e-4f)
        {
            // Stylized lit-side grazing IBL rim (calibrated to GFL2 Ramp row v=0.625):
            // Evaluates EnvBRDF.y near true surface roughness so smooth fiber ridges catch a silky
            // directional rim while matte card interiors stay in the powdery toe (zero plastic patches).
            float3 camRightWS = SafeNormalize(UNITY_MATRIX_V[0].xyz);
            float3 camUpWS = SafeNormalize(UNITY_MATRIX_V[1].xyz);
            float2 lightProjScreen = float2(dot(mainLightDirWS, camRightWS), dot(mainLightDirWS, camUpWS) * 0.30f);
            float lightProjLenSq = dot(lightProjScreen, lightProjScreen);
            float3 litSideDirWS = lightProjLenSq > 1e-5f
                ? (camRightWS * lightProjScreen.x + camUpWS * lightProjScreen.y) * rsqrt(lightProjLenSq)
                : camRightWS;

            float litSideMask = saturate(dot(reflN, litSideDirWS));
            float keyHemisphereGuard = smoothstep(-0.25f, 0.35f, smoothNdotL);
            float rimRoughness = lerp(perceptualRoughness, min(perceptualRoughness, 0.62f), 0.20f);
            float2 rimAB = VividToonEnvBRDFApproxAB(rimRoughness, reflNdotV);
            float edgeGuard = smoothstep(0.06f, 0.25f, reflNdotV);

            // Piece-wise smooth match to GFL2 Ramp v=0.625: gentle ~1.65x velvety toe for rough fur
            // (grazingInput < 0.10), transitioning smoothly up toward 0.95 on smoother lit-side edges.
            float grazingInput = rimAB.y * litSideMask;
            float grazingRamp = saturate(grazingInput * 1.65f + smoothstep(0.10f, 0.26f, grazingInput) * 0.75f);
            grazingRamp *= edgeGuard * keyHemisphereGuard;

            float3 rimTint = lerp(1.0f.xxx, s.sheenColor, 0.75f);
            float rimShadowVis = lerp(0.25f, 1.0f, castShadowMix);
            float rimPocketAO = specAO * lerp(0.32f, 1.0f, effectiveAO);
            litGrazingIblColor = envRadiance * rimTint * (grazingRamp * rimPocketAO * rimShadowVis * s.litGrazingIblIntensity);
        }
    }

    // 4. Stylized Rim Light (Screen-Space Depth Offset + Fresnel Blend)
    float effectiveRimScale = s.rimIntensity * globalRimScale * VividToonGetDynamicParams().y;
    float3 rimResult = 0.0f.xxx;
    if (effectiveRimScale > 1e-4f)
    {
        float3 normalVS = TransformWorldToViewDir(N, true);
        float depthRim = VividToonEvaluateDepthRim(
            s.screenUV,
            normalVS,
            s.linearEyeZ,
            s.rimWidthPx,
            s.rimDepthThreshold,
            s.rimDistanceFalloff);

        float fresnel = pow(saturate(1.0f - NdotV), max(s.fresnelRimPower, 0.5f));
        float fresnelStep = smoothstep(0.42f, 0.62f, fresnel) * saturate(s.fresnelRimWeight);
        float rimMask = max(depthRim, fresnelStep);

        float ndlRim = dot(N, mainLightDirWS);
        float dirFactor = 1.0f;
        if (s.rimLightDirMask > 0.01f)
            dirFactor = lerp(1.0f, smoothstep(-0.2f, 0.55f, ndlRim), saturate(s.rimLightDirMask));
        else if (s.rimLightDirMask < -0.01f)
            dirFactor = lerp(1.0f, smoothstep(-0.2f, 0.55f, -ndlRim), saturate(-s.rimLightDirMask));

        float3 rimLightTint = foundMainLight ? lerp(1.0f.xxx, mainLightColor, 0.45f) : 1.0f.xxx;
        rimResult = s.rimColor * rimLightTint * (rimMask * dirFactor * effectiveRimScale * lerp(0.55f, 1.0f, effectiveAO));
    }

    // 5. Combine + Per-Character Tint / HitFlash + PreExposure + Atmospheric Fog
    float directSpecShadowW = saturate(s.directSpecShadowWeight);
    float directSpecShadowVis = lerp(1.0f, castShadowMix, directSpecShadowW);
    float directSpecAO = lerp(lerp(0.55f, 1.0f, effectiveAO), effectiveAO * effectiveAO, directSpecShadowW);

    // Premultiplied-diffuse transparent specular preservation for soft-alpha hair/fur tips:
    // Under Blend SrcAlpha OneMinusSrcAlpha, effective specular coverage becomes lerp(alpha, sqrt(alpha), w),
    // preserving exact 1.0 C0 continuity at alpha == 1.0 while vanishing cleanly to 0 as alpha -> 0.
    float specPreserveGain = 1.0f;
    if (s.alphaSpecPreserve > 1e-4f && s.alphaCoverage < 0.999f)
    {
        float safeSqrtAlpha = max(sqrt(max(s.alphaCoverage, 1e-4f)), 0.42f);
        specPreserveGain = lerp(1.0f, rcp(safeSqrtAlpha), saturate(s.alphaSpecPreserve));
    }

    float3 totalSpecular = (indirectSpecularColor
        + litGrazingIblColor
        + pbrDirectSpec
        + localSpecAccum
        + s.directSpecular * (INV_PI * 1.15f * directSpecAO * directSpecShadowVis)) * specPreserveGain;

    float3 finalLinear = directColor
        + localDiffuseColor
        + indirectDiffuseColor
        + totalSpecular
        + rimResult * (INV_PI * 1.35f)
        + s.emission;
#if defined(_TOON_SURFACE_INK)
    finalLinear = lerp(finalLinear, s.surfaceInk.rgb, s.surfaceInk.a);
#endif
    finalLinear *= VividToonGetOverrideTint().rgb;
    finalLinear = VividToonApplyHitFlash(finalLinear, VividToonGetDynamicParams().z);

    float3 preExposed = VividApplyPreExposure(max(finalLinear, 0.0f.xxx));
    if (s.fogWeight > 1e-4f)
    {
        float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(s.positionWS, float2(s.pixelCoord) + 0.5f);
        float3 fogged = preExposed * envFog.a + envFog.rgb;
        preExposed = lerp(preExposed, fogged, saturate(s.fogWeight));
    }

    return preExposed;
}

#endif // VIVIDRP_TOON_LIGHTING_INCLUDED
