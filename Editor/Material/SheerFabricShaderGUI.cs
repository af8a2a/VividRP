using UnityEditor;
using UnityEngine;

namespace VividRP.Editor
{
    /// <summary>
    /// Material Inspector for <c>VividRP/Material/Fabric/SheerFabric</c> (Phase 2 sheer chiffon, organza, and veil).
    /// Enforces Transparent render queue and synchronizes color/texture aliases with LWGUI.
    /// </summary>
    public sealed class SheerFabricShaderGUI : LWGUI.LWGUI
    {
        private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int s_ColorId = Shader.PropertyToID("_Color");
        private static readonly int s_BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");

        protected override bool ShowLogo => false;

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupSheerFabricMaterial(material);
        }

        public override void ValidateMaterial(Material material)
        {
            base.ValidateMaterial(material);
            SetupSheerFabricMaterial(material);
        }

        internal static void SetupSheerFabricMaterial(Material material)
        {
            if (material == null)
                return;

            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            material.doubleSidedGI = true;

            if (material.HasProperty(s_BaseColorId) && material.HasProperty(s_ColorId))
                material.SetColor(s_ColorId, material.GetColor(s_BaseColorId));
            if (material.HasProperty(s_BaseMapId) && material.HasProperty(s_MainTexId))
                material.SetTexture(s_MainTexId, material.GetTexture(s_BaseMapId));
        }
    }
}
