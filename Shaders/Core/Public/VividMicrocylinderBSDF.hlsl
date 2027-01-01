#ifndef VIVIDRP_MICROCYLINDER_BSDF_INCLUDED
#define VIVIDRP_MICROCYLINDER_BSDF_INCLUDED

// I. Sadeghi, O. Bisker, J. De Deken and H. W. Jensen,
// A Practical Microcylinder Appearance Model for Cloth Rendering, TOG 32(2), 2013.
// All angular quantities below are radians. L and V point away from the patch.
// See Documentation~/Material/MicrocylinderCloth.md for the 8D parameter choices.
struct VividMicrocylinderThread
{
    float gammaS;
    float gammaV;
    float kd;
    float bend; // Symmetric linear tangent curve from -bend to +bend.
};

struct VividMicrocylinderCloth
{
    float3 tangentWS;
    float3 albedo;
    float eta;
    float correlationWidth;
    float coverage;
    float shareU;
    VividMicrocylinderThread yarnU;
    VividMicrocylinderThread yarnV;
    float2 haloU; // Optional second surface Gaussian: (standard deviation in radians, area fraction).
};

// Eq. 2, 3 use a unit-area Gaussian. Eq. 9, 13 use a unit-height Gaussian.
float VividMicrocylinderU(float sigma, float angle)
{
    float x = angle / sigma;
    return exp(-0.5f * x * x);
}

float VividMicrocylinderG(float sigma, float angle)
{
    return VividMicrocylinderU(sigma, angle) / (2.5066282746310005f * sigma);
}

// Sample 09 extends only the surface distribution in Eq. 2. Both components
// share thetaH, Fresnel and masking. Redistribute the unit area of the core.
float VividMicrocylinderSurfaceG(float sigma, float thetaH, float2 halo)
{
    float core = VividMicrocylinderG(sigma, thetaH);
    if (halo.y <= 0.0f || halo.x <= sigma)
        return core;
    return lerp(core, VividMicrocylinderG(halo.x, thetaH), halo.y);
}

// Unpolarized dielectric power reflectance given the incident and Snell-refracted cosines.
float VividMicrocylinderFr(float eta, float ci, float ct)
{
    float rs = (ci - eta * ct) / (ci + eta * ct);
    float rp = (eta * ci - ct) / (eta * ci + ct);
    return 0.5f * (rs * rs + rp * rp);
}

float VividMicrocylinderCorrelation(float i, float r, float sigma)
{
    float ci = max(cos(i), 0.0f);
    float cr = max(cos(r), 0.0f);
    return lerp(ci * cr, min(ci, cr), VividMicrocylinderU(sigma, i - r));
}

// Local coordinates are (t, b, n). Both projections use the *tilted* normal.
struct VividMicrocylinderAngles
{
    float theta;
    float cosTheta;
    float phi;
    float psi;
};

VividMicrocylinderAngles VividMicrocylinderProject(float3 w)
{
    VividMicrocylinderAngles a;
    a.cosTheta = length(w.yz);
    a.theta = atan2(w.x, a.cosTheta); // Fig. 9, elevation above the normal plane
    a.phi = atan2(w.y, w.z);
    a.psi = atan2(w.x, w.z);         // Fig. 14, projection onto the (t,n) plane
    return a;
}

// Eqs. 2-4. Separate scattered surface (achromatic) and volume (dyed) coefficients.
float2 VividMicrocylinderScattering(VividMicrocylinderThread yarn, float eta,
    VividMicrocylinderAngles i, VividMicrocylinderAngles r, float2 halo)
{
    float thetaH = 0.5f * (i.theta + r.theta);
    float cosThetaD = cos(0.5f * (i.theta - r.theta));
    float cosHalfPhiD = cos(0.5f * (i.phi - r.phi));
    float ci = saturate(cosThetaD * cosHalfPhiD);
    float ct = sqrt(1.0f - (1.0f - ci * ci) / (eta * eta));
    float Fr = VividMicrocylinderFr(eta, ci, ct);
    float F = (1.0f - Fr) * (1.0f - VividMicrocylinderFr(rcp(eta), ct, ci));
    float frs = Fr * cosHalfPhiD * VividMicrocylinderSurfaceG(yarn.gammaS, thetaH, halo);
    float frv = F * ((1.0f - yarn.kd) * VividMicrocylinderG(yarn.gammaV, thetaH) + yarn.kd)
        / (i.cosTheta + r.cosTheta);
    return float2(frs, frv) / (cosThetaD * cosThetaD);
}

// Rotate tangent and normal together by alpha in the (t,n) plane (Fig. 12).
float3 VividMicrocylinderRotate(float3 w, float sinAlpha, float cosAlpha)
{
    return float3(w.x * cosAlpha + w.z * sinAlpha, w.y, w.z * cosAlpha - w.x * sinAlpha);
}

// xy = mean(fs M P cos(theta_i)), z = mean(P). Do not normalize U and V separately.
float3 VividMicrocylinderAverage(VividMicrocylinderThread yarn, float eta, float sigma,
    float3 L, float3 V, float2 halo)
{
    uint count = yarn.bend > 0.0f ? 4u : 1u;
    float3 sum = 0.0f;
    [loop]
    for (uint j = 0u; j < count; ++j)
    {
        float alpha = yarn.bend * ((2.0f * j + 1.0f) / (float)count - 1.0f);
        float s, c;
        sincos(alpha, s, c);
        float3 wi = VividMicrocylinderRotate(L, s, c);
        float3 wr = VividMicrocylinderRotate(V, s, c);
        // Eqs. 7-8, 11-12 both vanish for a self-masked tangent. This also
        // excludes undefined azimuths on the cylinder axis before atan2.
        if (wi.z <= 0.0f || wr.z <= 0.0f)
            continue;

        VividMicrocylinderAngles i = VividMicrocylinderProject(wi);
        VividMicrocylinderAngles r = VividMicrocylinderProject(wr);
        float M = VividMicrocylinderCorrelation(i.phi, r.phi, sigma); // Eq. 9
        float P = VividMicrocylinderCorrelation(i.psi, r.psi, sigma); // Eq. 13
        float2 fs = VividMicrocylinderScattering(yarn, eta, i, r, halo);
        sum += float3(fs * (M * P * i.cosTheta), P);
    }
    return sum / (float)count;
}

// Eqs. 1, 5-6, 10, 14-15 evaluated for a single incident direction. Multiply by
// incident radiance and dOmega only. The curve cosine is already in the sum.
float3 VividEvaluateMicrocylinder(VividMicrocylinderCloth cloth, float3 N, float3 V, float3 L)
{
    float nDotV = dot(N, V);
    if (nDotV <= 0.0f || dot(N, L) <= 0.0f || cloth.coverage <= 0.0f)
        return 0.0f;

    float3 T = cloth.tangentWS - N * dot(N, cloth.tangentWS);
    // Missing UV tangents can coincide with N on an axis-aligned surface.
    if (dot(T, T) <= 1e-8f)
        T = cross(abs(N.z) < 0.9f ? float3(0, 0, 1) : float3(0, 1, 0), N);
    T = normalize(T);
    float3 B = cross(N, T);
    float3 wi = float3(dot(T, L), dot(B, L), dot(N, L));
    float3 wr = float3(dot(T, V), dot(B, V), nDotV);
    float a1 = cloth.coverage * cloth.shareU;
    float a2 = cloth.coverage - a1;
    float3 weighted = a1 * VividMicrocylinderAverage(cloth.yarnU, cloth.eta, cloth.correlationWidth, wi, wr, cloth.haloU)
        + a2 * VividMicrocylinderAverage(cloth.yarnV, cloth.eta, cloth.correlationWidth,
            float3(wi.y, -wi.x, wi.z), float3(wr.y, -wr.x, wr.z), 0.0f);
    float Q = weighted.z + (1.0f - cloth.coverage) * nDotV;
    return Q > 0.0f ? (weighted.x + weighted.y * cloth.albedo) / Q : 0.0f;
}

#endif
