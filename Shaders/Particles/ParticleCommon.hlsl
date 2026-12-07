#ifndef VIVIDRP_PARTICLE_COMMON_INCLUDED
#define VIVIDRP_PARTICLE_COMMON_INCLUDED

#ifdef DOTS_INSTANCING_ON
    cbuffer UnityDOTSInstancing_BuiltinPropertyMetadata
    {
        uint unity_DOTSInstancingF48_Metadataunity_ObjectToWorld;
        uint unity_DOTSInstancingF48_Metadataunity_WorldToObject;
        uint unity_DOTSInstancingF48_Metadataunity_MatrixPreviousM;
        uint unity_DOTSInstancingF48_Metadataunity_MatrixPreviousMI;
    }

    #define unity_WorldTransformParams LoadDOTSInstancedData_WorldTransformParams()
    #define unity_RenderingLayer LoadDOTSInstancedData_RenderingLayer()
    #define UNITY_SETUP_DOTS_SH_COEFFS
    #define UNITY_SETUP_DOTS_RENDER_BOUNDS
#endif

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividBeerShadowMap.hlsl"
#if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"
#endif
#if defined(VIVID_GPU_PARTICLES)
#include "Packages/com.vivid.render-pipelines/Shaders/Particles/GpuParticleCommon.hlsl"
#endif
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

#if defined(VIVID_GPU_PARTICLES)
StructuredBuffer<VividGpuParticle> _VividGpuParticles;
StructuredBuffer<uint> _VividGpuParticleAliveList;
float4 _VividGpuRendererParams; // x = stretchLengthScale, y = stretchSpeedScale, z = motionMode, w = renderMode
float4 _VividGpuSharedSize;     // x = sizeScale, y = minSize, z = maxSize, w = simulationSpace
float4 _VividGpuPivot;
float4 _VividGpuFlip;
float4 _VividGpuRendererColor;
float4 _VividGpuLocalToWorld0;
float4 _VividGpuLocalToWorld1;
float4 _VividGpuLocalToWorld2;
float4 _VividGpuLocalToWorld3;
#endif

#if defined(VIVID_GPU_PARTICLES) && !defined(UNITY_INSTANCING_ENABLED) && !defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    #define VIVID_PARTICLE_INSTANCE_ID_FIELD uint vividGpuInstanceID : SV_InstanceID;
    #define VIVID_PARTICLE_GET_INSTANCE_ID(input) (input.vividGpuInstanceID)
#elif defined(UNITY_INSTANCING_ENABLED) || defined(UNITY_PROCEDURAL_INSTANCING_ENABLED)
    #define VIVID_PARTICLE_INSTANCE_ID_FIELD
    #define VIVID_PARTICLE_GET_INSTANCE_ID(input) (unity_InstanceID)
#else
    #define VIVID_PARTICLE_INSTANCE_ID_FIELD
    #define VIVID_PARTICLE_GET_INSTANCE_ID(input) (0u)
#endif

#if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
float4 _ShadowBias;
#endif

// Editor picking / selection globals populated by Unity SceneView passes
float4 _SelectionID;
int _ObjectId;
int _PassValue;

// Global opaque depth texture published by ForwardRefractionPass / OpaqueColorPyramidPass for soft particles.
// When unbound (black texture -> 0.0 in Reversed-Z), VividEvaluateSoftParticleFade gracefully returns 1.0.
Texture2D<float> _OpaqueDepthTexture;

// Macro for declaring all BRG/DOTS particle properties inside UnityPerMaterial CBUFFER.
#define VIVID_PARTICLE_COMMON_CBUFFER_FIELDS \
    float4 _BaseColor; \
    float4 _VividParticleSharedData; \
    float4 _VividParticleSpanSharedData; \
    float4 _VividParticlePositionSize; \
    float4 _VividParticleRotation; \
    float4 _VividParticleVelocityStretch; \
    float4 _VividParticleScale; \
    float4 _VividParticleUV; \
    float4 _VividParticleCustomData1; \
    float4 _VividParticleCustomData2; \
    float4 _VividParticleMeshIndex; \
    float _AlphaCutoff; \
    float _AlphaRemapMin; \
    float _AlphaRemapMax; \
    float _VividParticleRenderMode; \
    float _SurfaceType; \
    float _BlendMode; \
    float _SoftParticlesEnabled; \
    float _SoftParticlesNearFadeDistance; \
    float _SoftParticlesFarFadeDistance; \
    float _FogEnabled; \
    float _ApplyPreExposure; \
    float _ShadowOpacityScale;

#if defined(UNITY_DOTS_INSTANCING_ENABLED) && !defined(VIVID_GPU_PARTICLES)
    #define VIVID_PARTICLE_DECLARE_DOTS_INSTANCING() \
        UNITY_DOTS_INSTANCING_START(MaterialPropertyMetadata) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleSharedData) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleSpanSharedData) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticlePositionSize) \
            UNITY_DOTS_INSTANCED_PROP(float4, _BaseColor) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleRotation) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleVelocityStretch) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleScale) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleUV) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleCustomData1) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleCustomData2) \
            UNITY_DOTS_INSTANCED_PROP(float4, _VividParticleMeshIndex) \
        UNITY_DOTS_INSTANCING_END(MaterialPropertyMetadata)

    #define VIVID_PARTICLE_SHARED_DATA_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleSharedData)
    #define VIVID_PARTICLE_SPAN_SHARED_DATA_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleSpanSharedData)
    #define VIVID_PARTICLE_POSITION_SIZE_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticlePositionSize)
    #define VIVID_PARTICLE_INSTANCE_COLOR_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _BaseColor)
    #define VIVID_PARTICLE_ROTATION_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleRotation)
    #define VIVID_PARTICLE_VELOCITY_STRETCH_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleVelocityStretch)
    #define VIVID_PARTICLE_SCALE_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleScale)
    #define VIVID_PARTICLE_UV_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleUV)
    #define VIVID_PARTICLE_CUSTOM_DATA1_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleCustomData1)
    #define VIVID_PARTICLE_CUSTOM_DATA2_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleCustomData2)
    #define VIVID_PARTICLE_MESH_INDEX_METADATA UNITY_DOTS_INSTANCED_METADATA_NAME(float4, _VividParticleMeshIndex)
#else
    #define VIVID_PARTICLE_DECLARE_DOTS_INSTANCING()
#endif

struct VividParticleData
{
    float4 positionSize;
    float4 instanceColor;
    float4 rotation;
    float4 velocityStretch;
    float4 scale;
    float4 uv;
    float4 customData1;
    float4 customData2;
    float4 meshIndex;
    float4 sharedSize;
    float4 rendererParameters;
    float4 localToWorld0;
    float4 localToWorld1;
    float4 localToWorld2;
    float4 localToWorld3;
    float3 pivot;
    float3 flip;
    float visible;
    float renderMode;
    float simulationSpace;
    uint particleIndex;
    uint sharpIndex;
};

struct VividParticleGeometry
{
    float3 positionRWS;
    float3 previousPositionRWS;
    float3 normalWS;
    float4 tangentWS;
    float2 uv;
    float visible;
    float motionMode;
};

static const uint VIVID_PARTICLE_PAGE_BASE_MASK = 0x00ffffffu;
static const uint VIVID_PARTICLE_PAGE_COUNT_SHIFT = 24u;
static const uint VIVID_PARTICLE_SHARED_DATA_STRIDE = 224u;
static const uint VIVID_PARTICLE_BASE_COLOR_BIT = 1u << 3u;
static const uint VIVID_PARTICLE_ROTATION_BIT = 1u << 4u;
static const uint VIVID_PARTICLE_VELOCITY_STRETCH_BIT = 1u << 5u;
static const uint VIVID_PARTICLE_SCALE_BIT = 1u << 6u;
static const uint VIVID_PARTICLE_UV_BIT = 1u << 7u;
static const uint VIVID_PARTICLE_CUSTOM_DATA1_BIT = 1u << 8u;
static const uint VIVID_PARTICLE_CUSTOM_DATA2_BIT = 1u << 9u;
static const uint VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_0 = 0u;
static const uint VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_1 = 1u;
static const uint VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_2 = 2u;
static const uint VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_3 = 3u;
static const uint VIVID_PARTICLE_SHARED_RENDERER_PARAMETERS = 6u;
static const uint VIVID_PARTICLE_SHARED_VISIBILITY = 8u;
static const uint VIVID_PARTICLE_SHARED_RUNTIME_FLAGS = 9u;
static const uint VIVID_PARTICLE_SHARED_PIVOT = 12u;
static const uint VIVID_PARTICLE_SHARED_FLIP = 13u;

float3 VividRotateParticleVector(float3 value, float4 rotation)
{
    float rotationLengthSq = dot(rotation, rotation);
    if (rotationLengthSq <= 0.000001)
        return value;

    rotation *= rsqrt(rotationLengthSq);
    float3 t = 2.0 * cross(rotation.xyz, value);
    return value + rotation.w * t + cross(rotation.xyz, t);
}

float3 VividSafeNormalizeParticleVector(float3 value, float3 fallback)
{
    float lengthSq = dot(value, value);
    return lengthSq > 0.000001 ? value * rsqrt(lengthSq) : fallback;
}

float3 VividTransformParticleSimulationPosition(VividParticleData particle, float3 position)
{
    if (particle.simulationSpace >= 0.5)
        return position;

    return particle.localToWorld0.xyz * position.x
        + particle.localToWorld1.xyz * position.y
        + particle.localToWorld2.xyz * position.z
        + particle.localToWorld3.xyz;
}

float3 VividTransformParticleSimulationDirection(VividParticleData particle, float3 direction)
{
    if (particle.simulationSpace >= 0.5)
        return direction;

    return particle.localToWorld0.xyz * direction.x
        + particle.localToWorld1.xyz * direction.y
        + particle.localToWorld2.xyz * direction.z;
}

uint VividParticleHash(uint value)
{
    value = ((value >> ((value >> 28u) + 4u)) ^ value) * 277803737u;
    return (value >> 22u) ^ value;
}

bool VividShouldFlipParticleAxis(uint particleIndex, float probability, uint salt)
{
    if (probability <= 0.0)
        return false;

    if (probability >= 1.0)
        return true;

    uint hash = VividParticleHash((particleIndex + 1u) * 747796405u + salt);
    return (float)hash * (1.0 / 4294967295.0) < probability;
}

#if defined(VIVID_GPU_PARTICLES)
#define VIVID_PARTICLE_DEFINE_LOADERS() \
    VividParticleData VividLoadParticleData(float2 particleSlot, uint gpuInstanceID) \
    { \
        uint particleIndex = _VividGpuParticleAliveList[gpuInstanceID]; \
        VividGpuParticle p = _VividGpuParticles[particleIndex]; \
        float halfAngle = p.Params.z * 0.5; \
        VividParticleData data; \
        data.positionSize = p.PositionSize; \
        data.instanceColor = p.Color * _VividGpuRendererColor; \
        data.rotation = float4(0.0, 0.0, sin(halfAngle), cos(halfAngle)); \
        data.velocityStretch = float4(p.VelocityAge.xyz, 0.0); \
        data.scale = float4(p.PositionSize.www * _VividGpuSharedSize.x, 1.0); \
        data.uv = float4(0.0, 0.0, 1.0, 1.0); \
        data.customData1 = 0.0; \
        data.customData2 = 0.0; \
        data.meshIndex = float4(0.0, 1.0, 0.0, 0.0); \
        data.sharedSize = float4(_VividGpuSharedSize.xyz, 1.0); \
        data.rendererParameters = _VividGpuRendererParams; \
        data.localToWorld0 = _VividGpuLocalToWorld0; \
        data.localToWorld1 = _VividGpuLocalToWorld1; \
        data.localToWorld2 = _VividGpuLocalToWorld2; \
        data.localToWorld3 = _VividGpuLocalToWorld3; \
        data.pivot = _VividGpuPivot.xyz; \
        data.flip = _VividGpuFlip.xyz; \
        data.visible = p.PositionSize.w > 0.0 ? 1.0 : 0.0; \
        data.renderMode = _VividGpuRendererParams.w; \
        data.simulationSpace = _VividGpuSharedSize.w; \
        data.particleIndex = particleIndex; \
        data.sharpIndex = 0u; \
        return data; \
    }
#elif defined(UNITY_DOTS_INSTANCING_ENABLED)
float4 VividLoadParticleFloat4(uint metadata, uint particleIndex, uint sharpIndex, uint dataPerSharpBits, uint dataBit, float4 defaultValue)
{
    if (metadata == 0u)
        return defaultValue;

    uint address = metadata & kAddressMask;
    if (IsDOTSInstancedProperty(metadata))
        address += particleIndex * 16u;
    else if ((dataPerSharpBits & dataBit) != 0u)
        address += sharpIndex * 16u;

    return asfloat(DOTSInstanceData_Load4(address));
}

float3 VividLoadParticleFloat3(
    uint metadata,
    uint particleIndex,
    uint sharpIndex,
    uint dataPerSharpBits,
    uint dataBit,
    float3 defaultValue)
{
    if (metadata == 0u)
        return defaultValue;

    uint address = metadata & kAddressMask;
    if (IsDOTSInstancedProperty(metadata))
        address += particleIndex * 12u;
    else if ((dataPerSharpBits & dataBit) != 0u)
        address += sharpIndex * 12u;

    return asfloat(DOTSInstanceData_Load3(address));
}

uint VividLoadParticlePackedColor(
    uint metadata,
    uint particleIndex,
    uint sharpIndex,
    uint dataPerSharpBits,
    uint dataBit,
    uint defaultValue)
{
    if (metadata == 0u)
        return defaultValue;

    uint address = metadata & kAddressMask;
    if (IsDOTSInstancedProperty(metadata))
        address += particleIndex * 4u;
    else if ((dataPerSharpBits & dataBit) != 0u)
        address += sharpIndex * 4u;

    return DOTSInstanceData_Load(address);
}

float4 VividUnpackParticleColor(uint value)
{
    return float4(
        value & 0xffu,
        (value >> 8u) & 0xffu,
        (value >> 16u) & 0xffu,
        (value >> 24u) & 0xffu) * (1.0 / 255.0);
}

uint4 VividLoadParticleUint4(uint metadata, uint dataIndex, uint4 defaultValue)
{
    if (metadata == 0u)
        return defaultValue;

    uint address = metadata & kAddressMask;
    if (IsDOTSInstancedProperty(metadata))
        address += dataIndex * 16u;

    return DOTSInstanceData_Load4(address);
}

float4 VividLoadParticleSharedFloat4(uint metadata, uint sharpIndex, uint elementIndex, float4 defaultValue)
{
    if (metadata == 0u)
        return defaultValue;

    uint address = (metadata & kAddressMask)
        + sharpIndex * VIVID_PARTICLE_SHARED_DATA_STRIDE
        + elementIndex * 16u;
    return asfloat(DOTSInstanceData_Load4(address));
}
#endif

// Shader files call this macro after declaring UnityPerMaterial and VIVID_PARTICLE_DECLARE_DOTS_INSTANCING().
#if defined(VIVID_GPU_PARTICLES)
#define VIVID_PARTICLE_DEFINE_LOADERS() \
    VividParticleData VividLoadParticleData(float2 particleSlot, uint gpuInstanceID) \
    { \
        uint particleIndex = _VividGpuParticleAliveList[gpuInstanceID]; \
        VividGpuParticle p = _VividGpuParticles[particleIndex]; \
        float halfAngle = p.Params.z * 0.5; \
        VividParticleData data; \
        data.positionSize = p.PositionSize; \
        data.instanceColor = p.Color * _VividGpuRendererColor; \
        data.rotation = float4(0.0, 0.0, sin(halfAngle), cos(halfAngle)); \
        data.velocityStretch = float4(p.VelocityAge.xyz, 0.0); \
        data.scale = float4(p.PositionSize.www * _VividGpuSharedSize.x, 1.0); \
        data.uv = float4(0.0, 0.0, 1.0, 1.0); \
        data.customData1 = 0.0; \
        data.customData2 = 0.0; \
        data.meshIndex = float4(0.0, 1.0, 0.0, 0.0); \
        data.sharedSize = float4(_VividGpuSharedSize.xyz, 1.0); \
        data.rendererParameters = _VividGpuRendererParams; \
        data.localToWorld0 = _VividGpuLocalToWorld0; \
        data.localToWorld1 = _VividGpuLocalToWorld1; \
        data.localToWorld2 = _VividGpuLocalToWorld2; \
        data.localToWorld3 = _VividGpuLocalToWorld3; \
        data.pivot = _VividGpuPivot.xyz; \
        data.flip = _VividGpuFlip.xyz; \
        data.visible = p.PositionSize.w > 0.0 ? 1.0 : 0.0; \
        data.renderMode = _VividGpuRendererParams.w; \
        data.simulationSpace = _VividGpuSharedSize.w; \
        data.particleIndex = particleIndex; \
        data.sharpIndex = 0u; \
        return data; \
    }
#elif defined(UNITY_DOTS_INSTANCING_ENABLED)
#define VIVID_PARTICLE_DEFINE_LOADERS() \
    uint VividResolveParticleIndex( \
        float2 particleSlot, \
        out float visible, \
        out uint sharpIndex, \
        out float4 rendererParameters) \
    { \
        uint instanceIndex = GetDOTSInstanceIndex(); \
        sharpIndex = 0u; \
        uint4 spanData = VividLoadParticleUint4( \
            VIVID_PARTICLE_SPAN_SHARED_DATA_METADATA, \
            instanceIndex, \
            uint4( \
                0u, \
                instanceIndex & VIVID_PARTICLE_PAGE_BASE_MASK, \
                instanceIndex >> VIVID_PARTICLE_PAGE_COUNT_SHIFT, \
                0u)); \
        sharpIndex = spanData.x; \
        rendererParameters = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            sharpIndex, \
            VIVID_PARTICLE_SHARED_RENDERER_PARAMETERS, \
            float4(2.0, 0.0, 0.0, _VividParticleRenderMode)); \
        if (rendererParameters.w < 3.5) \
        { \
            uint slot = (uint)(particleSlot.x + 0.5); \
            visible = slot <= spanData.z ? 1.0 : 0.0; \
            return spanData.y + min(slot, spanData.z); \
        } \
        visible = 1.0; \
        return spanData.y; \
    } \
    VividParticleData VividLoadParticleData(float2 particleSlot, uint gpuInstanceID) \
    { \
        VividParticleData data; \
        uint particleIndex = VividResolveParticleIndex( \
            particleSlot, \
            data.visible, \
            data.sharpIndex, \
            data.rendererParameters); \
        data.particleIndex = particleIndex; \
        float4 sharedVisibility = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_VISIBILITY, \
            float4(0.0, 0.0, 0.0, 1.0)); \
        uint dataPerSharpBits = (uint)(sharedVisibility.x + 0.5); \
        data.positionSize = VividLoadParticleFloat4(VIVID_PARTICLE_POSITION_SIZE_METADATA, particleIndex, data.sharpIndex, dataPerSharpBits, 0u, float4(0.0, 0.0, 0.0, 1.0)); \
        data.instanceColor = VividUnpackParticleColor(VividLoadParticlePackedColor( \
            VIVID_PARTICLE_INSTANCE_COLOR_METADATA, \
            particleIndex, \
            data.sharpIndex, \
            dataPerSharpBits, \
            VIVID_PARTICLE_BASE_COLOR_BIT, \
            0xffffffffu)); \
        data.rotation = VividLoadParticleFloat4(VIVID_PARTICLE_ROTATION_METADATA, particleIndex, data.sharpIndex, dataPerSharpBits, VIVID_PARTICLE_ROTATION_BIT, float4(0.0, 0.0, 0.0, 1.0)); \
        data.velocityStretch = float4(VividLoadParticleFloat3( \
            VIVID_PARTICLE_VELOCITY_STRETCH_METADATA, \
            particleIndex, \
            data.sharpIndex, \
            dataPerSharpBits, \
            VIVID_PARTICLE_VELOCITY_STRETCH_BIT, \
            float3(0.0, 1.0, 0.0)), 0.0); \
        data.scale = float4(VividLoadParticleFloat3( \
            VIVID_PARTICLE_SCALE_METADATA, \
            particleIndex, \
            data.sharpIndex, \
            dataPerSharpBits, \
            VIVID_PARTICLE_SCALE_BIT, \
            data.positionSize.www), 1.0); \
        data.uv = VividLoadParticleFloat4(VIVID_PARTICLE_UV_METADATA, particleIndex, data.sharpIndex, dataPerSharpBits, VIVID_PARTICLE_UV_BIT, float4(0.0, 0.0, 1.0, 1.0)); \
        data.customData1 = VividLoadParticleFloat4(VIVID_PARTICLE_CUSTOM_DATA1_METADATA, particleIndex, data.sharpIndex, dataPerSharpBits, VIVID_PARTICLE_CUSTOM_DATA1_BIT, float4(0.0, 0.0, 0.0, 0.0)); \
        data.customData2 = VividLoadParticleFloat4(VIVID_PARTICLE_CUSTOM_DATA2_METADATA, particleIndex, data.sharpIndex, dataPerSharpBits, VIVID_PARTICLE_CUSTOM_DATA2_BIT, float4(0.0, 0.0, 0.0, 0.0)); \
        data.meshIndex = VividLoadParticleFloat4(VIVID_PARTICLE_MESH_INDEX_METADATA, particleIndex, data.sharpIndex, dataPerSharpBits, 0u, float4(0.0, 1.0, 0.0, 0.0)); \
        data.sharedSize = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            5u, \
            float4(1.0, 0.0, 0.0, 1.0)); \
        data.renderMode = data.rendererParameters.w; \
        data.localToWorld0 = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_0, \
            float4(1.0, 0.0, 0.0, 0.0)); \
        data.localToWorld1 = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_1, \
            float4(0.0, 1.0, 0.0, 0.0)); \
        data.localToWorld2 = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_2, \
            float4(0.0, 0.0, 1.0, 0.0)); \
        data.localToWorld3 = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_LOCAL_TO_WORLD_3, \
            float4(0.0, 0.0, 0.0, 1.0)); \
        float4 runtimeFlags = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_RUNTIME_FLAGS, \
            float4(1.0, 0.0, 0.0, 0.0)); \
        data.simulationSpace = runtimeFlags.x; \
        data.pivot = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_PIVOT, \
            float4(0.0, 0.0, 0.0, 0.0)).xyz; \
        data.flip = VividLoadParticleSharedFloat4( \
            VIVID_PARTICLE_SHARED_DATA_METADATA, \
            data.sharpIndex, \
            VIVID_PARTICLE_SHARED_FLIP, \
            float4(0.0, 0.0, 0.0, 0.0)).xyz; \
        data.visible *= sharedVisibility.w >= 0.0 ? 1.0 : 0.0; \
        return data; \
    }
#else
#define VIVID_PARTICLE_DEFINE_LOADERS() \
    VividParticleData VividLoadParticleData(float2 particleSlot, uint gpuInstanceID) \
    { \
        VividParticleData data; \
        data.positionSize = _VividParticlePositionSize; \
        data.instanceColor = _BaseColor; \
        data.rotation = _VividParticleRotation; \
        data.velocityStretch = _VividParticleVelocityStretch; \
        data.scale = _VividParticleScale; \
        data.uv = _VividParticleUV; \
        data.customData1 = _VividParticleCustomData1; \
        data.customData2 = _VividParticleCustomData2; \
        data.meshIndex = _VividParticleMeshIndex; \
        data.sharedSize = float4(1.0, 0.0, 0.0, 1.0); \
        data.rendererParameters = float4(2.0, 0.0, 0.0, _VividParticleRenderMode); \
        data.localToWorld0 = float4(1.0, 0.0, 0.0, 0.0); \
        data.localToWorld1 = float4(0.0, 1.0, 0.0, 0.0); \
        data.localToWorld2 = float4(0.0, 0.0, 1.0, 0.0); \
        data.localToWorld3 = float4(0.0, 0.0, 0.0, 1.0); \
        data.pivot = 0.0; \
        data.flip = 0.0; \
        data.visible = 1.0; \
        data.renderMode = _VividParticleRenderMode; \
        data.simulationSpace = 1.0; \
        data.particleIndex = 0u; \
        data.sharpIndex = 0u; \
        return data; \
    }
#endif

VividParticleGeometry VividEvaluateParticleGeometry(
    VividParticleData particle,
    float3 positionOS,
    float3 normalOS,
    float4 tangentOS,
    float2 uv0,
    float billboardNormalBlend)
{
    VividParticleGeometry geom;
    geom.visible = particle.visible;
    geom.uv = uv0 * particle.uv.zw + particle.uv.xy;
    geom.motionMode = particle.rendererParameters.z;
    geom.positionRWS = 0.0;
    geom.previousPositionRWS = 0.0;
    geom.normalWS = float3(0.0, 1.0, 0.0);
    geom.tangentWS = float4(1.0, 0.0, 0.0, 1.0);

    if (particle.visible <= 0.0)
        return geom;

    float3 centerRWS = VividTransformParticleSimulationPosition(particle, particle.positionSize.xyz);
    float3 velocityRWS = VividTransformParticleSimulationDirection(particle, particle.velocityStretch.xyz);

    float3 scale3 = max(particle.scale.xyz, 0.0001.xxx);
    float minSize = particle.sharedSize.y;
    float maxSize = particle.sharedSize.z;
    scale3 = max(scale3, minSize.xxx);
    if (maxSize > 0.0)
        scale3 = min(scale3, max(maxSize, minSize).xxx);

    float4x4 viewToWorld = GetViewToWorldMatrix();
    float3 viewRight = normalize(float3(viewToWorld._m00, viewToWorld._m10, viewToWorld._m20));
    float3 viewUp = normalize(float3(viewToWorld._m01, viewToWorld._m11, viewToWorld._m21));
    float3 viewForward = -normalize(float3(viewToWorld._m02, viewToWorld._m12, viewToWorld._m22));

    float3 flipSign = float3(
        VividShouldFlipParticleAxis(particle.particleIndex, particle.flip.x, 0x9E3779B9u) ? -1.0 : 1.0,
        VividShouldFlipParticleAxis(particle.particleIndex, particle.flip.y, 0xBB67AE85u) ? -1.0 : 1.0,
        VividShouldFlipParticleAxis(particle.particleIndex, particle.flip.z, 0x3C6EF372u) ? -1.0 : 1.0);

    float3 particleLocal = positionOS * flipSign;
    float3 rotatedParticleLocal = VividRotateParticleVector(
        particleLocal - particle.pivot,
        particle.rotation);
    float3 meshLocal = rotatedParticleLocal * scale3;

    float3 basisX = viewRight;
    float3 basisY = viewUp;
    float3 basisZ = -viewForward;

    if (particle.renderMode < 0.5)
    {
        // Camera-facing Billboard
        geom.positionRWS = centerRWS + viewRight * meshLocal.x + viewUp * meshLocal.y;
        float3 flatN = -viewForward;
        float3 sphereN = VividSafeNormalizeParticleVector(
            viewRight * (particleLocal.x * 2.0) + viewUp * (particleLocal.y * 2.0) + flatN,
            flatN);
        geom.normalWS = VividSafeNormalizeParticleVector(lerp(flatN, sphereN, saturate(billboardNormalBlend)), flatN);
        float3 rotRight = VividRotateParticleVector(float3(1.0, 0.0, 0.0), particle.rotation);
        float3 tangentDir = viewRight * rotRight.x + viewUp * rotRight.y;
        geom.tangentWS = float4(VividSafeNormalizeParticleVector(tangentDir, viewRight), 1.0);
    }
    else if (particle.renderMode < 1.5)
    {
        // Stretched Billboard
        float3 stretchUp = VividSafeNormalizeParticleVector(velocityRWS, viewUp);
        float3 stretchRight = VividSafeNormalizeParticleVector(cross(viewForward, stretchUp), viewRight);
        float3 stretchNormal = VividSafeNormalizeParticleVector(cross(stretchRight, stretchUp), -viewForward);
        float stretchBaseSize = max(scale3.y, 0.0001);
        float stretchLength = max(
            stretchBaseSize,
            stretchBaseSize * particle.rendererParameters.x
                + length(velocityRWS) * particle.rendererParameters.y);
        geom.positionRWS = centerRWS
            + stretchRight * meshLocal.x
            + stretchUp * (rotatedParticleLocal.y * stretchLength);
        float3 sphereN = VividSafeNormalizeParticleVector(
            stretchRight * (particleLocal.x * 2.0) + stretchUp * (particleLocal.y * 2.0) + stretchNormal,
            stretchNormal);
        geom.normalWS = VividSafeNormalizeParticleVector(lerp(stretchNormal, sphereN, saturate(billboardNormalBlend)), stretchNormal);
        geom.tangentWS = float4(stretchRight, 1.0);
    }
    else if (particle.renderMode < 2.5)
    {
        // Horizontal Billboard (XZ plane)
        geom.positionRWS = centerRWS
            + float3(1.0, 0.0, 0.0) * meshLocal.x
            + float3(0.0, 0.0, 1.0) * meshLocal.y;
        geom.normalWS = float3(0.0, 1.0, 0.0);
        float3 rotRight = VividRotateParticleVector(float3(1.0, 0.0, 0.0), particle.rotation);
        geom.tangentWS = float4(VividSafeNormalizeParticleVector(float3(rotRight.x, 0.0, rotRight.y), float3(1.0, 0.0, 0.0)), 1.0);
    }
    else if (particle.renderMode < 3.5)
    {
        // Vertical Billboard (Y-up facing camera horizontally)
        float3 cameraPositionRWS = float3(viewToWorld._m03, viewToWorld._m13, viewToWorld._m23);
        float3 toCamera = cameraPositionRWS - centerRWS;
        toCamera.y = 0.0;
        float toCameraLength = length(toCamera);
        float3 verticalNormal = toCameraLength > 0.0001
            ? toCamera / toCameraLength
            : -float3(viewToWorld._m02, 0.0, viewToWorld._m22);
        verticalNormal = VividSafeNormalizeParticleVector(verticalNormal, -viewForward);
        float3 verticalRight = VividSafeNormalizeParticleVector(cross(float3(0.0, 1.0, 0.0), verticalNormal), viewRight);
        geom.positionRWS = centerRWS
            + verticalRight * meshLocal.x
            + float3(0.0, 1.0, 0.0) * meshLocal.y;
        float3 sphereN = VividSafeNormalizeParticleVector(
            verticalRight * (particleLocal.x * 2.0) + float3(0.0, particleLocal.y * 2.0, 0.0) + verticalNormal,
            verticalNormal);
        geom.normalWS = VividSafeNormalizeParticleVector(lerp(verticalNormal, sphereN, saturate(billboardNormalBlend)), verticalNormal);
        geom.tangentWS = float4(verticalRight, 1.0);
    }
    else
    {
        // 3D Mesh particle
        geom.positionRWS = centerRWS + meshLocal;
        float3 invScale = rcp(max(scale3, 0.0001.xxx));
        float3 localN = normalOS * flipSign * invScale;
        float3 rotatedN = VividRotateParticleVector(localN, particle.rotation);
        geom.normalWS = VividSafeNormalizeParticleVector(
            VividTransformParticleSimulationDirection(particle, rotatedN),
            float3(0.0, 1.0, 0.0));
        float3 localT = tangentOS.xyz * flipSign;
        float3 rotatedT = VividRotateParticleVector(localT, particle.rotation);
        float3 worldT = VividSafeNormalizeParticleVector(
            VividTransformParticleSimulationDirection(particle, rotatedT),
            float3(1.0, 0.0, 0.0));
        float flipParity = flipSign.x * flipSign.y * flipSign.z;
        geom.tangentWS = float4(worldT, (tangentOS.w < 0.0 ? -1.0 : 1.0) * flipParity);
    }

    // Object motion mode (1): back-project particle position by world velocity * frame dt.
    // Camera motion mode (0): reuse current world position with previous camera VP matrix.
    float dt = max(unity_DeltaTime.x, 0.0);
    geom.previousPositionRWS = (geom.motionMode > 0.5 && geom.motionMode < 1.5)
        ? (geom.positionRWS - velocityRWS * dt)
        : geom.positionRWS;

    return geom;
}

float VividLinearizeParticleDepth(float rawDepth)
{
    if (unity_OrthoParams.w > 0.5)
    {
#if UNITY_REVERSED_Z
        return lerp(_ProjectionParams.y, _ProjectionParams.z, 1.0 - rawDepth);
#else
        return lerp(_ProjectionParams.y, _ProjectionParams.z, rawDepth);
#endif
    }

    return LinearEyeDepth(rawDepth, _ZBufferParams);
}

float VividEvaluateSoftParticleFade(
    float4 positionCS,
    float3 positionWS,
    float softEnabled,
    float nearFade,
    float farFade,
    float contrast)
{
    if (softEnabled <= 0.5)
        return 1.0;

    uint depthWidth = 0u;
    uint depthHeight = 0u;
    _OpaqueDepthTexture.GetDimensions(depthWidth, depthHeight);
    if (depthWidth <= 1u || depthHeight <= 1u)
        return 1.0;

    int2 pixelCoord = clamp(
        int2(positionCS.xy),
        int2(0, 0),
        int2((int)depthWidth - 1, (int)depthHeight - 1));
    float rawSceneDepth = _OpaqueDepthTexture.Load(int3(pixelCoord, 0));
#if UNITY_REVERSED_Z
    // Unbound texture (0.0) or sky far plane: do not fade out particles.
    if (rawSceneDepth <= 1e-6)
        return 1.0;
#else
    if (rawSceneDepth >= 1.0 - 1e-6)
        return 1.0;
#endif

    // Linearize both scene depth and particle fragment depth in the exact same hardware Z space
    // so camera-relative world space (RWS) never double-subtracts camera translation.
    float sceneEyeDepth = VividLinearizeParticleDepth(rawSceneDepth);
    float particleEyeDepth = VividLinearizeParticleDepth(positionCS.z);
    float depthDiff = sceneEyeDepth - particleEyeDepth;
    float fadeRange = max(farFade - nearFade, 1e-4);
    float fade = saturate((depthDiff - nearFade) / fadeRange);
    float safeContrast = max(contrast, 1e-4);
    if (abs(safeContrast - 1.0) > 1e-4)
        fade = fade <= 0.0 ? 0.0 : pow(fade, safeContrast);
    return fade;
}

float VividEvaluateSoftParticleFade(
    float4 positionCS,
    float3 positionWS,
    float softEnabled,
    float nearFade,
    float farFade)
{
    return VividEvaluateSoftParticleFade(positionCS, positionWS, softEnabled, nearFade, farFade, 1.0);
}

float3 VividApplyParticleExposureAndFog(
    float3 colorLinear,
    float alpha,
    float3 positionWS,
    float2 screenPixelCoord,
    float surfaceType,
    float blendMode,
    float applyPreExposure,
    float fogEnabled)
{
    bool isTransparent = surfaceType > 0.5;
    bool isMultiply = isTransparent && blendMode > 2.5;
    bool isAdditive = isTransparent && blendMode > 1.5 && blendMode <= 2.5;
    bool isPremultiply = isTransparent && blendMode > 0.5 && blendMode <= 1.5;

    // Multiply blend multiplies directly into the scene buffer, so never pre-expose it.
    float3 finalColor = (!isMultiply && applyPreExposure > 0.5)
        ? VividApplyPreExposure(max(colorLinear, 0.0.xxx))
        : max(colorLinear, 0.0.xxx);

    if (fogEnabled > 0.5)
    {
        float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(positionWS, screenPixelCoord);
        if (isMultiply)
            finalColor = lerp(1.0.xxx, finalColor, envFog.a);
        else if (isAdditive)
            finalColor *= envFog.a;
        else if (isPremultiply)
            finalColor = finalColor * envFog.a + envFog.rgb * saturate(alpha);
        else
            finalColor = finalColor * envFog.a + envFog.rgb;
    }

    return finalColor;
}

void VividApplyParticleHeterogeneousVolumeOcclusion(
    inout float3 rgb,
    inout float alpha,
    float3 positionRWS,
    float2 screenPixelCoord,
    float surfaceType,
    float blendMode)
{
    VividApplyHeterogeneousVolumeOcclusionToTransparent(
        rgb,
        alpha,
        positionRWS,
        screenPixelCoord,
        surfaceType,
        blendMode);
}

#if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
float4 VividApplyParticleShadowClamping(float4 positionCS)
{
#if UNITY_REVERSED_Z
    float clampedZ = min(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#else
    float clampedZ = max(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#endif
    positionCS.z = lerp(positionCS.z, clampedZ, round(_ShadowBias.z) == 1.0 ? 1.0 : 0.0);
    return positionCS;
}

void VividApplyParticleShadowAlpha(
    float alpha,
    float2 screenPos,
    float surfaceType,
    float alphaCutoff,
    float shadowOpacityScale)
{
#if defined(_ALPHATEST_ON)
    clip(alpha - alphaCutoff);
#else
    if (surfaceType > 0.5)
    {
        float effectiveAlpha = saturate(alpha * max(shadowOpacityScale, 0.0));
        float ign = frac(52.9829189 * frac(dot(floor(screenPos), float2(0.06711056, 0.00583715))));
        clip(effectiveAlpha - ign - 1e-4);
    }
#endif
}
#endif

#endif // VIVIDRP_PARTICLE_COMMON_INCLUDED
