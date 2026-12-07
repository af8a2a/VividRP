using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// GPU emitter record (96 bytes = 6 x float4), byte-for-byte mirror of
    /// <c>VividFluidSmokeEmitterData</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividFluidSmokeTypes.hlsl</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividFluidSmokeEmitterGpuData
    {
        public const int Stride = 96;

        public Vector4 localCenterAndShape;
        public Vector4 localAxisXAndRadius;
        public Vector4 localAxisYAndHalfHeight;
        public Vector4 localHalfExtentsAndSoftness;
        public Vector4 localVelocityAndDensityRate;
        public Vector4 tempAndNoiseParams;
    }

    /// <summary>
    /// GPU dynamic collider / wake agitator record (96 bytes = 6 x float4), byte-for-byte mirror of
    /// <c>VividFluidSmokeColliderData</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividFluidSmokeTypes.hlsl</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividFluidSmokeColliderGpuData
    {
        public const int Stride = 96;

        public Vector4 localCenterAndShape;
        public Vector4 localAxisXAndRadius;
        public Vector4 localAxisYAndHalfHeight;
        public Vector4 localHalfExtentsAndPadding;
        public Vector4 localVelocityAndVelocityScale;
        public Vector4 flagsAndMisc;
    }

    /// <summary>
    /// Simulation constant buffer (256 bytes = 11 x float4 + 1 x uint4 + 1 x float4x4), byte-for-byte mirror of
    /// <c>CBUFFER_START(VividFluidSmokeSimCB)</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividFluidSmokeTypes.hlsl</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividFluidSmokeSimCB
    {
        public const int ExpectedStride = 256;

        public const uint FlagEnableGlobalSdfCollision = 1u << 0;
        public const uint FlagUseMacCormack = 1u << 1;
        public const uint FlagEnableWindTurbulence = 1u << 2;

        // Offset 0: xyz = density grid resolution, w = windTurbulenceFrequency
        public Vector4 _FluidDensityResolution;
        // Offset 16: xyz = 1 / densityResolution, w = dt
        public Vector4 _FluidInvDensityResolution;
        // Offset 32: xyz = velocity grid resolution, w = simTime
        public Vector4 _FluidVelocityResolution;
        // Offset 48: xyz = 1 / velocityResolution, w = invDt
        public Vector4 _FluidInvVelocityResolution;
        // Offset 64: xyz = local bounds half-extents (m), w = globalSdfSurfaceBiasMeters
        public Vector4 _FluidLocalBoundsExtentAndBias;
        // Offset 80: xyz = density voxel size (m), w = velocityResolutionScale (1 or 2)
        public Vector4 _FluidDensityVoxelSizeAndScale;
        // Offset 96: xyz = velocity voxel size (m), w = reserved (0)
        public Vector4 _FluidVelocityVoxelSizeAndPad;
        // Offset 112: x = buoyancy, y = ambientTemperature, z = densityDissipation, w = temperatureDissipation
        public Vector4 _FluidBuoyancyAndDissipation;
        // Offset 128: x = velocityDissipation, y = vorticityStrength, z = windInfluence (VividWindSystem), w = reserved
        public Vector4 _FluidDynamicsParams;
        // Offset 144: xyz = ambientWindVelocity (world space m/s), w = windTurbulenceAmplitude
        public Vector4 _FluidAmbientWindWS;
        // Offset 160: mirrors HLSL uint4 _FluidCountsAndFlags
        public uint _FluidOpenBoundaryMask;
        public uint _FluidEmitterCount;
        public uint _FluidColliderCount;
        public uint _FluidSimFlags;
        // Offset 176: reserved 16 B slot for Phase 1 / future wind clipmap metadata
        public Vector4 _FluidReserved;
        // Offset 192: meter-space LocalToWorld (64 B)
        public Matrix4x4 _FluidLocalToWorld;

        public static int Stride => Marshal.SizeOf<VividFluidSmokeSimCB>();
    }

    /// <summary>
    /// UE 5.7.4 HeterogeneousVolumes LiveShading / Composite constant buffer
    /// (384 bytes = 2 x float4x4 + 15 x float4 + 1 x uint4), byte-for-byte mirror of
    /// <c>CBUFFER_START(VividHeterogeneousVolumeCB)</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividFluidSmokeTypes.hlsl</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividHeterogeneousVolumeCB
    {
        public const int ExpectedStride = 384;

        public const uint FlagJitter = 1u << 0;
        public const uint FlagUseExistenceMask = 1u << 1;
        public const uint FlagApplyEmissionAndTransmittance = 1u << 2;
        public const uint FlagApplyDirectLighting = 1u << 3;
        public const uint FlagApplyShadowTransmittance = 1u << 4;
        public const uint FlagCreateBeerShadowMap = 1u << 5;
        public const uint FlagUseLightingCache = 1u << 6;
        public const uint FlagUseSparseVolume = 1u << 7;

        // Offset 0: meter-space LocalToWorld (64 B)
        public Matrix4x4 _HVLocalToWorld;
        // Offset 64: meter-space WorldToLocal (64 B)
        public Matrix4x4 _HVWorldToLocal;
        // Offset 128: xyz = localBoundsOrigin (0), w = localToWorldScale (1.0 in meter-space)
        public Vector4 _HVLocalBoundsOriginAndScale;
        // Offset 144: xyz = localBoundsExtent (m), w = stepFactor
        public Vector4 _HVLocalBoundsExtentAndStepFactor;
        // Offset 160: xyz = density volume resolution, w = shadowStepFactor
        public Vector4 _HVVolumeResolutionAndShadowStep;
        // Offset 176: xyz = lightingCacheResolution, w = maxTraceDistanceMeters
        public Vector4 _HVLightingCacheResAndMaxTrace;
        // Offset 192: x = stepSize (m), y = shadowStepSize (m), z = maxShadowTraceDistanceMeters, w = lightingCacheVoxelBias
        public Vector4 _HVRayParams;
        // Offset 208: rgb = linear albedo, w = extinctionScale (1/m)
        public Vector4 _HVAlbedoAndExtinction;
        // Offset 224: rgb = linear emission color, w = emissionTemperatureScale
        public Vector4 _HVEmissionAndTempScale;
        // Offset 240: x = scatteringPhaseG, y = emissionTempThreshold, z = indirectInscatteringFactor, w = volumetricScatteringIntensity
        public Vector4 _HVScatteringParams;
        // Offset 256: rgb = primary directional light radiance, w = hasDirectionalLight (0 or 1)
        public Vector4 _HVDirLightColorAndIntensity;
        // Offset 272: xyz = direction toward primary directional light, w = reserved
        public Vector4 _HVDirLightDirAndPad;
        // Offset 288: xy = full viewport size, zw = downsampled viewport size
        public Vector4 _HVViewportAndDownsample;
        // Offset 304: xy = inv full viewport, z = downsampleFactor, w = frameIndexMod8
        public Vector4 _HVInvViewportAndFrame;
        // Offset 320: xyz = camera world position (m), w = camera near clip (m)
        public Vector4 _HVCameraPositionWSAndNear;
        // Offset 336: mirrors HLSL uint4 _HVIntegerParams
        public uint _HVMaxStepCount;
        public uint _HVFlags;
        public uint _HVUpsampleAndFilterMode;
        public uint _HVVsmHandle;
        // Offset 352: x = fogInscatteringMode, y = applyHeightFog, z = applyVolumetricFog, w = filterWidth
        public Vector4 _HVFogAndFilterParams;
        // Offset 368: reserved 16 B slot
        public Vector4 _HVReserved;

        public static int Stride => Marshal.SizeOf<VividHeterogeneousVolumeCB>();
    }

    /// <summary>
    /// Per-frame RenderGraph state published into <see cref="ContextContainer"/> by the fluid smoke
    /// simulation and HeterogeneousVolumes passes (zero-allocation across frames).
    /// </summary>
    public sealed class VividFluidSmokeFrameData : ContextItem
    {
        public bool isActive;
        public bool simulatedThisFrame;
        public bool renderedThisFrame;
        public bool compositedThisFrame;
        public int updatedFrameCount = -1;
        public int updatedCameraFrameIndex = -1;
        public EntityId updatedCameraId = EntityId.None;

        public readonly List<VividFluidSmokeVolume> activeVolumes = new(8);
        public readonly List<VividSparseVolumeComponent> activeSparseVolumes = new(8);

        internal RenderTexture compositeRadianceTex;
        internal RenderTexture beerShadowMapTex;

        public bool IsPreparedFor(int frameCount, int cameraFrameIndex, Camera camera)
        {
            var camId = camera != null ? camera.GetEntityId() : EntityId.None;
            return updatedFrameCount == frameCount
                && updatedCameraFrameIndex == cameraFrameIndex
                && updatedCameraId == camId;
        }

        public override void Reset()
        {
            isActive = false;
            simulatedThisFrame = false;
            renderedThisFrame = false;
            compositedThisFrame = false;
            updatedFrameCount = -1;
            updatedCameraFrameIndex = -1;
            updatedCameraId = EntityId.None;
            activeVolumes.Clear();
            activeSparseVolumes.Clear();
            compositeRadianceTex = null;
            beerShadowMapTex = null;
        }
    }
}
