using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace VividRP.Editor.Toon
{
    /// <summary>
    /// Configuration for baking a Girls' Frontline 2 (GFL2)-compatible 4-channel Linear RGBA8 UNorm
    /// Face SDF texture for <c>VividRP/Material/Toon/ToonSkin</c>:
    ///   R = Face Shadow SDF (0 dark left -> 1 lit right, curved cheek/jaw + nose bridge ridge)
    ///   G = Left-facing Nose Bridge &amp; Lower Lip Specular SDF (1 left flank -> 0 right, 0 outside)
    ///   B = Right-facing Nose Bridge &amp; Lower Lip Specular SDF (1 right flank -> 0 left, 0 outside)
    ///   A = Face Shadow Mask (1 inside face UV footprint + pad, 0 outside)
    /// </summary>
    [Serializable]
    public struct ToonFaceSdfBakeOptions
    {
        public int Resolution;
        public bool UseUv1;
        public bool AutoDetectFaceBasis;
        public Vector3 LocalFaceForward;
        public Vector3 LocalFaceUp;
        public bool AutoDetectLandmarks;
        public Vector2 ManualNoseTipUV;
        public Vector2 ManualLowerLipUV;
        public Vector2 NoseSpecRadiusUV;
        public Vector2 LipSpecRadiusUV;
        public float NoseTeardropTaper;
        public float NoseRidgeShadowStrength;
        public float ShadowBlurSigmaAt1024;
        public int MaskPadPixelsAt1024;
        public float NoseSlitGapScale;
        public Vector2 NoseSlitHalfSizeUV;
        public float BaseShadowBlendWeight;

        // Phase 2 Omnidirectional 3D Face SDF (_FaceSDFOmniMap, 3e-NonNeg)
        public bool BakeOmniMap;
        public int OmniResolution;
        public float StylizeNormalSmoothness;
        public float UnderEyeBeautySoften;
        public float UnderNoseBeautySoften;
        public int MeridianAngleSamples;
        public int BentNormalSamples;
        public float OmniBlurSigmaAt512;
        public float OmniOverrideBlendWeight;

        public static ToonFaceSdfBakeOptions Default => new()
        {
            Resolution = 1024,
            UseUv1 = true,
            AutoDetectFaceBasis = true,
            LocalFaceForward = Vector3.forward,
            LocalFaceUp = Vector3.up,
            AutoDetectLandmarks = true,
            ManualNoseTipUV = new Vector2(0.50f, 0.49f),
            ManualLowerLipUV = new Vector2(0.50f, 0.22f),
            NoseSpecRadiusUV = new Vector2(0.068f, 0.046f),
            LipSpecRadiusUV = new Vector2(0.044f, 0.0145f),
            NoseTeardropTaper = 0.62f,
            NoseRidgeShadowStrength = 0.16f,
            ShadowBlurSigmaAt1024 = 3.2f,
            MaskPadPixelsAt1024 = 28,
            NoseSlitGapScale = 1.39f,
            NoseSlitHalfSizeUV = new Vector2(0.0029f, 0.020f),
            BaseShadowBlendWeight = 0.65f,
            BakeOmniMap = true,
            OmniResolution = 512,
            StylizeNormalSmoothness = 0.55f,
            UnderEyeBeautySoften = 0.45f,
            UnderNoseBeautySoften = 0.35f,
            MeridianAngleSamples = 49,
            BentNormalSamples = 192,
            OmniBlurSigmaAt512 = 2.0f,
            OmniOverrideBlendWeight = 0.70f,
        };
    }

    /// <summary>
    /// Auto-detected or overridden facial landmarks in the Face SDF UV space together with
    /// ready-to-apply <c>ToonSkin</c> shader parameters.
    /// </summary>
    [Serializable]
    public struct ToonFaceSdfLandmarks
    {
        public Vector2 NosePeakUV;
        public Vector2 NoseHighlightCenterUV;
        public Vector2 MouthLineUV;
        public Vector2 LowerLipCenterUV;
        public Vector4 RecommendedNoseLineCenterUV;
        public Vector3 DetectedFaceForwardOS;
        public Vector3 DetectedFaceRightOS;
        public Vector3 DetectedFaceUpOS;
        public bool UsedUv1;
        public bool UsedAlbedoForLipDetection;
        public bool SuggestedFlipHorizontal;
    }

    public sealed class ToonFaceSdfBakeResult
    {
        public int Resolution;
        public Color32[] Pixels;
        public int OmniResolution;
        public Color32[] OmniPixels;
        public ToonFaceSdfLandmarks Landmarks;
        public string Diagnostic;

        public Texture2D CreateTexture(string name = "T_FaceSDF_Preview")
        {
            var tex = new Texture2D(Resolution, Resolution, TextureFormat.RGBA32, mipChain: false, linear: true)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            tex.SetPixels32(Pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }

        public Texture2D CreateOmniTexture(string name = "T_FaceSDFOmni_Preview")
        {
            if (OmniPixels == null || OmniResolution <= 0 || OmniPixels.Length != OmniResolution * OmniResolution)
                return null;

            var tex = new Texture2D(OmniResolution, OmniResolution, TextureFormat.RGBA32, mipChain: false, linear: true)
            {
                name = name,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            tex.SetPixels32(OmniPixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            return tex;
        }
    }

    /// <summary>
    /// Pure C# baker for 4-channel GFL2-style Face SDF maps (<c>_FaceSDFMap</c>),
    /// Phase 2 <c>3e-NonNeg</c> omnidirectional 3D Face SDF maps (<c>_FaceSDFOmniMap</c>), and
    /// analytic nose-tip shadow slit alignment (<c>_NoseLineCenterUV</c>).
    /// </summary>
    public static class ToonFaceSdfBaker
    {
        public const float OmniPoleThreshold = 0.78f;

        private const string k_FaceSdfOmniKeyword = "_FACE_SDF_OMNI";

        private static readonly int s_FaceSdfMapId = Shader.PropertyToID("_FaceSDFMap");
        private static readonly int s_FaceSdfOmniMapId = Shader.PropertyToID("_FaceSDFOmniMap");
        private static readonly int s_UseFaceSdfId = Shader.PropertyToID("_UseFaceSDF");
        private static readonly int s_FaceSdfUseUv1Id = Shader.PropertyToID("_FaceSDFUseUV1");
        private static readonly int s_FaceSdfFlipXId = Shader.PropertyToID("_FaceSDFFlipX");
        private static readonly int s_UseFaceSdfSpecId = Shader.PropertyToID("_UseFaceSDFSpecular");
        private static readonly int s_UseFaceNoseLineId = Shader.PropertyToID("_UseFaceNoseLine");
        private static readonly int s_NoseLineCenterUvId = Shader.PropertyToID("_NoseLineCenterUV");

        /// <summary>
        /// Automatically inspects a character Face mesh (and optional face albedo texture) to locate
        /// the 3D nose tip peak, mouth/lower-lip UV coordinates, UV-X handedness (<c>_FaceSDFFlipX</c>),
        /// and recommended <c>_NoseLineCenterUV</c>.
        /// </summary>
        public static bool DetectLandmarks(
            Mesh faceMesh,
            Texture2D faceAlbedoMap,
            in ToonFaceSdfBakeOptions options,
            out ToonFaceSdfLandmarks landmarks,
            out string diagnostic)
        {
            landmarks = default;
            diagnostic = string.Empty;

            if (faceMesh == null)
            {
                diagnostic = "Face mesh is null.";
                return false;
            }

            Vector3[] vertices = faceMesh.vertices;
            int vertexCount = vertices != null ? vertices.Length : 0;
            if (vertexCount == 0)
            {
                diagnostic = $"Face mesh '{faceMesh.name}' contains no vertices.";
                return false;
            }

            int[] triangles = faceMesh.triangles;
            if (triangles == null || triangles.Length < 3)
            {
                diagnostic = $"Face mesh '{faceMesh.name}' contains no triangles.";
                return false;
            }

            Vector3[] normals = faceMesh.normals;
            bool hasValidNormals = normals != null && normals.Length == vertexCount;

            Vector2[] sdfUvs = ExtractTargetUvs(faceMesh, options.UseUv1, out bool usedUv1);
            if (sdfUvs == null || sdfUvs.Length != vertexCount)
            {
                diagnostic = $"Face mesh '{faceMesh.name}' has no valid UV0 or UV1 channel.";
                return false;
            }

            Vector2[] uv0 = faceMesh.uv;
            bool hasUv0 = uv0 != null && uv0.Length == vertexCount;

            // 1. Determine orthonormal face basis in mesh-local space
            ResolveFaceBasis(vertices, normals, hasValidNormals, in options, out Vector3 fwdOS, out Vector3 rightOS, out Vector3 upOS);

            // Compute projected extents and UV-X vs local-Right correlation
            Vector3 boundsCenter = faceMesh.bounds.center;
            double sumR = 0.0, sumU = 0.0;
            float minR = float.MaxValue, maxR = float.MinValue;
            float minUp = float.MaxValue, maxUp = float.MinValue;
            for (int i = 0; i < vertexCount; i++)
            {
                Vector3 rel = vertices[i] - boundsCenter;
                float rCoord = Vector3.Dot(rel, rightOS);
                float uCoord = Vector3.Dot(rel, upOS);
                if (rCoord < minR) minR = rCoord;
                if (rCoord > maxR) maxR = rCoord;
                if (uCoord < minUp) minUp = uCoord;
                if (uCoord > maxUp) maxUp = uCoord;
                sumR += rCoord;
                sumU += sdfUvs[i].x;
            }

            double meanR = sumR / vertexCount;
            double meanU = sumU / vertexCount;
            double covRU = 0.0;
            for (int i = 0; i < vertexCount; i++)
            {
                double rCoord = Vector3.Dot(vertices[i] - boundsCenter, rightOS);
                covRU += (rCoord - meanR) * (sdfUvs[i].x - meanU);
            }

            // Standard front-projected face UV maps viewer-left (+rightOS) -> u=0 and viewer-right (-rightOS) -> u=1 (covRU < 0 => _FaceSDFFlipX = 0).
            bool suggestedFlipX = covRU > 0.0;

            // 2. Locate exact 3D nose tip peak (maximum forward protrusion near the horizontal facial midline)
            float widthSpan = Mathf.Max(maxR - minR, 1e-4f);
            float heightSpan = Mathf.Max(maxUp - minUp, 1e-4f);
            float midR = 0.5f * (minR + maxR);
            float midUp = 0.5f * (minUp + maxUp);

            int bestNoseIdx = -1;
            float bestFwd = float.MinValue;
            for (int i = 0; i < vertexCount; i++)
            {
                Vector2 uv = sdfUvs[i];
                if (uv.x < 0.32f || uv.x > 0.68f || uv.y < 0.34f || uv.y > 0.66f)
                    continue;

                Vector3 rel = vertices[i] - boundsCenter;
                float rCoord = Vector3.Dot(rel, rightOS);
                float upCoord = Vector3.Dot(rel, upOS);
                if (Mathf.Abs(rCoord - midR) > widthSpan * 0.24f)
                    continue;
                if (Mathf.Abs(upCoord - midUp) > heightSpan * 0.30f)
                    continue;

                float fwdCoord = Vector3.Dot(rel, fwdOS);
                if (fwdCoord > bestFwd)
                {
                    bestFwd = fwdCoord;
                    bestNoseIdx = i;
                }
            }

            // Fallback: loosen UV band if UV1 doesn't center the face around 0.5
            if (bestNoseIdx < 0)
            {
                for (int i = 0; i < vertexCount; i++)
                {
                    Vector3 rel = vertices[i] - boundsCenter;
                    if (Mathf.Abs(Vector3.Dot(rel, rightOS) - midR) > widthSpan * 0.25f)
                        continue;
                    if (Mathf.Abs(Vector3.Dot(rel, upOS) - midUp) > heightSpan * 0.35f)
                        continue;
                    float fwdCoord = Vector3.Dot(rel, fwdOS);
                    if (fwdCoord > bestFwd)
                    {
                        bestFwd = fwdCoord;
                        bestNoseIdx = i;
                    }
                }
            }

            Vector2 nosePeakUv = bestNoseIdx >= 0 ? sdfUvs[bestNoseIdx] : options.ManualNoseTipUV;
            if (bestNoseIdx >= 0)
            {
                // Average vertices within 0.4% of mesh height around the peak for sub-vertex symmetry
                float peakTol = heightSpan * 0.004f;
                Vector2 uvAcc = Vector2.zero;
                int accCount = 0;
                for (int i = 0; i < vertexCount; i++)
                {
                    Vector2 uv = sdfUvs[i];
                    if ((uv - nosePeakUv).sqrMagnitude > 0.04f * 0.04f)
                        continue;
                    float fwdCoord = Vector3.Dot(vertices[i] - boundsCenter, fwdOS);
                    if (fwdCoord >= bestFwd - peakTol)
                    {
                        uvAcc += uv;
                        accCount++;
                    }
                }
                if (accCount > 0)
                    nosePeakUv = uvAcc / accCount;
            }

            // 3. Detect mouth line & lower lip below nose peak (via Albedo rosiness when available, else geometric fallback)
            bool usedAlbedo = false;
            Vector2 mouthLineUv = new Vector2(nosePeakUv.x, Mathf.Clamp(nosePeakUv.y - 0.245f, 0.06f, 0.90f));
            if (faceAlbedoMap != null && hasUv0)
            {
                if (TryDetectMouthLineFromAlbedo(faceAlbedoMap, sdfUvs, uv0, triangles, nosePeakUv, out Vector2 detectedMouthUv))
                {
                    mouthLineUv = detectedMouthUv;
                    usedAlbedo = true;
                }
            }

            Vector2 noseHighlightCenter = options.AutoDetectLandmarks
                ? new Vector2(nosePeakUv.x, nosePeakUv.y - 0.004f)
                : options.ManualNoseTipUV;

            Vector2 lowerLipCenter = options.AutoDetectLandmarks
                ? new Vector2(nosePeakUv.x, Mathf.Clamp(mouthLineUv.y - 0.020f, 0.03f, 0.95f))
                : options.ManualLowerLipUV;

            float slitGap = Mathf.Max(options.NoseSpecRadiusUV.y, 0.01f) * Mathf.Max(options.NoseSlitGapScale, 0.5f);
            float slitCenterV = Mathf.Clamp(noseHighlightCenter.y - slitGap, 0.04f, 0.95f);
            Vector4 recNoseLine = new Vector4(
                noseHighlightCenter.x,
                slitCenterV,
                Mathf.Max(options.NoseSlitHalfSizeUV.x, 0.0005f),
                Mathf.Max(options.NoseSlitHalfSizeUV.y, 0.002f));

            landmarks = new ToonFaceSdfLandmarks
            {
                NosePeakUV = nosePeakUv,
                NoseHighlightCenterUV = noseHighlightCenter,
                MouthLineUV = mouthLineUv,
                LowerLipCenterUV = lowerLipCenter,
                RecommendedNoseLineCenterUV = recNoseLine,
                DetectedFaceForwardOS = fwdOS,
                DetectedFaceRightOS = rightOS,
                DetectedFaceUpOS = upOS,
                UsedUv1 = usedUv1,
                UsedAlbedoForLipDetection = usedAlbedo,
                SuggestedFlipHorizontal = suggestedFlipX,
            };

            diagnostic =
                $"Detected Face landmarks on '{faceMesh.name}' ({(usedUv1 ? "UV1" : "UV0")}): " +
                $"Nose=({noseHighlightCenter.x:F4}, {noseHighlightCenter.y:F4}), " +
                $"LowerLip=({lowerLipCenter.x:F4}, {lowerLipCenter.y:F4}, {(usedAlbedo ? "albedo" : "geometric")}), " +
                $"FlipX={(suggestedFlipX ? 1 : 0)}, " +
                $"_NoseLineCenterUV=({recNoseLine.x:F4}, {recNoseLine.y:F4}, {recNoseLine.z:F4}, {recNoseLine.w:F4}).";
            return true;
        }

        /// <summary>
        /// Bakes a complete 4-channel Linear RGBA8 UNorm GFL2-style Face SDF texture in pure C#
        /// (plus the Phase 2 <c>3e-NonNeg</c> <c>_FaceSDFOmniMap</c> when <see cref="ToonFaceSdfBakeOptions.BakeOmniMap"/> is enabled).
        /// </summary>
        public static ToonFaceSdfBakeResult Bake(
            Mesh faceMesh,
            Texture2D faceAlbedoMap,
            Texture2D optionalBaseShadowSdfMap,
            in ToonFaceSdfBakeOptions options)
        {
            return Bake(
                faceMesh,
                faceAlbedoMap,
                optionalBaseShadowSdfMap,
                in options,
                optionalTopSweepOverrideMap: null,
                optionalBottomSweepOverrideMap: null,
                optionalExtraOccluderMeshes: null);
        }

        /// <summary>
        /// Bakes a complete 4-channel Linear RGBA8 UNorm GFL2-style Face SDF texture and optional Phase 2
        /// <c>3e-NonNeg</c> omnidirectional 3D Face SDF map (<c>_FaceSDFOmniMap</c>) in pure C#,
        /// with optional hand-painted Top/Bottom meridian sweep override maps and extra 3D occluder meshes.
        /// </summary>
        public static ToonFaceSdfBakeResult Bake(
            Mesh faceMesh,
            Texture2D faceAlbedoMap,
            Texture2D optionalBaseShadowSdfMap,
            in ToonFaceSdfBakeOptions options,
            Texture2D optionalTopSweepOverrideMap,
            Texture2D optionalBottomSweepOverrideMap,
            Mesh[] optionalExtraOccluderMeshes = null)
        {
            if (!DetectLandmarks(faceMesh, faceAlbedoMap, in options, out ToonFaceSdfLandmarks landmarks, out string detectDiag))
            {
                return new ToonFaceSdfBakeResult { Diagnostic = detectDiag };
            }

            int res = Mathf.Clamp(options.Resolution, 128, 2048);
            int pixelCount = res * res;
            float resScale = res / 1024.0f;

            Vector3[] vertices = faceMesh.vertices;
            Vector3[] normals = faceMesh.normals;
            bool hasValidNormals = normals != null && normals.Length == vertices.Length;
            Vector2[] sdfUvs = ExtractTargetUvs(faceMesh, options.UseUv1, out _);
            int[] triangles = faceMesh.triangles;

            // 1. Rasterize face UV footprint (A mask source) + 3D horizontal normal azimuth (for R channel when no base SDF is given)
            var faceMask = new byte[pixelCount];
            var normalRightSum = new float[pixelCount];
            var normalWeightSum = new float[pixelCount];
            RasterizeFaceMaskAndNormals(
                res,
                sdfUvs,
                normals,
                hasValidNormals,
                triangles,
                landmarks.DetectedFaceForwardOS,
                landmarks.DetectedFaceRightOS,
                landmarks.DetectedFaceUpOS,
                faceMask,
                normalRightSum,
                normalWeightSum);

            // Optional existing artist/3D-baked base shadow SDF map
            float[] externalBaseR = null;
            if (optionalBaseShadowSdfMap != null)
            {
                externalBaseR = SampleGrayscaleResized(optionalBaseShadowSdfMap, res);
                float baseBlur = Mathf.Max(1.0f, 6.0f * resScale);
                GaussianBlurSeparable(externalBaseR, res, baseBlur);
            }
            else if (hasValidNormals)
            {
                // Synthesize smooth 3D-normal-derived shadow progression directly from the Face mesh!
                externalBaseR = Build3DNormalShadowSdf(res, faceMask, normalRightSum, normalWeightSum, landmarks.SuggestedFlipHorizontal, resScale);
            }

            // 2. Compute R (FaceShadowSDF), G (SpecSDF_Left), B (SpecSDF_Right)
            var chR = new float[pixelCount];
            var chG = new float[pixelCount];
            var chB = new float[pixelCount];

            float uNose = landmarks.NoseHighlightCenterUV.x;
            float vNose = landmarks.NoseHighlightCenterUV.y;
            float uLip = landmarks.LowerLipCenterUV.x;
            float vLip = landmarks.LowerLipCenterUV.y;

            float rxNose = Mathf.Max(options.NoseSpecRadiusUV.x, 0.01f);
            float ryNose = Mathf.Max(options.NoseSpecRadiusUV.y, 0.01f);
            float rxLip = Mathf.Max(options.LipSpecRadiusUV.x, 0.008f);
            float ryLip = Mathf.Max(options.LipSpecRadiusUV.y, 0.004f);
            float tdTaper = Mathf.Clamp(options.NoseTeardropTaper, 0.0f, 0.85f);
            float ridgeStrength = Mathf.Clamp01(options.NoseRidgeShadowStrength);
            float baseBlend = externalBaseR != null ? Mathf.Clamp01(options.BaseShadowBlendWeight) : 0.0f;
            float invResMinus1 = 1.0f / (res - 1);

            for (int py = 0; py < res; py++)
            {
                // Texture2D SetPixels32 row 0 = bottom (v = 0), row res-1 = top (v = 1)
                float v = py * invResMinus1;
                int rowOffset = py * res;

                // Vertical terms shared across scanline
                float jawT = Mathf.Clamp01((0.52f - v) / 0.48f);
                float browT = Mathf.Clamp01((v - 0.72f) / 0.28f);
                float curveShift = 0.14f * Mathf.Pow(jawT, 1.7f) + 0.05f * Mathf.Pow(browT, 1.5f);

                float nyR = (v - (vNose - 0.002f)) / 0.052f;
                float noseVertR = Mathf.Exp(-0.5f * (nyR / 0.85f) * (nyR / 0.85f))
                    * Smoothstep(-1.15f, -0.50f, nyR)
                    * Smoothstep(1.20f, 0.40f, nyR);
                float wNoseFlank = 0.048f * (1.18f - 0.48f * Mathf.Clamp01((nyR + 1.0f) * 0.5f));

                float nyN = (v - vNose) / ryNose;
                bool inNoseY = Mathf.Abs(nyN) <= 1.05f;
                float tdWidth = 1.26f - tdTaper * Mathf.Pow(Mathf.Clamp01((nyN + 1.0f) * 0.5f), 1.15f);
                float invTdWidth = 1.0f / Mathf.Max(tdWidth, 0.42f);
                float noseVtaper = Mathf.Sqrt(Mathf.Clamp01(1.0f - (nyN * 0.90f) * (nyN * 0.90f)));
                float noseDome = 0.22f + 0.78f * noseVtaper;

                bool inLipY = Mathf.Abs(v - vLip) <= ryLip * 1.45f;

                for (int px = 0; px < res; px++)
                {
                    float u = px * invResMinus1;
                    int idx = rowOffset + px;

                    // --- R: Curved Cheek/Jaw Face Shadow SDF + Sculpted Nose Ridge ---
                    // Always authored in canonical orientation (0 dark at u=0 -> 1 lit at u=1);
                    // VividToonEvaluateFaceSDF handles UV handedness via _FaceSDFFlipX.
                    float dx = u - uNose;
                    float curvedDx = dx + curveShift;
                    float analyticR = 0.54f + 0.46f * (float)Math.Tanh((curvedDx / 0.40f) * 1.45f);
                    float baseR = externalBaseR != null
                        ? Mathf.Lerp(analyticR, externalBaseR[idx], baseBlend)
                        : analyticR;

                    float noseDelta = 0.0f;
                    if (noseVertR > 1e-4f && Mathf.Abs(dx) < 0.08f)
                    {
                        float leftFlank = Smoothstep(-wNoseFlank * 1.15f, -wNoseFlank * 0.20f, dx)
                            * Smoothstep(0.010f, -0.006f, dx);
                        float rightLift = Smoothstep(-0.006f, 0.012f, dx)
                            * Smoothstep(0.052f, 0.010f, dx);
                        noseDelta = (-ridgeStrength * leftFlank + ridgeStrength * 0.50f * rightLift) * noseVertR;
                    }
                    chR[idx] = Mathf.Clamp(baseR + noseDelta, 0.02f, 0.98f);

                    // --- G (Left-facing) & B (Right-facing): GFL2 Waterdrop Nose + Lower Lip Specular SDF ---
                    float gVal = 0.0f;
                    float bVal = 0.0f;

                    if (inNoseY)
                    {
                        float nxN = (u - uNose) / rxNose;
                        float nxTd = nxN * invTdWidth;
                        float rNoseSq = nxTd * nxTd + nyN * nyN;
                        if (rNoseSq < 1.05f * 1.05f)
                        {
                            float rNose = Mathf.Sqrt(rNoseSq);
                            float noseOuter = Smoothstep(1.02f, 0.78f, rNose);
                            float xWarpL = nxTd + 0.08f * nyN;
                            float xWarpR = -nxTd + 0.08f * nyN;
                            float rampL = Mathf.Clamp01(0.50f - 0.54f * xWarpL);
                            float rampR = Mathf.Clamp01(0.50f - 0.54f * xWarpR);
                            gVal = Mathf.Clamp01(rampL * noseDome) * noseOuter;
                            bVal = Mathf.Clamp01(rampR * noseDome) * noseOuter;
                        }
                    }

                    if (inLipY)
                    {
                        float nxL = (u - uLip) / rxLip;
                        if (Mathf.Abs(nxL) < 1.10f)
                        {
                            float smileArc = 0.0035f * Mathf.Min(nxL * nxL, 1.5f);
                            float nyL = (v - (vLip + smileArc)) / ryLip;
                            float rLipSq = nxL * nxL + nyL * nyL;
                            if (rLipSq < 1.05f * 1.05f)
                            {
                                float rLip = Mathf.Sqrt(rLipSq);
                                float lipOuter = Smoothstep(1.02f, 0.72f, rLip);
                                float lipVtaper = Mathf.Sqrt(Mathf.Clamp01(1.0f - (nyL * 0.88f) * (nyL * 0.88f)));
                                float lipDome = 0.25f + 0.75f * lipVtaper;
                                float rampLipL = Mathf.Clamp01(0.50f - 0.54f * nxL);
                                float rampLipR = Mathf.Clamp01(0.50f + 0.54f * nxL);
                                float lg = Mathf.Clamp01(rampLipL * lipDome) * lipOuter;
                                float lb = Mathf.Clamp01(rampLipR * lipDome) * lipOuter;
                                if (lg > gVal) gVal = lg;
                                if (lb > bVal) bVal = lb;
                            }
                        }
                    }

                    chG[idx] = gVal;
                    chB[idx] = bVal;
                }
            }

            // Smooth R channel cleanly so shadow contours stay razor-silky
            float sigmaR = Mathf.Max(0.5f, options.ShadowBlurSigmaAt1024 * resScale);
            GaussianBlurSeparable(chR, res, sigmaR);

            // 3. Compute A channel: Face Shadow Mask (exact Chamfer dilation + soft edge)
            int padPx = Mathf.Max(2, Mathf.RoundToInt(options.MaskPadPixelsAt1024 * resScale));
            float[] chA = BuildDilatedFaceMask(faceMask, res, padPx, Mathf.Max(1.0f, 3.0f * resScale));

            // 4. Pack final RGBA8 UNorm Color32 array
            var pixels = new Color32[pixelCount];
            for (int i = 0; i < pixelCount; i++)
            {
                pixels[i] = new Color32(
                    FloatToByte(chR[i]),
                    FloatToByte(chG[i]),
                    FloatToByte(chB[i]),
                    FloatToByte(chA[i]));
            }

            // 5. Optional Phase 2 3e-NonNeg Omnidirectional 3D Face SDF (_FaceSDFOmniMap)
            int omniRes = 0;
            Color32[] omniPixels = null;
            string omniDiag = string.Empty;
            if (options.BakeOmniMap)
            {
                omniPixels = BakeOmniInternal(
                    vertices,
                    normals,
                    hasValidNormals,
                    sdfUvs,
                    triangles,
                    in landmarks,
                    in options,
                    optionalTopSweepOverrideMap,
                    optionalBottomSweepOverrideMap,
                    optionalExtraOccluderMeshes,
                    out omniRes);
                omniDiag = $" + {omniRes}x{omniRes} RGBA8 UNorm FaceSDFOmni (3e-NonNeg).";
            }

            return new ToonFaceSdfBakeResult
            {
                Resolution = res,
                Pixels = pixels,
                OmniResolution = omniRes,
                OmniPixels = omniPixels,
                Landmarks = landmarks,
                Diagnostic = $"{detectDiag} Baked {res}x{res} RGBA8 UNorm FaceSDF{omniDiag}",
            };
        }

        /// <summary>
        /// Bakes only the Phase 2 <c>3e-NonNeg</c> omnidirectional 3D Face SDF (<c>_FaceSDFOmniMap</c>)
        /// for a given mesh and detected landmarks in pure C# (headless EditMode compatible).
        /// </summary>
        public static Color32[] BakeOmni(
            Mesh faceMesh,
            in ToonFaceSdfLandmarks landmarks,
            in ToonFaceSdfBakeOptions options,
            out int omniResolution,
            Texture2D optionalTopSweepOverrideMap = null,
            Texture2D optionalBottomSweepOverrideMap = null,
            Mesh[] optionalExtraOccluderMeshes = null)
        {
            omniResolution = 0;
            if (faceMesh == null)
                return null;

            Vector3[] vertices = faceMesh.vertices;
            int[] triangles = faceMesh.triangles;
            if (vertices == null || vertices.Length == 0 || triangles == null || triangles.Length < 3)
                return null;

            Vector3[] normals = faceMesh.normals;
            bool hasValidNormals = normals != null && normals.Length == vertices.Length;
            Vector2[] sdfUvs = ExtractTargetUvs(faceMesh, options.UseUv1, out _);
            if (sdfUvs == null || sdfUvs.Length != vertices.Length)
                return null;

            return BakeOmniInternal(
                vertices,
                normals,
                hasValidNormals,
                sdfUvs,
                triangles,
                in landmarks,
                in options,
                optionalTopSweepOverrideMap,
                optionalBottomSweepOverrideMap,
                optionalExtraOccluderMeshes,
                out omniResolution);
        }

        /// <summary>
        /// Writes a baked 4-channel Face SDF result to a PNG asset inside <c>Assets/</c> and configures
        /// its <c>TextureImporter</c> as Linear <c>RGBA8 UNorm</c> (Uncompressed, Clamp, No MipMap).
        /// </summary>
        public static Texture2D ExportPngAsset(
            ToonFaceSdfBakeResult result,
            string assetPath,
            out string diagnostic)
        {
            if (result == null || result.Pixels == null || result.Resolution <= 0)
            {
                diagnostic = "Invalid bake result.";
                return null;
            }

            Texture2D tempTex = result.CreateTexture("T_FaceSDF_Export");
            return ExportRgba8LinearPngAsset(tempTex, result.Resolution, assetPath, "FaceSDF", out diagnostic);
        }

        /// <summary>
        /// Writes a baked Phase 2 <c>3e-NonNeg</c> omnidirectional Face SDF result (<c>_FaceSDFOmniMap</c>)
        /// to a PNG asset inside <c>Assets/</c> and configures its <c>TextureImporter</c> as Linear
        /// <c>RGBA8 UNorm</c> (Uncompressed, Clamp, Bilinear, No MipMap).
        /// </summary>
        public static Texture2D ExportOmniPngAsset(
            ToonFaceSdfBakeResult result,
            string assetPath,
            out string diagnostic)
        {
            if (result == null || result.OmniPixels == null || result.OmniResolution <= 0)
            {
                diagnostic = "Invalid or unbaked Omni Face SDF result.";
                return null;
            }

            Texture2D tempTex = result.CreateOmniTexture("T_FaceSDFOmni_Export");
            return ExportRgba8LinearPngAsset(tempTex, result.OmniResolution, assetPath, "FaceSDFOmni", out diagnostic);
        }

        private static Texture2D ExportRgba8LinearPngAsset(
            Texture2D tempTex,
            int resolution,
            string assetPath,
            string label,
            out string diagnostic)
        {
            diagnostic = string.Empty;
            if (tempTex == null)
            {
                diagnostic = $"Failed to create temporary export texture for {label}.";
                return null;
            }

            try
            {
                if (string.IsNullOrEmpty(assetPath) || !assetPath.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostic = $"Output path must be inside Assets/: '{assetPath}'.";
                    return null;
                }

                if (!assetPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                    assetPath += ".png";

                string fullPath = Path.GetFullPath(assetPath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                byte[] pngBytes = tempTex.EncodeToPNG();
                File.WriteAllBytes(fullPath, pngBytes);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempTex);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = false;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                importer.alphaIsTransparency = false;
                importer.mipmapEnabled = false;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.maxTextureSize = resolution;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }

            var loaded = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            diagnostic = $"Exported {resolution}x{resolution} Linear RGBA8 UNorm {label} to '{assetPath}'.";
            return loaded;
        }

        /// <summary>
        /// Assigns the exported 4-channel Face SDF map and detected landmark parameters directly onto a
        /// <c>VividRP/Material/Toon/ToonSkin</c> face material.
        /// </summary>
        public static bool ApplyToMaterial(
            Material faceMaterial,
            Texture2D faceSdfTexture,
            in ToonFaceSdfLandmarks landmarks,
            out string diagnostic)
        {
            return ApplyToMaterial(faceMaterial, faceSdfTexture, faceSdfOmniTexture: null, in landmarks, out diagnostic);
        }

        /// <summary>
        /// Assigns the exported 4-channel Face SDF map, optional Phase 2 <c>_FaceSDFOmniMap</c>
        /// (enabling <c>_FACE_SDF_OMNI</c> when provided), and detected landmark parameters onto a
        /// <c>VividRP/Material/Toon/ToonSkin</c> (or <c>ToonEye</c>) material.
        /// </summary>
        public static bool ApplyToMaterial(
            Material faceMaterial,
            Texture2D faceSdfTexture,
            Texture2D faceSdfOmniTexture,
            in ToonFaceSdfLandmarks landmarks,
            out string diagnostic)
        {
            if (faceMaterial == null)
            {
                diagnostic = "Target material is null.";
                return false;
            }

            if (!faceMaterial.HasProperty(s_FaceSdfMapId))
            {
                diagnostic = $"Material '{faceMaterial.name}' does not expose _FaceSDFMap (expected VividRP/Material/Toon/ToonSkin).";
                return false;
            }

            Undo.RecordObject(faceMaterial, "Apply Baked Face SDF");
            if (faceSdfTexture != null)
                faceMaterial.SetTexture(s_FaceSdfMapId, faceSdfTexture);

            bool appliedOmni = false;
            if (faceSdfOmniTexture != null && faceMaterial.HasProperty(s_FaceSdfOmniMapId))
            {
                faceMaterial.SetTexture(s_FaceSdfOmniMapId, faceSdfOmniTexture);
                faceMaterial.EnableKeyword(k_FaceSdfOmniKeyword);
                appliedOmni = true;
            }

            if (faceMaterial.HasProperty(s_UseFaceSdfId))
                faceMaterial.SetFloat(s_UseFaceSdfId, 1.0f);
            if (faceMaterial.HasProperty(s_FaceSdfUseUv1Id))
                faceMaterial.SetFloat(s_FaceSdfUseUv1Id, landmarks.UsedUv1 ? 1.0f : 0.0f);
            if (faceMaterial.HasProperty(s_FaceSdfFlipXId))
                faceMaterial.SetFloat(s_FaceSdfFlipXId, landmarks.SuggestedFlipHorizontal ? 1.0f : 0.0f);
            if (faceMaterial.HasProperty(s_UseFaceSdfSpecId))
                faceMaterial.SetFloat(s_UseFaceSdfSpecId, 1.0f);
            if (faceMaterial.HasProperty(s_UseFaceNoseLineId))
                faceMaterial.SetFloat(s_UseFaceNoseLineId, 1.0f);
            if (faceMaterial.HasProperty(s_NoseLineCenterUvId))
                faceMaterial.SetVector(s_NoseLineCenterUvId, landmarks.RecommendedNoseLineCenterUV);

            EditorUtility.SetDirty(faceMaterial);
            AssetDatabase.SaveAssets();
            diagnostic = appliedOmni
                ? $"Applied FaceSDF, _FaceSDFOmniMap (_FACE_SDF_OMNI) & _NoseLineCenterUV={landmarks.RecommendedNoseLineCenterUV} to material '{faceMaterial.name}'."
                : $"Applied FaceSDF & _NoseLineCenterUV={landmarks.RecommendedNoseLineCenterUV} to material '{faceMaterial.name}'.";
            return true;
        }

        /// <summary>
        /// Standard Cigolle octahedral encoder packing a unit normal in canonical head space
        /// (<c>+x = +headRightOS</c>, <c>+y = +headUpOS</c>, <c>+z = +headForwardOS</c>) into <c>[0, 1]^2</c>.
        /// Exact CPU counterpart to HLSL <c>VividToonOctDecodeNormal</c>.
        /// </summary>
        public static Vector2 OctEncodeNormal(Vector3 n)
        {
            float invL1 = 1.0f / Mathf.Max(Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z), 1e-6f);
            float px = n.x * invL1;
            float py = n.y * invL1;
            if (n.z < 0.0f)
            {
                float ox = (1.0f - Mathf.Abs(py)) * (px >= 0.0f ? 1.0f : -1.0f);
                float oy = (1.0f - Mathf.Abs(px)) * (py >= 0.0f ? 1.0f : -1.0f);
                px = ox;
                py = oy;
            }

            return new Vector2(
                Mathf.Clamp01(px * 0.5f + 0.5f),
                Mathf.Clamp01(py * 0.5f + 0.5f));
        }

        /// <summary>
        /// Standard Cigolle octahedral decoder matching HLSL <c>VividToonOctDecodeNormal</c> bit-for-bit.
        /// Neutral input <c>(0.5, 0.5)</c> decodes to <c>(0, 0, +1) = +headForward</c>.
        /// </summary>
        public static Vector3 OctDecodeNormal(Vector2 encoded01)
        {
            float px = encoded01.x * 2.0f - 1.0f;
            float py = encoded01.y * 2.0f - 1.0f;
            float nx = px;
            float ny = py;
            float nz = 1.0f - Mathf.Abs(px) - Mathf.Abs(py);
            if (nz < 0.0f)
            {
                float sx = nx >= 0.0f ? 1.0f : -1.0f;
                float sy = ny >= 0.0f ? 1.0f : -1.0f;
                float ox = (1.0f - Mathf.Abs(ny)) * sx;
                float oy = (1.0f - Mathf.Abs(nx)) * sy;
                nx = ox;
                ny = oy;
            }

            return SafeNormalize(new Vector3(nx, ny, nz), Vector3.forward);
        }

        /// <summary>
        /// Smooth rational soft-knee pitch remapping matching HLSL <c>VividToonRemapFacePitch</c> bit-for-bit.
        /// Default <c>(1, 1, 1)</c> is exact identity across <c>[-1, +1]</c>.
        /// </summary>
        public static float RemapFacePitch(
            float lightUpRaw,
            float pitchStrength = 1.0f,
            float maxUpSin = 1.0f,
            float maxDownSin = 1.0f)
        {
            float x = Mathf.Clamp(lightUpRaw, -1.0f, 1.0f);
            float limit = x >= 0.0f ? Mathf.Clamp(maxUpSin, 0.05f, 1.0f) : Mathf.Clamp(maxDownSin, 0.05f, 1.0f);
            float mapped = x;
            if (limit < 0.9999f)
            {
                float l2 = limit * limit;
                mapped = (limit * x) / Mathf.Sqrt(Mathf.Max(l2 + (1.0f - l2) * (x * x), 1e-6f));
            }

            return Mathf.Clamp(mapped * Mathf.Clamp01(pitchStrength), -1.0f, 1.0f);
        }

        /// <summary>
        /// Evaluates the exact HLSL Phase 2 <c>3e-NonNeg</c> omnidirectional Face SDF formula on CPU
        /// (bit-for-bit contract parity with <c>VividToonEvaluateFaceSDFOmni</c>).
        /// </summary>
        public static float EvaluateFaceSdfOmniCpu(
            float s0Unflipped,
            float s0Flipped,
            float shadowMaskUnflipped,
            float shadowMaskFlipped,
            Vector4 omniSample01,
            Vector3 lightDirHS,
            float softness,
            bool flipHorizontal,
            float pitchStrength,
            float maxUpSin,
            float maxDownSin,
            out Vector3 decodedBentNormalHS)
        {
            Vector3 l = SafeNormalize(lightDirHS, Vector3.forward);
            float rightDot = l.x;
            float lightUpRaw = l.y;
            float forwardDot = l.z;

            float lu = RemapFacePitch(lightUpRaw, pitchStrength, maxUpSin, maxDownSin);
            float cos2Raw = Mathf.Clamp01(1.0f - lightUpRaw * lightUpRaw);
            float sin2Raw = 1.0f - cos2Raw;
            float horizLenSq = rightDot * rightDot + forwardDot * forwardDot;
            float fwdDot = horizLenSq > 1e-6f
                ? Mathf.Clamp(forwardDot / Mathf.Sqrt(horizLenSq), -1.0f, 1.0f)
                : 0.0f;

            float cosRaw = Mathf.Sqrt(cos2Raw);
            float cosEff = Mathf.Sqrt(Mathf.Clamp01(1.0f - lu * lu));
            float forwardLift = Mathf.Max(cosEff - cosRaw, 0.0f);
            // Match VividToonEvaluateFaceSDFHorizon bit-for-bit: unit-length at default (1,1,1) and poles for any
            // beauty clamp (pitchStrength=1), while staying C-infinity smooth even if pitchStrength=0 on rear meridian.
            Vector3 lightEffHS = new Vector3(rightDot, lu, forwardDot + forwardLift * sin2Raw);

            // Smooth midline mirror blend (exact match with VividToonBangShadow.hlsl)
            float signedLr = flipHorizontal ? -rightDot : rightDot;
            const float kMirrorBlendHalfWidth = 0.08f;
            float s0Eff;
            float shadowMask;
            if (Mathf.Abs(signedLr) < kMirrorBlendHalfWidth)
            {
                float mirrorT = Smoothstep(-kMirrorBlendHalfWidth, kMirrorBlendHalfWidth, signedLr);
                s0Eff = Mathf.Lerp(s0Unflipped, s0Flipped, mirrorT);
                shadowMask = Mathf.Lerp(shadowMaskUnflipped, shadowMaskFlipped, mirrorT);
            }
            else if (signedLr > 0.0f)
            {
                s0Eff = s0Flipped;
                shadowMask = shadowMaskFlipped;
            }
            else
            {
                s0Eff = s0Unflipped;
                shadowMask = shadowMaskUnflipped;
            }

            float s = Mathf.Max(softness, 0.004f);

            // Fix 3b: localized endpoint margin eliminates front/back lighting leaks while keeping
            // mid-azimuth thresholds [~23 deg, ~157 deg] strictly unshifted.
            float tau01 = 1.0f - Mathf.Clamp01(fwdDot * 0.5f + 0.5f);
            float u = 2.0f * tau01 - 1.0f;
            float signU = u > 0.0f ? 1.0f : (u < 0.0f ? -1.0f : 0.0f);
            float tau0 = tau01 + s * signU * Smoothstep(0.92f, 1.0f, Mathf.Abs(u));
            float d0 = s0Eff - tau0;

            float st = omniSample01.x;
            float sb = omniSample01.y;
            decodedBentNormalHS = OctDecodeNormal(new Vector2(omniSample01.z, omniSample01.w));

            // Beauty-clamp-aware 3e-NonNeg composition:
            // exact 0.000000 cross-hemisphere isolation + exact C1 pole continuity for both unclamped & clamped sliders.
            float dtPole = (st - OmniPoleThreshold * Mathf.Max(lu, 0.0f)) * 2.0f;
            float dbPole = (sb - OmniPoleThreshold * Mathf.Max(-lu, 0.0f)) * 2.0f;
            float dBase = cos2Raw * d0 + sin2Raw * (lu >= 0.0f ? dtPole : dbPole);
            float dVert = (lu >= 0.0f ? (st - OmniPoleThreshold * lu) : (sb + OmniPoleThreshold * lu)) * 1.6f;
            float wFront = horizLenSq > 1e-5f ? Smoothstep(0.55f, 0.98f, fwdDot) : 1.0f;
            float wMid = 4.0f * cos2Raw * sin2Raw;
            float dMid = Mathf.Lerp(0.55f * Vector3.Dot(decodedBentNormalHS, lightEffHS), dVert, wFront);
            float d = Mathf.Lerp(dBase, dMid, 0.40f * wMid);

            float faceLit = Smoothstep(-s, s, d);
            return Mathf.Lerp(1.0f, faceLit, Mathf.Clamp01(shadowMask));
        }

        /// <summary>
        /// Convenience overload sampling a baked <see cref="ToonFaceSdfBakeResult"/> bilinearly at <paramref name="sdfUV"/>
        /// and evaluating the exact Phase 2 <c>3e-NonNeg</c> omnidirectional Face SDF formula on CPU.
        /// </summary>
        public static float EvaluateFaceSdfOmniCpu(
            ToonFaceSdfBakeResult result,
            Vector2 sdfUV,
            Vector3 lightDirHS,
            float softness,
            bool flipHorizontal,
            float pitchStrength,
            float maxUpSin,
            float maxDownSin,
            out Vector3 decodedBentNormalHS)
        {
            decodedBentNormalHS = Vector3.forward;
            if (result == null || result.Pixels == null || result.Resolution <= 0)
                return 1.0f;

            Vector4 unflipped = SampleBilinearRgba(result.Pixels, result.Resolution, sdfUV.x, sdfUV.y);
            Vector4 flipped = SampleBilinearRgba(result.Pixels, result.Resolution, 1.0f - sdfUV.x, sdfUV.y);
            Vector4 omni = (result.OmniPixels != null && result.OmniResolution > 0)
                ? SampleBilinearRgba(result.OmniPixels, result.OmniResolution, sdfUV.x, sdfUV.y)
                : new Vector4(OmniPoleThreshold, OmniPoleThreshold, 0.5f, 0.5f);

            return EvaluateFaceSdfOmniCpu(
                unflipped.x,
                flipped.x,
                unflipped.w,
                flipped.w,
                omni,
                lightDirHS,
                softness,
                flipHorizontal,
                pitchStrength,
                maxUpSin,
                maxDownSin,
                out decodedBentNormalHS);
        }

        /// <summary>
        /// Evaluates pure horizontal-projection Face SDF (Fix 3b + smooth mirror blend, ignoring vertical elevation)
        /// for side-by-side comparison against full 3D Omni lighting in the Baker Window.
        /// </summary>
        public static float EvaluateFaceSdfLegacyHorizonCpu(
            float s0Unflipped,
            float s0Flipped,
            float shadowMaskUnflipped,
            float shadowMaskFlipped,
            Vector3 lightDirHS,
            float softness,
            bool flipHorizontal)
        {
            Vector3 l = SafeNormalize(lightDirHS, Vector3.forward);
            float rightDot = l.x;
            float forwardDot = l.z;
            float horizLenSq = rightDot * rightDot + forwardDot * forwardDot;
            float fwdDot = horizLenSq > 1e-6f
                ? Mathf.Clamp(forwardDot / Mathf.Sqrt(horizLenSq), -1.0f, 1.0f)
                : 0.0f;

            float signedLr = flipHorizontal ? -rightDot : rightDot;
            const float kMirrorBlendHalfWidth = 0.08f;
            float s0Eff;
            float shadowMask;
            if (Mathf.Abs(signedLr) < kMirrorBlendHalfWidth)
            {
                float mirrorT = Smoothstep(-kMirrorBlendHalfWidth, kMirrorBlendHalfWidth, signedLr);
                s0Eff = Mathf.Lerp(s0Unflipped, s0Flipped, mirrorT);
                shadowMask = Mathf.Lerp(shadowMaskUnflipped, shadowMaskFlipped, mirrorT);
            }
            else if (signedLr > 0.0f)
            {
                s0Eff = s0Flipped;
                shadowMask = shadowMaskFlipped;
            }
            else
            {
                s0Eff = s0Unflipped;
                shadowMask = shadowMaskUnflipped;
            }

            float s = Mathf.Max(softness, 0.004f);
            float tau01 = 1.0f - Mathf.Clamp01(fwdDot * 0.5f + 0.5f);
            float u = 2.0f * tau01 - 1.0f;
            float signU = u > 0.0f ? 1.0f : (u < 0.0f ? -1.0f : 0.0f);
            float tau0 = tau01 + s * signU * Smoothstep(0.92f, 1.0f, Mathf.Abs(u));
            float d0 = s0Eff - tau0;
            float faceLit = Smoothstep(-s, s, d0);
            return Mathf.Lerp(1.0f, faceLit, Mathf.Clamp01(shadowMask));
        }

        /// <summary>
        /// Evaluates the exact HLSL GFL2 dual-SDF nose/lip specular intersection formula on CPU
        /// for live EditorWindow angle previews and deterministic EditMode verification.
        /// </summary>
        public static float EvaluateSpecSdfCpu(
            float specLeft,
            float specRight,
            float azimuthDegrees,
            float shiftScale = 0.88f,
            float specWidth = 0.24f,
            float softness = 0.035f)
        {
            float rad = azimuthDegrees * Mathf.Deg2Rad;
            // Negative deg = viewer/light on viewer-left -> signedSlide < 0 -> center < 0.5
            float signedSlide = Mathf.Sin(rad);
            float hFwd = Mathf.Cos(rad);
            float center = 0.5f + signedSlide * shiftScale;
            float halfWidth = Mathf.Clamp(specWidth, 0.02f, 0.48f) * 0.5f;
            float s = Mathf.Max(softness, 0.004f);
            float minFloor = Mathf.Max(0.06f, s + 0.02f);

            float thrLeft = Mathf.Max((1.0f - center) - halfWidth, minFloor);
            float thrRight = Mathf.Max(center - halfWidth, minFloor);
            float signedDist = Mathf.Min(specLeft - thrLeft, specRight - thrRight);
            float mask = Smoothstep(-s, s, signedDist);
            float frontFade = Smoothstep(-0.15f, 0.30f, hFwd);
            return mask * frontFade;
        }

        private static Vector2[] ExtractTargetUvs(Mesh mesh, bool preferUv1, out bool usedUv1)
        {
            if (preferUv1)
            {
                Vector2[] uv2 = mesh.uv2;
                if (uv2 != null && uv2.Length == mesh.vertexCount)
                {
                    usedUv1 = true;
                    return uv2;
                }
            }

            usedUv1 = false;
            return mesh.uv;
        }

        private static void ResolveFaceBasis(
            Vector3[] vertices,
            Vector3[] normals,
            bool hasValidNormals,
            in ToonFaceSdfBakeOptions options,
            out Vector3 fwdOS,
            out Vector3 rightOS,
            out Vector3 upOS)
        {
            upOS = options.LocalFaceUp.sqrMagnitude > 1e-4f ? options.LocalFaceUp.normalized : Vector3.up;
            if (!options.AutoDetectFaceBasis && options.LocalFaceForward.sqrMagnitude > 1e-4f)
            {
                fwdOS = options.LocalFaceForward.normalized;
            }
            else if (hasValidNormals)
            {
                Vector3 meanN = Vector3.zero;
                for (int i = 0; i < normals.Length; i++)
                    meanN += normals[i];
                // Project onto horizontal plane perpendicular to upOS
                meanN -= upOS * Vector3.Dot(meanN, upOS);
                fwdOS = meanN.sqrMagnitude > 1e-4f ? meanN.normalized : Vector3.forward;
            }
            else
            {
                fwdOS = Vector3.forward;
            }

            // Re-orthogonalize basis (Unity left-handed: Cross(up, fwd) = character's right / viewer's left)
            rightOS = Vector3.Cross(upOS, fwdOS);
            if (rightOS.sqrMagnitude < 1e-5f)
            {
                upOS = Vector3.up;
                rightOS = Vector3.Cross(upOS, fwdOS);
                if (rightOS.sqrMagnitude < 1e-5f)
                    rightOS = Vector3.right;
            }
            rightOS.Normalize();
            upOS = Vector3.Cross(fwdOS, rightOS).normalized;
        }

        private static bool TryDetectMouthLineFromAlbedo(
            Texture2D faceAlbedoMap,
            Vector2[] sdfUvs,
            Vector2[] uv0,
            int[] triangles,
            Vector2 nosePeakUv,
            out Vector2 mouthLineUv)
        {
            mouthLineUv = default;
            Color32[] albPixels = ReadTexturePixelsReadable(faceAlbedoMap, out int albW, out int albH);
            if (albPixels == null || albW <= 0 || albH <= 0)
                return false;

            const int probeRes = 256;
            var rosyVals = new List<float>(2048);
            var rosyCoords = new List<Vector2>(2048);

            // Rasterize UV0 albedo into a compact 256x256 SDF-UV grid strictly around the mouth ROI
            float uMin = Mathf.Max(0.02f, nosePeakUv.x - 0.14f);
            float uMax = Mathf.Min(0.98f, nosePeakUv.x + 0.14f);
            float vMin = Mathf.Max(0.02f, nosePeakUv.y - 0.34f);
            float vMax = Mathf.Max(vMin + 0.04f, nosePeakUv.y - 0.14f);

            int pxMin = Mathf.Clamp(Mathf.FloorToInt(uMin * (probeRes - 1)), 0, probeRes - 1);
            int pxMax = Mathf.Clamp(Mathf.CeilToInt(uMax * (probeRes - 1)), 0, probeRes - 1);
            int pyMin = Mathf.Clamp(Mathf.FloorToInt(vMin * (probeRes - 1)), 0, probeRes - 1);
            int pyMax = Mathf.Clamp(Mathf.CeilToInt(vMax * (probeRes - 1)), 0, probeRes - 1);

            var visited = new byte[probeRes * probeRes];
            for (int ti = 0; ti + 2 < triangles.Length; ti += 3)
            {
                int i0 = triangles[ti];
                int i1 = triangles[ti + 1];
                int i2 = triangles[ti + 2];

                Vector2 a = sdfUvs[i0] * (probeRes - 1);
                Vector2 b = sdfUvs[i1] * (probeRes - 1);
                Vector2 c = sdfUvs[i2] * (probeRes - 1);

                int minX = Mathf.Max(pxMin, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
                int maxX = Mathf.Min(pxMax, Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int minY = Mathf.Max(pyMin, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
                int maxY = Mathf.Min(pyMax, Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                if (minX > maxX || minY > maxY)
                    continue;

                float area = EdgeFunc(a, b, c);
                if (Mathf.Abs(area) < 1e-5f)
                    continue;
                float invArea = 1.0f / area;

                for (int y = minY; y <= maxY; y++)
                {
                    for (int x = minX; x <= maxX; x++)
                    {
                        int cell = y * probeRes + x;
                        if (visited[cell] != 0)
                            continue;

                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        float w0 = EdgeFunc(b, c, p) * invArea;
                        float w1 = EdgeFunc(c, a, p) * invArea;
                        float w2 = 1.0f - w0 - w1;
                        if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f)
                            continue;

                        visited[cell] = 1;
                        Vector2 sampleUv0 = uv0[i0] * w0 + uv0[i1] * w1 + uv0[i2] * w2;
                        int ax = Mathf.Clamp(Mathf.RoundToInt(sampleUv0.x * (albW - 1)), 0, albW - 1);
                        int ay = Mathf.Clamp(Mathf.RoundToInt(sampleUv0.y * (albH - 1)), 0, albH - 1);
                        Color32 col = albPixels[ay * albW + ax];
                        // Rosy lip chroma stands out clearly above peach skin in (R - G)
                        float rosy = (col.r - col.g) * (1.0f / 255.0f);
                        rosyVals.Add(rosy);
                        rosyCoords.Add(new Vector2((float)x / (probeRes - 1), (float)y / (probeRes - 1)));
                    }
                }
            }

            if (rosyVals.Count < 16)
                return false;

            var sorted = new List<float>(rosyVals);
            sorted.Sort();
            float p50 = sorted[sorted.Count / 2];
            float p99 = sorted[Mathf.Clamp((int)(sorted.Count * 0.992f), 0, sorted.Count - 1)];
            float contrast = p99 - p50;
            if (contrast < 0.025f)
                return false;

            float rosyThreshold = p50 + contrast * 0.60f;
            var mouthVs = new List<float>(256);
            var mouthUs = new List<float>(256);
            for (int i = 0; i < rosyVals.Count; i++)
            {
                if (rosyVals[i] >= rosyThreshold)
                {
                    mouthUs.Add(rosyCoords[i].x);
                    mouthVs.Add(rosyCoords[i].y);
                }
            }

            if (mouthVs.Count == 0)
                return false;

            mouthUs.Sort();
            mouthVs.Sort();
            mouthLineUv = new Vector2(mouthUs[mouthUs.Count / 2], mouthVs[mouthVs.Count / 2]);
            return true;
        }

        private static void RasterizeFaceMaskAndNormals(
            int res,
            Vector2[] sdfUvs,
            Vector3[] normals,
            bool hasValidNormals,
            int[] triangles,
            Vector3 fwdOS,
            Vector3 rightOS,
            Vector3 upOS,
            byte[] faceMask,
            float[] normalRightSum,
            float[] normalWeightSum)
        {
            float scale = res - 1;
            for (int ti = 0; ti + 2 < triangles.Length; ti += 3)
            {
                int i0 = triangles[ti];
                int i1 = triangles[ti + 1];
                int i2 = triangles[ti + 2];

                Vector2 a = sdfUvs[i0] * scale;
                Vector2 b = sdfUvs[i1] * scale;
                Vector2 c = sdfUvs[i2] * scale;

                int minX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), 0, res - 1);
                int maxX = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))), 0, res - 1);
                int minY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), 0, res - 1);
                int maxY = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))), 0, res - 1);

                float area = EdgeFunc(a, b, c);
                if (Mathf.Abs(area) < 1e-5f)
                    continue;
                float invArea = 1.0f / area;

                Vector3 n0 = hasValidNormals ? normals[i0] : fwdOS;
                Vector3 n1 = hasValidNormals ? normals[i1] : fwdOS;
                Vector3 n2 = hasValidNormals ? normals[i2] : fwdOS;

                for (int y = minY; y <= maxY; y++)
                {
                    int row = y * res;
                    float py = y + 0.5f;
                    for (int x = minX; x <= maxX; x++)
                    {
                        var p = new Vector2(x + 0.5f, py);
                        float w0 = EdgeFunc(b, c, p) * invArea;
                        float w1 = EdgeFunc(c, a, p) * invArea;
                        float w2 = 1.0f - w0 - w1;
                        if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f)
                            continue;

                        int idx = row + x;
                        faceMask[idx] = 255;
                        if (hasValidNormals)
                        {
                            Vector3 n = (n0 * w0 + n1 * w1 + n2 * w2);
                            n -= upOS * Vector3.Dot(n, upOS);
                            float lenSq = n.sqrMagnitude;
                            float nr = lenSq > 1e-6f ? Vector3.Dot(n / Mathf.Sqrt(lenSq), rightOS) : 0.0f;
                            normalRightSum[idx] += nr;
                            normalWeightSum[idx] += 1.0f;
                        }
                    }
                }
            }
        }

        private static float[] Build3DNormalShadowSdf(
            int res,
            byte[] faceMask,
            float[] normalRightSum,
            float[] normalWeightSum,
            bool flippedX,
            float resScale)
        {
            int n = res * res;
            var sdf = new float[n];
            // Unflipped R channel is bright (1) on viewer-right (-rightOS) and dark (0) on viewer-left (+rightOS).
            // So dot(N_horiz, -rightOS) mapped from [-1..1] -> [0..1] gives the exact 3D curved face azimuth!
            float sign = flippedX ? 1.0f : -1.0f;
            for (int i = 0; i < n; i++)
            {
                if (normalWeightSum[i] > 0.0f)
                {
                    float nr = normalRightSum[i] / normalWeightSum[i];
                    sdf[i] = Mathf.Clamp01(0.54f + 0.46f * (nr * sign));
                }
                else
                {
                    // Smooth canonical analytic fallback outside UV island/eye holes so blur stays seamless across eyelid rims
                    int x = i % res;
                    float u = (float)x / (res - 1);
                    sdf[i] = 0.54f + 0.46f * (float)Math.Tanh(((u - 0.5f) / 0.40f) * 1.45f);
                }
            }

            // Dilate valid face normal values outward a short margin before wide smoothing
            GaussianBlurSeparable(sdf, res, Mathf.Max(2.0f, 12.0f * resScale));
            return sdf;
        }

        private static float[] BuildDilatedFaceMask(byte[] faceMask, int res, int padPixels, float blurSigma)
        {
            int n = res * res;

            // Fill interior enclosed holes (eye sockets, mouth opening) via border flood-fill so shared-UV1
            // EyeWhite / Eyes / Lashes sampling _FaceSDFMap receive unbroken A=1 shadow coverage.
            var exterior = new byte[n];
            var queue = new int[n];
            int head = 0, tail = 0;

            void TrySeed(int idx)
            {
                if (faceMask[idx] == 0 && exterior[idx] == 0)
                {
                    exterior[idx] = 1;
                    queue[tail++] = idx;
                }
            }

            for (int x = 0; x < res; x++)
            {
                TrySeed(x);
                TrySeed((res - 1) * res + x);
            }
            for (int y = 1; y < res - 1; y++)
            {
                TrySeed(y * res);
                TrySeed(y * res + (res - 1));
            }

            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % res;
                int cy = cur / res;
                if (cx > 0) TrySeed(cur - 1);
                if (cx + 1 < res) TrySeed(cur + 1);
                if (cy > 0) TrySeed(cur - res);
                if (cy + 1 < res) TrySeed(cur + res);
            }

            const int inf = 1_000_000;
            var dist = new int[n];
            for (int i = 0; i < n; i++)
                dist[i] = exterior[i] == 0 ? 0 : inf;

            // Fast exact 2-pass Chamfer (3-4) distance transform in O(N)
            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                for (int x = 0; x < res; x++)
                {
                    int idx = row + x;
                    int d = dist[idx];
                    if (d == 0) continue;
                    if (x > 0) d = Math.Min(d, dist[idx - 1] + 3);
                    if (y > 0)
                    {
                        d = Math.Min(d, dist[idx - res] + 3);
                        if (x > 0) d = Math.Min(d, dist[idx - res - 1] + 4);
                        if (x + 1 < res) d = Math.Min(d, dist[idx - res + 1] + 4);
                    }
                    dist[idx] = d;
                }
            }

            for (int y = res - 1; y >= 0; y--)
            {
                int row = y * res;
                for (int x = res - 1; x >= 0; x--)
                {
                    int idx = row + x;
                    int d = dist[idx];
                    if (d == 0) continue;
                    if (x + 1 < res) d = Math.Min(d, dist[idx + 1] + 3);
                    if (y + 1 < res)
                    {
                        d = Math.Min(d, dist[idx + res] + 3);
                        if (x > 0) d = Math.Min(d, dist[idx + res - 1] + 4);
                        if (x + 1 < res) d = Math.Min(d, dist[idx + res + 1] + 4);
                    }
                    dist[idx] = d;
                }
            }

            int thresh = padPixels * 3;
            var mask = new float[n];
            for (int i = 0; i < n; i++)
                mask[i] = dist[i] <= thresh ? 1.0f : 0.0f;

            GaussianBlurSeparable(mask, res, blurSigma);
            return mask;
        }

        private static void GaussianBlurSeparable(float[] data, int res, float sigma)
        {
            if (sigma <= 0.15f)
                return;

            int radius = Mathf.Max(1, Mathf.CeilToInt(sigma * 2.5f));
            var kernel = new float[radius * 2 + 1];
            float inv2Sig2 = 1.0f / (2.0f * sigma * sigma);
            float sum = 0.0f;
            for (int i = -radius; i <= radius; i++)
            {
                float w = Mathf.Exp(-(i * i) * inv2Sig2);
                kernel[i + radius] = w;
                sum += w;
            }
            float invSum = 1.0f / sum;
            for (int i = 0; i < kernel.Length; i++)
                kernel[i] *= invSum;

            var tmp = new float[res * res];

            // Horizontal pass
            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                for (int x = 0; x < res; x++)
                {
                    float acc = 0.0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Mathf.Clamp(x + k, 0, res - 1);
                        acc += data[row + sx] * kernel[k + radius];
                    }
                    tmp[row + x] = acc;
                }
            }

            // Vertical pass
            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                for (int x = 0; x < res; x++)
                {
                    float acc = 0.0f;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Mathf.Clamp(y + k, 0, res - 1);
                        acc += tmp[sy * res + x] * kernel[k + radius];
                    }
                    data[row + x] = acc;
                }
            }
        }

        private static Color32[] ReadTexturePixelsReadable(Texture2D source, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (source == null)
                return null;

            if (source.isReadable)
            {
                width = source.width;
                height = source.height;
                return source.GetPixels32();
            }

            // Non-destructive GPU blit fallback matching source sRGB/Linear format so bytes are preserved 1:1
            // without requiring artists to toggle Read/Write on 4K textures.
            int w = Mathf.Min(source.width, 1024);
            int h = Mathf.Min(source.height, 1024);
            bool sourceIsSrgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            RenderTextureReadWrite readWrite = sourceIsSrgb ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, readWrite);
            RenderTexture prev = RenderTexture.active;
            Texture2D copy = null;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                copy = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false, linear: !sourceIsSrgb);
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

        private static float[] SampleGrayscaleResized(Texture2D source, int targetRes)
        {
            Color32[] pixels = ReadTexturePixelsReadable(source, out int w, out int h);
            if (pixels == null || w <= 0 || h <= 0)
                return null;

            var result = new float[targetRes * targetRes];
            float invScale = 1.0f / (targetRes - 1);
            for (int y = 0; y < targetRes; y++)
            {
                float fy = y * invScale * (h - 1);
                int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, h - 1);
                int y1 = Mathf.Min(y0 + 1, h - 1);
                float ty = fy - y0;
                int rowOut = y * targetRes;
                int row0 = y0 * w;
                int row1 = y1 * w;
                for (int x = 0; x < targetRes; x++)
                {
                    float fx = x * invScale * (w - 1);
                    int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, w - 1);
                    int x1 = Mathf.Min(x0 + 1, w - 1);
                    float tx = fx - x0;

                    float c00 = pixels[row0 + x0].r * (1.0f / 255.0f);
                    float c10 = pixels[row0 + x1].r * (1.0f / 255.0f);
                    float c01 = pixels[row1 + x0].r * (1.0f / 255.0f);
                    float c11 = pixels[row1 + x1].r * (1.0f / 255.0f);
                    float top = c00 + (c10 - c00) * tx;
                    float bot = c01 + (c11 - c01) * tx;
                    result[rowOut + x] = top + (bot - top) * ty;
                }
            }
            return result;
        }

        // =========================================================================
        // Phase 2 Pure-C# 3D Omnidirectional Face SDF Baker (3e-NonNeg)
        // =========================================================================

        private struct HeadEllipsoidProxy
        {
            public float CenterR;
            public float CenterU;
            public float CenterF;
            public float InvRadRSq;
            public float InvRadUSq;
            public float InvRadFSq;
            public float MinForwardOffset;
            public bool IsOpenFaceCap;
        }

        private struct BvhNode
        {
            public float MinX, MinY, MinZ;
            public float MaxX, MaxY, MaxZ;
            public int FirstOrRight;
            public int Count; // > 0: leaf [FirstOrRight .. FirstOrRight+Count); 0: internal (left = idx+1, right = FirstOrRight)
        }

        private struct BvhTri
        {
            public float V0X, V0Y, V0Z;
            public float E1X, E1Y, E1Z;
            public float E2X, E2Y, E2Z;
        }

        private struct TriBuildInfo
        {
            public float MinX, MinY, MinZ;
            public float MaxX, MaxY, MaxZ;
            public float Cx, Cy, Cz;
            public BvhTri Tri;
        }

        private sealed class FlatBvh
        {
            private const int k_LeafTriLimit = 4;
            private const int k_MaxDepth = 48;

            private readonly BvhNode[] m_Nodes;
            private readonly BvhTri[] m_Tris;
            private readonly int m_NodeCount;

            public FlatBvh(BvhNode[] nodes, BvhTri[] tris, int nodeCount)
            {
                m_Nodes = nodes;
                m_Tris = tris;
                m_NodeCount = nodeCount;
            }

            public static FlatBvh Build(
                Vector3[] faceVertices,
                int[] faceTriangles,
                List<(Vector3[] verts, int[] tris)> extraOccluders)
            {
                int estCount = faceTriangles.Length / 3;
                if (extraOccluders != null)
                {
                    for (int m = 0; m < extraOccluders.Count; m++)
                        estCount += extraOccluders[m].tris.Length / 3;
                }

                var buildInfos = new List<TriBuildInfo>(estCount);
                AppendMeshTriangles(buildInfos, faceVertices, faceTriangles);
                if (extraOccluders != null)
                {
                    for (int m = 0; m < extraOccluders.Count; m++)
                        AppendMeshTriangles(buildInfos, extraOccluders[m].verts, extraOccluders[m].tris);
                }

                int triCount = buildInfos.Count;
                if (triCount == 0)
                    return new FlatBvh(Array.Empty<BvhNode>(), Array.Empty<BvhTri>(), 0);

                TriBuildInfo[] infos = buildInfos.ToArray();
                var nodes = new BvhNode[triCount * 2 + 1];
                var orderedTris = new BvhTri[triCount];
                int nodeCount = 0;

                BuildRecursive(infos, nodes, orderedTris, 0, triCount, 0, ref nodeCount);
                return new FlatBvh(nodes, orderedTris, nodeCount);
            }

            private static void AppendMeshTriangles(List<TriBuildInfo> dst, Vector3[] verts, int[] tris)
            {
                if (verts == null || tris == null)
                    return;

                int vCount = verts.Length;
                for (int ti = 0; ti + 2 < tris.Length; ti += 3)
                {
                    int i0 = tris[ti];
                    int i1 = tris[ti + 1];
                    int i2 = tris[ti + 2];
                    if ((uint)i0 >= (uint)vCount || (uint)i1 >= (uint)vCount || (uint)i2 >= (uint)vCount)
                        continue;

                    Vector3 v0 = verts[i0];
                    Vector3 v1 = verts[i1];
                    Vector3 v2 = verts[i2];
                    Vector3 e1 = v1 - v0;
                    Vector3 e2 = v2 - v0;
                    if (Vector3.Cross(e1, e2).sqrMagnitude <= 1e-14f)
                        continue;

                    float minX = v0.x < v1.x ? (v0.x < v2.x ? v0.x : v2.x) : (v1.x < v2.x ? v1.x : v2.x);
                    float minY = v0.y < v1.y ? (v0.y < v2.y ? v0.y : v2.y) : (v1.y < v2.y ? v1.y : v2.y);
                    float minZ = v0.z < v1.z ? (v0.z < v2.z ? v0.z : v2.z) : (v1.z < v2.z ? v1.z : v2.z);
                    float maxX = v0.x > v1.x ? (v0.x > v2.x ? v0.x : v2.x) : (v1.x > v2.x ? v1.x : v2.x);
                    float maxY = v0.y > v1.y ? (v0.y > v2.y ? v0.y : v2.y) : (v1.y > v2.y ? v1.y : v2.y);
                    float maxZ = v0.z > v1.z ? (v0.z > v2.z ? v0.z : v2.z) : (v1.z > v2.z ? v1.z : v2.z);

                    const float kThird = 1.0f / 3.0f;
                    dst.Add(new TriBuildInfo
                    {
                        MinX = minX,
                        MinY = minY,
                        MinZ = minZ,
                        MaxX = maxX,
                        MaxY = maxY,
                        MaxZ = maxZ,
                        Cx = (v0.x + v1.x + v2.x) * kThird,
                        Cy = (v0.y + v1.y + v2.y) * kThird,
                        Cz = (v0.z + v1.z + v2.z) * kThird,
                        Tri = new BvhTri
                        {
                            V0X = v0.x,
                            V0Y = v0.y,
                            V0Z = v0.z,
                            E1X = e1.x,
                            E1Y = e1.y,
                            E1Z = e1.z,
                            E2X = e2.x,
                            E2Y = e2.y,
                            E2Z = e2.z,
                        },
                    });
                }
            }

            private static void BuildRecursive(
                TriBuildInfo[] infos,
                BvhNode[] nodes,
                BvhTri[] orderedTris,
                int first,
                int count,
                int depth,
                ref int nodeCount)
            {
                int nodeIdx = nodeCount++;

                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                float cMinX = float.MaxValue, cMinY = float.MaxValue, cMinZ = float.MaxValue;
                float cMaxX = float.MinValue, cMaxY = float.MinValue, cMaxZ = float.MinValue;

                int end = first + count;
                for (int i = first; i < end; i++)
                {
                    ref readonly TriBuildInfo info = ref infos[i];
                    if (info.MinX < minX) minX = info.MinX;
                    if (info.MinY < minY) minY = info.MinY;
                    if (info.MinZ < minZ) minZ = info.MinZ;
                    if (info.MaxX > maxX) maxX = info.MaxX;
                    if (info.MaxY > maxY) maxY = info.MaxY;
                    if (info.MaxZ > maxZ) maxZ = info.MaxZ;

                    if (info.Cx < cMinX) cMinX = info.Cx;
                    if (info.Cy < cMinY) cMinY = info.Cy;
                    if (info.Cz < cMinZ) cMinZ = info.Cz;
                    if (info.Cx > cMaxX) cMaxX = info.Cx;
                    if (info.Cy > cMaxY) cMaxY = info.Cy;
                    if (info.Cz > cMaxZ) cMaxZ = info.Cz;
                }

                nodes[nodeIdx].MinX = minX;
                nodes[nodeIdx].MinY = minY;
                nodes[nodeIdx].MinZ = minZ;
                nodes[nodeIdx].MaxX = maxX;
                nodes[nodeIdx].MaxY = maxY;
                nodes[nodeIdx].MaxZ = maxZ;

                if (count <= k_LeafTriLimit || depth >= k_MaxDepth)
                {
                    for (int i = first; i < end; i++)
                        orderedTris[i] = infos[i].Tri;
                    nodes[nodeIdx].FirstOrRight = first;
                    nodes[nodeIdx].Count = count;
                    return;
                }

                float extX = cMaxX - cMinX;
                float extY = cMaxY - cMinY;
                float extZ = cMaxZ - cMinZ;
                int axis = 0;
                float maxExt = extX;
                if (extY > maxExt) { axis = 1; maxExt = extY; }
                if (extZ > maxExt) { axis = 2; maxExt = extZ; }

                int mid;
                if (maxExt <= 1e-7f)
                {
                    mid = first + (count >> 1);
                }
                else
                {
                    float pivot = axis == 0
                        ? 0.5f * (cMinX + cMaxX)
                        : (axis == 1 ? 0.5f * (cMinY + cMaxY) : 0.5f * (cMinZ + cMaxZ));
                    mid = PartitionByAxis(infos, first, count, axis, pivot);
                    if (mid <= first || mid >= end)
                        mid = first + (count >> 1);
                }

                // Pre-order DFS: left child sits immediately at nodeIdx + 1.
                BuildRecursive(infos, nodes, orderedTris, first, mid - first, depth + 1, ref nodeCount);
                int rightIdx = nodeCount;
                BuildRecursive(infos, nodes, orderedTris, mid, end - mid, depth + 1, ref nodeCount);

                nodes[nodeIdx].FirstOrRight = rightIdx;
                nodes[nodeIdx].Count = 0;
            }

            private static int PartitionByAxis(TriBuildInfo[] infos, int first, int count, int axis, float pivot)
            {
                int i = first;
                int j = first + count - 1;
                while (i <= j)
                {
                    float c = axis == 0 ? infos[i].Cx : (axis == 1 ? infos[i].Cy : infos[i].Cz);
                    if (c < pivot)
                    {
                        i++;
                    }
                    else
                    {
                        TriBuildInfo tmp = infos[i];
                        infos[i] = infos[j];
                        infos[j] = tmp;
                        j--;
                    }
                }

                return i;
            }

            private static bool RayIntersectsAabb(
                in BvhNode node,
                float ox, float oy, float oz,
                float invDx, float invDy, float invDz,
                float rayTMin,
                out float hitTMin)
            {
                float tx1 = (node.MinX - ox) * invDx;
                float tx2 = (node.MaxX - ox) * invDx;
                float tMin = tx1 < tx2 ? tx1 : tx2;
                float tMax = tx1 < tx2 ? tx2 : tx1;

                float ty1 = (node.MinY - oy) * invDy;
                float ty2 = (node.MaxY - oy) * invDy;
                float tyMin = ty1 < ty2 ? ty1 : ty2;
                float tyMax = ty1 < ty2 ? ty2 : ty1;
                if (tyMin > tMin) tMin = tyMin;
                if (tyMax < tMax) tMax = tyMax;

                float tz1 = (node.MinZ - oz) * invDz;
                float tz2 = (node.MaxZ - oz) * invDz;
                float tzMin = tz1 < tz2 ? tz1 : tz2;
                float tzMax = tz1 < tz2 ? tz2 : tz1;
                if (tzMin > tMin) tMin = tzMin;
                if (tzMax < tMax) tMax = tzMax;

                if (rayTMin > tMin) tMin = rayTMin;
                hitTMin = tMin;
                return tMax >= tMin;
            }

            public bool AnyHit(
                float ox, float oy, float oz,
                float dx, float dy, float dz,
                float invDx, float invDy, float invDz,
                float rayTMin,
                int[] stack)
            {
                if (m_NodeCount == 0)
                    return false;

                if (!RayIntersectsAabb(in m_Nodes[0], ox, oy, oz, invDx, invDy, invDz, rayTMin, out _))
                    return false;

                int sp = 0;
                int nodeIdx = 0;
                while (true)
                {
                    ref readonly BvhNode node = ref m_Nodes[nodeIdx];
                    if (node.Count > 0)
                    {
                        int first = node.FirstOrRight;
                        int end = first + node.Count;
                        for (int i = first; i < end; i++)
                        {
                            ref readonly BvhTri tri = ref m_Tris[i];
                            float pvecX = dy * tri.E2Z - dz * tri.E2Y;
                            float pvecY = dz * tri.E2X - dx * tri.E2Z;
                            float pvecZ = dx * tri.E2Y - dy * tri.E2X;
                            float det = tri.E1X * pvecX + tri.E1Y * pvecY + tri.E1Z * pvecZ;
                            if (det > -1e-8f && det < 1e-8f)
                                continue;

                            float invDet = 1.0f / det;
                            float tvecX = ox - tri.V0X;
                            float tvecY = oy - tri.V0Y;
                            float tvecZ = oz - tri.V0Z;
                            float u = (tvecX * pvecX + tvecY * pvecY + tvecZ * pvecZ) * invDet;
                            if (u < 0.0f || u > 1.0f)
                                continue;

                            float qvecX = tvecY * tri.E1Z - tvecZ * tri.E1Y;
                            float qvecY = tvecZ * tri.E1X - tvecX * tri.E1Z;
                            float qvecZ = tvecX * tri.E1Y - tvecY * tri.E1X;
                            float v = (dx * qvecX + dy * qvecY + dz * qvecZ) * invDet;
                            if (v < 0.0f || u + v > 1.0f)
                                continue;

                            float t = (tri.E2X * qvecX + tri.E2Y * qvecY + tri.E2Z * qvecZ) * invDet;
                            if (t > rayTMin)
                                return true;
                        }

                        if (sp == 0)
                            return false;
                        nodeIdx = stack[--sp];
                    }
                    else
                    {
                        int leftIdx = nodeIdx + 1;
                        int rightIdx = node.FirstOrRight;
                        bool hitL = RayIntersectsAabb(in m_Nodes[leftIdx], ox, oy, oz, invDx, invDy, invDz, rayTMin, out float tL);
                        bool hitR = RayIntersectsAabb(in m_Nodes[rightIdx], ox, oy, oz, invDx, invDy, invDz, rayTMin, out float tR);
                        if (hitL && hitR)
                        {
                            if (tL <= tR)
                            {
                                if (sp < stack.Length)
                                    stack[sp++] = rightIdx;
                                nodeIdx = leftIdx;
                            }
                            else
                            {
                                if (sp < stack.Length)
                                    stack[sp++] = leftIdx;
                                nodeIdx = rightIdx;
                            }
                        }
                        else if (hitL)
                        {
                            nodeIdx = leftIdx;
                        }
                        else if (hitR)
                        {
                            nodeIdx = rightIdx;
                        }
                        else
                        {
                            if (sp == 0)
                                return false;
                            nodeIdx = stack[--sp];
                        }
                    }
                }
            }
        }

        private static Color32[] BakeOmniInternal(
            Vector3[] vertices,
            Vector3[] normals,
            bool hasValidNormals,
            Vector2[] sdfUvs,
            int[] triangles,
            in ToonFaceSdfLandmarks landmarks,
            in ToonFaceSdfBakeOptions options,
            Texture2D optionalTopSweepOverrideMap,
            Texture2D optionalBottomSweepOverrideMap,
            Mesh[] optionalExtraOccluderMeshes,
            out int omniRes)
        {
            omniRes = options.OmniResolution > 0 ? Mathf.Clamp(options.OmniResolution, 64, 1024) : 512;
            int pixelCount = omniRes * omniRes;
            float resScale512 = omniRes / 512.0f;

            Vector3 fwdOS = SafeNormalize(landmarks.DetectedFaceForwardOS, Vector3.forward);
            Vector3 rightOS = SafeNormalize(landmarks.DetectedFaceRightOS, Vector3.right);
            Vector3 upOS = SafeNormalize(landmarks.DetectedFaceUpOS, Vector3.up);

            // Extract extra occluder mesh buffers on main thread before Parallel.For
            List<(Vector3[] verts, int[] tris)> extraOccluders = null;
            if (optionalExtraOccluderMeshes != null && optionalExtraOccluderMeshes.Length > 0)
            {
                extraOccluders = new List<(Vector3[], int[])>(optionalExtraOccluderMeshes.Length);
                for (int i = 0; i < optionalExtraOccluderMeshes.Length; i++)
                {
                    Mesh m = optionalExtraOccluderMeshes[i];
                    if (m == null)
                        continue;
                    Vector3[] ev = m.vertices;
                    int[] et = m.triangles;
                    if (ev != null && ev.Length > 0 && et != null && et.Length >= 3)
                        extraOccluders.Add((ev, et));
                }
            }

            // Read optional artist override maps on main thread before Parallel.For
            float[] topOverride = optionalTopSweepOverrideMap != null
                ? SampleGrayscaleResized(optionalTopSweepOverrideMap, omniRes)
                : null;
            float[] botOverride = optionalBottomSweepOverrideMap != null
                ? SampleGrayscaleResized(optionalBottomSweepOverrideMap, omniRes)
                : null;

            // 1. Rasterize UV G-buffer (positionOS, normalOS, validMask) + fit head ellipsoid proxy
            var validMask = new byte[pixelCount];
            var posOS = new Vector3[pixelCount];
            var normOS = new Vector3[pixelCount];
            RasterizeFaceGBuffer(
                omniRes,
                vertices,
                normals,
                hasValidNormals,
                sdfUvs,
                triangles,
                fwdOS,
                validMask,
                posOS,
                normOS);

            HeadEllipsoidProxy ellipsoid = FitHeadEllipsoid(vertices, rightOS, upOS, fwdOS, out float meshDiag);
            float stylizeSmooth = Mathf.Clamp01(options.StylizeNormalSmoothness);
            float rayNormalBias = Mathf.Max(meshDiag * 0.0018f, 1e-5f);
            float rayTMin = Mathf.Max(meshDiag * 0.0005f, 1e-5f);

            // 2. Build flat-array BVH (zero per-ray allocations during traversal)
            FlatBvh bvh = FlatBvh.Build(vertices, triangles, extraOccluders);

            // 3. Precompute sagittal top/bottom meridian directions and Fibonacci bent-normal directions
            int meridianCount = options.MeridianAngleSamples > 0
                ? Mathf.Clamp(options.MeridianAngleSamples, 9, 129)
                : 49;
            int bentCount = options.BentNormalSamples > 0
                ? Mathf.Clamp(options.BentNormalSamples, 32, 512)
                : 192;

            var topDirsOS = new Vector3[meridianCount];
            var topInvDirsOS = new Vector3[meridianCount];
            var botDirsOS = new Vector3[meridianCount];
            var botInvDirsOS = new Vector3[meridianCount];
            for (int k = 0; k < meridianCount; k++)
            {
                float lu = (float)k / (meridianCount - 1);
                float f = Mathf.Sqrt(Mathf.Max(1.0f - lu * lu, 0.0f));
                Vector3 td = SafeNormalize(upOS * lu + fwdOS * f, fwdOS);
                Vector3 bd = SafeNormalize(upOS * (-lu) + fwdOS * f, fwdOS);
                topDirsOS[k] = td;
                topInvDirsOS[k] = SafeReciprocalDir(td);
                botDirsOS[k] = bd;
                botInvDirsOS[k] = SafeReciprocalDir(bd);
            }

            var bentDirsOS = new Vector3[bentCount];
            var bentInvDirsOS = new Vector3[bentCount];
            BuildFibonacciDirectionsOS(bentCount, rightOS, upOS, fwdOS, bentDirsOS, bentInvDirsOS);

            // 4. Parallel raytracing across valid face texels: dual-meridian sweep + cosine-weighted bent normal
            var topLitFrac = new float[pixelCount];
            var botLitFrac = new float[pixelCount];
            var topPoleLit = new byte[pixelCount];
            var botPoleLit = new byte[pixelCount];
            var bentX = new float[pixelCount];
            var bentY = new float[pixelCount];
            var bentZ = new float[pixelCount];

            int localOmniRes = omniRes;
            float invMeridianSteps = 1.0f / (meridianCount - 1);
            float bentEllipBlend = stylizeSmooth * 0.5f;

            Parallel.For(
                0,
                localOmniRes,
                () => new int[64],
                (y, _, stack) =>
                {
                    int row = y * localOmniRes;
                    for (int x = 0; x < localOmniRes; x++)
                    {
                        int idx = row + x;
                        if (validMask[idx] == 0)
                            continue;

                        Vector3 p = posOS[idx];
                        Vector3 nMesh = normOS[idx];
                        Vector3 nEllipHS = EvaluateHeadEllipsoidNormalHS(p, nMesh, rightOS, upOS, fwdOS, in ellipsoid);
                        Vector3 nEllipOS = rightOS * nEllipHS.x + upOS * nEllipHS.y + fwdOS * nEllipHS.z;
                        Vector3 nStylizedOS = SafeNormalize(Vector3.Lerp(nMesh, nEllipOS, stylizeSmooth), nEllipOS);

                        float ox = p.x + nMesh.x * rayNormalBias;
                        float oy = p.y + nMesh.y * rayNormalBias;
                        float oz = p.z + nMesh.z * rayNormalBias;

                        // Shared k=0 (lu = 0, exact front) visibility
                        Vector3 d0 = topDirsOS[0];
                        Vector3 inv0 = topInvDirsOS[0];
                        bool vis0 = (nStylizedOS.x * d0.x + nStylizedOS.y * d0.y + nStylizedOS.z * d0.z) > 0.0f
                            && !bvh.AnyHit(ox, oy, oz, d0.x, d0.y, d0.z, inv0.x, inv0.y, inv0.z, rayTMin, stack);

                        float topSum = vis0 ? 0.5f : 0.0f;
                        float botSum = vis0 ? 0.5f : 0.0f;
                        bool topPole = false;
                        bool botPole = false;

                        for (int k = 1; k < meridianCount; k++)
                        {
                            float w = (k == meridianCount - 1) ? 0.5f : 1.0f;

                            Vector3 td = topDirsOS[k];
                            float tDot = nStylizedOS.x * td.x + nStylizedOS.y * td.y + nStylizedOS.z * td.z;
                            if (tDot > 0.0f)
                            {
                                Vector3 tInv = topInvDirsOS[k];
                                if (!bvh.AnyHit(ox, oy, oz, td.x, td.y, td.z, tInv.x, tInv.y, tInv.z, rayTMin, stack))
                                {
                                    topSum += w;
                                    if (k == meridianCount - 1)
                                        topPole = true;
                                }
                            }

                            Vector3 bd = botDirsOS[k];
                            float bDot = nStylizedOS.x * bd.x + nStylizedOS.y * bd.y + nStylizedOS.z * bd.z;
                            if (bDot > 0.0f)
                            {
                                Vector3 bInv = botInvDirsOS[k];
                                if (!bvh.AnyHit(ox, oy, oz, bd.x, bd.y, bd.z, bInv.x, bInv.y, bInv.z, rayTMin, stack))
                                {
                                    botSum += w;
                                    if (k == meridianCount - 1)
                                        botPole = true;
                                }
                            }
                        }

                        topLitFrac[idx] = topSum * invMeridianSteps;
                        botLitFrac[idx] = botSum * invMeridianSteps;
                        topPoleLit[idx] = topPole ? (byte)1 : (byte)0;
                        botPoleLit[idx] = botPole ? (byte)1 : (byte)0;

                        // Cosine-weighted unoccluded bent normal over Fibonacci sphere
                        float accX = 0.0f, accY = 0.0f, accZ = 0.0f;
                        float wAcc = 0.0f;
                        for (int k = 0; k < bentCount; k++)
                        {
                            Vector3 d = bentDirsOS[k];
                            float ndotl = nStylizedOS.x * d.x + nStylizedOS.y * d.y + nStylizedOS.z * d.z;
                            if (ndotl <= 1e-4f)
                                continue;

                            Vector3 inv = bentInvDirsOS[k];
                            if (!bvh.AnyHit(ox, oy, oz, d.x, d.y, d.z, inv.x, inv.y, inv.z, rayTMin, stack))
                            {
                                accX += d.x * ndotl;
                                accY += d.y * ndotl;
                                accZ += d.z * ndotl;
                                wAcc += ndotl;
                            }
                        }

                        Vector3 nBentOS = wAcc > 1e-5f
                            ? SafeNormalize(new Vector3(accX, accY, accZ), nStylizedOS)
                            : nStylizedOS;

                        Vector3 nBentHS = new Vector3(
                            Vector3.Dot(nBentOS, rightOS),
                            Vector3.Dot(nBentOS, upOS),
                            Vector3.Dot(nBentOS, fwdOS));
                        nBentHS = SafeNormalize(Vector3.Lerp(nBentHS, nEllipHS, bentEllipBlend), Vector3.forward);
                        bentX[idx] = nBentHS.x;
                        bentY[idx] = nBentHS.y;
                        bentZ[idx] = nBentHS.z;
                    }

                    return stack;
                },
                _ => { });

            // 5. Convert meridian sweeps to [0.02, 0.98] SDF with exact 0.78 pole threshold & Chamfer EDT margins
            float[] chSt = BuildSweepSdfFromMeridian(omniRes, validMask, topLitFrac, topPoleLit);
            float[] chSb = BuildSweepSdfFromMeridian(omniRes, validMask, botLitFrac, botPoleLit);

            // 6. Anime Beauty Softening around orbital under-eye and under-nose regions
            ApplyOmniBeautySoftening(
                omniRes,
                validMask,
                in landmarks,
                Mathf.Clamp01(options.UnderEyeBeautySoften),
                Mathf.Clamp01(options.UnderNoseBeautySoften),
                chSt,
                chSb);

            // 7. Detect exterior background vs enclosed interior holes (eye sockets, mouth) and harmonically inpaint holes
            byte[] exterior = FloodFillExteriorMask(validMask, omniRes);
            InpaintEnclosedHolesHarmonic(omniRes, validMask, exterior, chSt, chSb, bentX, bentY, bentZ);

            // 8. Dilate filled face region outward across pad margin so UV seams never bleed black
            int padPx = Mathf.Max(2, Mathf.RoundToInt(options.MaskPadPixelsAt1024 * (omniRes / 1024.0f)));
            DilateOmniExterior(omniRes, exterior, padPx, chSt, chSb, bentX, bentY, bentZ);

            // 9. Symmetrize S_top_sw and S_bot_sw across uNose (matching R channel bilateral symmetry)
            float uNose = landmarks.NoseHighlightCenterUV.x;
            SymmetrizeChannelAcrossU(chSt, omniRes, uNose);
            SymmetrizeChannelAcrossU(chSb, omniRes, uNose);

            // 10. Optional artist Top/Bottom override map blending
            float overrideBlend = Mathf.Clamp01(options.OmniOverrideBlendWeight);
            if (topOverride != null && overrideBlend > 0.0f)
            {
                for (int i = 0; i < pixelCount; i++)
                    chSt[i] = Mathf.Clamp(Mathf.Lerp(chSt[i], topOverride[i], overrideBlend), 0.02f, 0.98f);
            }
            if (botOverride != null && overrideBlend > 0.0f)
            {
                for (int i = 0; i < pixelCount; i++)
                    chSb[i] = Mathf.Clamp(Mathf.Lerp(chSb[i], botOverride[i], overrideBlend), 0.02f, 0.98f);
            }

            // 11. Gentle Gaussian blur for silky cel contours & smooth bent normals
            float sigmaOmni = Mathf.Max(0.0f, options.OmniBlurSigmaAt512 * resScale512);
            if (sigmaOmni > 0.15f)
            {
                GaussianBlurSeparable(chSt, omniRes, sigmaOmni);
                GaussianBlurSeparable(chSb, omniRes, sigmaOmni);
                float sigmaBent = sigmaOmni * 0.75f;
                if (sigmaBent > 0.15f)
                {
                    GaussianBlurSeparable(bentX, omniRes, sigmaBent);
                    GaussianBlurSeparable(bentY, omniRes, sigmaBent);
                    GaussianBlurSeparable(bentZ, omniRes, sigmaBent);
                }
            }

            // 12. Pack RGBA8 UNorm (R=S_top_sw, G=S_bot_sw, B/A=OctEncode(N_bentHS))
            var omniPixels = new Color32[pixelCount];
            for (int i = 0; i < pixelCount; i++)
            {
                Vector3 nb = SafeNormalize(new Vector3(bentX[i], bentY[i], bentZ[i]), Vector3.forward);
                Vector2 oct = OctEncodeNormal(nb);
                omniPixels[i] = new Color32(
                    FloatToByte(Mathf.Clamp(chSt[i], 0.02f, 0.98f)),
                    FloatToByte(Mathf.Clamp(chSb[i], 0.02f, 0.98f)),
                    FloatToByte(oct.x),
                    FloatToByte(oct.y));
            }

            return omniPixels;
        }

        private static void RasterizeFaceGBuffer(
            int res,
            Vector3[] vertices,
            Vector3[] normals,
            bool hasValidNormals,
            Vector2[] sdfUvs,
            int[] triangles,
            Vector3 fallbackFwdOS,
            byte[] validMask,
            Vector3[] outPosOS,
            Vector3[] outNormOS)
        {
            int n = res * res;
            var weightSum = new float[n];
            float scale = res - 1;
            int vCount = vertices.Length;

            for (int ti = 0; ti + 2 < triangles.Length; ti += 3)
            {
                int i0 = triangles[ti];
                int i1 = triangles[ti + 1];
                int i2 = triangles[ti + 2];
                if ((uint)i0 >= (uint)vCount || (uint)i1 >= (uint)vCount || (uint)i2 >= (uint)vCount)
                    continue;

                Vector2 a = sdfUvs[i0] * scale;
                Vector2 b = sdfUvs[i1] * scale;
                Vector2 c = sdfUvs[i2] * scale;

                int minX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), 0, res - 1);
                int maxX = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))), 0, res - 1);
                int minY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), 0, res - 1);
                int maxY = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))), 0, res - 1);

                float area = EdgeFunc(a, b, c);
                if (Mathf.Abs(area) < 1e-5f)
                    continue;
                float invArea = 1.0f / area;

                Vector3 p0 = vertices[i0];
                Vector3 p1 = vertices[i1];
                Vector3 p2 = vertices[i2];

                Vector3 n0, n1, n2;
                if (hasValidNormals)
                {
                    n0 = normals[i0];
                    n1 = normals[i1];
                    n2 = normals[i2];
                }
                else
                {
                    Vector3 faceN = SafeNormalize(Vector3.Cross(p1 - p0, p2 - p0), fallbackFwdOS);
                    n0 = faceN;
                    n1 = faceN;
                    n2 = faceN;
                }

                for (int y = minY; y <= maxY; y++)
                {
                    int row = y * res;
                    float py = y + 0.5f;
                    for (int x = minX; x <= maxX; x++)
                    {
                        var p = new Vector2(x + 0.5f, py);
                        float w0 = EdgeFunc(b, c, p) * invArea;
                        float w1 = EdgeFunc(c, a, p) * invArea;
                        float w2 = 1.0f - w0 - w1;
                        if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f)
                            continue;

                        int idx = row + x;
                        validMask[idx] = 1;
                        outPosOS[idx] += p0 * w0 + p1 * w1 + p2 * w2;
                        outNormOS[idx] += n0 * w0 + n1 * w1 + n2 * w2;
                        weightSum[idx] += 1.0f;
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                float w = weightSum[i];
                if (w > 0.0f)
                {
                    outPosOS[i] *= (1.0f / w);
                    outNormOS[i] = SafeNormalize(outNormOS[i], fallbackFwdOS);
                }
            }
        }

        private static HeadEllipsoidProxy FitHeadEllipsoid(
            Vector3[] vertices,
            Vector3 rightOS,
            Vector3 upOS,
            Vector3 fwdOS,
            out float meshDiag)
        {
            float minR = float.MaxValue, maxR = float.MinValue;
            float minU = float.MaxValue, maxU = float.MinValue;
            float minF = float.MaxValue, maxF = float.MinValue;

            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 v = vertices[i];
                float r = Vector3.Dot(v, rightOS);
                float u = Vector3.Dot(v, upOS);
                float f = Vector3.Dot(v, fwdOS);
                if (r < minR) minR = r;
                if (r > maxR) maxR = r;
                if (u < minU) minU = u;
                if (u > maxU) maxU = u;
                if (f < minF) minF = f;
                if (f > maxF) maxF = f;
            }

            float spanR = Mathf.Max(maxR - minR, 1e-4f);
            float spanU = Mathf.Max(maxU - minU, 1e-4f);
            float spanF = Mathf.Max(maxF - minF, 1e-4f);
            meshDiag = Mathf.Sqrt(spanR * spanR + spanU * spanU + spanF * spanF);

            float centerR = 0.5f * (minR + maxR);
            float centerU = 0.5f * (minU + maxU);
            float radR = Mathf.Max(0.5f * spanR * 1.12f, 1e-4f);
            float radU = Mathf.Max(0.5f * spanU * 1.12f, 1e-4f);

            bool isOpenFaceCap = spanF < 0.90f * spanR;
            float centerF;
            float radF;
            if (isOpenFaceCap)
            {
                centerF = minF - 0.45f * (0.5f * spanR);
                radF = Mathf.Max((maxF - centerF) * 0.95f, 0.5f * (radR + radU));
            }
            else
            {
                centerF = 0.5f * (minF + maxF);
                radF = Mathf.Max(0.5f * spanF, 1e-4f);
            }

            return new HeadEllipsoidProxy
            {
                CenterR = centerR,
                CenterU = centerU,
                CenterF = centerF,
                InvRadRSq = 1.0f / (radR * radR),
                InvRadUSq = 1.0f / (radU * radU),
                InvRadFSq = 1.0f / (radF * radF),
                MinForwardOffset = 0.06f * radF,
                IsOpenFaceCap = isOpenFaceCap,
            };
        }

        private static Vector3 EvaluateHeadEllipsoidNormalHS(
            Vector3 posOS,
            Vector3 normOS,
            Vector3 rightOS,
            Vector3 upOS,
            Vector3 fwdOS,
            in HeadEllipsoidProxy ellip)
        {
            float dr = Vector3.Dot(posOS, rightOS) - ellip.CenterR;
            float du = Vector3.Dot(posOS, upOS) - ellip.CenterU;
            float df = Vector3.Dot(posOS, fwdOS) - ellip.CenterF;
            if (ellip.IsOpenFaceCap || Vector3.Dot(normOS, fwdOS) > -0.15f)
                df = Mathf.Max(df, ellip.MinForwardOffset);

            return SafeNormalize(
                new Vector3(dr * ellip.InvRadRSq, du * ellip.InvRadUSq, df * ellip.InvRadFSq),
                Vector3.forward);
        }

        private static void BuildFibonacciDirectionsOS(
            int count,
            Vector3 rightOS,
            Vector3 upOS,
            Vector3 fwdOS,
            Vector3[] dirsOS,
            Vector3[] invDirsOS)
        {
            const float goldenAngle = 2.39996322972865332f; // pi * (3 - sqrt(5))
            float invCount = 1.0f / count;
            for (int i = 0; i < count; i++)
            {
                float y = 1.0f - 2.0f * (i + 0.5f) * invCount;
                float r = Mathf.Sqrt(Mathf.Max(1.0f - y * y, 0.0f));
                float theta = goldenAngle * i;
                float hx = Mathf.Cos(theta) * r;
                float hz = Mathf.Sin(theta) * r;
                Vector3 dOS = SafeNormalize(rightOS * hx + upOS * y + fwdOS * hz, fwdOS);
                dirsOS[i] = dOS;
                invDirsOS[i] = SafeReciprocalDir(dOS);
            }
        }

        private static Vector3 SafeReciprocalDir(Vector3 dir)
        {
            const float kSafeLarge = 1e20f;
            return new Vector3(
                Mathf.Abs(dir.x) > 1e-8f ? 1.0f / dir.x : (dir.x >= 0.0f ? kSafeLarge : -kSafeLarge),
                Mathf.Abs(dir.y) > 1e-8f ? 1.0f / dir.y : (dir.y >= 0.0f ? kSafeLarge : -kSafeLarge),
                Mathf.Abs(dir.z) > 1e-8f ? 1.0f / dir.z : (dir.z >= 0.0f ? kSafeLarge : -kSafeLarge));
        }

        private static float[] BuildSweepSdfFromMeridian(
            int res,
            byte[] validMask,
            float[] litFrac,
            byte[] poleLit)
        {
            int n = res * res;
            const int inf = 1_000_000;

            var distToShadow = new int[n];
            var distToLit = new int[n];
            for (int i = 0; i < n; i++)
            {
                bool valid = validMask[i] != 0;
                // Only valid shadowed face texels seed distToShadow so forehead top UV edges never pull down to 0.78.
                distToShadow[i] = (valid && poleLit[i] == 0) ? 0 : inf;
                distToLit[i] = (valid && litFrac[i] > 1e-4f) ? 0 : inf;
            }

            RunChamferDistance34(distToShadow, res);
            RunChamferDistance34(distToLit, res);

            float marginSpanPx = Mathf.Max(8.0f, res * 0.14f);
            float invMarginSpan = 1.0f / marginSpanPx;
            const float kInvThree = 1.0f / 3.0f;

            var sdf = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (validMask[i] == 0)
                {
                    sdf[i] = OmniPoleThreshold;
                    continue;
                }

                if (poleLit[i] != 0)
                {
                    float distPx = distToShadow[i] >= inf ? marginSpanPx : distToShadow[i] * kInvThree;
                    float marginT = Mathf.Clamp01(distPx * invMarginSpan);
                    sdf[i] = OmniPoleThreshold + 0.20f * marginT; // (0.78, 0.98]
                }
                else if (litFrac[i] <= 1e-4f)
                {
                    float distPx = distToLit[i] >= inf ? marginSpanPx : distToLit[i] * kInvThree;
                    float darkT = Mathf.Clamp01(distPx * invMarginSpan);
                    sdf[i] = Mathf.Lerp(0.06f, 0.02f, darkT); // [0.02, 0.08]
                }
                else
                {
                    sdf[i] = Mathf.Clamp(litFrac[i] * OmniPoleThreshold, 0.02f, OmniPoleThreshold - 0.001f);
                }
            }

            return sdf;
        }

        private static void ApplyOmniBeautySoftening(
            int res,
            byte[] validMask,
            in ToonFaceSdfLandmarks landmarks,
            float underEyeSoften,
            float underNoseSoften,
            float[] chSt,
            float[] chSb)
        {
            if (underEyeSoften <= 1e-4f && underNoseSoften <= 1e-4f)
                return;

            float uNose = landmarks.NoseHighlightCenterUV.x;
            float vNose = landmarks.NosePeakUV.y;
            float vMouth = landmarks.MouthLineUV.y;
            float vEyeCenter = Mathf.Clamp(vNose + 0.085f, 0.10f, 0.92f);
            float vUnderNoseCenter = Mathf.Lerp(vMouth, vNose, 0.58f);
            float underNoseHalfH = Mathf.Max((vNose - vMouth) * 0.45f, 0.045f);
            float invResMinus1 = 1.0f / (res - 1);

            for (int y = 0; y < res; y++)
            {
                float v = y * invResMinus1;
                int row = y * res;

                float eyeDy = (v - vEyeCenter) / 0.068f;
                float eyeVy = Mathf.Exp(-0.5f * eyeDy * eyeDy);

                float noseDy = (v - vUnderNoseCenter) / underNoseHalfH;
                float noseVy = Mathf.Exp(-0.5f * noseDy * noseDy);

                float upNoseDy = (v - (vNose + 0.025f)) / 0.055f;
                float upNoseVy = Mathf.Exp(-0.5f * upNoseDy * upNoseDy);

                for (int x = 0; x < res; x++)
                {
                    int idx = row + x;
                    if (validMask[idx] == 0)
                        continue;

                    float u = x * invResMinus1;
                    float absDu = Mathf.Abs(u - uNose);

                    if (underEyeSoften > 1e-4f && eyeVy > 1e-3f)
                    {
                        // Symmetric orbital / under-eye ROI centered at uNose +/- 0.145
                        float eyeDx = (absDu - 0.145f) / 0.095f;
                        float wEye = eyeVy * Mathf.Exp(-0.5f * eyeDx * eyeDx);
                        if (wEye > 1e-3f)
                        {
                            float cleanTop = Mathf.Max(chSt[idx], 0.72f);
                            chSt[idx] = Mathf.Lerp(chSt[idx], cleanTop, wEye * underEyeSoften * 0.85f);

                            float cleanBot = Mathf.Max(chSb[idx], 0.64f);
                            chSb[idx] = Mathf.Lerp(chSb[idx], cleanBot, wEye * underEyeSoften * 0.35f);
                        }
                    }

                    if (underNoseSoften > 1e-4f && absDu < 0.22f)
                    {
                        float noseDx = absDu / 0.075f;
                        float noseVx = Mathf.Exp(-0.5f * noseDx * noseDx);
                        float wUnderNose = noseVy * noseVx;
                        if (wUnderNose > 1e-3f)
                        {
                            float cleanTop = Mathf.Max(chSt[idx], 0.68f);
                            chSt[idx] = Mathf.Lerp(chSt[idx], cleanTop, wUnderNose * underNoseSoften * 0.80f);
                        }

                        float wUpNose = upNoseVy * noseVx;
                        if (wUpNose > 1e-3f)
                        {
                            float cleanBot = Mathf.Max(chSb[idx], 0.66f);
                            chSb[idx] = Mathf.Lerp(chSb[idx], cleanBot, wUpNose * underNoseSoften * 0.40f);
                        }
                    }
                }
            }
        }

        private static byte[] FloodFillExteriorMask(byte[] solidMask, int res)
        {
            int n = res * res;
            var exterior = new byte[n];
            var queue = new int[n];
            int head = 0, tail = 0;

            void TrySeed(int idx)
            {
                if (solidMask[idx] == 0 && exterior[idx] == 0)
                {
                    exterior[idx] = 1;
                    queue[tail++] = idx;
                }
            }

            for (int x = 0; x < res; x++)
            {
                TrySeed(x);
                TrySeed((res - 1) * res + x);
            }
            for (int y = 1; y < res - 1; y++)
            {
                TrySeed(y * res);
                TrySeed(y * res + (res - 1));
            }

            while (head < tail)
            {
                int cur = queue[head++];
                int cx = cur % res;
                int cy = cur / res;
                if (cx > 0) TrySeed(cur - 1);
                if (cx + 1 < res) TrySeed(cur + 1);
                if (cy > 0) TrySeed(cur - res);
                if (cy + 1 < res) TrySeed(cur + res);
            }

            return exterior;
        }

        private static void InpaintEnclosedHolesHarmonic(
            int res,
            byte[] validMask,
            byte[] exterior,
            float[] chSt,
            float[] chSb,
            float[] bentX,
            float[] bentY,
            float[] bentZ)
        {
            int n = res * res;
            int holeCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (validMask[i] == 0 && exterior[i] == 0)
                    holeCount++;
            }

            if (holeCount == 0)
                return;

            var holeIndices = new int[holeCount];
            int write = 0;
            for (int i = 0; i < n; i++)
            {
                if (validMask[i] == 0 && exterior[i] == 0)
                    holeIndices[write++] = i;
            }

            // Initialize each enclosed hole pixel from nearest valid face pixel (per-hole warm start)
            // so separate holes (left eye, right eye, mouth) start near their own surrounding skin values.
            const int inf = 1_000_000;
            var dist = new int[n];
            var nearest = new int[n];
            for (int i = 0; i < n; i++)
            {
                if (validMask[i] != 0)
                {
                    dist[i] = 0;
                    nearest[i] = i;
                }
                else
                {
                    dist[i] = inf;
                    nearest[i] = -1;
                }
            }

            RunChamferNearest34(dist, nearest, res);

            for (int h = 0; h < holeCount; h++)
            {
                int idx = holeIndices[h];
                int src = nearest[idx];
                if (src >= 0)
                {
                    chSt[idx] = chSt[src];
                    chSb[idx] = chSb[src];
                    bentX[idx] = bentX[src];
                    bentY[idx] = bentY[src];
                    bentZ[idx] = bentZ[src];
                }
                else
                {
                    chSt[idx] = OmniPoleThreshold;
                    chSb[idx] = OmniPoleThreshold;
                    bentX[idx] = 0.0f;
                    bentY[idx] = 0.0f;
                    bentZ[idx] = 1.0f;
                }
            }

            // 48 SOR + 16 Gauss-Seidel harmonic Laplacian iterations:
            // fast global convergence across large eye sockets + strict discrete maximum principle (no overshoot).
            const int sorIters = 48;
            const int gsIters = 16;
            const float omega = 1.60f;
            for (int iter = 0; iter < sorIters + gsIters; iter++)
            {
                float w = iter < sorIters ? omega : 1.0f;
                for (int h = 0; h < holeCount; h++)
                {
                    int idx = holeIndices[h];
                    int left = idx - 1;
                    int right = idx + 1;
                    int down = idx - res;
                    int up = idx + res;

                    float avgSt = 0.25f * (chSt[left] + chSt[right] + chSt[down] + chSt[up]);
                    float avgSb = 0.25f * (chSb[left] + chSb[right] + chSb[down] + chSb[up]);
                    float avgBx = 0.25f * (bentX[left] + bentX[right] + bentX[down] + bentX[up]);
                    float avgBy = 0.25f * (bentY[left] + bentY[right] + bentY[down] + bentY[up]);
                    float avgBz = 0.25f * (bentZ[left] + bentZ[right] + bentZ[down] + bentZ[up]);

                    chSt[idx] += w * (avgSt - chSt[idx]);
                    chSb[idx] += w * (avgSb - chSb[idx]);
                    bentX[idx] += w * (avgBx - bentX[idx]);
                    bentY[idx] += w * (avgBy - bentY[idx]);
                    bentZ[idx] += w * (avgBz - bentZ[idx]);
                }
            }

            // Re-normalize bent normals & clamp sweep channels across holes
            for (int h = 0; h < holeCount; h++)
            {
                int idx = holeIndices[h];
                chSt[idx] = Mathf.Clamp(chSt[idx], 0.02f, 0.98f);
                chSb[idx] = Mathf.Clamp(chSb[idx], 0.02f, 0.98f);
                Vector3 nb = SafeNormalize(new Vector3(bentX[idx], bentY[idx], bentZ[idx]), Vector3.forward);
                bentX[idx] = nb.x;
                bentY[idx] = nb.y;
                bentZ[idx] = nb.z;
            }
        }

        private static void DilateOmniExterior(
            int res,
            byte[] exterior,
            int padPixels,
            float[] chSt,
            float[] chSb,
            float[] bentX,
            float[] bentY,
            float[] bentZ)
        {
            int n = res * res;
            const int inf = 1_000_000;
            var dist = new int[n];
            var nearest = new int[n];
            for (int i = 0; i < n; i++)
            {
                if (exterior[i] == 0)
                {
                    dist[i] = 0;
                    nearest[i] = i;
                }
                else
                {
                    dist[i] = inf;
                    nearest[i] = -1;
                }
            }

            RunChamferNearest34(dist, nearest, res);

            int padThresh = Math.Max(padPixels, 1) * 3;
            int fadeSpan = Math.Max(padPixels, 4) * 3;

            for (int i = 0; i < n; i++)
            {
                if (exterior[i] == 0)
                    continue;

                int src = nearest[i];
                if (src < 0)
                {
                    chSt[i] = OmniPoleThreshold;
                    chSb[i] = OmniPoleThreshold;
                    bentX[i] = 0.0f;
                    bentY[i] = 0.0f;
                    bentZ[i] = 1.0f;
                    continue;
                }

                int d = dist[i];
                if (d <= padThresh)
                {
                    chSt[i] = chSt[src];
                    chSb[i] = chSb[src];
                    bentX[i] = bentX[src];
                    bentY[i] = bentY[src];
                    bentZ[i] = bentZ[src];
                }
                else
                {
                    float fadeT = Mathf.Clamp01((float)(d - padThresh) / fadeSpan);
                    chSt[i] = Mathf.Lerp(chSt[src], OmniPoleThreshold, fadeT);
                    chSb[i] = Mathf.Lerp(chSb[src], OmniPoleThreshold, fadeT);
                    Vector3 nb = SafeNormalize(
                        Vector3.Lerp(new Vector3(bentX[src], bentY[src], bentZ[src]), Vector3.forward, fadeT),
                        Vector3.forward);
                    bentX[i] = nb.x;
                    bentY[i] = nb.y;
                    bentZ[i] = nb.z;
                }
            }
        }

        private static void SymmetrizeChannelAcrossU(float[] data, int res, float uCenter)
        {
            int n = res * res;
            var copy = new float[n];
            Array.Copy(data, copy, n);

            float centerPx = Mathf.Clamp01(uCenter) * (res - 1);
            int maxX = res - 1;

            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                for (int x = 0; x < res; x++)
                {
                    float mx = 2.0f * centerPx - x;
                    if (mx < 0.0f || mx > maxX)
                        continue;

                    int x0 = Mathf.Clamp(Mathf.FloorToInt(mx), 0, maxX);
                    int x1 = Mathf.Min(x0 + 1, maxX);
                    float tx = mx - x0;
                    float mirrored = copy[row + x0] + (copy[row + x1] - copy[row + x0]) * tx;
                    data[row + x] = 0.5f * (copy[row + x] + mirrored);
                }
            }
        }

        private static void RunChamferDistance34(int[] dist, int res)
        {
            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                for (int x = 0; x < res; x++)
                {
                    int idx = row + x;
                    int d = dist[idx];
                    if (d == 0) continue;
                    if (x > 0) d = Math.Min(d, dist[idx - 1] + 3);
                    if (y > 0)
                    {
                        d = Math.Min(d, dist[idx - res] + 3);
                        if (x > 0) d = Math.Min(d, dist[idx - res - 1] + 4);
                        if (x + 1 < res) d = Math.Min(d, dist[idx - res + 1] + 4);
                    }
                    dist[idx] = d;
                }
            }

            for (int y = res - 1; y >= 0; y--)
            {
                int row = y * res;
                for (int x = res - 1; x >= 0; x--)
                {
                    int idx = row + x;
                    int d = dist[idx];
                    if (d == 0) continue;
                    if (x + 1 < res) d = Math.Min(d, dist[idx + 1] + 3);
                    if (y + 1 < res)
                    {
                        d = Math.Min(d, dist[idx + res] + 3);
                        if (x > 0) d = Math.Min(d, dist[idx + res - 1] + 4);
                        if (x + 1 < res) d = Math.Min(d, dist[idx + res + 1] + 4);
                    }
                    dist[idx] = d;
                }
            }
        }

        private static void RunChamferNearest34(int[] dist, int[] nearest, int res)
        {
            for (int y = 0; y < res; y++)
            {
                int row = y * res;
                for (int x = 0; x < res; x++)
                {
                    int idx = row + x;
                    int d = dist[idx];
                    if (d == 0) continue;
                    int src = nearest[idx];

                    if (x > 0)
                    {
                        int nd = dist[idx - 1] + 3;
                        if (nd < d) { d = nd; src = nearest[idx - 1]; }
                    }
                    if (y > 0)
                    {
                        int nd = dist[idx - res] + 3;
                        if (nd < d) { d = nd; src = nearest[idx - res]; }
                        if (x > 0)
                        {
                            int ndDiag = dist[idx - res - 1] + 4;
                            if (ndDiag < d) { d = ndDiag; src = nearest[idx - res - 1]; }
                        }
                        if (x + 1 < res)
                        {
                            int ndDiag = dist[idx - res + 1] + 4;
                            if (ndDiag < d) { d = ndDiag; src = nearest[idx - res + 1]; }
                        }
                    }

                    dist[idx] = d;
                    nearest[idx] = src;
                }
            }

            for (int y = res - 1; y >= 0; y--)
            {
                int row = y * res;
                for (int x = res - 1; x >= 0; x--)
                {
                    int idx = row + x;
                    int d = dist[idx];
                    if (d == 0) continue;
                    int src = nearest[idx];

                    if (x + 1 < res)
                    {
                        int nd = dist[idx + 1] + 3;
                        if (nd < d) { d = nd; src = nearest[idx + 1]; }
                    }
                    if (y + 1 < res)
                    {
                        int nd = dist[idx + res] + 3;
                        if (nd < d) { d = nd; src = nearest[idx + res]; }
                        if (x > 0)
                        {
                            int ndDiag = dist[idx + res - 1] + 4;
                            if (ndDiag < d) { d = ndDiag; src = nearest[idx + res - 1]; }
                        }
                        if (x + 1 < res)
                        {
                            int ndDiag = dist[idx + res + 1] + 4;
                            if (ndDiag < d) { d = ndDiag; src = nearest[idx + res + 1]; }
                        }
                    }

                    dist[idx] = d;
                    nearest[idx] = src;
                }
            }
        }

        private static Vector4 SampleBilinearRgba(Color32[] pixels, int res, float u, float v)
        {
            float fx = Mathf.Clamp01(u) * (res - 1);
            float fy = Mathf.Clamp01(v) * (res - 1);
            int x0 = Mathf.Clamp(Mathf.FloorToInt(fx), 0, res - 1);
            int x1 = Mathf.Min(x0 + 1, res - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, res - 1);
            int y1 = Mathf.Min(y0 + 1, res - 1);
            float tx = fx - x0;
            float ty = fy - y0;

            Color32 c00 = pixels[y0 * res + x0];
            Color32 c10 = pixels[y0 * res + x1];
            Color32 c01 = pixels[y1 * res + x0];
            Color32 c11 = pixels[y1 * res + x1];

            const float kInv255 = 1.0f / 255.0f;
            float w00 = (1.0f - tx) * (1.0f - ty) * kInv255;
            float w10 = tx * (1.0f - ty) * kInv255;
            float w01 = (1.0f - tx) * ty * kInv255;
            float w11 = tx * ty * kInv255;

            return new Vector4(
                c00.r * w00 + c10.r * w10 + c01.r * w01 + c11.r * w11,
                c00.g * w00 + c10.g * w10 + c01.g * w01 + c11.g * w11,
                c00.b * w00 + c10.b * w10 + c01.b * w01 + c11.b * w11,
                c00.a * w00 + c10.a * w10 + c01.a * w01 + c11.a * w11);
        }

        private static Vector3 SafeNormalize(Vector3 v, Vector3 fallback)
        {
            float lenSq = v.x * v.x + v.y * v.y + v.z * v.z;
            if (lenSq <= 1e-12f)
                return fallback;
            float invLen = 1.0f / Mathf.Sqrt(lenSq);
            return new Vector3(v.x * invLen, v.y * invLen, v.z * invLen);
        }

        private static float EdgeFunc(Vector2 a, Vector2 b, Vector2 c)
        {
            return (c.x - a.x) * (b.y - a.y) - (c.y - a.y) * (b.x - a.x);
        }

        private static float Smoothstep(float e0, float e1, float x)
        {
            float denom = e1 - e0;
            if (Mathf.Abs(denom) < 1e-6f)
                return x >= e1 ? 1.0f : 0.0f;
            float t = Mathf.Clamp01((x - e0) / denom);
            return t * t * (3.0f - 2.0f * t);
        }

        private static byte FloatToByte(float value)
        {
            return (byte)Mathf.Clamp(Mathf.RoundToInt(value * 255.0f), 0, 255);
        }
    }
}
