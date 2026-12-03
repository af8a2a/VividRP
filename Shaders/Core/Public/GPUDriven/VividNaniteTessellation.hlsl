#ifndef VIVIDRP_NANITE_TESSELLATION_INCLUDED
#define VIVIDRP_NANITE_TESSELLATION_INCLUDED

// Verbatim port of Unreal Engine 5.7.4 NaniteTessellation.ush & NaniteSplit.usf::DisplaceBounds
// (Engine/Shaders/Private/Nanite/NaniteTessellation.ush, NaniteDefinitions.h).

static const uint VIVID_TESSELLATION_TABLE_SIZE = 14u;
static const uint VIVID_TESSELLATION_TABLE_PO2_SIZE = 16u;
static const uint VIVID_TESSELLATION_TABLE_IMMEDIATE_SIZE = 8u;
static const uint VIVID_TESSELLATION_MAX_PATCH_SPLIT_LEVELS = 6u;
static const uint VIVID_PATCH_SPLIT_ARG_COUNT = 8u;
static const uint VIVID_BARYCENTRIC_MAX = (1u << 15); // 32768, must be pow2

ByteAddressBuffer _TessellationTable_Offsets;
ByteAddressBuffer _TessellationTable_VertsAndIndexes;

struct VividWorkQueueState
{
    uint ReadOffset;
    uint WriteOffset;
    int TaskCount;
};

struct VividVisiblePatch
{
    uint4 Encoded;
    uint Pattern;
};

// Verbatim UE 5.7.4 NaniteTessellation.ush::EncodeBarycentrics
uint VividEncodeBarycentrics(float3 Barycentrics)
{
    Barycentrics = round(Barycentrics * (float)VIVID_BARYCENTRIC_MAX);

    // Normalize after rounding so components sum exactly to VIVID_BARYCENTRIC_MAX.
    [flatten]
    if (Barycentrics.x > max(Barycentrics.y, Barycentrics.z))
        Barycentrics.x = (float)VIVID_BARYCENTRIC_MAX - Barycentrics.y - Barycentrics.z;
    else if (Barycentrics.y > Barycentrics.z)
        Barycentrics.y = (float)VIVID_BARYCENTRIC_MAX - Barycentrics.x - Barycentrics.z;
    else
        Barycentrics.z = (float)VIVID_BARYCENTRIC_MAX - Barycentrics.x - Barycentrics.y;

    uint Encoded;
    Encoded = (uint)clamp(Barycentrics.x, 0.0f, (float)VIVID_BARYCENTRIC_MAX);
    Encoded |= ((uint)clamp(Barycentrics.y, 0.0f, (float)VIVID_BARYCENTRIC_MAX)) << 16u;
    return Encoded;
}

// Verbatim UE 5.7.4 NaniteTessellation.ush::DecodeBarycentrics
float3 VividDecodeBarycentrics(const uint Encoded)
{
    float3 Barycentrics;
    Barycentrics.x = (float)(Encoded & 0xFFFFu) / (float)VIVID_BARYCENTRIC_MAX;
    Barycentrics.y = (float)(Encoded >> 16u) / (float)VIVID_BARYCENTRIC_MAX;
    Barycentrics.z = 1.0f - Barycentrics.x - Barycentrics.y;
    return Barycentrics;
}

// Verbatim UE 5.7.4 NaniteTessellation.ush::GetTessFactors
// PointViewZ must be positive camera-forward depth (in Unity right-handed view space: -pointView.z).
float3 VividGetTessFactors(
    const float3 PointView[3],
    const float LODScale,
    const float NearPlane,
    const bool bOrtho,
    const float InvDiceRate,
    const float LowTessDistance)
{
    bool3 bDistant = false;
    float3 TessFactors;
    [unroll]
    for (uint i = 0u; i < 3u; ++i)
    {
        const uint i0 = i;
        const uint i1 = (i + 1u) % 3u;

        // Unity view space looks down -Z; convert to positive forward depth matching UE ViewZ.
        float EdgeScale = min(-PointView[i0].z, -PointView[i1].z);
        const float EdgeLength = length(PointView[i0] - PointView[i1]);
        EdgeScale = bOrtho ? 1.0f : max(EdgeScale, NearPlane);
        TessFactors[i] = EdgeLength / EdgeScale;
        bDistant[i] = !bOrtho && LowTessDistance > 0.0f && EdgeScale > LowTessDistance;
    }

    const float LowTessMultiple = 0.25f; // UE 5.7.4 hard-coded distant rate multiplier
    const float3 distScale = float3(
        bDistant.x ? LowTessMultiple : 1.0f,
        bDistant.y ? LowTessMultiple : 1.0f,
        bDistant.z ? LowTessMultiple : 1.0f);
    TessFactors *= LODScale * InvDiceRate * distScale;
    return TessFactors;
}

// Verbatim UE 5.7.4 NaniteTessellation.ush::GetSplitFactors
float3 VividGetSplitFactors(const float3 TessFactors)
{
    return TessFactors / (float)VIVID_TESSELLATION_TABLE_SIZE;
}

// Verbatim UE 5.7.4 NaniteTessellation.ush::FTessellatedPatch
struct VividTessellatedPatch
{
    uint TableOffset;
    uint Pattern_NumVerts_NumTris;

    void Init(uint InPattern, bool bImmediateTable)
    {
        const uint Offset = bImmediateTable
            ? (VIVID_TESSELLATION_TABLE_PO2_SIZE * VIVID_TESSELLATION_TABLE_PO2_SIZE * VIVID_TESSELLATION_TABLE_PO2_SIZE)
            : 0u;
        const uint2 Tmp = _TessellationTable_Offsets.Load2(4u * 2u * (Offset + (InPattern & 0xFFFu)));
        TableOffset = Tmp.x;
        Pattern_NumVerts_NumTris = InPattern | Tmp.y;
    }

    void Init(float3 TessFactors, inout uint3 VertData, bool bImmediateTable)
    {
        const float maxFactorLimit = bImmediateTable
            ? (float)VIVID_TESSELLATION_TABLE_IMMEDIATE_SIZE
            : (float)VIVID_TESSELLATION_TABLE_SIZE;
        TessFactors = ceil(TessFactors);
        TessFactors = clamp(TessFactors, 1.0f, maxFactorLimit);

        const float MaxTessFactor = max(TessFactors.x, max(TessFactors.y, TessFactors.z));

        // TessFactors in descending order to reduce size of table.
        // Rotate patch so TessFactors.x == MaxTessFactor.
        if (TessFactors.y == MaxTessFactor)
        {
            VertData = VertData.yzx;
            TessFactors = TessFactors.yzx;
        }
        else if (TessFactors.z == MaxTessFactor)
        {
            VertData = VertData.zxy;
            TessFactors = TessFactors.zxy;
        }

        // Sorting can flip winding which we undo in GetIndexes().
        bool bFlipWinding = false;
        if (TessFactors.y < TessFactors.z)
        {
            VertData.xy = VertData.yx;
            TessFactors.yz = TessFactors.zy;
            bFlipWinding = true;
        }

        uint Pattern = (uint)(
            TessFactors.x +
            TessFactors.y * (float)VIVID_TESSELLATION_TABLE_PO2_SIZE +
            TessFactors.z * (float)(VIVID_TESSELLATION_TABLE_PO2_SIZE * VIVID_TESSELLATION_TABLE_PO2_SIZE) -
            (float)(1u + VIVID_TESSELLATION_TABLE_PO2_SIZE + VIVID_TESSELLATION_TABLE_PO2_SIZE * VIVID_TESSELLATION_TABLE_PO2_SIZE));

        Pattern |= bFlipWinding ? 0x1000u : 0u;
        Init(Pattern, bImmediateTable);
    }

    uint GetPattern() { return Pattern_NumVerts_NumTris & 0x1FFFu; }
    uint GetNumVerts() { return (Pattern_NumVerts_NumTris >> 13u) & 0x1FFu; }
    uint GetNumTris() { return Pattern_NumVerts_NumTris >> 22u; }

    float3 GetVert(const uint VertIndex)
    {
        const uint BarycentricsEncoded = _TessellationTable_VertsAndIndexes.Load(4u * (TableOffset + VertIndex));
        return VividDecodeBarycentrics(BarycentricsEncoded);
    }

    uint3 GetIndexes(const uint TriIndex)
    {
        const uint PackedIndexes = _TessellationTable_VertsAndIndexes.Load(4u * (TableOffset + GetNumVerts() + TriIndex));
        uint3 VertIndexes;
        VertIndexes[0] = (PackedIndexes >> 0u) & 1023u;
        VertIndexes[1] = (PackedIndexes >> 10u) & 1023u;
        VertIndexes[2] = (PackedIndexes >> 20u) & 1023u;

        // Undo winding flip if TessFactors were swapped during descending sort.
        const bool bFlipWinding = (Pattern_NumVerts_NumTris & 0x1000u) != 0u;
        if (bFlipWinding)
            VertIndexes.yz = VertIndexes.zy;

        return VertIndexes;
    }
};

// Verbatim UE 5.7.4 NaniteTessellation.ush::FSplitPatch
struct VividSplitPatch
{
    uint VisibleRequestIndex;
    uint TriIndex;
    float3 Barycentrics[3];

    void Decode(const uint4 Encoded)
    {
        VisibleRequestIndex = Encoded.x >> 7u;
        TriIndex = Encoded.x & 0x7Fu;
        [unroll]
        for (uint i = 0u; i < 3u; ++i)
            Barycentrics[i] = VividDecodeBarycentrics(Encoded[i + 1u]);
    }

    float3 TransformBarycentrics(const float3 Local)
    {
        return Barycentrics[0] * Local.x
             + Barycentrics[1] * Local.y
             + Barycentrics[2] * Local.z;
    }
};

// Verbatim UE 5.7.4 NaniteSplit.usf::DisplaceBounds
// [ Nießner and Loop 2021, "Patch-Based Occlusion Culling for Hardware Tessellation" ]
// Input cone bounds normalized displacement directions.
void VividDisplaceBounds(
    const float3 ConeCenter,
    const float ConeCos,
    const float DisplacementMin,
    const float DisplacementMax,
    inout float3 BoundsMin,
    inout float3 BoundsMax)
{
    // A (-/+) B == cos( acos(ConeCenter) (+/-) acos(ConeCos) )
    const float3 A = ConeCos * abs(ConeCenter);
    const float3 B = sqrt(saturate(1.0f - ConeCos * ConeCos) * saturate(1.0f - ConeCenter * ConeCenter));

    const float3 CapMin = A - B;
    float3 CapMax = A + B;

    const float3 absConeCenter = abs(ConeCenter);
    CapMax = float3(
        absConeCenter.x >= ConeCos ? 1.0f : CapMax.x,
        absConeCenter.y >= ConeCos ? 1.0f : CapMax.y,
        absConeCenter.z >= ConeCos ? 1.0f : CapMax.z);

    const float3 DisplaceMin3 = (DisplacementMin > 0.0f ? CapMin : CapMax) * DisplacementMin;
    const float3 DisplaceMax3 = (DisplacementMax > 0.0f ? CapMax : CapMin) * DisplacementMax;

    BoundsMin += float3(
        ConeCenter.x >= 0.0f ? DisplaceMin3.x : -DisplaceMax3.x,
        ConeCenter.y >= 0.0f ? DisplaceMin3.y : -DisplaceMax3.y,
        ConeCenter.z >= 0.0f ? DisplaceMin3.z : -DisplaceMax3.z);
    BoundsMax += float3(
        ConeCenter.x >= 0.0f ? DisplaceMax3.x : -DisplaceMin3.x,
        ConeCenter.y >= 0.0f ? DisplaceMax3.y : -DisplaceMin3.y,
        ConeCenter.z >= 0.0f ? DisplaceMax3.z : -DisplaceMin3.z);
}

#endif // VIVIDRP_NANITE_TESSELLATION_INCLUDED
