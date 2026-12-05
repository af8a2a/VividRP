#ifndef VIVIDRP_ENVIRONMENT_FOG_SAMPLING_INCLUDED
#define VIVIDRP_ENVIRONMENT_FOG_SAMPLING_INCLUDED

// Unified Forward / Translucent sampling interface for UE 5.7.4 SkyAtmosphere Aerial Perspective,
// Exponential Height Fog, 3D Volumetric Fog, and 128x128 Tiled Local Fog Volumes.
//
// Global bindings published automatically by VividSkyAtmosphereSystem & VividFogSystem:
// - _VividEnvironmentFogFlags: x=HasSkyAtmosAP, y=HasHeightFog, z=HasVolumetricFog, w=HasLocalFogVolumes
// - _VividCameraAerialPerspectiveVolume (32x32x16 pre-exposed AP volume)
// - _VividIntegratedVolumetricFog (3D pre-exposed integrated volumetric fog)
// - _VividFogInscatteringColorCubemap (optional height fog cubemap)
// - _VividLocalFogVolumeInstances & _VividLocalFogVolumeTileData (128x128 tile culled LFVs)
// - _VividEnvDistantSkyLightBuffer & _VividEnvAmbientProbeBuffer (sky ambient SH)

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividSkyAtmosphereCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividLocalFogVolumeCommon.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"

float4 _VividEnvironmentFogFlags;
Texture3D<float4> _VividCameraAerialPerspectiveVolume;
Texture3D<float4> _VividIntegratedVolumetricFog;
TextureCube _VividFogInscatteringColorCubemap;
StructuredBuffer<VividLocalFogVolumePackedInstance> _VividLocalFogVolumeInstances;
Texture2DArray<uint> _VividLocalFogVolumeTileData;
StructuredBuffer<float4> _VividEnvDistantSkyLightBuffer;
StructuredBuffer<float4> _VividEnvAmbientProbeBuffer;

// Evaluates combined pre-exposed inscattering (RGB) and transmittance (A) at a world-space translucent surface.
// Ordering matches UE 5.7.4: Fog (Volumetric + HeightFog + LocalFogVolume) in front of SkyAtmosphere Aerial Perspective.
float4 VividEvaluateEnvironmentAerialPerspectiveAndFog(float3 positionWS, float2 screenPixelCoord)
{
    if (all(_VividEnvironmentFogFlags <= 0.5f))
        return float4(0.0f, 0.0f, 0.0f, 1.0f);

    float3 worldPosRelCam = positionWS - _WorldSpaceCameraPos;
    float preExposure = VividGetPreExposure();
    float oneOverPreExposure = rcp(preExposure);

    // 1. SkyAtmosphere Aerial Perspective (already pre-exposed in CameraAerialPerspectiveVolume)
    float4 apPreExposed = float4(0.0f, 0.0f, 0.0f, 1.0f);
    if (_VividEnvironmentFogFlags.x > 0.5f)
    {
        float2 screenUV = screenPixelCoord * _SkyAtmosViewportSize.zw;
        float3 worldPosRelCamKm = worldPosRelCam * VIVID_M_TO_SKY_UNIT;
        const float nearFadeOutRangeInvDepthKm = 1.0f / 0.00001f;
        apPreExposed = VividGetAerialPerspectiveLuminanceTransmittance(
            screenUV,
            worldPosRelCamKm,
            _VividCameraAerialPerspectiveVolume,
            sampler_LinearClamp,
            _SkyAtmosAerialVolumeDepthParams.y,
            _SkyAtmosAerialVolumeDepthParams.x,
            VIVID_ATMOS_AP_START_DEPTH_KM,
            _SkyAtmosAerialVolumeDepthParams.w,
            1.0f,
            nearFadeOutRangeInvDepthKm);
    }

    // 2. ExponentialHeightFog + LocalFogVolume + VolumetricFog
    float4 fogPreExposed = float4(0.0f, 0.0f, 0.0f, 1.0f);
    bool hasAnyFog = any(_VividEnvironmentFogFlags.yzw > 0.5f);
    if (hasAnyFog)
    {
        float3 distantSkyLight = _VividEnvDistantSkyLightBuffer[0].rgb;
        float4 heightFogUnexposed = float4(0.0f, 0.0f, 0.0f, 1.0f);

        if (_VividEnvironmentFogFlags.y > 0.5f)
        {
            heightFogUnexposed = VividCalculateHeightFog(
                worldPosRelCam,
                _VividFogInscatteringColorCubemap,
                sampler_LinearClamp,
                distantSkyLight);
        }

        if (_VividEnvironmentFogFlags.w > 0.5f)
        {
            uint2 tilePos = uint2(screenPixelCoord / max(_LfvTileParams.z, 1.0f));
            float3 rayDirWS = SafeNormalize(worldPosRelCam);
            float3 lfvSkyLighting = max(SampleSH9(_VividEnvAmbientProbeBuffer, rayDirWS), 0.0f) * (1.0f / PI);
            uint lfvCount = 0u;
            float4 lfvContrib = VividGetLFVContribution(
                _VividLocalFogVolumeInstances,
                _VividLocalFogVolumeTileData,
                tilePos,
                worldPosRelCam,
                lfvSkyLighting,
                true,
                lfvCount);

            heightFogUnexposed = float4(
                lfvContrib.rgb + heightFogUnexposed.rgb * lfvContrib.a,
                lfvContrib.a * heightFogUnexposed.a);
        }

        float4 combinedFogUnexposed = heightFogUnexposed;
        if (_VividEnvironmentFogFlags.z > 0.5f)
        {
            float sceneDepthMeters = max(dot(worldPosRelCam, _FogCameraForwardWS.xyz), 0.0f);
            float zSlice = VividComputeNormalizedZSliceFromDepth(sceneDepthMeters);
            float3 volumeUV = float3(
                clamp(screenPixelCoord * _VolFogScreenToVolumeUV.xy, 0.0f, _VolFogScreenToVolumeUV.zw),
                saturate(zSlice));

            combinedFogUnexposed = VividCombineVolumetricFog(
                heightFogUnexposed,
                volumeUV,
                sceneDepthMeters,
                _VividIntegratedVolumetricFog,
                sampler_LinearClamp,
                oneOverPreExposure);
        }

        fogPreExposed = float4(combinedFogUnexposed.rgb * preExposure, saturate(combinedFogUnexposed.a));
    }

    // Compose Fog in front of Aerial Perspective.
    float3 totalInscattering = fogPreExposed.rgb + apPreExposed.rgb * fogPreExposed.a;
    float totalTransmittance = saturate(fogPreExposed.a * apPreExposed.a);
    return float4(min(max(totalInscattering, 0.0f), 64000.0f), totalTransmittance);
}

// Applies combined Aerial Perspective and Fog to a straight-alpha pre-exposed surface color.
float3 VividApplyEnvironmentAerialPerspectiveAndFog(float3 preExposedSurfaceColor, float3 positionWS, float2 screenPixelCoord)
{
    float4 env = VividEvaluateEnvironmentAerialPerspectiveAndFog(positionWS, screenPixelCoord);
    return preExposedSurfaceColor * env.a + env.rgb;
}

// Applies combined Aerial Perspective and Fog to a premultiplied-alpha pre-exposed surface color.
float3 VividApplyEnvironmentAerialPerspectiveAndFogPremultiplied(
    float3 premultipliedPreExposedColor,
    float alpha,
    float3 positionWS,
    float2 screenPixelCoord)
{
    float4 env = VividEvaluateEnvironmentAerialPerspectiveAndFog(positionWS, screenPixelCoord);
    return premultipliedPreExposedColor * env.a + env.rgb * saturate(alpha);
}

#endif // VIVIDRP_ENVIRONMENT_FOG_SAMPLING_INCLUDED
