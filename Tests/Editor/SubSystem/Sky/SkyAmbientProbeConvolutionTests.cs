using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Editor.Tests
{
    public class SkyAmbientProbeConvolutionTests
    {

        [Test]
        public void SkyManager_HasValidSkyTexture_RequiresCreatedCubemapRenderTexture()
        {
            var method = typeof(SkyManager).GetMethod("HasValidSkyTexture", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);

            var texture2D = new Texture2D(4, 4);
            var cubemap = new RenderTexture(16, 16, 0)
            {
                dimension = TextureDimension.Cube,
                volumeDepth = 6
            };

            try
            {
                Assert.That(InvokeHasValidSkyTexture(method, null), Is.False);
                Assert.That(InvokeHasValidSkyTexture(method, texture2D), Is.False);
                Assert.That(InvokeHasValidSkyTexture(method, cubemap), Is.False);

                cubemap.Create();

                Assert.That(InvokeHasValidSkyTexture(method, cubemap), Is.True);
            }
            finally
            {
                cubemap.Release();
                Object.DestroyImmediate(cubemap);
                Object.DestroyImmediate(texture2D);
            }
        }

        [Test]
        public void SkyManager_BuildAmbientProbeInputScale_AppliesExposureAndAffectsHash()
        {
            var scaleMethod = typeof(SkyManager).GetMethod(
                "BuildAmbientProbeInputScale",
                BindingFlags.Static | BindingFlags.NonPublic);
            var hashMethod = typeof(SkyManager).GetMethod(
                "BuildVolumetricAmbientProbeHash",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(scaleMethod, Is.Not.Null);
            Assert.That(hashMethod, Is.Not.Null);

            var unitScale = (Vector4)scaleMethod.Invoke(null, new object[] { Color.white, 1.0f });
            var exposedScale = (Vector4)scaleMethod.Invoke(null, new object[] { new Color(1.0f, 0.5f, 0.25f, 1.0f), 473.214f });

            Assert.That(unitScale, Is.EqualTo(new Vector4(1.0f, 1.0f, 1.0f, 1.0f)));
            Assert.That(exposedScale.x, Is.EqualTo(473.214f).Within(1e-3f));
            Assert.That(exposedScale.y, Is.EqualTo(236.607f).Within(1e-3f));
            Assert.That(exposedScale.z, Is.EqualTo(118.3035f).Within(1e-3f));
            Assert.That(exposedScale.w, Is.EqualTo(1.0f));

            var hashUnit = (int)hashMethod.Invoke(null, new object[] { 12345, Vector4.zero, unitScale });
            var hashExposed = (int)hashMethod.Invoke(null, new object[] { 12345, Vector4.zero, exposedScale });
            Assert.That(hashExposed, Is.Not.EqualTo(hashUnit));
        }

        private static bool InvokeHasValidSkyTexture(MethodInfo method, Texture texture)
        {
            return (bool)method.Invoke(null, new object[] { texture });
        }
    }
}
