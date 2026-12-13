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
        private static readonly int s_StencilWriteMaskId = Shader.PropertyToID("_StencilWriteMask");
        private static readonly int s_ShellHeightId = Shader.PropertyToID("_ShellHeight");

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

        public static void SetupToonMaterial(Material material)
        {
            if (material == null)
                return;

            bool alphaClip = material.HasProperty(s_AlphaClipId) && material.GetFloat(s_AlphaClipId) > 0.5f;
            SyncEnumKeywords(material, s_ToonMaterialTypeId, s_MaterialTypeKeywords);
            SyncEnumKeywords(material, s_ToonSkinModeId, s_SkinModeKeywords);

            bool isTransparentEyeOverlay = false;
            if (material.HasProperty(s_ToonEyePartId))
            {
                SyncEnumKeywords(material, s_ToonEyePartId, s_EyePartKeywords);
                int eyePart = Mathf.Clamp(Mathf.RoundToInt(material.GetFloat(s_ToonEyePartId)), 0, s_EyePartKeywords.Length - 1);
                isTransparentEyeOverlay = eyePart >= 3; // CorneaBlend (3) or EyeShadow (4)
            }

            if (isTransparentEyeOverlay)
            {
                material.DisableKeyword("_ALPHATEST_ON");
                bool isAdditive = material.HasProperty(s_EyeBlendModeId) && material.GetFloat(s_EyeBlendModeId) > 0.5f;
                if (material.HasProperty(s_SrcBlendId))
                    material.SetFloat(s_SrcBlendId, (float)BlendMode.SrcAlpha);
                if (material.HasProperty(s_DstBlendId))
                    material.SetFloat(s_DstBlendId, (float)(isAdditive ? BlendMode.One : BlendMode.OneMinusSrcAlpha));
                if (material.HasProperty(s_ZTestId))
                    material.SetFloat(s_ZTestId, (float)CompareFunction.LessEqual);
                if (material.HasProperty(s_StencilWriteMaskId))
                    material.SetFloat(s_StencilWriteMaskId, 0.0f);

                // Sort strictly after opaque Geometry (2000) and AlphaTest (2450) while remaining inside
                // ToonCharacterForwardPass's RenderQueueRange.Opaque [0..2500] bucket with zero extra pass.
                material.SetOverrideTag("RenderType", "Transparent");
                material.renderQueue = (int)RenderQueue.AlphaTest + 40;
                material.SetShaderPassEnabled("VividPreDepth", false);
                material.SetShaderPassEnabled("VividGBuffer", false);
                material.SetShaderPassEnabled("MotionVectors", false);
            }
            else
            {
                if (material.HasProperty(s_SrcBlendId))
                    material.SetFloat(s_SrcBlendId, (float)BlendMode.One);
                if (material.HasProperty(s_DstBlendId))
                    material.SetFloat(s_DstBlendId, (float)BlendMode.Zero);
                if (material.HasProperty(s_ZTestId))
                    material.SetFloat(s_ZTestId, (float)CompareFunction.Equal);
                if (material.HasProperty(s_StencilWriteMaskId))
                    material.SetFloat(s_StencilWriteMaskId, 192.0f);

                material.SetShaderPassEnabled("VividPreDepth", true);
                material.SetShaderPassEnabled("VividGBuffer", true);
                material.SetShaderPassEnabled("MotionVectors", true);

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

            if (material.HasProperty(s_OutlineWidthId))
            {
                bool hasOutline = material.GetFloat(s_OutlineWidthId) > 1e-4f;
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
                bool hasFaceSdfOmniMap = material.GetTexture(s_FaceSdfOmniMapId) != null;
                if (hasFaceSdfOmniMap)
                    material.EnableKeyword("_FACE_SDF_OMNI");
                else
                    material.DisableKeyword("_FACE_SDF_OMNI");
            }

            if (material.HasProperty(s_UseLightMapId))
            {
                if (material.GetFloat(s_UseLightMapId) > 0.5f)
                    material.EnableKeyword("_USE_ILM_MAP");
                else
                    material.DisableKeyword("_USE_ILM_MAP");
            }

            if (material.HasProperty(s_UseSkinMaskId))
            {
                if (material.GetFloat(s_UseSkinMaskId) > 0.5f)
                    material.EnableKeyword("_USE_SKIN_MASK");
                else
                    material.DisableKeyword("_USE_SKIN_MASK");
            }

            if (material.HasProperty(s_ShellHeightId) && !material.enableInstancing)
                material.enableInstancing = true;

            if (material.HasProperty(s_BaseColorId) && material.HasProperty(s_ColorId))
                material.SetColor(s_ColorId, material.GetColor(s_BaseColorId));
            if (material.HasProperty(s_BaseMapId) && material.HasProperty(s_MainTexId))
                material.SetTexture(s_MainTexId, material.GetTexture(s_BaseMapId));
        }
    }
}
