using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Editor
{
    /// <summary>
    /// Unified LWGUI Material Inspector for VividRP Route A stylized character shaders:
    /// <c>ToonLit</c>, <c>ToonSkin</c>, <c>ToonBang</c>, <c>ToonHair</c>, and <c>ToonEye</c>.
    /// Synchronizes AlphaClip render queues/keywords, shader pass enables (zero-cost skip when
    /// outline width or eye overlay opacity is zero), and legacy _MainTex/_Color aliases.
    /// </summary>
    public sealed class ToonShaderGUI : LWGUI.LWGUI
    {
        protected override bool ShowLogo => false;

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            base.OnGUI(materialEditor, properties);
            DrawStockingAssistant(materialEditor);
        }

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            ToonMaterialUtility.SetupToonMaterial(material);
        }

        public override void ValidateMaterial(Material material)
        {
            base.ValidateMaterial(material);
            ToonMaterialUtility.SetupToonMaterial(material);
        }

        internal static void SetupToonMaterial(Material material)
        {
            ToonMaterialUtility.SetupToonMaterial(material);
        }

        private static void DrawStockingAssistant(MaterialEditor materialEditor)
        {
            if (materialEditor == null || materialEditor.targets == null || materialEditor.targets.Length == 0)
                return;

            if (materialEditor.target is not Material primaryMaterial)
                return;

            bool isSkinStocking = ToonMaterialUtility.IsToonSkinStockingMaterial(primaryMaterial);
            bool isLitStocking = ToonMaterialUtility.IsToonLitStockingMaterial(primaryMaterial);
            if (!isSkinStocking && !isLitStocking)
                return;

            EditorGUILayout.Space(4.0f);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    isSkinStocking ? "Sheer Stocking Quick Presets (ToonSkin Stocking)" : "Sheer Stocking Quick Presets (ToonLit Stocking)",
                    EditorStyles.boldLabel);

                if (isSkinStocking)
                {
                    bool hasRmo = primaryMaterial.HasProperty("_RMOMap") && primaryMaterial.GetTexture("_RMOMap") != null;
                    bool useRmoAlpha = primaryMaterial.HasProperty("_UseRmoAlphaMask") && primaryMaterial.GetFloat("_UseRmoAlphaMask") > 0.5f;
                    bool sheerEnabled = primaryMaterial.HasProperty("_BodySheerStrength") && primaryMaterial.GetFloat("_BodySheerStrength") > 1e-4f;
                    if (sheerEnabled && (!hasRmo || !useRmoAlpha))
                    {
                        EditorGUILayout.HelpBox(
                            "Stocking mode uses RMO.A to isolate stockings (< 0.99) from bare skin (1.0). Assign an RMO map and enable 'Use RMO.A Skin SSS & Sheer Mask'.",
                            MessageType.Warning);
                        if (hasRmo && !useRmoAlpha && GUILayout.Button("Enable RMO.A Sheer Mask"))
                        {
                            ApplyToSelectedMaterials(materialEditor, "Enable RMO.A Sheer Mask", mat =>
                            {
                                if (mat.HasProperty("_UseRmoAlphaMask"))
                                    mat.SetFloat("_UseRmoAlphaMask", 1.0f);
                            });
                        }
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("25D Charcoal Silk"))
                        ApplyPresetToSelection(materialEditor, ToonStockingPreset.SheerCharcoal25D);
                    if (GUILayout.Button("15D Ultra-Sheer"))
                        ApplyPresetToSelection(materialEditor, ToonStockingPreset.UltraSheer15D);
                    if (GUILayout.Button("60D Velvet Tights"))
                        ApplyPresetToSelection(materialEditor, ToonStockingPreset.OpaqueVelvet60D);
                }
            }
        }

        private static void ApplyPresetToSelection(MaterialEditor materialEditor, ToonStockingPreset preset)
        {
            ApplyToSelectedMaterials(materialEditor, $"Apply Toon Stocking Preset ({preset})", mat =>
            {
                ToonMaterialUtility.ApplyStockingPreset(mat, preset);
            });
        }

        private static void ApplyToSelectedMaterials(MaterialEditor materialEditor, string undoLabel, System.Action<Material> action)
        {
            if (materialEditor.targets == null || action == null)
                return;

            Undo.RecordObjects(materialEditor.targets, undoLabel);
            foreach (Object target in materialEditor.targets)
            {
                if (target is not Material material)
                    continue;

                action(material);
                ToonMaterialUtility.SetupToonMaterial(material);
                EditorUtility.SetDirty(material);
            }

            LWGUI.MetaDataHelper.ForceUpdateMaterialsMetadataCache(materialEditor.targets);
        }
    }

    public enum ToonStockingPreset
    {
        SheerCharcoal25D,
        UltraSheer15D,
        OpaqueVelvet60D,
    }

    /// <summary>
    /// Public Editor helper to synchronize VividRP Toon shader keywords, pass enables,
    /// and legacy property aliases without requiring callers to reference the LWGUI assembly.
    /// </summary>
    public static class ToonMaterialUtility
    {
        private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int s_ColorId = Shader.PropertyToID("_Color");
        private static readonly int s_BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int s_AlphaClipId = Shader.PropertyToID("_AlphaClip");
        private static readonly int s_CullId = Shader.PropertyToID("_Cull");
        private static readonly int s_SoftAlphaFringeId = Shader.PropertyToID("_SoftAlphaFringe");
        private static readonly int s_AlphaFringeShDcLockId = Shader.PropertyToID("_AlphaFringeShDcLock");
        private static readonly int s_AlphaFringeLitGrazingIblId = Shader.PropertyToID("_AlphaFringeLitGrazingIbl");
        private static readonly int s_AlphaFringeSpecPreserveId = Shader.PropertyToID("_AlphaFringeSpecPreserve");
        private static readonly int s_SurfaceInkId = Shader.PropertyToID("_SurfaceInk");
        private static readonly int s_OutlineWidthId = Shader.PropertyToID("_OutlineWidth");
        private static readonly int s_EyeOverlayAlphaId = Shader.PropertyToID("_EyeOverlayAlpha");
        private static readonly int s_RMOMapId = Shader.PropertyToID("_RMOMap");
        private static readonly int s_FaceSdfOmniMapId = Shader.PropertyToID("_FaceSDFOmniMap");
        private static readonly int s_ToonMaterialTypeId = Shader.PropertyToID("_ToonMaterialType");
        private static readonly int s_ToonSkinModeId = Shader.PropertyToID("_ToonSkinMode");
        private static readonly int s_UseLightMapId = Shader.PropertyToID("_UseLightMap");
        private static readonly int s_UseSkinMaskId = Shader.PropertyToID("_UseSkinMask");
        private static readonly int s_ToonEyePartId = Shader.PropertyToID("_ToonEyePart");
        private static readonly int s_EyeBlendModeId = Shader.PropertyToID("_EyeBlendMode");
        private static readonly int s_SrcBlendId = Shader.PropertyToID("_SrcBlend");
        private static readonly int s_DstBlendId = Shader.PropertyToID("_DstBlend");
        private static readonly int s_ZTestId = Shader.PropertyToID("_ZTest");
        private static readonly int s_StencilRefId = Shader.PropertyToID("_StencilRef");
        private static readonly int s_StencilWriteMaskId = Shader.PropertyToID("_StencilWriteMask");
        private static readonly int s_BangShadowStrengthId = Shader.PropertyToID("_BangShadowStrength");
        private static readonly int s_ShellHeightId = Shader.PropertyToID("_ShellHeight");
        private static readonly int s_BodyStockingGroupId = Shader.PropertyToID("_BodyStockingGroup");
        private static readonly int s_BodySheerStrengthId = Shader.PropertyToID("_BodySheerStrength");
        private static readonly int s_BodySheerSkinColorId = Shader.PropertyToID("_BodySheerSkinColor");
        private static readonly int s_BodySheerFiberColorId = Shader.PropertyToID("_BodySheerFiberColor");
        private static readonly int s_BodySheerShadowTintId = Shader.PropertyToID("_BodySheerShadowTint");
        private static readonly int s_BodySheerDenierId = Shader.PropertyToID("_BodySheerDenier");
        private static readonly int s_BodySheerPowerId = Shader.PropertyToID("_BodySheerPower");
        private static readonly int s_BodySheerSssLiftId = Shader.PropertyToID("_BodySheerSssLift");
        private static readonly int s_BodySheerRimScaleId = Shader.PropertyToID("_BodySheerRimScale");
        private static readonly int s_BodySheerSheenColorId = Shader.PropertyToID("_BodySheerSheenColor");
        private static readonly int s_BodySheerSheenIntensityId = Shader.PropertyToID("_BodySheerSheenIntensity");
        private static readonly int s_BodySheerSheenRoughnessId = Shader.PropertyToID("_BodySheerSheenRoughness");
        private static readonly int s_BodySheerSheenAnisoId = Shader.PropertyToID("_BodySheerSheenAniso");
        private static readonly int s_BodySheerKnitScaleId = Shader.PropertyToID("_BodySheerKnitScale");
        private static readonly int s_BodySheerKnitAspectId = Shader.PropertyToID("_BodySheerKnitAspect");
        private static readonly int s_BodySheerKnitStrengthId = Shader.PropertyToID("_BodySheerKnitStrength");
        private static readonly int s_BodySheerGlintIntensityId = Shader.PropertyToID("_BodySheerGlintIntensity");
        private static readonly int s_BodySheerGlintDensityId = Shader.PropertyToID("_BodySheerGlintDensity");
        private static readonly int s_BodySheerGlintSharpnessId = Shader.PropertyToID("_BodySheerGlintSharpness");
        private static readonly int s_UseBodySheerMatCapId = Shader.PropertyToID("_UseBodySheerMatCap");
        private static readonly int s_BodySheerMatCapMapId = Shader.PropertyToID("_BodySheerMatCapMap");
        private static readonly int s_BodySheerMatCapIntensityId = Shader.PropertyToID("_BodySheerMatCapIntensity");
        private static readonly int s_DetailNormalMapId = Shader.PropertyToID("_DetailNormalMap");
        private static readonly int s_DetailNormalScaleId = Shader.PropertyToID("_DetailNormalScale");
        private static readonly int s_StockingGroupId = Shader.PropertyToID("_StockingGroup");
        private static readonly int s_StockingSkinColorId = Shader.PropertyToID("_StockingSkinColor");
        private static readonly int s_StockingFiberColorId = Shader.PropertyToID("_StockingFiberColor");
        private static readonly int s_StockingDenierId = Shader.PropertyToID("_StockingDenier");
        private static readonly int s_StockingPowerId = Shader.PropertyToID("_StockingPower");
        private static readonly int s_StockingSssLiftId = Shader.PropertyToID("_StockingSssLift");
        private static readonly int s_StockingRimScaleId = Shader.PropertyToID("_StockingRimScale");
        private static readonly int s_StockingSheenColorId = Shader.PropertyToID("_StockingSheenColor");
        private static readonly int s_StockingSheenIntensityId = Shader.PropertyToID("_StockingSheenIntensity");
        private static readonly int s_StockingSheenRoughnessId = Shader.PropertyToID("_StockingSheenRoughness");
        private static readonly int s_StockingSheenAnisoId = Shader.PropertyToID("_StockingSheenAniso");
        private static readonly int s_StockingKnitScaleId = Shader.PropertyToID("_StockingKnitScale");
        private static readonly int s_StockingKnitAspectId = Shader.PropertyToID("_StockingKnitAspect");
        private static readonly int s_StockingKnitStrengthId = Shader.PropertyToID("_StockingKnitStrength");
        private static readonly int s_StockingGlintIntensityId = Shader.PropertyToID("_StockingGlintIntensity");
        private static readonly int s_StockingGlintDensityId = Shader.PropertyToID("_StockingGlintDensity");
        private static readonly int s_StockingGlintSharpnessId = Shader.PropertyToID("_StockingGlintSharpness");
        private static readonly int s_ShadowTintId = Shader.PropertyToID("_ShadowTint");
        private static readonly int s_MatCapIntensityId = Shader.PropertyToID("_MatCapIntensity");

        private static readonly string[] s_MaterialTypeKeywords =
        {
            "_TOONMATERIALTYPE_CLOTH",
            "_TOONMATERIALTYPE_METAL",
            "_TOONMATERIALTYPE_SILK",
            "_TOONMATERIALTYPE_STOCKING",
        };

        private static readonly string[] s_SkinModeKeywords =
        {
            "_TOONSKINMODE_FACE",
            "_TOONSKINMODE_BODY",
            "_TOONSKINMODE_STOCKING",
        };

        private static readonly string[] s_EyePartKeywords =
        {
            "_TOONEYEPART_IRIS",
            "_TOONEYEPART_SCLERA",
            "_TOONEYEPART_BROWLASH",
            "_TOONEYEPART_CORNEABLEND",
            "_TOONEYEPART_EYESHADOW",
        };

        private static void SyncEnumKeywords(Material material, int propertyId, string[] keywords)
        {
            if (!material.HasProperty(propertyId))
                return;

            int activeIndex = Mathf.Clamp(Mathf.RoundToInt(material.GetFloat(propertyId)), 0, keywords.Length - 1);
            for (int i = 0; i < keywords.Length; i++)
            {
                if (i == activeIndex)
                    material.EnableKeyword(keywords[i]);
                else
                    material.DisableKeyword(keywords[i]);
            }
        }

        public static bool IsToonSkinBodyMaterial(Material material)
        {
            return material != null
                && material.HasProperty(s_ToonSkinModeId)
                && Mathf.RoundToInt(material.GetFloat(s_ToonSkinModeId)) == 1;
        }

        public static bool IsToonSkinStockingMaterial(Material material)
        {
            return material != null
                && material.HasProperty(s_ToonSkinModeId)
                && Mathf.RoundToInt(material.GetFloat(s_ToonSkinModeId)) == 2
                && material.HasProperty(s_BodySheerDenierId);
        }

        public static bool IsToonLitStockingMaterial(Material material)
        {
            return material != null
                && material.HasProperty(s_ToonMaterialTypeId)
                && Mathf.RoundToInt(material.GetFloat(s_ToonMaterialTypeId)) == 3
                && material.HasProperty(s_StockingDenierId);
        }

        public static void ApplyStockingPreset(Material material, ToonStockingPreset preset)
        {
            if (material == null)
                return;

            Color skinColor = new Color(0.99f, 0.79f, 0.75f, 1.0f);
            Color fiberColor = new Color(0.125f, 0.115f, 0.120f, 1.0f);
            Color shadowTint = new Color(0.55f, 0.50f, 0.52f, 1.0f);
            Color sheenColor = new Color(0.98f, 0.96f, 0.97f, 1.0f);
            float denier = 0.36f;
            float grazingPower = 1.68f;
            float sssLift = 0.16f;
            float sheenIntensity = 0.90f;
            float sheenRoughness = 0.51f;
            float sheenAniso = 0.50f;
            float knitScale = 2150.0f;
            float knitAspect = 0.50f;
            float knitStrength = 0.68f;
            float glintIntensity = 1.72f;
            float glintDensity = 3200.0f;
            float glintSharpness = 8.2f;

            if (preset == ToonStockingPreset.UltraSheer15D)
            {
                denier = 0.22f;
                grazingPower = 1.85f;
                sssLift = 0.20f;
                sheenIntensity = 0.85f;
                sheenRoughness = 0.48f;
                knitStrength = 0.60f;
                glintIntensity = 1.55f;
            }
            else if (preset == ToonStockingPreset.OpaqueVelvet60D)
            {
                skinColor = new Color(0.95f, 0.74f, 0.70f, 1.0f);
                fiberColor = new Color(0.058f, 0.054f, 0.064f, 1.0f);
                shadowTint = new Color(0.34f, 0.32f, 0.39f, 1.0f);
                sheenColor = new Color(0.91f, 0.89f, 0.94f, 1.0f);
                denier = 0.84f;
                grazingPower = 1.85f;
                sssLift = 0.05f;
                sheenIntensity = 0.88f;
                sheenRoughness = 0.59f;
                sheenAniso = 0.42f;
                knitStrength = 0.82f;
                glintIntensity = 0.0f;
            }

            if (material.HasProperty(s_BodySheerDenierId))
            {
                if (material.HasProperty(s_ToonSkinModeId)) material.SetFloat(s_ToonSkinModeId, 2.0f);
                if (material.HasProperty(s_BodyStockingGroupId)) material.SetFloat(s_BodyStockingGroupId, 1.0f);
                if (material.HasProperty(s_BodySheerStrengthId)) material.SetFloat(s_BodySheerStrengthId, 1.0f);
                if (material.HasProperty(s_DetailNormalScaleId)) material.SetFloat(s_DetailNormalScaleId, 0.0f);
                if (material.HasProperty(s_UseBodySheerMatCapId)) material.SetFloat(s_UseBodySheerMatCapId, 0.0f);
                if (material.HasProperty(s_BodySheerMatCapIntensityId)) material.SetFloat(s_BodySheerMatCapIntensityId, 0.0f);
                material.SetColor(s_BodySheerSkinColorId, skinColor);
                material.SetColor(s_BodySheerFiberColorId, fiberColor);
                material.SetColor(s_BodySheerShadowTintId, shadowTint);
                material.SetFloat(s_BodySheerDenierId, denier);
                material.SetFloat(s_BodySheerPowerId, grazingPower);
                material.SetFloat(s_BodySheerSssLiftId, sssLift);
                material.SetFloat(s_BodySheerRimScaleId, 0.0f);
                material.SetColor(s_BodySheerSheenColorId, sheenColor);
                material.SetFloat(s_BodySheerSheenIntensityId, sheenIntensity);
                material.SetFloat(s_BodySheerSheenRoughnessId, sheenRoughness);
                material.SetFloat(s_BodySheerSheenAnisoId, sheenAniso);
                material.SetFloat(s_BodySheerKnitScaleId, knitScale);
                material.SetFloat(s_BodySheerKnitAspectId, knitAspect);
                material.SetFloat(s_BodySheerKnitStrengthId, knitStrength);
                material.SetFloat(s_BodySheerGlintIntensityId, glintIntensity);
                material.SetFloat(s_BodySheerGlintDensityId, glintDensity);
                material.SetFloat(s_BodySheerGlintSharpnessId, glintSharpness);
            }

            if (material.HasProperty(s_StockingDenierId))
            {
                if (material.HasProperty(s_StockingGroupId)) material.SetFloat(s_StockingGroupId, 1.0f);
                if (material.HasProperty(s_DetailNormalScaleId)) material.SetFloat(s_DetailNormalScaleId, 0.0f);
                if (material.HasProperty(s_MatCapIntensityId)) material.SetFloat(s_MatCapIntensityId, 0.0f);
                if (material.HasProperty(s_ShadowTintId)) material.SetColor(s_ShadowTintId, shadowTint);
                material.SetColor(s_StockingSkinColorId, skinColor);
                material.SetColor(s_StockingFiberColorId, fiberColor);
                material.SetFloat(s_StockingDenierId, denier);
                material.SetFloat(s_StockingPowerId, grazingPower);
                material.SetFloat(s_StockingSssLiftId, sssLift);
                material.SetFloat(s_StockingRimScaleId, 0.0f);
                material.SetColor(s_StockingSheenColorId, sheenColor);
                material.SetFloat(s_StockingSheenIntensityId, sheenIntensity);
                material.SetFloat(s_StockingSheenRoughnessId, sheenRoughness);
                material.SetFloat(s_StockingSheenAnisoId, sheenAniso);
                material.SetFloat(s_StockingKnitScaleId, knitScale);
                material.SetFloat(s_StockingKnitAspectId, knitAspect);
                material.SetFloat(s_StockingKnitStrengthId, knitStrength);
                material.SetFloat(s_StockingGlintIntensityId, glintIntensity);
                material.SetFloat(s_StockingGlintDensityId, glintDensity);
                material.SetFloat(s_StockingGlintSharpnessId, glintSharpness);
            }
        }

        private static void ClampMaterialFloat(Material material, int propertyId, float min, float max)
        {
            if (!material.HasProperty(propertyId))
                return;

            float value = material.GetFloat(propertyId);
            float clamped = Mathf.Clamp(value, min, max);
            if (!Mathf.Approximately(value, clamped))
                material.SetFloat(propertyId, clamped);
        }

        public static void SetupToonMaterial(Material material)
        {
            if (material == null)
                return;

            bool alphaClip = material.HasProperty(s_AlphaClipId) && material.GetFloat(s_AlphaClipId) > 0.5f;
            SyncEnumKeywords(material, s_ToonMaterialTypeId, s_MaterialTypeKeywords);
            SyncEnumKeywords(material, s_ToonSkinModeId, s_SkinModeKeywords);

            bool hasSkinMode = material.HasProperty(s_ToonSkinModeId);
            int skinMode = hasSkinMode ? Mathf.Clamp(Mathf.RoundToInt(material.GetFloat(s_ToonSkinModeId)), 0, s_SkinModeKeywords.Length - 1) : -1;
            bool isSkinFaceMode = hasSkinMode && skinMode == 0;
            bool isSkinBodyMode = hasSkinMode && skinMode == 1;
            bool isSkinStockingMode = hasSkinMode && skinMode == 2;

            bool hasMaterialType = material.HasProperty(s_ToonMaterialTypeId);
            bool isLitStockingMode = hasMaterialType && Mathf.RoundToInt(material.GetFloat(s_ToonMaterialTypeId)) == 3;

            if (hasSkinMode)
                material.SetShaderPassEnabled(VividToonConstants.FaceShadowShaderTagName, isSkinFaceMode);

            bool isTransparentEyeOverlay = false;
            bool isEyeShadowOverlay = false;
            int eyePart = -1;
            bool isToonEyeMaterial = material.HasProperty(s_ToonEyePartId);
            if (isToonEyeMaterial)
            {
                SyncEnumKeywords(material, s_ToonEyePartId, s_EyePartKeywords);
                eyePart = Mathf.Clamp(Mathf.RoundToInt(material.GetFloat(s_ToonEyePartId)), 0, s_EyePartKeywords.Length - 1);
                isTransparentEyeOverlay = eyePart >= 3; // CorneaBlend (3) or EyeShadow (4)
                isEyeShadowOverlay = eyePart == 4;
            }
            bool eyeReceivesStencilBangShadow = isToonEyeMaterial
                && !isTransparentEyeOverlay
                && (eyePart == 0 || eyePart == 1) // Iris (0) or Sclera (1)
                && (!material.HasProperty(s_BangShadowStrengthId) || material.GetFloat(s_BangShadowStrengthId) > 1e-4f);
            if (isToonEyeMaterial)
                material.SetShaderPassEnabled(VividToonConstants.FaceShadowShaderTagName, eyeReceivesStencilBangShadow);

            int softAlphaMode = material.HasProperty(s_SoftAlphaFringeId)
                ? Mathf.RoundToInt(material.GetFloat(s_SoftAlphaFringeId))
                : 0;
            bool isFullTranslucentOverlay = !isTransparentEyeOverlay && softAlphaMode >= 2;

            if (isTransparentEyeOverlay)
            {
                material.DisableKeyword("_ALPHATEST_ON");
                int eyeBlendMode = material.HasProperty(s_EyeBlendModeId)
                    ? Mathf.RoundToInt(material.GetFloat(s_EyeBlendModeId))
                    : 0;
                if (eyeBlendMode == 2)
                {
                    // Pure multiplicative eyelid socket shadow (Blend DstColor Zero, matching GFL2 EID 3203).
                    if (material.HasProperty(s_SrcBlendId))
                        material.SetFloat(s_SrcBlendId, (float)BlendMode.DstColor);
                    if (material.HasProperty(s_DstBlendId))
                        material.SetFloat(s_DstBlendId, (float)BlendMode.Zero);
                }
                else
                {
                    bool isAdditive = eyeBlendMode == 1;
                    if (material.HasProperty(s_SrcBlendId))
                        material.SetFloat(s_SrcBlendId, (float)BlendMode.SrcAlpha);
                    if (material.HasProperty(s_DstBlendId))
                        material.SetFloat(s_DstBlendId, (float)(isAdditive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
                }
                if (material.HasProperty(s_ZTestId))
                    material.SetFloat(s_ZTestId, (float)CompareFunction.LessEqual);
                if (material.HasProperty(s_StencilWriteMaskId))
                    material.SetFloat(s_StencilWriteMaskId, 0.0f);

                // Sort strictly after opaque Geometry (2000) and AlphaTest (2450) while remaining inside
                // ToonCharacterForwardPass's RenderQueueRange.Opaque [0..2500] bucket with zero extra pass.
                // EyeShadow (2488) renders before CorneaBlend (2490) so eyelid shadow never dims crisp catchlights.
                material.SetOverrideTag("RenderType", "Transparent");
                material.renderQueue = (int)RenderQueue.AlphaTest + (isEyeShadowOverlay ? 38 : 40);
                material.SetShaderPassEnabled("VividPreDepth", false);
                material.SetShaderPassEnabled("VividGBuffer", false);
                material.SetShaderPassEnabled("MotionVectors", false);
            }
            else if (isFullTranslucentOverlay)
            {
                // Post-outline full translucent overlay (GFL2 Colour Pass #5: sheer stockings / lace skirts):
                // Never writes PreDepth / GBuffer / MotionVectors / Opaque Forward so underlying BodySkin
                // and silhouettes render intact first; renders back-then-front strictly after ToonOutlinePass.
                CoreUtils.SetKeyword(material, "_ALPHATEST_ON", alphaClip);
                material.SetOverrideTag("RenderType", "Transparent");
                if (material.renderQueue < (int)RenderQueue.AlphaTest || material.renderQueue >= 2500)
                    material.renderQueue = (int)RenderQueue.AlphaTest + 5;

                material.SetShaderPassEnabled("VividPreDepth", false);
                material.SetShaderPassEnabled("VividGBuffer", false);
                material.SetShaderPassEnabled("MotionVectors", false);
                material.SetShaderPassEnabled(VividToonConstants.ForwardShaderTagName, false);
                material.SetShaderPassEnabled("ShadowCaster", alphaClip);
            }
            else
            {
                if (material.HasProperty(s_SrcBlendId))
                    material.SetFloat(s_SrcBlendId, (float)BlendMode.One);
                if (material.HasProperty(s_DstBlendId))
                    material.SetFloat(s_DstBlendId, (float)BlendMode.Zero);
                if (material.HasProperty(s_ZTestId))
                    material.SetFloat(s_ZTestId, (float)CompareFunction.Equal);
                if (material.HasProperty(s_StencilRefId))
                    material.SetFloat(s_StencilRefId, eyeReceivesStencilBangShadow
                        ? VividToonConstants.EyeBangReceiverStencilRef
                        : VividToonConstants.EyeBrowStencilRef);
                if (material.HasProperty(s_StencilWriteMaskId))
                    material.SetFloat(s_StencilWriteMaskId, isToonEyeMaterial
                        ? VividToonConstants.ToonEyeStencilWriteMask
                        : VividToonConstants.ToonStencilWriteMask);

                material.SetShaderPassEnabled("VividPreDepth", true);
                material.SetShaderPassEnabled("VividGBuffer", true);
                material.SetShaderPassEnabled("MotionVectors", true);
                material.SetShaderPassEnabled(VividToonConstants.ForwardShaderTagName, true);
                material.SetShaderPassEnabled("ShadowCaster", true);

                if (alphaClip)
                {
                    material.EnableKeyword("_ALPHATEST_ON");
                    material.SetOverrideTag("RenderType", "TransparentCutout");
                    material.renderQueue = (int)RenderQueue.AlphaTest;
                }
                else
                {
                    material.DisableKeyword("_ALPHATEST_ON");
                    material.SetOverrideTag("RenderType", "Opaque");
                    material.renderQueue = (int)RenderQueue.Geometry;
                }
            }

            if (material.HasProperty(s_SoftAlphaFringeId))
            {
                bool hasDualPassFringe = alphaClip && !isTransparentEyeOverlay && softAlphaMode == 1;
                bool hasAlphaFringe = hasDualPassFringe || isFullTranslucentOverlay;
                bool isDoubleSided = material.HasProperty(s_CullId) && material.GetFloat(s_CullId) < 0.5f;
                material.SetShaderPassEnabled(VividToonConstants.AlphaFringeBackShaderTagName, isFullTranslucentOverlay && isDoubleSided);
                material.SetShaderPassEnabled(VividToonConstants.AlphaFringeShaderTagName, hasAlphaFringe);
            }

            if (material.HasProperty(s_SurfaceInkId))
                CoreUtils.SetKeyword(material, "_TOON_SURFACE_INK", material.GetFloat(s_SurfaceInkId) > 0.5f);

            if (material.HasProperty(s_OutlineWidthId))
            {
                bool hasOutline = !isFullTranslucentOverlay && material.GetFloat(s_OutlineWidthId) > 1e-4f;
                material.SetShaderPassEnabled(VividToonConstants.OutlineShaderTagName, hasOutline);
            }

            if (material.HasProperty(s_EyeOverlayAlphaId))
            {
                bool hasOverlay = material.GetFloat(s_EyeOverlayAlphaId) > 1e-4f;
                material.SetShaderPassEnabled(VividToonConstants.EyeOverlayShaderTagName, hasOverlay);
            }

            if (material.HasProperty(s_RMOMapId))
            {
                bool hasRmoMap = material.GetTexture(s_RMOMapId) != null;
                if (hasRmoMap)
                    material.EnableKeyword("_RMOMAP");
                else
                    material.DisableKeyword("_RMOMAP");
            }

            if (material.HasProperty(s_FaceSdfOmniMapId))
            {
                bool hasFaceSdfOmniMap = isSkinFaceMode && material.GetTexture(s_FaceSdfOmniMapId) != null;
                CoreUtils.SetKeyword(material, "_FACE_SDF_OMNI", hasFaceSdfOmniMap);
            }

            if (material.HasProperty(s_UseLightMapId))
            {
                bool enableIlm = !isLitStockingMode && material.GetFloat(s_UseLightMapId) > 0.5f;
                CoreUtils.SetKeyword(material, "_USE_ILM_MAP", enableIlm);
            }

            if (material.HasProperty(s_UseSkinMaskId))
            {
                bool enableSkinMask = !isSkinStockingMode && material.GetFloat(s_UseSkinMaskId) > 0.5f;
                CoreUtils.SetKeyword(material, "_USE_SKIN_MASK", enableSkinMask);
            }

            if (material.HasProperty(s_DetailNormalMapId) && material.HasProperty(s_DetailNormalScaleId))
            {
                bool allowDetailNormal = (!hasSkinMode || isSkinBodyMode) && !isLitStockingMode;
                bool enableDetailNormal = allowDetailNormal
                    && material.GetTexture(s_DetailNormalMapId) != null
                    && material.GetFloat(s_DetailNormalScaleId) > 1e-4f;
                CoreUtils.SetKeyword(material, "_DETAIL_NORMALMAP", enableDetailNormal);
            }

            if (material.HasProperty(s_BodySheerGlintIntensityId))
            {
                bool enableGlint = isSkinStockingMode && material.GetFloat(s_BodySheerGlintIntensityId) > 1e-4f;
                CoreUtils.SetKeyword(material, "_STOCKING_GLINT", enableGlint);
            }
            else if (material.HasProperty(s_StockingGlintIntensityId))
            {
                bool enableGlint = isLitStockingMode && material.GetFloat(s_StockingGlintIntensityId) > 1e-4f;
                CoreUtils.SetKeyword(material, "_STOCKING_GLINT", enableGlint);
            }

            if (material.HasProperty(s_UseBodySheerMatCapId))
            {
                bool enableLegacyMatCap = isSkinStockingMode
                    && material.GetFloat(s_UseBodySheerMatCapId) > 0.5f
                    && material.HasProperty(s_BodySheerMatCapMapId)
                    && material.GetTexture(s_BodySheerMatCapMapId) != null
                    && material.HasProperty(s_BodySheerMatCapIntensityId)
                    && material.GetFloat(s_BodySheerMatCapIntensityId) > 1e-4f;
                CoreUtils.SetKeyword(material, "_BODY_SHEER_MATCAP", enableLegacyMatCap);
            }

            if (material.HasProperty(s_ShellHeightId) && !material.enableInstancing)
                material.enableInstancing = true;

            if (material.HasProperty(s_BaseColorId) && material.HasProperty(s_ColorId))
                material.SetColor(s_ColorId, material.GetColor(s_BaseColorId));
            if (material.HasProperty(s_BaseMapId) && material.HasProperty(s_MainTexId))
                material.SetTexture(s_MainTexId, material.GetTexture(s_BaseMapId));

            ClampMaterialFloat(material, s_BodySheerPowerId, 0.5f, 4.0f);
            ClampMaterialFloat(material, s_BodySheerKnitScaleId, 64.0f, 3200.0f);
            ClampMaterialFloat(material, s_BodySheerGlintDensityId, 128.0f, 4800.0f);
            ClampMaterialFloat(material, s_StockingPowerId, 0.5f, 4.0f);
            ClampMaterialFloat(material, s_StockingKnitScaleId, 64.0f, 3200.0f);
            ClampMaterialFloat(material, s_StockingGlintDensityId, 128.0f, 4800.0f);
            ClampMaterialFloat(material, s_AlphaFringeShDcLockId, 0.0f, 1.0f);
            ClampMaterialFloat(material, s_AlphaFringeLitGrazingIblId, 0.0f, 2.5f);
            ClampMaterialFloat(material, s_AlphaFringeSpecPreserveId, 0.0f, 1.0f);
        }
    }
}
