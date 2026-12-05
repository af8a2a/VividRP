#ifndef VIVIDRP_SKY_ATMOSPHERE_COMMON_INCLUDED
#define VIVIDRP_SKY_ATMOSPHERE_COMMON_INCLUDED

// Verbatim logic port of UE 5.7.4 SkyAtmosphereCommon.ush (SHA256: D22C761FB57E8000)
// and LUT parameterization from SkyAtmosphere.usf (SHA256: 18CF356B47349BF6).
//
// Deviation Log vs UE 5.7.4:
// - World unit is Unity meters: VIVID_M_TO_SKY_UNIT = 0.001f (UE CM_TO_SKY_UNIT = 0.00001f).
// - Planet center & camera offsets are supplied in camera-relative meters (Unity Y-up);
//   _SkyAtmosSkyViewLutReferential maps Unity world directions into UE's canonical Z-up SkyViewLUT frame.
// - Fast acos / atan2 use Unity CoreRP FastACos / FastATan2 (or exact acos/atan2).

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividParticipatingMediaCommon.hlsl"

#define VIVID_M_TO_SKY_UNIT                 0.001f
#define VIVID_SKY_UNIT_TO_M                 1000.0f
#define VIVID_PLANET_RADIUS_OFFSET          0.001f
#define VIVID_PLANET_RADIUS_RATIO_SAFE_EDGE 1.00000155763f

CBUFFER_START(VividSkyAtmosphereCB)
    float4 _SkyAtmosRadiusAndMultiScat;            // x=BottomRadiusKm, y=TopRadiusKm, z=MultiScatteringFactor, w=MiePhaseG
    float4 _SkyAtmosGroundAlbedo;                  // xyz=GroundAlbedo, w=RayleighDensityExpScale
    float4 _SkyAtmosRayleighScattering;            // xyz=RayleighScattering, w=MieDensityExpScale
    float4 _SkyAtmosMieScattering;                 // xyz=MieScattering, w=AbsorptionDensity0LayerWidth
    float4 _SkyAtmosMieAbsorption;                 // xyz=MieAbsorption, w=AbsorptionDensity0LinearTerm
    float4 _SkyAtmosMieExtinction;                 // xyz=MieExtinction, w=AbsorptionDensity0ConstantTerm
    float4 _SkyAtmosAbsorptionExtinction;          // xyz=AbsorptionExtinction, w=AbsorptionDensity1LinearTerm
    float4 _SkyAtmosAbsorptionExtra;               // x=AbsorptionDensity1ConstantTerm, y=APViewDistScale, z=APStartDepthKm, w=HeightFogContribution
    float4 _SkyAtmosSkyLuminanceFactor;            // xyz=SkyLuminanceFactor, w=FogShowFlagFactor
    float4 _SkyAtmosSkyAndAPLuminanceFactor;       // xyz=SkyAndAPLuminanceFactor, w=SourceDiskEnabled
    float4 _SkyAtmosTransmittanceLutSize;          // xy=size, zw=invSize
    float4 _SkyAtmosMultiScatLutSize;              // xy=size, zw=invSize
    float4 _SkyAtmosSkyViewLutSize;                // xy=size, zw=invSize
    float4 _SkyAtmosAerialVolumeSize;              // xy=size, zw=invSize
    float4 _SkyAtmosAerialVolumeDepthParams;       // x=DepthRes, y=1/DepthRes, z=SliceLengthKm, w=1/SliceLengthKm
    float4 _SkyAtmosSampleCounts0;                 // x=Transmittance, y=MultiScat, z=FastSkyMin, w=FastSkyMax
    float4 _SkyAtmosSampleCounts1;                 // x=FastSkyDistToMaxInv, y=RayMarchMin, z=RayMarchMax, w=RayMarchDistToMaxInv
    float4 _SkyAtmosSampleCounts2;                 // x=APSampleCountPerSlice, y=DistantSkyLightAltKm, z=UniformSphereSampleCount, w=SecondLightEnabled
    float4 _SkyAtmosCameraOffsetAndFlags;          // xyz=SkyCameraOffsetFromCameraMeters, w=RealTimeReflectionMode
    float4 _SkyAtmosPlanetCenterRelCamAndViewHeight; // xyz=PlanetCenterRelCamMeters, w=SnappedViewHeightMeters
    float4 _SkyAtmosLight0DirAndCosHalfApex;       // xyz=Light0DirWS, w=CosHalfApex
    float4 _SkyAtmosLight0OuterSpaceIllum;         // xyz=Light0OuterSpaceIlluminance, w=Enabled
    float4 _SkyAtmosLight0DiscLuminance;           // xyz=Light0DiscLuminance, w=0
    float4 _SkyAtmosLight1DirAndCosHalfApex;       // xyz=Light1DirWS, w=CosHalfApex
    float4 _SkyAtmosLight1OuterSpaceIllum;         // xyz=Light1OuterSpaceIlluminance, w=Enabled
    float4 _SkyAtmosLight1DiscLuminance;           // xyz=Light1DiscLuminance, w=0
    float4 _SkyAtmosLowerHemisphere;               // xyz=LowerHemisphereColor, w=LowerHemisphereIsSolidColor
    float4 _SkyAtmosViewportSize;                  // xy=width,height, zw=1/width,1/height
    float4x4 _SkyAtmosSkyViewLutReferential;       // Rows: Forward, Left, PlanetUp (World -> Local Z-up)
    float4x4 _SkyAtmosPixelCoordToViewDirWS;       // PixelCoord -> -WorldDir (points to camera, matches SkyUtils)
CBUFFER_END

#define VIVID_ATMOS_BOTTOM_RADIUS_KM               _SkyAtmosRadiusAndMultiScat.x
#define VIVID_ATMOS_TOP_RADIUS_KM                  _SkyAtmosRadiusAndMultiScat.y
#define VIVID_ATMOS_MULTISCAT_FACTOR               _SkyAtmosRadiusAndMultiScat.z
#define VIVID_ATMOS_MIE_PHASE_G                    _SkyAtmosRadiusAndMultiScat.w
#define VIVID_ATMOS_GROUND_ALBEDO                  _SkyAtmosGroundAlbedo.xyz
#define VIVID_ATMOS_RAYLEIGH_EXP_SCALE             _SkyAtmosGroundAlbedo.w
#define VIVID_ATMOS_RAYLEIGH_SCATTERING            _SkyAtmosRayleighScattering.xyz
#define VIVID_ATMOS_MIE_EXP_SCALE                  _SkyAtmosRayleighScattering.w
#define VIVID_ATMOS_MIE_SCATTERING                 _SkyAtmosMieScattering.xyz
#define VIVID_ATMOS_ABSORPTION_DENSITY0_WIDTH      _SkyAtmosMieScattering.w
#define VIVID_ATMOS_MIE_ABSORPTION                 _SkyAtmosMieAbsorption.xyz
#define VIVID_ATMOS_ABSORPTION_DENSITY0_LINEAR     _SkyAtmosMieAbsorption.w
#define VIVID_ATMOS_MIE_EXTINCTION                 _SkyAtmosMieExtinction.xyz
#define VIVID_ATMOS_ABSORPTION_DENSITY0_CONST      _SkyAtmosMieExtinction.w
#define VIVID_ATMOS_ABSORPTION_EXTINCTION          _SkyAtmosAbsorptionExtinction.xyz
#define VIVID_ATMOS_ABSORPTION_DENSITY1_LINEAR     _SkyAtmosAbsorptionExtinction.w
#define VIVID_ATMOS_ABSORPTION_DENSITY1_CONST      _SkyAtmosAbsorptionExtra.x
#define VIVID_ATMOS_AP_VIEW_DIST_SCALE             _SkyAtmosAbsorptionExtra.y
#define VIVID_ATMOS_AP_START_DEPTH_KM              _SkyAtmosAbsorptionExtra.z
#define VIVID_ATMOS_HEIGHT_FOG_CONTRIBUTION        _SkyAtmosAbsorptionExtra.w

float2 VividFromUnitToSubUvs(float2 uv, float4 SizeAndInvSize)
{
    return (uv + 0.5f * SizeAndInvSize.zw) * (SizeAndInvSize.xy / (SizeAndInvSize.xy + 1.0f));
}

float2 VividFromSubUvsToUnit(float2 uv, float4 SizeAndInvSize)
{
    return (uv - 0.5f * SizeAndInvSize.zw) * (SizeAndInvSize.xy / (SizeAndInvSize.xy - 1.0f));
}

// Transmittance LUT parameterization from Bruneton 2017 (UE 5.7.4 SkyAtmosphereCommon.ush:156-192).
void VividFromTransmittanceLutUVs(
    out float ViewHeight,
    out float ViewZenithCosAngle,
    in float BottomRadius,
    in float TopRadius,
    in float2 UV)
{
    float Xmu = UV.x;
    float Xr = UV.y;

    float H = sqrt(max(0.0f, TopRadius * TopRadius - BottomRadius * BottomRadius));
    float Rho = H * Xr;
    ViewHeight = sqrt(Rho * Rho + BottomRadius * BottomRadius);

    float Dmin = TopRadius - ViewHeight;
    float Dmax = Rho + H;
    float D = Dmin + Xmu * (Dmax - Dmin);
    ViewZenithCosAngle = D == 0.0f ? 1.0f : (H * H - Rho * Rho - D * D) / (2.0f * ViewHeight * D);
    ViewZenithCosAngle = clamp(ViewZenithCosAngle, -1.0f, 1.0f);
}

void VividGetTransmittanceLutUvs(
    in float viewHeight,
    in float viewZenithCosAngle,
    in float BottomRadius,
    in float TopRadius,
    out float2 UV)
{
    float H = sqrt(max(0.0f, TopRadius * TopRadius - BottomRadius * BottomRadius));
    float Rho = sqrt(max(0.0f, viewHeight * viewHeight - BottomRadius * BottomRadius));

    float Discriminant = viewHeight * viewHeight * (viewZenithCosAngle * viewZenithCosAngle - 1.0f) + TopRadius * TopRadius;
    float D = max(0.0f, (-viewHeight * viewZenithCosAngle + sqrt(max(0.0f, Discriminant))));

    float Dmin = TopRadius - viewHeight;
    float Dmax = Rho + H;
    float Xmu = (D - Dmin) / max(Dmax - Dmin, 1e-6f);
    float Xr = Rho / max(H, 1e-6f);

    UV = float2(Xmu, Xr);
}

// SkyViewLUT parameterization (UE 5.7.4 SkyAtmosphereCommon.ush:194-225 & SkyAtmosphere.usf:214-252).
void VividSkyViewLutParamsToUv(
    in bool IntersectGround,
    in float ViewZenithCosAngle,
    in float3 ViewDir,
    in float ViewHeight,
    in float BottomRadius,
    in float4 SkyViewLutSizeAndInvSize,
    out float2 UV)
{
    float Vhorizon = sqrt(max(0.0f, ViewHeight * ViewHeight - BottomRadius * BottomRadius));
    float CosBeta = clamp(Vhorizon / max(ViewHeight, 1e-6f), -1.0f, 1.0f);
    float Beta = acos(CosBeta);
    float ZenithHorizonAngle = PI - Beta;
    float ViewZenithAngle = acos(clamp(ViewZenithCosAngle, -1.0f, 1.0f));

    if (!IntersectGround)
    {
        float Coord = ViewZenithAngle / max(ZenithHorizonAngle, 1e-6f);
        Coord = saturate(1.0f - Coord);
        Coord = sqrt(Coord);
        Coord = 1.0f - Coord;
        UV.y = Coord * 0.5f;
    }
    else
    {
        float Coord = saturate((ViewZenithAngle - ZenithHorizonAngle) / max(Beta, 1e-6f));
        Coord = sqrt(Coord);
        UV.y = Coord * 0.5f + 0.5f;
    }

    UV.x = (atan2(-ViewDir.y, -ViewDir.x) + PI) / (2.0f * PI);

    // Constrain uvs to valid sub texel range (avoid zenith derivative issue making LUT usage visible)
    UV = VividFromUnitToSubUvs(UV, SkyViewLutSizeAndInvSize);
}

void VividUvToSkyViewLutParams(
    out float3 ViewDir,
    in float ViewHeight,
    in float BottomRadius,
    in float4 SkyViewLutSizeAndInvSize,
    in float2 UV)
{
    UV = VividFromSubUvsToUnit(UV, SkyViewLutSizeAndInvSize);

    float Vhorizon = sqrt(max(0.0f, ViewHeight * ViewHeight - BottomRadius * BottomRadius));
    float CosBeta = clamp(Vhorizon / max(ViewHeight, 1e-6f), -1.0f, 1.0f);
    float Beta = acos(CosBeta);
    float ZenithHorizonAngle = PI - Beta;

    float ViewZenithAngle;
    if (UV.y < 0.5f)
    {
        float Coord = 2.0f * UV.y;
        Coord = 1.0f - Coord;
        Coord *= Coord;
        Coord = 1.0f - Coord;
        ViewZenithAngle = ZenithHorizonAngle * Coord;
    }
    else
    {
        float Coord = UV.y * 2.0f - 1.0f;
        Coord *= Coord;
        ViewZenithAngle = ZenithHorizonAngle + Beta * Coord;
    }

    float CosViewZenithAngle = cos(ViewZenithAngle);
    float SinViewZenithAngle = sqrt(max(0.0f, 1.0f - CosViewZenithAngle * CosViewZenithAngle)) * (ViewZenithAngle > 0.0f ? 1.0f : -1.0f);

    float LongitudeViewCosAngle = UV.x * 2.0f * PI;
    float CosLongitudeViewCosAngle = cos(LongitudeViewCosAngle);
    float SinLongitudeViewCosAngle = sqrt(max(0.0f, 1.0f - CosLongitudeViewCosAngle * CosLongitudeViewCosAngle)) * (LongitudeViewCosAngle <= PI ? 1.0f : -1.0f);

    ViewDir = float3(
        SinViewZenithAngle * CosLongitudeViewCosAngle,
        SinViewZenithAngle * SinLongitudeViewCosAngle,
        CosViewZenithAngle);
}

// Analytical planet shadow + transmittance LUT lookup (UE 5.7.4 SkyAtmosphereCommon.ush:233-254).
float3 VividGetAtmosphereTransmittance(
    float3 PlanetCenterToWorldPos,
    float3 WorldDir,
    float BottomRadius,
    float TopRadius,
    Texture2D<float4> TransmittanceLutTexture,
    SamplerState TransmittanceLutTextureSampler)
{
    const float2 Sol = VividRayIntersectSphere(PlanetCenterToWorldPos, WorldDir, float4(0.0f, 0.0f, 0.0f, BottomRadius));
    if (Sol.x > 0.0f || Sol.y > 0.0f)
    {
        return 0.0f;
    }

    const float PHeight = length(PlanetCenterToWorldPos);
    const float3 UpVector = PlanetCenterToWorldPos / max(PHeight, 1e-6f);
    const float LightZenithCosAngle = dot(WorldDir, UpVector);
    float2 TransmittanceLutUv;
    VividGetTransmittanceLutUvs(PHeight, LightZenithCosAngle, BottomRadius, TopRadius, TransmittanceLutUv);
    return TransmittanceLutTexture.SampleLevel(TransmittanceLutTextureSampler, TransmittanceLutUv, 0.0f).rgb;
}

// Soft-edge sun disk luminance (UE 5.7.4 SkyAtmosphereCommon.ush:256-274).
float3 VividGetLightDiskLuminance(
    float3 PlanetCenterToWorldPos,
    float3 WorldDir,
    float BottomRadius,
    float TopRadius,
    Texture2D<float4> TransmittanceLutTexture,
    SamplerState TransmittanceLutTextureSampler,
    float3 AtmosphereLightDirection,
    float AtmosphereLightDiscCosHalfApexAngle,
    float3 AtmosphereLightDiscLuminance)
{
    const float ViewDotLight = dot(WorldDir, AtmosphereLightDirection);
    const float CosHalfApex = AtmosphereLightDiscCosHalfApexAngle;
    if (ViewDotLight > CosHalfApex)
    {
        const float3 TransmittanceToLight = VividGetAtmosphereTransmittance(
            PlanetCenterToWorldPos, WorldDir, BottomRadius, TopRadius, TransmittanceLutTexture, TransmittanceLutTextureSampler);

        // Soften out the sun disk to avoid bloom flickering at edge.
        const float SoftEdge = saturate(2.0f * (ViewDotLight - CosHalfApex) / max(1.0f - CosHalfApex, 1e-6f));
        return TransmittanceToLight * AtmosphereLightDiscLuminance * SoftEdge;
    }
    return 0.0f;
}

// Aerial perspective 3D volume sampling (UE 5.7.4 SkyAtmosphereCommon.ush:42-121).
// WorldPositionRelativeToCameraKm is in kilometers (unityMeters * VIVID_M_TO_SKY_UNIT).
// ScreenUv is in [0, 1] matching render target UV (top-left = (0,0) on D3D12).
float4 VividGetAerialPerspectiveLuminanceTransmittance(
    float2 ScreenUv,
    float3 WorldPositionRelativeToCameraKm,
    Texture3D<float4> AerialPerspectiveVolumeTexture,
    SamplerState AerialPerspectiveVolumeTextureSampler,
    float AerialPerspectiveVolumeDepthResolutionInv,
    float AerialPerspectiveVolumeDepthResolution,
    float AerialPerspectiveVolumeStartDepthKm,
    float AerialPerspectiveVolumeDepthSliceLengthKmInv,
    float ExposureScale,
    float NearFadeOutRangeInvDepthKm)
{
    float tDepth = max(0.0f, length(WorldPositionRelativeToCameraKm) - AerialPerspectiveVolumeStartDepthKm);

    float LinearSlice = tDepth * AerialPerspectiveVolumeDepthSliceLengthKmInv;
    float LinearW = LinearSlice * AerialPerspectiveVolumeDepthResolutionInv;
    float NonLinW = sqrt(max(0.0f, LinearW));
    float NonLinSlice = NonLinW * AerialPerspectiveVolumeDepthResolution;

    const float HalfSliceDepth = 0.70710678118654752440084436210485f; // sqrt(0.5f)
    float Weight = 1.0f;
    if (NonLinSlice < HalfSliceDepth)
    {
        Weight = saturate(NonLinSlice * NonLinSlice * 2.0f);
    }
    Weight *= saturate(tDepth * NearFadeOutRangeInvDepthKm);

    float4 AP = AerialPerspectiveVolumeTexture.SampleLevel(AerialPerspectiveVolumeTextureSampler, float3(ScreenUv, NonLinW), 0.0f);

    // Lerp to no contribution near the camera (careful as AP contains transmittance)
    AP.rgb *= Weight;
    AP.a = 1.0f - (Weight * (1.0f - AP.a));
    AP.rgb *= ExposureScale;

    return AP;
}

float4 VividGetAerialPerspectiveLuminanceTransmittanceWithFogOver(
    float2 ScreenUv,
    float3 WorldPositionRelativeToCameraKm,
    Texture3D<float4> AerialPerspectiveVolumeTexture,
    SamplerState AerialPerspectiveVolumeTextureSampler,
    float AerialPerspectiveVolumeDepthResolutionInv,
    float AerialPerspectiveVolumeDepthResolution,
    float AerialPerspectiveVolumeStartDepthKm,
    float AerialPerspectiveVolumeDepthSliceLengthKmInv,
    float ExposureScale,
    float4 FogToApplyOver)
{
    const float NearFadeOutRangeInvDepthKm = 1.0f / 0.00001f; // 1 centimeter fade region
    float4 AP = VividGetAerialPerspectiveLuminanceTransmittance(
        ScreenUv,
        WorldPositionRelativeToCameraKm,
        AerialPerspectiveVolumeTexture,
        AerialPerspectiveVolumeTextureSampler,
        AerialPerspectiveVolumeDepthResolutionInv,
        AerialPerspectiveVolumeDepthResolution,
        AerialPerspectiveVolumeStartDepthKm,
        AerialPerspectiveVolumeDepthSliceLengthKmInv,
        ExposureScale,
        NearFadeOutRangeInvDepthKm);

    float4 FinalFog;
    FinalFog.rgb = FogToApplyOver.rgb + AP.rgb * FogToApplyOver.a;
    FinalFog.a = FogToApplyOver.a * AP.a;
    return FinalFog;
}

// Participating medium sampling (UE 5.7.4 SkyAtmosphereCommon.ush:286-340).
struct VividMediumSampleRGB
{
    float3 Scattering;
    float3 Absorption;
    float3 Extinction;

    float3 ScatteringMie;
    float3 AbsorptionMie;
    float3 ExtinctionMie;

    float3 ScatteringRay;
    float3 AbsorptionRay;
    float3 ExtinctionRay;

    float3 ScatteringOzo;
    float3 AbsorptionOzo;
    float3 ExtinctionOzo;

    float3 Albedo;
};

VividMediumSampleRGB VividSampleAtmosphereMediumRGB(in float3 PlanetRelativePosKm)
{
    const float SampleHeight = max(0.0f, length(PlanetRelativePosKm) - VIVID_ATMOS_BOTTOM_RADIUS_KM);

    const float DensityMie = exp(VIVID_ATMOS_MIE_EXP_SCALE * SampleHeight);
    const float DensityRay = exp(VIVID_ATMOS_RAYLEIGH_EXP_SCALE * SampleHeight);
    const float DensityOzo = SampleHeight < VIVID_ATMOS_ABSORPTION_DENSITY0_WIDTH
        ? saturate(VIVID_ATMOS_ABSORPTION_DENSITY0_LINEAR * SampleHeight + VIVID_ATMOS_ABSORPTION_DENSITY0_CONST)
        : saturate(VIVID_ATMOS_ABSORPTION_DENSITY1_LINEAR * SampleHeight + VIVID_ATMOS_ABSORPTION_DENSITY1_CONST);

    VividMediumSampleRGB s;

    s.ScatteringMie = DensityMie * VIVID_ATMOS_MIE_SCATTERING;
    s.AbsorptionMie = DensityMie * VIVID_ATMOS_MIE_ABSORPTION;
    s.ExtinctionMie = DensityMie * VIVID_ATMOS_MIE_EXTINCTION;

    s.ScatteringRay = DensityRay * VIVID_ATMOS_RAYLEIGH_SCATTERING;
    s.AbsorptionRay = 0.0f;
    s.ExtinctionRay = s.ScatteringRay;

    s.ScatteringOzo = 0.0f;
    s.AbsorptionOzo = DensityOzo * VIVID_ATMOS_ABSORPTION_EXTINCTION;
    s.ExtinctionOzo = s.AbsorptionOzo;

    s.Scattering = s.ScatteringMie + s.ScatteringRay;
    s.Absorption = s.AbsorptionMie + s.AbsorptionOzo;
    s.Extinction = s.ExtinctionMie + s.ExtinctionRay + s.ExtinctionOzo;
    s.Albedo = s.Scattering / max(0.001f, s.Extinction);

    return s;
}

// Camera position relative to virtual planet center in kilometers.
float3 VividGetCameraPlanetPosKm()
{
    return (_SkyAtmosCameraOffsetAndFlags.xyz - _SkyAtmosPlanetCenterRelCamAndViewHeight.xyz) * VIVID_M_TO_SKY_UNIT;
}

// World ray direction pointing FROM camera OUTWARD into the scene/sky.
float3 VividGetSkyAtmosWorldDirFromPixelCoord(float2 pixelCoord)
{
    float4 viewDirToCameraWS = mul(float4(pixelCoord.xy, 1.0f, 1.0f), _SkyAtmosPixelCoordToViewDirWS);
    return -normalize(viewDirToCameraWS.xyz);
}

#endif // VIVIDRP_SKY_ATMOSPHERE_COMMON_INCLUDED
