#ifndef VIVID_OCEAN_SHELTER_INCLUDED
#define VIVID_OCEAN_SHELTER_INCLUDED

// xy: center in world XZ, z: inverse radius squared, w: fractional wave reduction.
// Apply in world space at sampling time so the shelter never repeats with the FFT tiles.
float4 _VividOceanSwellShelter;

float VividOceanSwellScale(float2 worldXZ)
{
    float2 offset = worldXZ - _VividOceanSwellShelter.xy;
    float r2 = dot(offset, offset) * _VividOceanSwellShelter.z;
    float weight = 1.0f - smoothstep(0.25f, 1.0f, r2);
    return 1.0f - weight * _VividOceanSwellShelter.w;
}

// The FFT stores i*k/|k| times height in XZ. For a travelling wave the
// negative projection estimates the rising part of the cycle. Use the raw
// incident wave, before adding run-up, and never use old foam as a trigger.
float VividOceanReefStrike(float3 swell, float2 incident)
{
    float rising = -dot(swell.xz, incident);
    return smoothstep(0.012f, 0.16f, swell.y) * smoothstep(0.0f, 0.092f, rising);
}

// Shared by the contact froth, advected foam source and spray particles.
float VividOceanReefContactWeight(float shoreDist, float cosAttack)
{
    return smoothstep(0.03f, 0.80f, cosAttack) * (1.0f - smoothstep(0.20f, 0.82f, shoreDist));
}

#endif
