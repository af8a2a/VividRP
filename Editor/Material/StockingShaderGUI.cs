using UnityEditor;
using UnityEngine;

namespace VividRP.Editor
{
    /// <summary>
    /// Material Inspector for <c>VividRP/Material/Fabric/StockingSlab</c> (Phase 1 sheer stockings/tights over skin).
    /// Synchronizes double-sided GI, render queue, and base texture/color aliases with LWGUI.
    /// </summary>
    public sealed class StockingShaderGUI : LWGUI.LWGUI
    {
        private static readonly int s_CullId = Shader.PropertyToID("_Cull");
        private static readonly int s_StockingColorId = Shader.PropertyToID("_StockingColor");
        private static readonly int s_ColorId = Shader.PropertyToID("_Color");
        private static readonly int s_BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexId = Shader.PropertyToID("_MainTex");

        protected override bool ShowLogo => false;

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupStockingMaterial(material);
        }

        public override void ValidateMaterial(Material material)
        {
            base.ValidateMaterial(material);
            SetupStockingMaterial(material);
            GPUDriven.GPUDrivenMaterialProxyAutoSyncService.QueueMaterial(material);
        }

        internal static void SetupStockingMaterial(Material material)
        {
            if (material == null)
                return;

            material.SetOverrideTag("RenderType", "Opaque");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Geometry;

            bool doubleSided = material.HasProperty(s_CullId) && material.GetFloat(s_CullId) < 0.5f;
            material.doubleSidedGI = doubleSided;

            if (material.HasProperty(s_StockingColorId) && material.HasProperty(s_ColorId))
                material.SetColor(s_ColorId, material.GetColor(s_StockingColorId));
            if (material.HasProperty(s_BaseMapId) && material.HasProperty(s_MainTexId))
                material.SetTexture(s_MainTexId, material.GetTexture(s_BaseMapId));
        }
    }
}
