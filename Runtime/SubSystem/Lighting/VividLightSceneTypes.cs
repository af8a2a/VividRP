using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace VividRP.Runtime.Lighting
{
    public enum VividLocalLightKind : uint
    {
        Point = 0u,
        Spot = 1u,
        Box = 2u,
        Tube = 3u,
        Rect = 4u,
    }

    public enum VividLightBucket : uint
    {
        ShadowedPunctual = 0u,
        ShadowedArea = 1u,
        UnshadowedPunctual = 2u,
        UnshadowedArea = 3u,
    }

    [Flags]
    public enum VividLocalLightFlags : uint
    {
        None = 0u,
        KindMask = 0x7u,
        IsArea = 1u << 3,
        Active = 1u << 4,
        AffectVolumetric = 1u << 5,
        CastShadows = 1u << 6,
        IsDynamicZone = 1u << 7,
        ReGIREligible = 1u << 8,
        IsPreviewScene = 1u << 9,
        BucketShift = 10u,
        BucketMask = 0x3u << 10,
    }

    [Flags]
    public enum VividDirectionalLightFlags : uint
    {
        None = 0u,
        Active = 1u << 0,
        CastShadows = 1u << 1,
        AffectVolumetric = 1u << 2,
        InteractsWithSky = 1u << 3,
        IsPreviewScene = 1u << 4,
    }

    /// <summary>
    /// CPU-side versioned handle into VividLightScene's Zone A persistent local light pool.
    /// Non-serialized; SceneToken invalidates stale handles across scene rebuilds / domain reloads.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct VividLightHandle : IEquatable<VividLightHandle>
    {
        public static readonly VividLightHandle Invalid = new(-1, 0u, 0u);

        public readonly int Index;
        public readonly uint Generation;
        public readonly uint SceneToken;

        public VividLightHandle(int index, uint generation, uint sceneToken)
        {
            Index = index;
            Generation = generation;
            SceneToken = sceneToken;
        }

        public bool IsValid => Index >= 0 && Generation != 0u && SceneToken != 0u;

        public bool Equals(VividLightHandle other)
        {
            return Index == other.Index
                && Generation == other.Generation
                && SceneToken == other.SceneToken;
        }

        public override bool Equals(object obj)
        {
            return obj is VividLightHandle other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = Index;
                hash = (hash * 397) ^ (int) Generation;
                hash = (hash * 397) ^ (int) SceneToken;
                return hash;
            }
        }

        public static bool operator ==(VividLightHandle lhs, VividLightHandle rhs) => lhs.Equals(rhs);
        public static bool operator !=(VividLightHandle lhs, VividLightHandle rhs) => !lhs.Equals(rhs);
    }

    /// <summary>
    /// Hot GPU-resident World-Space culling geometry for unified local lights (Point/Spot/Box/Tube/Rect).
    /// Exact size: 64 bytes (1 cache line), matches PrimitiveSceneScatterUpload Scatter64.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividLocalLightCullGpuData
    {
        public const int Stride = 64;

        public float3 positionWS;
        public float range;

        public float3 cullingCenterWS;
        public float cullingRadius;

        public float4 rotationWS;

        public float3 shapeParams;
        public uint typeAndFlags;
    }

    /// <summary>
    /// Cold/Shading GPU-resident World-Space payload for unified local lights.
    /// Shared across LightGrid, Deferred, Forward, Hair, Volumetric, Fog, VSM, ReGIR and Lumen Surface Cache.
    /// Exact size: 128 bytes (2 cache lines), matches PrimitiveSceneScatterUpload Scatter128.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividLocalLightShadingGpuData
    {
        public const int Stride = 128;

        public float3 positionWS;
        public float range;

        public float3 color;
        public uint typeAndFlags;

        public float3 directionWS;
        public float rangeAttenuationScale;

        public float3 rightWS;
        public float rangeAttenuationBias;

        public float3 upWS;
        public float shadowStrength;

        public float4 shapeParams;

        public float volumetricDimmer;
        public float volumetricShadowDimmer;
        public float volumetricFadeDistance;
        public uint renderingLayerMask;

        public float power;
        public float indirectMultiplier;
        public float spotConeAxisScale;
        public uint reserved;
    }

    /// <summary>
    /// Scene-canonical directional light GPU struct (64 bytes, 1 cache line).
    /// Per-camera atmospheric extinction is applied on a tiny per-camera directional view rather than mutating scene state.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividDirectionalLightGpuData
    {
        public const int Stride = 64;

        public float3 directionWS;
        public float shadowStrength;

        public float3 color;
        public uint renderingLayerMask;

        public float volumetricDimmer;
        public float volumetricShadowDimmer;
        public float volumetricFadeDistance;
        public uint affectVolumetric;

        public float angularDiameter;
        public uint flags;
        public float2 padding;
    }

    /// <summary>
    /// CPU-only dense active culling record for Burst parallel per-camera frustum, ReGIR box, and shadow filtering.
    /// Exact size: 48 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct VividLocalLightCullRecord
    {
        public const int Stride = 48;

        public float3 cullingCenterWS;
        public float cullingRadius;

        public float3 positionWS;
        public float vsmEffectiveRadius;

        public int stableSlotIndex;
        public int sceneHandle;
        public int cullingMask;
        public uint flagsAndKind;
    }

    /// <summary>
    /// CPU-only per-slot shadow metadata read only for shadow-casting lights during Burst camera culling.
    /// Exact size: 24 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct VividLocalLightShadowMeta
    {
        public ulong lightEntityId;
        public float spotAngle;
        public float sourceRadius;
        public float shadowStrength;
        public uint reserved;
    }

    /// <summary>
    /// Output candidate from Burst per-camera culling consumed directly by VirtualShadowMapLocalLightGrid.
    /// Exact size: 64 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividShadowLightCandidate
    {
        public const int Stride = 64;

        public ulong lightEntityId;
        public int localLightSlot;
        public uint typeAndFlags;

        public float3 positionWS;
        public float effectiveRange;

        public float4 rotationWS;

        public float spotAngle;
        public float sourceRadius;
        public float shadowStrength;
        public float projectedScreenDiameterPx;
    }

    /// <summary>
    /// CPU-side directional light entry stored in VividLightScene.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividDirectionalLightRecord
    {
        public ulong lightEntityId;
        public int sceneHandle;
        public int cullingMask;
        public float intensity;
        public VividDirectionalLightGpuData gpuData;
    }

    /// <summary>
    /// Zero-GC descriptor for runtime transient local lights (muzzle flashes, explosions, VFX) written into Zone B.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividTransientLocalLightDesc
    {
        public VividLocalLightKind LightKind;
        public float3 PositionWS;
        public quaternion RotationWS;
        public float Range;
        public float3 LinearColor;
        public float SpotAngleDegrees;
        public float InnerSpotAngleDegrees;
        public float2 AreaSize;
        public float ShapeRadius;
        public float VolumetricDimmer;
        public float VolumetricFadeDistance;
        public float IndirectMultiplier;
        public uint RenderingLayerMask;
        public int CullingMask;
        public int SceneHandle;
        public bool AffectVolumetric;

        public static VividTransientLocalLightDesc CreatePoint(
            float3 positionWS,
            float range,
            float3 linearColor,
            uint renderingLayerMask = uint.MaxValue,
            int cullingMask = -1,
            bool affectVolumetric = true)
        {
            return new VividTransientLocalLightDesc
            {
                LightKind = VividLocalLightKind.Point,
                PositionWS = positionWS,
                RotationWS = quaternion.identity,
                Range = range,
                LinearColor = linearColor,
                SpotAngleDegrees = 30.0f,
                InnerSpotAngleDegrees = 0.0f,
                AreaSize = float2.zero,
                ShapeRadius = 0.0f,
                VolumetricDimmer = 1.0f,
                VolumetricFadeDistance = VividAdditionalLightData.DefaultVolumetricFadeDistance,
                IndirectMultiplier = 1.0f,
                RenderingLayerMask = renderingLayerMask,
                CullingMask = cullingMask,
                SceneHandle = 0,
                AffectVolumetric = affectVolumetric,
            };
        }
    }

    /// <summary>
    /// First-class Zone B dynamic light provider (e.g., VividParticleLightManager) writing directly into
    /// GPU cull/shading slices and dense culling records with zero intermediate managed copies.
    /// </summary>
    internal interface IVividDynamicLightProvider
    {
        int EstimatedLightCount { get; }

        int WriteDynamicLights(
            int dynamicBaseSlot,
            NativeSlice<VividLocalLightCullGpuData> cullDst,
            NativeSlice<VividLocalLightShadingGpuData> shadingDst,
            NativeSlice<VividLocalLightCullRecord> cullRecordDst);
    }

    public readonly struct VividLightSceneStats
    {
        public VividLightSceneStats(
            int persistentCapacity,
            int dynamicCapacity,
            int registeredLightCount,
            int activePersistentLocalCount,
            int activeDynamicLocalCount,
            int activeDirectionalCount,
            int highestActivePersistentSlot,
            int dirtyPersistentSlotCount,
            uint sceneRevision,
            uint localLightRevision,
            int lastUploadRangeCount,
            long lastUploadByteCount,
            bool lastUploadUsedComputeScatter)
        {
            PersistentCapacity = persistentCapacity;
            DynamicCapacity = dynamicCapacity;
            RegisteredLightCount = registeredLightCount;
            ActivePersistentLocalCount = activePersistentLocalCount;
            ActiveDynamicLocalCount = activeDynamicLocalCount;
            ActiveDirectionalCount = activeDirectionalCount;
            HighestActivePersistentSlot = highestActivePersistentSlot;
            DirtyPersistentSlotCount = dirtyPersistentSlotCount;
            SceneRevision = sceneRevision;
            LocalLightRevision = localLightRevision;
            LastUploadRangeCount = lastUploadRangeCount;
            LastUploadByteCount = lastUploadByteCount;
            LastUploadUsedComputeScatter = lastUploadUsedComputeScatter;
        }

        public int PersistentCapacity { get; }
        public int DynamicCapacity { get; }
        public int RegisteredLightCount { get; }
        public int ActivePersistentLocalCount { get; }
        public int ActiveDynamicLocalCount { get; }
        public int ActiveDirectionalCount { get; }
        public int HighestActivePersistentSlot { get; }
        public int DirtyPersistentSlotCount { get; }
        public uint SceneRevision { get; }
        public uint LocalLightRevision { get; }
        public int LastUploadRangeCount { get; }
        public long LastUploadByteCount { get; }
        public bool LastUploadUsedComputeScatter { get; }
    }

    public static class VividLocalLightFlagUtility
    {
        public static VividLocalLightKind GetKind(uint typeAndFlags)
        {
            return (VividLocalLightKind) (typeAndFlags & (uint) VividLocalLightFlags.KindMask);
        }

        public static bool IsArea(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.IsArea) != 0u;
        }

        public static bool IsActive(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.Active) != 0u;
        }

        public static bool CastsShadows(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.CastShadows) != 0u;
        }

        public static bool AffectsVolumetric(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.AffectVolumetric) != 0u;
        }

        public static bool IsDynamicZone(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.IsDynamicZone) != 0u;
        }

        public static bool IsReGIREligible(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.ReGIREligible) != 0u;
        }

        public static bool IsPreviewScene(uint typeAndFlags)
        {
            return (typeAndFlags & (uint) VividLocalLightFlags.IsPreviewScene) != 0u;
        }

        public static VividLightBucket GetBucket(uint typeAndFlags)
        {
            return (VividLightBucket) ((typeAndFlags & (uint) VividLocalLightFlags.BucketMask) >> (int) VividLocalLightFlags.BucketShift);
        }

        public static uint PackTypeAndFlags(
            VividLocalLightKind kind,
            bool active,
            bool affectVolumetric,
            bool castShadows,
            bool isDynamicZone,
            bool reGIREligible,
            bool isPreviewScene)
        {
            bool isArea = kind == VividLocalLightKind.Tube || kind == VividLocalLightKind.Rect;
            VividLightBucket bucket = castShadows
                ? (isArea ? VividLightBucket.ShadowedArea : VividLightBucket.ShadowedPunctual)
                : (isArea ? VividLightBucket.UnshadowedArea : VividLightBucket.UnshadowedPunctual);

            uint bits = (uint) kind & (uint) VividLocalLightFlags.KindMask;
            if (isArea)
                bits |= (uint) VividLocalLightFlags.IsArea;
            if (active)
                bits |= (uint) VividLocalLightFlags.Active;
            if (affectVolumetric)
                bits |= (uint) VividLocalLightFlags.AffectVolumetric;
            if (castShadows)
                bits |= (uint) VividLocalLightFlags.CastShadows;
            if (isDynamicZone)
                bits |= (uint) VividLocalLightFlags.IsDynamicZone;
            if (reGIREligible)
                bits |= (uint) VividLocalLightFlags.ReGIREligible;
            if (isPreviewScene)
                bits |= (uint) VividLocalLightFlags.IsPreviewScene;

            bits |= ((uint) bucket << (int) VividLocalLightFlags.BucketShift) & (uint) VividLocalLightFlags.BucketMask;
            return bits;
        }
    }
}
