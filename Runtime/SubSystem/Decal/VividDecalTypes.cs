using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.SubSystem.Decal
{
    public enum VividDecalBlendMode : uint
    {
        Standard = 0u,
        Stain = 1u,
        Wetness = 2u,
        EmissiveAdditive = 3u,
    }

    [Flags]
    public enum VividDecalChannelWriteMask : uint
    {
        None = 0u,
        BaseColor = 1u << 0,
        Normal = 1u << 1,
        Roughness = 1u << 2,
        Metallic = 1u << 3,
        AmbientOcclusion = 1u << 4,
        Emissive = 1u << 5,
        WetnessCoat = 1u << 6,
        NormalOverride = 1u << 7,

        DefaultPBR = BaseColor | Normal | Roughness | Metallic | AmbientOcclusion,
    }

    public readonly struct VividDecalHandle : IEquatable<VividDecalHandle>
    {
        public static readonly VividDecalHandle Invalid = default;

        public readonly int SlotIndex;
        public readonly uint Generation;

        internal VividDecalHandle(int slotIndex, uint generation)
        {
            SlotIndex = slotIndex;
            Generation = generation;
        }

        public bool IsValid => Generation != 0u && SlotIndex >= 0;

        public bool Equals(VividDecalHandle other) => SlotIndex == other.SlotIndex && Generation == other.Generation;

        public override bool Equals(object obj) => obj is VividDecalHandle other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(SlotIndex, Generation);

        public static bool operator ==(VividDecalHandle left, VividDecalHandle right) => left.Equals(right);

        public static bool operator !=(VividDecalHandle left, VividDecalHandle right) => !left.Equals(right);
    }

    /// <summary>
    /// Zero-allocation descriptor for spawning runtime/gameplay decals (bullet holes, footsteps, scorch marks)
    /// directly into the GPU-resident ring buffer without creating a GameObject or MonoBehaviour.
    /// </summary>
    public struct VividRuntimeDecalDesc
    {
        public Vector3 WorldPosition;
        public Quaternion WorldRotation;
        public Vector3 BoxSize;
        public VividDecalMaterial Material;
        public Color TintColor;
        public float Opacity;
        public int DrawOrder;
        public float LifetimeSeconds;
        public float FadeOutSeconds;
        public byte DecalLayerMask;
        public bool OverrideLayerMask;

        public static VividRuntimeDecalDesc CreateDefault(
            Vector3 worldPosition,
            Quaternion worldRotation,
            Vector3 boxSize,
            VividDecalMaterial material)
        {
            return new VividRuntimeDecalDesc
            {
                WorldPosition = worldPosition,
                WorldRotation = worldRotation,
                BoxSize = boxSize,
                Material = material,
                TintColor = Color.white,
                Opacity = 1.0f,
                DrawOrder = 0,
                LifetimeSeconds = 30.0f,
                FadeOutSeconds = 2.0f,
                DecalLayerMask = 0xFF,
                OverrideLayerMask = false,
            };
        }
    }

    /// <summary>
    /// GPU-shared decal material record (112 bytes, 16-byte aligned).
    /// Must match VividDecalMaterialGpuData in VividDecalCommon.hlsl byte-for-byte.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividDecalMaterialGpuData
    {
        public const int Stride = 112;
        public const uint InvalidTextureIndex = 0xFFFFFFFFu;
        public const uint TextureFlagSeparateMetallicRoughness = 1u << 0;

        public float4 baseColor;
        public float4 emissiveAndAo;
        public float4 materialParams;
        public float4 fadeAndCoatParams;
        public uint4 textureIndices;
        public float4 uvScaleBias;
        public uint flagsAndWriteMask;
        public float edgeBlendDistance;
        public float2 fadeDistanceParams;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackFlagsAndWriteMask(
            VividDecalBlendMode blendMode,
            VividDecalChannelWriteMask writeMask,
            byte defaultLayerMask,
            uint textureFlags = 0u)
        {
            return ((uint)blendMode & 0xFu)
                   | (((uint)writeMask & 0xFFu) << 4)
                   | (((uint)defaultLayerMask & 0xFFu) << 12)
                   | ((textureFlags & 0xFu) << 20);
        }

        public static VividDecalMaterialGpuData CreateDefault()
        {
            return new VividDecalMaterialGpuData
            {
                baseColor = new float4(1.0f, 1.0f, 1.0f, 1.0f),
                emissiveAndAo = new float4(0.0f, 0.0f, 0.0f, 1.0f),
                materialParams = new float4(0.0f, 0.5f, 1.0f, 0.0f),
                fadeAndCoatParams = new float4(0.05f, 0.0f, 1.0f, 0.2f),
                textureIndices = new uint4(
                    InvalidTextureIndex,
                    InvalidTextureIndex,
                    InvalidTextureIndex,
                    InvalidTextureIndex),
                uvScaleBias = new float4(1.0f, 1.0f, 0.0f, 0.0f),
                flagsAndWriteMask = PackFlagsAndWriteMask(
                    VividDecalBlendMode.Standard,
                    VividDecalChannelWriteMask.DefaultPBR,
                    0xFF),
                edgeBlendDistance = 0.0f,
                fadeDistanceParams = new float2(0.0f, 0.0f),
            };
        }
    }

    /// <summary>
    /// GPU-shared decal instance record (128 bytes, 2 cachelines, 16-byte aligned).
    /// Pre-stores both worldToDecal (3x4) and orthonormal decal basis + OBB half-extents + bounding sphere
    /// so neither culling nor pixel shading ever computes a 4x4 matrix inverse.
    /// Must match VividDecalInstanceGpuData in VividDecalCommon.hlsl byte-for-byte.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividDecalInstanceGpuData
    {
        public const int Stride = 128;
        public const uint InstanceFlagActive = 1u << 0;
        public const uint InstanceFlagOverrideLayerMask = 1u << 1;
        public const uint InstanceFlagRuntimeRing = 1u << 2;

        public float4 worldToDecalRow0;
        public float4 worldToDecalRow1;
        public float4 worldToDecalRow2;
        public float4 worldRightAndHalfExtentX;
        public float4 worldUpAndHalfExtentY;
        public float4 worldForwardAndHalfExtentZ;
        public float4 worldCenterAndRadius;
        public uint materialIndex;
        public uint sortKey;
        public uint flagsAndLayerMask;
        public uint packedTintColor;

        private static readonly quaternion s_ProjectorToDecalRotation =
            quaternion.Euler(math.radians(-90.0f), 0.0f, 0.0f);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackSortKey(int drawOrder, uint stableSequence)
        {
            uint biasedOrder = (uint)math.clamp(drawOrder + 32768, 0, 65535);
            return (biasedOrder << 16) | (stableSequence & 0xFFFFu);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackFlagsAndLayerMask(
            bool active,
            bool overrideLayerMask,
            bool isRuntimeRing,
            byte layerMask,
            float opacityFade)
        {
            uint flags = (active ? InstanceFlagActive : 0u)
                         | (overrideLayerMask ? InstanceFlagOverrideLayerMask : 0u)
                         | (isRuntimeRing ? InstanceFlagRuntimeRing : 0u);
            uint halfOpacity = math.f32tof16(math.saturate(opacityFade)) & 0xFFFFu;
            return (flags & 0x7u)
                   | (((uint)layerMask & 0xFFu) << 3)
                   | (halfOpacity << 16);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static uint PackTintColorRGBA8(Color linearOrSrgbColor, float opacityMultiplier)
        {
            Color linear = linearOrSrgbColor.linear;
            uint r = (uint)math.clamp(math.round(math.saturate(linear.r) * 255.0f), 0.0f, 255.0f);
            uint g = (uint)math.clamp(math.round(math.saturate(linear.g) * 255.0f), 0.0f, 255.0f);
            uint b = (uint)math.clamp(math.round(math.saturate(linear.b) * 255.0f), 0.0f, 255.0f);
            uint a = (uint)math.clamp(math.round(math.saturate(linearOrSrgbColor.a * opacityMultiplier) * 255.0f), 0.0f, 255.0f);
            return r | (g << 8) | (b << 16) | (a << 24);
        }

        public static VividDecalInstanceGpuData Build(
            float3 worldCenter,
            quaternion worldRotation,
            float3 projectorBoxSize,
            uint materialIndex,
            int drawOrder,
            uint stableSequence,
            Color tintColor,
            float opacity,
            byte layerMask,
            bool overrideLayerMask,
            bool isRuntimeRing)
        {
            // Authoring convention (matches existing DecalSystem/HDRP):
            // Projector local X = width, local Y = height, local Z = projection depth.
            // Decal space rotates by -90 deg around X so Y is projection depth and XZ is UV plane.
            float3 safeBoxSize = math.max(math.abs(projectorBoxSize), new float3(1e-4f));
            float3 decalSize = new float3(safeBoxSize.x, safeBoxSize.z, safeBoxSize.y);
            quaternion decalRotation = math.mul(math.normalize(worldRotation), s_ProjectorToDecalRotation);

            float3 rightWS = math.normalize(math.mul(decalRotation, new float3(1.0f, 0.0f, 0.0f)));
            float3 upWS = math.normalize(math.mul(decalRotation, new float3(0.0f, 1.0f, 0.0f)));
            float3 forwardWS = math.normalize(math.mul(decalRotation, new float3(0.0f, 0.0f, 1.0f)));

            float3 invScale = 1.0f / decalSize;
            float3 row0Vec = rightWS * invScale.x;
            float3 row1Vec = upWS * invScale.y;
            float3 row2Vec = forwardWS * invScale.z;

            float3 halfExtents = decalSize * 0.5f;
            float radius = math.length(halfExtents);

            return new VividDecalInstanceGpuData
            {
                worldToDecalRow0 = new float4(row0Vec, -math.dot(row0Vec, worldCenter)),
                worldToDecalRow1 = new float4(row1Vec, -math.dot(row1Vec, worldCenter)),
                worldToDecalRow2 = new float4(row2Vec, -math.dot(row2Vec, worldCenter)),
                worldRightAndHalfExtentX = new float4(rightWS, halfExtents.x),
                worldUpAndHalfExtentY = new float4(upWS, halfExtents.y),
                worldForwardAndHalfExtentZ = new float4(forwardWS, halfExtents.z),
                worldCenterAndRadius = new float4(worldCenter, radius),
                materialIndex = materialIndex,
                sortKey = PackSortKey(drawOrder, stableSequence),
                flagsAndLayerMask = PackFlagsAndLayerMask(
                    active: true,
                    overrideLayerMask: overrideLayerMask,
                    isRuntimeRing: isRuntimeRing,
                    layerMask: layerMask,
                    opacityFade: opacity),
                packedTintColor = PackTintColorRGBA8(tintColor, 1.0f),
            };
        }
    }

    /// <summary>
    /// GPU-side lifetime metadata for runtime ring-buffer decals (8 bytes).
    /// Allows CullDecalsGPU to evaluate lifetime fade-out and expiration entirely on the GPU.
    /// Must match VividDecalLifetimeGpuData in VividDecalCommon.hlsl byte-for-byte.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividDecalLifetimeGpuData
    {
        public const int Stride = 8;

        public float expireTime;       // <= 0 means infinite lifetime (static projector)
        public float invFadeOutDuration;

        public static readonly VividDecalLifetimeGpuData Infinite = new()
        {
            expireTime = 0.0f,
            invFadeOutDuration = 0.0f,
        };
    }

    /// <summary>
    /// Intermediate GPU-written view-space culling bounds for visible decals (96 bytes, 16-byte aligned).
    /// Produced by CullDecalsGPU and consumed by BuildDecalClusterGrid.
    /// Must match VividVisibleDecalCullBounds in VividDecalCommon.hlsl byte-for-byte.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividVisibleDecalCullBounds
    {
        public const int Stride = 96;

        public float4 viewCenterAndRadius;
        public float4 viewAxisXAndMinZ;
        public float4 viewAxisYAndMaxZ;
        public float4 viewAxisZAndFade;
        public float4 screenMinMaxPixel;
        public uint4 meta; // x = instanceIndex, y = sortKey, z = minSlice | (maxSlice << 16), w = reserved
    }
}
