using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor
{
    /// <summary>
    /// Offline Sparse Volume Texture (SVT) baker producing UE 5.7.4-format <c>.vividsvt</c> streaming sequences
    /// (<c>16x16x16</c> active bricks + 1-voxel neighbor border halo = <c>18x18x18</c> padded <c>R16G16_SFloat</c> bricks)
    /// and companion <see cref="VividSparseVolumeAsset"/> assets from:
    ///   1. OpenVDB (<c>.vdb</c>) single files or numbered frame sequences.
    ///   2. Live <see cref="VividFluidSmokeVolume"/> GPU simulations.
    ///   3. Procedural animated pyro/smoke demo sequences (for instant LookDev &amp; GPU verification).
    /// </summary>
    public static class VividSparseVolumeBaker
    {
        public delegate Vector2 VoxelSampler(int x, int y, int z);

        public sealed class BakeResult
        {
            public VividSparseVolumeAsset Asset;
            public string AssetPath;
            public string StreamPath;
            public int FrameCount;
            public int MaxActiveBricks;
            public float AverageOccupancy;
            public long DiskBytes;
        }

        [MenuItem("VividRP/Fluid Smoke/Generate Demo Sparse Volume Sequence (SVT)")]
        public static void GenerateDemoSvtSequenceMenu()
        {
            const string assetPath = "Assets/VividRP_SparseVolumeDemo/DemoPyroPlume.asset";
            var res = BakeProceduralDemoSequence(
                assetPath,
                frameCount: 24,
                fps: 24.0f,
                volumeResolution: new Vector3Int(64, 64, 64),
                boundsSizeMeters: new Vector3(5.0f, 5.5f, 5.0f));

            if (res?.Asset != null)
            {
                Selection.activeObject = res.Asset;
                EditorGUIUtility.PingObject(res.Asset);
                Debug.Log(
                    $"[VividSVT] Generated demo SVT sequence '{res.AssetPath}': {res.FrameCount} frames, " +
                    $"maxBricks={res.MaxActiveBricks}, occupancy={res.AverageOccupancy * 100.0f:F1}%, " +
                    $"size={res.DiskBytes / (1024.0f * 1024.0f):F2} MB.");
            }
        }

        [MenuItem("VividRP/Fluid Smoke/Import OpenVDB (.vdb) Sequence to SVT...")]
        public static void ImportOpenVdbSequenceMenu()
        {
            string selectedVdb = EditorUtility.OpenFilePanel("Select OpenVDB (.vdb) File or First Frame of Sequence", "", "vdb");
            if (string.IsNullOrEmpty(selectedVdb))
                return;

            string defaultName = Path.GetFileNameWithoutExtension(selectedVdb) + "_SVT";
            string saveAssetPath = EditorUtility.SaveFilePanelInProject(
                "Save VividSparseVolumeAsset",
                defaultName,
                "asset",
                "Choose where to save the baked VividSparseVolumeAsset and companion .vividsvt stream.");
            if (string.IsNullOrEmpty(saveAssetPath))
                return;

            try
            {
                var files = DiscoverVdbSequenceFiles(selectedVdb);
                var result = BakeFromOpenVdbSequence(files, saveAssetPath, fps: 24.0f);
                if (result?.Asset != null)
                {
                    Selection.activeObject = result.Asset;
                    EditorGUIUtility.PingObject(result.Asset);
                    Debug.Log(
                        $"[VividSVT] Imported {result.FrameCount} OpenVDB frame(s) -> '{result.AssetPath}' " +
                        $"(maxBricks={result.MaxActiveBricks}, occupancy={result.AverageOccupancy * 100.0f:F1}%, " +
                        $"size={result.DiskBytes / (1024.0f * 1024.0f):F2} MB).");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[VividSVT] OpenVDB import failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Discovers numbered <c>.vdb</c> sequence frames matching <paramref name="firstVdbPath"/>
        /// (e.g., <c>smoke_0001.vdb</c> -> all <c>smoke_XXXX.vdb</c> sorted numerically).
        /// </summary>
        public static List<string> DiscoverVdbSequenceFiles(string firstVdbPath)
        {
            var files = new List<string>();
            if (string.IsNullOrEmpty(firstVdbPath) || !File.Exists(firstVdbPath))
                return files;

            string dir = Path.GetDirectoryName(firstVdbPath);
            string stem = Path.GetFileNameWithoutExtension(firstVdbPath);
            var match = Regex.Match(stem, @"^(.*?)(\d+)$");
            if (!match.Success)
            {
                files.Add(firstVdbPath);
                return files;
            }

            string prefix = match.Groups[1].Value;
            var numbered = new List<(int num, string path)>();
            foreach (var f in Directory.GetFiles(dir, "*.vdb"))
            {
                string fStem = Path.GetFileNameWithoutExtension(f);
                var m = Regex.Match(fStem, @"^(.*?)(\d+)$");
                if (m.Success && string.Equals(m.Groups[1].Value, prefix, StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(m.Groups[2].Value, out int num))
                        numbered.Add((num, f));
                }
            }

            numbered.Sort((a, b) => a.num.CompareTo(b.num));
            foreach (var item in numbered)
                files.Add(item.path);

            if (files.Count == 0)
                files.Add(firstVdbPath);
            return files;
        }

        /// <summary>
        /// Imports one or more OpenVDB (<c>.vdb</c>) files into a streaming <c>.vividsvt</c> + <see cref="VividSparseVolumeAsset"/>.
        /// Automatically maps <c>density</c> and optional <c>temperature</c>/<c>heat</c>/<c>flame</c> grids.
        /// </summary>
        public static BakeResult BakeFromOpenVdbSequence(
            IReadOnlyList<string> vdbFiles,
            string outputAssetPath,
            float fps = 24.0f,
            int maxResolutionPerAxis = 192,
            bool compressDeflate = true)
        {
            if (vdbFiles == null || vdbFiles.Count == 0)
                throw new ArgumentException("No OpenVDB files supplied.", nameof(vdbFiles));

            // Pass 1: Read frames and compute unified sequence index-space bounding box
            var parsedFrames = new List<(VividOpenVdbReader.VdbScalarGrid density, VividOpenVdbReader.VdbScalarGrid temp)>(vdbFiles.Count);
            Vector3Int globalMin = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
            Vector3Int globalMax = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
            Vector3 voxelSize = Vector3.one * 0.05f;

            for (int f = 0; f < vdbFiles.Count; f++)
            {
                var grids = VividOpenVdbReader.ReadFile(vdbFiles[f]);
                VividOpenVdbReader.VdbScalarGrid dens = null;
                VividOpenVdbReader.VdbScalarGrid temp = null;

                for (int i = 0; i < grids.Count; i++)
                {
                    var g = grids[i];
                    if (dens == null && (g.Name.Equals("density", StringComparison.OrdinalIgnoreCase) || g.Name.IndexOf("dens", StringComparison.OrdinalIgnoreCase) >= 0))
                        dens = g;
                    else if (temp == null && (g.Name.Equals("temperature", StringComparison.OrdinalIgnoreCase)
                        || g.Name.Equals("heat", StringComparison.OrdinalIgnoreCase)
                        || g.Name.Equals("flame", StringComparison.OrdinalIgnoreCase)))
                        temp = g;
                }

                if (dens == null && grids.Count > 0)
                    dens = grids[0];

                if (dens == null)
                    continue;

                if (dens.Leaves.Count > 0)
                {
                    globalMin = Vector3Int.Min(globalMin, dens.MinIndex);
                    globalMax = Vector3Int.Max(globalMax, dens.MaxIndex);
                    voxelSize = dens.VoxelSize;
                }
                parsedFrames.Add((dens, temp));
            }

            if (parsedFrames.Count == 0 || globalMin.x == int.MaxValue)
                throw new InvalidDataException("No readable scalar float/half OpenVDB grids found.");

            Vector3Int rawDim = new Vector3Int(
                Mathf.Max(globalMax.x - globalMin.x + 1, 1),
                Mathf.Max(globalMax.y - globalMin.y + 1, 1),
                Mathf.Max(globalMax.z - globalMin.z + 1, 1));

            int maxAxis = Mathf.Max(rawDim.x, Mathf.Max(rawDim.y, rawDim.z));
            float downScale = maxAxis > maxResolutionPerAxis ? ((float)maxResolutionPerAxis / maxAxis) : 1.0f;
            Vector3Int targetRes = new Vector3Int(
                Mathf.Clamp(Mathf.CeilToInt(rawDim.x * downScale), 16, maxResolutionPerAxis),
                Mathf.Clamp(Mathf.CeilToInt(rawDim.y * downScale), 16, maxResolutionPerAxis),
                Mathf.Clamp(Mathf.CeilToInt(rawDim.z * downScale), 16, maxResolutionPerAxis));

            Vector3 boundsMeters = new Vector3(
                Mathf.Max(rawDim.x * voxelSize.x, 0.25f),
                Mathf.Max(rawDim.y * voxelSize.y, 0.25f),
                Mathf.Max(rawDim.z * voxelSize.z, 0.25f));

            return BakeSequence(
                outputAssetPath,
                parsedFrames.Count,
                fps,
                targetRes,
                boundsMeters,
                compressDeflate,
                sourceDescription: $"OpenVDB ({parsedFrames.Count} frames, raw {rawDim.x}x{rawDim.y}x{rawDim.z})",
                frameSamplerFactory: frameIdx =>
                {
                    var (dens, temp) = parsedFrames[frameIdx];
                    return (x, y, z) =>
                    {
                        int ix = globalMin.x + Mathf.Clamp(Mathf.FloorToInt(((x + 0.5f) / targetRes.x) * rawDim.x), 0, rawDim.x - 1);
                        int iy = globalMin.y + Mathf.Clamp(Mathf.FloorToInt(((y + 0.5f) / targetRes.y) * rawDim.y), 0, rawDim.y - 1);
                        int iz = globalMin.z + Mathf.Clamp(Mathf.FloorToInt(((z + 0.5f) / targetRes.z) * rawDim.z), 0, rawDim.z - 1);
                        float d = Mathf.Max(dens.SampleIndexSpace(ix, iy, iz), 0.0f);
                        float t = temp != null ? Mathf.Max(temp.SampleIndexSpace(ix, iy, iz), 0.0f) : 0.0f;
                        return new Vector2(d, t);
                    };
                });
        }

        /// <summary>
        /// Generates a rich procedural animated pyro smoke plume SVT sequence (for LookDev &amp; GPU verification).
        /// </summary>
        public static BakeResult BakeProceduralDemoSequence(
            string outputAssetPath,
            int frameCount,
            float fps,
            Vector3Int volumeResolution,
            Vector3 boundsSizeMeters,
            bool compressDeflate = true)
        {
            frameCount = Mathf.Max(frameCount, 1);
            return BakeSequence(
                outputAssetPath,
                frameCount,
                fps,
                volumeResolution,
                boundsSizeMeters,
                compressDeflate,
                sourceDescription: $"Procedural Animated Pyro Plume ({frameCount}f @ {fps:F0} fps)",
                frameSamplerFactory: frameIdx =>
                {
                    float phase = (frameIdx / (float)Mathf.Max(frameCount, 1)) * Mathf.PI * 2.0f;
                    // Rising/expanding swirling plume occupying ~12-18% of bounding box (realistic SVT sparsity)
                    float riseOffset = Mathf.Sin(phase) * 0.10f;
                    float swayX = Mathf.Cos(phase) * 0.08f;
                    return (x, y, z) =>
                    {
                        float ux = (x + 0.5f) / volumeResolution.x - 0.5f;
                        float uy = (y + 0.5f) / volumeResolution.y;
                        float uz = (z + 0.5f) / volumeResolution.z - 0.5f;

                        // Tapered column drifting upward with swirling curl distortion
                        float swirlAngle = uy * 5.0f - phase;
                        float cx = swayX * uy + Mathf.Sin(swirlAngle) * 0.07f * uy;
                        float cz = Mathf.Cos(swirlAngle) * 0.07f * uy;

                        float dx = ux - cx;
                        float dz = uz - cz;
                        float radial = Mathf.Sqrt(dx * dx + dz * dz);

                        float heightNorm = Mathf.Clamp01((uy - 0.08f) / 0.80f);
                        float targetRadius = Mathf.Lerp(0.11f, 0.24f, heightNorm) * (1.0f - 0.35f * heightNorm * heightNorm);
                        float edgeNoise = 0.035f * Mathf.Sin(ux * 21.0f + phase) * Mathf.Cos(uy * 17.0f - phase * 2.0f) * Mathf.Sin(uz * 19.0f + phase);
                        float distNorm = radial / Mathf.Max(targetRadius + edgeNoise, 0.02f);

                        float verticalMask = SmoothStep(0.05f, 0.16f, uy) * (1.0f - SmoothStep(0.70f + riseOffset, 0.90f + riseOffset, uy));
                        float radialMask = 1.0f - SmoothStep(0.55f, 1.0f, distNorm);
                        float density = verticalMask * radialMask * 1.45f;
                        if (density <= 0.01f)
                            return Vector2.zero;

                        // Hot core temperature near nozzle base for HDR ember glow
                        float coreHeat = (1.0f - SmoothStep(0.08f, 0.42f, uy)) * (1.0f - SmoothStep(0.0f, 0.75f, distNorm));
                        float temperature = coreHeat * 3.2f;
                        return new Vector2(density, temperature);
                    };
                });
        }

        /// <summary>
        /// Steps a live <see cref="VividFluidSmokeVolume"/> on GPU and bakes <paramref name="frameCount"/> frames
        /// into a streaming <c>.vividsvt</c> + <see cref="VividSparseVolumeAsset"/>.
        /// </summary>
        public static BakeResult BakeFromFluidSmokeVolume(
            VividFluidSmokeVolume volume,
            string outputAssetPath,
            int frameCount = 24,
            float fps = 24.0f,
            int warmupSteps = 12,
            bool compressDeflate = true)
        {
            if (volume == null)
                throw new ArgumentNullException(nameof(volume));

            VividFluidSmokeSystem.Initialize();
            var res = volume.GetClampedGridResolution();
            var bounds = volume.GetWorldBoundsSizeMeters();
            float dt = 1.0f / Mathf.Max(fps, 1.0f);

            var cmd = new CommandBuffer { name = "VividSVT.BakeFromFluid" };
            try
            {
                for (int w = 0; w < warmupSteps; w++)
                {
                    cmd.Clear();
                    VividFluidSmokeSystem.SimulateSingleVolume(cmd, volume, dt);
                    Graphics.ExecuteCommandBuffer(cmd);
                }

                // Capture frames sequentially via AsyncGPUReadback
                var captured = new List<Vector2[]>(frameCount);
                for (int f = 0; f < frameCount; f++)
                {
                    cmd.Clear();
                    VividFluidSmokeSystem.SimulateSingleVolume(cmd, volume, dt);
                    Graphics.ExecuteCommandBuffer(cmd);

                    var densRt = VividFluidSmokeSystem.GetDensityTempTexture(volume);
                    if (densRt == null)
                        break;

                    var req = AsyncGPUReadback.Request(densRt, 0, TextureFormat.RGFloat);
                    req.WaitForCompletion();
                    if (req.hasError)
                        break;

                    var frameData = new Vector2[res.x * res.y * res.z];
                    for (int z = 0; z < res.z; z++)
                    {
                        var slice = req.GetData<Vector2>(z);
                        Unity.Collections.NativeArray<Vector2>.Copy(slice, 0, frameData, z * res.x * res.y, res.x * res.y);
                    }
                    captured.Add(frameData);
                }

                return BakeSequence(
                    outputAssetPath,
                    captured.Count,
                    fps,
                    res,
                    bounds,
                    compressDeflate,
                    sourceDescription: $"Baked FluidSmoke '{volume.name}' ({captured.Count}f @ {fps:F0} fps)",
                    frameSamplerFactory: frameIdx =>
                    {
                        var data = captured[frameIdx];
                        return (x, y, z) => data[x + res.x * (y + res.y * z)];
                    });
            }
            finally
            {
                cmd.Release();
            }
        }

        /// <summary>
        /// Core UE 5.7.4 sparse brick baker: culls empty <c>16x16x16</c> tiles, pads active tiles to <c>18x18x18</c>
        /// with 1-voxel neighbor halo, packs <c>R16G16_SFloat</c>, optionally Deflate-compresses per frame,
        /// writes the <c>.vividsvt</c> binary file, and creates/updates the companion <see cref="VividSparseVolumeAsset"/>.
        /// </summary>
        public static BakeResult BakeSequence(
            string outputAssetPath,
            int frameCount,
            float fps,
            Vector3Int volumeResolution,
            Vector3 boundsSizeMeters,
            bool compressDeflate,
            string sourceDescription,
            Func<int, VoxelSampler> frameSamplerFactory,
            float densityThreshold = 1e-3f)
        {
            if (string.IsNullOrEmpty(outputAssetPath))
                throw new ArgumentException("Output asset path is required.", nameof(outputAssetPath));

            var normalizedAssetPath = outputAssetPath.Replace('\\', '/');
            if (!normalizedAssetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                normalizedAssetPath += ".asset";

            string streamAssetPath = Path.ChangeExtension(normalizedAssetPath, ".vividsvt").Replace('\\', '/');
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            string streamFullPath = ResolveProjectPath(projectRoot, streamAssetPath);
            string assetDir = Path.GetDirectoryName(streamFullPath);
            if (!string.IsNullOrEmpty(assetDir) && !Directory.Exists(assetDir))
                Directory.CreateDirectory(assetDir);

            Vector3Int pageRes = new Vector3Int(
                Mathf.Max(1, (volumeResolution.x + VividSparseVolumeFormat.TileRes - 1) / VividSparseVolumeFormat.TileRes),
                Mathf.Max(1, (volumeResolution.y + VividSparseVolumeFormat.TileRes - 1) / VividSparseVolumeFormat.TileRes),
                Mathf.Max(1, (volumeResolution.z + VividSparseVolumeFormat.TileRes - 1) / VividSparseVolumeFormat.TileRes));

            int totalPossibleBricks = pageRes.x * pageRes.y * pageRes.z;
            var directory = new VividSparseVolumeFormat.FrameDirectoryEntry[frameCount];

            int maxActiveBricks = 0;
            long totalActiveBricksAcrossFrames = 0;
            var activePageCoords = new List<uint>(Mathf.Min(totalPossibleBricks, 512));
            var brickVoxels = new List<uint>(Mathf.Min(totalPossibleBricks, 128) * VividSparseVolumeFormat.VoxelsPerPaddedBrick);
            var singleBrickScratch = new uint[VividSparseVolumeFormat.VoxelsPerPaddedBrick];

            uint frameTableOffset = VividSparseVolumeFormat.HeaderSizeBytes;
            long firstPayloadOffset = frameTableOffset + (long)frameCount * VividSparseVolumeFormat.FrameEntrySizeBytes;

            using (var fs = new FileStream(streamFullPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                // Reserve space for header + directory
                fs.Seek(firstPayloadOffset, SeekOrigin.Begin);

                for (int f = 0; f < frameCount; f++)
                {
                    var sampler = frameSamplerFactory(f);
                    activePageCoords.Clear();
                    brickVoxels.Clear();

                    for (int pz = 0; pz < pageRes.z; pz++)
                    {
                        for (int py = 0; py < pageRes.y; py++)
                        {
                            for (int px = 0; px < pageRes.x; px++)
                            {
                                bool hasActive = false;
                                int baseX = px * VividSparseVolumeFormat.TileRes - VividSparseVolumeFormat.TileBorder;
                                int baseY = py * VividSparseVolumeFormat.TileRes - VividSparseVolumeFormat.TileBorder;
                                int baseZ = pz * VividSparseVolumeFormat.TileRes - VividSparseVolumeFormat.TileBorder;

                                int flat = 0;
                                for (int lz = 0; lz < VividSparseVolumeFormat.TileResPadded; lz++)
                                {
                                    int vz = Mathf.Clamp(baseZ + lz, 0, volumeResolution.z - 1);
                                    for (int ly = 0; ly < VividSparseVolumeFormat.TileResPadded; ly++)
                                    {
                                        int vy = Mathf.Clamp(baseY + ly, 0, volumeResolution.y - 1);
                                        for (int lx = 0; lx < VividSparseVolumeFormat.TileResPadded; lx++)
                                        {
                                            int vx = Mathf.Clamp(baseX + lx, 0, volumeResolution.x - 1);
                                            var dt = sampler(vx, vy, vz);
                                            float d = Mathf.Max(dt.x, 0.0f);
                                            float t = dt.y;
                                            if (d > densityThreshold || t > densityThreshold)
                                                hasActive = true;
                                            singleBrickScratch[flat++] = VividSparseVolumeFormat.PackHalf2(d, t);
                                        }
                                    }
                                }

                                if (!hasActive)
                                    continue;

                                activePageCoords.Add(VividSparseVolumeFormat.PackPageCoord(px, py, pz, 0));
                                brickVoxels.AddRange(singleBrickScratch);
                            }
                        }
                    }

                    int brickCount = activePageCoords.Count;
                    maxActiveBricks = Mathf.Max(maxActiveBricks, brickCount);
                    totalActiveBricksAcrossFrames += brickCount;

                    int coordsBytes = brickCount * sizeof(uint);
                    int voxelsBytes = brickVoxels.Count * sizeof(uint);
                    int uncompressedBytes = coordsBytes + voxelsBytes;
                    byte[] raw = new byte[uncompressedBytes];
                    if (brickCount > 0)
                    {
                        Buffer.BlockCopy(activePageCoords.ToArray(), 0, raw, 0, coordsBytes);
                        Buffer.BlockCopy(brickVoxels.ToArray(), 0, raw, coordsBytes, voxelsBytes);
                    }

                    long payloadStart = fs.Position;
                    int writtenBytes;
                    if (compressDeflate && uncompressedBytes > 0)
                    {
                        using var compMs = new MemoryStream(uncompressedBytes / 2);
                        using (var ds = new DeflateStream(compMs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                        {
                            ds.Write(raw, 0, uncompressedBytes);
                        }
                        byte[] compBytes = compMs.ToArray();
                        bw.Write(compBytes);
                        writtenBytes = compBytes.Length;
                    }
                    else
                    {
                        if (uncompressedBytes > 0)
                            bw.Write(raw);
                        writtenBytes = uncompressedBytes;
                    }

                    directory[f] = new VividSparseVolumeFormat.FrameDirectoryEntry
                    {
                        PayloadOffset = payloadStart,
                        CompressedPayloadBytes = writtenBytes,
                        UncompressedPayloadBytes = uncompressedBytes,
                        ActiveBrickCount = brickCount,
                        Reserved0 = 0,
                        Reserved1 = 0UL
                    };
                }

                // Write final header & frame directory at file start
                fs.Seek(0, SeekOrigin.Begin);
                bw.Write(VividSparseVolumeFormat.Magic);
                bw.Write(VividSparseVolumeFormat.Version);
                bw.Write(frameCount);
                bw.Write(fps);
                bw.Write(volumeResolution.x);
                bw.Write(volumeResolution.y);
                bw.Write(volumeResolution.z);
                bw.Write(pageRes.x);
                bw.Write(pageRes.y);
                bw.Write(pageRes.z);
                bw.Write(boundsSizeMeters.x);
                bw.Write(boundsSizeMeters.y);
                bw.Write(boundsSizeMeters.z);
                bw.Write((uint)maxActiveBricks);
                bw.Write(compressDeflate ? VividSparseVolumeFormat.FlagDeflateCompressed : 0u);
                bw.Write(frameTableOffset);

                for (int f = 0; f < frameCount; f++)
                {
                    bw.Write(directory[f].PayloadOffset);
                    bw.Write(directory[f].CompressedPayloadBytes);
                    bw.Write(directory[f].UncompressedPayloadBytes);
                    bw.Write(directory[f].ActiveBrickCount);
                    bw.Write(directory[f].Reserved0);
                    bw.Write(directory[f].Reserved1);
                }
            }

            long diskBytes = new FileInfo(streamFullPath).Length;
            float avgOcc = totalPossibleBricks > 0 && frameCount > 0
                ? (float)((double)totalActiveBricksAcrossFrames / ((double)totalPossibleBricks * frameCount))
                : 0.0f;

            // Create or update companion VividSparseVolumeAsset ScriptableObject
            var asset = AssetDatabase.LoadAssetAtPath<VividSparseVolumeAsset>(normalizedAssetPath);
            bool isNew = asset == null;
            if (isNew)
                asset = ScriptableObject.CreateInstance<VividSparseVolumeAsset>();

            asset.streamAssetPath = streamAssetPath;
            asset.frameCount = frameCount;
            asset.frameRate = fps;
            asset.volumeResolution = volumeResolution;
            asset.pageTableResolution = pageRes;
            asset.boundsSizeMeters = boundsSizeMeters;
            asset.maxActiveBricksPerFrame = maxActiveBricks;
            asset.totalDiskBytes = diskBytes;
            asset.averageOccupancyRatio = avgOcc;
            asset.sourceDescription = sourceDescription;

            if (isNew)
                AssetDatabase.CreateAsset(asset, normalizedAssetPath);
            else
                EditorUtility.SetDirty(asset);

            AssetDatabase.SaveAssets();
            VividSparseVolumeStreamingManager.InvalidateAsset(asset);

            return new BakeResult
            {
                Asset = asset,
                AssetPath = normalizedAssetPath,
                StreamPath = streamAssetPath,
                FrameCount = frameCount,
                MaxActiveBricks = maxActiveBricks,
                AverageOccupancy = avgOcc,
                DiskBytes = diskBytes
            };
        }

        private static string ResolveProjectPath(string projectRoot, string assetPath)
        {
            if (assetPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
            {
                var pkgInfo = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(assetPath);
                if (pkgInfo != null && !string.IsNullOrEmpty(pkgInfo.resolvedPath))
                {
                    var prefix = "Packages/" + pkgInfo.name + "/";
                    if (assetPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        string rel = assetPath.Substring(prefix.Length);
                        return Path.Combine(pkgInfo.resolvedPath, rel);
                    }
                }
                return Path.GetFullPath(assetPath);
            }
            return Path.Combine(projectRoot, assetPath);
        }

        private static float SmoothStep(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-5f));
            return t * t * (3.0f - 2.0f * t);
        }
    }
}
