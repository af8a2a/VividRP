using System;
using System.Collections.Generic;
using System.IO;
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
    }

    /// <summary>
    /// Pure C# baker for 4-channel GFL2-style Face SDF maps (<c>_FaceSDFMap</c>) and
    /// analytic nose-tip shadow slit alignment (<c>_NoseLineCenterUV</c>).
    /// </summary>
    public static class ToonFaceSdfBaker
    {
        private static readonly int s_FaceSdfMapId = Shader.PropertyToID("_FaceSDFMap");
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
        /// Bakes a complete 4-channel Linear RGBA8 UNorm GFL2-style Face SDF texture in pure C#.
        /// </summary>
        public static ToonFaceSdfBakeResult Bake(
            Mesh faceMesh,
            Texture2D faceAlbedoMap,
            Texture2D optionalBaseShadowSdfMap,
            in ToonFaceSdfBakeOptions options)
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

            return new ToonFaceSdfBakeResult
            {
                Resolution = res,
                Pixels = pixels,
                Landmarks = landmarks,
                Diagnostic = $"{detectDiag} Baked {res}x{res} RGBA8 UNorm FaceSDF.",
            };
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
            diagnostic = string.Empty;
            if (result == null || result.Pixels == null || result.Resolution <= 0)
            {
                diagnostic = "Invalid bake result.";
                return null;
            }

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

            Texture2D tempTex = result.CreateTexture("T_FaceSDF_Export");
            try
            {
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
                importer.maxTextureSize = result.Resolution;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }

            var loaded = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            diagnostic = $"Exported {result.Resolution}x{result.Resolution} Linear RGBA8 UNorm FaceSDF to '{assetPath}'.";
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
            diagnostic = $"Applied FaceSDF & _NoseLineCenterUV={landmarks.RecommendedNoseLineCenterUV} to material '{faceMaterial.name}'.";
            return true;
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
