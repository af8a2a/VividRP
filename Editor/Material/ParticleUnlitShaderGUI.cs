using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Editor
{
    public sealed class ParticleUnlitShaderGUI : LWGUI.LWGUI
    {
        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            base.AssignNewShaderToMaterial(material, oldShader, newShader);
            ParticleUnlitMaterialUtility.SetupMaterial(material, oldShader, true);
        }

        public override void ValidateMaterial(Material material)
        {
            base.ValidateMaterial(material);
            ParticleUnlitMaterialUtility.SetupMaterial(material, null, true);
        }
    }

    internal static class ParticleUnlitMaterialUtility
    {
        internal const string ParticleUnlitShaderName = "VividRP/Particles/Unlit";
        private const string ParticleUnlitShaderRelativePath = "Shaders/Particles/ParticleUnlit.shader";
        private const float EnabledThreshold = 0.5f;

        private const string DetailColorMapKeyword = "_DETAIL_COLOR_MAP_ON";
        private const string NoiseDistortionKeyword = "_NOISE_DISTORTION_ON";
        private const string DissolveKeyword = "_DISSOLVE_ON";

        internal static Shader GetParticleUnlitShader()
        {
            Shader shader = Shader.Find(ParticleUnlitShaderName);
            if (shader != null)
                return shader;

            string[] candidatePaths = VividPackagePathUtility.GetCandidateAssetPaths(ParticleUnlitShaderRelativePath);
            for (int index = 0; index < candidatePaths.Length; index++)
            {
                shader = AssetDatabase.LoadAssetAtPath<Shader>(candidatePaths[index]);
                if (shader != null)
                    return shader;
            }

            return null;
        }

        internal static void SetupMaterial(Material material, Shader oldShader, bool logWarnings)
        {
            UnlitMaterialUtility.SetupMaterial(material, oldShader, logWarnings);
            SyncParticleVfxKeywords(material);
        }

        internal static void SyncParticleVfxKeywords(Material material)
        {
            if (material == null)
                return;

            SyncKeywordFromFloat(material, "_DetailEnabled", DetailColorMapKeyword);
            SyncKeywordFromFloat(material, "_NoiseDistortionEnabled", NoiseDistortionKeyword);
            SyncKeywordFromFloat(material, "_DissolveEnabled", DissolveKeyword);
        }

        private static void SyncKeywordFromFloat(Material material, string propertyName, string keyword)
        {
            bool enabled = material.HasProperty(propertyName) && material.GetFloat(propertyName) > EnabledThreshold;
            CoreUtils.SetKeyword(material, keyword, enabled);
        }
    }
}
