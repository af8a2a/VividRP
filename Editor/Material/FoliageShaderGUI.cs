using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Editor
{
    /// <summary>
    /// Material Inspector for <c>VividRP/Material/Foliage/FoliageSlab</c> (UE 5 Two-Sided Foliage Substrate Slab).
    /// Synchronizes alpha-clip keywords, render queue, double-sided GI, and GPUDriven MaterialProxy sync.
    /// </summary>
    public sealed class FoliageShaderGUI : LWGUI.LWGUI
    {
        private static readonly int s_CullId = Shader.PropertyToID("_Cull");
        private static readonly int s_AlphaClipId = Shader.PropertyToID("_AlphaClip");
        private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int s_ColorId = Shader.PropertyToID("_Color");
        private static readonly int s_BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");

        protected override bool ShowLogo => false;

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupFoliageMaterial(material);
        }

        public override void ValidateMaterial(Material material)
        {
            base.ValidateMaterial(material);
            SetupFoliageMaterial(material);
            GPUDriven.GPUDrivenMaterialProxyAutoSyncService.QueueMaterial(material);
        }

        internal static void SetupFoliageMaterial(Material material)
        {
            if (material == null)
                return;

            bool alphaClip = !material.HasProperty(s_AlphaClipId) || material.GetFloat(s_AlphaClipId) > 0.5f;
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

            bool doubleSided = !material.HasProperty(s_CullId) || material.GetFloat(s_CullId) < 0.5f;
            material.doubleSidedGI = doubleSided;

            if (material.HasProperty(s_BaseColorId) && material.HasProperty(s_ColorId))
                material.SetColor(s_ColorId, material.GetColor(s_BaseColorId));
            if (material.HasProperty(s_BaseMapId) && material.HasProperty(s_MainTexId))
                material.SetTexture(s_MainTexId, material.GetTexture(s_BaseMapId));
        }
    }
}
