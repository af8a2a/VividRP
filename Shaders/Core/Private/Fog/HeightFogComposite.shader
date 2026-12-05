Shader "Hidden/VividRP/HeightFogComposite"
{
    HLSLINCLUDE

    #pragma vertex Vert
    #pragma target 4.5

    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"
    #define VIVID_LFV_USE_VSM_SHADOW 1
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividLocalFogVolumeCommon.hlsl"
    #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"

    TEXTURE2D_X_FLOAT(_CameraDepthTexture);
    TEXTURE2D_X(_InputColor);
    Texture3D<float4> _IntegratedLightScatteringTexture;
    TextureCube _FogInscatteringColorCubemap;
    StructuredBuffer<VividLocalFogVolumePackedInstance> _LocalFogVolumeInstances;
    Texture2DArray<uint> _LocalFogVolumeTileData;
    StructuredBuffer<float4> _VividDistantSkyLightLutBuffer;
    StructuredBuffer<float4> _VividAmbientProbeData;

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

    uint3 VividRand3DPCG16(int3 p)
    {
        uint3 v = uint3(p);
        v = v * 1664525u + 1013904223u;
        v.x += v.y * v.z;
        v.y += v.z * v.x;
        v.z += v.x * v.y;
        v.x += v.y * v.z;
        v.y += v.z * v.x;
        v.z += v.x * v.y;
        return v >> 16u;
    }

    bool IsSkyFarDepth(float deviceDepth)
    {
        return abs(deviceDepth - UNITY_RAW_FAR_CLIP_VALUE) <= 1e-6f;
    }

    float3 SanitizeFogColor(float3 c)
    {
        if (any(isnan(c)) || any(isinf(c)))
            return 0.0f;
        return min(max(c, 0.0f), 64000.0f);
    }

    // Evaluates UE 5.7.4 HeightFog + far-field LocalFogVolume + near-field VolumetricFog composition.
    // Returns float4(PreExposedInscatteringRGB, Transmittance).
    float4 EvaluateCombinedFog(Varyings input)
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 pixPos = input.positionCS.xy;
        int2 pixelCoord = int2(pixPos);
        float deviceDepth = LOAD_TEXTURE2D_X(_CameraDepthTexture, pixelCoord).r;
        bool isSky = IsSkyFarDepth(deviceDepth);

        float2 screenUV = pixPos * _VolFogViewportSize.zw;
        float2 ndcXY = screenUV * 2.0f - 1.0f;
    #if UNITY_UV_STARTS_AT_TOP
        ndcXY.y = -ndcXY.y;
    #endif

        float4 farRelWS = mul(_FogUnjitteredClipToRelWorld, float4(ndcXY, UNITY_RAW_FAR_CLIP_VALUE, 1.0f));
        float3 rayVec = farRelWS.xyz / max(abs(farRelWS.w), 1e-6f);
        float3 worldDir = normalize(rayVec);
        float forwardDot = max(dot(worldDir, _FogCameraForwardWS.xyz), 1e-4f);

        // For sky pixels use 100 km view depth so distant height fog & LFVs integrate cleanly.
        float sceneDepthMeters = isSky ? 100000.0f : LinearEyeDepth(deviceDepth, _ZBufferParams);
        float3 worldPosRelCam = worldDir * (sceneDepthMeters / forwardDot);

        float3 distantSkyLight = _VividDistantSkyLightLutBuffer[0].rgb;

        // 1. Analytical dual-layer Exponential Height Fog (auto-excludes VolumetricFog range along ViewZ).
        float4 heightFog = float4(0.0f, 0.0f, 0.0f, 1.0f);
        if (_FogExponentialParams3.x > 0.0f || _FogExponentialParams2.z > 0.0f)
        {
            heightFog = VividCalculateHeightFog(
                worldPosRelCam,
                _FogInscatteringColorCubemap,
                sampler_LinearClamp,
                distantSkyLight);
        }

        uint3 rand16 = VividRand3DPCG16(int3(pixelCoord, (int)_VolFogHistoryParams.z));
        float3 rand3D01 = float3(rand16) / 65535.0f;
        float3 rand3D = rand3D01 * 2.0f - 1.0f;

        // Interleaved Gradient Noise (Jimenez 2014) with golden-ratio temporal rotation for band-free LFV shadow jitter.
        float ignJitter = frac(52.9829189f * frac(dot(pixPos, float2(0.06711056f, 0.00583715f))) + _VolFogHistoryParams.z * 0.61803398875f);

        // 2. Analytical LocalFogVolumes (128x128 tile list, auto-excludes VolumetricFog range when voxelized).
        if (_LfvTileParams.w > 0.5f)
        {
            uint2 tilePos = uint2(pixPos / max(_LfvTileParams.z, 1.0f));
            float3 lfvSkyLighting = max(SampleSH9(_VividAmbientProbeData, worldDir), 0.0f) * (1.0f / PI);
            uint lfvCount = 0u;
            float4 lfvContrib = VividGetLFVContribution(
                _LocalFogVolumeInstances,
                _LocalFogVolumeTileData,
                tilePos,
                worldPosRelCam,
                lfvSkyLighting,
                true,
                lfvCount,
                ignJitter);

            heightFog = float4(lfvContrib.rgb + heightFog.rgb * lfvContrib.a, lfvContrib.a * heightFog.a);
        }

        // 3. Combine near-field 3D VolumetricFog with per-pixel PCG16 upsample jitter (UE HeightFogPixelShader.usf:86-103).
        float zSlice = VividComputeNormalizedZSliceFromDepth(sceneDepthMeters);
        float3 jitterOffset = _VolFogStartAndFade.z * rand3D;

        float3 volumeUV = float3(
            (pixPos + jitterOffset.xy) * _VolFogScreenToVolumeUV.xy,
            saturate(zSlice + jitterOffset.z * _VolFogInvGridSize.z));
        volumeUV.xy = clamp(volumeUV.xy, 0.0f, _VolFogScreenToVolumeUV.zw);

        float preExposure = VividGetPreExposure();
        float oneOverPreExposure = rcp(preExposure);

        float4 combined = VividCombineVolumetricFog(
            heightFog,
            volumeUV,
            sceneDepthMeters,
            _IntegratedLightScatteringTexture,
            sampler_LinearClamp,
            oneOverPreExposure);

        combined.rgb *= preExposure;
        return float4(SanitizeFogColor(combined.rgb), saturate(combined.a));
    }

    float4 FragInPlace(Varyings input) : SV_Target
    {
        return EvaluateCombinedFog(input);
    }

    float4 FragCopyInput(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float4 sceneColor = LOAD_TEXTURE2D_X(_InputColor, int2(input.positionCS.xy));
        float4 fog = EvaluateCombinedFog(input);
        return float4(sceneColor.rgb * fog.a + fog.rgb, sceneColor.a);
    }

    ENDHLSL

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "VividRenderPipeline"
        }

        // Pass 0: Hardware in-place Blend One SrcAlpha directly onto SceneColor (zero copy RT).
        Pass
        {
            Name "HeightFogComposite"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha, Zero One

            HLSLPROGRAM
            #pragma fragment FragInPlace
            ENDHLSL
        }

        // Pass 1: Copy-composite variant reading _InputColor -> OutputColor (for existing AtmosphericScatteringPass slot).
        Pass
        {
            Name "HeightFogCompositeCopy"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend Off

            HLSLPROGRAM
            #pragma fragment FragCopyInput
            ENDHLSL
        }
    }

    FallBack Off
}
