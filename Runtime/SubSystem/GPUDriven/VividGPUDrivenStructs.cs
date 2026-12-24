using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven
{
    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividInstancePassMask
    {
        None = 0,
        Main = 1 << 0,
        Shadows = 1 << 1,
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividInstanceFlags
    {
        None = 0,
        Disabled = 1 << 0,
        FlipWindingOrder = 1 << 1,
        TwoSidedShadows = 1 << 2,
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividInstanceData
    {
        public float4x4 ObjectToWorldMatrix;
        public float4x4 WorldToObjectMatrix;
        public float4 AABBMin;
        public float4 AABBMax;

        public uint TopMeshLODStartIndex;
        public uint TotalMeshLODCount;
        public uint MaterialIndex;
        public uint MeshLODLevelCount;

        public float LODErrorScale;
        public VividInstancePassMask PassMask;
        public VividInstanceFlags Flags;
        public uint ShaderUserValue;
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividGeometryFlags
    {
        None = 0,
        SpecularAA = 1 << 0,
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividMaterialFlags
    {
        None = 0,
        Unlit = 1 << 0,
        Terrain = 1 << 1,
        TerrainRuntimeVirtualTexture = 1 << 2,
        TerrainNaniteTessellation = 1 << 3,
        TerrainInvertDisplacementHeight = 1 << 4,
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividSurfaceBindingFlags : uint
    {
        None = 0,
        BaseColor = 1 << 0,
        Normal = 1 << 1,
        Mask = 1 << 2,
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividRendererListID
    {
        Default = 0,
        CullFront = 1 << 0,
        CullOff = 1 << 1,
        AlphaTest = 1 << 2,
        Count = (CullFront | CullOff | AlphaTest) + 1,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialProgramID : uint
    {
        StandardSingleSlab = 0,
        DualSlabHorizontalMix = 1,
        DualSlabVerticalLayer = 2,
        Invalid = uint.MaxValue,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialCoverageProgramID : uint
    {
        BaseColorAlpha = 0,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialSurfaceProgramID : uint
    {
        StandardSingleSlab = 0,
        DualSlab = 1,
        OpenPBROpaque = 2,
        DynamicSlab = 3,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialTransportProgramID : uint
    {
        None = 0,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialParameterLayoutID : uint
    {
        LegacyMaterialData = 0,
        DualSlabMaterialData = 1,
        GenericParameterLanes = 2,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialResourceLayoutID : uint
    {
        LegacySurfaceBinding = 0,
        DualSurfaceBinding = 1,
        GenericResourceRecords = 2,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividDualSlabOperator : uint
    {
        HorizontalMix = 0,
        VerticalLayer = 1,
    }

    [GenerateHLSL(PackingRules.Exact)]
    public enum VividMaterialExecutionClass : uint
    {
        VisibilityDeferred = 0,
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividMaterialRuntimeFlags : uint
    {
        None = 0,
        AlphaClip = 1 << 0,
        Unlit = 1 << 1,
    }

    [GenerateHLSL(PackingRules.Exact)]
    [Flags]
    public enum VividMaterialProgramCapabilities : uint
    {
        None = 0,
        LegacyGBufferExport = 1 << 0,
        AlphaClip = 1 << 1,
        Unlit = 1 << 2,
        OpenPBROpaqueExport = 1 << 3,
        ProgrammableRaster = 1 << 4,
    }

    [GenerateHLSL]
    public static class VividMaterialConfiguration
    {
        public const uint VividMaterialProgramVersion =
            MaterialProgramContract.RuntimeAbiVersion;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMaterialRuntimeHeader
    {
        public VividMaterialProgramID ProgramID;
        public uint ParameterAddress;
        public uint ResourceBindingAddress;
        public VividMaterialRuntimeFlags Flags;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMaterialProgramData
    {
        public uint Version;
        public VividMaterialCoverageProgramID CoverageProgramID;
        public VividMaterialSurfaceProgramID SurfaceProgramID;
        public VividMaterialTransportProgramID TransportProgramID;

        public VividMaterialParameterLayoutID ParameterLayoutID;
        public VividMaterialResourceLayoutID ResourceLayoutID;
        public VividMaterialProgramCapabilities CapabilityFlags;
        public VividMaterialExecutionClass ExecutionClass;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMaterialData
    {
        public float4 AlbedoColor;
        public float4 TextureTilingOffset;
        public float4 Emission;
        public float4 MetallicSmoothnessRemap;
        public float4 AmbientOcclusionRemap;

        public uint SurfaceBindingIndex;
        public float NormalsStrength;
        public float Roughness;
        public float Metallic;

        public float SpecularAAScreenSpaceVariance;
        public float SpecularAAThreshold;
        public VividGeometryFlags GeometryFlags;
        public VividMaterialFlags MaterialFlags;

        public VividRendererListID RendererListID;
        public float AlphaClipThreshold;
        public uint Padding0;
        public uint Padding1;

        public float SpecularIOR;
        public float ClearCoatMask;
        public float ClearCoatSmoothness;
        public float Padding2;

        // Terrain Nanite Tessellation parameters: x = Magnitude (m), y = MidLevel, z = MipBias, w = FadeDistance (m)
        public float4 TerrainDisplacementParams;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividSlabMaterialData
    {
        public float4 AlbedoColor;
        public float4 TextureTilingOffset;
        public float4 MetallicSmoothnessRemap;
        public float4 AmbientOcclusionRemap;

        public float NormalsStrength;
        public float Roughness;
        public float Metallic;
        public uint MaskMode;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividDualSlabMaterialData
    {
        public float4 BaseAlbedoColor;
        public float4 BaseTextureTilingOffset;
        public float4 BaseMetallicSmoothnessRemap;
        public float4 BaseAmbientOcclusionRemap;

        public float BaseNormalsStrength;
        public float BaseRoughness;
        public float BaseMetallic;
        public uint BaseMaskMode;

        public float4 TopAlbedoColor;
        public float4 TopTextureTilingOffset;
        public float4 TopMetallicSmoothnessRemap;
        public float4 TopAmbientOcclusionRemap;

        public float TopNormalsStrength;
        public float TopRoughness;
        public float TopMetallic;
        public uint TopMaskMode;

        public float4 Emission;

        public VividDualSlabOperator LayerOperator;
        public float LayerWeight;
        public float AlphaClipThreshold;
        public uint Padding0;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividSurfaceBindingData
    {
        public uint BaseColorResource;
        public uint NormalResource;
        public uint MaskResource;
        public VividSurfaceBindingFlags Flags;

        public float4 UVScaleBias;

        public const uint InvalidResource = uint.MaxValue;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMaterialResourceData
    {
        public uint BaseColorResource;
        public uint NormalResource;
        public uint MaskResource;
        public VividSurfaceBindingFlags SurfaceBindingFlags;
        public float4 UVScaleBias;

        public float4 TextureTilingOffset;
        public float4 MetallicSmoothnessRemap;
        public float4 AmbientOcclusionRemap;

        public float NormalsStrength;
        public uint MaskMode;
        public uint Padding0;
        public uint Padding1;

        public VividSurfaceBindingData SurfaceBinding
        {
            readonly get => new()
            {
                BaseColorResource = BaseColorResource,
                NormalResource = NormalResource,
                MaskResource = MaskResource,
                Flags = SurfaceBindingFlags,
                UVScaleBias = UVScaleBias,
            };
            set
            {
                BaseColorResource = value.BaseColorResource;
                NormalResource = value.NormalResource;
                MaskResource = value.MaskResource;
                SurfaceBindingFlags = value.Flags;
                UVScaleBias = value.UVScaleBias;
            }
        }
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividTerrainMaterialData
    {
        public uint LayerStartIndex;
        public uint LayerCount;
        public uint ControlBindingIndex0;
        public uint ControlBindingIndex1;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividTerrainLayerGPUData
    {
        public float4 TextureTilingOffset;

        public uint SurfaceBindingIndex;
        public float NormalsStrength;
        public float Roughness;
        public float Metallic;

        public uint MaskMode;
        public uint Padding0;
        public uint Padding1;
        public uint Padding2;
    }

    [GenerateHLSL]
    public static class VividMeshletConfiguration
    {
        public const uint MaxMeshletVertices = 128;
        public const uint MaxMeshletTriangles = 128;
        public const uint MaxMeshletIndices = MaxMeshletTriangles * 3;
        public const float MeshletConeWeight = 0.25f;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    [Serializable]
    public struct VividMeshlet
    {
        public uint VertexOffset;
        public uint TriangleOffset;
        public uint PackedVertexTriangleCounts;
        public uint PackedCone;
        public float4 BoundingSphere;

        public uint VertexCount
        {
            readonly get => PackedVertexTriangleCounts & VividMeshletMetadataPacking.UInt16Mask;
            set => PackedVertexTriangleCounts = VividMeshletMetadataPacking.SetLowUInt16(
                PackedVertexTriangleCounts,
                value,
                nameof(VertexCount));
        }

        public uint TriangleCount
        {
            readonly get => PackedVertexTriangleCounts >> 16;
            set => PackedVertexTriangleCounts = VividMeshletMetadataPacking.SetHighUInt16(
                PackedVertexTriangleCounts,
                value,
                nameof(TriangleCount));
        }

        public float4 ConeApexCutoff
        {
            // The packed layout uses conservative sphere-cone culling and no longer stores
            // meshoptimizer's apex. Expose the sphere center to keep the legacy CPU API usable.
            readonly get => new(BoundingSphere.xyz, VividMeshletMetadataPacking.UnpackConeCutoff(PackedCone));
            set => PackedCone = VividMeshletMetadataPacking.SetConeCutoff(PackedCone, value.w);
        }

        public float4 ConeAxis
        {
            readonly get => new(VividMeshletMetadataPacking.UnpackConeAxis(PackedCone), 0.0f);
            set => PackedCone = VividMeshletMetadataPacking.SetConeAxis(PackedCone, value.xyz);
        }
    }

    // Legacy v6/input layout only. Assets, scene data and GPU buffers retain
    // VividMeshLODNodePacked plus shared groups; never expand v7 into this array.
    [StructLayout(LayoutKind.Sequential)]
    [Serializable]
    public struct VividMeshLODNode
    {
        // Every coarse cluster and its children copy the SAME group transition data.
        // Keep all components lossless: independently rounded/recentered parent
        // data changes the cut threshold and can select both LODs (or neither).
        public float4 Bounds;
        public float4 ParentBounds;
        public float Error;
        public float ParentError;
        public uint MeshletStartIndex;
        public uint PackedMeshletCountLevel;

        public uint MeshletCount
        {
            readonly get => PackedMeshletCountLevel & VividMeshletMetadataPacking.UInt16Mask;
            set => PackedMeshletCountLevel = VividMeshletMetadataPacking.SetLowUInt16(
                PackedMeshletCountLevel,
                value,
                nameof(MeshletCount));
        }

        public uint LevelIndex
        {
            readonly get => PackedMeshletCountLevel >> 16;
            set => PackedMeshletCountLevel = VividMeshletMetadataPacking.SetHighUInt16(
                PackedMeshletCountLevel,
                value,
                nameof(LevelIndex));
        }
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMeshLODGroup : IEquatable<VividMeshLODGroup>
    {
        public float4 Bounds;
        public float Error;

        // Equality must preserve the exact cut inputs, including signed zero/NaN
        // payloads. Never merge nearby spheres/errors using an epsilon.
        public readonly bool Equals(VividMeshLODGroup other) =>
            math.all(math.asuint(Bounds) == math.asuint(other.Bounds)) && math.asuint(Error) == math.asuint(other.Error);
        public override readonly bool Equals(object obj) => obj is VividMeshLODGroup other && Equals(other);
        public override readonly int GetHashCode() => unchecked((int)(math.hash(math.asuint(Bounds)) * 397u ^ math.asuint(Error)));
    }

    // Resident-only layout. v7 assets keep VividMeshLODGroup at full precision.
    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMeshLODGroupPacked
    {
        // Scalar fields prevent CoreRP's HLSL generator from promoting float3
        // storage to float4. All three FP32 coordinates remain bit-identical.
        public float CenterX;
        public float CenterY;
        public float CenterZ;
        public uint RadiusError; // low/high half, or bit 31 + overflow-table index

        public float3 Center
        {
            readonly get => new(CenterX, CenterY, CenterZ);
            set { CenterX = value.x; CenterY = value.y; CenterZ = value.z; }
        }

        public readonly bool HasOverflow => (RadiusError & 0x80000000u) != 0;

        public readonly VividMeshLODGroup Decode(IReadOnlyList<VividMeshLODGroupOverflow> overflow)
        {
            float2 values = HasOverflow
                ? overflow[(int)(RadiusError & 0x7fffffffu)].RadiusError
                : new float2(math.f16tof32(RadiusError & 0xffffu), math.f16tof32(RadiusError >> 16));
            return new VividMeshLODGroup { Bounds = new float4(Center, values.x), Error = values.y };
        }
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMeshLODGroupOverflow
    {
        public float2 RadiusError;
    }

    // Owned by the scene builder. Encoding, hierarchy closure and interning never
    // run during upload. All storage survives static rebuilds without shrinking.
    internal sealed class VividMeshLODGroupQuantizer
    {
        private readonly List<VividMeshLODGroup> m_Working = new();
        private readonly Dictionary<VividMeshLODGroup, uint> m_Indices = new();
        private uint[] m_Remap = Array.Empty<uint>();

        internal static float RoundUpHalf(float value)
        {
            // Large values use the FP32 side table, not a downward clamp to 65504.
            if (value > 65504f) return value;
            if (value == 0f) return 0f;
            uint bits = math.f32tof16(value);
            if (math.f16tof32(bits) < value) bits++;
            return math.f16tof32(bits);
        }

        private static float RequiredRadius(in VividMeshLODGroup parent, in VividMeshLODGroup child)
        {
            if (float.IsPositiveInfinity(child.Bounds.w)) return float.PositiveInfinity;
            double x = (double)parent.Bounds.x - child.Bounds.x;
            double y = (double)parent.Bounds.y - child.Bounds.y;
            double z = (double)parent.Bounds.z - child.Bounds.z;
            // Identical centers need no arithmetic margin; this also makes shared
            // self-edges and zero-distance cycles converge instead of inflating.
            if (x == 0 && y == 0 && z == 0) return child.Bounds.w;
            double distance = Math.Sqrt(x * x + y * y + z * z);
            // Cover the addition too: a tiny center displacement can otherwise
            // disappear when added to a large, exactly representable radius.
            double required = (distance + child.Bounds.w) * (1.0 + 8.0 * 2.2204460492503131e-16);
            float radius = (float)required;
            if ((double)radius < required) radius = math.asfloat(math.asuint(radius) + 1u);
            return RoundUpHalf(radius);
        }

        internal void Build(List<VividMeshLODNodePacked> nodes, List<VividMeshLODGroup> groups,
            List<VividMeshLODGroupPacked> packed, List<VividMeshLODGroupOverflow> overflow)
        {
            VividMeshLODGroupTable.Validate(nodes, groups.Count);
            m_Working.Clear();
            if (m_Working.Capacity < groups.Count) m_Working.Capacity = groups.Count;
            m_Indices.Clear();
            m_Indices.EnsureCapacity(groups.Count);
            if (m_Remap.Length < groups.Count) m_Remap = new uint[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                if (!math.all(math.isfinite(group.Bounds.xyz)) || float.IsNaN(group.Bounds.w) || group.Bounds.w < 0f)
                {
                    // Invalid bounds cannot justify spatial or coarse-LOD rejection.
                    if (!math.all(math.isfinite(group.Bounds.xyz))) group.Bounds.xyz = 0f;
                    group.Bounds.w = float.PositiveInfinity;
                    group.Error = float.MaxValue;
                }
                if (!math.isfinite(group.Error) || group.Error < 0f) group.Error = float.MaxValue;
                group.Bounds.w = RoundUpHalf(group.Bounds.w);
                group.Error = RoundUpHalf(group.Error);
                m_Working.Add(group);
            }

            // Reverse node order usually visits fine -> coarse within each asset.
            // Repeat for cross-asset aliases; every dependency participates. An
            // acyclic group graph converges in <= groupCount passes. Equal-center
            // cycles also converge; a growing cycle indicates invalid LOD data.
            bool changed = true;
            for (int pass = 0; changed && pass <= groups.Count; pass++)
            {
                changed = false;
                for (int i = nodes.Count - 1; i >= 0; i--)
                {
                    var node = nodes[i];
                    if (!node.HasParent || node.GroupIndex == node.ParentGroupIndex) continue;
                    var child = m_Working[(int)node.GroupIndex];
                    var parent = m_Working[(int)node.ParentGroupIndex];
                    float radius = math.max(parent.Bounds.w, RequiredRadius(parent, child));
                    float error = math.max(parent.Error, child.Error);
                    if (radius == parent.Bounds.w && error == parent.Error) continue;
                    parent.Bounds.w = radius;
                    parent.Error = error;
                    m_Working[(int)node.ParentGroupIndex] = parent;
                    changed = true;
                }
            }
            if (changed) throw new InvalidDataException("Mesh LOD group containment contains a growing cycle.");

            groups.Clear();
            packed.Clear();
            overflow.Clear();
            if (packed.Capacity < m_Working.Count) packed.Capacity = m_Working.Count;
            for (int i = 0; i < m_Working.Count; i++)
            {
                var group = m_Working[i];
                if (!m_Indices.TryGetValue(group, out uint index))
                {
                    index = (uint)groups.Count;
                    m_Indices.Add(group, index);
                    var record = new VividMeshLODGroupPacked { Center = group.Bounds.xyz };
                    if (group.Bounds.w > 65504f || group.Error > 65504f)
                    {
                        record.RadiusError = 0x80000000u | (uint)overflow.Count;
                        overflow.Add(new VividMeshLODGroupOverflow { RadiusError = new float2(group.Bounds.w, group.Error) });
                    }
                    else record.RadiusError = math.f32tof16(group.Bounds.w) | (math.f32tof16(group.Error) << 16);
                    packed.Add(record);
                    // CPU VSM consumes precisely the GPU decoder's inputs, including
                    // the side table. This is a shared per-group cache, never 48B nodes.
                    groups.Add(record.Decode(overflow));
                }
                m_Remap[i] = index;
            }
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                node.GroupIndex = m_Remap[node.GroupIndex];
                if (node.HasParent) node.ParentGroupIndex = m_Remap[node.ParentGroupIndex];
                nodes[i] = node;
            }
        }
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMeshLODNodePacked
    {
        public const uint InvalidGroupIndex = uint.MaxValue;
        public uint GroupIndex;
        public uint ParentGroupIndex;
        public uint MeshletStartIndex;
        public uint PackedMeshletCountLevel;

        public readonly bool HasParent => ParentGroupIndex != InvalidGroupIndex;

        public uint MeshletCount
        {
            readonly get => PackedMeshletCountLevel & VividMeshletMetadataPacking.UInt16Mask;
            set => PackedMeshletCountLevel = VividMeshletMetadataPacking.SetLowUInt16(
                PackedMeshletCountLevel, value, nameof(MeshletCount));
        }

        public uint LevelIndex
        {
            readonly get => PackedMeshletCountLevel >> 16;
            set => PackedMeshletCountLevel = VividMeshletMetadataPacking.SetHighUInt16(
                PackedMeshletCountLevel, value, nameof(LevelIndex));
        }
    }

    // Intern only while building an asset or converting legacy metadata.
    // v7 loading, scene assembly and GPU uploads already have shared indices.
    internal sealed class VividMeshLODGroupTable
    {
        internal readonly List<VividMeshLODGroup> Groups = new();
        internal readonly List<VividMeshLODNodePacked> Nodes = new();
        private readonly Dictionary<VividMeshLODGroup, uint> m_GroupIndices = new();

        internal void Clear()
        {
            Groups.Clear();
            Nodes.Clear();
            m_GroupIndices.Clear();
        }

        internal void Build(IReadOnlyList<VividMeshLODNode> source)
        {
            Clear();
            if (Nodes.Capacity < source.Count) Nodes.Capacity = source.Count;
            for (int i = 0; i < source.Count; i++)
                Add(source[i]);
        }

        internal void Add(in VividMeshLODNode node)
        {
            Nodes.Add(new VividMeshLODNodePacked
            {
                GroupIndex = GetGroupIndex(node.Bounds, node.Error),
                ParentGroupIndex = node.ParentError < 0f ? VividMeshLODNodePacked.InvalidGroupIndex
                    : GetGroupIndex(node.ParentBounds, node.ParentError),
                MeshletStartIndex = node.MeshletStartIndex,
                PackedMeshletCountLevel = node.PackedMeshletCountLevel,
            });
        }

        internal static void Validate(IReadOnlyList<VividMeshLODNodePacked> nodes, int groupCount)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node.GroupIndex >= (uint)groupCount || (node.HasParent && node.ParentGroupIndex >= (uint)groupCount))
                    throw new InvalidDataException("Mesh LOD node references a group outside its shared table.");
            }
        }

        private uint GetGroupIndex(float4 bounds, float error)
        {
            var group = new VividMeshLODGroup { Bounds = bounds, Error = error };
            if (m_GroupIndices.TryGetValue(group, out uint index)) return index;
            index = (uint)Groups.Count;
            m_GroupIndices.Add(group, index);
            Groups.Add(group);
            return index;
        }


    }

    public static class VividMeshletMetadataPacking
    {
        public const uint UInt16Mask = 0xFFFFu;
        public const uint ConeOctahedralComponentMask = 0x3FFu;
        public const uint ConeCutoffMask = 0x7FFu;
        public const uint ConeValidBit = 1u << 31;

        private const int ConeOctahedralComponentBits = 10;
        private const int ConeCutoffShift = 20;
        private const float DirectionLengthSquaredEpsilon = 1e-20f;
        private const float ConservativeConeAxisSetterErrorRadians = 0.00872664626f;
        public static VividMeshlet PackMeshlet(
            uint vertexOffset,
            uint triangleOffset,
            uint vertexCount,
            uint triangleCount,
            float4 boundingSphere,
            float3 coneAxis,
            float coneCutoff)
        {
            return new VividMeshlet
            {
                VertexOffset = vertexOffset,
                TriangleOffset = triangleOffset,
                PackedVertexTriangleCounts = PackUInt16Pair(
                    vertexCount,
                    triangleCount,
                    nameof(vertexCount),
                    nameof(triangleCount)),
                PackedCone = PackCone(coneAxis, coneCutoff),
                BoundingSphere = boundingSphere,
            };
        }

        public static VividMeshLODNode PackMeshLODNode(
            float4 bounds,
            float4 parentBounds,
            float parentError,
            float error,
            uint meshletStartIndex,
            uint meshletCount,
            uint levelIndex)
        {
            return new VividMeshLODNode
            {
                Bounds = bounds,
                Error = error,
                ParentBounds = parentBounds,
                ParentError = parentError,
                MeshletStartIndex = meshletStartIndex,
                PackedMeshletCountLevel = PackUInt16Pair(
                    meshletCount,
                    levelIndex,
                    nameof(meshletCount),
                    nameof(levelIndex)),
            };
        }

        public static uint PackCone(float3 coneAxis, float coneCutoff)
        {
            if (!math.isfinite(coneCutoff)
                || !TryNormalizeDirection(coneAxis, out float3 normalizedAxis))
            {
                return 0u;
            }

            uint packedAxis = PackOctahedral10(normalizedAxis);
            float3 decodedAxis = UnpackOctahedral10(packedAxis);
            float expandedCutoff = ExpandConeCutoffForAxisQuantization(
                math.clamp(coneCutoff, -1.0f, 1.0f),
                normalizedAxis,
                decodedAxis);
            uint packedCutoff = PackSignedUNorm11Up(expandedCutoff);
            return packedAxis | (packedCutoff << ConeCutoffShift) | ConeValidBit;
        }

        public static uint SetConeAxis(uint packedCone, float3 coneAxis)
        {
            uint packedCutoffBits = packedCone & (ConeCutoffMask << ConeCutoffShift);
            float cutoff = IsConeValid(packedCone) || packedCutoffBits != 0u
                ? UnpackConeCutoff(packedCone)
                : 1.0f;
            if (!TryNormalizeDirection(coneAxis, out float3 normalizedAxis))
            {
                return packedCone & (ConeCutoffMask << ConeCutoffShift);
            }

            uint packedAxis = PackOctahedral10(normalizedAxis);
            float3 decodedAxis = UnpackOctahedral10(packedAxis);
            float expandedCutoff = ExpandConeCutoffForAxisQuantization(
                cutoff,
                normalizedAxis,
                decodedAxis);
            uint packedCutoff = PackSignedUNorm11Up(expandedCutoff);
            return packedAxis | (packedCutoff << ConeCutoffShift) | ConeValidBit;
        }

        public static uint SetConeCutoff(uint packedCone, float coneCutoff)
        {
            uint packedCutoff = math.isfinite(coneCutoff)
                ? PackSignedUNorm11Up(ExpandConeCutoffByAngle(
                    math.clamp(coneCutoff, -1.0f, 1.0f),
                    ConservativeConeAxisSetterErrorRadians))
                : ConeCutoffMask;
            return (packedCone & ~(ConeCutoffMask << ConeCutoffShift))
                   | (packedCutoff << ConeCutoffShift);
        }

        public static bool IsConeValid(uint packedCone)
        {
            return (packedCone & ConeValidBit) != 0u;
        }

        public static float3 UnpackConeAxis(uint packedCone)
        {
            return IsConeValid(packedCone) ? UnpackOctahedral10(packedCone) : default;
        }

        public static float UnpackConeCutoff(uint packedCone)
        {
            uint quantized = (packedCone >> ConeCutoffShift) & ConeCutoffMask;
            return quantized / (float) ConeCutoffMask * 2.0f - 1.0f;
        }

        public static uint SetLowUInt16(uint packedValue, uint value, string parameterName)
        {
            ValidateUInt16(value, parameterName);
            return (packedValue & 0xFFFF0000u) | value;
        }

        public static uint SetHighUInt16(uint packedValue, uint value, string parameterName)
        {
            ValidateUInt16(value, parameterName);
            return (packedValue & UInt16Mask) | (value << 16);
        }

        private static uint PackUInt16Pair(
            uint lowValue,
            uint highValue,
            string lowParameterName,
            string highParameterName)
        {
            ValidateUInt16(lowValue, lowParameterName);
            ValidateUInt16(highValue, highParameterName);
            return lowValue | (highValue << 16);
        }

        private static void ValidateUInt16(uint value, string parameterName)
        {
            if (value > UInt16Mask)
            {
                throw new ArgumentOutOfRangeException(
                    parameterName,
                    value,
                    $"Packed meshlet metadata values must not exceed {UInt16Mask}.");
            }
        }

        private static bool TryNormalizeDirection(float3 direction, out float3 normalizedDirection)
        {
            normalizedDirection = default;
            if (!math.all(math.isfinite(direction)))
            {
                return false;
            }

            float lengthSquared = math.lengthsq(direction);
            if (!math.isfinite(lengthSquared) || lengthSquared <= DirectionLengthSquaredEpsilon)
            {
                return false;
            }

            normalizedDirection = direction * math.rsqrt(lengthSquared);
            return true;
        }

        private static uint PackOctahedral10(float3 direction)
        {
            float reciprocalL1Norm = math.rcp(math.csum(math.abs(direction)));
            float2 octahedral = direction.xy * reciprocalL1Norm;
            if (direction.z < 0.0f)
            {
                octahedral = (1.0f - math.abs(octahedral.yx)) * SignNotZero(octahedral);
            }

            uint2 quantized = (uint2) math.round(
                math.saturate(octahedral * 0.5f + 0.5f) * ConeOctahedralComponentMask);
            return (quantized.x & ConeOctahedralComponentMask)
                   | ((quantized.y & ConeOctahedralComponentMask) << ConeOctahedralComponentBits);
        }

        private static float3 UnpackOctahedral10(uint packedDirection)
        {
            float2 octahedral = new float2(
                packedDirection & ConeOctahedralComponentMask,
                (packedDirection >> ConeOctahedralComponentBits) & ConeOctahedralComponentMask);
            octahedral = octahedral / ConeOctahedralComponentMask * 2.0f - 1.0f;

            var direction = new float3(
                octahedral,
                1.0f - math.abs(octahedral.x) - math.abs(octahedral.y));
            float fold = math.saturate(-direction.z);
            direction.xy += math.select(new float2(fold), new float2(-fold), direction.xy >= 0.0f);
            return math.normalizesafe(direction);
        }

        private static float ExpandConeCutoffForAxisQuantization(
            float coneCutoff,
            float3 sourceAxis,
            float3 decodedAxis)
        {
            float cosDelta = math.clamp(math.dot(sourceAxis, decodedAxis), -1.0f, 1.0f);
            if (cosDelta <= coneCutoff)
            {
                return 1.0f;
            }

            float sinDelta = math.sqrt(math.max(0.0f, 1.0f - cosDelta * cosDelta));
            float sinCone = math.sqrt(math.max(0.0f, 1.0f - coneCutoff * coneCutoff));
            return math.min(1.0f, coneCutoff * cosDelta + sinCone * sinDelta);
        }

        private static float ExpandConeCutoffByAngle(float coneCutoff, float angleRadians)
        {
            float cosDelta = math.cos(angleRadians);
            if (cosDelta <= coneCutoff)
            {
                return 1.0f;
            }

            float sinCone = math.sqrt(math.max(0.0f, 1.0f - coneCutoff * coneCutoff));
            return math.min(
                1.0f,
                coneCutoff * cosDelta + sinCone * math.sin(angleRadians));
        }

        private static uint PackSignedUNorm11Up(float value)
        {
            float encoded = math.saturate(value * 0.5f + 0.5f) * ConeCutoffMask;
            return math.min((uint) math.ceil(encoded), ConeCutoffMask);
        }

        private static float2 SignNotZero(float2 value)
        {
            return math.select(new float2(-1.0f), new float2(1.0f), value >= 0.0f);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    [Serializable]
    public struct VividMeshletVertexAux : IEquatable<VividMeshletVertexAux>
    {
        public static readonly VividMeshletVertexAux Default = new()
        {
            ColorRGBA8 = 0xFFFFFFFFu,
            PackedUV1 = 0u,
        };

        public uint ColorRGBA8;
        public uint PackedUV1;

        public float4 Color
        {
            readonly get => VividMeshletVertexAuxPacking.UnpackColor(ColorRGBA8);
            set => ColorRGBA8 = VividMeshletVertexAuxPacking.PackColor(value);
        }

        public float2 UV1
        {
            readonly get => VividMeshletVertexAuxPacking.UnpackUV1(PackedUV1);
            set => PackedUV1 = VividMeshletVertexAuxPacking.PackUV1(value);
        }

        public readonly bool Equals(VividMeshletVertexAux other)
            => ColorRGBA8 == other.ColorRGBA8 && PackedUV1 == other.PackedUV1;

        public override readonly bool Equals(object obj)
            => obj is VividMeshletVertexAux other && Equals(other);

        public override readonly int GetHashCode()
            => unchecked((int)(ColorRGBA8 * 397u ^ PackedUV1));
    }

    public static class VividMeshletVertexAuxPacking
    {
        public static VividMeshletVertexAux Pack(float4 color, float2 uv1)
        {
            return new VividMeshletVertexAux
            {
                ColorRGBA8 = PackColor(color),
                PackedUV1 = PackUV1(uv1),
            };
        }

        public static uint PackColor(float4 color)
        {
            float4 c = math.saturate(math.select(float4.zero, color, math.isfinite(color)));
            uint r = (uint) math.round(c.x * 255.0f);
            uint g = (uint) math.round(c.y * 255.0f);
            uint b = (uint) math.round(c.z * 255.0f);
            uint a = (uint) math.round(c.w * 255.0f);
            return (r & 0xFFu) | ((g & 0xFFu) << 8) | ((b & 0xFFu) << 16) | ((a & 0xFFu) << 24);
        }

        public static uint PackColor(Color32 color)
        {
            return color.r | ((uint) color.g << 8) | ((uint) color.b << 16) | ((uint) color.a << 24);
        }

        public static float4 UnpackColor(uint rgba8)
        {
            const float inv255 = 1.0f / 255.0f;
            return new float4(
                (rgba8 & 0xFFu) * inv255,
                ((rgba8 >> 8) & 0xFFu) * inv255,
                ((rgba8 >> 16) & 0xFFu) * inv255,
                ((rgba8 >> 24) & 0xFFu) * inv255);
        }

        public static uint PackUV1(float2 uv1)
        {
            float2 safe = math.select(float2.zero, uv1, math.isfinite(uv1));
            uint x = math.f32tof16(safe.x) & 0xFFFFu;
            uint y = math.f32tof16(safe.y) & 0xFFFFu;
            return x | (y << 16);
        }

        public static float2 UnpackUV1(uint packedUV1)
        {
            return new float2(
                math.f16tof32(packedUV1 & 0xFFFFu),
                math.f16tof32(packedUV1 >> 16));
        }
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    [Serializable]
    public struct VividMeshletVertex
    {
        // Five 25-bit floats (sign/exponent/16-bit mantissa), two validity flags,
        // and a 22-bit octahedral normal + 10-bit tangent angle/handedness.
        public uint PositionXY;
        public uint PositionYZ;
        public uint PositionZUV;
        public uint UVAndFlags;
        public uint TangentFrame;

        public float3 Position
        {
            readonly get => new(
                VividMeshletVertexPacking.DecodeFloat(PositionXY),
                VividMeshletVertexPacking.DecodeFloat((PositionXY >> 25) | (PositionYZ << 7)),
                VividMeshletVertexPacking.DecodeFloat((PositionYZ >> 18) | (PositionZUV << 14)));
            set
            {
                uint x = VividMeshletVertexPacking.EncodeFloat(value.x);
                uint y = VividMeshletVertexPacking.EncodeFloat(value.y);
                uint z = VividMeshletVertexPacking.EncodeFloat(value.z);
                PositionXY = x | (y << 25);
                PositionYZ = (y >> 7) | (z << 18);
                PositionZUV = (PositionZUV & 0xFFFFF800u) | (z >> 14);
            }
        }

        public float2 UV
        {
            readonly get => new(
                VividMeshletVertexPacking.DecodeFloat((PositionZUV >> 11) | (UVAndFlags << 21)),
                VividMeshletVertexPacking.DecodeFloat(UVAndFlags >> 4));
            set
            {
                uint u = VividMeshletVertexPacking.EncodeFloat(value.x);
                uint v = VividMeshletVertexPacking.EncodeFloat(value.y);
                PositionZUV = (PositionZUV & 0x7FFu) | (u << 11);
                UVAndFlags = (UVAndFlags & 0xE0000000u) | (u >> 21) | (v << 4);
            }
        }

        // Compatibility accessors for CPU consumers of the former 32-byte vertex.
        public float PositionX { readonly get => Position.x; set { float3 p = Position; p.x = value; Position = p; } }
        public float PositionY { readonly get => Position.y; set { float3 p = Position; p.y = value; Position = p; } }
        public float PositionZ { readonly get => Position.z; set { float3 p = Position; p.z = value; Position = p; } }
        public readonly uint PackedNormal => VividMeshletVertexPacking.PackNormal(VividMeshletVertexPacking.UnpackNormal(this));
        public readonly uint PackedTangent => VividMeshletVertexPacking.PackTangent(VividMeshletVertexPacking.UnpackTangent(this));
        public readonly uint Reserved => 0u;
    }

    public static class VividMeshletVertexPacking
    {
        // Legacy oct15 helpers remain available for v1-v4 conversion and CPU compatibility.
        public const uint OctahedralComponentMask = 0x7FFFu;
        public const uint NormalValidBit = 1u << 30;
        public const uint TangentNegativeHandednessBit = 1u << 30;
        public const uint TangentValidBit = 1u << 31;
        public const uint QuantizedNormalValidBit = 1u << 29;
        public const uint QuantizedTangentValidBit = 1u << 30;
        public const uint FloatMask = 0x1FFFFFFu;
        public const int DroppedMantissaBits = 7;

        private const float DirectionLengthSquaredEpsilon = 1e-20f;
        private const float OctahedralComponentMaximum = OctahedralComponentMask;

        public static uint EncodeFloat(float value)
        {
            uint bits = math.asuint(value);
            uint magnitude = bits & 0x7FFFFFFFu;
            if (magnitude < 0x00800000u) return 0u; // reference flushes denormals and signed zero
            if (magnitude > 0x7F800000u) return 0xFF8001u; // canonical NaN survives truncation
            if (magnitude == 0x7F800000u) return bits >> DroppedMantissaBits;
            // Round to 16 mantissa bits; keep finite extremes finite.
            uint rounded = math.min((magnitude + 64u) & 0xFFFFFF80u, 0x7F7FFF80u);
            return (rounded | (bits & 0x80000000u)) >> DroppedMantissaBits;
        }

        public static float DecodeFloat(uint bits) => math.asfloat((bits & FloatMask) << DroppedMantissaBits);
        public static float3 QuantizePosition(float3 value) => new(
            DecodeFloat(EncodeFloat(value.x)), DecodeFloat(EncodeFloat(value.y)), DecodeFloat(EncodeFloat(value.z)));

        public static Bounds ExpandBoundsForQuantization(Bounds bounds)
        {
            float3 lo = bounds.min;
            float3 hi = bounds.max;
            float3 center = bounds.center;
            float3 extents = math.max((float3) bounds.extents,
                math.max(math.abs(QuantizePosition(lo) - center), math.abs(QuantizePosition(hi) - center)));
            // Round outward by one ULP: center/extent reconstruction must not shrink
            // a rounded endpoint back inside the quantized geometry.
            bounds.extents = (Vector3) math.asfloat(math.asuint(extents) + new uint3(1u));
            return bounds;
        }

        public static VividMeshletVertex Pack(float3 position, float3 normal, float4 tangent, float2 uv)
        {
            var vertex = new VividMeshletVertex { Position = position, UV = uv };
            bool normalValid = TryPackDirection(normal, out _);
            bool tangentValid = TryPackDirection(tangent.xyz, out _);
            if (normalValid)
            {
                vertex.UVAndFlags |= QuantizedNormalValidBit;
                normal = math.normalize(normal);
                float2 oct = normal.xy / math.csum(math.abs(normal));
                if (normal.z < 0) oct = (1 - math.abs(oct.yx)) * SignNotZero(oct);
                // Search the four neighboring oct11 points, as in vk_lod_clusters' precise encoder.
                float2 scaled = math.saturate(oct * 0.5f + 0.5f) * 2047f;
                uint2 lo = (uint2) math.floor(scaled);
                float best = -2f;
                for (uint i = 0; i < 4; i++)
                {
                    uint2 q = math.min(lo + new uint2(i & 1, i >> 1), new uint2(2047));
                    uint packed = q.x | (q.y << 11);
                    float score = math.dot(normal, UnpackNormal11(packed));
                    if (score > best) { best = score; vertex.TangentFrame = packed; }
                }
                if (tangentValid)
                {
                    // Use the decoded normal for both encoder and decoder's basis.
                    float3 decodedNormal = UnpackNormal11(vertex.TangentFrame);
                    BuildTangentBasis(decodedNormal, out float3 t, out float3 b);
                    float angle = math.atan2(math.dot(t, tangent.xyz), math.dot(b, tangent.xyz));
                    uint angleBits = (uint) math.floor(math.saturate(angle / math.PI * 0.5f + 0.5f) * 511f + 0.5f);
                    uint frame = (angleBits << 1) | (tangent.w < 0 ? 0u : 1u);
                    vertex.TangentFrame |= frame << 22;
                }
            }
            else if (tangentValid)
            {
                // No normal: the whole word stores a standalone oct15 tangent.
                vertex.TangentFrame = PackTangent(tangent);
            }
            if (tangentValid) vertex.UVAndFlags |= QuantizedTangentValidBit;
            return vertex;
        }

        public static float3 UnpackNormal(in VividMeshletVertex vertex) =>
            (vertex.UVAndFlags & QuantizedNormalValidBit) != 0 ? UnpackNormal11(vertex.TangentFrame) : default;

        public static float4 UnpackTangent(in VividMeshletVertex vertex)
        {
            if ((vertex.UVAndFlags & QuantizedTangentValidBit) == 0) return default;
            if ((vertex.UVAndFlags & QuantizedNormalValidBit) == 0) return UnpackTangent(vertex.TangentFrame);
            BuildTangentBasis(UnpackNormal11(vertex.TangentFrame), out float3 t, out float3 b);
            uint frame = vertex.TangentFrame >> 22;
            float angle = ((frame >> 1) / 511f * 2f - 1f) * math.PI;
            math.sincos(angle, out float sine, out float cosine);
            return new float4(cosine * b + sine * t, (frame & 1) != 0 ? 1f : -1f);
        }

        private static float3 UnpackNormal11(uint packed)
        {
            float2 oct = new float2(packed & 2047u, (packed >> 11) & 2047u) / 2047f * 2f - 1f;
            float3 n = new(oct, 1f - math.csum(math.abs(oct)));
            float fold = math.saturate(-n.z);
            n.xy -= SignNotZero(n.xy) * fold;
            return math.normalizesafe(n);
        }

        private static void BuildTangentBasis(float3 normal, out float3 tangent, out float3 bitangent)
        {
            if (normal.z < -0.99998796f)
            {
                tangent = new float3(0, -1, 0);
                bitangent = new float3(-1, 0, 0);
                return;
            }
            float a = 1f / (1f + normal.z);
            float b = -normal.x * normal.y * a;
            tangent = new float3(1f - normal.x * normal.x * a, b, -normal.x);
            bitangent = new float3(b, 1f - normal.y * normal.y * a, -normal.y);
        }

        public static uint PackNormal(float3 normal)
        {
            return TryPackDirection(normal, out uint packedDirection)
                ? packedDirection | NormalValidBit
                : 0u;
        }

        public static uint PackTangent(float4 tangent)
        {
            if (!TryPackDirection(tangent.xyz, out uint packedDirection))
            {
                return 0u;
            }

            uint handedness = tangent.w < 0.0f ? TangentNegativeHandednessBit : 0u;
            return packedDirection | handedness | TangentValidBit;
        }

        public static float3 UnpackNormal(uint packedNormal)
        {
            return (packedNormal & NormalValidBit) != 0u
                ? UnpackDirection(packedNormal)
                : default;
        }

        public static float4 UnpackTangent(uint packedTangent)
        {
            if ((packedTangent & TangentValidBit) == 0u)
            {
                return default;
            }

            float3 direction = UnpackDirection(packedTangent);
            float handedness = (packedTangent & TangentNegativeHandednessBit) != 0u ? -1.0f : 1.0f;
            return new float4(direction, handedness);
        }

        private static bool TryPackDirection(float3 direction, out uint packedDirection)
        {
            packedDirection = 0u;
            if (!math.all(math.isfinite(direction)))
            {
                return false;
            }

            float lengthSquared = math.lengthsq(direction);
            if (!math.isfinite(lengthSquared) || lengthSquared <= DirectionLengthSquaredEpsilon)
            {
                return false;
            }

            direction *= math.rsqrt(lengthSquared);
            float reciprocalL1Norm = math.rcp(math.abs(direction.x) + math.abs(direction.y) + math.abs(direction.z));
            float2 octahedral = direction.xy * reciprocalL1Norm;
            if (direction.z < 0.0f)
            {
                octahedral = (1.0f - math.abs(octahedral.yx)) * SignNotZero(octahedral);
            }

            float2 encoded = math.saturate(octahedral * 0.5f + 0.5f);
            uint2 quantized = (uint2) math.round(encoded * OctahedralComponentMaximum);
            packedDirection = (quantized.x & OctahedralComponentMask)
                              | ((quantized.y & OctahedralComponentMask) << 15);
            return true;
        }

        private static float3 UnpackDirection(uint packedDirection)
        {
            float2 octahedral = new float2(
                packedDirection & OctahedralComponentMask,
                (packedDirection >> 15) & OctahedralComponentMask
            );
            octahedral = octahedral / OctahedralComponentMaximum * 2.0f - 1.0f;

            var direction = new float3(
                octahedral,
                1.0f - math.abs(octahedral.x) - math.abs(octahedral.y)
            );
            float fold = math.saturate(-direction.z);
            direction.xy += math.select(new float2(fold), new float2(-fold), direction.xy >= 0.0f);
            return math.normalizesafe(direction);
        }

        private static float2 SignNotZero(float2 value)
        {
            return math.select(new float2(-1.0f), new float2(1.0f), value >= 0.0f);
        }
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividMeshletRenderRequestPacked
    {
        public uint InstanceID_LOD;
        public uint MeshletID;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividIndirectDrawArgs
    {
        public uint VertexCountPerInstance;
        public uint InstanceCount;
        public uint StartVertex;
        public uint StartInstance;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct IndirectDispatchArgs
    {
        public uint ThreadGroupsX;
        public uint ThreadGroupsY;
        public uint ThreadGroupsZ;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    // Uploaded verbatim to a StructuredBuffer; field order must match the generated HLSL.
    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct VividGPUCullingContext
    {
        public float4x4 ViewProjectionMatrix;
        public float4x4 ViewMatrix;
        public float4 CameraPosition;

        [HLSLArray(6, typeof(Vector4))]
        public fixed float FrustumPlanes[6 * 4];

        public float4 CullingSphereLS;

        public int PassMask;
        public int CameraIsPerspective;
        public uint BaseStartInstance;
        public uint MeshletListBuildJobsOffset;
        public uint MeshletRenderRequestsOffset;

        public uint Padding0;
        public uint Padding1;
        public uint Padding2;
    }

    [GenerateHLSL(PackingRules.Exact, needAccessors = false)]
    [StructLayout(LayoutKind.Sequential)]
    public struct VividGPULODSelectionContext
    {
        public float4x4 ViewProjectionMatrix;
        public float4 CameraPosition;
        public float4 CameraUp;
        public float4 CameraRight;
        public float2 ScreenSizePixels;

        public uint Padding0;
        public uint Padding1;
    }
}
