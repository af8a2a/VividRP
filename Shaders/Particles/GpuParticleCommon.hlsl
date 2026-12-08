#ifndef VIVID_GPU_PARTICLE_COMMON_INCLUDED
#define VIVID_GPU_PARTICLE_COMMON_INCLUDED

// Must match VividRP.Runtime.Particle.GPU.VividGpuParticle byte-for-byte (96 bytes).
struct VividGpuParticle
{
    float4 PositionSize; // xyz = position, w = current size
    float4 VelocityAge;  // xyz = velocity, w = age (seconds)
    float4 Color;        // rgba = current linear color
    float4 Params;       // x = startLifetime, y = startSize, z = rotationZ (rad), w = angularVelocityZ (rad/s)
    float4 Orientation;  // xyzw = unit 3D orientation quaternion
    float4 AngularState; // xyz = 3D angular velocity (rad/s), w = grounded state (0 = airborne, 1 = grounded)
};

static const uint VIVID_GPU_PARTICLE_COUNTER_ALIVE_CURRENT = 0u;
static const uint VIVID_GPU_PARTICLE_COUNTER_ALIVE_NEXT    = 1u;
static const uint VIVID_GPU_PARTICLE_COUNTER_DEAD_COUNT    = 2u;
static const uint VIVID_GPU_PARTICLE_LUT_SAMPLES           = 64u;
static const uint VIVID_GPU_PARTICLE_MAX_COLLISION_PLANES  = 8u;

static const uint VIVID_GPU_COLLISION_NONE               = 0u;
static const uint VIVID_GPU_COLLISION_PLANES             = 1u;
static const uint VIVID_GPU_COLLISION_GLOBAL_SDF         = 2u;
static const uint VIVID_GPU_COLLISION_SCREEN_SPACE_DEPTH = 3u;

uint VividGpuParticlePcgHash(uint v)
{
    uint state = v * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float VividGpuParticleRand01(inout uint rng)
{
    rng = VividGpuParticlePcgHash(rng);
    return float(rng & 0x00FFFFFFu) * (1.0 / 16777216.0);
}

float VividGpuParticleRandRange(inout uint rng, float minVal, float maxVal)
{
    return lerp(minVal, maxVal, VividGpuParticleRand01(rng));
}

float3 VividGpuParticleRandUnitVector(inout uint rng)
{
    float z = VividGpuParticleRandRange(rng, -1.0, 1.0);
    float a = VividGpuParticleRandRange(rng, 0.0, 6.28318530718);
    float r = sqrt(max(0.0, 1.0 - z * z));
    return float3(r * cos(a), r * sin(a), z);
}

float2 VividGpuParticleRandInsideUnitCircle(inout uint rng)
{
    float a = VividGpuParticleRandRange(rng, 0.0, 6.28318530718);
    float r = sqrt(VividGpuParticleRand01(rng));
    return float2(cos(a) * r, sin(a) * r);
}

// Lightweight 3D hash-based gradient noise for GPU turbulence without external textures.
float3 VividGpuParticleHash33(float3 p)
{
    uint3 q = uint3(int3(floor(p)));
    q = q * 1664525u + 1013904223u;
    q.x += q.y * q.z;
    q.y += q.z * q.x;
    q.z += q.x * q.y;
    q ^= q >> 16u;
    q.x += q.y * q.z;
    q.y += q.z * q.x;
    q.z += q.x * q.y;
    return float3(q & 0x00FFFFFFu) * (2.0 / 16777216.0) - 1.0;
}

float3 VividGpuParticleValueNoise3D(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    float3 u = f * f * (3.0 - 2.0 * f);

    float3 n000 = VividGpuParticleHash33(i + float3(0, 0, 0));
    float3 n100 = VividGpuParticleHash33(i + float3(1, 0, 0));
    float3 n010 = VividGpuParticleHash33(i + float3(0, 1, 0));
    float3 n110 = VividGpuParticleHash33(i + float3(1, 1, 0));
    float3 n001 = VividGpuParticleHash33(i + float3(0, 0, 1));
    float3 n101 = VividGpuParticleHash33(i + float3(1, 0, 1));
    float3 n011 = VividGpuParticleHash33(i + float3(0, 1, 1));
    float3 n111 = VividGpuParticleHash33(i + float3(1, 1, 1));

    float3 nx00 = lerp(n000, n100, u.x);
    float3 nx10 = lerp(n010, n110, u.x);
    float3 nx01 = lerp(n001, n101, u.x);
    float3 nx11 = lerp(n011, n111, u.x);
    float3 nxy0 = lerp(nx00, nx10, u.y);
    float3 nxy1 = lerp(nx01, nx11, u.y);
    return lerp(nxy0, nxy1, u.z);
}

// ============================================================================
// 3D Quaternion Helpers for AAA Aerodynamic Leaf & Debris Simulation
// ============================================================================

float4 VividGpuQuatNormalize(float4 q)
{
    float lenSq = dot(q, q);
    return lenSq > 1e-8 ? q * rsqrt(lenSq) : float4(0.0, 0.0, 0.0, 1.0);
}

float4 VividGpuQuatMul(float4 a, float4 b)
{
    return float4(
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
        a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
}

float3 VividGpuQuatRotate(float4 q, float3 v)
{
    float3 t = 2.0 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

float4 VividGpuQuatFromAxisAngle(float3 axis, float angleRad)
{
    float halfAngle = angleRad * 0.5;
    float s, c;
    sincos(halfAngle, s, c);
    return float4(axis * s, c);
}

// Shortest-arc unit quaternion rotating unit vector 'fromDir' onto 'toDir'.
float4 VividGpuQuatFromTo(float3 fromDir, float3 toDir)
{
    float d = clamp(dot(fromDir, toDir), -1.0, 1.0);
    if (d < -0.9995)
    {
        float3 ortho = abs(fromDir.x) < 0.9 ? float3(1.0, 0.0, 0.0) : float3(0.0, 0.0, 1.0);
        float3 axis = normalize(cross(fromDir, ortho));
        return float4(axis, 0.0);
    }
    float3 c = cross(fromDir, toDir);
    return VividGpuQuatNormalize(float4(c, 1.0 + d));
}

// Shoemake uniform random unit 3D quaternion.
float4 VividGpuQuatRandomUniform(inout uint rng)
{
    float u1 = VividGpuParticleRand01(rng);
    float u2 = VividGpuParticleRandRange(rng, 0.0, 6.28318530718);
    float u3 = VividGpuParticleRandRange(rng, 0.0, 6.28318530718);
    float s1 = sqrt(max(0.0, 1.0 - u1));
    float s2 = sqrt(max(0.0, u1));
    return float4(s1 * sin(u2), s1 * cos(u2), s2 * sin(u3), s2 * cos(u3));
}

#endif // VIVID_GPU_PARTICLE_COMMON_INCLUDED
