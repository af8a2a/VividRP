// Ported verbatim from Unreal Engine Engine/Shaders/Private/ACES/ACESDisplayEncoding.ush
// Copyright Epic Games, Inc. All Rights Reserved.
// <ACEStransformID>urn:ampas:aces:transformId:v2.0:Lib.Academy.DisplayEncoding.a2.v1</ACEStransformID>
// <ACESuserName>Display Encoding Functions</ACESuserName>

#ifndef VIVID_ACES2_DISPLAY_ENCODING_HLSL
#define VIVID_ACES2_DISPLAY_ENCODING_HLSL

#include "ACES2OutputTransform.hlsl"

float3 apply_white_scale(float3 XYZluminance,
                         ODTParams PARAMS,
                         bool _invert)
{
    float3 RGB_w = mul(PARAMS.OUTPUT_XYZ_TO_RGB, PARAMS.XYZ_w_limit);
    float3 RGB_w_f = (1. / referenceLuminance) * RGB_w;
    float scale = 1. / max(max(RGB_w_f[0], RGB_w_f[1]), RGB_w_f[2]);
    // scale factor is equal to 1/largestChannel

    return (_invert ? (1. / scale) : scale) * XYZluminance;
}

float3 clamp_zero_to_peakLuminance(float3 XYZ_in,
                                   ODTParams PARAMS)
{
    float3 rgb = mul(PARAMS.LIMIT_XYZ_TO_RGB, XYZ_in);

    // Clamp to relative peakLuminance in RGB space prior to white scaling
    rgb = clamp(rgb, 0.0, PARAMS.peakLuminance / referenceLuminance);

    float3 XYZ = mul(PARAMS.LIMIT_RGB_TO_XYZ, rgb);

    return XYZ;
}

float3 white_limiting(float3 XYZ_in,
                      ODTParams PARAMS,
                      bool scale_white,
                      bool _invert = false)
{
    float3 XYZ = XYZ_in;

    // Clamp to peak luminance
    XYZ = clamp_zero_to_peakLuminance(XYZ, PARAMS);

    // White point scaling
    XYZ = scale_white ? apply_white_scale(XYZ, PARAMS, _invert) : XYZ;

    return XYZ;
}

#endif // VIVID_ACES2_DISPLAY_ENCODING_HLSL
