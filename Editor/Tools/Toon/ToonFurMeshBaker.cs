using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Toon
{
    public enum ToonFurBakePreset
    {
        /// <summary>
        /// Curved tail or tubular plume: Dijkstra geodesic spine from root, parallel-transport Bishop frame,
        /// 360-degree seamless cylindrical UV1, root-to-tip comb flow UV2, optional spike cleanup &amp; Taubin smoothing.
        /// </summary>
        TailSpine = 0,

        /// <summary>
        /// Cat/fox outer ear pinna with smooth bare pink inner ear skin: per-component conical UV1,
        /// base-to-apex comb flow UV2, and Albedo + normal-guided bare-skin COLOR.r = 0 mask.
        /// </summary>
        EarPinna = 1,

        /// <summary>
        /// Multi-tuft fluffy ear/cheek hair clusters: per-tuft Taubin cushion smoothing, seamless cylindrical UV1,
        /// upward-outward comb flow UV2, and back-face/root anti-clip length taper.
        /// </summary>
        PlushTuft = 2,
    }

    [Serializable]
    public struct ToonFurMeshBakeOptions
    {
        public ToonFurBakePreset Preset;

        // Welding & Component Filtering
        public float WeldPrecision; // Grid steps per meter (default 2000 = 0.5mm, ears 4000 = 0.25mm)
        public bool DropSmallSpikeComponents;
        public int MaxSpikeTriangles;

        // Base-Surface Smoothing & Normals
        public int TaubinSmoothingPasses;
        public float TaubinLambda;
        public float TaubinMu;
        public float TaubinPinRootBandMeters;
        public int NormalSmoothPasses;
        public bool BakeUv7SmoothNormals;
        public bool ValidateUv4Untouched;

        // Geodesic Spine (TailSpine)
        public Vector3 RootSeedDirectionOS; // Direction pointing toward the root (default +Y = top waist root)
        public float RootSeedBandMeters;
        public int SpineNodeCount;
        public int SpineSmoothPasses;
        public bool StabilizeTipPole;

        // Axis & Comb Flow (EarPinna / PlushTuft)
        public Vector3 TuftGrowthBiasOS; // Bias for (outward |X|, up Y, front Z) in mesh-local space
        public bool MirrorAxisBySideX;

        // Fur Length Curve (COLOR.r) & Root AO (COLOR.b)
        public float RootLengthScale;
        public float MidLengthScale;
        public float PlumeLengthBoost;
        public float TipLengthScale;
        public float RootTransitionEnd;
        public float RootSocketAO;

        // Bare-Skin Mask (EarPinna) & Back-Face Anti-Clip (PlushTuft)
        public bool EnableBareSkinMask;
        public Vector3 BareSkinFacingOS; // Mesh-local normal direction of bare inner ear skin
        public float BareSkinChromaMin;  // Smoothstep low edge on (R - B)
        public float BareSkinChromaMax;  // Smoothstep high edge on (R - B)
        public float BareSkinFacingMin;  // Smoothstep low edge on dot(N_os, BareSkinFacingOS)
        public float BareSkinFacingMax;  // Smoothstep high edge on dot(N_os, BareSkinFacingOS)
        public int BareSkinSmoothPasses;
        public float BareSkinCutoff;

        public bool EnableBackFaceAntiClip;
        public Vector3 FrontFacingOS;
        public float BackFaceLengthScale;

        public static ToonFurMeshBakeOptions CreatePreset(ToonFurBakePreset preset)
        {
            switch (preset)
            {
                case ToonFurBakePreset.EarPinna:
                    return new ToonFurMeshBakeOptions
                    {
                        Preset = ToonFurBakePreset.EarPinna,
                        WeldPrecision = 4000.0f,
                        DropSmallSpikeComponents = false,
                        MaxSpikeTriangles = 0,
                        TaubinSmoothingPasses = 0,
                        TaubinLambda = 0.40f,
                        TaubinMu = -0.42f,
                        TaubinPinRootBandMeters = 0.0f,
                        NormalSmoothPasses = 2,
                        BakeUv7SmoothNormals = true,
                        ValidateUv4Untouched = true,
                        RootSeedDirectionOS = Vector3.down,
                        RootSeedBandMeters = 0.015f,
                        SpineNodeCount = 32,
                        SpineSmoothPasses = 6,
                        StabilizeTipPole = false,
                        TuftGrowthBiasOS = new Vector3(0.65f, 1.0f, 0.0f),
                        MirrorAxisBySideX = true,
                        RootLengthScale = 0.40f,
                        MidLengthScale = 1.0f,
                        PlumeLengthBoost = 0.0f,
                        TipLengthScale = 0.70f,
                        RootTransitionEnd = 0.18f,
                        RootSocketAO = 1.0f,
                        EnableBareSkinMask = true,
                        BareSkinFacingOS = Vector3.forward, // Local +Z when root has Y=180; auto-configurable
                        BareSkinChromaMin = -0.14f,
                        BareSkinChromaMax = 0.01f,
                        BareSkinFacingMin = -0.05f,
                        BareSkinFacingMax = 0.35f,
                        BareSkinSmoothPasses = 6,
                        BareSkinCutoff = 0.30f,
                        EnableBackFaceAntiClip = false,
                        FrontFacingOS = Vector3.forward,
                        BackFaceLengthScale = 1.0f,
                    };

                case ToonFurBakePreset.PlushTuft:
                    return new ToonFurMeshBakeOptions
                    {
                        Preset = ToonFurBakePreset.PlushTuft,
                        WeldPrecision = 4000.0f,
                        DropSmallSpikeComponents = false,
                        MaxSpikeTriangles = 0,
                        TaubinSmoothingPasses = 3,
                        TaubinLambda = 0.40f,
                        TaubinMu = -0.42f,
                        TaubinPinRootBandMeters = 0.0f,
                        NormalSmoothPasses = 2,
                        BakeUv7SmoothNormals = true,
                        ValidateUv4Untouched = true,
                        RootSeedDirectionOS = Vector3.down,
                        RootSeedBandMeters = 0.01f,
                        SpineNodeCount = 24,
                        SpineSmoothPasses = 4,
                        StabilizeTipPole = false,
                        TuftGrowthBiasOS = new Vector3(0.50f, 0.85f, 0.15f),
                        MirrorAxisBySideX = true,
                        RootLengthScale = 0.15f,
                        MidLengthScale = 1.0f,
                        PlumeLengthBoost = 0.0f,
                        TipLengthScale = 1.0f,
                        RootTransitionEnd = 0.38f,
                        RootSocketAO = 1.0f,
                        EnableBareSkinMask = false,
                        BareSkinFacingOS = Vector3.forward,
                        BareSkinChromaMin = -0.14f,
                        BareSkinChromaMax = 0.01f,
                        BareSkinFacingMin = -0.05f,
                        BareSkinFacingMax = 0.35f,
                        BareSkinSmoothPasses = 4,
                        BareSkinCutoff = 0.30f,
                        EnableBackFaceAntiClip = true,
                        FrontFacingOS = Vector3.forward,
                        BackFaceLengthScale = 0.18f,
                    };

                case ToonFurBakePreset.TailSpine:
                default:
                    return new ToonFurMeshBakeOptions
                    {
                        Preset = ToonFurBakePreset.TailSpine,
                        WeldPrecision = 2000.0f,
                        DropSmallSpikeComponents = true,
                        MaxSpikeTriangles = 300,
                        TaubinSmoothingPasses = 4,
                        TaubinLambda = 0.45f,
                        TaubinMu = -0.47f,
                        TaubinPinRootBandMeters = 0.06f,
                        NormalSmoothPasses = 2,
                        BakeUv7SmoothNormals = true,
                        ValidateUv4Untouched = true,
                        RootSeedDirectionOS = Vector3.up,
                        RootSeedBandMeters = 0.020f,
                        SpineNodeCount = 64,
                        SpineSmoothPasses = 8,
                        StabilizeTipPole = true,
                        TuftGrowthBiasOS = new Vector3(0.0f, 1.0f, 0.0f),
                        MirrorAxisBySideX = false,
                        RootLengthScale = 0.18f,
                        MidLengthScale = 0.88f,
                        PlumeLengthBoost = 0.44f,
                        TipLengthScale = 0.86f,
                        RootTransitionEnd = 0.14f,
                        RootSocketAO = 0.80f,
                        EnableBareSkinMask = false,
                        BareSkinFacingOS = Vector3.forward,
                        BareSkinChromaMin = -0.14f,
                        BareSkinChromaMax = 0.01f,
                        BareSkinFacingMin = -0.05f,
                        BareSkinFacingMax = 0.35f,
                        BareSkinSmoothPasses = 6,
                        BareSkinCutoff = 0.30f,
                        EnableBackFaceAntiClip = false,
                        FrontFacingOS = Vector3.forward,
                        BackFaceLengthScale = 1.0f,
                    };
            }
        }
    }

    [Serializable]
    public struct ToonFurMeshBakeReport
    {
        public bool Success;
        public ToonFurBakePreset Preset;
        public int SourceVertexCount;
        public int SourceTriangleCount;
        public int OutputVertexCount;
        public int OutputTriangleCount;
        public int ProcessedComponentCount;
        public int DroppedSpikeComponentCount;
        public int DroppedSpikeTriangleCount;
        public int SeamCloneCount;
        public int UnwrappedSeamTriangleCount;
        public int BareSkinVertexCount;
        public float MeasuredArcLength;
        public float MeasuredMeanCircumference;
        public float MeasuredAspectRatio;
        public Vector2 RecommendedStrandTiling;
        public bool Uv7Baked;
        public bool Uv4Preserved;
        public string Diagnostic;
    }

    /// <summary>
    /// Pure C# mesh preprocessing baker for <c>VividRP/Material/Toon/ToonFur</c> and <see cref="VividFurShellRenderer"/>.
    /// Produces 360-degree seamless cylindrical <c>UV1</c> (with seam-crossing triangle unwrapping),
    /// object-space root-to-tip combed flow in <c>UV2</c>, fur length / spine progress / bare-skin masks in <c>COLOR</c>,
    /// welded smooth extrusion normals + <c>UV7</c>, while preserving <c>UV0</c> and leaving <c>UV4</c> untouched.
    /// </summary>
    public static class ToonFurMeshBaker
    {
        public const int FurUvChannel = 1;
        public const int CombFlowUvChannel = 2;
        public const int ReservedMotionVectorUvChannel = 4;

        private readonly struct QuantizedPosKey : IEquatable<QuantizedPosKey>
        {
            public readonly long X;
            public readonly long Y;
            public readonly long Z;

            public QuantizedPosKey(Vector3 v, double scale)
            {
                X = (long)Math.Round(v.x * scale);
                Y = (long)Math.Round(v.y * scale);
                Z = (long)Math.Round(v.z * scale);
            }

            public bool Equals(QuantizedPosKey other) => X == other.X && Y == other.Y && Z == other.Z;
            public override bool Equals(object obj) => obj is QuantizedPosKey other && Equals(other);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = X.GetHashCode();
                    h = (h * 397) ^ Y.GetHashCode();
                    h = (h * 397) ^ Z.GetHashCode();
                    return h;
                }
            }
        }

        private static readonly int s_StrandTilingId = Shader.PropertyToID("_StrandTiling");
        private static readonly int s_FurUseUv1Id = Shader.PropertyToID("_FurUseUV1");
        private static readonly int s_CylindricalWrapUId = Shader.PropertyToID("_CylindricalWrapU");
        private static readonly int s_UseUv2CombFlowId = Shader.PropertyToID("_UseUv2CombFlow");
        private static readonly int s_UseUv7SmoothNormalId = Shader.PropertyToID("_UseUv7SmoothNormal");

        /// <summary>
        /// Bakes a non-destructive clone of <paramref name="sourceMesh"/> ready for <c>ToonFur</c> shell instancing.
        /// </summary>
        public static Mesh Bake(
            Mesh sourceMesh,
            Texture2D optionalAlbedoMap,
            in ToonFurMeshBakeOptions options,
            out ToonFurMeshBakeReport report)
        {
            report = new ToonFurMeshBakeReport { Preset = options.Preset };
            if (sourceMesh == null)
            {
                report.Diagnostic = "Source mesh is null.";
                return null;
            }

            Vector3[] srcVerts = sourceMesh.vertices;
            int srcVCount = srcVerts != null ? srcVerts.Length : 0;
            int[] srcTris = sourceMesh.triangles;
            if (srcVCount == 0 || srcTris == null || srcTris.Length < 3)
            {
                report.Diagnostic = $"Mesh '{sourceMesh.name}' has no valid vertices or triangles.";
                return null;
            }

            report.SourceVertexCount = srcVCount;
            report.SourceTriangleCount = srcTris.Length / 3;

            Vector2[] srcUv0 = sourceMesh.uv;
            bool hasUv0 = srcUv0 != null && srcUv0.Length == srcVCount;

            List<Vector4> srcUv4 = null;
            if (options.ValidateUv4Untouched)
            {
                srcUv4 = new List<Vector4>();
                sourceMesh.GetUVs(ReservedMotionVectorUvChannel, srcUv4);
            }

            // Optional albedo read (non-destructive GPU blit when texture is non-readable)
            Color32[] albPix = null;
            int albW = 0, albH = 0;
            if (options.EnableBareSkinMask && optionalAlbedoMap != null && hasUv0)
                albPix = ReadTexturePixelsReadable(optionalAlbedoMap, out albW, out albH);

            double weldPrec = Math.Max(options.WeldPrecision, 100.0f);

            // 1. Identify 3D welded connected components
            int[] compParent = new int[srcVCount];
            for (int i = 0; i < srcVCount; i++) compParent[i] = i;

            int FindComp(int x)
            {
                while (compParent[x] != x)
                {
                    compParent[x] = compParent[compParent[x]];
                    x = compParent[x];
                }
                return x;
            }

            void UnionComp(int a, int b)
            {
                a = FindComp(a);
                b = FindComp(b);
                if (a != b) compParent[a] = b;
            }

            var globalPosMap = new Dictionary<QuantizedPosKey, int>(srcVCount);
            for (int i = 0; i < srcVCount; i++)
            {
                var k = new QuantizedPosKey(srcVerts[i], weldPrec);
                if (globalPosMap.TryGetValue(k, out int prev)) UnionComp(i, prev);
                else globalPosMap[k] = i;
            }
            for (int t = 0; t + 2 < srcTris.Length; t += 3)
            {
                UnionComp(srcTris[t], srcTris[t + 1]);
                UnionComp(srcTris[t + 1], srcTris[t + 2]);
            }

            var compTriCounts = new Dictionary<int, int>();
            for (int t = 0; t + 2 < srcTris.Length; t += 3)
            {
                int r = FindComp(srcTris[t]);
                compTriCounts[r] = compTriCounts.TryGetValue(r, out int c) ? c + 1 : 1;
            }

            var sortedComps = new List<(int root, int tris)>(compTriCounts.Count);
            foreach (var kv in compTriCounts)
                sortedComps.Add((kv.Key, kv.Value));
            sortedComps.Sort((a, b) => b.tris.CompareTo(a.tris));

            var targetCompRoots = new List<int>(sortedComps.Count);
            int droppedSpikeComps = 0;
            int droppedSpikeTris = 0;

            for (int ci = 0; ci < sortedComps.Count; ci++)
            {
                int r = sortedComps[ci].root;
                int tCount = sortedComps[ci].tris;
                // Keep the largest component always; optionally drop smaller rigid spike clusters (e.g. sculpted tail spikes)
                if (ci > 0 && options.DropSmallSpikeComponents && options.MaxSpikeTriangles > 0 && tCount <= options.MaxSpikeTriangles)
                {
                    droppedSpikeComps++;
                    droppedSpikeTris += tCount;
                    continue;
                }
                targetCompRoots.Add(r);
            }

            // 2. Process each retained component into unified output buffers
            var finalV = new List<Vector3>(srcVCount + 256);
            var finalN = new List<Vector3>(srcVCount + 256);
            var finalU0 = new List<Vector2>(srcVCount + 256);
            var finalU1 = new List<Vector2>(srcVCount + 256);
            var finalU2 = new List<Vector3>(srcVCount + 256);
            var finalCol = new List<Color>(srcVCount + 256);
            var finalTris = new List<int>(srcTris.Length);

            int totalSeamClones = 0;
            int totalUnwrappedTris = 0;
            int totalBareSkinVerts = 0;
            double weightedArcLength = 0.0;
            double weightedCircum = 0.0;
            int totalProcessedVerts = 0;

            foreach (int compRoot in targetCompRoots)
            {
                ProcessComponent(
                    compRoot,
                    FindComp,
                    srcVerts,
                    srcUv0,
                    hasUv0,
                    srcTris,
                    albPix,
                    albW,
                    albH,
                    weldPrec,
                    in options,
                    finalV,
                    finalN,
                    finalU0,
                    finalU1,
                    finalU2,
                    finalCol,
                    finalTris,
                    out int compSeamClones,
                    out int compUnwrappedTris,
                    out int compBareSkinVerts,
                    out float compArcLen,
                    out float compCircum,
                    out int compUniqueVerts);

                totalSeamClones += compSeamClones;
                totalUnwrappedTris += compUnwrappedTris;
                totalBareSkinVerts += compBareSkinVerts;
                weightedArcLength += compArcLen * compUniqueVerts;
                weightedCircum += compCircum * compUniqueVerts;
                totalProcessedVerts += compUniqueVerts;
            }

            if (finalV.Count == 0 || finalTris.Count < 3)
            {
                report.Diagnostic = $"No output geometry remained after processing '{sourceMesh.name}'.";
                return null;
            }

            var outMesh = new Mesh
            {
                name = $"{sourceMesh.name}_FurUV1_UV7",
                indexFormat = finalV.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            outMesh.SetVertices(finalV);
            outMesh.SetNormals(finalN);
            outMesh.SetUVs(0, finalU0);
            outMesh.SetUVs(FurUvChannel, finalU1);
            outMesh.SetUVs(CombFlowUvChannel, finalU2);
            outMesh.SetColors(finalCol);
            outMesh.SetTriangles(finalTris, 0);
            outMesh.RecalculateBounds();
            outMesh.RecalculateTangents();

            bool uv7Ok = false;
            string uv7Diag = string.Empty;
            if (options.BakeUv7SmoothNormals)
            {
                var uv7Opts = ToonSmoothNormalBakeOptions.Default;
                uv7Opts.ValidateUv4Untouched = options.ValidateUv4Untouched;
                uv7Ok = ToonSmoothNormalBaker.BakeToUv7(outMesh, in uv7Opts, out uv7Diag);
            }

            // Confirm UV4 stays empty/untouched (reserved for VividRP SkinnedMeshRenderer MotionVectors)
            var outUv4 = new List<Vector4>();
            outMesh.GetUVs(ReservedMotionVectorUvChannel, outUv4);
            bool uv4Preserved = outUv4.Count == 0;

            float meanArc = totalProcessedVerts > 0 ? (float)(weightedArcLength / totalProcessedVerts) : 0.0f;
            float meanCircum = totalProcessedVerts > 0 ? (float)(weightedCircum / totalProcessedVerts) : 0.0f;
            float aspect = meanCircum > 1e-4f ? meanArc / meanCircum : 1.0f;

            // Integer U wrap tiling matched to physical aspect ratio (L / C) for isotropic fur strands
            float recU = options.Preset == ToonFurBakePreset.EarPinna ? 3.0f : 2.0f;
            float recV = Mathf.Max(1.0f, Mathf.Round(recU * aspect * 2.0f) * 0.5f);

            report = new ToonFurMeshBakeReport
            {
                Success = true,
                Preset = options.Preset,
                SourceVertexCount = srcVCount,
                SourceTriangleCount = srcTris.Length / 3,
                OutputVertexCount = finalV.Count,
                OutputTriangleCount = finalTris.Count / 3,
                ProcessedComponentCount = targetCompRoots.Count,
                DroppedSpikeComponentCount = droppedSpikeComps,
                DroppedSpikeTriangleCount = droppedSpikeTris,
                SeamCloneCount = totalSeamClones,
                UnwrappedSeamTriangleCount = totalUnwrappedTris,
                BareSkinVertexCount = totalBareSkinVerts,
                MeasuredArcLength = meanArc,
                MeasuredMeanCircumference = meanCircum,
                MeasuredAspectRatio = aspect,
                RecommendedStrandTiling = new Vector2(recU, recV),
                Uv7Baked = uv7Ok,
                Uv4Preserved = uv4Preserved,
                Diagnostic =
                    $"Baked '{outMesh.name}' ({options.Preset}): {finalV.Count} verts / {finalTris.Count / 3} tris " +
                    $"(comps={targetCompRoots.Count}, droppedSpikes={droppedSpikeComps}, seamClones={totalSeamClones}, " +
                    $"bareSkin={totalBareSkinVerts}), L/C={aspect:F2} -> _StrandTiling=({recU:F1}, {recV:F1}), UV7={uv7Ok}, UV4Clean={uv4Preserved}.",
            };

            return outMesh;
        }

        /// <summary>
        /// Saves a baked fur mesh inside <c>Assets/</c> as a Unity <c>.asset</c> file, updating in place
        /// if an asset already exists at <paramref name="assetPath"/> so existing scene references stay intact.
        /// </summary>
        public static Mesh SaveMeshAsset(Mesh bakedMesh, string assetPath, out string diagnostic)
        {
            diagnostic = string.Empty;
            if (bakedMesh == null)
            {
                diagnostic = "Baked mesh is null.";
                return null;
            }

            if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
            {
                diagnostic = $"Output mesh path must be inside Assets/: '{assetPath}'.";
                return null;
            }

            if (!assetPath.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
                assetPath += ".asset";

            string fullPath = Path.GetFullPath(assetPath);
            string dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (existing != null)
            {
                EditorUtility.CopySerialized(bakedMesh, existing);
                existing.name = Path.GetFileNameWithoutExtension(assetPath);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssets();
                UnityEngine.Object.DestroyImmediate(bakedMesh);
                diagnostic = $"Updated existing fur mesh asset '{assetPath}'.";
                return existing;
            }

            bakedMesh.name = Path.GetFileNameWithoutExtension(assetPath);
            AssetDatabase.CreateAsset(bakedMesh, assetPath);
            AssetDatabase.SaveAssets();
            diagnostic = $"Created new fur mesh asset '{assetPath}'.";
            return AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
        }

        /// <summary>
        /// Wires a baked fur mesh and <c>ToonFur</c> material onto a scene GameObject with <see cref="VividFurShellRenderer"/>,
        /// optionally synchronizing <c>_StrandTiling</c> and UV1/UV2/UV7 toggles on the material.
        /// </summary>
        public static bool ApplyToSceneObject(
            GameObject targetObject,
            Mesh bakedMesh,
            Material furMaterial,
            in ToonFurMeshBakeReport report,
            int shellCount,
            bool syncMaterialParameters,
            out string diagnostic)
        {
            if (targetObject == null)
            {
                diagnostic = "Target GameObject is null.";
                return false;
            }

            if (bakedMesh == null)
            {
                diagnostic = "Baked mesh is null.";
                return false;
            }

            Undo.RecordObject(targetObject, "Mount VividFurShellRenderer");
            if (!targetObject.TryGetComponent(out MeshFilter mf))
                mf = Undo.AddComponent<MeshFilter>(targetObject);
            if (!targetObject.TryGetComponent(out MeshRenderer mr))
                mr = Undo.AddComponent<MeshRenderer>(targetObject);
            if (!targetObject.TryGetComponent(out VividFurShellRenderer shellRenderer))
                shellRenderer = Undo.AddComponent<VividFurShellRenderer>(targetObject);

            Undo.RecordObject(mf, "Assign Baked Fur Mesh");
            Undo.RecordObject(mr, "Disable Sibling MeshRenderer");
            Undo.RecordObject(shellRenderer, "Configure VividFurShellRenderer");

            mf.sharedMesh = bakedMesh;
            if (furMaterial != null)
                mr.sharedMaterial = furMaterial;
            mr.enabled = false;

            shellRenderer.Mesh = bakedMesh;
            shellRenderer.SubMeshIndex = 0;
            if (furMaterial != null)
                shellRenderer.Material = furMaterial;
            shellRenderer.DisableSiblingMeshRenderer = true;
            shellRenderer.ShellCount = Mathf.Clamp(shellCount, VividFurShellRenderer.MinShellCount, VividFurShellRenderer.MaxShellCount);
            shellRenderer.HeightDistributionPower = 0.85f;
            shellRenderer.OutsideInOrder = true;
            shellRenderer.EnableDistanceLod = true;
            shellRenderer.SparseShadowShells = true;
            shellRenderer.ShadowShellCount = report.Preset == ToonFurBakePreset.TailSpine ? 2 : 1;
            shellRenderer.ShadowMaxHeight = report.Preset == ToonFurBakePreset.TailSpine ? 0.35f : 0.0f;
            shellRenderer.MotionVectorMode = MotionVectorGenerationMode.Object;

            if (syncMaterialParameters && furMaterial != null)
            {
                Undo.RecordObject(furMaterial, "Sync ToonFur Material Parameters");
                furMaterial.enableInstancing = true;
                if (furMaterial.HasProperty(s_FurUseUv1Id))
                    furMaterial.SetFloat(s_FurUseUv1Id, 1.0f);
                if (furMaterial.HasProperty(s_CylindricalWrapUId))
                    furMaterial.SetFloat(s_CylindricalWrapUId, 1.0f);
                if (furMaterial.HasProperty(s_UseUv2CombFlowId))
                    furMaterial.SetFloat(s_UseUv2CombFlowId, 1.0f);
                if (furMaterial.HasProperty(s_UseUv7SmoothNormalId))
                    furMaterial.SetFloat(s_UseUv7SmoothNormalId, report.Uv7Baked ? 1.0f : 0.0f);
                if (furMaterial.HasProperty(s_StrandTilingId))
                    furMaterial.SetVector(s_StrandTilingId, new Vector4(report.RecommendedStrandTiling.x, report.RecommendedStrandTiling.y, 0.0f, 0.0f));
                EditorUtility.SetDirty(furMaterial);
            }

            EditorUtility.SetDirty(shellRenderer);
            diagnostic = $"Mounted '{bakedMesh.name}' on '{targetObject.name}' with VividFurShellRenderer ({shellRenderer.ShellCount} shells).";
            return true;
        }

        private static void ProcessComponent(
            int compRoot,
            Func<int, int> findComp,
            Vector3[] srcVerts,
            Vector2[] srcUv0,
            bool hasUv0,
            int[] srcTris,
            Color32[] albPix,
            int albW,
            int albH,
            double weldPrec,
            in ToonFurMeshBakeOptions options,
            List<Vector3> finalV,
            List<Vector3> finalN,
            List<Vector2> finalU0,
            List<Vector2> finalU1,
            List<Vector3> finalU2,
            List<Color> finalCol,
            List<int> finalTris,
            out int seamCloneCount,
            out int unwrappedTriCount,
            out int bareSkinCount,
            out float arcLength,
            out float meanCircumference,
            out int uniqueVertCount)
        {
            var oldToLocal = new Dictionary<int, int>();
            var vPos = new List<Vector3>();
            var vUv0 = new List<Vector2>();
            var rawTris = new List<int>();

            int AddVert(int oi)
            {
                if (oldToLocal.TryGetValue(oi, out int ni)) return ni;
                ni = vPos.Count;
                oldToLocal[oi] = ni;
                vPos.Add(srcVerts[oi]);
                vUv0.Add(hasUv0 ? srcUv0[oi] : Vector2.zero);
                return ni;
            }

            for (int t = 0; t + 2 < srcTris.Length; t += 3)
            {
                if (findComp(srcTris[t]) != compRoot) continue;
                rawTris.Add(AddVert(srcTris[t]));
                rawTris.Add(AddVert(srcTris[t + 1]));
                rawTris.Add(AddVert(srcTris[t + 2]));
            }

            int vc = vPos.Count;
            var wMap = new Dictionary<QuantizedPosKey, int>(vc);
            var vToW = new int[vc];
            var wPos = new List<Vector3>(vc);
            var wAlb = new List<Color>(vc);
            var wAlbCnt = new List<int>(vc);

            for (int i = 0; i < vc; i++)
            {
                var k = new QuantizedPosKey(vPos[i], weldPrec);
                Color col = SampleAlbedo(albPix, albW, albH, vUv0[i]);
                if (!wMap.TryGetValue(k, out int wi))
                {
                    wi = wPos.Count;
                    wMap[k] = wi;
                    wPos.Add(vPos[i]);
                    wAlb.Add(col);
                    wAlbCnt.Add(1);
                }
                else
                {
                    wAlb[wi] += col;
                    wAlbCnt[wi]++;
                }
                vToW[i] = wi;
            }

            int uc = wPos.Count;
            uniqueVertCount = uc;
            for (int u = 0; u < uc; u++)
                wAlb[u] /= Mathf.Max(1, wAlbCnt[u]);

            // Build unique welded adjacency graph
            var adjSet = new HashSet<int>[uc];
            for (int u = 0; u < uc; u++) adjSet[u] = new HashSet<int>();
            for (int t = 0; t + 2 < rawTris.Count; t += 3)
            {
                int a = vToW[rawTris[t]], b = vToW[rawTris[t + 1]], c = vToW[rawTris[t + 2]];
                if (a != b) { adjSet[a].Add(b); adjSet[b].Add(a); }
                if (b != c) { adjSet[b].Add(c); adjSet[c].Add(b); }
                if (c != a) { adjSet[c].Add(a); adjSet[a].Add(c); }
            }
            var adj = new List<int>[uc];
            for (int u = 0; u < uc; u++) adj[u] = new List<int>(adjSet[u]);

            Vector3 rootSeedDir = options.RootSeedDirectionOS.sqrMagnitude > 1e-6f
                ? options.RootSeedDirectionOS.normalized
                : Vector3.up;

            // Optional Taubin volume-preserving base-surface smoothing (pins root attachment band when configured)
            if (options.TaubinSmoothingPasses > 0)
            {
                float maxRootProj = float.MinValue;
                for (int u = 0; u < uc; u++)
                {
                    float p = Vector3.Dot(wPos[u], rootSeedDir);
                    if (p > maxRootProj) maxRootProj = p;
                }
                float pinCutoff = options.TaubinPinRootBandMeters > 1e-5f
                    ? (maxRootProj - options.TaubinPinRootBandMeters)
                    : float.MaxValue;

                var nextPos = new Vector3[uc];
                void TaubinStep(float lambda)
                {
                    for (int u = 0; u < uc; u++)
                    {
                        if (Vector3.Dot(wPos[u], rootSeedDir) >= pinCutoff || adj[u].Count == 0)
                        {
                            nextPos[u] = wPos[u];
                            continue;
                        }
                        Vector3 avg = Vector3.zero;
                        List<int> nb = adj[u];
                        for (int j = 0; j < nb.Count; j++) avg += wPos[nb[j]];
                        avg /= nb.Count;
                        nextPos[u] = wPos[u] + lambda * (avg - wPos[u]);
                    }
                    for (int u = 0; u < uc; u++) wPos[u] = nextPos[u];
                }

                for (int p = 0; p < options.TaubinSmoothingPasses; p++)
                {
                    TaubinStep(options.TaubinLambda);
                    TaubinStep(options.TaubinMu);
                }

                for (int i = 0; i < vc; i++)
                    vPos[i] = wPos[vToW[i]];
            }

            // Welded area-weighted smooth normals + optional normal smoothing passes
            var smoothN = new Vector3[uc];
            for (int t = 0; t + 2 < rawTris.Count; t += 3)
            {
                int a = vToW[rawTris[t]], b = vToW[rawTris[t + 1]], c = vToW[rawTris[t + 2]];
                Vector3 fn = Vector3.Cross(wPos[b] - wPos[a], wPos[c] - wPos[a]);
                smoothN[a] += fn; smoothN[b] += fn; smoothN[c] += fn;
            }
            for (int u = 0; u < uc; u++)
                smoothN[u] = smoothN[u].sqrMagnitude > 1e-12f ? smoothN[u].normalized : Vector3.up;

            for (int p = 0; p < options.NormalSmoothPasses; p++)
            {
                var nextN = new Vector3[uc];
                for (int u = 0; u < uc; u++)
                {
                    Vector3 acc = smoothN[u] * 2.0f;
                    List<int> nb = adj[u];
                    for (int j = 0; j < nb.Count; j++) acc += smoothN[nb[j]];
                    nextN[u] = acc.sqrMagnitude > 1e-12f ? acc.normalized : smoothN[u];
                }
                smoothN = nextN;
            }

            var wUv1 = new Vector2[uc];
            var wComb = new Vector3[uc];
            var wCol = new Color[uc];
            bareSkinCount = 0;

            if (options.Preset == ToonFurBakePreset.TailSpine)
            {
                ComputeTailGeodesicUvAndFlow(
                    wPos, smoothN, adj, rootSeedDir, in options,
                    wUv1, wComb, wCol, out arcLength, out meanCircumference);
            }
            else
            {
                ComputeAxisConicalUvAndFlow(
                    wPos, smoothN, wAlb, adj, albPix != null, in options,
                    wUv1, wComb, wCol, out arcLength, out meanCircumference, out bareSkinCount);
            }

            // Append vertices & unwrap seam-crossing triangles (clone vertex with u + 1.0)
            int baseVertOffset = finalV.Count;
            for (int i = 0; i < vc; i++)
            {
                int w = vToW[i];
                finalV.Add(vPos[i]);
                finalN.Add(smoothN[w]);
                finalU0.Add(vUv0[i]);
                finalU1.Add(wUv1[w]);
                finalU2.Add(wComb[w]);
                finalCol.Add(wCol[w]);
            }

            var seamClone = new Dictionary<int, int>();
            int GetWrappedClone(int vi)
            {
                if (seamClone.TryGetValue(vi, out int ci)) return ci;
                ci = finalV.Count;
                seamClone[vi] = ci;
                finalV.Add(finalV[vi]);
                finalN.Add(finalN[vi]);
                finalU0.Add(finalU0[vi]);
                Vector2 u1 = finalU1[vi];
                finalU1.Add(new Vector2(u1.x + 1.0f, u1.y));
                finalU2.Add(finalU2[vi]);
                finalCol.Add(finalCol[vi]);
                return ci;
            }

            unwrappedTriCount = 0;
            for (int t = 0; t + 2 < rawTris.Count; t += 3)
            {
                int i0 = baseVertOffset + rawTris[t];
                int i1 = baseVertOffset + rawTris[t + 1];
                int i2 = baseVertOffset + rawTris[t + 2];
                float u0 = finalU1[i0].x, u1 = finalU1[i1].x, u2 = finalU1[i2].x;

                // Exact largest-gap circular unwrap: minimizes UV1.x span across the 0/1 seam for every triangle
                float a = u0, b = u1, c = u2;
                if (a > b) (a, b) = (b, a);
                if (b > c) (b, c) = (c, b);
                if (a > b) (a, b) = (b, a);

                float gapAB = b - a;
                float gapBC = c - b;
                float gapWrap = (a + 1.0f) - c;

                if (gapAB > gapWrap && gapAB >= gapBC)
                {
                    // Largest gap is (a..b): wrap vertices <= a by +1.0
                    unwrappedTriCount++;
                    float cut = a + 1e-5f;
                    if (u0 <= cut) i0 = GetWrappedClone(i0);
                    if (u1 <= cut) i1 = GetWrappedClone(i1);
                    if (u2 <= cut) i2 = GetWrappedClone(i2);
                }
                else if (gapBC > gapWrap && gapBC > gapAB)
                {
                    // Largest gap is (b..c): wrap vertices <= b by +1.0
                    unwrappedTriCount++;
                    float cut = b + 1e-5f;
                    if (u0 <= cut) i0 = GetWrappedClone(i0);
                    if (u1 <= cut) i1 = GetWrappedClone(i1);
                    if (u2 <= cut) i2 = GetWrappedClone(i2);
                }
                finalTris.Add(i0);
                finalTris.Add(i1);
                finalTris.Add(i2);
            }

            seamCloneCount = seamClone.Count;
        }

        private static void ComputeTailGeodesicUvAndFlow(
            List<Vector3> wPos,
            Vector3[] smoothN,
            List<int>[] adj,
            Vector3 rootSeedDir,
            in ToonFurMeshBakeOptions options,
            Vector2[] outUv1,
            Vector3[] outComb,
            Color[] outCol,
            out float arcLength,
            out float meanCircumference)
        {
            int uc = wPos.Count;
            float maxProj = float.MinValue;
            for (int u = 0; u < uc; u++)
            {
                float p = Vector3.Dot(wPos[u], rootSeedDir);
                if (p > maxProj) maxProj = p;
            }

            // Dijkstra shortest geodesic path from root ring
            var geoDist = new float[uc];
            for (int u = 0; u < uc; u++) geoDist[u] = float.MaxValue;

            var heapNode = new List<int>(uc * 2);
            var heapDist = new List<float>(uc * 2);

            void HeapPush(int node, float d)
            {
                heapNode.Add(node);
                heapDist.Add(d);
                int i = heapNode.Count - 1;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (heapDist[p] <= heapDist[i]) break;
                    (heapNode[p], heapNode[i]) = (heapNode[i], heapNode[p]);
                    (heapDist[p], heapDist[i]) = (heapDist[i], heapDist[p]);
                    i = p;
                }
            }

            (int node, float d) HeapPop()
            {
                int rn = heapNode[0];
                float rd = heapDist[0];
                int last = heapNode.Count - 1;
                heapNode[0] = heapNode[last];
                heapDist[0] = heapDist[last];
                heapNode.RemoveAt(last);
                heapDist.RemoveAt(last);
                int i = 0, cnt = heapNode.Count;
                while (true)
                {
                    int l = (i << 1) + 1, r = l + 1, s = i;
                    if (l < cnt && heapDist[l] < heapDist[s]) s = l;
                    if (r < cnt && heapDist[r] < heapDist[s]) s = r;
                    if (s == i) break;
                    (heapNode[i], heapNode[s]) = (heapNode[s], heapNode[i]);
                    (heapDist[i], heapDist[s]) = (heapDist[s], heapDist[i]);
                    i = s;
                }
                return (rn, rd);
            }

            float seedCutoff = maxProj - Mathf.Max(options.RootSeedBandMeters, 1e-4f);
            for (int u = 0; u < uc; u++)
            {
                if (Vector3.Dot(wPos[u], rootSeedDir) >= seedCutoff)
                {
                    geoDist[u] = 0.0f;
                    HeapPush(u, 0.0f);
                }
            }

            while (heapNode.Count > 0)
            {
                var (cur, d) = HeapPop();
                if (d > geoDist[cur] + 1e-6f) continue;
                List<int> nb = adj[cur];
                Vector3 curP = wPos[cur];
                for (int j = 0; j < nb.Count; j++)
                {
                    int nx = nb[j];
                    float nd = d + (wPos[nx] - curP).magnitude;
                    if (nd < geoDist[nx])
                    {
                        geoDist[nx] = nd;
                        HeapPush(nx, nd);
                    }
                }
            }

            float maxGeo = 1e-4f;
            for (int u = 0; u < uc; u++)
                if (geoDist[u] < 1e9f && geoDist[u] > maxGeo) maxGeo = geoDist[u];
            arcLength = maxGeo;

            var sParam = new float[uc];
            for (int u = 0; u < uc; u++)
                sParam[u] = geoDist[u] < 1e9f ? Mathf.Clamp01(geoDist[u] / maxGeo) : 0.0f;

            // Fit K-node smooth 3D centerline spine C[k]
            int K = Mathf.Clamp(options.SpineNodeCount, 8, 128);
            var spineC = new Vector3[K];
            var spineW = new float[K];
            for (int u = 0; u < uc; u++)
            {
                float fk = sParam[u] * (K - 1);
                int k0 = Mathf.Clamp(Mathf.FloorToInt(fk), 0, K - 1);
                int k1 = Mathf.Min(k0 + 1, K - 1);
                float frac = fk - k0;
                spineC[k0] += wPos[u] * (1.0f - frac); spineW[k0] += (1.0f - frac);
                spineC[k1] += wPos[u] * frac;          spineW[k1] += frac;
            }
            for (int k = 0; k < K; k++)
                if (spineW[k] > 1e-5f) spineC[k] /= spineW[k];

            // Exact linear interpolation across arbitrary-length runs of empty bins (supports coarse low-poly game meshes!)
            int prevValid = -1;
            for (int k = 0; k < K; k++)
            {
                if (spineW[k] > 1e-5f)
                {
                    if (prevValid < 0)
                    {
                        for (int f = 0; f < k; f++) spineC[f] = spineC[k];
                    }
                    else if (k > prevValid + 1)
                    {
                        for (int f = prevValid + 1; f < k; f++)
                        {
                            float alpha = (float)(f - prevValid) / (k - prevValid);
                            spineC[f] = Vector3.Lerp(spineC[prevValid], spineC[k], alpha);
                        }
                    }
                    prevValid = k;
                }
            }
            if (prevValid >= 0)
            {
                for (int f = prevValid + 1; f < K; f++) spineC[f] = spineC[prevValid];
            }

            for (int pass = 0; pass < options.SpineSmoothPasses; pass++)
            {
                var tmp = (Vector3[])spineC.Clone();
                for (int k = 1; k < K - 1; k++)
                    tmp[k] = 0.25f * spineC[k - 1] + 0.50f * spineC[k] + 0.25f * spineC[k + 1];
                spineC = tmp;
            }

            // Extrapolate extreme tip smoothly to prevent cylindrical pole twist at s -> 1
            if (options.StabilizeTipPole && K >= 8)
            {
                Vector3 tipDir = (spineC[K - 4] - spineC[K - 7]);
                if (tipDir.sqrMagnitude > 1e-10f)
                {
                    tipDir.Normalize();
                    float tipStep = (spineC[K - 4] - spineC[K - 5]).magnitude;
                    for (int k = K - 3; k < K; k++)
                        spineC[k] = spineC[K - 4] + tipDir * (tipStep * (k - (K - 4)) * 0.85f);
                }
            }

            // Parallel-transport (Bishop) rotation-minimizing frame (T, N, B)
            var spineT = new Vector3[K];
            var spineN = new Vector3[K];
            var spineB = new Vector3[K];
            for (int k = 0; k < K; k++)
            {
                int km = Mathf.Max(0, k - 1);
                int kp = Mathf.Min(K - 1, k + 1);
                Vector3 d = spineC[kp] - spineC[km];
                spineT[k] = d.sqrMagnitude > 1e-10f ? d.normalized : -rootSeedDir;
            }

            Vector3 initRef = Mathf.Abs(spineT[0].z) < 0.9f ? Vector3.forward : Vector3.right;
            spineN[0] = Vector3.Cross(spineT[0], initRef).normalized;
            spineB[0] = Vector3.Cross(spineT[0], spineN[0]).normalized;
            for (int k = 1; k < K; k++)
            {
                Quaternion q = Quaternion.FromToRotation(spineT[k - 1], spineT[k]);
                Vector3 nCand = q * spineN[k - 1];
                nCand -= spineT[k] * Vector3.Dot(nCand, spineT[k]);
                spineN[k] = nCand.sqrMagnitude > 1e-10f ? nCand.normalized : spineN[k - 1];
                spineB[k] = Vector3.Cross(spineT[k], spineN[k]).normalized;
            }

            double radSum = 0.0;
            float rootEnd = Mathf.Max(options.RootTransitionEnd, 0.02f);
            float peakNorm = Mathf.Max(options.MidLengthScale + Mathf.Max(options.PlumeLengthBoost, 0.0f), 1e-4f);

            for (int u = 0; u < uc; u++)
            {
                float s = sParam[u];
                float fk = s * (K - 1);
                int k0 = Mathf.Clamp(Mathf.FloorToInt(fk), 0, K - 1);
                int k1 = Mathf.Min(k0 + 1, K - 1);
                float t = fk - k0;

                Vector3 cPos = Vector3.Lerp(spineC[k0], spineC[k1], t);
                Vector3 cT = Vector3.Lerp(spineT[k0], spineT[k1], t);
                cT = cT.sqrMagnitude > 1e-10f ? cT.normalized : spineT[k0];
                Vector3 cN = Vector3.Lerp(spineN[k0], spineN[k1], t);
                cN = cN.sqrMagnitude > 1e-10f ? cN.normalized : spineN[k0];
                Vector3 cB = Vector3.Cross(cT, cN).normalized;

                Vector3 radial = wPos[u] - cPos;
                radial -= cT * Vector3.Dot(radial, cT);
                radSum += radial.magnitude;

                float theta = Mathf.Atan2(Vector3.Dot(radial, cB), Vector3.Dot(radial, cN));
                float uCyl = theta / (2.0f * Mathf.PI) + 0.5f;
                outUv1[u] = new Vector2(uCyl, s);

                Vector3 sn = smoothN[u];
                Vector3 comb = cT - sn * Vector3.Dot(cT, sn);
                outComb[u] = comb.sqrMagnitude > 1e-5f ? comb.normalized : cT;

                float rootRamp = Mathf.Lerp(options.RootLengthScale, options.MidLengthScale, Smoothstep(0.0f, rootEnd, s));
                float tipMul = Mathf.Lerp(1.0f, options.TipLengthScale, Smoothstep(0.90f, 1.0f, s));
                float plume = options.PlumeLengthBoost * Smoothstep(0.30f, 0.70f, s) * tipMul;
                float lenMask = Mathf.Clamp01((rootRamp + plume) / peakNorm);
                float rootAo = Mathf.Lerp(options.RootSocketAO, 1.0f, Smoothstep(0.0f, rootEnd, s));
                outCol[u] = new Color(lenMask, s, rootAo, 1.0f);
            }

            float meanRadius = (float)(radSum / Mathf.Max(1, uc));
            meanCircumference = 2.0f * Mathf.PI * meanRadius;
        }

        private static void ComputeAxisConicalUvAndFlow(
            List<Vector3> wPos,
            Vector3[] smoothN,
            List<Color> wAlb,
            List<int>[] adj,
            bool hasAlbedo,
            in ToonFurMeshBakeOptions options,
            Vector2[] outUv1,
            Vector3[] outComb,
            Color[] outCol,
            out float axisSpan,
            out float meanCircumference,
            out int bareSkinCount)
        {
            int uc = wPos.Count;
            Vector3 center = Vector3.zero;
            for (int u = 0; u < uc; u++) center += wPos[u];
            center /= Mathf.Max(1, uc);

            float sideSign = (options.MirrorAxisBySideX && center.x < 0.0f) ? -1.0f : 1.0f;
            Vector3 bias = new Vector3(
                options.TuftGrowthBiasOS.x * sideSign,
                options.TuftGrowthBiasOS.y,
                options.TuftGrowthBiasOS.z);
            if (bias.sqrMagnitude < 1e-6f) bias = Vector3.up;

            int tipU = 0, baseU = 0;
            float bestTip = float.MinValue, bestBase = float.MinValue;
            for (int u = 0; u < uc; u++)
            {
                float score = Vector3.Dot(wPos[u], bias);
                if (score > bestTip) { bestTip = score; tipU = u; }
                if (-score > bestBase) { bestBase = -score; baseU = u; }
            }

            Vector3 axisDir = wPos[tipU] - wPos[baseU];
            axisDir = axisDir.sqrMagnitude > 1e-8f ? axisDir.normalized : bias.normalized;

            Vector3 refUp = Mathf.Abs(axisDir.z) < 0.9f ? Vector3.forward : Vector3.right;
            Vector3 frameN = Vector3.Cross(axisDir, refUp).normalized;
            Vector3 frameB = Vector3.Cross(axisDir, frameN).normalized;

            float minProj = float.MaxValue, maxProj = float.MinValue;
            for (int u = 0; u < uc; u++)
            {
                float p = Vector3.Dot(wPos[u] - center, axisDir);
                if (p < minProj) minProj = p;
                if (p > maxProj) maxProj = p;
            }
            axisSpan = Mathf.Max(maxProj - minProj, 1e-4f);

            var sProg = new float[uc];
            var rawMask = new float[uc];
            Vector3 bareFacing = options.BareSkinFacingOS.sqrMagnitude > 1e-6f
                ? options.BareSkinFacingOS.normalized
                : Vector3.forward;
            Vector3 frontFacing = options.FrontFacingOS.sqrMagnitude > 1e-6f
                ? options.FrontFacingOS.normalized
                : Vector3.forward;

            for (int u = 0; u < uc; u++)
            {
                float s = Mathf.Clamp01((Vector3.Dot(wPos[u] - center, axisDir) - minProj) / axisSpan);
                sProg[u] = s;

                if (options.EnableBareSkinMask)
                {
                    float chroma = hasAlbedo ? (wAlb[u].r - wAlb[u].b) : -1.0f;
                    float pinkScore = hasAlbedo
                        ? Smoothstep(options.BareSkinChromaMin, options.BareSkinChromaMax, chroma)
                        : 1.0f;
                    float faceScore = Smoothstep(options.BareSkinFacingMin, options.BareSkinFacingMax, Vector3.Dot(smoothN[u], bareFacing));
                    rawMask[u] = 1.0f - (pinkScore * faceScore);
                }
                else
                {
                    float rootRamp = Mathf.Lerp(options.RootLengthScale, options.MidLengthScale, Smoothstep(0.05f, Mathf.Max(options.RootTransitionEnd, 0.1f), s));
                    float backScale = 1.0f;
                    if (options.EnableBackFaceAntiClip)
                    {
                        float frontVis = Smoothstep(-0.25f, 0.25f, Vector3.Dot(smoothN[u], frontFacing));
                        backScale = Mathf.Lerp(options.BackFaceLengthScale, 1.0f, frontVis);
                    }
                    rawMask[u] = Mathf.Clamp01(rootRamp * backScale);
                }
            }

            if (options.EnableBareSkinMask)
            {
                for (int pass = 0; pass < options.BareSkinSmoothPasses; pass++)
                {
                    var nxt = new float[uc];
                    for (int u = 0; u < uc; u++)
                    {
                        float acc = rawMask[u] * 2.0f;
                        List<int> nb = adj[u];
                        for (int j = 0; j < nb.Count; j++) acc += rawMask[nb[j]];
                        nxt[u] = acc / (2.0f + nb.Count);
                    }
                    rawMask = nxt;
                }

                float cut = Mathf.Clamp(options.BareSkinCutoff, 0.05f, 0.80f);
                float hi = Mathf.Clamp(cut + 0.46f, cut + 0.05f, 0.98f);
                float rootEnd = Mathf.Max(options.RootTransitionEnd, 0.05f);
                for (int u = 0; u < uc; u++)
                {
                    float skinGate = rawMask[u] < cut ? 0.0f : Smoothstep(cut, hi, rawMask[u]);
                    float baseTaper = Mathf.Lerp(options.RootLengthScale, options.MidLengthScale, Smoothstep(0.0f, rootEnd, sProg[u]));
                    float apexTaper = Mathf.Lerp(1.0f, options.TipLengthScale, Smoothstep(0.90f, 1.0f, sProg[u]));
                    rawMask[u] = Mathf.Clamp01(skinGate * baseTaper * apexTaper);
                }
            }

            bareSkinCount = 0;
            double radSum = 0.0;
            for (int u = 0; u < uc; u++)
            {
                float s = sProg[u];
                float proj = Vector3.Dot(wPos[u] - center, axisDir);
                Vector3 radial = (wPos[u] - center) - axisDir * proj;
                radSum += radial.magnitude;

                float theta = Mathf.Atan2(Vector3.Dot(radial, frameB), Vector3.Dot(radial, frameN));
                float uCyl = theta / (2.0f * Mathf.PI) + 0.5f;
                outUv1[u] = new Vector2(uCyl, s);

                Vector3 sn = smoothN[u];
                Vector3 comb = axisDir - sn * Vector3.Dot(axisDir, sn);
                outComb[u] = comb.sqrMagnitude > 1e-5f ? comb.normalized : axisDir;

                if (rawMask[u] <= 0.015f) bareSkinCount++;
                outCol[u] = new Color(rawMask[u], s, options.RootSocketAO, 1.0f);
            }

            float meanRadius = (float)(radSum / Mathf.Max(1, uc));
            meanCircumference = 2.0f * Mathf.PI * meanRadius;
        }

        private static Color32[] ReadTexturePixelsReadable(Texture2D source, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (source == null) return null;

            if (source.isReadable)
            {
                width = source.width;
                height = source.height;
                return source.GetPixels32();
            }

            int w = Mathf.Min(source.width, 512);
            int h = Mathf.Min(source.height, 512);
            bool isSrgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32,
                isSrgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            RenderTexture prev = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false, linear: !isSrgb);
                copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                copy.Apply(updateMipmaps: false, makeNoLongerReadable: false);
                width = w;
                height = h;
                return copy.GetPixels32();
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                if (copy != null)
                    UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        private static Color SampleAlbedo(Color32[] pixels, int w, int h, Vector2 uv)
        {
            if (pixels == null || w <= 0 || h <= 0) return Color.white;
            int x = Mathf.Clamp(Mathf.RoundToInt(uv.x * (w - 1)), 0, w - 1);
            int y = Mathf.Clamp(Mathf.RoundToInt(uv.y * (h - 1)), 0, h - 1);
            return pixels[y * w + x];
        }

        private static float Smoothstep(float e0, float e1, float x)
        {
            float denom = e1 - e0;
            if (Mathf.Abs(denom) < 1e-6f)
                return x >= e1 ? 1.0f : 0.0f;
            float t = Mathf.Clamp01((x - e0) / denom);
            return t * t * (3.0f - 2.0f * t);
        }
    }
}
