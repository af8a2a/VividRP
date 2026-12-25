using UnityEngine;

namespace VividRP.Runtime.GPUDriven
{
    /// <summary>
    /// Shared C# / HLSL contract for Phase 3.1 VisibilityBuffer per-ProgramID
    /// Material Tile Binning (VisibilityBufferGBufferResolve.compute).
    /// </summary>
    internal static class VividMaterialBinningContract
    {
        internal const int TileSize = 8;

        // Bin 0: Empty/Sky clear tiles
        // Bins [1 .. MaxDirectProgramBins]: Direct ProgramID bins (1-indexed; matches dynamic .slab.shader _TargetMaterialBin)
        // Bin 65: Specialized StandardSingleSlab (ProgramID == 0)
        // Bin 66: Specialized Terrain RVT / Composite Terrain (undisplaced / far beyond fadeDist)
        // Bin 67: Specialized Terrain RVT Displaced (near within fadeDist; VIVID_RESOLVE_DISPLACED_BARYCENTRICS enabled)
        // Bin 68: Specialized Terrain LayerBlend (legacy terrain with VIVIDMATERIALFLAGS_TERRAIN)
        // Bin 69: Overflow catch-all for ProgramID > MaxDirectProgramBins or invalid/error pixels
        internal const int EmptyBinIndex = 0;
        internal const int FirstDirectProgramBinIndex = 1;
        internal const int MaxDirectProgramBins = 64;
        internal const int Program0BinIndex = FirstDirectProgramBinIndex + MaxDirectProgramBins; // 65
        internal const int TerrainRvtBinIndex = Program0BinIndex + 1; // 66
        internal const int TerrainRvtDisplacedBinIndex = TerrainRvtBinIndex + 1; // 67
        internal const int TerrainLayerBlendBinIndex = TerrainRvtDisplacedBinIndex + 1; // 68
        internal const int OverflowBinIndex = TerrainLayerBlendBinIndex + 1; // 69
        internal const int TotalBinCount = OverflowBinIndex + 1; // 70

        // Each bin gets 3 uints of DispatchIndirect arguments: (tileCount, 1, 1)
        internal const int IndirectArgsUintsPerBin = 3;
        internal const int IndirectArgsByteStride = IndirectArgsUintsPerBin * sizeof(uint); // 12 bytes
        internal const int TotalIndirectArgsUints = TotalBinCount * IndirectArgsUintsPerBin; // 210 uints

        internal static int ComputeTileCountX(int width)
        {
            return Mathf.Max(1, (width + TileSize - 1) / TileSize);
        }

        internal static int ComputeTileCountY(int height)
        {
            return Mathf.Max(1, (height + TileSize - 1) / TileSize);
        }

        internal static int ComputeTileStride(int width, int height)
        {
            return ComputeTileCountX(width) * ComputeTileCountY(height);
        }

        internal static int ComputeTileListElementCount(int width, int height)
        {
            return TotalBinCount * ComputeTileStride(width, height);
        }

        internal static int MapProgramIdToBinIndex(uint programId, bool validProgram)
        {
            if (!validProgram)
                return OverflowBinIndex;

            if (programId == 0u)
                return Program0BinIndex;

            if (programId <= (uint)MaxDirectProgramBins)
                return (int)programId;

            return OverflowBinIndex;
        }

        internal static int MapMaterialToBinIndex(
            uint programId,
            bool validProgram,
            VividMaterialFlags materialFlags)
        {
            if (validProgram)
                return MapProgramIdToBinIndex(programId, true);

            if (programId == (uint)VividMaterialProgramID.Invalid)
            {
                if ((materialFlags & VividMaterialFlags.Terrain) != 0)
                    return TerrainLayerBlendBinIndex;
                if ((materialFlags
                        & (VividMaterialFlags.TerrainRuntimeVirtualTexture
                            | VividMaterialFlags.TerrainNaniteTessellation)) != 0)
                {
                    return TerrainRvtBinIndex;
                }
            }

            return OverflowBinIndex;
        }

        internal static ulong ComputeDirectProgramBinBit(int binIndex)
        {
            if (binIndex < FirstDirectProgramBinIndex || binIndex > MaxDirectProgramBins)
                return 0ul;

            return 1ul << (binIndex - FirstDirectProgramBinIndex);
        }

        internal static int GetIndirectArgsByteOffset(int binIndex)
        {
            return binIndex * IndirectArgsByteStride;
        }
    }
}
