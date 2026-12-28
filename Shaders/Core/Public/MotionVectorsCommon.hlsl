#ifndef VIVIDRP_MOTION_VECTORS_COMMON_INCLUDED
#define VIVIDRP_MOTION_VECTORS_COMMON_INCLUDED

#include "MotionVectorEncoding.hlsl"
#define VIVIDRP_MOTION_VECTOR_NO_MOTION_SENTINEL 0.0
#define VIVIDRP_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD (0.01 * _ScreenSize.zw)

struct VividMotionVectorOutput
{
    float2 motionUV : SV_Target0;
    float objectMotionDepth : SV_Target1;
};

void EncodeMotionVector(float2 motionVector, out float2 outBuffer)
{
    outBuffer = motionVector;
}

VividMotionVectorOutput EncodeNoMotionVector()
{
    VividMotionVectorOutput output;
    output.motionUV = float2(0.0, 0.0);
    output.objectMotionDepth = VIVIDRP_OBJECT_MOTION_DEPTH_NO_MOTION;
    return output;
}

bool ForceNoMotionVector()
{
#if defined(DOTS_INSTANCING_ON)
    return false;
#else
    return unity_MotionVectorsParams.y == 0.0;
#endif
}

float2 CalcNdcMotionVectorFromCsPositionsUnchecked(float4 positionCS, float4 previousPositionCS, float maxClipMotion)
{
    float2 positionNDC = positionCS.xy * rcp(positionCS.w);
    float2 previousPositionNDC = previousPositionCS.xy * rcp(previousPositionCS.w);
    float2 velocity = positionNDC - previousPositionNDC;

    velocity.x = abs(velocity.x) < VIVIDRP_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD.x ? 0.0 : velocity.x;
    velocity.y = abs(velocity.y) < VIVIDRP_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD.y ? 0.0 : velocity.y;
    velocity = clamp(
        velocity,
        -maxClipMotion + VIVIDRP_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD,
        maxClipMotion - VIVIDRP_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD);

#if UNITY_UV_STARTS_AT_TOP
    velocity.y = -velocity.y;
#endif

    return velocity * 0.5;
}

float2 CalcNdcMotionVectorFromCsPositions(float4 positionCS, float4 previousPositionCS, float maxClipMotion)
{
    if (ForceNoMotionVector())
        return float2(0.0, 0.0);

    return CalcNdcMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS, maxClipMotion);
}

float2 CalcNdcMotionVectorFromCsPositions(float4 positionCS, float4 previousPositionCS)
{
    return CalcNdcMotionVectorFromCsPositions(positionCS, previousPositionCS, 2.0);
}

float2 CalcCameraNdcMotionVectorFromCsPositions(float4 positionCS, float4 previousPositionCS)
{
    return CalcNdcMotionVectorFromCsPositions(positionCS, previousPositionCS, 1.0);
}

float2 EncodeMotionUVFromCsPositions(float4 positionCS, float4 previousPositionCS)
{
    if (ForceNoMotionVector() || positionCS.w <= 0.0 || previousPositionCS.w <= 0.0)
        return float2(0.0, 0.0);

    return CalcNdcMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS, 2.0);
}

float2 EncodeCameraMotionUVFromCsPositions(float4 positionCS, float4 previousPositionCS)
{
    if (ForceNoMotionVector() || positionCS.w <= 0.0 || previousPositionCS.w <= 0.0)
        return float2(0.0, 0.0);

    return CalcNdcMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS, 1.0);
}

VividMotionVectorOutput EncodeMotionVectorFromCsPositionsUnchecked(float4 positionCS, float4 previousPositionCS)
{
    if (positionCS.w <= 0.0 || previousPositionCS.w <= 0.0)
        return EncodeNoMotionVector();

    VividMotionVectorOutput output;
    output.motionUV = CalcNdcMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS, 2.0);
    output.objectMotionDepth = VividEncodeObjectMotionDepthRatio(
        positionCS.z * rcp(positionCS.w),
        previousPositionCS.z * rcp(previousPositionCS.w));
    return output;
}

VividMotionVectorOutput EncodeCameraMotionVectorFromCsPositionsUnchecked(float4 positionCS, float4 previousPositionCS)
{
    if (positionCS.w <= 0.0 || previousPositionCS.w <= 0.0)
        return EncodeNoMotionVector();

    VividMotionVectorOutput output;
    output.motionUV = CalcNdcMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS, 1.0);
    output.objectMotionDepth = VIVIDRP_OBJECT_MOTION_DEPTH_NONE;
    return output;
}

VividMotionVectorOutput EncodeMotionVectorFromCsPositions(float4 positionCS, float4 previousPositionCS)
{
    if (ForceNoMotionVector())
        return EncodeNoMotionVector();

    return EncodeMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS);
}

VividMotionVectorOutput EncodeCameraMotionVectorFromCsPositions(float4 positionCS, float4 previousPositionCS)
{
    if (ForceNoMotionVector())
        return EncodeNoMotionVector();

    return EncodeCameraMotionVectorFromCsPositionsUnchecked(positionCS, previousPositionCS);
}

#endif
