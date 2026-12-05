Shader "Hidden/VividRP/SkyAtmosphereComposite"
{
    HLSLINCLUDE

    #pragma vertex Vert
    #pragma target 4.5

    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Sky/SkyUtils.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividSkyAtmosphereCommon.hlsl"

    TEXTURE2D_X_FLOAT(_CameraDepthTexture);
    Texture2D<float4> _TransmittanceLutTexture;
    Texture2D<float4> _MultiScatteredLuminanceLutTexture;
    Texture2D<float4> _SkyViewLutTexture;
    Texture3D<float4> _CameraAerialPerspectiveVolumeTexture;

    struct Attributes
    {
        uint vertexID : SV_VertexID;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    Varyings Vert(Attributes input)
    {
        Varyings output;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
        return output;
    }

    bool IsSkyFarDepth(float deviceDepth)
    {
        return abs(deviceDepth - UNITY_RAW_FAR_CLIP_VALUE) <= 1e-6f;
    }

    float3 SanitizeLuminance(float3 color)
    {
        if (any(isnan(color)) || any(isinf(color)))
            return 0.0f;
        return min(max(color, 0.0f), 32768.0f);
    }

    bool MoveToTopAtmosphereComposite(inout float3 WorldPos, in float3 WorldDir, in float AtmosphereTopRadius)
    {
        float ViewHeight = length(WorldPos);
        if (ViewHeight > AtmosphereTopRadius)
        {
            float TTop = VividRaySphereIntersectNearest(WorldPos, WorldDir, float3(0.0f, 0.0f, 0.0f), AtmosphereTopRadius);
            if (TTop >= 0.0f)
            {
                float3 UpVector = WorldPos / ViewHeight;
                WorldPos = WorldPos + WorldDir * TTop + UpVector * -VIVID_PLANET_RADIUS_OFFSET;
            }
            else
            {
                return false;
            }
        }
        return true;
    }

    // Raymarch fallback for space / above-atmosphere views (UE 5.7.4 SkyAtmosphere.usf:1069-1097).
    void RayMarchAtmosphereFallback(
        float3 WorldPosKm,
        float3 WorldDir,
        bool isSky,
        float tSurfaceKm,
        float outputPreExposure,
        out float3 outLuminance,
        out float outGreyTransmittance)
    {
        outLuminance = 0.0f;
        outGreyTransmittance = 1.0f;

        if (!MoveToTopAtmosphereComposite(WorldPosKm, WorldDir, VIVID_ATMOS_TOP_RADIUS_KM))
            return;

        if (!isSky)
            WorldPosKm += WorldDir * VIVID_ATMOS_AP_START_DEPTH_KM;

        const float3 PlanetO = 0.0f;
        float2 SolB = VividRayIntersectSphere(WorldPosKm, WorldDir, float4(PlanetO, VIVID_ATMOS_BOTTOM_RADIUS_KM));
        float2 SolT = VividRayIntersectSphere(WorldPosKm, WorldDir, float4(PlanetO, VIVID_ATMOS_TOP_RADIUS_KM));
        if (all(SolT < 0.0f))
            return;

        float tMax = all(SolB < 0.0f) ? max(SolT.x, SolT.y) : max(0.0f, min(SolB.x, SolB.y));
        if (!isSky)
            tMax = min(tMax, max(0.0f, tSurfaceKm - VIVID_ATMOS_AP_START_DEPTH_KM));

        float sampleCount = lerp(_SkyAtmosSampleCounts1.y, _SkyAtmosSampleCounts1.z, saturate(tMax * _SkyAtmosSampleCounts1.w));
        float sampleCountFloor = max(1.0f, floor(sampleCount));
        float tMaxFloor = tMax * sampleCountFloor / max(sampleCount, 1.0f);

        float3 Light0Dir = _SkyAtmosLight0DirAndCosHalfApex.xyz;
        float3 Light1Dir = _SkyAtmosLight1DirAndCosHalfApex.xyz;
        bool secondLight = _SkyAtmosSampleCounts2.w > 0.5f;

        float cosTheta0 = dot(Light0Dir, WorldDir);
        float miePhase0 = VividHenyeyGreensteinPhase(VIVID_ATMOS_MIE_PHASE_G, -cosTheta0);
        float rayPhase0 = VividRayleighPhase(cosTheta0);
        float cosTheta1 = dot(Light1Dir, WorldDir);
        float miePhase1 = VividHenyeyGreensteinPhase(VIVID_ATMOS_MIE_PHASE_G, -cosTheta1);
        float rayPhase1 = VividRayleighPhase(cosTheta1);

        float3 illum0 = _SkyAtmosLight0OuterSpaceIllum.rgb * _SkyAtmosSkyAndAPLuminanceFactor.rgb * outputPreExposure;
        float3 illum1 = _SkyAtmosLight1OuterSpaceIllum.rgb * _SkyAtmosSkyAndAPLuminanceFactor.rgb * outputPreExposure;
        float distScale = isSky ? 1.0f : VIVID_ATMOS_AP_VIEW_DIST_SCALE;

        float3 L = 0.0f;
        float3 Throughput = 1.0f;
        [loop]
        for (float i = 0.0f; i < sampleCountFloor; i += 1.0f)
        {
            float t0 = (i / sampleCountFloor);
            float t1 = ((i + 1.0f) / sampleCountFloor);
            t0 = t0 * t0 * tMaxFloor;
            t1 = (i + 1.0f >= sampleCountFloor) ? tMax : (t1 * t1 * tMaxFloor);
            float t = t0 + (t1 - t0) * 0.3f;
            float dt = t1 - t0;

            float3 P = WorldPosKm + t * WorldDir;
            float PHeight = length(P);
            float3 UpVector = P / max(PHeight, 1e-6f);

            VividMediumSampleRGB Medium = VividSampleAtmosphereMediumRGB(P);
            float3 SampleTransmittance = exp(-Medium.Extinction * dt * distScale);

            float cos0 = dot(Light0Dir, UpVector);
            float2 uvT0;
            VividGetTransmittanceLutUvs(PHeight, cos0, VIVID_ATMOS_BOTTOM_RADIUS_KM, VIVID_ATMOS_TOP_RADIUS_KM, uvT0);
            float3 trans0 = _TransmittanceLutTexture.SampleLevel(sampler_LinearClamp, uvT0, 0.0f).rgb;
            float2 uvMS0 = saturate(float2(cos0 * 0.5f + 0.5f, (PHeight - VIVID_ATMOS_BOTTOM_RADIUS_KM) / max(VIVID_ATMOS_TOP_RADIUS_KM - VIVID_ATMOS_BOTTOM_RADIUS_KM, 1e-6f)));
            float3 ms0 = _MultiScatteredLuminanceLutTexture.SampleLevel(sampler_LinearClamp, uvMS0, 0.0f).rgb;
            float pShadow0 = VividRaySphereIntersectNearest(P, Light0Dir, UpVector * VIVID_PLANET_RADIUS_OFFSET, VIVID_ATMOS_BOTTOM_RADIUS_KM) >= 0.0f ? 0.0f : 1.0f;
            float3 phaseScat0 = Medium.ScatteringMie * miePhase0 + Medium.ScatteringRay * rayPhase0;
            float3 S = illum0 * (pShadow0 * trans0 * phaseScat0 + ms0 * Medium.Scattering);

            if (secondLight)
            {
                float cos1 = dot(Light1Dir, UpVector);
                float2 uvT1;
                VividGetTransmittanceLutUvs(PHeight, cos1, VIVID_ATMOS_BOTTOM_RADIUS_KM, VIVID_ATMOS_TOP_RADIUS_KM, uvT1);
                float3 trans1 = _TransmittanceLutTexture.SampleLevel(sampler_LinearClamp, uvT1, 0.0f).rgb;
                float2 uvMS1 = saturate(float2(cos1 * 0.5f + 0.5f, (PHeight - VIVID_ATMOS_BOTTOM_RADIUS_KM) / max(VIVID_ATMOS_TOP_RADIUS_KM - VIVID_ATMOS_BOTTOM_RADIUS_KM, 1e-6f)));
                float3 ms1 = _MultiScatteredLuminanceLutTexture.SampleLevel(sampler_LinearClamp, uvMS1, 0.0f).rgb;
                float pShadow1 = VividRaySphereIntersectNearest(P, Light1Dir, UpVector * VIVID_PLANET_RADIUS_OFFSET, VIVID_ATMOS_BOTTOM_RADIUS_KM) >= 0.0f ? 0.0f : 1.0f;
                float3 phaseScat1 = Medium.ScatteringMie * miePhase1 + Medium.ScatteringRay * rayPhase1;
                S += illum1 * (pShadow1 * trans1 * phaseScat1 + ms1 * Medium.Scattering);
            }

            float3 SafeExt = max(Medium.Extinction, 1e-9f);
            float3 Sint = (S - S * SampleTransmittance) / SafeExt;
            L += Throughput * Sint;
            Throughput *= SampleTransmittance;
        }

        outLuminance = L;
        outGreyTransmittance = dot(Throughput, float3(1.0f / 3.0f, 1.0f / 3.0f, 1.0f / 3.0f));
    }

    float3 EvaluateSunDisks(float3 WorldPosKm, float3 WorldDir, float outputPreExposure)
    {
        if (_SkyAtmosSkyAndAPLuminanceFactor.w <= 0.5f)
            return 0.0f;

        float tPlanet = VividRaySphereIntersectNearest(WorldPosKm, WorldDir, 0.0f, VIVID_ATMOS_BOTTOM_RADIUS_KM);
        if (tPlanet >= 0.0f)
            return 0.0f;

        float3 diskLuminance = 0.0f;
        if (_SkyAtmosLight0OuterSpaceIllum.w > 0.5f)
        {
            diskLuminance += VividGetLightDiskLuminance(
                WorldPosKm, WorldDir,
                VIVID_ATMOS_BOTTOM_RADIUS_KM, VIVID_ATMOS_TOP_RADIUS_KM,
                _TransmittanceLutTexture, sampler_LinearClamp,
                _SkyAtmosLight0DirAndCosHalfApex.xyz,
                _SkyAtmosLight0DirAndCosHalfApex.w,
                _SkyAtmosLight0DiscLuminance.rgb);
        }

        if (_SkyAtmosSampleCounts2.w > 0.5f && _SkyAtmosLight1OuterSpaceIllum.w > 0.5f)
        {
            diskLuminance += VividGetLightDiskLuminance(
                WorldPosKm, WorldDir,
                VIVID_ATMOS_BOTTOM_RADIUS_KM, VIVID_ATMOS_TOP_RADIUS_KM,
                _TransmittanceLutTexture, sampler_LinearClamp,
                _SkyAtmosLight1DirAndCosHalfApex.xyz,
                _SkyAtmosLight1DirAndCosHalfApex.w,
                _SkyAtmosLight1DiscLuminance.rgb);
        }

        return min(diskLuminance * outputPreExposure, 64000.0f);
    }

    float4 EvaluateMainViewSkyAndAerial(Varyings input, bool skyOnly)
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 pixPos = input.positionCS.xy;
        int2 pixelCoord = int2(pixPos);
        float deviceDepth = LOAD_TEXTURE2D_X(_CameraDepthTexture, pixelCoord).r;
        bool isSky = IsSkyFarDepth(deviceDepth);

        if (skyOnly && !isSky)
            clip(-1.0f);

        float3 WorldDir = VividGetSkyAtmosWorldDirFromPixelCoord(pixPos);
        float3 WorldPosKm = VividGetCameraPlanetPosKm();
        float ViewHeight = length(WorldPosKm);
        float preExposure = VividGetPreExposure();

        if (isSky)
        {
            float3 PreExposedL = EvaluateSunDisks(WorldPosKm, WorldDir, preExposure) * _SkyAtmosSkyLuminanceFactor.rgb;

            if (ViewHeight < VIVID_ATMOS_TOP_RADIUS_KM * VIVID_PLANET_RADIUS_RATIO_SAFE_EDGE)
            {
                float3x3 LocalReferential = (float3x3)_SkyAtmosSkyViewLutReferential;
                float3 WorldPosLocal = float3(0.0f, 0.0f, ViewHeight);
                float3 UpVectorLocal = float3(0.0f, 0.0f, 1.0f);
                float3 WorldDirLocal = mul(LocalReferential, WorldDir);
                float ViewZenithCosAngle = dot(WorldDirLocal, UpVectorLocal);
                bool IntersectGround = VividRaySphereIntersectNearest(WorldPosLocal, WorldDirLocal, 0.0f, VIVID_ATMOS_BOTTOM_RADIUS_KM) >= 0.0f;

                float2 uv;
                VividSkyViewLutParamsToUv(IntersectGround, ViewZenithCosAngle, WorldDirLocal, ViewHeight, VIVID_ATMOS_BOTTOM_RADIUS_KM, _SkyAtmosSkyViewLutSize, uv);
                float4 SkyLut = _SkyViewLutTexture.SampleLevel(sampler_LinearClamp, uv, 0.0f);
                PreExposedL += SkyLut.rgb * _SkyAtmosSkyLuminanceFactor.rgb;
            }
            else
            {
                float3 rayL;
                float rayT;
                RayMarchAtmosphereFallback(WorldPosKm, WorldDir, true, 9000000.0f, preExposure, rayL, rayT);
                PreExposedL += rayL * _SkyAtmosSkyLuminanceFactor.rgb;
            }

            // Alpha = 0 with Blend One SrcAlpha cleanly replaces background on sky pixels.
            return float4(SanitizeLuminance(PreExposedL), 0.0f);
        }

        // Opaque surface: Aerial Perspective
        if (_SkyAtmosSkyLuminanceFactor.w <= 0.0f)
            return float4(0.0f, 0.0f, 0.0f, 1.0f);

        float linearEyeDepth = LinearEyeDepth(deviceDepth, _ZBufferParams);
        float forwardDot = max(dot(WorldDir, GetViewForwardDir()), 1e-4f);
        float surfaceDistMeters = linearEyeDepth / forwardDot;
        float3 worldPosRelCamKm = (WorldDir * surfaceDistMeters) * VIVID_M_TO_SKY_UNIT;

        if (ViewHeight < VIVID_ATMOS_TOP_RADIUS_KM * VIVID_PLANET_RADIUS_RATIO_SAFE_EDGE)
        {
            float2 screenUv = pixPos * _SkyAtmosViewportSize.zw;
            const float NearFadeOutRangeInvDepthKm = 1.0f / 0.00001f;
            float4 AP = VividGetAerialPerspectiveLuminanceTransmittance(
                screenUv,
                worldPosRelCamKm,
                _CameraAerialPerspectiveVolumeTexture,
                sampler_LinearClamp,
                _SkyAtmosAerialVolumeDepthParams.y,
                _SkyAtmosAerialVolumeDepthParams.x,
                VIVID_ATMOS_AP_START_DEPTH_KM,
                _SkyAtmosAerialVolumeDepthParams.w,
                1.0f,
                NearFadeOutRangeInvDepthKm);

            return float4(SanitizeLuminance(AP.rgb), saturate(AP.a));
        }
        else
        {
            float3 rayL;
            float rayT;
            RayMarchAtmosphereFallback(WorldPosKm, WorldDir, false, length(worldPosRelCamKm), preExposure, rayL, rayT);
            return float4(SanitizeLuminance(rayL), saturate(rayT));
        }
    }

    float4 FragComposite(Varyings input) : SV_Target
    {
        return EvaluateMainViewSkyAndAerial(input, false);
    }

    float4 FragSkyOnly(Varyings input) : SV_Target
    {
        return EvaluateMainViewSkyAndAerial(input, true);
    }

    // Un-exposed cubemap baking pass for VividSkyLight (sun disk strictly excluded to avoid double specular).
    float4 FragCubemapBake(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        // SkyCubemapBakingUtility binds _PixelCoordToViewDirWS (SkyUtils.hlsl) per face.
        float3 WorldDir = -GetSkyViewDirWS(input.positionCS.xy);
        float3 WorldPosKm = VividGetCameraPlanetPosKm();
        float ViewHeight = length(WorldPosKm);

        float3x3 LocalReferential = (float3x3)_SkyAtmosSkyViewLutReferential;
        float3 WorldDirLocal = mul(LocalReferential, WorldDir);
        float ViewZenithCosAngle = WorldDirLocal.z;

        // Honor VividSkyLight LowerHemisphereIsSolidColor to prevent underground skylight leaks.
        if (_SkyAtmosLowerHemisphere.w > 0.5f && ViewZenithCosAngle < 0.0f)
        {
            return float4(SanitizeLuminance(_SkyAtmosLowerHemisphere.rgb), 1.0f);
        }

        float3 LinearSkyLuminance = 0.0f;
        if (ViewHeight < VIVID_ATMOS_TOP_RADIUS_KM * VIVID_PLANET_RADIUS_RATIO_SAFE_EDGE)
        {
            float3 WorldPosLocal = float3(0.0f, 0.0f, ViewHeight);
            bool IntersectGround = VividRaySphereIntersectNearest(WorldPosLocal, WorldDirLocal, 0.0f, VIVID_ATMOS_BOTTOM_RADIUS_KM) >= 0.0f;

            float2 uv;
            VividSkyViewLutParamsToUv(IntersectGround, ViewZenithCosAngle, WorldDirLocal, ViewHeight, VIVID_ATMOS_BOTTOM_RADIUS_KM, _SkyAtmosSkyViewLutSize, uv);
            float4 SkyLut = _SkyViewLutTexture.SampleLevel(sampler_LinearClamp, uv, 0.0f);
            // Convert from pre-exposed SkyViewLUT back to exposure-independent physical linear radiance.
            LinearSkyLuminance = SkyLut.rgb * _SkyAtmosSkyLuminanceFactor.rgb * VividGetOneOverPreExposure();
        }
        else
        {
            float3 rayL;
            float rayT;
            RayMarchAtmosphereFallback(WorldPosKm, WorldDir, true, 9000000.0f, 1.0f, rayL, rayT);
            LinearSkyLuminance = rayL * _SkyAtmosSkyLuminanceFactor.rgb;
        }

        return float4(SanitizeLuminance(LinearSkyLuminance), 1.0f);
    }

    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "VividRenderPipeline"
        }

        Pass
        {
            Name "SkyAtmosphereComposite"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha, Zero One

            HLSLPROGRAM
            #pragma fragment FragComposite
            ENDHLSL
        }

        Pass
        {
            Name "SkyAtmosphereSkyOnly"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha, Zero One

            HLSLPROGRAM
            #pragma fragment FragSkyOnly
            ENDHLSL
        }

        Pass
        {
            Name "SkyAtmosphereCubemapBake"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma fragment FragCubemapBake
            ENDHLSL
        }
    }

    FallBack Off
}
