#ifndef VIVIDRP_BARYCENTRIC_INCLUDED
#define VIVIDRP_BARYCENTRIC_INCLUDED

struct VividBarycentricDerivatives
{
    float3 lambda;
    float3 ddx;
    float3 ddy;
};

float2 ScreenCoordsToNDC(const float2 screenCoords)
{
    float2 ndc = screenCoords.xy * _ScreenSize.zw * 2.0f - 1.0f;
    #ifdef UNITY_UV_STARTS_AT_TOP
    ndc.y *= -1.0f;
    #endif
    return ndc;
}

float2 ScreenCoordsToNDC(const float4 screenCoords)
{
    return ScreenCoordsToNDC(screenCoords.xy);
}

VividBarycentricDerivatives CalculateFullBarycentric(
    const float4 pt0,
    const float4 pt1,
    const float4 pt2,
    const float2 pixelNDC,
    const float2 invWinSize)
{
    VividBarycentricDerivatives result = (VividBarycentricDerivatives) 0;

    float3 invW = rcp(float3(pt0.w, pt1.w, pt2.w));

    float2 ndc0 = pt0.xy * invW.x;
    float2 ndc1 = pt1.xy * invW.y;
    float2 ndc2 = pt2.xy * invW.z;

    float invDet = rcp(determinant(float2x2(ndc2 - ndc1, ndc0 - ndc1)));
    result.ddx = float3(ndc1.y - ndc2.y, ndc2.y - ndc0.y, ndc0.y - ndc1.y) * invDet * invW;
    result.ddy = float3(ndc2.x - ndc1.x, ndc0.x - ndc2.x, ndc1.x - ndc0.x) * invDet * invW;
    float ddxSum = dot(result.ddx, 1.0f.xxx);
    float ddySum = dot(result.ddy, 1.0f.xxx);

    float2 deltaVec = pixelNDC - ndc0;
    float interpInvW = invW.x + deltaVec.x * ddxSum + deltaVec.y * ddySum;
    float interpW = rcp(interpInvW);

    float3 rawLambda;
    rawLambda.x = invW.x + deltaVec.x * result.ddx.x + deltaVec.y * result.ddy.x;
    rawLambda.y = deltaVec.x * result.ddx.y + deltaVec.y * result.ddy.y;
    rawLambda.z = deltaVec.x * result.ddx.z + deltaVec.y * result.ddy.z;
    result.lambda = interpW * rawLambda;

    float2 pixelStepNDC = 2.0f * invWinSize;
    #ifdef UNITY_UV_STARTS_AT_TOP
    pixelStepNDC.y *= -1.0f;
    #endif
    result.ddx *= pixelStepNDC.x;
    result.ddy *= pixelStepNDC.y;
    ddxSum *= pixelStepNDC.x;
    ddySum *= pixelStepNDC.y;

    float interpW_ddx = rcp(interpInvW + ddxSum);
    float interpW_ddy = rcp(interpInvW + ddySum);

    result.ddx = interpW_ddx * (rawLambda + result.ddx) - result.lambda;
    result.ddy = interpW_ddy * (rawLambda + result.ddy) - result.lambda;

    return result;
}

float3 InterpolateWithBarycentric(const VividBarycentricDerivatives barycentric, float v0, float v1, float v2)
{
    float3 mergedValue = float3(v0, v1, v2);
    float3 result;
    result.x = dot(mergedValue, barycentric.lambda);
    result.y = dot(mergedValue, barycentric.ddx);
    result.z = dot(mergedValue, barycentric.ddy);
    return result;
}

float2 InterpolateWithBarycentricNoDerivatives(
    const VividBarycentricDerivatives barycentric,
    float2 v0,
    float2 v1,
    float2 v2)
{
    return float2(
        InterpolateWithBarycentric(barycentric, v0.x, v1.x, v2.x).x,
        InterpolateWithBarycentric(barycentric, v0.y, v1.y, v2.y).x
    );
}

float3 InterpolateWithBarycentricNoDerivatives(
    const VividBarycentricDerivatives barycentric,
    float3 v0,
    float3 v1,
    float3 v2)
{
    return float3(
        InterpolateWithBarycentric(barycentric, v0.x, v1.x, v2.x).x,
        InterpolateWithBarycentric(barycentric, v0.y, v1.y, v2.y).x,
        InterpolateWithBarycentric(barycentric, v0.z, v1.z, v2.z).x
    );
}

float4 InterpolateWithBarycentricNoDerivatives(
    const VividBarycentricDerivatives barycentric,
    float4 v0,
    float4 v1,
    float4 v2)
{
    return float4(
        InterpolateWithBarycentric(barycentric, v0.x, v1.x, v2.x).x,
        InterpolateWithBarycentric(barycentric, v0.y, v1.y, v2.y).x,
        InterpolateWithBarycentric(barycentric, v0.z, v1.z, v2.z).x,
        InterpolateWithBarycentric(barycentric, v0.w, v1.w, v2.w).x
    );
}

VividBarycentricDerivatives InterpolateWithBarycentric(
    const VividBarycentricDerivatives barycentric,
    float3 v0,
    float3 v1,
    float3 v2)
{
    float3 x = InterpolateWithBarycentric(barycentric, v0.x, v1.x, v2.x);
    float3 y = InterpolateWithBarycentric(barycentric, v0.y, v1.y, v2.y);
    float3 z = InterpolateWithBarycentric(barycentric, v0.z, v1.z, v2.z);

    VividBarycentricDerivatives result;
    result.lambda = float3(x.x, y.x, z.x);
    result.ddx = float3(x.y, y.y, z.y);
    result.ddy = float3(x.z, y.z, z.z);
    return result;
}

// Verbatim UE 5.7.4 Engine/Shaders/Private/Barycentrics.ush (lines 72-154):
// Displaced triangle normal-prism barycentric reconstruction & screen-space derivatives
// for Nanite Tessellation VisibilityBuffer Resolve.
float3 VividRayTriangleIntersectBarycentrics(
    const float3 o,
    const float3 rd,
    const float3 v0,
    const float3 v1,
    const float3 v2)
{
    // Moller-Trumbore ray triangle intersect
    const float3 Edge01 = v1 - v0;
    const float3 Edge02 = v2 - v0;
    const float3 Origin0 = o - v0;

    const float3 Dirx02 = cross(rd, Edge02);
    const float Det = dot(Edge01, Dirx02);
    const float InvDet = abs(Det) > 1e-20f ? rcp(Det) : 0.0f;

    float3 UVW;
    UVW.y = InvDet * dot(Origin0, Dirx02);
    UVW.z = InvDet * dot(rd, cross(Origin0, Edge01));
    UVW.x = 1.0f - UVW.y - UVW.z;
    return UVW;
}

float3 VividClosestPointBarycentrics(
    const float3 p,
    const float3 v0,
    const float3 v1,
    const float3 v2)
{
    // Project onto triangle along triangle normal using Det = dot(TriNormal, TriNormal)
    // and scalar triple product identity dot(O, cross(N, E2)) == dot(N, cross(E2, O)).
    const float3 Edge01 = v1 - v0;
    const float3 Edge02 = v2 - v0;
    const float3 Origin0 = p - v0;
    const float3 TriNormal = cross(Edge02, Edge01);
    const float Det = dot(TriNormal, TriNormal);
    const float InvDet = Det > 1e-20f ? rcp(Det) : 0.0f;

    float3 UVW;
    UVW.y = InvDet * dot(TriNormal, cross(Edge02, Origin0));
    UVW.z = InvDet * dot(TriNormal, cross(Origin0, Edge01));
    UVW.x = 1.0f - UVW.y - UVW.z;
    return UVW;
}

VividBarycentricDerivatives VividCalculateDisplacedTriangleBarycentrics(
    const float3 CameraPos,
    const float3 PositionPixel,
    const float3 PositionPixelX,
    const float3 PositionPixelY,
    float3 Position0,
    float3 Position1,
    float3 Position2,
    const float3 Normal0,
    const float3 Normal1,
    const float3 Normal2)
{
    // Solve PositionPixel = sum_i u_i * (Position_i + Normal_i * Height) for Height
    // via 2 Newton iterations (verbatim UE 5.7.4 Barycentrics.ush).
    [unroll]
    for (uint j = 0u; j < 2u; ++j)
    {
        float3 UVW = VividClosestPointBarycentrics(PositionPixel, Position0, Position1, Position2);
        UVW = max(0.0f, UVW);
        const float sumUvw = dot(UVW, float3(1.0f, 1.0f, 1.0f));
        UVW = sumUvw > 1e-12f ? (UVW / sumUvw) : float3(1.0f / 3.0f, 1.0f / 3.0f, 1.0f / 3.0f);

        float3 ClosestPoint = Position0 * UVW.x + Position1 * UVW.y + Position2 * UVW.z;
        float3 ClosestNormal = Normal0 * UVW.x + Normal1 * UVW.y + Normal2 * UVW.z;
        const float normalLenSq = dot(ClosestNormal, ClosestNormal);
        const float Displace = normalLenSq > 1e-12f
            ? (dot(PositionPixel - ClosestPoint, ClosestNormal) / normalLenSq)
            : 0.0f;

        Position0 += Normal0 * Displace;
        Position1 += Normal1 * Displace;
        Position2 += Normal2 * Displace;
    }

    VividBarycentricDerivatives Barycentrics;
    const float3 Edge01 = Position1 - Position0;
    const float3 Edge02 = Position2 - Position0;
    const float3 TriNormal = cross(Edge02, Edge01);
    {
        const float3 Origin0 = PositionPixel - Position0;
        const float Det = dot(TriNormal, TriNormal);
        const float InvDet = Det > 1e-20f ? rcp(Det) : 0.0f;
        Barycentrics.lambda.y = InvDet * dot(TriNormal, cross(Edge02, Origin0));
        Barycentrics.lambda.z = InvDet * dot(TriNormal, cross(Origin0, Edge01));
        Barycentrics.lambda.x = 1.0f - Barycentrics.lambda.y - Barycentrics.lambda.z;
    }

    const float3 CamOrigin0 = CameraPos - Position0;
    const float3 CamOrigin0xEdge01 = cross(CamOrigin0, Edge01);
    {
        const float3 rdX = PositionPixelX - CameraPos;
        const float3 Dirx02 = cross(rdX, Edge02);
        const float Det = dot(Edge01, Dirx02);
        const float InvDet = abs(Det) > 1e-20f ? rcp(Det) : 0.0f;
        float3 uvwX;
        uvwX.y = InvDet * dot(CamOrigin0, Dirx02);
        uvwX.z = InvDet * dot(rdX, CamOrigin0xEdge01);
        uvwX.x = 1.0f - uvwX.y - uvwX.z;
        Barycentrics.ddx = uvwX - Barycentrics.lambda;
    }
    {
        const float3 rdY = PositionPixelY - CameraPos;
        const float3 Dirx02 = cross(rdY, Edge02);
        const float Det = dot(Edge01, Dirx02);
        const float InvDet = abs(Det) > 1e-20f ? rcp(Det) : 0.0f;
        float3 uvwY;
        uvwY.y = InvDet * dot(CamOrigin0, Dirx02);
        uvwY.z = InvDet * dot(rdY, CamOrigin0xEdge01);
        uvwY.x = 1.0f - uvwY.y - uvwY.z;
        Barycentrics.ddy = uvwY - Barycentrics.lambda;
    }
    return Barycentrics;
}

// Low-VGPR 1-iteration Newton displaced barycentrics for smooth Terrain Nanite Tessellation.
// Delays hx/hy screen-derivative unprojection until after the Newton shift so PositionPixelX/Y
// (6 VGPRs) do not stay live across the solve, cuts 1 Newton iteration (~40 FMA + 3 rcp), and
// outputs world position + screen derivatives directly from shifted Edge01/Edge02 so the caller
// can release posWS0..2 immediately before Newton (saving 9 VGPRs + 27 FMAs).
VividBarycentricDerivatives VividCalculateDisplacedTriangleBarycentrics1Iter(
    const float3 CameraPos,
    const float4x4 InvViewProj,
    const float2 PixelNdc,
    const float PixelDepth,
    const float NdcDxStep,
    const float NdcDyStep,
    float3 Position0,
    float3 Position1,
    float3 Position2,
    const float3 Normal0,
    const float3 Normal1,
    const float3 Normal2,
    out float3 outPosWS,
    out float3 outPosWSDdx,
    out float3 outPosWSDdy)
{
    const float4 h0 = mul(InvViewProj, float4(PixelNdc, PixelDepth, 1.0f));
    const float3 PositionPixel = h0.xyz * (rcp(max(abs(h0.w), 1e-6f)) * (h0.w < 0.0f ? -1.0f : 1.0f));
    outPosWS = PositionPixel;

    // Single Newton normal-prism displacement step
    {
        float3 UVW = VividClosestPointBarycentrics(PositionPixel, Position0, Position1, Position2);
        UVW = max(0.0f, UVW);
        const float sumUvw = dot(UVW, float3(1.0f, 1.0f, 1.0f));
        UVW = sumUvw > 1e-12f ? (UVW * rcp(sumUvw)) : float3(1.0f / 3.0f, 1.0f / 3.0f, 1.0f / 3.0f);

        const float3 ClosestPoint = Position0 * UVW.x + Position1 * UVW.y + Position2 * UVW.z;
        const float3 ClosestNormal = Normal0 * UVW.x + Normal1 * UVW.y + Normal2 * UVW.z;
        const float normalLenSq = dot(ClosestNormal, ClosestNormal);
        const float Displace = normalLenSq > 1e-12f
            ? (dot(PositionPixel - ClosestPoint, ClosestNormal) * rcp(normalLenSq))
            : 0.0f;

        Position0 += Normal0 * Displace;
        Position1 += Normal1 * Displace;
        Position2 += Normal2 * Displace;
    }

    VividBarycentricDerivatives Barycentrics;
    const float3 Edge01 = Position1 - Position0;
    const float3 Edge02 = Position2 - Position0;
    {
        const float3 TriNormal = cross(Edge02, Edge01);
        const float3 Origin0 = PositionPixel - Position0;
        const float Det = dot(TriNormal, TriNormal);
        const float InvDet = Det > 1e-20f ? rcp(Det) : 0.0f;
        Barycentrics.lambda.y = InvDet * dot(TriNormal, cross(Edge02, Origin0));
        Barycentrics.lambda.z = InvDet * dot(TriNormal, cross(Origin0, Edge01));
        Barycentrics.lambda.x = 1.0f - Barycentrics.lambda.y - Barycentrics.lambda.z;
    }

    const float3 CamOrigin0 = CameraPos - Position0;
    const float3 CamOrigin0xEdge01 = cross(CamOrigin0, Edge01);
    {
        const float4 col0 = float4(InvViewProj[0][0], InvViewProj[1][0], InvViewProj[2][0], InvViewProj[3][0]);
        const float4 hx = h0 + col0 * NdcDxStep;
        const float3 PositionPixelX = hx.xyz * (rcp(max(abs(hx.w), 1e-6f)) * (hx.w < 0.0f ? -1.0f : 1.0f));
        const float3 rdX = PositionPixelX - CameraPos;
        const float3 Dirx02 = cross(rdX, Edge02);
        const float Det = dot(Edge01, Dirx02);
        const float InvDet = abs(Det) > 1e-20f ? rcp(Det) : 0.0f;
        float3 uvwX;
        uvwX.y = InvDet * dot(CamOrigin0, Dirx02);
        uvwX.z = InvDet * dot(rdX, CamOrigin0xEdge01);
        uvwX.x = 1.0f - uvwX.y - uvwX.z;
        Barycentrics.ddx = uvwX - Barycentrics.lambda;
    }
    {
        const float4 col1 = float4(InvViewProj[0][1], InvViewProj[1][1], InvViewProj[2][1], InvViewProj[3][1]);
        const float4 hy = h0 + col1 * NdcDyStep;
        const float3 PositionPixelY = hy.xyz * (rcp(max(abs(hy.w), 1e-6f)) * (hy.w < 0.0f ? -1.0f : 1.0f));
        const float3 rdY = PositionPixelY - CameraPos;
        const float3 Dirx02 = cross(rdY, Edge02);
        const float Det = dot(Edge01, Dirx02);
        const float InvDet = abs(Det) > 1e-20f ? rcp(Det) : 0.0f;
        float3 uvwY;
        uvwY.y = InvDet * dot(CamOrigin0, Dirx02);
        uvwY.z = InvDet * dot(rdY, CamOrigin0xEdge01);
        uvwY.x = 1.0f - uvwY.y - uvwY.z;
        Barycentrics.ddy = uvwY - Barycentrics.lambda;
    }
    outPosWSDdx = Edge01 * Barycentrics.ddx.y + Edge02 * Barycentrics.ddx.z;
    outPosWSDdy = Edge01 * Barycentrics.ddy.y + Edge02 * Barycentrics.ddy.z;
    return Barycentrics;
}

#endif // VIVIDRP_BARYCENTRIC_INCLUDED
