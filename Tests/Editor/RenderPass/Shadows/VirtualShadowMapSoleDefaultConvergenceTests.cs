using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Tests.Editor.RenderPass.Shadows
{
    public sealed class VirtualShadowMapSoleDefaultConvergenceTests
    {
        [Test]
        public void Volume_UsesVSMUnconditionally_EvenWhenLegacyToggleIsFalse()
        {
            var volume = ScriptableObject.CreateInstance<CascadedShadowSettingsVolume>();
            try
            {
                Assert.That(volume.enableVirtualShadowMapPrototype.value, Is.True);
                Assert.That(volume.UseVirtualShadowMaps, Is.True);
                Assert.That(volume.virtualShadowMapLocalLights.value, Is.True);

                // Legacy VolumeProfile assets may deserialize enableVirtualShadowMapPrototype = false.
                volume.enableVirtualShadowMapPrototype.Override(false);
                Assert.That(volume.UseVirtualShadowMaps, Is.True,
                    "VSM must remain active as the sole shadow path regardless of legacy prototype flag.");
            }
            finally
            {
                Object.DestroyImmediate(volume);
            }
        }

        [Test]
        public void CSMShadowPass_RetiredShim_Keeps1x1PlaceholderWithoutFullAtlasAllocation()
        {
            var pass = new CSMShadowPass();
            try
            {
                pass.Create();
                using var frameData = new ContextContainer();
                var shadowData = frameData.GetOrCreate<VividShadowData>();
                shadowData.isCSMActive = true;
                shadowData.cascadeCount = 4;
                shadowData.cascadeResolution = 2048;

                pass.Prepare(frameData);
                Assert.That(pass.ShadowAtlasTexture.desc.Width, Is.EqualTo(1),
                    "Retired CSMShadowPass must never resize CSMShadowAtlas to a full shadow resolution.");
                Assert.That(pass.ShadowAtlasTexture.desc.Height, Is.EqualTo(1));
                Assert.That(pass.ShadowAtlasTexture.desc.ClearBuffer, Is.False);
            }
            finally
            {
                pass.Dispose();
            }
        }

        [Test]
        public void WorldSpaceVSMConsumers_ComputeShadersImportCleanly()
        {
            string[] shaderPaths =
            {
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Volumetric/VolumetricLighting.compute",
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Sky/SkyLUTGenerator.compute",
                "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Hair/StrandHairShading.compute",
            };

            foreach (string path in shaderPaths)
            {
                ComputeShader cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                if (cs == null)
                    cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(path.Replace("com.vivid.render-pipelines", "VividRP"));
                Assert.That(cs, Is.Not.Null, $"Expected compute shader to load cleanly: {path}");
                Assert.That(ShaderUtil.GetComputeShaderMessageCount(cs), Is.EqualTo(0),
                    $"Compute shader must have 0 compile errors/warnings: {path}");
            }
        }
    }
}
