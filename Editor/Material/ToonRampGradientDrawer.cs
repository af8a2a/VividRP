using System;
using System.Collections.Generic;
using System.IO;
using LWGUI;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Editor
{
    /// <summary>
    /// Utility for reading, extracting, rasterizing, and persisting Unity <see cref="Gradient"/>
    /// definitions into single-row or multi-row VividRP Toon Ramp Atlas PNG textures.
    /// </summary>
    public static class ToonRampGradientUtility
    {
        public const int DefaultWidth = 256;
        public const int DefaultPixelsPerRow = 4;
        private const string UserDataPrefix = "VIVID_TOON_RAMP_V1:";

        [Serializable]
        private struct SerializedColorKey
        {
            public float r, g, b, time;
        }

        [Serializable]
        private struct SerializedAlphaKey
        {
            public float alpha, time;
        }

        [Serializable]
        private sealed class SerializedGradient
        {
            public int mode;
            public SerializedColorKey[] colorKeys;
            public SerializedAlphaKey[] alphaKeys;

            public static SerializedGradient FromGradient(Gradient g)
            {
                if (g == null)
                    g = CreateDefaultPreset(0);

                var cks = g.colorKeys;
                var aks = g.alphaKeys;
                var sc = new SerializedColorKey[cks.Length];
                for (int i = 0; i < cks.Length; i++)
                    sc[i] = new SerializedColorKey { r = cks[i].color.r, g = cks[i].color.g, b = cks[i].color.b, time = cks[i].time };

                var sa = new SerializedAlphaKey[aks.Length];
                for (int i = 0; i < aks.Length; i++)
                    sa[i] = new SerializedAlphaKey { alpha = aks[i].alpha, time = aks[i].time };

                return new SerializedGradient
                {
                    mode = (int)g.mode,
                    colorKeys = sc,
                    alphaKeys = sa,
                };
            }

            public Gradient ToGradient()
            {
                var g = new Gradient { mode = (GradientMode)mode };
                if (colorKeys != null && colorKeys.Length >= 2)
                {
                    var cks = new GradientColorKey[colorKeys.Length];
                    for (int i = 0; i < colorKeys.Length; i++)
                        cks[i] = new GradientColorKey(new Color(colorKeys[i].r, colorKeys[i].g, colorKeys[i].b, 1f), colorKeys[i].time);
                    g.colorKeys = cks;
                }
                if (alphaKeys != null && alphaKeys.Length >= 2)
                {
                    var aks = new GradientAlphaKey[alphaKeys.Length];
                    for (int i = 0; i < alphaKeys.Length; i++)
                        aks[i] = new GradientAlphaKey(alphaKeys[i].alpha, alphaKeys[i].time);
                    g.alphaKeys = aks;
                }
                return g;
            }
        }

        [Serializable]
        private sealed class SerializedRampAtlas
        {
            public int rowCount;
            public SerializedGradient[] rows;
        }

        public static int InferRowCount(Texture2D texture)
        {
            if (texture == null)
                return 1;

            if (TryReadMetadata(texture, out var meta) && meta.rowCount >= 1)
                return Mathf.Clamp(meta.rowCount, 1, 16);

            int h = texture.height;
            if (h <= 4) return 1;
            if (h % DefaultPixelsPerRow == 0 && h / DefaultPixelsPerRow <= 16)
                return h / DefaultPixelsPerRow;
            return Mathf.Clamp(h / DefaultPixelsPerRow, 1, 16);
        }

        public static int NormalizedVToRowIndex(float normalizedV, int rowCount)
        {
            int count = Mathf.Max(1, rowCount);
            return Mathf.Clamp(Mathf.FloorToInt(Mathf.Clamp01(normalizedV) * count), 0, count - 1);
        }

        public static float RowIndexToNormalizedV(int rowIndex, int rowCount)
        {
            int count = Mathf.Max(1, rowCount);
            int clamped = Mathf.Clamp(rowIndex, 0, count - 1);
            return (clamped + 0.5f) / count;
        }

        public static Gradient[] LoadAllRowGradients(Texture2D texture, out int rowCount)
        {
            rowCount = InferRowCount(texture);
            if (texture == null)
                return new[] { CreateDefaultPreset(0) };

            if (TryReadMetadata(texture, out var meta) && meta.rows != null && meta.rows.Length > 0)
            {
                rowCount = meta.rows.Length;
                var result = new Gradient[rowCount];
                for (int i = 0; i < rowCount; i++)
                    result[i] = meta.rows[i] != null ? meta.rows[i].ToGradient() : CreateDefaultPreset(i);
                return result;
            }

            // Fallback: automatically extract clean 8-key Unity Gradients directly from any existing PNG!
            Color[] pixels = ReadPixelsSafe(texture, out int w, out int h);
            var extracted = new Gradient[rowCount];
            for (int r = 0; r < rowCount; r++)
                extracted[r] = ExtractGradientFromRowPixels(pixels, w, h, r, rowCount);
            return extracted;
        }

        public static Gradient CloneGradient(Gradient src)
        {
            if (src == null)
                return CreateDefaultPreset(0);

            var dst = new Gradient { mode = src.mode };
            dst.SetKeys(src.colorKeys, src.alphaKeys);
            return dst;
        }

        public static bool AreGradientsEqual(Gradient a, Gradient b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.mode != b.mode) return false;

            var ac = a.colorKeys;
            var bc = b.colorKeys;
            if (ac.Length != bc.Length) return false;
            for (int i = 0; i < ac.Length; i++)
            {
                if (Mathf.Abs(ac[i].time - bc[i].time) > 1e-4f) return false;
                if (Mathf.Abs(ac[i].color.r - bc[i].color.r) > 1e-4f
                    || Mathf.Abs(ac[i].color.g - bc[i].color.g) > 1e-4f
                    || Mathf.Abs(ac[i].color.b - bc[i].color.b) > 1e-4f)
                    return false;
            }

            var aa = a.alphaKeys;
            var ba = b.alphaKeys;
            if (aa.Length != ba.Length) return false;
            for (int i = 0; i < aa.Length; i++)
            {
                if (Mathf.Abs(aa[i].time - ba[i].time) > 1e-4f || Mathf.Abs(aa[i].alpha - ba[i].alpha) > 1e-4f)
                    return false;
            }

            return true;
        }

        public static void RasterizeGradientsToTexture(Texture2D target, Gradient[] rowGradients)
        {
            if (target == null || rowGradients == null || rowGradients.Length == 0)
                return;

            int w = target.width;
            int h = target.height;
            int rows = rowGradients.Length;
            var pixels = new Color[w * h];

            for (int r = 0; r < rows; r++)
            {
                Gradient g = rowGradients[r] ?? CreateDefaultPreset(r);
                int yStart = Mathf.FloorToInt(r * (float)h / rows);
                int yEnd = r == rows - 1 ? h : Mathf.FloorToInt((r + 1) * (float)h / rows);

                for (int x = 0; x < w; x++)
                {
                    float t = w > 1 ? x / (float)(w - 1) : 0f;
                    Color c = g.Evaluate(t);
                    for (int y = yStart; y < yEnd; y++)
                        pixels[y * w + x] = c;
                }
            }

            target.SetPixels(pixels);
            target.Apply(updateMipmaps: false, makeNoLongerReadable: false);
        }

        public static bool SaveGradientsToAsset(Texture2D sourceAsset, Gradient[] rowGradients, out string error)
        {
            error = string.Empty;
            if (sourceAsset == null)
            {
                error = "Source ramp texture is null.";
                return false;
            }

            string assetPath = AssetDatabase.GetAssetPath(sourceAsset);
            if (string.IsNullOrEmpty(assetPath))
            {
                error = "Target ramp texture is not a saved project asset.";
                return false;
            }

            int w = Mathf.Max(2, sourceAsset.width);
            int h = Mathf.Max(rowGradients.Length * DefaultPixelsPerRow, sourceAsset.height);
            // Preserve existing height when cleanly divisible; otherwise align to rows * 4
            if (sourceAsset.height >= rowGradients.Length && sourceAsset.height % rowGradients.Length == 0)
                h = sourceAsset.height;

            var tempTex = new Texture2D(w, h, TextureFormat.RGBA32, mipChain: false, linear: false);
            try
            {
                RasterizeGradientsToTexture(tempTex, rowGradients);
                byte[] png = tempTex.EncodeToPNG();
                string fullPath = Path.GetFullPath(assetPath);
                File.WriteAllBytes(fullPath, png);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempTex);
            }

            ConfigureRampImporter(assetPath, EncodeMetadata(rowGradients));
            return true;
        }

        public static Texture2D CreateNewRampAsset(string assetPath, int width, int rowCount, Gradient[] initialRows = null)
        {
            rowCount = Mathf.Clamp(rowCount, 1, 16);
            width = Mathf.Clamp(width, 16, 1024);
            int height = rowCount * DefaultPixelsPerRow;

            var gradients = new Gradient[rowCount];
            for (int r = 0; r < rowCount; r++)
            {
                gradients[r] = initialRows != null && r < initialRows.Length && initialRows[r] != null
                    ? CloneGradient(initialRows[r])
                    : CreateDefaultPreset(r);
            }

            var tempTex = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false);
            try
            {
                RasterizeGradientsToTexture(tempTex, gradients);
                string fullPath = Path.GetFullPath(assetPath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                File.WriteAllBytes(fullPath, tempTex.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempTex);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            ConfigureRampImporter(assetPath, EncodeMetadata(gradients));
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        public static void ConfigureRampImporter(string assetPath, string metadataJson)
        {
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter importer)
            {
                importer.textureType = TextureImporterType.Default;
                importer.sRGBTexture = true;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.mipmapEnabled = false;
                importer.isReadable = true;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                if (!string.IsNullOrEmpty(metadataJson))
                    importer.userData = metadataJson;
                importer.SaveAndReimport();
            }
            else
            {
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            }
        }

        public static Gradient CreateDefaultPreset(int presetIndex)
        {
            var g = new Gradient { mode = GradientMode.Blend };
            var alphaKeys = new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) };

            switch (presetIndex % 6)
            {
                case 0: // Skin: Warm Peach SSS Terminator
                    g.SetKeys(new[]
                    {
                        new GradientColorKey(new Color(0.80f, 0.62f, 0.68f), 0.00f),
                        new GradientColorKey(new Color(0.83f, 0.64f, 0.70f), 0.43f),
                        new GradientColorKey(new Color(0.98f, 0.67f, 0.61f), 0.49f),
                        new GradientColorKey(Color.white, 0.56f),
                        new GradientColorKey(Color.white, 1.00f),
                    }, alphaKeys);
                    break;
                case 1: // Hair / White Silk: Dreamy Pastel Lavender
                    g.SetKeys(new[]
                    {
                        new GradientColorKey(new Color(0.64f, 0.59f, 0.85f), 0.00f),
                        new GradientColorKey(new Color(0.66f, 0.61f, 0.86f), 0.45f),
                        new GradientColorKey(Color.white, 0.55f),
                        new GradientColorKey(Color.white, 1.00f),
                    }, alphaKeys);
                    break;
                case 2: // Cloth / Royal Satin: Crisp 2-Tone Cel with Bounce Edge
                    g.SetKeys(new[]
                    {
                        new GradientColorKey(new Color(0.47f, 0.42f, 0.73f), 0.00f),
                        new GradientColorKey(new Color(0.49f, 0.44f, 0.74f), 0.46f),
                        new GradientColorKey(new Color(0.74f, 0.54f, 0.90f), 0.50f),
                        new GradientColorKey(Color.white, 0.55f),
                        new GradientColorKey(Color.white, 1.00f),
                    }, alphaKeys);
                    break;
                case 3: // Metal: 3-Band Stylized Anime Metallic
                    g.SetKeys(new[]
                    {
                        new GradientColorKey(new Color(0.46f, 0.30f, 0.20f), 0.00f),
                        new GradientColorKey(new Color(0.46f, 0.30f, 0.20f), 0.30f),
                        new GradientColorKey(new Color(0.91f, 0.77f, 0.50f), 0.36f),
                        new GradientColorKey(new Color(0.91f, 0.77f, 0.50f), 0.66f),
                        new GradientColorKey(new Color(1.00f, 0.98f, 0.92f), 0.74f),
                        new GradientColorKey(new Color(1.00f, 0.98f, 0.92f), 1.00f),
                    }, alphaKeys);
                    break;
                case 4: // Hard 2-Step Cel
                    g.SetKeys(new[]
                    {
                        new GradientColorKey(new Color(0.55f, 0.52f, 0.66f), 0.00f),
                        new GradientColorKey(new Color(0.55f, 0.52f, 0.66f), 0.485f),
                        new GradientColorKey(Color.white, 0.515f),
                        new GradientColorKey(Color.white, 1.00f),
                    }, alphaKeys);
                    break;
                default: // Soft 3-Stop Anime
                    g.SetKeys(new[]
                    {
                        new GradientColorKey(new Color(0.58f, 0.52f, 0.68f), 0.00f),
                        new GradientColorKey(new Color(0.86f, 0.76f, 0.84f), 0.46f),
                        new GradientColorKey(Color.white, 0.70f),
                        new GradientColorKey(Color.white, 1.00f),
                    }, alphaKeys);
                    break;
            }

            return g;
        }

        private static string EncodeMetadata(Gradient[] rows)
        {
            var dto = new SerializedRampAtlas
            {
                rowCount = rows.Length,
                rows = new SerializedGradient[rows.Length],
            };
            for (int i = 0; i < rows.Length; i++)
                dto.rows[i] = SerializedGradient.FromGradient(rows[i]);
            return UserDataPrefix + JsonUtility.ToJson(dto);
        }

        private static bool TryReadMetadata(Texture2D texture, out SerializedRampAtlas atlas)
        {
            atlas = null;
            if (texture == null) return false;
            string path = AssetDatabase.GetAssetPath(texture);
            if (string.IsNullOrEmpty(path)) return false;

            var importer = AssetImporter.GetAtPath(path);
            if (importer == null || string.IsNullOrEmpty(importer.userData))
                return false;

            int idx = importer.userData.IndexOf(UserDataPrefix, StringComparison.Ordinal);
            if (idx < 0) return false;

            string json = importer.userData.Substring(idx + UserDataPrefix.Length);
            try
            {
                atlas = JsonUtility.FromJson<SerializedRampAtlas>(json);
                return atlas != null && atlas.rows != null && atlas.rows.Length > 0;
            }
            catch
            {
                atlas = null;
                return false;
            }
        }

        private static Color[] ReadPixelsSafe(Texture2D texture, out int width, out int height)
        {
            width = Mathf.Max(1, texture.width);
            height = Mathf.Max(1, texture.height);

            if (texture.isReadable)
            {
                try
                {
                    return texture.GetPixels();
                }
                catch
                {
                    // Fall through to RT blit readback
                }
            }

            // Non-destructive readback for non-readable or compressed textures (zero reimport overhead).
            RenderTexture prev = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: false);
            try
            {
                Graphics.Blit(texture, rt);
                RenderTexture.active = rt;
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                copy.Apply(false, false);
                return copy.GetPixels();
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        /// <summary>
        /// Fits a clean, editable up-to-8-key Unity <see cref="Gradient"/> to a sampled pixel row
        /// using iterative Douglas-Peucker color-curve error selection so sharp cel terminators and
        /// warm SSS mid-bands are captured accurately from any existing PNG texture.
        /// </summary>
        private static Gradient ExtractGradientFromRowPixels(Color[] pixels, int w, int h, int rowIndex, int rowCount)
        {
            var g = new Gradient { mode = GradientMode.Blend };
            if (pixels == null || pixels.Length < w * h || w < 2)
                return CreateDefaultPreset(rowIndex);

            int y = Mathf.Clamp(Mathf.FloorToInt(((rowIndex + 0.5f) / rowCount) * h), 0, h - 1);
            var rowCols = new Color[w];
            for (int x = 0; x < w; x++)
                rowCols[x] = pixels[y * w + x];

            // Greedy max-error keypoint selection (max 8 keys supported by UnityEngine.Gradient!)
            const int maxKeys = 8;
            const float minErrorThreshold = 0.012f;
            var keyIndices = new List<int>(maxKeys) { 0, w - 1 };

            while (keyIndices.Count < maxKeys)
            {
                int bestIdx = -1;
                float bestErr = minErrorThreshold;

                for (int seg = 0; seg < keyIndices.Count - 1; seg++)
                {
                    int i0 = keyIndices[seg];
                    int i1 = keyIndices[seg + 1];
                    if (i1 - i0 <= 1) continue;

                    Color c0 = rowCols[i0];
                    Color c1 = rowCols[i1];
                    float invSpan = 1f / (i1 - i0);

                    for (int x = i0 + 1; x < i1; x++)
                    {
                        float f = (x - i0) * invSpan;
                        Color interp = Color.Lerp(c0, c1, f);
                        Color actual = rowCols[x];
                        float dr = Mathf.Abs(actual.r - interp.r);
                        float dg = Mathf.Abs(actual.g - interp.g);
                        float db = Mathf.Abs(actual.b - interp.b);
                        float err = Mathf.Max(dr, Mathf.Max(dg, db)) + 0.25f * (dr + dg + db);
                        if (err > bestErr)
                        {
                            bestErr = err;
                            bestIdx = x;
                        }
                    }
                }

                if (bestIdx < 0)
                    break;

                keyIndices.Add(bestIdx);
                keyIndices.Sort();
            }

            var colorKeys = new GradientColorKey[keyIndices.Count];
            for (int i = 0; i < keyIndices.Count; i++)
            {
                int x = keyIndices[i];
                float t = x / (float)(w - 1);
                Color c = rowCols[x];
                colorKeys[i] = new GradientColorKey(new Color(c.r, c.g, c.b, 1f), t);
            }

            g.SetKeys(colorKeys, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }
    }

    /// <summary>
    /// LWGUI-compatible inline Unity <see cref="Gradient"/> Ramp &amp; Multi-Row Ramp Atlas Painter.
    /// Usage in Shader Properties:
    /// <c>[VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (sRGB 256xN)", 2D) = "white" {}</c>
    /// </summary>
    public sealed class VividToonRampDrawer : SubDrawer
    {
        private sealed class RampEditSession
        {
            public Texture2D SourceAsset;
            public string AssetPath;
            public int RowCount;
            public Gradient[] RowGradients;
            public Texture2D LivePreviewTexture; // Used when SourceAsset.isReadable == false so live edits need zero mid-drag reimports
            public readonly HashSet<Material> PreviewMaterials = new();
            public bool IsDirty;
        }

        static VividToonRampDrawer()
        {
            AssemblyReloadEvents.beforeAssemblyReload += RestoreAllPreviewMaterials;
        }

        private static void RestoreAllPreviewMaterials()
        {
            foreach (var kv in s_Sessions)
            {
                var s = kv.Value;
                if (s.LivePreviewTexture == null) continue;
                foreach (var mat in s.PreviewMaterials)
                {
                    if (mat != null && mat.HasProperty("_RampAtlas") && ReferenceEquals(mat.GetTexture("_RampAtlas"), s.LivePreviewTexture))
                        mat.SetTexture("_RampAtlas", s.SourceAsset);
                }
                s.PreviewMaterials.Clear();
                UnityEngine.Object.DestroyImmediate(s.LivePreviewTexture);
                s.LivePreviewTexture = null;
            }
            s_Sessions.Clear();
        }

        private static readonly Dictionary<EntityId, RampEditSession> s_Sessions = new();
        private static GUIStyle s_RowBadgeStyle;
        private static readonly string[] s_PresetLabels =
        {
            "Skin (Warm Peach SSS)",
            "Hair / White Silk (Lavender)",
            "Cloth / Satin (2-Tone Cel)",
            "Metal (3-Band Gold)",
            "Hard Cel (2-Step)",
            "Soft Smooth (3-Stop)",
        };

        private readonly string m_RowIndexPropName;
        private bool m_Expanded = true;

        private const float LineGap = 3f;
        private const float AtlasStripHeight = 26f;
        private const float CollapseBtnWidth = 22f;

        public VividToonRampDrawer() : this(string.Empty, "_RampRowIndex") { }
        public VividToonRampDrawer(string group) : this(group, "_RampRowIndex") { }

        public VividToonRampDrawer(string group, string rowIndexPropName)
        {
            this.group = group;
            m_RowIndexPropName = string.IsNullOrEmpty(rowIndexPropName) ? "_RampRowIndex" : rowIndexPropName;
        }

        public override bool IsMatchPropType(ShaderPropertyType propType) => propType == ShaderPropertyType.Texture;

        public override void BuildStaticMetaData(Shader inShader, MaterialProperty inProp, MaterialProperty[] inProps, PropertyStaticData inoutPropertyStaticData)
        {
            base.BuildStaticMetaData(inShader, inProp, inProps, inoutPropertyStaticData);
            inoutPropertyStaticData.labelWidth = Mathf.Max(
                inoutPropertyStaticData.labelWidth,
                EditorStyles.label.CalcSize(new GUIContent(inoutPropertyStaticData.displayName)).x + 32f);
        }

        protected override float GetVisibleHeight(MaterialProperty prop)
        {
            float lineH = EditorGUIUtility.singleLineHeight;
            if (!m_Expanded)
                return lineH;

            bool hasTex = prop.textureValue is Texture2D;
            if (!hasTex)
                return lineH;

            // Row 1: Texture thumbnail + inline native Unity GradientField + Collapse toggle
            // Expanded Panel:
            //   - Multi-Row Atlas Clickable Preview Strip (only when RowCount > 1)
            //   - Compact Toolbar (Row Stepper + Presets / Save PNG / Revert / New)
            int rows = GetOrCreateSession(ResolveSourceTexture(prop.textureValue as Texture2D)).RowCount;
            float atlasH = rows > 1 ? AtlasStripHeight + LineGap : 0f;
            return lineH * 2f + atlasH + LineGap * 3f + 4f;
        }

        public override void DrawProp(Rect position, MaterialProperty prop, GUIContent label, MaterialEditor editor)
        {
            float lineH = EditorGUIUtility.singleLineHeight;
            EditorGUI.showMixedValue = prop.hasMixedValue;

            var row1Rect = new Rect(position.x, position.y, position.width, lineH);
            var assignedTex = prop.textureValue as Texture2D;

            RampEditSession session = null;
            MaterialProperty rowProp = metaDatas?.GetProperty(m_RowIndexPropName);
            int activeRow = 0;

            if (assignedTex != null)
            {
                Texture2D sourceAsset = ResolveSourceTexture(assignedTex);
                session = GetOrCreateSession(sourceAsset);
                float currentRowV = rowProp != null ? rowProp.floatValue : 0.5f;
                activeRow = ToonRampGradientUtility.NormalizedVToRowIndex(currentRowV, session.RowCount);
            }

            // --- Row 1 Right Column (drawn before TexturePropertyMiniThumbnail, matching LWGUI TexDrawer) ---
            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            Rect rightRect = MaterialEditor.GetRectAfterLabelWidth(row1Rect);
            rightRect.xMin += 2f;

            if (session != null)
            {
                float gradW = Mathf.Max(40f, rightRect.width - CollapseBtnWidth - 3f);
                var gradFieldRect = new Rect(rightRect.x, rightRect.y, gradW, lineH);
                var toggleRect = new Rect(gradFieldRect.xMax + 3f, rightRect.y, CollapseBtnWidth, lineH);

                Gradient activeGradient = session.RowGradients[activeRow];
                EditorGUI.BeginChangeCheck();
                Gradient edited = EditorGUI.GradientField(gradFieldRect, GUIContent.none, activeGradient);
                if (EditorGUI.EndChangeCheck() && edited != null)
                    ApplyGradientEditLive(session, activeRow, edited, prop, editor);

                var toggleTip = new GUIContent(m_Expanded ? "▾" : "▸", "Toggle Ramp Atlas Strip & Save/Preset Tools");
                if (GUI.Button(toggleRect, toggleTip, EditorStyles.miniButton))
                    m_Expanded = !m_Expanded;
            }
            else
            {
                if (GUI.Button(rightRect, "New Ramp PNG...", EditorStyles.miniButton))
                    ShowCreateMenu(prop, editor, null);
            }

            EditorGUI.indentLevel = prevIndent;

            // --- Row 1 Left Column: Texture Mini Thumbnail & Label ---
            Texture prevTex = prop.textureValue;
            editor.TexturePropertyMiniThumbnail(row1Rect, prop, label.text, label.tooltip);
            if (prop.textureValue != prevTex && prop.textureValue is Texture2D newlyAssigned)
            {
                EnableUseRampAtlasIfPresent(editor);
                if (prevTex is Texture2D oldTex)
                    ReleasePreviewIfUnused(oldTex);
                session = GetOrCreateSession(ResolveSourceTexture(newlyAssigned));
            }

            EditorGUI.showMixedValue = false;

            if (!m_Expanded || session == null)
                return;

            // --- Expanded Panel underneath Row 1 ---
            var panelRect = new Rect(
                position.x + 12f,
                position.y + lineH + LineGap,
                Mathf.Max(60f, position.width - 12f),
                Mathf.Max(0f, position.height - lineH - LineGap));
            EditorGUI.DrawRect(panelRect, new Color(0.14f, 0.14f, 0.16f, 0.55f));

            float innerX = panelRect.x + 6f;
            float innerW = Mathf.Max(40f, panelRect.width - 12f);
            float curY = panelRect.y + 3f;

            EditorGUI.indentLevel = 0;

            // --- Multi-Row Atlas Clickable Strip with Active Row Highlight ---
            if (session.RowCount > 1)
            {
                var stripRect = new Rect(innerX, curY, innerW, AtlasStripHeight);
                Texture2D previewTex = session.LivePreviewTexture != null ? session.LivePreviewTexture : session.SourceAsset;
                if (previewTex != null)
                {
                    var prevFilter = previewTex.filterMode;
                    previewTex.filterMode = FilterMode.Point;
                    GUI.DrawTexture(stripRect, previewTex, ScaleMode.StretchToFill, alphaBlend: false);
                    previewTex.filterMode = prevFilter;
                }

                // Subtle divider lines between atlas rows (Unity GUI y=0 is top = V=1, so row 0 is bottom)
                float rowPxH = stripRect.height / session.RowCount;
                for (int r = 1; r < session.RowCount; r++)
                {
                    float divY = stripRect.y + r * rowPxH;
                    EditorGUI.DrawRect(new Rect(stripRect.x, divY, stripRect.width, 1f), new Color(0f, 0f, 0f, 0.35f));
                }

                float activeTopY = stripRect.yMax - (activeRow + 1) * rowPxH;
                var highlightRect = new Rect(stripRect.x, activeTopY, stripRect.width, rowPxH);
                DrawOutlineRect(highlightRect, new Color(0.20f, 0.92f, 1.0f, 1.0f), 1.5f);

                Event e = Event.current;
                if (e.type == EventType.MouseDown && e.button == 0 && stripRect.Contains(e.mousePosition))
                {
                    float clickedV = 1f - Mathf.Clamp01((e.mousePosition.y - stripRect.y) / stripRect.height);
                    int clickedRow = ToonRampGradientUtility.NormalizedVToRowIndex(clickedV, session.RowCount);
                    if (rowProp != null)
                    {
                        editor.RegisterPropertyChangeUndo("Select Ramp Atlas Row");
                        rowProp.floatValue = ToonRampGradientUtility.RowIndexToNormalizedV(clickedRow, session.RowCount);
                    }
                    e.Use();
                    editor.Repaint();
                }

                curY += AtlasStripHeight + LineGap;
            }

            // --- Compact Toolbar: [◀][1/4][▶] + Presets / Save PNG / Revert / New ---
            float x = innerX;
            if (session.RowCount > 1 && rowProp != null)
            {
                var prevBtn = new Rect(x, curY, 20f, lineH);
                var rowBadge = new Rect(x + 21f, curY, 34f, lineH);
                var nextBtn = new Rect(x + 56f, curY, 20f, lineH);

                if (GUI.Button(prevBtn, "◀", EditorStyles.miniButtonLeft))
                {
                    editor.RegisterPropertyChangeUndo("Previous Ramp Row");
                    int nr = (activeRow - 1 + session.RowCount) % session.RowCount;
                    rowProp.floatValue = ToonRampGradientUtility.RowIndexToNormalizedV(nr, session.RowCount);
                }

                if (s_RowBadgeStyle == null)
                {
                    s_RowBadgeStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel)
                    {
                        normal = { textColor = new Color(0.75f, 0.92f, 1.0f, 1f) }
                    };
                }
                EditorGUI.LabelField(rowBadge, $"{activeRow + 1}/{session.RowCount}", s_RowBadgeStyle);

                if (GUI.Button(nextBtn, "▶", EditorStyles.miniButtonRight))
                {
                    editor.RegisterPropertyChangeUndo("Next Ramp Row");
                    int nr = (activeRow + 1) % session.RowCount;
                    rowProp.floatValue = ToonRampGradientUtility.RowIndexToNormalizedV(nr, session.RowCount);
                }
                x += 80f;
            }

            float remW = Mathf.Max(80f, (innerX + innerW) - x);
            float btnW = (remW - 9f) * 0.25f;

            var presetRect = new Rect(x, curY, btnW, lineH);
            var saveRect   = new Rect(x + (btnW + 3f) * 1, curY, btnW, lineH);
            var revertRect = new Rect(x + (btnW + 3f) * 2, curY, btnW, lineH);
            var newRect    = new Rect(x + (btnW + 3f) * 3, curY, btnW, lineH);

            if (GUI.Button(presetRect, "Presets ▾", EditorStyles.miniButton))
                ShowPresetMenu(session, activeRow, prop, editor);

            Color prevGuiCol = GUI.backgroundColor;
            if (session.IsDirty)
                GUI.backgroundColor = new Color(1.0f, 0.78f, 0.28f, 1.0f);
            var saveContent = new GUIContent(
                session.IsDirty ? "Save ●" : "Save PNG",
                "Write all ramp rows to the PNG asset and store lossless Gradient keys in TextureImporter userData (sRGB / Uncompressed / Clamp / NoMip)");
            bool saveClicked = GUI.Button(saveRect, saveContent, EditorStyles.miniButton);
            GUI.backgroundColor = prevGuiCol;

            if (saveClicked)
                SaveSessionToDisk(session, prop, editor);

            using (new EditorGUI.DisabledScope(!session.IsDirty))
            {
                if (GUI.Button(revertRect, "Revert", EditorStyles.miniButton))
                    RevertSessionFromDisk(session, prop, editor);
            }

            if (GUI.Button(newRect, "New ▾", EditorStyles.miniButton))
                ShowCreateMenu(prop, editor, session);

            EditorGUI.indentLevel = prevIndent;
        }

        private void ApplyGradientEditLive(RampEditSession session, int activeRow, Gradient edited, MaterialProperty prop, MaterialEditor editor)
        {
            if (session.RowGradients[activeRow] == null)
            {
                session.RowGradients[activeRow] = ToonRampGradientUtility.CloneGradient(edited);
            }
            else if (!ReferenceEquals(session.RowGradients[activeRow], edited))
            {
                session.RowGradients[activeRow].mode = edited.mode;
                session.RowGradients[activeRow].SetKeys(edited.colorKeys, edited.alphaKeys);
            }
            session.IsDirty = true;

            EnableUseRampAtlasIfPresent(editor);

            // Live GPU update without triggering slow disk reimports mid-drag!
            if (session.SourceAsset.isReadable)
            {
                ToonRampGradientUtility.RasterizeGradientsToTexture(session.SourceAsset, session.RowGradients);
            }
            else
            {
                if (session.LivePreviewTexture == null)
                {
                    session.LivePreviewTexture = new Texture2D(
                        session.SourceAsset.width,
                        session.SourceAsset.height,
                        TextureFormat.RGBA32,
                        mipChain: false,
                        linear: false)
                    {
                        name = session.SourceAsset.name + " (Live Ramp Preview)",
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear,
                        hideFlags = HideFlags.DontSave,
                    };
                }

                ToonRampGradientUtility.RasterizeGradientsToTexture(session.LivePreviewTexture, session.RowGradients);
                prop.textureValue = session.LivePreviewTexture;
                if (editor?.targets != null)
                {
                    foreach (var t in editor.targets)
                    {
                        if (t is Material m)
                            session.PreviewMaterials.Add(m);
                    }
                }
            }

            SceneView.RepaintAll();
            editor.Repaint();
        }

        private void SaveSessionToDisk(RampEditSession session, MaterialProperty prop, MaterialEditor editor)
        {
            if (string.IsNullOrEmpty(session.AssetPath))
            {
                CreateAndAssignNewRamp(prop, editor, session.RowCount, session.RowGradients);
                return;
            }

            if (ToonRampGradientUtility.SaveGradientsToAsset(session.SourceAsset, session.RowGradients, out string err))
            {
                session.IsDirty = false;
                Texture2D reloaded = AssetDatabase.LoadAssetAtPath<Texture2D>(session.AssetPath);
                if (reloaded != null)
                {
                    session.SourceAsset = reloaded;
                    prop.textureValue = reloaded;
                    foreach (var mat in session.PreviewMaterials)
                    {
                        if (mat != null && mat.HasProperty(prop.name) && ReferenceEquals(mat.GetTexture(prop.name), session.LivePreviewTexture))
                            mat.SetTexture(prop.name, reloaded);
                    }
                }
                session.PreviewMaterials.Clear();

                if (session.LivePreviewTexture != null)
                {
                    UnityEngine.Object.DestroyImmediate(session.LivePreviewTexture);
                    session.LivePreviewTexture = null;
                }

                EditorUtility.SetDirty(session.SourceAsset);
                SceneView.RepaintAll();
                editor.Repaint();
            }
            else
            {
                Debug.LogError($"[VividRP ToonRampDrawer] Failed to save ramp PNG: {err}");
            }
        }

        private void RevertSessionFromDisk(RampEditSession session, MaterialProperty prop, MaterialEditor editor)
        {
            if (!string.IsNullOrEmpty(session.AssetPath))
                AssetDatabase.ImportAsset(session.AssetPath, ImportAssetOptions.ForceSynchronousImport);

            Texture2D reloaded = AssetDatabase.LoadAssetAtPath<Texture2D>(session.AssetPath);
            if (reloaded != null)
            {
                session.SourceAsset = reloaded;
                prop.textureValue = reloaded;
                foreach (var mat in session.PreviewMaterials)
                {
                    if (mat != null && mat.HasProperty(prop.name) && ReferenceEquals(mat.GetTexture(prop.name), session.LivePreviewTexture))
                        mat.SetTexture(prop.name, reloaded);
                }
                session.RowGradients = ToonRampGradientUtility.LoadAllRowGradients(reloaded, out session.RowCount);
            }
            session.PreviewMaterials.Clear();

            if (session.LivePreviewTexture != null)
            {
                UnityEngine.Object.DestroyImmediate(session.LivePreviewTexture);
                session.LivePreviewTexture = null;
            }

            session.IsDirty = false;
            SceneView.RepaintAll();
            editor.Repaint();
        }

        private void ShowPresetMenu(RampEditSession session, int activeRow, MaterialProperty prop, MaterialEditor editor)
        {
            var menu = new GenericMenu();
            for (int i = 0; i < s_PresetLabels.Length; i++)
            {
                int idx = i;
                menu.AddItem(new GUIContent(s_PresetLabels[i]), false, () =>
                {
                    ApplyGradientEditLive(session, activeRow, ToonRampGradientUtility.CreateDefaultPreset(idx), prop, editor);
                });
            }
            menu.ShowAsContext();
        }

        private void ShowCreateMenu(MaterialProperty prop, MaterialEditor editor, RampEditSession currentSession)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("New Single-Row Ramp (256x4 PNG)..."), false, () =>
                CreateAndAssignNewRamp(prop, editor, 1, null));
            menu.AddItem(new GUIContent("New 4-Row Anime Ramp Atlas (256x16 PNG)..."), false, () =>
                CreateAndAssignNewRamp(prop, editor, 4, null));
            menu.AddItem(new GUIContent("New 8-Row Anime Ramp Atlas (256x32 PNG)..."), false, () =>
                CreateAndAssignNewRamp(prop, editor, 8, null));

            if (currentSession != null && currentSession.RowGradients != null)
            {
                menu.AddSeparator(string.Empty);
                menu.AddItem(new GUIContent("Clone Current Ramp PNG..."), false, () =>
                    CreateAndAssignNewRamp(prop, editor, currentSession.RowCount, currentSession.RowGradients));
            }
            menu.ShowAsContext();
        }

        private void CreateAndAssignNewRamp(MaterialProperty prop, MaterialEditor editor, int rowCount, Gradient[] cloneRows)
        {
            string startDir = "Assets";
            string defaultName = rowCount > 1 ? "Toon_RampAtlas" : "Toon_Ramp";
            if (prop.textureValue != null)
            {
                string existingPath = AssetDatabase.GetAssetPath(ResolveSourceTexture(prop.textureValue as Texture2D));
                if (!string.IsNullOrEmpty(existingPath))
                {
                    startDir = Path.GetDirectoryName(existingPath) ?? "Assets";
                    if (cloneRows != null)
                        defaultName = Path.GetFileNameWithoutExtension(existingPath) + "_Copy";
                }
            }
            else if (editor.target is Material targetMat)
            {
                string matPath = AssetDatabase.GetAssetPath(targetMat);
                if (!string.IsNullOrEmpty(matPath))
                    startDir = Path.GetDirectoryName(matPath) ?? "Assets";
            }

            string chosenPath = EditorUtility.SaveFilePanelInProject(
                "Create Toon Ramp PNG",
                defaultName,
                "png",
                "Save new VividRP Toon Ramp PNG texture",
                startDir);

            if (string.IsNullOrEmpty(chosenPath))
                return;

            Texture2D created = ToonRampGradientUtility.CreateNewRampAsset(
                chosenPath,
                ToonRampGradientUtility.DefaultWidth,
                rowCount,
                cloneRows);

            if (created != null)
            {
                prop.textureValue = created;
                EnableUseRampAtlasIfPresent(editor);

                MaterialProperty rowProp = metaDatas?.GetProperty(m_RowIndexPropName);
                if (rowProp != null && rowCount == 1)
                    rowProp.floatValue = 0.5f;

                s_Sessions.Remove(created.GetEntityId());
                _ = GetOrCreateSession(created);
                SceneView.RepaintAll();
                editor.Repaint();
            }
        }

        private void EnableUseRampAtlasIfPresent(MaterialEditor editor)
        {
            MaterialProperty useProp = metaDatas?.GetProperty("_UseRampAtlas");
            if (useProp != null && useProp.floatValue < 0.5f)
            {
                useProp.floatValue = 1.0f;
            }
            else if (editor?.targets != null)
            {
                foreach (var t in editor.targets)
                {
                    if (t is Material m && m.HasProperty("_UseRampAtlas") && m.GetFloat("_UseRampAtlas") < 0.5f)
                    {
                        m.SetFloat("_UseRampAtlas", 1.0f);
                        EditorUtility.SetDirty(m);
                    }
                }
            }
        }

        private static Texture2D ResolveSourceTexture(Texture2D tex)
        {
            if (tex == null) return null;
            foreach (var kv in s_Sessions)
            {
                if (ReferenceEquals(kv.Value.LivePreviewTexture, tex))
                    return kv.Value.SourceAsset;
            }
            return tex;
        }

        private static RampEditSession GetOrCreateSession(Texture2D sourceAsset)
        {
            EntityId id = sourceAsset.GetEntityId();
            if (s_Sessions.TryGetValue(id, out var existing) && existing.SourceAsset == sourceAsset)
                return existing;

            var session = new RampEditSession
            {
                SourceAsset = sourceAsset,
                AssetPath = AssetDatabase.GetAssetPath(sourceAsset),
                RowGradients = ToonRampGradientUtility.LoadAllRowGradients(sourceAsset, out int rows),
                RowCount = rows,
                IsDirty = false,
            };
            s_Sessions[id] = session;
            return session;
        }

        private static void ReleasePreviewIfUnused(Texture2D oldTex)
        {
            if (oldTex == null) return;
            foreach (var kv in s_Sessions)
            {
                if (ReferenceEquals(kv.Value.LivePreviewTexture, oldTex) && !kv.Value.IsDirty)
                {
                    UnityEngine.Object.DestroyImmediate(kv.Value.LivePreviewTexture);
                    kv.Value.LivePreviewTexture = null;
                    break;
                }
            }
        }

        private static void DrawOutlineRect(Rect r, Color col, float thickness)
        {
            EditorGUI.DrawRect(new Rect(r.x, r.y, r.width, thickness), col);
            EditorGUI.DrawRect(new Rect(r.x, r.yMax - thickness, r.width, thickness), col);
            EditorGUI.DrawRect(new Rect(r.x, r.y, thickness, r.height), col);
            EditorGUI.DrawRect(new Rect(r.xMax - thickness, r.y, thickness, r.height), col);
        }
    }
}
