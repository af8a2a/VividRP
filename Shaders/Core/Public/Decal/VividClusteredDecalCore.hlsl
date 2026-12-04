#ifndef VIVIDRP_CLUSTERED_DECAL_CORE_INCLUDED
#define VIVIDRP_CLUSTERED_DECAL_CORE_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Decal/VividDecalCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSubstrateBuffer.hlsl"
#if defined(VIVID_DECAL_BINDLESS)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/Bindless.hlsl"
#endif

StructuredBuffer<VividDecalInstanceGpuData> _DecalInstances;
StructuredBuffer<VividDecalLifetimeGpuData> _DecalLifetimes;
StructuredBuffer<VividDecalMaterialGpuData> _DecalMaterials;
#ifndef VIVIDRP_DECAL_CLUSTER_BUFFERS_DECLARED
#define VIVIDRP_DECAL_CLUSTER_BUFFERS_DECLARED
StructuredBuffer<uint> _DecalClusterOffset;
StructuredBuffer<uint> _DecalClusterIndexList;
#endif
StructuredBuffer<float> _DecalLogBaseBuffer;
#if !defined(VIVID_DECAL_BINDLESS)
    TEXTURE2D_ARRAY(_DecalColorTextureArray);
    TEXTURE2D_ARRAY(_DecalLinearTextureArray);
#endif

float4x4 _DecalResolveWorldToView;
float4 _DecalResolveCameraPosWS;
float4 _DecalResolveDepthParams;   // x = nearClip, y = farClip, z = clusterLogBase, w = currentTime
float4 _DecalResolveGridDims;      // x = tileCountX, y = tileCountY, z = sliceCount, w = flags (bit0=enabled, bit1=logBaseEnabled, bit2=texturesEnabled, bit3=isOrtho)

struct VividDecalAccumulator
{
    float3 baseColor;
    float  baseColorWeight;
    float3 stainMultiplier;
    float3 normalWS;
    float  normalWeight;
    float  roughness;
    float  roughnessWeight;
    float  metallic;
    float  metallicWeight;
    float  ao;
    float  aoWeight;
    float3 emissiveAdd;
    float  wetnessCoatWeight;
    float  wetnessCoatRoughness;
    float  opaqueCoverage;
    bool   hasAnyEffect;
};

VividDecalAccumulator VividCreateDefaultDecalAccumulator(float3 baseNormalWS)
{
    VividDecalAccumulator acc;
    acc.baseColor = 0.0f.xxx;
    acc.baseColorWeight = 0.0f;
    acc.stainMultiplier = 1.0f.xxx;
    acc.normalWS = VividSanitizeSurfaceSummaryNormal(baseNormalWS);
    acc.normalWeight = 0.0f;
    acc.roughness = 0.5f;
    acc.roughnessWeight = 0.0f;
    acc.metallic = 0.0f;
    acc.metallicWeight = 0.0f;
    acc.ao = 1.0f;
    acc.aoWeight = 0.0f;
    acc.emissiveAdd = 0.0f.xxx;
    acc.wetnessCoatWeight = 0.0f;
    acc.wetnessCoatRoughness = 0.05f;
    acc.opaqueCoverage = 0.0f;
    acc.hasAnyEffect = false;
    return acc;
}

float4 VividDecalSampleColorGrad(bool texturesEnabled, uint textureIndex, float2 uv, float2 uvDdx, float2 uvDdy, float4 fallbackValue)
{
    if (!texturesEnabled || textureIndex == VIVID_DECAL_INVALID_TEXTURE_INDEX)
        return fallbackValue;

    #if defined(VIVID_DECAL_BINDLESS)
        Texture2D tex = GetBindlessTexture2D(NonUniformResourceIndex(textureIndex));
        return SAMPLE_TEXTURE2D_GRAD(tex, sampler_LinearClamp, uv, uvDdx, uvDdy);
    #else
        return SAMPLE_TEXTURE2D_ARRAY_GRAD(_DecalColorTextureArray, sampler_LinearClamp, uv, (float)textureIndex, uvDdx, uvDdy);
    #endif
}

float4 VividDecalSampleLinearGrad(bool texturesEnabled, uint textureIndex, float2 uv, float2 uvDdx, float2 uvDdy, float4 fallbackValue)
{
    if (!texturesEnabled || textureIndex == VIVID_DECAL_INVALID_TEXTURE_INDEX)
        return fallbackValue;

    #if defined(VIVID_DECAL_BINDLESS)
        Texture2D tex = GetBindlessTexture2D(NonUniformResourceIndex(textureIndex));
        return SAMPLE_TEXTURE2D_GRAD(tex, sampler_LinearClamp, uv, uvDdx, uvDdy);
    #else
        return SAMPLE_TEXTURE2D_ARRAY_GRAD(_DecalLinearTextureArray, sampler_LinearClamp, uv, (float)textureIndex, uvDdx, uvDdy);
    #endif
}

float3 VividDecalUnpackNormalTS(float4 packedNormal, float normalScale)
{
    float3 n;
    n.xy = (packedNormal.wy * 2.0f - 1.0f) * normalScale;
    n.z = sqrt(saturate(1.0f - dot(n.xy, n.xy)));
    return n;
}

// Reconstructs artifact-free world-space position derivatives on the pixel's tangent plane
// by intersecting neighboring primary camera rays with plane (P - P0) . N = 0.
// Eliminates depth-discontinuity Mipmap black seams in compute resolve passes.
void VividComputeTangentPlanePositionDerivatives(
    uint2 pixelCoord,
    float2 invScreenSize,
    float4x4 invViewProj,
    float3 cameraPosWS,
    float3 positionWS,
    float3 surfaceNormalWS,
    out float3 outDPosDx,
    out float3 outDPosDy)
{
    float2 centerNdc = (float2(pixelCoord) + 0.5f) * invScreenSize * 2.0f - 1.0f;
    float2 dxNdc = float2(invScreenSize.x * 2.0f, 0.0f);
    float2 dyNdc = float2(0.0f, invScreenSize.y * 2.0f);
    #if UNITY_UV_STARTS_AT_TOP
        centerNdc.y = -centerNdc.y;
        dyNdc.y = -dyNdc.y;
    #endif

    // Project neighbor pixel rays at a stable intermediate clip depth.
    float4 hx = mul(invViewProj, float4(centerNdc + dxNdc, 0.5f, 1.0f));
    float4 hy = mul(invViewProj, float4(centerNdc + dyNdc, 0.5f, 1.0f));
    float3 pxSample = hx.xyz / max(abs(hx.w), 1e-6f) * (hx.w < 0.0f ? -1.0f : 1.0f);
    float3 pySample = hy.xyz / max(abs(hy.w), 1e-6f) * (hy.w < 0.0f ? -1.0f : 1.0f);

    float3 rayX = normalize(pxSample - cameraPosWS);
    float3 rayY = normalize(pySample - cameraPosWS);

    float3 N = VividSanitizeSurfaceSummaryNormal(surfaceNormalWS);
    float3 camToPos = positionWS - cameraPosWS;
    float planeDist = dot(camToPos, N);
    float viewDist = max(length(camToPos), 1e-4f);
    float maxDelta = viewDist * max(invScreenSize.x, invScreenSize.y) * 8.0f;

    float denomX = dot(rayX, N);
    if (abs(denomX) > 1e-3f)
    {
        float tX = planeDist / denomX;
        float3 hitX = cameraPosWS + rayX * tX;
        outDPosDx = hitX - positionWS;
    }
    else
    {
        outDPosDx = (cameraPosWS + rayX * viewDist) - positionWS;
    }

    float denomY = dot(rayY, N);
    if (abs(denomY) > 1e-3f)
    {
        float tY = planeDist / denomY;
        float3 hitY = cameraPosWS + rayY * tY;
        outDPosDy = hitY - positionWS;
    }
    else
    {
        outDPosDy = (cameraPosWS + rayY * viewDist) - positionWS;
    }

    // Clamp extreme grazing footprints so Mip selection remains crisp.
    float lenX = length(outDPosDx);
    if (lenX > maxDelta) outDPosDx *= (maxDelta / lenX);
    float lenY = length(outDPosDy);
    if (lenY > maxDelta) outDPosDy *= (maxDelta / lenY);
}

uint VividDecalComputeClusterSlice(uint2 tileCoord, float viewDepth)
{
    uint sliceCount = max((uint)_DecalResolveGridDims.z, 1u);
    if (sliceCount <= 1u)
        return 0u;

    float nearClip = max(_DecalResolveDepthParams.x, 1e-4f);
    float farClip = max(_DecalResolveDepthParams.y, nearClip + 1e-4f);
    float depth = clamp(viewDepth, nearClip, farClip);

    uint gridFlags = (uint)_DecalResolveGridDims.w;
    float logBase = max(_DecalResolveDepthParams.z, 1.0001f);
    if ((gridFlags & 2u) != 0u)
    {
        uint tileCountX = max((uint)_DecalResolveGridDims.x, 1u);
        logBase = max(_DecalLogBaseBuffer[tileCoord.y * tileCountX + tileCoord.x], logBase);
    }

    float rangeFitted = saturate((depth - nearClip) / (farClip - nearClip));
    float basePow = pow(logBase, (float)sliceCount);
    float slice = log2(lerp(1.0f, basePow, rangeFitted)) / log2(logBase);
    return min((uint)max((int)slice, 0), sliceCount - 1u);
}

void VividEvaluateClusteredDecals(
    uint2 pixelCoord,
    float3 positionWS,
    float3 positionWSDdx,
    float3 positionWSDdy,
    float3 baseNormalWS,
    uint surfaceLayerMask,
    out VividDecalAccumulator acc)
{
    acc = VividCreateDefaultDecalAccumulator(baseNormalWS);

    uint gridFlags = (uint)_DecalResolveGridDims.w;
    if ((gridFlags & 1u) == 0u)
        return;

    uint tileCountX = max((uint)_DecalResolveGridDims.x, 1u);
    uint tileCountY = max((uint)_DecalResolveGridDims.y, 1u);
    uint2 tileCoord = uint2(
        min(pixelCoord.x / 32u, tileCountX - 1u),
        min(pixelCoord.y / 32u, tileCountY - 1u));

    float3 posVS = mul(_DecalResolveWorldToView, float4(positionWS, 1.0f)).xyz;
    float viewDepth = max(-posVS.z, max(_DecalResolveDepthParams.x, 1e-4f));
    uint sliceIndex = VividDecalComputeClusterSlice(tileCoord, viewDepth);

    uint cellIndex = VividGetDecalClusterCellIndex(tileCoord, sliceIndex, tileCountX, tileCountY);
    uint packedCell = _DecalClusterOffset[cellIndex];
    uint cellOffset = packedCell & VIVID_DECAL_CLUSTER_OFFSET_MASK;
    uint cellCount = (packedCell >> VIVID_DECAL_CLUSTER_OFFSET_BITS) & VIVID_DECAL_CLUSTER_COUNT_MASK;

    if (cellCount == 0u)
        return;

    bool texturesEnabled = (gridFlags & 4u) != 0u;
    float currentTime = _DecalResolveDepthParams.w;
    float3 surfaceN = acc.normalWS;

    UNITY_LOOP
    for (uint localIdx = 0u; localIdx < cellCount; ++localIdx)
    {
        uint instanceIdx = _DecalClusterIndexList[cellOffset + localIdx];
        VividDecalInstanceGpuData inst = _DecalInstances[instanceIdx];
        if (!VividDecalIsInstanceActive(inst.flagsAndLayerMask))
            continue;

        float3 positionDS = VividTransformWorldToDecal(inst, positionWS);
        float3 edgeDist = 0.5f - abs(positionDS);
        UNITY_BRANCH
        if (any(edgeDist < 0.0f))
            continue;

        VividDecalMaterialGpuData mat = _DecalMaterials[inst.materialIndex];
        uint decalLayerMask = VividDecalGetEffectiveLayerMask(inst.flagsAndLayerMask, mat.flagsAndWriteMask);
        if ((decalLayerMask & surfaceLayerMask) == 0u)
            continue;

        // 3D Volume Fade: XZ edge fade + Y projection depth fade + Surface angle fade.
        float xzEdge = min(edgeDist.x, edgeDist.z);
        float edgeBlend = clamp(mat.edgeBlendDistance, 0.0f, 0.5f);
        float xzFade = edgeBlend > 1e-5f ? saturate(xzEdge / edgeBlend) : 1.0f;

        float depthBlend = clamp(mat.fadeAndCoatParams.w, 0.0f, 0.5f);
        float yFade = depthBlend > 1e-5f ? saturate(edgeDist.y / depthBlend) : 1.0f;

        float3 decalRightWS = inst.worldRightAndHalfExtentX.xyz;
        float3 decalUpWS = inst.worldUpAndHalfExtentY.xyz;
        float3 decalForwardWS = inst.worldForwardAndHalfExtentZ.xyz;

        float angleCos = dot(surfaceN, decalUpWS);
        float angleFade = saturate((angleCos - mat.fadeAndCoatParams.y) * mat.fadeAndCoatParams.z);

        float fade = xzFade * yFade * angleFade * VividDecalGetInstanceOpacityFade(inst.flagsAndLayerMask);

        // Pure GPU lifetime fade-out for runtime ring-buffer decals.
        VividDecalLifetimeGpuData life = _DecalLifetimes[instanceIdx];
        if (life.expireTime > 0.0f)
        {
            float remaining = life.expireTime - currentTime;
            if (remaining <= 0.0f)
                continue;
            if (life.invFadeOutDuration > 0.0f)
                fade *= saturate(remaining * life.invFadeOutDuration);
        }

        // Camera distance fade-out.
        if (mat.fadeDistanceParams.y > 0.0f)
        {
            float camDist = length(positionWS - _DecalResolveCameraPosWS.xyz);
            fade *= (1.0f - saturate((camDist - mat.fadeDistanceParams.x) * mat.fadeDistanceParams.y));
        }

        float4 instTint = VividDecalUnpackTintColor(inst.packedTintColor);
        fade *= instTint.a;

        UNITY_BRANCH
        if (fade <= 1e-4f)
            continue;

        // UV & analytic/hardware gradients.
        float2 rawUv = positionDS.xz + 0.5f;
        float2 uv = rawUv * mat.uvScaleBias.xy + mat.uvScaleBias.zw;
        float2 uvDdx = VividTransformWorldDirToDecal(inst, positionWSDdx).xz * mat.uvScaleBias.xy;
        float2 uvDdy = VividTransformWorldDirToDecal(inst, positionWSDdy).xz * mat.uvScaleBias.xy;

        float4 baseSample = VividDecalSampleColorGrad(texturesEnabled, mat.textureIndices.x, uv, uvDdx, uvDdy, 1.0f.xxxx);

        float opacity = saturate(fade * mat.baseColor.a * baseSample.a);
        UNITY_BRANCH
        if (opacity <= 1e-4f)
            continue;

        acc.hasAnyEffect = true;

        float3 decalAlbedo = mat.baseColor.rgb * instTint.rgb * baseSample.rgb;
        uint blendMode = VividDecalGetBlendMode(mat.flagsAndWriteMask);
        uint writeMask = VividDecalGetChannelWriteMask(mat.flagsAndWriteMask);
        uint texFlags = VividDecalGetTextureFlags(mat.flagsAndWriteMask);

        // Sample ORM or legacy separate Metallic/Roughness maps only if needed.
        float decalAo = 1.0f;
        float decalRoughness = saturate(mat.materialParams.y);
        float decalMetallic = saturate(mat.materialParams.x);
        float3 decalEmissive = mat.emissiveAndAo.rgb;

        bool needOrm = (writeMask & (VIVID_DECAL_WRITE_ROUGHNESS | VIVID_DECAL_WRITE_METALLIC | VIVID_DECAL_WRITE_AO)) != 0u;
        if (needOrm && texturesEnabled)
        {
            if ((texFlags & VIVID_DECAL_TEXFLAG_SEPARATE_METALLIC_ROUGHNESS) != 0u)
            {
                if (mat.textureIndices.z != VIVID_DECAL_INVALID_TEXTURE_INDEX)
                {
                    decalMetallic = saturate(VividDecalSampleLinearGrad(texturesEnabled, mat.textureIndices.z, uv, uvDdx, uvDdy, float4(decalMetallic, 0, 0, 1)).r);
                }
                if (mat.textureIndices.w != VIVID_DECAL_INVALID_TEXTURE_INDEX)
                {
                    decalRoughness = saturate(VividDecalSampleLinearGrad(texturesEnabled, mat.textureIndices.w, uv, uvDdx, uvDdy, float4(decalRoughness, 0, 0, 1)).r);
                }
            }
            else if (mat.textureIndices.z != VIVID_DECAL_INVALID_TEXTURE_INDEX)
            {
                float4 orm = VividDecalSampleLinearGrad(texturesEnabled, mat.textureIndices.z, uv, uvDdx, uvDdy, float4(1.0f, 1.0f, 1.0f, 1.0f));
                decalAo = lerp(1.0f, saturate(orm.r), saturate(mat.emissiveAndAo.a));
                decalRoughness = saturate(orm.g * mat.materialParams.y);
                decalMetallic = saturate(orm.b * mat.materialParams.x);
            }
        }

        if ((writeMask & VIVID_DECAL_WRITE_EMISSIVE) != 0u)
        {
            if (texturesEnabled
                && (texFlags & VIVID_DECAL_TEXFLAG_SEPARATE_METALLIC_ROUGHNESS) == 0u
                && mat.textureIndices.w != VIVID_DECAL_INVALID_TEXTURE_INDEX)
            {
                decalEmissive *= VividDecalSampleColorGrad(texturesEnabled, mat.textureIndices.w, uv, uvDdx, uvDdy, 1.0f.xxxx).rgb;
            }
            acc.emissiveAdd += max(decalEmissive, 0.0f) * opacity;
        }

        if (blendMode == VIVID_DECAL_BLEND_MODE_EMISSIVE_ADDITIVE)
        {
            if ((writeMask & VIVID_DECAL_WRITE_EMISSIVE) == 0u)
            {
                acc.emissiveAdd += max(decalAlbedo, 0.0f) * opacity;
            }
            continue;
        }

        if (blendMode == VIVID_DECAL_BLEND_MODE_STAIN)
        {
            if ((writeMask & VIVID_DECAL_WRITE_BASE_COLOR) != 0u)
            {
                acc.stainMultiplier *= lerp(1.0f.xxx, decalAlbedo, opacity);
            }
        }
        else if (blendMode == VIVID_DECAL_BLEND_MODE_WETNESS)
        {
            // Realistic wet porous darkening + water film coat injection.
            float wetness = saturate(opacity * max(mat.materialParams.w, 0.001f));
            acc.stainMultiplier *= lerp(1.0f.xxx, lerp(1.0f.xxx, 0.45f.xxx, wetness), opacity);
            float prevCoatWeight = acc.wetnessCoatWeight;
            float newCoatWeight = saturate(opacity * mat.materialParams.w);
            float coatRough = saturate(mat.fadeAndCoatParams.x);
            acc.wetnessCoatRoughness = prevCoatWeight > 1e-5f
                ? lerp(acc.wetnessCoatRoughness, coatRough, opacity)
                : coatRough;
            acc.wetnessCoatWeight = max(prevCoatWeight, newCoatWeight);
        }
        else // VIVID_DECAL_BLEND_MODE_STANDARD
        {
            if ((writeMask & VIVID_DECAL_WRITE_BASE_COLOR) != 0u)
            {
                float prevWeight = acc.baseColorWeight;
                float nextWeight = 1.0f - (1.0f - prevWeight) * (1.0f - opacity);
                if (nextWeight > 1e-5f)
                {
                    acc.baseColor = (acc.baseColor * prevWeight * (1.0f - opacity) + decalAlbedo * opacity) / nextWeight;
                }
                acc.baseColorWeight = nextWeight;
                acc.opaqueCoverage = 1.0f - (1.0f - acc.opaqueCoverage) * (1.0f - opacity);
            }

            if ((writeMask & VIVID_DECAL_WRITE_WETNESS_COAT) != 0u && mat.materialParams.w > 1e-4f)
            {
                float prevCoatWeight = acc.wetnessCoatWeight;
                float newCoatWeight = saturate(opacity * mat.materialParams.w);
                float coatRough = saturate(mat.fadeAndCoatParams.x);
                acc.wetnessCoatRoughness = prevCoatWeight > 1e-5f
                    ? lerp(acc.wetnessCoatRoughness, coatRough, opacity)
                    : coatRough;
                acc.wetnessCoatWeight = max(prevCoatWeight, newCoatWeight);
            }
        }

        if ((writeMask & VIVID_DECAL_WRITE_ROUGHNESS) != 0u)
        {
            float prevW = acc.roughnessWeight;
            float nextW = 1.0f - (1.0f - prevW) * (1.0f - opacity);
            if (nextW > 1e-5f)
                acc.roughness = (acc.roughness * prevW * (1.0f - opacity) + decalRoughness * opacity) / nextW;
            acc.roughnessWeight = nextW;
        }

        if ((writeMask & VIVID_DECAL_WRITE_METALLIC) != 0u)
        {
            float prevW = acc.metallicWeight;
            float nextW = 1.0f - (1.0f - prevW) * (1.0f - opacity);
            if (nextW > 1e-5f)
                acc.metallic = (acc.metallic * prevW * (1.0f - opacity) + decalMetallic * opacity) / nextW;
            acc.metallicWeight = nextW;
        }

        if ((writeMask & VIVID_DECAL_WRITE_AO) != 0u)
        {
            float prevW = acc.aoWeight;
            float nextW = 1.0f - (1.0f - prevW) * (1.0f - opacity);
            if (nextW > 1e-5f)
                acc.ao = (acc.ao * prevW * (1.0f - opacity) + decalAo * opacity) / nextW;
            acc.aoWeight = nextW;
        }

        if ((writeMask & VIVID_DECAL_WRITE_NORMAL) != 0u
            && texturesEnabled
            && mat.textureIndices.y != VIVID_DECAL_INVALID_TEXTURE_INDEX)
        {
            float3 decalNormalTS = VividDecalUnpackNormalTS(
                VividDecalSampleLinearGrad(texturesEnabled, mat.textureIndices.y, uv, uvDdx, uvDdy, float4(0.5f, 0.5f, 1.0f, 0.5f)),
                mat.materialParams.z);

            float3 blendedNormalWS;
            if ((writeMask & VIVID_DECAL_WRITE_NORMAL_OVERRIDE) != 0u)
            {
                float3 decalNormalWS = normalize(
                    decalRightWS * decalNormalTS.x
                    + decalForwardWS * decalNormalTS.y
                    + decalUpWS * decalNormalTS.z);
                blendedNormalWS = normalize(lerp(acc.normalWS, decalNormalWS, opacity));
            }
            else
            {
                // Surface-aligned detail normal perturbation (RNM-equivalent on curved base normal).
                float3 tangentS = decalRightWS - acc.normalWS * dot(decalRightWS, acc.normalWS);
                float tLenSq = dot(tangentS, tangentS);
                tangentS = tLenSq > 1e-6f ? (tangentS * rsqrt(tLenSq)) : decalRightWS;
                float3 bitangentS = cross(acc.normalWS, tangentS);
                if (dot(bitangentS, decalForwardWS) < 0.0f)
                    bitangentS = -bitangentS;

                float3 detailNormalWS = normalize(
                    tangentS * decalNormalTS.x
                    + bitangentS * decalNormalTS.y
                    + acc.normalWS * decalNormalTS.z);
                blendedNormalWS = normalize(lerp(acc.normalWS, detailNormalWS, opacity));
            }

            acc.normalWS = blendedNormalWS;
            acc.normalWeight = 1.0f - (1.0f - acc.normalWeight) * (1.0f - opacity);
        }
    }
}

void VividApplyDecalAccumulatorToOpenPBRV2(
    VividDecalAccumulator acc,
    inout VividOpenPBRV2Inputs v2,
    inout float ambientOcclusion)
{
    if (!acc.hasAnyEffect)
        return;

    // Apply stain/wetness porous darkening primarily to dielectric base color.
    float3 stainedBase = lerp(v2.core.baseColor * acc.stainMultiplier, v2.core.baseColor, saturate(v2.core.baseMetalness));
    v2.core.baseColor = lerp(stainedBase, acc.baseColor, acc.baseColorWeight);

    if (acc.metallicWeight > 0.0f)
        v2.core.baseMetalness = lerp(v2.core.baseMetalness, acc.metallic, acc.metallicWeight);

    if (acc.roughnessWeight > 0.0f)
        v2.core.specularRoughness = lerp(v2.core.specularRoughness, acc.roughness, acc.roughnessWeight);

    if (acc.normalWeight > 0.0f)
        v2.core.normalWS = VividSanitizeSurfaceSummaryNormal(acc.normalWS);

    if (acc.aoWeight > 0.0f)
        ambientOcclusion = lerp(ambientOcclusion, ambientOcclusion * acc.ao, acc.aoWeight);

    // Opaque decals naturally attenuate underlying Coat / Fuzz / Anisotropy / SSS layers.
    float invOpaque = saturate(1.0f - acc.opaqueCoverage);
    if (acc.opaqueCoverage > 1e-4f)
    {
        v2.coatWeight *= invOpaque;
        v2.fuzzWeight *= invOpaque;
        v2.specularAnisotropy *= invOpaque;
        v2.subsurfaceWeight *= invOpaque;
    }

    // Wetness coat injection (automatically promotes SingleSimple -> SingleComplex on write!).
    if (acc.wetnessCoatWeight > 1e-4f)
    {
        float prevCoat = v2.coatWeight;
        v2.coatWeight = saturate(max(prevCoat, acc.wetnessCoatWeight));
        v2.coatRoughness = prevCoat > 1e-4f
            ? lerp(v2.coatRoughness, acc.wetnessCoatRoughness, acc.wetnessCoatWeight)
            : acc.wetnessCoatRoughness;
        v2.coatIor = max(v2.coatIor, 1.333f);
        if (prevCoat <= 1e-4f)
        {
            v2.coatColor = 1.0f.xxx;
            v2.coatDarkening = 1.0f;
            v2.coatNormalWS = v2.core.normalWS;
            v2.hasIndependentCoatNormal = 0u;
        }
    }

    // Additive HDR emissive integration.
    if (any(acc.emissiveAdd > 1e-5f))
    {
        float3 totalEmission = max(v2.core.emissionColor * v2.core.emissionLuminance, 0.0f) + acc.emissiveAdd;
        float maxComp = max(totalEmission.r, max(totalEmission.g, totalEmission.b));
        if (maxComp > 1e-5f)
        {
            v2.core.emissionLuminance = maxComp;
            v2.core.emissionColor = saturate(totalEmission / maxComp);
        }
    }
}

void VividApplyDecalAccumulatorToSurfaceSummary(
    VividDecalAccumulator acc,
    inout VividSurfaceSummaryData summary)
{
    if (!acc.hasAnyEffect)
        return;

    float approxMetalness = saturate(max(summary.specularF0.r, max(summary.specularF0.g, summary.specularF0.b)) > 0.16f ? 1.0f : 0.0f);
    float3 approxBaseColor = lerp(summary.diffuseAlbedo, summary.specularF0, approxMetalness);
    float3 stainedBase = lerp(approxBaseColor * acc.stainMultiplier, approxBaseColor, approxMetalness);
    float3 blendedBase = lerp(stainedBase, acc.baseColor, acc.baseColorWeight);
    float targetMetal = acc.metallicWeight > 0.0f ? lerp(approxMetalness, acc.metallic, acc.metallicWeight) : approxMetalness;

    summary.diffuseAlbedo = blendedBase * (1.0f - targetMetal);
    if (acc.baseColorWeight > 0.0f || acc.metallicWeight > 0.0f)
    {
        float3 targetF0 = lerp(0.04f.xxx, blendedBase, targetMetal);
        summary.specularF0 = lerp(summary.specularF0, targetF0, max(acc.baseColorWeight, acc.metallicWeight));
    }
    if (acc.roughnessWeight > 0.0f)
        summary.perceptualRoughness = lerp(summary.perceptualRoughness, acc.roughness, acc.roughnessWeight);
    if (acc.wetnessCoatWeight > 1e-4f)
        summary.perceptualRoughness = lerp(summary.perceptualRoughness, min(summary.perceptualRoughness, acc.wetnessCoatRoughness), acc.wetnessCoatWeight);
    if (acc.normalWeight > 0.0f)
        summary.normalWS = VividSanitizeSurfaceSummaryNormal(acc.normalWS);
    if (acc.aoWeight > 0.0f)
        summary.ambientOcclusion = lerp(summary.ambientOcclusion, summary.ambientOcclusion * acc.ao, acc.aoWeight);
    summary.emissive = summary.emissive * saturate(1.0f - acc.opaqueCoverage) + acc.emissiveAdd;
}

#endif // VIVIDRP_CLUSTERED_DECAL_CORE_INCLUDED
