#ifndef VIVID_FLUID_SMOKE_TYPES_INCLUDED
#define VIVID_FLUID_SMOKE_TYPES_INCLUDED

// ============================================================================
// VividRP Real-Time Fluid Smoke & UE 5.7.4 HeterogeneousVolumes Shared ABI
// Byte-for-byte mirror of Runtime/SubSystem/FluidSmoke/VividFluidSmokeShaderParams.cs
// ============================================================================

// Primitive shape identifiers (VividFluidPrimitiveShape)
#define VIVID_FLUID_SHAPE_SPHERE  0
#define VIVID_FLUID_SHAPE_BOX     1
#define VIVID_FLUID_SHAPE_CAPSULE 2

// Boundary open bitmask (VividFluidBoundaryMask)
#define VIVID_FLUID_BOUNDARY_OPEN_MIN_X (1u << 0)
#define VIVID_FLUID_BOUNDARY_OPEN_MAX_X (1u << 1)
#define VIVID_FLUID_BOUNDARY_OPEN_MIN_Y (1u << 2)
#define VIVID_FLUID_BOUNDARY_OPEN_MAX_Y (1u << 3)
#define VIVID_FLUID_BOUNDARY_OPEN_MIN_Z (1u << 4)
#define VIVID_FLUID_BOUNDARY_OPEN_MAX_Z (1u << 5)

// Simulation flags (VividFluidSmokeSimCB.Flag*)
#define VIVID_FLUID_SIM_FLAG_GLOBAL_SDF_COLLISION (1u << 0)
#define VIVID_FLUID_SIM_FLAG_MACCORMACK           (1u << 1)
#define VIVID_FLUID_SIM_FLAG_WIND_TURBULENCE      (1u << 2)

// HeterogeneousVolumes flags (VividHeterogeneousVolumeCB.Flag*)
#define VIVID_HV_FLAG_JITTER                         (1u << 0)
#define VIVID_HV_FLAG_USE_EXISTENCE_MASK             (1u << 1)
#define VIVID_HV_FLAG_APPLY_EMISSION_AND_TRANSMIT    (1u << 2)
#define VIVID_HV_FLAG_APPLY_DIRECT_LIGHTING          (1u << 3)
#define VIVID_HV_FLAG_APPLY_SHADOW_TRANSMITTANCE     (1u << 4)
#define VIVID_HV_FLAG_CREATE_BEER_SHADOW_MAP         (1u << 5)
#define VIVID_HV_FLAG_USE_LIGHTING_CACHE             (1u << 6)
#define VIVID_HV_FLAG_USE_SPARSE_VOLUME              (1u << 7)

// UE 5.7.4 HeterogeneousVolumes mode constants
#define VIVID_HV_UPSAMPLE_OFF      0u
#define VIVID_HV_UPSAMPLE_NEAREST  1u
#define VIVID_HV_UPSAMPLE_BILINEAR 2u

#define VIVID_HV_FILTER_OFF          0u
#define VIVID_HV_FILTER_BILATERAL    1u
#define VIVID_HV_FILTER_GAUSSIAN_3X3 2u
#define VIVID_HV_FILTER_GAUSSIAN_5X5 3u

#define VIVID_HV_FOG_INSCATTERING_OFF           0
#define VIVID_HV_FOG_INSCATTERING_REFERENCE     1
#define VIVID_HV_FOG_INSCATTERING_LINEAR_APPROX 2

// 96 bytes (6 x float4) - mirrors VividFluidSmokeEmitterGpuData
struct VividFluidSmokeEmitterData
{
    float4 localCenterAndShape;
    float4 localAxisXAndRadius;
    float4 localAxisYAndHalfHeight;
    float4 localHalfExtentsAndSoftness;
    float4 localVelocityAndDensityRate;
    float4 tempAndNoiseParams;
};

// 96 bytes (6 x float4) - mirrors VividFluidSmokeColliderGpuData
struct VividFluidSmokeColliderData
{
    float4 localCenterAndShape;
    float4 localAxisXAndRadius;
    float4 localAxisYAndHalfHeight;
    float4 localHalfExtentsAndPadding;
    float4 localVelocityAndVelocityScale;
    float4 flagsAndMisc;
};

// 256 bytes - mirrors VividFluidSmokeSimCB
CBUFFER_START(VividFluidSmokeSimCB)
    float4   _FluidDensityResolution;
    float4   _FluidInvDensityResolution;
    float4   _FluidVelocityResolution;
    float4   _FluidInvVelocityResolution;
    float4   _FluidLocalBoundsExtentAndBias;
    float4   _FluidDensityVoxelSizeAndScale;
    float4   _FluidVelocityVoxelSizeAndPad;
    float4   _FluidBuoyancyAndDissipation;
    float4   _FluidDynamicsParams;
    float4   _FluidAmbientWindWS;
    uint4    _FluidCountsAndFlags; // x: openBoundaryMask, y: emitterCount, z: colliderCount, w: simFlags
    float4   _FluidReserved;
    float4x4 _FluidLocalToWorld;
CBUFFER_END

// 384 bytes - mirrors VividHeterogeneousVolumeCB
CBUFFER_START(VividHeterogeneousVolumeCB)
    float4x4 _HVLocalToWorld;
    float4x4 _HVWorldToLocal;
    float4   _HVLocalBoundsOriginAndScale;
    float4   _HVLocalBoundsExtentAndStepFactor;
    float4   _HVVolumeResolutionAndShadowStep;
    float4   _HVLightingCacheResAndMaxTrace;
    float4   _HVRayParams;
    float4   _HVAlbedoAndExtinction;
    float4   _HVEmissionAndTempScale;
    float4   _HVScatteringParams;
    float4   _HVDirLightColorAndIntensity;
    float4   _HVDirLightDirAndPad;
    float4   _HVViewportAndDownsample;
    float4   _HVInvViewportAndFrame;
    float4   _HVCameraPositionWSAndNear;
    uint4    _HVIntegerParams; // x: maxStepCount, y: flags, z: (upsampleMode | (filterMode << 8)), w: vsmHandle
    float4   _HVFogAndFilterParams;
    float4   _HVReserved;
CBUFFER_END

// ============================================================================
// Deferred Wind Field Integration Hook
// Replace body with VividSampleWindVelocityWS(worldPos) once VividWindSystem lands.
// ============================================================================
float3 VividSampleSmokeAmbientWindWS(float3 worldPos, float simTime, float3 baseWindWS, float turbAmp, float turbFreq)
{
    float3 wind = baseWindWS;
    if (turbAmp > 1e-5 && turbFreq > 1e-5)
    {
        float t = simTime * turbFreq * 6.2831853;
        float3 phase = worldPos * 0.35 + float3(t, t * 0.73, t * 1.19);
        float3 gust = float3(
            sin(phase.y + cos(phase.z)),
            0.35 * sin(phase.x + cos(phase.y)),
            cos(phase.x - sin(phase.z)));
        wind += gust * turbAmp;
    }
    return wind;
}

#endif // VIVID_FLUID_SMOKE_TYPES_INCLUDED
