using System;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven
{
    internal enum VividSubstratePixelMode : uint
    {
        Empty = 0u,
        SingleSimple = 1u,
        SingleComplex = 2u,
        MultiClosure = 3u,
        Hair = 4u,
        Eye = 5u,
        Microcylinder = 6u,
        Error = 15u,
    }

    internal enum VividSubstrateTopologyOp : uint
    {
        None = 0u,
        HorizontalMix = 1u,
        VerticalLayer = 2u,
        GeneralTree = 3u,
    }

    [Flags]
    internal enum VividSubstrateFeatureMask : uint
    {
        None = 0u,
        OpenPBROpaque = 1u << 0,
        Coat = 1u << 1,
        Fuzz = 1u << 2,
        Anisotropy = 1u << 3,
        Subsurface = 1u << 4,
        Transmission = 1u << 5,
        MultiClosure = 1u << 6,
        DualNormal = 1u << 7,
    }

    [Flags]
    internal enum VividSubstrateHeaderFlags : uint
    {
        None = 0u,
        ReceiveDecals = 1u << 0,
        HasEmission = 1u << 1,
        ThinWalled = 1u << 2,
    }

    internal enum VividSubstrateClosureType : uint
    {
        None = 0u,
        OpenPBRSlab = 1u,
        Hair = 2u,
        Eye = 3u,
        Microcylinder = 4u,
    }

    internal struct VividSubstratePixelHeader
    {
        internal VividSubstratePixelMode Mode;
        internal uint ClosureCount;
        internal VividSubstrateTopologyOp TopologyOp;
        internal VividSubstrateFeatureMask FeatureMask;
        internal uint PayloadUintCount;
        internal VividSubstrateHeaderFlags Flags;
        internal uint AbiVersion;
    }

    internal struct VividSubstrateOperatorDesc
    {
        internal VividSubstrateTopologyOp OpKind;
        internal float Weight;
        internal float OpticalThickness;
        internal float3 TransmittanceColorSrgb;
    }

    /// <summary>
    /// Frozen Substrate Closure Buffer ABI v1 contract shared between C# and HLSL
    /// (Shaders/Core/Public/VividSubstrateBuffer.hlsl).
    /// Storage is a per-camera RWTexture2DArray&lt;uint&gt; (R32_UInt) with a fixed
    /// per-pixel byte budget (default 64 B/px = 16 uint slices).
    /// </summary>
    internal static class VividSubstrateContract
    {
        internal const uint AbiVersion = 1u;
        internal const int BytesPerSlice = sizeof(uint);
        internal const int DefaultBytesPerPixel = 64;
        internal const int DefaultSliceCount = DefaultBytesPerPixel / BytesPerSlice; // 16
        internal const int MaxBytesPerPixel = 96;
        internal const int MaxSliceCount = MaxBytesPerPixel / BytesPerSlice; // 24
        internal const int MaxClosuresPerPixel = 4;

        internal const int HeaderSliceCount = 1;
        internal const int OpenPBRCoreUintCount = 5;
        internal const int OpenPBROpaqueSingleTotalSlices = HeaderSliceCount + OpenPBRCoreUintCount; // 6 uints = 24 B/px
        internal const int HairCoreUintCount = 5;
        internal const int HairSingleTotalSlices = HeaderSliceCount + HairCoreUintCount; // 6 uints = 24 B/px
        internal const uint HairFlagDualScatter = 1u << 0;
        internal const uint HairFlagMedulla = 1u << 1;
        internal const float HairMaxCuticleAngleRad = 0.20943951f; // 12 degrees

        // Stage 3.3 Substrate Eye Closure payload (1 header + 6 core + 2 inline SSS ext = 9 uints = 36 B/px)
        internal const int EyeCoreUintCount = 6;
        internal const int EyePayloadUintCount = EyeCoreUintCount + SubsurfaceExtUintCount; // 8 uints
        internal const int EyeSingleTotalSlices = HeaderSliceCount + EyePayloadUintCount;   // 9 uints = 36 B/px
        internal const float EyeMaxCausticStrength = 4.0f;

        // One cloth descriptor, the diffuse underlayer, inline SSS, then the two yarns.
        internal const int MicrocylinderCoreUintCount = 1 + OpenPBRCoreUintCount;
        internal const int MicrocylinderPayloadUintCount = MicrocylinderCoreUintCount + SubsurfaceExtUintCount + 7;
        internal const int MicrocylinderSingleTotalSlices = HeaderSliceCount + MicrocylinderPayloadUintCount;

        // Phase 2.1 optional single-closure extension slice counts (written in canonical bit order: Coat -> Fuzz -> Anisotropy -> Subsurface)
        internal const int CoatBaseExtUintCount = 2;      // weight/rough/darkening/ior + coatColor/flags
        internal const int CoatDualNormalExtUintCount = 3; // + independent 16x16 octahedral coat normal
        internal const int FuzzExtUintCount = 2;           // fuzzColor/weight + fuzzRoughness
        internal const int AnisotropyExtUintCount = 2;     // aniso/rotation/handedness + 16x16 octahedral tangent
        internal const int SubsurfaceExtUintCount = 2;     // sssColor/weight + log2(mfpRGB)/transmissionScale
        internal const float SubsurfaceMfpMinMeters = 0.0001f;
        internal const float SubsurfaceMfpMaxMeters = 0.0500f;
        internal const int SingleComplexMaxTotalSlices =
            HeaderSliceCount + OpenPBRCoreUintCount + CoatDualNormalExtUintCount + FuzzExtUintCount + AnisotropyExtUintCount + SubsurfaceExtUintCount; // 15 uints = 60 B/px <= 64 B/px

        internal const uint CoatFlagIndependentNormal = 1u << 0;
        internal const uint AnisoFlagNegativeHandedness = 1u << 0;

        // Phase 2.2 Multi-Closure operator word layout (1 uint per binary operator, up to 3 operators for 4 closures)
        // Bits [0..1]:   opKind (1 = HorizontalMix, 2 = VerticalLayer)
        // Bits [2..9]:   weight (UNorm8: blend factor or VerticalLayer coverage)
        // Bits [10..16]: opticalThickness (UNorm7 mapped to [0, MaxOpticalThickness])
        // Bits [17..31]: transmittanceColor (sRGB RGB555: R 17..21, G 22..26, B 27..31)
        internal const int MaxOperatorsPerPixel = MaxClosuresPerPixel - 1; // 3
        internal const int OperatorWordUintCount = 1;
        internal const float MaxOpticalThickness = 4.0f;
        internal const int OpKindShift = 0;
        internal const uint OpKindMask = 0x3u;
        internal const int OpWeightShift = 2;
        internal const uint OpWeightMask = 0xFFu;
        internal const int OpThicknessShift = 10;
        internal const uint OpThicknessMask = 0x7Fu;
        internal const int OpTransRShift = 17;
        internal const int OpTransGShift = 22;
        internal const int OpTransBShift = 27;
        internal const uint OpTransChannelMask = 0x1Fu;

        internal const GraphicsFormat ClosureBufferFormat = GraphicsFormat.R32_UInt;
        internal const TextureDimension ClosureBufferDimension = TextureDimension.Tex2DArray;

        // Stage M1 Raster GBufferPass UAV slot contract (MRT0..4 occupy slots 0..4).
        // Slot 5 is the standard GBufferPass UAV slot; slot 8 is reserved when VirtualTexture
        // feedback UAVs (u5..u7) coexist in the same raster shader pass (D3D12).
        internal const int RasterClosureBufferUavSlot = 5;
        internal const int RasterClosureBufferVtCoexistUavSlot = 8;
        internal const string ClearClosureHeadersKernelName = "ClearSubstrateClosureHeaders";

        // Slice 0 Pixel Header bit layout (32 bits total)
        internal const int HeaderModeShift = 0;
        internal const uint HeaderModeMask = 0xFu;
        internal const int HeaderClosureCountShift = 4;
        internal const uint HeaderClosureCountMask = 0x7u;
        internal const int HeaderTopologyOpShift = 7;
        internal const uint HeaderTopologyOpMask = 0xFu;
        internal const int HeaderFeatureMaskShift = 11;
        internal const uint HeaderFeatureMaskMask = 0xFFu;
        internal const int HeaderPayloadUintCountShift = 19;
        internal const uint HeaderPayloadUintCountMask = 0x3Fu;
        internal const int HeaderFlagsShift = 25;
        internal const uint HeaderFlagsMask = 0x7u;
        internal const int HeaderAbiVersionShift = 28;
        internal const uint HeaderAbiVersionMask = 0xFu;

        // Closure Word0 bit layout (32 bits total)
        internal const int ClosureTypeShift = 0;
        internal const uint ClosureTypeMask = 0xFu;
        internal const int ClosureFeatureBitsShift = 4;
        internal const uint ClosureFeatureBitsMask = 0xFFu;
        internal const int ClosureWeightShift = 12;
        internal const uint ClosureWeightMask = 0xFFu;
        internal const int ClosureBaseWeightShift = 20;
        internal const uint ClosureBaseWeightMask = 0xFFu;
        internal const int ClosureExtUintCountShift = 28;
        internal const uint ClosureExtUintCountMask = 0xFu;

        // Closure Word3 bit layout (10 + 10 + 12 = 32 bits)
        internal const int RoughnessShift = 0;
        internal const uint RoughnessMask = 0x3FFu;
        internal const int MetalnessShift = 10;
        internal const uint MetalnessMask = 0x3FFu;
        internal const int SpecularIorShift = 20;
        internal const uint SpecularIorMask = 0xFFFu;

        internal static int ClampSliceCount(int requestedSlices)
        {
            return Mathf.Clamp(requestedSlices, OpenPBROpaqueSingleTotalSlices, MaxSliceCount);
        }

        internal static uint PackPixelHeader(in VividSubstratePixelHeader header)
        {
            uint word = 0u;
            word |= ((uint)header.Mode & HeaderModeMask) << HeaderModeShift;
            word |= (header.ClosureCount & HeaderClosureCountMask) << HeaderClosureCountShift;
            word |= ((uint)header.TopologyOp & HeaderTopologyOpMask) << HeaderTopologyOpShift;
            word |= ((uint)header.FeatureMask & HeaderFeatureMaskMask) << HeaderFeatureMaskShift;
            word |= (header.PayloadUintCount & HeaderPayloadUintCountMask) << HeaderPayloadUintCountShift;
            word |= ((uint)header.Flags & HeaderFlagsMask) << HeaderFlagsShift;
            word |= (header.AbiVersion & HeaderAbiVersionMask) << HeaderAbiVersionShift;
            return word;
        }

        internal static VividSubstratePixelHeader UnpackPixelHeader(uint word)
        {
            return new VividSubstratePixelHeader
            {
                Mode = (VividSubstratePixelMode)((word >> HeaderModeShift) & HeaderModeMask),
                ClosureCount = (word >> HeaderClosureCountShift) & HeaderClosureCountMask,
                TopologyOp = (VividSubstrateTopologyOp)((word >> HeaderTopologyOpShift) & HeaderTopologyOpMask),
                FeatureMask = (VividSubstrateFeatureMask)((word >> HeaderFeatureMaskShift) & HeaderFeatureMaskMask),
                PayloadUintCount = (word >> HeaderPayloadUintCountShift) & HeaderPayloadUintCountMask,
                Flags = (VividSubstrateHeaderFlags)((word >> HeaderFlagsShift) & HeaderFlagsMask),
                AbiVersion = (word >> HeaderAbiVersionShift) & HeaderAbiVersionMask,
            };
        }

        internal static bool IsHeaderValid(uint word)
        {
            var header = UnpackPixelHeader(word);
            return header.AbiVersion == AbiVersion
                && header.Mode != VividSubstratePixelMode.Empty
                && header.Mode != VividSubstratePixelMode.Error
                && header.ClosureCount > 0u
                && header.ClosureCount <= MaxClosuresPerPixel
                && header.PayloadUintCount > 0u
                && (HeaderSliceCount + header.PayloadUintCount) <= MaxSliceCount;
        }

        internal static uint PackUNorm(float value, uint maxValue)
        {
            return (uint)Mathf.RoundToInt(Mathf.Clamp01(value) * maxValue);
        }

        internal static float UnpackUNorm(uint quantized, uint maxValue)
        {
            return quantized / (float)maxValue;
        }

        internal static uint PackSpecularIor(float ior)
        {
            float range = OpenPBROpaqueContract.MaximumSpecularIor - OpenPBROpaqueContract.MinimumSpecularIor;
            float normalized = (ior - OpenPBROpaqueContract.MinimumSpecularIor) / range;
            return PackUNorm(normalized, SpecularIorMask);
        }

        internal static float UnpackSpecularIor(uint quantized)
        {
            float range = OpenPBROpaqueContract.MaximumSpecularIor - OpenPBROpaqueContract.MinimumSpecularIor;
            return OpenPBROpaqueContract.MinimumSpecularIor + UnpackUNorm(quantized & SpecularIorMask, SpecularIorMask) * range;
        }

        internal static uint PackCoatIor8(float coatIor)
        {
            float range = OpenPBROpaqueContract.MaximumSpecularIor - OpenPBROpaqueContract.MinimumSpecularIor;
            float normalized = (coatIor - OpenPBROpaqueContract.MinimumSpecularIor) / range;
            return PackUNorm(normalized, 0xFFu);
        }

        internal static float UnpackCoatIor8(uint quantized)
        {
            float range = OpenPBROpaqueContract.MaximumSpecularIor - OpenPBROpaqueContract.MinimumSpecularIor;
            return OpenPBROpaqueContract.MinimumSpecularIor + UnpackUNorm(quantized & 0xFFu, 0xFFu) * range;
        }

        internal static void PackHairWords(
            float3 baseColorSrgb,
            float ambientOcclusion,
            float roughness,
            float radialRoughness,
            float cuticleAngleRad,
            float specular,
            float scatter,
            float backlit,
            float medullaWeight,
            float medullaRoughness,
            float shellDepth,
            out uint word0,
            out uint word1,
            out uint word3,
            out uint word4)
        {
            uint hairFlags = 0u;
            if (scatter > 1e-4f) hairFlags |= HairFlagDualScatter;
            if (medullaWeight > 1e-4f) hairFlags |= HairFlagMedulla;

            word0 = ((uint)VividSubstrateClosureType.Hair & ClosureTypeMask) << ClosureTypeShift
                | (hairFlags & ClosureFeatureBitsMask) << ClosureFeatureBitsShift
                | PackUNorm(shellDepth, 0xFFu) << ClosureWeightShift
                | PackUNorm(medullaRoughness, 0xFFu) << ClosureBaseWeightShift;

            word1 = PackUNorm(baseColorSrgb.x, 0xFFu)
                | (PackUNorm(baseColorSrgb.y, 0xFFu) << 8)
                | (PackUNorm(baseColorSrgb.z, 0xFFu) << 16)
                | (PackUNorm(ambientOcclusion, 0xFFu) << 24);

            word3 = PackUNorm(roughness, 0xFFu)
                | (PackUNorm(radialRoughness, 0xFFu) << 8)
                | (PackUNorm(cuticleAngleRad / HairMaxCuticleAngleRad, 0xFFu) << 16)
                | (PackUNorm(specular, 0xFFu) << 24);

            word4 = PackUNorm(scatter, 0xFFu)
                | (PackUNorm(backlit, 0xFFu) << 8)
                | (PackUNorm(medullaWeight, 0xFFu) << 16);
        }

        internal static void UnpackHairWords(
            uint word0,
            uint word1,
            uint word3,
            uint word4,
            out VividSubstrateClosureType closureType,
            out uint hairFlags,
            out float3 baseColorSrgb,
            out float ambientOcclusion,
            out float roughness,
            out float radialRoughness,
            out float cuticleAngleRad,
            out float specular,
            out float scatter,
            out float backlit,
            out float medullaWeight,
            out float medullaRoughness,
            out float shellDepth)
        {
            closureType = (VividSubstrateClosureType)((word0 >> ClosureTypeShift) & ClosureTypeMask);
            hairFlags = (word0 >> ClosureFeatureBitsShift) & ClosureFeatureBitsMask;
            shellDepth = UnpackUNorm((word0 >> ClosureWeightShift) & 0xFFu, 0xFFu);
            medullaRoughness = UnpackUNorm((word0 >> ClosureBaseWeightShift) & 0xFFu, 0xFFu);

            baseColorSrgb = new float3(
                UnpackUNorm(word1 & 0xFFu, 0xFFu),
                UnpackUNorm((word1 >> 8) & 0xFFu, 0xFFu),
                UnpackUNorm((word1 >> 16) & 0xFFu, 0xFFu));
            ambientOcclusion = UnpackUNorm((word1 >> 24) & 0xFFu, 0xFFu);

            roughness = UnpackUNorm(word3 & 0xFFu, 0xFFu);
            radialRoughness = UnpackUNorm((word3 >> 8) & 0xFFu, 0xFFu);
            cuticleAngleRad = UnpackUNorm((word3 >> 16) & 0xFFu, 0xFFu) * HairMaxCuticleAngleRad;
            specular = UnpackUNorm((word3 >> 24) & 0xFFu, 0xFFu);

            scatter = UnpackUNorm(word4 & 0xFFu, 0xFFu);
            backlit = UnpackUNorm((word4 >> 8) & 0xFFu, 0xFFu);
            medullaWeight = UnpackUNorm((word4 >> 16) & 0xFFu, 0xFFu);
        }

        internal static void PackEyeWords(
            float3 diffuseColorSrgb,
            float ambientOcclusion,
            float irisMask,
            float causticStrength,
            float scleraRoughness,
            float corneaRoughness,
            float corneaIor,
            float irisShadow,
            float scleraSubsurfaceWeight,
            out uint word0,
            out uint word1,
            out uint word5)
        {
            word0 = ((uint)VividSubstrateClosureType.Eye & ClosureTypeMask) << ClosureTypeShift
                | (PackUNorm(irisMask, 0xFFu) << 4)
                | (PackUNorm(causticStrength / EyeMaxCausticStrength, 0xFFu) << 12)
                | (PackUNorm(scleraRoughness, 0xFFu) << 20)
                | (((uint)SubsurfaceExtUintCount & ClosureExtUintCountMask) << ClosureExtUintCountShift);

            word1 = PackUNorm(diffuseColorSrgb.x, 0xFFu)
                | (PackUNorm(diffuseColorSrgb.y, 0xFFu) << 8)
                | (PackUNorm(diffuseColorSrgb.z, 0xFFu) << 16)
                | (PackUNorm(ambientOcclusion, 0xFFu) << 24);

            word5 = PackUNorm(corneaRoughness, 0xFFu)
                | (PackCoatIor8(corneaIor) << 8)
                | (PackUNorm(irisShadow, 0xFFu) << 16)
                | (PackUNorm(scleraSubsurfaceWeight, 0xFFu) << 24);
        }

        internal static void UnpackEyeWords(
            uint word0,
            uint word1,
            uint word5,
            out VividSubstrateClosureType closureType,
            out float irisMask,
            out float causticStrength,
            out float scleraRoughness,
            out uint extUintCount,
            out float3 diffuseColorSrgb,
            out float ambientOcclusion,
            out float corneaRoughness,
            out float corneaIor,
            out float irisShadow,
            out float scleraSubsurfaceWeight)
        {
            closureType = (VividSubstrateClosureType)((word0 >> ClosureTypeShift) & ClosureTypeMask);
            irisMask = UnpackUNorm((word0 >> 4) & 0xFFu, 0xFFu);
            causticStrength = UnpackUNorm((word0 >> 12) & 0xFFu, 0xFFu) * EyeMaxCausticStrength;
            scleraRoughness = UnpackUNorm((word0 >> 20) & 0xFFu, 0xFFu);
            extUintCount = (word0 >> ClosureExtUintCountShift) & ClosureExtUintCountMask;

            diffuseColorSrgb = new float3(
                UnpackUNorm(word1 & 0xFFu, 0xFFu),
                UnpackUNorm((word1 >> 8) & 0xFFu, 0xFFu),
                UnpackUNorm((word1 >> 16) & 0xFFu, 0xFFu));
            ambientOcclusion = UnpackUNorm((word1 >> 24) & 0xFFu, 0xFFu);

            corneaRoughness = UnpackUNorm(word5 & 0xFFu, 0xFFu);
            corneaIor = UnpackCoatIor8((word5 >> 8) & 0xFFu);
            irisShadow = UnpackUNorm((word5 >> 16) & 0xFFu, 0xFFu);
            scleraSubsurfaceWeight = UnpackUNorm((word5 >> 24) & 0xFFu, 0xFFu);
        }

        internal static int ComputeSingleClosureExtensionSlices(VividSubstrateFeatureMask features)
        {
            int slices = 0;
            if ((features & VividSubstrateFeatureMask.Coat) != 0)
            {
                slices += (features & VividSubstrateFeatureMask.DualNormal) != 0
                    ? CoatDualNormalExtUintCount
                    : CoatBaseExtUintCount;
            }
            if ((features & VividSubstrateFeatureMask.Fuzz) != 0)
                slices += FuzzExtUintCount;
            if ((features & VividSubstrateFeatureMask.Anisotropy) != 0)
                slices += AnisotropyExtUintCount;
            if ((features & VividSubstrateFeatureMask.Subsurface) != 0)
                slices += SubsurfaceExtUintCount;
            return slices;
        }

        internal static int ComputeSingleClosureTotalSlices(VividSubstrateFeatureMask features)
        {
            return HeaderSliceCount + OpenPBRCoreUintCount + ComputeSingleClosureExtensionSlices(features);
        }

        internal static uint PackOperatorWord(in VividSubstrateOperatorDesc op)
        {
            uint opKind = ((uint)op.OpKind) & OpKindMask;
            uint weightBits = PackUNorm(op.Weight, OpWeightMask);
            uint thicknessBits = PackUNorm(op.OpticalThickness / MaxOpticalThickness, OpThicknessMask);
            uint r5 = PackUNorm(op.TransmittanceColorSrgb.x, OpTransChannelMask);
            uint g5 = PackUNorm(op.TransmittanceColorSrgb.y, OpTransChannelMask);
            uint b5 = PackUNorm(op.TransmittanceColorSrgb.z, OpTransChannelMask);

            return (opKind << OpKindShift)
                | (weightBits << OpWeightShift)
                | (thicknessBits << OpThicknessShift)
                | (r5 << OpTransRShift)
                | (g5 << OpTransGShift)
                | (b5 << OpTransBShift);
        }

        internal static VividSubstrateOperatorDesc UnpackOperatorWord(uint word)
        {
            return new VividSubstrateOperatorDesc
            {
                OpKind = (VividSubstrateTopologyOp)((word >> OpKindShift) & OpKindMask),
                Weight = UnpackUNorm((word >> OpWeightShift) & OpWeightMask, OpWeightMask),
                OpticalThickness = UnpackUNorm((word >> OpThicknessShift) & OpThicknessMask, OpThicknessMask) * MaxOpticalThickness,
                TransmittanceColorSrgb = new float3(
                    UnpackUNorm((word >> OpTransRShift) & OpTransChannelMask, OpTransChannelMask),
                    UnpackUNorm((word >> OpTransGShift) & OpTransChannelMask, OpTransChannelMask),
                    UnpackUNorm((word >> OpTransBShift) & OpTransChannelMask, OpTransChannelMask)),
            };
        }

        internal static int ComputeMultiClosureTotalSlices(int closureCount)
        {
            if (closureCount < 1)
                return HeaderSliceCount;
            int operatorCount = Math.Max(0, closureCount - 1);
            return HeaderSliceCount
                + operatorCount * OperatorWordUintCount
                + closureCount * OpenPBRCoreUintCount;
        }

        internal static int ComputeMultiClosureTotalSlices(ReadOnlySpan<VividSubstrateFeatureMask> closureFeatures)
        {
            int count = closureFeatures.Length;
            if (count < 1)
                return HeaderSliceCount;
            int total = HeaderSliceCount + Math.Max(0, count - 1) * OperatorWordUintCount;
            for (int i = 0; i < count; i++)
                total += OpenPBRCoreUintCount + ComputeSingleClosureExtensionSlices(closureFeatures[i]);
            return total;
        }

        internal static bool FitsSliceBudget(int totalSlices, int budgetSlices = DefaultSliceCount)
        {
            return totalSlices >= HeaderSliceCount && totalSlices <= budgetSlices;
        }
    }
}
