using System;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Tests.Editor.RenderPass.Shadows
{
    public sealed class VirtualShadowMapUnityMeshRendererPhase1Tests
    {
        [TestCase("Shaders/Material/Eye/Eye.shader")]
        [TestCase("Shaders/Material/Glass/Glass.shader")]
        [TestCase("Shaders/Material/Fabric/SheerFabric.shader")]
        [TestCase("Shaders/Material/Unlit/Unlit.shader")]
        [TestCase("Shaders/Material/TerrainLit/TerrainLit.shader")]
        public void BuiltInMaterialShaders_SatisfyVividVSMCasterV2Contract(string relativePath)
        {
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/com.vivid.render-pipelines/" + relativePath);
            if (shader == null)
                shader = AssetDatabase.LoadAssetAtPath<Shader>("Packages/VividRP/" + relativePath);
            Assert.That(shader, Is.Not.Null, $"Expected built-in shader at {relativePath}.");

            var mat = new Material(shader);
            try
            {
                bool valid = VirtualShadowMapUnityCasterCompatibility.TryValidateMaterial(
                    mat, out Shader unsupportedShader, out string unsupportedPass);
                Assert.That(valid, Is.True,
                    $"Shader '{shader.name}' failed VividVSMCaster=2 validation on pass '{unsupportedPass}' ({unsupportedShader?.name}).");

                int passIdx = VirtualShadowMapUnityCasterCompatibility.FindCompatibleShadowCasterPassIndex(mat);
                Assert.That(passIdx, Is.GreaterThanOrEqualTo(0),
                    $"Shader '{shader.name}' must expose an enabled VSM-compatible ShadowCaster pass.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(mat);
            }
        }

        [Test]
        public void LocalUnityCasterCulling_SpotPointRectFrustumAndZeroGC()
        {
            var registry = new VirtualShadowMapRegistry();
            var descriptors = new[]
            {
                new VividVSMLocalLightDescriptor
                {
                    LightEntityId = 401ul,
                    LightType = VividVSMLightType.Spot,
                    PositionWS = Vector3.zero,
                    Rotation = Quaternion.identity, // Looks +Z
                    Range = 10f,
                    SpotAngle = 60f,
                    MaxResolution = 512,
                    PunctualLightIndex = 0u,
                },
                new VividVSMLocalLightDescriptor
                {
                    LightEntityId = 402ul,
                    LightType = VividVSMLightType.Rect,
                    PositionWS = new Vector3(0f, 0f, 0f),
                    Rotation = Quaternion.identity, // Forward +Z
                    Range = 12f,
                    SpotAngle = 90f,
                    MaxResolution = 512,
                    IsAreaLight = true,
                    PunctualLightIndex = 0u,
                },
            };

            registry.PrepareFrame(1ul, directionalLayout: null, descriptors, descriptors.Length);
            Assert.That(registry.DirectionalCount, Is.EqualTo(0));
            Assert.That(registry.ProjectionCount, Is.EqualTo(7)); // 1 Spot + 6 Rect cube faces

            var planes = new Vector4[6];
            ref readonly VirtualShadowMapProjection spotProj = ref registry.Projections[0];
            VirtualShadowMapUnityLocalCasterRenderer.ExtractReverseZFrustumPlanes(in spotProj.WorldToClip, planes);

            // Spot looks +Z, 60 deg FOV, range 10.
            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(
                in spotProj, planes, new Bounds(new Vector3(0f, 0f, 5f), Vector3.one)), Is.True,
                "Bounds directly inside Spot frustum must pass culling.");
            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(
                in spotProj, planes, new Bounds(new Vector3(0f, 0f, -4f), Vector3.one)), Is.False,
                "Bounds behind Spot light must be culled.");
            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(
                in spotProj, planes, new Bounds(new Vector3(0f, 0f, 15f), Vector3.one)), Is.False,
                "Bounds beyond Spot range must be culled.");
            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(
                in spotProj, planes, new Bounds(new Vector3(6f, 0f, 2f), Vector3.one)), Is.False,
                "Bounds far outside Spot cone must be culled.");

            // Rect AreaLight looks +Z: front hemisphere (+Z face = index 1 + 4 = 5) passes,
            // while bounds strictly behind Rect (z = -3) must be culled on ALL 6 cube faces!
            ref readonly VirtualShadowMapProjection rectPosZ = ref registry.Projections[1 + 4];
            VirtualShadowMapUnityLocalCasterRenderer.ExtractReverseZFrustumPlanes(in rectPosZ.WorldToClip, planes);
            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(
                in rectPosZ, planes, new Bounds(new Vector3(0f, 0f, 4f), Vector3.one)), Is.True,
                "Bounds in front of Rect AreaLight (+Z face) must pass.");

            Bounds behindRect = new Bounds(new Vector3(0f, 0f, -4f), Vector3.one);
            for (int f = 0; f < 6; f++)
            {
                ref readonly VirtualShadowMapProjection faceProj = ref registry.Projections[1 + f];
                VirtualShadowMapUnityLocalCasterRenderer.ExtractReverseZFrustumPlanes(in faceProj.WorldToClip, planes);
                Assert.That(VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(
                    in faceProj, planes, behindRect), Is.False,
                    $"Bounds behind Rect AreaLight plane must be culled on cube face {f}.");
            }

            // Steady-state 0B GC verification for culling loop.
            Bounds testBounds = new Bounds(new Vector3(0f, 0f, 5f), Vector3.one);
            for (int w = 0; w < 16; w++)
            {
                VirtualShadowMapUnityLocalCasterRenderer.ExtractReverseZFrustumPlanes(in spotProj.WorldToClip, planes);
                _ = VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(in spotProj, planes, testBounds);
            }
            _ = GC.GetAllocatedBytesForCurrentThread();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 128; i++)
            {
                VirtualShadowMapUnityLocalCasterRenderer.ExtractReverseZFrustumPlanes(in spotProj.WorldToClip, planes);
                _ = VirtualShadowMapUnityLocalCasterRenderer.IntersectsLocalProjection(in spotProj, planes, testBounds);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
        }

        [Test]
        public void LocalOnlyVSM_RegistryAndLocalLightGrid_WorkWithoutDirectionalLight()
        {
            var lightData = new VividLightData();
            lightData.Reset();
            lightData.punctualLights = new[]
            {
                new VividLightData.PunctualLightData
                {
                    positionWS = new Vector3(0f, 4f, 4f),
                    range = 12f,
                    lightType = 1u, // Spot
                    directionWS = Vector3.down,
                    upWS = Vector3.forward,
                    shadowStrength = 1f,
                }
            };
            lightData.punctualLightShadowMeta = new[]
            {
                new VividLightData.PunctualLightShadowMeta
                {
                    lightEntityId = EntityId.FromULong(501ul),
                    spotAngle = 60f,
                    flags = VividLightRenderDataFlags.CastShadows,
                }
            };
            lightData.punctualLightCount = 1;

            lightData.areaLights = new[]
            {
                new VividLightData.AreaLightData
                {
                    positionWS = new Vector3(2f, 4f, 5f),
                    range = 10f,
                    forwardWS = Vector3.down,
                    rightWS = Vector3.right,
                    upWS = Vector3.forward,
                    width = 2f,
                    height = 1f,
                    lightType = 1u, // Rectangle
                }
            };
            lightData.areaLightShadowMeta = new[]
            {
                new VividLightData.AreaLightShadowMeta
                {
                    lightEntityId = EntityId.FromULong(502ul),
                    shadowStrength = 1f,
                    flags = VividLightRenderDataFlags.CastShadows,
                }
            };
            lightData.areaLightCount = 1;

            using var localGrid = new VirtualShadowMapLocalLightGrid();
            var registry = new VirtualShadowMapRegistry();

            int count = localGrid.CollectLocalLights(lightData, Vector3.zero, 60f, 1080, 1024, 0f, 64f, true);
            Assert.That(count, Is.EqualTo(2));

            registry.PrepareFrame(1ul, directionalLayout: null, localGrid.CollectedDescriptors, count);
            localGrid.PopulatePunctualVSMInfo(registry);
            registry.CommitRecordedFrame();

            Assert.That(registry.DirectionalCount, Is.EqualTo(0));
            Assert.That(registry.ProjectionCount, Is.EqualTo(7));
            Assert.That(localGrid.PunctualVSMInfoUpload[0].x, Is.GreaterThanOrEqualTo(0));
            Assert.That(localGrid.AreaVSMInfoUpload[0].x, Is.GreaterThanOrEqualTo(0));
            Assert.That(localGrid.PunctualVSMInfoUpload[0].x, Is.Not.EqualTo(localGrid.AreaVSMInfoUpload[0].x));
        }
    }
}
