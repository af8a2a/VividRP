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

#endif
