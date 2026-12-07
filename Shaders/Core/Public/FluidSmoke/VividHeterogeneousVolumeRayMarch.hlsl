#ifndef VIVID_HETEROGENEOUS_VOLUME_RAY_MARCH_INCLUDED
#define VIVID_HETEROGENEOUS_VOLUME_RAY_MARCH_INCLUDED

// ============================================================================
// Verbatim Logic Port of UE 5.7.4 HeterogeneousVolumes Raymarching & Lighting:
//   - HeterogeneousVolumesTracingUtils.ush            (SHA256: 60C73D64425091B7)
//   - HeterogeneousVolumesRayMarchingTypes.ush        (SHA256: DE5CAECB74522BF6)
//   - HeterogeneousVolumesTransmittanceVolumeUtils.ush(SHA256: A7FE86F82401A6E3)
//   - HeterogeneousVolumesRayMarchingUtils.ush        (SHA256: 9288C51DB9697947)
//
// Deviation Log vs UE 5.7.4:
//   1. Coordinate & units: Unity Y-up, meters (MaxTraceDistance = 300.0 m vs UE 30000 cm;
//      Extinction is 1/m so Extinction * StepSize is dimensionless optical depth).
//   2. Volume sampling backend: FVolumeSampleContext samples VividRP FluidSmoke 3D DensityTemp
//      texture directly (preserving UE SampleExtinction/SampleAlbedo/SampleEmission hooks
//      for future SVT / Slab volume materials).
//   3. Hard-surface shadows: uses VividRP VividSampleDirectionalVSMWorldSpaceChecked (0 bias)
//      + optional GlobalSDF fallback (matching VividRP VolumetricFog.compute).
//   4. Indirect lighting: samples VividRP SkyLight SH (_HVAmbientProbeBuffer) instead of Lumen
//      TranslucencyGIVolume (with UE 4*PI isotropic phase factor for LightingCache parity).
//   5. Fog fusion: FOG_INSCATTERING_MODE_LINEAR_APPROX uses VividEvaluateEnvironmentAerialPerspectiveAndFog
//      (already a UE 5.7.4 HeightFog + VolumetricFog + AP parity port).
// ============================================================================

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/PunctualLightCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightFetch.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividParticipatingMediaCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividFluidSmokeTypes.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/SparseVolume/VividSparseVolumeSampling.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"

#define VIVID_HV_MAX_DIRECTIONAL_LIGHTS 4u
#define VIVID_HV_MAX_PUNCTUAL_LIGHTS    64u

// Volume density/temperature & lighting cache bindings
Texture3D<float2> _FluidDensityTemp;
Texture3D<float>  _HVExistenceMask;
Texture3D<float4> _HVLightingCache;

// ============================================================================
// Thin Accessors mirroring UE HeterogeneousVolumesLiveShadingPipeline.usf
// ============================================================================

float4x4 VividHVGetLocalToWorld()          { return _HVLocalToWorld; }
float4x4 VividHVGetWorldToLocal()          { return _HVWorldToLocal; }
float3   VividHVGetLocalBoundsOrigin()     { return _HVLocalBoundsOriginAndScale.xyz; }
float3   VividHVGetLocalBoundsExtent()     { return _HVLocalBoundsExtentAndStepFactor.xyz; }
float3   VividHVGetVolumeResolution()      { return _HVVolumeResolutionAndShadowStep.xyz; }
float3   VividHVGetLightingCacheRes()      { return _HVLightingCacheResAndMaxTrace.xyz; }
float    VividHVGetStepFactor()            { return _HVLocalBoundsExtentAndStepFactor.w; }
float    VividHVGetShadowStepFactor()      { return _HVVolumeResolutionAndShadowStep.w; }
float    VividHVGetMaxTraceDistance()      { return _HVLightingCacheResAndMaxTrace.w; }
float    VividHVGetStepSize()              { return _HVRayParams.x; }
float    VividHVGetShadowStepSize()        { return _HVRayParams.y; }
float    VividHVGetMaxShadowTraceDist()    { return _HVRayParams.z; }
float    VividHVGetLightingCacheVoxelBias(){ return _HVRayParams.w; }
float    VividHVGetIndirectFactor()        { return _HVScatteringParams.z; }
int      VividHVGetFogInscatteringMode()   { return (int)(_HVFogAndFilterParams.x + 0.5f); }
bool     VividHVHasFlag(uint flag)         { return (_HVIntegerParams.y & flag) != 0u; }
float    VividHVGetLodMipLevel()           { return max(_HVReserved.x, 0.0f); }
float    VividHVGetLodStepScale()          { return max(_HVReserved.y, 1.0f); }

// ============================================================================
// Verbatim UE HeterogeneousVolumesTracingUtils.ush: IntersectAABB
// ============================================================================

float2 VividHVIntersectAABB(
    float3 RayOrigin,
    float3 RayDirection,
    float RayTMin,
    float RayTMax,
    float3 BoxMin,
    float3 BoxMax)
{
    float3 InvRayDir = rcp(RayDirection);
    float3 FirstPlaneIntersections = (BoxMin - RayOrigin) * InvRayDir;
    float3 SecondPlaneIntersections = (BoxMax - RayOrigin) * InvRayDir;
    float3 ClosestPlaneIntersections = min(FirstPlaneIntersections, SecondPlaneIntersections);
    float3 FurthestPlaneIntersections = max(FirstPlaneIntersections, SecondPlaneIntersections);

    float2 BoxIntersections;
    BoxIntersections.x = max(ClosestPlaneIntersections.x, max(ClosestPlaneIntersections.y, ClosestPlaneIntersections.z));
    BoxIntersections.y = min(FurthestPlaneIntersections.x, min(FurthestPlaneIntersections.y, FurthestPlaneIntersections.z));
    return float2(max(BoxIntersections.x, RayTMin), min(BoxIntersections.y, RayTMax));
}

// ============================================================================
// Volume Material Sample Context (FluidSmoke Backend -> Future SVT / Slab Hook)
// ============================================================================

struct FVividVolumeSampleContext
{
    float3 LocalPosition;
    float3 WorldPosition;
    float3 UVW;
    float  Density;
    float  Temperature;
    float  MipLevel;
};

float2 VividHVSampleMediumDensityTemperature(float3 uvw, float mipLevel)
{
    if (VividHVHasFlag(VIVID_HV_FLAG_USE_SPARSE_VOLUME))
        return VividSVTSampleDensityTemperature(uvw, mipLevel);

    return _FluidDensityTemp.SampleLevel(sampler_LinearClamp, uvw, mipLevel);
}

FVividVolumeSampleContext VividHVCreateVolumeSampleContext(float3 LocalPosition, float3 WorldPosition, float MipLevel)
{
    FVividVolumeSampleContext ctx;
    ctx.LocalPosition = LocalPosition;
    ctx.WorldPosition = WorldPosition;
    ctx.MipLevel = MipLevel;

    float3 boundsMin = VividHVGetLocalBoundsOrigin() - VividHVGetLocalBoundsExtent();
    float3 invBoundsSize = rcp(max(2.0f * VividHVGetLocalBoundsExtent(), 1e-5f));
    ctx.UVW = (LocalPosition - boundsMin) * invBoundsSize;

    if (any(ctx.UVW < 0.0f) || any(ctx.UVW > 1.0f))
    {
        ctx.Density = 0.0f;
        ctx.Temperature = 0.0f;
    }
    else
    {
        float2 dt = VividHVSampleMediumDensityTemperature(ctx.UVW, MipLevel);
        ctx.Density = max(dt.x, 0.0f);
        ctx.Temperature = dt.y;
    }

    return ctx;
}

float3 VividHVSampleExtinction(in FVividVolumeSampleContext Context)
{
    float ext = clamp(Context.Density * _HVAlbedoAndExtinction.w, 0.0f, 65000.0f);
    return float3(ext, ext, ext);
}

float3 VividHVSampleAlbedo(in FVividVolumeSampleContext Context)
{
    return saturate(_HVAlbedoAndExtinction.rgb);
}

float3 VividHVSampleEmission(in FVividVolumeSampleContext Context)
{
    float tempScale = _HVEmissionAndTempScale.w;
    if (tempScale <= 1e-6f)
        return 0.0f;

    float tempExcess = max(Context.Temperature - _HVScatteringParams.y, 0.0f);
    float emissionIntensity = tempExcess * tempScale * saturate(Context.Density);
    return clamp(_HVEmissionAndTempScale.rgb * emissionIntensity, 0.0f, 65000.0f);
}

// ============================================================================
// Verbatim UE HeterogeneousVolumesRayMarchingTypes.ush
// ============================================================================

struct FVividRayMarchingContext
{
    float3 LocalRayOrigin;
    float3 LocalRayDirection;
    float  LocalRayTMin;
    float  LocalRayTMax;

    float3 WorldRayOrigin;
    float3 WorldRayDirection;
    float  LocalToWorldScale;

    float  Jitter;
    float  StepSize;
    uint   MaxStepCount;
    float  MipLevel;

    bool   bApplyEmissionAndTransmittance;
    bool   bApplyDirectLighting;
    bool   bApplyShadowTransmittance;

    float  LocalScatterT0;
    float  LocalScatterT1;
    float3 Transmittance0;
};

FVividRayMarchingContext VividHVCreateRayMarchingContext(
    float3 LocalRayOrigin,
    float3 LocalRayDirection,
    float  LocalRayTMin,
    float  LocalRayTMax,
    float3 WorldRayOrigin,
    float3 WorldRayDirection,
    float  Jitter,
    float  StepSize,
    uint   MaxStepCount,
    bool   bApplyEmissionAndTransmittance,
    bool   bApplyDirectLighting,
    bool   bApplyShadowTransmittance)
{
    FVividRayMarchingContext ctx = (FVividRayMarchingContext)0;
    ctx.LocalRayOrigin = LocalRayOrigin;
    ctx.LocalRayDirection = LocalRayDirection;
    ctx.LocalRayTMin = LocalRayTMin;
    ctx.LocalRayTMax = LocalRayTMax;
    ctx.WorldRayOrigin = WorldRayOrigin;
    ctx.WorldRayDirection = WorldRayDirection;
    ctx.Jitter = Jitter;
    ctx.StepSize = StepSize;
    ctx.MaxStepCount = MaxStepCount;
    ctx.bApplyEmissionAndTransmittance = bApplyEmissionAndTransmittance;
    ctx.bApplyDirectLighting = bApplyDirectLighting;
    ctx.bApplyShadowTransmittance = bApplyShadowTransmittance;

    float3 LocalRayHit = LocalRayOrigin + LocalRayDirection * LocalRayTMax;
    float3 WorldRayHit = mul(VividHVGetLocalToWorld(), float4(LocalRayHit, 1.0f)).xyz;
    float WorldRayTMax = length(WorldRayHit - WorldRayOrigin);
    ctx.LocalToWorldScale = LocalRayTMax > 1e-6f ? (WorldRayTMax / LocalRayTMax) : 1.0f;
    ctx.MipLevel = VividHVGetLodMipLevel();
    return ctx;
}

// Verbatim UE CalcStepSize (HeterogeneousVolumesRayMarchingTypes.ush:146-157)
// Note: in VividRP meter space, floor clamp is 0.001 m (vs UE 0.01 cm = 0.0001 m) to support crisp fine grids safely.
float VividHVCalcStepSize(float3 LocalRayDirection, float LocalStepSize, float LocalStepFactor)
{
    if (LocalStepSize <= 0.0f)
    {
        // Note: full box width is 2 * Extent; UE divides Extent / Res (half-voxel Nyquist step).
        float3 VoxelSize = VividHVGetLocalBoundsExtent() / max(VividHVGetVolumeResolution(), 1.0f);
        float3 SafeDir = max(abs(LocalRayDirection), 1e-5f);
        float3 tValues = VoxelSize / SafeDir;
        float VoxelStepSize = min(tValues.x, min(tValues.y, tValues.z));
        LocalStepSize = VoxelStepSize * LocalStepFactor * VividHVGetLodStepScale();
    }
    return max(LocalStepSize, 0.002f);
}

float VividHVCalcStepSize(float3 LocalRayDirection)
{
    return VividHVCalcStepSize(LocalRayDirection, VividHVGetStepSize(), VividHVGetStepFactor());
}

float VividHVCalcShadowStepSize(float3 LocalRayDirection)
{
    return VividHVCalcStepSize(LocalRayDirection, VividHVGetShadowStepSize(), VividHVGetShadowStepFactor());
}

// Verbatim UE RecalculateStepSize & CalcStepCount (HeterogeneousVolumesRayMarchingTypes.ush:173-190)
float VividHVRecalculateStepSize(inout FVividRayMarchingContext Context)
{
    float DiagonalLength = length(2.0f * VividHVGetLocalBoundsExtent());
    uint MaxSteps = (uint)max(DiagonalLength / max(Context.StepSize, 1e-5f), 1.0f);
    float StepSize = (MaxSteps > Context.MaxStepCount) ? (DiagonalLength / max((float)Context.MaxStepCount, 1.0f)) : Context.StepSize;
    return max(StepSize, 1e-4f);
}

uint VividHVCalcStepCount(inout FVividRayMarchingContext Context)
{
    Context.StepSize = VividHVRecalculateStepSize(Context);
    float HitSpan = abs(Context.LocalRayTMax - Context.LocalRayTMin);
    return (uint)max(ceil(HitSpan / Context.StepSize), 1.0f);
}

// Verbatim UE CalcShadowBias (HeterogeneousVolumesRayMarchingUtils.ush:57-70)
float VividHVCalcShadowBias()
{
    float3 CacheRes = VividHVGetLightingCacheRes();
    if (all(CacheRes > 0.0f))
    {
        float3 VolumeBounds = 2.0f * VividHVGetLocalBoundsExtent();
        float3 VoxelSize = VolumeBounds * rcp(CacheRes);
        float VoxelDiagonal = length(VoxelSize);
        return VoxelDiagonal * VividHVGetLightingCacheVoxelBias();
    }
    return 0.0f;
}

float3 VividHVSampleLightingCache(float3 UVW, float MipLevel)
{
    return _HVLightingCache.SampleLevel(sampler_LinearClamp, UVW, MipLevel).rgb;
}

// ============================================================================
// Verbatim UE Transmittance Self-Shadow Raymarch (HeterogeneousVolumesRayMarchingUtils.ush:117-254)
// ============================================================================

void VividHVRayMarchTransmittance(
    inout FVividRayMarchingContext RayMarchingContext,
    uint StepCount,
    inout float3 Transmittance)
{
    for (uint StepIndex = 0u; StepIndex < StepCount; ++StepIndex)
    {
        float LocalHitT = RayMarchingContext.LocalRayTMin + RayMarchingContext.StepSize * (RayMarchingContext.Jitter + StepIndex);
        float3 LocalPosition = RayMarchingContext.LocalRayOrigin + RayMarchingContext.LocalRayDirection * LocalHitT;
        float3 WorldPosition = RayMarchingContext.WorldRayOrigin + RayMarchingContext.WorldRayDirection * (LocalHitT * RayMarchingContext.LocalToWorldScale);

        FVividVolumeSampleContext SampleContext = VividHVCreateVolumeSampleContext(LocalPosition, WorldPosition, RayMarchingContext.MipLevel);
        float3 Extinction = VividHVSampleExtinction(SampleContext);
        Transmittance *= exp(-Extinction * RayMarchingContext.StepSize);

        const float Epsilon = 1.0e-7f;
        if (all(Transmittance < Epsilon))
        {
            Transmittance = 0.0f;
            break;
        }
    }
}

float3 VividHVComputeSelfShadowTransmittance(
    float3 WorldRayOrigin,
    float3 ToLight,
    uint MaxStepCount)
{
    float3 Transmittance = 1.0f;
    float3 WorldRayEnd = WorldRayOrigin + ToLight;
    float3 WorldRayDirection = SafeNormalize(ToLight);

    float3 LocalRayOrigin = mul(VividHVGetWorldToLocal(), float4(WorldRayOrigin, 1.0f)).xyz;
    float3 LocalRayEnd = mul(VividHVGetWorldToLocal(), float4(WorldRayEnd, 1.0f)).xyz;
    float3 LocalRayDelta = LocalRayEnd - LocalRayOrigin;
    float LocalRayTMax = length(LocalRayDelta);
    if (LocalRayTMax <= 1e-5f)
        return 1.0f;

    float3 LocalRayDirection = LocalRayDelta / LocalRayTMax;
    float3 LocalBoundsMin = VividHVGetLocalBoundsOrigin() - VividHVGetLocalBoundsExtent();
    float3 LocalBoundsMax = VividHVGetLocalBoundsOrigin() + VividHVGetLocalBoundsExtent();

    float2 HitT = VividHVIntersectAABB(LocalRayOrigin, LocalRayDirection, 0.0f, LocalRayTMax, LocalBoundsMin, LocalBoundsMax);
    float HitSpan = HitT.y - HitT.x;
    if (HitSpan > 0.0f)
    {
        const float ShadowBiasJitter = 0.5f;
        float ShadowStepSize = VividHVCalcShadowStepSize(LocalRayDirection);

        FVividRayMarchingContext ShadowCtx = VividHVCreateRayMarchingContext(
            LocalRayOrigin,
            LocalRayDirection,
            HitT.x,
            HitT.y,
            WorldRayOrigin,
            WorldRayDirection,
            ShadowBiasJitter,
            ShadowStepSize,
            MaxStepCount,
            false,
            false,
            false);

        uint StepCount = VividHVCalcStepCount(ShadowCtx);
        VividHVRayMarchTransmittance(ShadowCtx, StepCount, Transmittance);
    }

    return Transmittance;
}

// ============================================================================
// LightingCache Inscattering Evaluation (Directional + VSM + Local Punctual + SkyLight SH)
// Mirrors UE ComputeInscattering + ComputeIndirectInscattering (RayMarchingUtils.ush:256-323)
// ============================================================================

float3 VividHVComputeAllLightsInscattering(
    float3 WorldPosition,
    uint MaxShadowStepCount,
    float WorldShadowBias,
    bool bApplyShadowTransmittance,
    bool bHasVsm)
{
    float3 TotalInscattering = 0.0f;
    float volScatIntensity = max(_HVScatteringParams.w, 0.0f);

    // 1. Directional Lights (VividLight::Directionals + world-space VSM + volume self-shadow)
    VividDirectionalLightRange dirLights = VividLight::Directionals(VIVID_HV_MAX_DIRECTIONAL_LIGHTS);
    DirectionalLightData dirLight;
    uint dIdx;
    [loop]
    while (dirLights.Next(dirLight, dIdx))
    {
        if (dirLight.affectVolumetric == 0u || dirLight.volumetricDimmer <= 0.0f)
            continue;

        float3 L = SafeNormalize(dirLight.directionWS);
        float hardShadow = 1.0f;
        if (bHasVsm && dirLights.IsMain(dIdx) && dirLight.shadowStrength > 0.0f)
        {
            bool hitFineVsm = false;
            float rawShadow = VividSampleDirectionalVSMWorldSpaceChecked(WorldPosition, L, 0.0f, 0.0f, hitFineVsm);
            hardShadow = lerp(1.0f, rawShadow, saturate(dirLight.shadowStrength * dirLight.volumetricShadowDimmer));
        }

        float3 lightContrib = max(dirLight.color, 0.0f) * (dirLight.volumetricDimmer * volScatIntensity * hardShadow);
        if (any(lightContrib > 0.0f) && bApplyShadowTransmittance)
        {
            float3 biasedPos = WorldPosition + L * WorldShadowBias;
            lightContrib *= VividHVComputeSelfShadowTransmittance(biasedPos, L * VividHVGetMaxShadowTraceDist(), MaxShadowStepCount);
        }

        TotalInscattering += lightContrib;
    }

    // 2. Fallback standalone directional light (when VividLight directional buffer is empty, e.g., standalone render verification)
    if (dirLights.count == 0u && _HVDirLightColorAndIntensity.w > 0.5f)
    {
        float3 L = SafeNormalize(_HVDirLightDirAndPad.xyz);
        float3 lightContrib = max(_HVDirLightColorAndIntensity.rgb, 0.0f) * volScatIntensity;
        if (any(lightContrib > 0.0f) && bApplyShadowTransmittance)
        {
            float3 biasedPos = WorldPosition + L * WorldShadowBias;
            lightContrib *= VividHVComputeSelfShadowTransmittance(biasedPos, L * VividHVGetMaxShadowTraceDist(), MaxShadowStepCount);
        }
        TotalInscattering += lightContrib;
    }

    // 3. Local Punctual Lights (Point & Spot from VividRP resident pool)
    VividVisibleLocalLightRange visibleLocals = VividLight::VisibleLocals(VIVID_HV_MAX_PUNCTUAL_LIGHTS);
    if (visibleLocals.HasAny())
    {
        float3 cacheVoxel = (2.0f * VividHVGetLocalBoundsExtent()) * rcp(max(VividHVGetLightingCacheRes(), 1.0f));
        float distBiasSqr = max(length(cacheVoxel) * 0.5f, 0.05f);
        distBiasSqr *= distBiasSqr;

        PunctualLightData pLight;
        [loop]
        while (visibleLocals.NextVolumetricPunctual(pLight))
        {
            float3 toLightDir;
            float4 distances;
            GetVividPunctualLightVectors(WorldPosition, pLight, toLightDir, distances);
            if (distances.x >= pLight.range || distances.y <= 1e-6f)
                continue;

            distances.z = rsqrt(distances.y + max(pLight.shapeRadiusSquared, distBiasSqr));
            float atten = VividPunctualLightAttenuationWithDistanceModification(pLight, WorldPosition - pLight.positionWS, distances);
            if (atten <= 0.0f)
                continue;

            float3 lightContrib = max(pLight.color, 0.0f) * (pLight.volumetricDimmer * volScatIntensity * atten);
            if (any(lightContrib > 0.0f) && bApplyShadowTransmittance)
            {
                float3 toLightVec = pLight.positionWS - WorldPosition;
                float distToLight = length(toLightVec);
                if (distToLight > WorldShadowBias)
                {
                    float3 biasedPos = WorldPosition + toLightDir * WorldShadowBias;
                    lightContrib *= VividHVComputeSelfShadowTransmittance(biasedPos, toLightDir * (distToLight - WorldShadowBias), MaxShadowStepCount);
                }
            }

            TotalInscattering += lightContrib;
        }
    }

    // 4. Indirect SkyLight Ambient SH (UE ComputeIndirectInscattering + IsotropicPhaseRcp = 4*PI)
    float indirectFactor = VividHVGetIndirectFactor();
    if (indirectFactor > 1e-5f)
    {
        // Evaluate isotropic average irradiance from SkyLight SH L0 + gentle upward bias
        float3 skyIrradiance = max(SampleSH9(_VividEnvAmbientProbeBuffer, float3(0.0f, 1.0f, 0.0f)), 0.0f) * (1.0f / PI);
        float3 indirectInscattering = skyIrradiance * indirectFactor;
        // Phase is applied as IsotropicPhase = 1/(4*PI) during RayMarchSingleScattering; compensate by 4*PI (UE RayMarchingUtils.ush:318-319).
        TotalInscattering += indirectInscattering * (4.0f * PI);
    }

    return TotalInscattering;
}

// ============================================================================
// Verbatim UE RayMarchSingleScattering (HeterogeneousVolumesRayMarchingUtils.ush:358-598)
// ============================================================================

void VividHVRayMarchSingleScattering(
    inout FVividRayMarchingContext RayMarchingContext,
    float2 ViewPixelCoord,
    uint StepCount,
    inout float LocalScatterTMin,
    inout float3 Radiance,
    inout float3 Transmittance)
{
    LocalScatterTMin = RayMarchingContext.LocalRayTMax;

    float3 FogRadiance = 0.0f;
    float3 PrevTransmittance = Transmittance;
    float4 PrevCombinedFog = 0.0f;
    float WorldFogHitT[2];
    WorldFogHitT[0] = RayMarchingContext.LocalRayTMin * RayMarchingContext.LocalToWorldScale;
    WorldFogHitT[1] = RayMarchingContext.LocalRayTMax * RayMarchingContext.LocalToWorldScale;

    float4 FogHitRadiance[2];
    FogHitRadiance[0] = float4(0.0f, 0.0f, 0.0f, 1.0f);
    FogHitRadiance[1] = float4(0.0f, 0.0f, 0.0f, 1.0f);

    float preExposure = VividGetPreExposure();
    float oneOverPreExposure = rcp(max(preExposure, 1e-6f));

    int fogMode = VividHVGetFogInscatteringMode();
    if (fogMode == VIVID_HV_FOG_INSCATTERING_LINEAR_APPROX)
    {
        [unroll]
        for (int i = 0; i < 2; ++i)
        {
            float3 WorldPos = RayMarchingContext.WorldRayOrigin + RayMarchingContext.WorldRayDirection * WorldFogHitT[i];
            float4 envFogPreExp = VividEvaluateEnvironmentAerialPerspectiveAndFog(WorldPos, ViewPixelCoord);
            // Convert to un-exposed radiance to match UE Radiance space inside RayMarchSingleScattering
            FogHitRadiance[i] = float4(envFogPreExp.rgb * oneOverPreExposure, envFogPreExp.a);
        }
    }

    float StepSize = RayMarchingContext.StepSize;
    float JitterSize = StepSize * RayMarchingContext.Jitter;
    float3 LocalBoundsMin = VividHVGetLocalBoundsOrigin() - VividHVGetLocalBoundsExtent();
    float3 InvBoundsSize = rcp(max(2.0f * VividHVGetLocalBoundsExtent(), 1e-5f));
    bool bUseLightingCache = VividHVHasFlag(VIVID_HV_FLAG_USE_LIGHTING_CACHE);
    float WorldShadowBias = VividHVCalcShadowBias();
    bool bHasVsm = (_HVIntegerParams.w != 0u);

    // Optional Henyey-Greenstein phase ratio relative to isotropic 1/(4*PI) when user sets scatteringPhaseG != 0
    float phaseG = _HVScatteringParams.x;
    float phaseRatio = 1.0f;
    if (abs(phaseG) > 1e-4f && _HVDirLightColorAndIntensity.w > 0.5f)
    {
        float3 L = SafeNormalize(_HVDirLightDirAndPad.xyz);
        float cosTheta = dot(L, -RayMarchingContext.WorldRayDirection);
        phaseRatio = VividHenyeyGreensteinPhase(phaseG, cosTheta) * (4.0f * PI);
    }

    bool bFirstScatterEvent = true;

    [loop]
    for (uint StepIndex = 0u; StepIndex < StepCount; ++StepIndex)
    {
        float LocalHitT = RayMarchingContext.LocalRayTMin + RayMarchingContext.StepSize * (RayMarchingContext.Jitter + StepIndex);
        if (StepIndex == StepCount - 1u)
        {
            float UnjitteredLocalHitT = LocalHitT - JitterSize;
            StepSize = max(RayMarchingContext.LocalRayTMax - UnjitteredLocalHitT, 0.0f);
        }

        float WorldHitT = LocalHitT * RayMarchingContext.LocalToWorldScale;
        float3 LocalPosition = RayMarchingContext.LocalRayOrigin + RayMarchingContext.LocalRayDirection * LocalHitT;
        float3 WorldPosition = RayMarchingContext.WorldRayOrigin + RayMarchingContext.WorldRayDirection * WorldHitT;

        FVividVolumeSampleContext SampleContext = VividHVCreateVolumeSampleContext(LocalPosition, WorldPosition, RayMarchingContext.MipLevel);

        if (RayMarchingContext.bApplyEmissionAndTransmittance)
        {
            float3 Emission = VividHVSampleEmission(SampleContext);
            Radiance += Emission * StepSize * Transmittance;
        }

        float3 Extinction = VividHVSampleExtinction(SampleContext);
        if (RayMarchingContext.bApplyDirectLighting && any(Extinction > 0.0f))
        {
            float3 RadianceSample = 0.0f;
            float3 Albedo = VividHVSampleAlbedo(SampleContext);
            if (any(Albedo > 0.0f))
            {
                float3 Inscattering;
                if (bUseLightingCache)
                {
                    float3 CacheUVW = saturate((LocalPosition - LocalBoundsMin) * InvBoundsSize);
                    Inscattering = VividHVSampleLightingCache(CacheUVW, 0.0f) * oneOverPreExposure;
                }
                else
                {
                    Inscattering = VividHVComputeAllLightsInscattering(
                        WorldPosition,
                        RayMarchingContext.MaxStepCount,
                        WorldShadowBias,
                        RayMarchingContext.bApplyShadowTransmittance,
                        bHasVsm);
                }

                float3 ScatteringCoefficient = Albedo * Extinction;
                const float IsotropicPhase = 1.0f / (4.0f * PI);
                RadianceSample = Inscattering * ScatteringCoefficient * (IsotropicPhase * phaseRatio) * Transmittance * StepSize;
            }

            if (fogMode == VIVID_HV_FOG_INSCATTERING_LINEAR_APPROX)
            {
                float Weight = saturate((WorldHitT - WorldFogHitT[0]) / max(WorldFogHitT[1] - WorldFogHitT[0], 1e-5f));
                float4 CombinedFog = lerp(FogHitRadiance[0], FogHitRadiance[1], Weight);

                RadianceSample *= CombinedFog.a;
                float3 DeltaTransmittance = clamp(Transmittance / max(PrevTransmittance, 1e-6f), 0.0f, 1.0f);
                float3 DeltaFogRadiance = CombinedFog.rgb - PrevCombinedFog.rgb;
                FogRadiance += DeltaFogRadiance * DeltaTransmittance;
                PrevCombinedFog = CombinedFog;
            }

            Radiance += RadianceSample;
        }

        if (any(Extinction > 0.0f))
        {
            RayMarchingContext.LocalScatterT1 = min(LocalHitT + StepSize, RayMarchingContext.LocalRayTMax);
            if (bFirstScatterEvent)
            {
                RayMarchingContext.LocalScatterT0 = LocalScatterTMin = LocalHitT;
                RayMarchingContext.Transmittance0 = Transmittance;
                bFirstScatterEvent = false;
            }
        }

        // Accumulate Beer-Lambert transmittance (UE RayMarchingUtils.ush:572)
        Transmittance *= exp(-Extinction * StepSize);

        const float Epsilon = 1.0e-7f;
        if (all(Transmittance < Epsilon))
        {
            Transmittance = 0.0f;
            break;
        }
    }

    if (fogMode != VIVID_HV_FOG_INSCATTERING_OFF)
    {
        float3 FogAlpha = clamp(PrevTransmittance - Transmittance, 0.0f, 1.0f);
        Radiance += FogRadiance * FogAlpha;
    }
}

#endif // VIVID_HETEROGENEOUS_VOLUME_RAY_MARCH_INCLUDED
