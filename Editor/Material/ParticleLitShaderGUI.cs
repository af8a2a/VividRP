using UnityEditor;
using UnityEngine;

namespace VividRP.Editor
{
    public sealed class ParticleLitShaderGUI : LWGUI.LWGUI
    {
        private static readonly int s_BumpMapId = Shader.PropertyToID("_BumpMap");

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            SetupMaterial(material, oldShader);
        }

        public override void ValidateMaterial(Material material)
        {
            base.ValidateMaterial(material);
            SetupMaterial(material, null);
        }

        private static void SetupMaterial(Material material, Shader oldShader)
        {
            if (material == null)
                return;

            ParticleUnlitMaterialUtility.SetupMaterial(material, oldShader, true);

            bool hasNormalMap = material.HasProperty(s_BumpMapId) && material.GetTexture(s_BumpMapId) != null;
            if (hasNormalMap)
                material.EnableKeyword("_NORMALMAP");
            else
                material.DisableKeyword("_NORMALMAP");
        }
    }
}
