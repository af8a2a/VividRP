#ifndef VIVIDRP_MOTION_VECTOR_ENCODING_INCLUDED
#define VIVIDRP_MOTION_VECTOR_ENCODING_INCLUDED

// 2.5D Motion encoding:
// - RT0 (R16G16_SFloat): linear UV displacement (curUV - prevUV, including RT Y-sign).
// - RT1 (R16_SFloat, ObjectMotionDepth):
//     == 0.0 : static / camera-only pixel (reconstruct previous depth from camera matrices)
//     >  0.0 : dynamic object depth ratio = clamp(prevDeviceZ / max(currDeviceZ, 1e-6), 1e-4, 65504.0)
//     <  0.0 : NoMotion sentinel (-1.0); RT0 stores clean (0.0, 0.0) for TAA/TSR/DLSS/FSR3.
#define VIVIDRP_OBJECT_MOTION_DEPTH_NONE (0.0)
#define VIVIDRP_OBJECT_MOTION_DEPTH_NO_MOTION (-1.0)

float VividEncodeObjectMotionDepthRatio(float currDeviceZ, float prevDeviceZ)
{
    float ratio = prevDeviceZ * rcp(max(currDeviceZ, 1e-6));
    return isfinite(ratio) ? clamp(ratio, 1e-4, 65504.0) : 1.0;
}

bool VividIsNoMotionDepth(float objectMotionDepth)
{
    return objectMotionDepth < 0.0;
}

bool VividHasObjectVelocity(float objectMotionDepth)
{
    return objectMotionDepth > 0.0;
}

float VividPreviousDeviceZ(float objectMotionDepth, float deviceZ, float previousCameraDeviceZ)
{
    return VividHasObjectVelocity(objectMotionDepth)
        ? (deviceZ * objectMotionDepth)
        : previousCameraDeviceZ;
}

float2 VividDecodeMotionUV(float2 motionUV)
{
    return motionUV;
}

float2 VividDecodeMotionUV(float4 motionUV)
{
    return motionUV.xy;
}

void DecodeMotionVector(float2 encoded, out float2 motionVector)
{
    motionVector = encoded;
}

void DecodeMotionVector(float4 encoded, out float2 motionVector)
{
    motionVector = encoded.xy;
}

#endif
