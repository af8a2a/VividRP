#ifndef VIVIDRP_LIGHT_FETCH_INCLUDED
#define VIVIDRP_LIGHT_FETCH_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Lighting.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/ClusteredLighting.hlsl"

// ============================================================================
// VividRP Modern HLSL / HLSL 2021 Light Fetch Facade
// ----------------------------------------------------------------------------
// - Compiles cleanly under both DXC HLSL 2018 (Unity 7000.0.0a22 current DXC
//   invocation) and true HLSL 2021 (-HV 2021).
// - Zero-overhead OOP iterators & single-fetch cluster handle:
//     * Computes tileCoord / sliceIndex / flatCellIndex once per pixel.
//     * Reads _NumCulledLightsGrid once for both punctual and area buckets.
//     * Loads ReflectionProbes / Decals lazily only when requested.
//     * Surfaces [SP | SA | UP | UA] shadow bucket membership directly via
//       NextPunctual(..., isShadowed) / NextArea(..., isShadowed).
// - When compiled with true HLSL 2021 (__HLSL_VERSION >= 2021), additionally
//   enables template-based VividLight::Fetch<TLight>, VividLight::Next<TLight>,
//   VividLight::ForEach* visitors, and operator[] indexing on ranges.
// ============================================================================

#ifndef VIVID_HLSL_2021
    #if defined(__HLSL_VERSION) && (__HLSL_VERSION >= 2021)
        #define VIVID_HLSL_2021 1
    #else
        #define VIVID_HLSL_2021 0
    #endif
#endif

// ----------------------------------------------------------------------------
// 1. Directional Light Iterator
// ----------------------------------------------------------------------------
struct VividDirectionalLightRange
{
    uint cursor;
    uint count;

    static VividDirectionalLightRange Create()
    {
        VividDirectionalLightRange r;
        r.cursor = 0u;
        r.count = _DirectionalLightCount;
        return r;
    }

    static VividDirectionalLightRange Create(uint maxCount)
    {
        VividDirectionalLightRange r;
        r.cursor = 0u;
        r.count = min(_DirectionalLightCount, maxCount);
        return r;
    }

    uint Count() { return count; }
    bool HasAny() { return count > 0u; }
    void Reset() { cursor = 0u; }

    DirectionalLightData GetAt(uint index)
    {
        return _DirectionalLights[index];
    }

    bool IsMain(uint index)
    {
        return (int)index == _MainDirectionalLightIndex;
    }

    bool Next(out DirectionalLightData light, out uint lightIndex)
    {
        if (cursor < count)
        {
            lightIndex = cursor++;
            light = _DirectionalLights[lightIndex];
            return true;
        }
        lightIndex = 0u;
        light = (DirectionalLightData)0;
        return false;
    }

    bool Next(out DirectionalLightData light)
    {
        uint unusedIndex;
        return Next(light, unusedIndex);
    }

#if VIVID_HLSL_2021
    DirectionalLightData operator[](uint index) { return GetAt(index); }
#endif
};

// ----------------------------------------------------------------------------
// 2. Clustered Local Light Range (Punctual / Area / All in [SP|SA|UP|UA])
// ----------------------------------------------------------------------------
struct VividLocalLightRange
{
    uint shadowedOffset;
    uint shadowedCount;
    uint unshadowedOffset;
    uint unshadowedCount;
    uint cursor;

    static VividLocalLightRange Empty()
    {
        return (VividLocalLightRange)0;
    }

    static VividLocalLightRange FromCell(VividClusteredLightCell cell)
    {
        VividLocalLightRange r;
        r.shadowedOffset = cell.offset;
        r.shadowedCount = cell.shadowedCount;
        r.unshadowedOffset = cell.unshadowedOffset;
        r.unshadowedCount = cell.count > cell.shadowedCount ? (cell.count - cell.shadowedCount) : 0u;
        r.cursor = 0u;
        return r;
    }

    uint Count() { return shadowedCount + unshadowedCount; }
    uint ShadowedCount() { return shadowedCount; }
    uint UnshadowedCount() { return unshadowedCount; }
    bool HasAny() { return (shadowedCount + unshadowedCount) > 0u; }
    bool HasShadowed() { return shadowedCount > 0u; }
    void Reset() { cursor = 0u; }

    VividLocalLightRange ShadowedOnly()
    {
        VividLocalLightRange r;
        r.shadowedOffset = shadowedOffset;
        r.shadowedCount = shadowedCount;
        r.unshadowedOffset = unshadowedOffset;
        r.unshadowedCount = 0u;
        r.cursor = 0u;
        return r;
    }

    VividLocalLightRange UnshadowedOnly()
    {
        VividLocalLightRange r;
        r.shadowedOffset = shadowedOffset;
        r.shadowedCount = 0u;
        r.unshadowedOffset = unshadowedOffset;
        r.unshadowedCount = unshadowedCount;
        r.cursor = 0u;
        return r;
    }

    uint GetSlotAt(uint localIndex)
    {
        uint addr = (localIndex < shadowedCount)
            ? (shadowedOffset + localIndex)
            : (unshadowedOffset + (localIndex - shadowedCount));
        return _CulledLightDataGrid[addr];
    }

    bool IsSlotValid(uint lightSlot)
    {
        return _VividLocalLightTotalCapacity == 0u || lightSlot < _VividLocalLightTotalCapacity;
    }

    bool NextSlot(out uint lightSlot, out bool isShadowed)
    {
        uint total = shadowedCount + unshadowedCount;
        [loop]
        while (cursor < total)
        {
            uint localIndex = cursor++;
            uint slot = GetSlotAt(localIndex);
            if (!IsSlotValid(slot))
                continue;

            lightSlot = slot;
            isShadowed = localIndex < shadowedCount;
            return true;
        }
        lightSlot = 0u;
        isShadowed = false;
        return false;
    }

    bool NextSlot(out uint lightSlot)
    {
        bool unusedShadowed;
        return NextSlot(lightSlot, unusedShadowed);
    }

    bool NextRaw(out VividLocalLightShadingGpuData light, out uint lightSlot, out bool isShadowed)
    {
        if (NextSlot(lightSlot, isShadowed))
        {
            light = _VividLocalLightShadingData[lightSlot];
            return true;
        }
        light = (VividLocalLightShadingGpuData)0;
        return false;
    }

    bool NextRaw(out VividLocalLightShadingGpuData light, out uint lightSlot)
    {
        bool unusedShadowed;
        return NextRaw(light, lightSlot, unusedShadowed);
    }

    bool NextRaw(out VividLocalLightShadingGpuData light)
    {
        uint unusedSlot;
        bool unusedShadowed;
        return NextRaw(light, unusedSlot, unusedShadowed);
    }

    bool NextPunctual(out PunctualLightData light, out uint lightSlot, out bool isShadowed)
    {
        if (NextSlot(lightSlot, isShadowed))
        {
            light = GetPunctualLight((int)lightSlot);
            return true;
        }
        light = (PunctualLightData)0;
        return false;
    }

    bool NextPunctual(out PunctualLightData light, out uint lightSlot)
    {
        bool unusedShadowed;
        return NextPunctual(light, lightSlot, unusedShadowed);
    }

    bool NextPunctual(out PunctualLightData light)
    {
        uint unusedSlot;
        bool unusedShadowed;
        return NextPunctual(light, unusedSlot, unusedShadowed);
    }

    bool NextArea(out AreaLightData light, out uint lightSlot, out bool isShadowed)
    {
        if (NextSlot(lightSlot, isShadowed))
        {
            light = GetAreaLight((int)lightSlot);
            return true;
        }
        light = (AreaLightData)0;
        return false;
    }

    bool NextArea(out AreaLightData light, out uint lightSlot)
    {
        bool unusedShadowed;
        return NextArea(light, lightSlot, unusedShadowed);
    }

    bool NextArea(out AreaLightData light)
    {
        uint unusedSlot;
        bool unusedShadowed;
        return NextArea(light, unusedSlot, unusedShadowed);
    }

#if VIVID_HLSL_2021
    uint operator[](uint localIndex) { return GetSlotAt(localIndex); }
#endif
};

// ----------------------------------------------------------------------------
// 3. Camera-Visible Local Light Range (Volumetric Fog / Fallback / World Passes)
// ----------------------------------------------------------------------------
struct VividVisibleLocalLightRange
{
    uint cursor;
    uint count;

    static VividVisibleLocalLightRange Create()
    {
        VividVisibleLocalLightRange r;
        r.cursor = 0u;
        r.count = _VisibleLocalLightCount;
        return r;
    }

    static VividVisibleLocalLightRange Create(uint maxCount)
    {
        VividVisibleLocalLightRange r;
        r.cursor = 0u;
        r.count = min(_VisibleLocalLightCount, maxCount);
        return r;
    }

    uint Count() { return count; }
    bool HasAny() { return count > 0u; }
    void Reset() { cursor = 0u; }

    uint GetSlotAt(uint visibleIndex)
    {
        return _VisibleLocalLightSlots[visibleIndex];
    }

    bool NextSlot(out uint lightSlot)
    {
        [loop]
        while (cursor < count)
        {
            uint slot = _VisibleLocalLightSlots[cursor++];
            if (_VividLocalLightTotalCapacity > 0u && slot >= _VividLocalLightTotalCapacity)
                continue;

            lightSlot = slot;
            return true;
        }
        lightSlot = 0u;
        return false;
    }

    bool NextRaw(out VividLocalLightShadingGpuData light, out uint lightSlot)
    {
        if (NextSlot(lightSlot))
        {
            light = _VividLocalLightShadingData[lightSlot];
            return true;
        }
        light = (VividLocalLightShadingGpuData)0;
        return false;
    }

    bool NextRaw(out VividLocalLightShadingGpuData light)
    {
        uint unusedSlot;
        return NextRaw(light, unusedSlot);
    }

    bool NextVolumetricPunctual(out PunctualLightData light, out uint lightSlot)
    {
        VividLocalLightShadingGpuData raw;
        [loop]
        while (NextRaw(raw, lightSlot))
        {
            if (raw.IsArea() || !raw.AffectsVolumetric() || raw.volumetricDimmer <= 0.0f)
                continue;

            light = UnpackPunctualLightData(raw);
            return true;
        }
        light = (PunctualLightData)0;
        lightSlot = 0u;
        return false;
    }

    bool NextVolumetricPunctual(out PunctualLightData light)
    {
        uint unusedSlot;
        return NextVolumetricPunctual(light, unusedSlot);
    }

#if VIVID_HLSL_2021
    uint operator[](uint visibleIndex) { return GetSlotAt(visibleIndex); }
#endif
};

// ----------------------------------------------------------------------------
// 4. Clustered Reflection Probe & Decal Ranges
// ----------------------------------------------------------------------------
struct VividReflectionProbeRange
{
    uint offset;
    uint count;
    uint cursor;

    static VividReflectionProbeRange Empty()
    {
        return (VividReflectionProbeRange)0;
    }

    static VividReflectionProbeRange FromFlatCell(uint flatCellIndex)
    {
        VividReflectionProbeRange r = (VividReflectionProbeRange)0;
        if (_ClusteredReflectionProbeGridEnabled == 0u)
            return r;

        uint packed = _NumCulledProbesGrid[flatCellIndex];
        r.offset = packed & 0x00FFFFFFu;
        r.count = packed >> 24u;
        r.cursor = 0u;
        return r;
    }

    static VividReflectionProbeRange FromTileSlice(uint2 tileCoord, uint sliceIndex)
    {
        return FromFlatCell(VividClusteredLighting::FlattenClusterIndex(tileCoord, sliceIndex));
    }

    static VividReflectionProbeRange FromPixelDepth(uint2 pixelCoord, float viewDepth)
    {
        return FromTileSlice(
            VividClusteredLighting::GetTileCoord(pixelCoord),
            VividClusteredLighting::GetSliceIndex(viewDepth));
    }

    static VividReflectionProbeRange FromPixelWorldPos(uint2 pixelCoord, float3 positionWS)
    {
        return FromPixelDepth(pixelCoord, VividClusteredLighting::GetViewDepthWS(positionWS));
    }

    uint Count() { return count; }
    bool HasAny() { return count > 0u; }
    void Reset() { cursor = 0u; }

    uint GetIndexAt(uint localIndex)
    {
        return _CulledProbeDataGrid[offset + localIndex];
    }

    bool Next(out ReflectionProbeData probe, out uint probeIndex)
    {
        if (cursor < count)
        {
            probeIndex = GetIndexAt(cursor++);
            probe = GetReflectionProbe((int)probeIndex);
            return true;
        }
        probeIndex = 0u;
        probe = (ReflectionProbeData)0;
        return false;
    }

    bool Next(out ReflectionProbeData probe)
    {
        uint unusedIndex;
        return Next(probe, unusedIndex);
    }

    bool TryEvaluateAll(
        float3 positionWS,
        float3 normalWS,
        float3 reflectionDirectionWS,
        float perceptualRoughness,
        out float3 radiance,
        out float weight)
    {
        radiance = 0.0;
        weight = 0.0;

        float remainingWeight = 1.0;
        ReflectionProbeData probe;
        cursor = 0u;

        [loop]
        while (remainingWeight > 0.0 && Next(probe))
        {
            float3 probeRadiance;
            float probeWeight;
            if (!TryEvaluateReflectionProbeData(
                    probe,
                    positionWS,
                    normalWS,
                    reflectionDirectionWS,
                    perceptualRoughness,
                    probeRadiance,
                    probeWeight))
            {
                continue;
            }

            float contributionWeight = min(probeWeight, remainingWeight);
            radiance += probeRadiance * contributionWeight;
            weight += contributionWeight;
            remainingWeight -= contributionWeight;
        }

        return weight > 0.0;
    }

#if VIVID_HLSL_2021
    uint operator[](uint localIndex) { return GetIndexAt(localIndex); }
#endif
};

struct VividDecalRange
{
    uint offset;
    uint count;
    uint cursor;

    static VividDecalRange Empty()
    {
        return (VividDecalRange)0;
    }

    static VividDecalRange FromFlatCell(uint flatCellIndex)
    {
        VividDecalRange r = (VividDecalRange)0;
        if (_ClusteredDecalGridEnabled == 0u || _UseDedicatedDecalClusterGrid == 0u)
            return r;

        uint packed = _DecalClusterOffset[flatCellIndex];
        r.offset = packed & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        r.count = (packed >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
        r.cursor = 0u;
        return r;
    }

    static VividDecalRange FromTileSlice(uint2 tileCoord, uint sliceIndex)
    {
        return FromFlatCell(VividClusteredLighting::FlattenClusterIndex(tileCoord, sliceIndex));
    }

    static VividDecalRange FromPixelDepth(uint2 pixelCoord, float viewDepth)
    {
        return FromTileSlice(
            VividClusteredLighting::GetTileCoord(pixelCoord),
            VividClusteredLighting::GetSliceIndex(viewDepth));
    }

    static VividDecalRange FromPixelWorldPos(uint2 pixelCoord, float3 positionWS)
    {
        return FromPixelDepth(pixelCoord, VividClusteredLighting::GetViewDepthWS(positionWS));
    }

    uint Count() { return count; }
    bool HasAny() { return count > 0u; }
    void Reset() { cursor = 0u; }

    uint GetIndexAt(uint localIndex)
    {
        return _DecalClusterIndexList[offset + localIndex];
    }

    bool NextIndex(out uint decalIndex)
    {
        if (cursor < count)
        {
            decalIndex = GetIndexAt(cursor++);
            return true;
        }
        decalIndex = 0u;
        return false;
    }

#if VIVID_HLSL_2021
    uint operator[](uint localIndex) { return GetIndexAt(localIndex); }
#endif
};

// ----------------------------------------------------------------------------
// 5. Single-Fetch Pixel/Cluster Handle
// ----------------------------------------------------------------------------
struct VividLightCluster
{
    uint2 tileCoord;
    uint  sliceIndex;
    uint  flatCellIndex;

    uint  localBaseOffset;
    uint  shadowedPunctualCount;
    uint  shadowedAreaCount;
    uint  unshadowedPunctualCount;
    uint  unshadowedAreaCount;

    static VividLightCluster FromTileSlice(uint2 tileCoord, uint sliceIndex)
    {
        VividLightCluster c = (VividLightCluster)0;
        c.tileCoord = tileCoord;
        c.sliceIndex = sliceIndex;
        c.flatCellIndex = VividClusteredLighting::FlattenClusterIndex(tileCoord, sliceIndex);

        if (_ClusteredPunctualLightGridEnabled != 0u || _ClusteredAreaLightGridEnabled != 0u)
        {
            uint2 header = _NumCulledLightsGrid[c.flatCellIndex];
            c.localBaseOffset = header.x;
            VividUnpackLightCellCounts(
                header.y,
                c.shadowedPunctualCount,
                c.shadowedAreaCount,
                c.unshadowedPunctualCount,
                c.unshadowedAreaCount);

            if (_ClusteredPunctualLightGridEnabled == 0u)
            {
                c.shadowedPunctualCount = 0u;
                c.unshadowedPunctualCount = 0u;
            }
            if (_ClusteredAreaLightGridEnabled == 0u)
            {
                c.shadowedAreaCount = 0u;
                c.unshadowedAreaCount = 0u;
            }
        }
        return c;
    }

    static VividLightCluster FromPixelDepth(uint2 pixelCoord, float viewDepth)
    {
        return FromTileSlice(
            VividClusteredLighting::GetTileCoord(pixelCoord),
            VividClusteredLighting::GetSliceIndex(viewDepth));
    }

    static VividLightCluster FromPixelWorldPos(uint2 pixelCoord, float3 positionWS)
    {
        return FromPixelDepth(pixelCoord, VividClusteredLighting::GetViewDepthWS(positionWS));
    }

    static VividLightCluster FromPixelDeviceDepth(uint2 pixelCoord, float2 uv, float deviceDepth)
    {
        return FromPixelDepth(pixelCoord, VividClusteredLighting::GetViewDepth(uv, deviceDepth));
    }

    uint PunctualCount() { return shadowedPunctualCount + unshadowedPunctualCount; }
    uint AreaCount() { return shadowedAreaCount + unshadowedAreaCount; }
    uint ShadowedPunctualCount() { return shadowedPunctualCount; }
    uint ShadowedAreaCount() { return shadowedAreaCount; }
    uint TotalLocalLightCount() { return PunctualCount() + AreaCount(); }
    bool HasLocalLights() { return TotalLocalLightCount() > 0u; }
    bool HasShadowedLocalLights() { return (shadowedPunctualCount + shadowedAreaCount) > 0u; }

    VividLocalLightRange Punctuals()
    {
        VividLocalLightRange r;
        r.shadowedOffset = localBaseOffset;
        r.shadowedCount = shadowedPunctualCount;
        r.unshadowedOffset = localBaseOffset + shadowedPunctualCount + shadowedAreaCount;
        r.unshadowedCount = unshadowedPunctualCount;
        r.cursor = 0u;
        return r;
    }

    VividLocalLightRange Areas()
    {
        VividLocalLightRange r;
        r.shadowedOffset = localBaseOffset + shadowedPunctualCount;
        r.shadowedCount = shadowedAreaCount;
        r.unshadowedOffset = localBaseOffset + shadowedPunctualCount + shadowedAreaCount + unshadowedPunctualCount;
        r.unshadowedCount = unshadowedAreaCount;
        r.cursor = 0u;
        return r;
    }

    VividLocalLightRange ShadowedPunctuals() { return Punctuals().ShadowedOnly(); }
    VividLocalLightRange ShadowedAreas() { return Areas().ShadowedOnly(); }

    VividLocalLightRange AllLocalLights()
    {
        VividLocalLightRange r;
        r.shadowedOffset = localBaseOffset;
        r.shadowedCount = shadowedPunctualCount + shadowedAreaCount;
        r.unshadowedOffset = localBaseOffset + shadowedPunctualCount + shadowedAreaCount;
        r.unshadowedCount = unshadowedPunctualCount + unshadowedAreaCount;
        r.cursor = 0u;
        return r;
    }

    VividReflectionProbeRange ReflectionProbes()
    {
        return VividReflectionProbeRange::FromFlatCell(flatCellIndex);
    }

    VividDecalRange Decals()
    {
        return VividDecalRange::FromFlatCell(flatCellIndex);
    }

    bool TryEvaluateReflectionProbes(
        float3 positionWS,
        float3 normalWS,
        float3 reflectionDirectionWS,
        float perceptualRoughness,
        out float3 radiance,
        out float weight)
    {
        VividReflectionProbeRange probes = ReflectionProbes();
        return probes.TryEvaluateAll(
            positionWS,
            normalWS,
            reflectionDirectionWS,
            perceptualRoughness,
            radiance,
            weight);
    }
};

// ----------------------------------------------------------------------------
// 6. Concise Namespace Entrypoints (+ True HLSL 2021 Template Layer)
// ----------------------------------------------------------------------------
namespace VividLight
{
    VividDirectionalLightRange Directionals()
    {
        return VividDirectionalLightRange::Create();
    }

    VividDirectionalLightRange Directionals(uint maxCount)
    {
        return VividDirectionalLightRange::Create(maxCount);
    }

    VividVisibleLocalLightRange VisibleLocals()
    {
        return VividVisibleLocalLightRange::Create();
    }

    VividVisibleLocalLightRange VisibleLocals(uint maxCount)
    {
        return VividVisibleLocalLightRange::Create(maxCount);
    }

    VividLightCluster Cluster(uint2 pixelCoord, float3 positionWS)
    {
        return VividLightCluster::FromPixelWorldPos(pixelCoord, positionWS);
    }

    VividLightCluster Cluster(uint2 pixelCoord, float viewDepth)
    {
        return VividLightCluster::FromPixelDepth(pixelCoord, viewDepth);
    }

    VividLightCluster ClusterFromTile(uint2 tileCoord, uint sliceIndex)
    {
        return VividLightCluster::FromTileSlice(tileCoord, sliceIndex);
    }

    VividReflectionProbeRange ReflectionProbes(uint2 pixelCoord, float3 positionWS)
    {
        return VividReflectionProbeRange::FromPixelWorldPos(pixelCoord, positionWS);
    }

    VividReflectionProbeRange ReflectionProbes(uint2 pixelCoord, float viewDepth)
    {
        return VividReflectionProbeRange::FromPixelDepth(pixelCoord, viewDepth);
    }

    VividDecalRange Decals(uint2 pixelCoord, float3 positionWS)
    {
        return VividDecalRange::FromPixelWorldPos(pixelCoord, positionWS);
    }

    VividDecalRange Decals(uint2 pixelCoord, float viewDepth)
    {
        return VividDecalRange::FromPixelDepth(pixelCoord, viewDepth);
    }

    VividLocalLightShadingGpuData FetchRaw(uint localLightSlot)
    {
        return _VividLocalLightShadingData[localLightSlot];
    }

    PunctualLightData FetchPunctual(uint localLightSlot)
    {
        return GetPunctualLight((int)localLightSlot);
    }

    AreaLightData FetchArea(uint localLightSlot)
    {
        return GetAreaLight((int)localLightSlot);
    }

    DirectionalLightData FetchDirectional(uint directionalIndex)
    {
        return _DirectionalLights[directionalIndex];
    }

    ReflectionProbeData FetchProbe(uint probeIndex)
    {
        return _ReflectionProbes[probeIndex];
    }

#if VIVID_HLSL_2021
    template<typename TLight>
    struct FetchTraits {};

    template<>
    struct FetchTraits<VividLocalLightShadingGpuData>
    {
        static VividLocalLightShadingGpuData Load(uint slot) { return _VividLocalLightShadingData[slot]; }
    };

    template<>
    struct FetchTraits<PunctualLightData>
    {
        static PunctualLightData Load(uint slot) { return UnpackPunctualLightData(_VividLocalLightShadingData[slot]); }
    };

    template<>
    struct FetchTraits<AreaLightData>
    {
        static AreaLightData Load(uint slot) { return UnpackAreaLightData(_VividLocalLightShadingData[slot]); }
    };

    template<>
    struct FetchTraits<DirectionalLightData>
    {
        static DirectionalLightData Load(uint index) { return _DirectionalLights[index]; }
    };

    template<>
    struct FetchTraits<ReflectionProbeData>
    {
        static ReflectionProbeData Load(uint index) { return _ReflectionProbes[index]; }
    };

    // Generic typed light fetch: VividLight::Fetch<PunctualLightData>(slot), etc.
    template<typename TLight>
    TLight Fetch(uint indexOrSlot)
    {
        return FetchTraits<TLight>::Load(indexOrSlot);
    }

    // Generic typed cluster iteration: while (VividLight::Next<PunctualLightData>(range, light, slot, isShadowed))
    template<typename TLight>
    bool Next(inout VividLocalLightRange range, out TLight light, out uint lightSlot, out bool isShadowed)
    {
        if (range.NextSlot(lightSlot, isShadowed))
        {
            light = FetchTraits<TLight>::Load(lightSlot);
            return true;
        }
        light = (TLight)0;
        return false;
    }

    template<typename TLight>
    bool Next(inout VividLocalLightRange range, out TLight light, out uint lightSlot)
    {
        bool unusedShadowed;
        return Next<TLight>(range, light, lightSlot, unusedShadowed);
    }

    template<typename TLight>
    bool Next(inout VividLocalLightRange range, out TLight light)
    {
        uint unusedSlot;
        bool unusedShadowed;
        return Next<TLight>(range, light, unusedSlot, unusedShadowed);
    }

    // Generic functor-based traversal for HLSL 2021 visitor structs
    template<typename TLight, typename TVisitor>
    void ForEach(VividLocalLightRange range, inout TVisitor visitor)
    {
        TLight light;
        uint lightSlot;
        bool isShadowed;
        [loop]
        while (Next<TLight>(range, light, lightSlot, isShadowed))
        {
            visitor.Visit(light, lightSlot, isShadowed);
        }
    }

    template<typename TVisitor>
    void ForEachDirectional(VividDirectionalLightRange range, inout TVisitor visitor)
    {
        DirectionalLightData light;
        uint lightIndex;
        [loop]
        while (range.Next(light, lightIndex))
        {
            visitor.Visit(light, lightIndex);
        }
    }
#endif
}

#endif
