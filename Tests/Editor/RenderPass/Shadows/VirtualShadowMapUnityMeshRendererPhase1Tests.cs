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

        [Test]
        public void TileBinningProjection_MatchesRasterTransform_SubTexelAndZeroGC()
        {
            const int resolution = 16384;
            const int tileSize = 2048;
            const int tilesPerAxis = resolution / tileSize;

            Matrix4x4 view = Matrix4x4.LookAt(new Vector3(0f, 50f, 0f), Vector3.zero, Vector3.forward).inverse;
            view.m20 = -view.m20; view.m21 = -view.m21; view.m22 = -view.m22; view.m23 = -view.m23;
            Matrix4x4 ortho = Matrix4x4.Ortho(-100f, 100f, -100f, 100f, 1f, 200f);

            Vector3[] testCenters =
            {
                new Vector3(-80f, 0f, -70f),
                new Vector3(-30f, 0f, 45f),
                Vector3.zero,
                new Vector3(62f, 0f, -55f),
                new Vector3(88f, 0f, 82f),
            };
            Vector3 extents = new Vector3(0.5f, 0.5f, 0.5f);

            for (int flipMode = 0; flipMode < 2; flipMode++)
            {
                bool uvStartsAtTop = flipMode == 0;
                Matrix4x4 proj = ortho;
                // Explicit Reverse-Z [0, 1] with far=200 -> 0, near=1 -> 1.
                proj.m22 = 1f / (200f - 1f);
                proj.m23 = 200f / (200f - 1f);
                if (uvStartsAtTop)
                {
                    proj.m11 = -proj.m11;
                    proj.m13 = -proj.m13;
                }
                Matrix4x4 worldToClip = proj * view;

                for (int c = 0; c < testCenters.Length; c++)
                {
                    Vector3 pt = testCenters[c];
                    bool visible = VirtualShadowMapUnityLocalCasterRenderer.TryProjectOrthoBoundsToTileRect(
                        in worldToClip, pt, extents,
                        resolution, tileSize, tilesPerAxis, uvStartsAtTop,
                        pancakeClamp: true, reversedZ: true,
                        minTexelSize: VirtualShadowMapUnityLocalCasterRenderer.SubTexelCullThreshold,
                        out int tx0, out int tx1, out int ty0, out int ty1, out bool subTexel);
                    Assert.That(visible, Is.True);
                    Assert.That(subTexel, Is.False);

                    int matchedTiles = 0;
                    for (int ty = 0; ty < tilesPerAxis; ty++)
                    for (int tx = 0; tx < tilesPerAxis; tx++)
                    {
                        Matrix4x4 raster = VirtualShadowMapProjectionSet.RasterTransform(
                            resolution, tileSize, tx * tileSize, ty * tileSize, uvStartsAtTop);
                        Vector4 clip = (raster * worldToClip) * new Vector4(pt.x, pt.y, pt.z, 1f);
                        bool insideTile = clip.x >= -1f && clip.x <= 1f && clip.y >= -1f && clip.y <= 1f;
                        bool insideBinned = tx >= tx0 && tx <= tx1 && ty >= ty0 && ty <= ty1;
                        if (insideTile)
                        {
                            Assert.That(insideBinned, Is.True,
                                $"uvStartsAtTop={uvStartsAtTop}: point {pt} lands inside tile ({tx},{ty}) outside binned rect [{tx0}..{tx1}]x[{ty0}..{ty1}].");
                            matchedTiles++;
                        }
                    }
                    Assert.That(matchedTiles, Is.GreaterThanOrEqualTo(1));
                }

                // Directional pancake clamping preserves casters in front of near plane (z > 1 in Reverse-Z).
                Vector3 inFrontOfNear = new Vector3(0f, 60f, 0f);
                Assert.That(VirtualShadowMapUnityLocalCasterRenderer.TryProjectOrthoBoundsToTileRect(
                    in worldToClip, inFrontOfNear, extents,
                    resolution, tileSize, tilesPerAxis, uvStartsAtTop,
                    pancakeClamp: true, reversedZ: true,
                    minTexelSize: VirtualShadowMapUnityLocalCasterRenderer.SubTexelCullThreshold,
                    out _, out _, out _, out _, out _), Is.True);
                Assert.That(VirtualShadowMapUnityLocalCasterRenderer.TryProjectOrthoBoundsToTileRect(
                    in worldToClip, inFrontOfNear, extents,
                    resolution, tileSize, tilesPerAxis, uvStartsAtTop,
                    pancakeClamp: false, reversedZ: true,
                    minTexelSize: VirtualShadowMapUnityLocalCasterRenderer.SubTexelCullThreshold,
                    out _, out _, out _, out _, out _), Is.False);

                // Sub-texel casters (< 1 texel across both axes) are culled cleanly on coarse clipmaps.
                bool tinyVisible = VirtualShadowMapUnityLocalCasterRenderer.TryProjectOrthoBoundsToTileRect(
                    in worldToClip, Vector3.zero, new Vector3(0.004f, 0.004f, 0.004f),
                    resolution, tileSize, tilesPerAxis, uvStartsAtTop,
                    pancakeClamp: true, reversedZ: true,
                    minTexelSize: VirtualShadowMapUnityLocalCasterRenderer.SubTexelCullThreshold,
                    out _, out _, out _, out _, out bool culledSubTexel);
                Assert.That(tinyVisible, Is.False);
                Assert.That(culledSubTexel, Is.True);
            }

            // Perspective local VSM projection: normal AABB produces tight NDC rect; near-straddling box spans full map.
            Matrix4x4 perspView = Matrix4x4.LookAt(Vector3.zero, Vector3.forward, Vector3.up).inverse;
            perspView.m20 = -perspView.m20; perspView.m21 = -perspView.m21; perspView.m22 = -perspView.m22; perspView.m23 = -perspView.m23;
            Matrix4x4 perspProj = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(60f, 1f, 0.2f, 20f), true);
            Matrix4x4 perspWtc = perspProj * perspView;
            bool reversedZ = SystemInfo.usesReversedZBuffer;

            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.TryProjectPerspectiveBoundsToNdc(
                in perspWtc, new Vector3(0.5f, 0.5f, 6f), new Vector3(0.4f, 0.4f, 0.4f), reversedZ,
                out float minX, out float maxX, out float minY, out float maxY, out bool spansFull), Is.True);
            Assert.That(spansFull, Is.False);
            Assert.That(maxX - minX, Is.LessThan(1.0f));
            Assert.That(maxY - minY, Is.LessThan(1.0f));

            Assert.That(VirtualShadowMapUnityLocalCasterRenderer.TryProjectPerspectiveBoundsToNdc(
                in perspWtc, new Vector3(0f, 0f, 0.1f), new Vector3(1f, 1f, 1f), reversedZ,
                out _, out _, out _, out _, out bool nearSpansFull), Is.True);
            Assert.That(nearSpansFull, Is.True);

            // Steady-state 0B GC check for both tile-projection helpers.
            Matrix4x4 orthoWtc = ortho * view;
            for (int w = 0; w < 16; w++)
            {
                VirtualShadowMapUnityLocalCasterRenderer.TryProjectOrthoBoundsToTileRect(
                    in orthoWtc, Vector3.zero, extents, resolution, tileSize, tilesPerAxis, true, true, true, 1f,
                    out _, out _, out _, out _, out _);
                VirtualShadowMapUnityLocalCasterRenderer.TryProjectPerspectiveBoundsToNdc(
                    in perspWtc, new Vector3(0.5f, 0.5f, 6f), extents, reversedZ,
                    out _, out _, out _, out _, out _);
            }
            _ = GC.GetAllocatedBytesForCurrentThread();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 128; i++)
            {
                VirtualShadowMapUnityLocalCasterRenderer.TryProjectOrthoBoundsToTileRect(
                    in orthoWtc, Vector3.zero, extents, resolution, tileSize, tilesPerAxis, true, true, true, 1f,
                    out _, out _, out _, out _, out _);
                VirtualShadowMapUnityLocalCasterRenderer.TryProjectPerspectiveBoundsToNdc(
                    in perspWtc, new Vector3(0.5f, 0.5f, 6f), extents, reversedZ,
                    out _, out _, out _, out _, out _);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(allocated, Is.Zero);
        }
    }
}
