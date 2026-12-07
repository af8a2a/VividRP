using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    public enum HairGroomAbsorptionMode
    {
        Color = 0,
        Melanin = 1,
        NormalizedMelanin = 2,
    }

    /// <summary>
    /// Unified shading parameters shared between realtime Strand Visibility Buffer
    /// (VividHairFurBSDF.hlsl) and Reference Path Tracing (VividRP/Material/Hair).
    /// </summary>
    [Serializable]
    public struct HairGroomShadingParameters
    {
        public HairGroomAbsorptionMode AbsorptionMode;
        public Color BaseColor;
        [Range(0.0f, 1.0f)] public float Melanin;
        [Range(0.0f, 1.0f)] public float MelaninRedness;
        [Range(0.05f, 1.0f)] public float LongitudinalRoughness;
        [Range(0.05f, 1.0f)] public float AzimuthalRoughness;
        [Range(1.2f, 2.0f)] public float Ior;
        [Range(0.0f, 10.0f)] public float CuticleAngleDegrees;
        [Range(0.0f, 1.0f)] public float MedullaWeight;
        [Range(0.1f, 1.0f)] public float MedullaRoughness;
        [Range(0.0f, 2.0f)] public float DualScatterGain;

        public static HairGroomShadingParameters CreateDefault()
        {
            return new HairGroomShadingParameters
            {
                AbsorptionMode = HairGroomAbsorptionMode.Melanin,
                BaseColor = new Color(0.28f, 0.16f, 0.08f, 1.0f),
                Melanin = 0.55f,
                MelaninRedness = 0.25f,
                LongitudinalRoughness = 0.28f,
                AzimuthalRoughness = 0.42f,
                Ior = 1.55f,
                CuticleAngleDegrees = 3.0f,
                MedullaWeight = 0.0f,
                MedullaRoughness = 0.65f,
                DualScatterGain = 1.0f,
            };
        }
    }

    /// <summary>
    /// Wind coupling parameters driving real-time GPU strand displacement from <see cref="VividWindSystem"/>.
    /// Scalp roots (<c>strandU == 0</c>) remain strictly pinned while tips bend and flutter along the 3D wind field.
    /// </summary>
    [Serializable]
    public struct HairGroomWindParameters
    {
        [Range(0.0f, 3.0f)] public float WindInfluence;
        [Range(0.0f, 0.5f)] public float MaxDisplacementMeters;
        [Range(0.2f, 4.0f)] public float Stiffness;
        [Range(0.0f, 0.1f)] public float FlutterAmplitude;
        [Range(0.5f, 16.0f)] public float FlutterFrequency;

        public static HairGroomWindParameters CreateDefault()
        {
            return new HairGroomWindParameters
            {
                WindInfluence = 1.0f,
                MaxDisplacementMeters = 0.15f,
                Stiffness = 1.0f,
                FlutterAmplitude = 0.015f,
                FlutterFrequency = 5.5f,
            };
        }
    }

    /// <summary>
    /// Zero-allocation snapshot of one active strand groom submitted to the render graph.
    /// </summary>
    public readonly struct HairGroomRenderEntry
    {
        public readonly HairGroomRenderer Renderer;
        public readonly HairGroomAsset Asset;
        public readonly Matrix4x4 LocalToWorld;
        public readonly Bounds WorldBounds;
        public readonly float RadiusScale;
        public readonly int ActiveStrandLimit;
        public readonly HairGroomShadingParameters Shading;
        public readonly HairGroomWindParameters Wind;

        public HairGroomRenderEntry(
            HairGroomRenderer renderer,
            HairGroomAsset asset,
            Matrix4x4 localToWorld,
            Bounds worldBounds,
            float radiusScale,
            int activeStrandLimit,
            in HairGroomShadingParameters shading)
            : this(renderer, asset, localToWorld, worldBounds, radiusScale, activeStrandLimit, shading, HairGroomWindParameters.CreateDefault())
        {
        }

        public HairGroomRenderEntry(
            HairGroomRenderer renderer,
            HairGroomAsset asset,
            Matrix4x4 localToWorld,
            Bounds worldBounds,
            float radiusScale,
            int activeStrandLimit,
            in HairGroomShadingParameters shading,
            in HairGroomWindParameters wind)
        {
            Renderer = renderer;
            Asset = asset;
            LocalToWorld = localToWorld;
            WorldBounds = worldBounds;
            RadiusScale = radiusScale;
            ActiveStrandLimit = activeStrandLimit;
            Shading = shading;
            Wind = wind;
        }
    }

    /// <summary>
    /// Global zero-allocation registry of active HairGroomRenderer instances.
    /// Consumed by Strand Hair RenderGraph passes without FindObjectsOfType or per-frame GC.
    /// </summary>
    public static class HairGroomSystem
    {
        private static readonly List<HairGroomRenderer> s_ActiveRenderers = new List<HairGroomRenderer>(16);

        public static int ActiveCount => s_ActiveRenderers.Count;

        public static void Register(HairGroomRenderer renderer)
        {
            if (renderer == null)
                return;

            for (int i = 0; i < s_ActiveRenderers.Count; i++)
            {
                if (ReferenceEquals(s_ActiveRenderers[i], renderer))
                    return;
            }

            s_ActiveRenderers.Add(renderer);
        }

        public static void Unregister(HairGroomRenderer renderer)
        {
            if (renderer == null)
                return;

            int count = s_ActiveRenderers.Count;
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(s_ActiveRenderers[i], renderer))
                {
                    int last = count - 1;
                    s_ActiveRenderers[i] = s_ActiveRenderers[last];
                    s_ActiveRenderers.RemoveAt(last);
                    return;
                }
            }
        }

        /// <summary>
        /// Populates caller-owned list with valid, renderable hair grooms.
        /// Allocates zero managed memory once destination capacity is warmed up.
        /// </summary>
        public static int CollectActiveEntries(
            List<HairGroomRenderEntry> destination,
            int layerMask = ~0)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            int count = s_ActiveRenderers.Count;
            for (int i = 0; i < count; i++)
            {
                var renderer = s_ActiveRenderers[i];
                if (renderer == null || !renderer.isActiveAndEnabled)
                    continue;

                var asset = renderer.GroomAsset;
                if (asset == null || !asset.HasBinaryData || asset.SegmentCount <= 0)
                    continue;

                int layerBit = 1 << renderer.gameObject.layer;
                if ((layerMask & layerBit) == 0)
                    continue;

                var localToWorld = renderer.transform.localToWorldMatrix;
                var worldBounds = TransformBounds(asset.Bounds, localToWorld);
                var wind = renderer.Wind;
                if (wind.WindInfluence > 1e-4f && VividWindSceneRegistry.HasAnyWind)
                {
                    float pad = Mathf.Max(0.0f, wind.MaxDisplacementMeters + wind.FlutterAmplitude);
                    if (pad > 1e-4f)
                        worldBounds.Expand(pad * 2.0f);
                }
                destination.Add(new HairGroomRenderEntry(
                    renderer,
                    asset,
                    localToWorld,
                    worldBounds,
                    renderer.RadiusScale,
                    renderer.ActiveStrandLimit,
                    renderer.Shading,
                    wind));
            }

            return destination.Count;
        }

        /// <summary>
        /// Dispatches zero-allocation GPU wind vertex updates for all active DXR DOTS hair proxies
        /// right before RenderGraph / <c>RTASBuildPass</c> executes.
        /// </summary>
        public static void RecordDotsProxyWindUpdates(CommandBuffer cmd, int frameIndex)
        {
            if (cmd == null)
                return;

            int count = s_ActiveRenderers.Count;
            for (int i = 0; i < count; i++)
            {
                var renderer = s_ActiveRenderers[i];
                if (renderer != null)
                    renderer.RecordWindDotsProxyUpdate(cmd, frameIndex);
            }
        }

        public static Bounds TransformBounds(Bounds localBounds, Matrix4x4 localToWorld)
        {
            Vector3 center = localToWorld.MultiplyPoint3x4(localBounds.center);
            Vector3 ext = localBounds.extents;
            Vector3 axisX = localToWorld.MultiplyVector(new Vector3(ext.x, 0.0f, 0.0f));
            Vector3 axisY = localToWorld.MultiplyVector(new Vector3(0.0f, ext.y, 0.0f));
            Vector3 axisZ = localToWorld.MultiplyVector(new Vector3(0.0f, 0.0f, ext.z));
            Vector3 worldExtents = new Vector3(
                Mathf.Abs(axisX.x) + Mathf.Abs(axisY.x) + Mathf.Abs(axisZ.x),
                Mathf.Abs(axisX.y) + Mathf.Abs(axisY.y) + Mathf.Abs(axisZ.y),
                Mathf.Abs(axisX.z) + Mathf.Abs(axisY.z) + Mathf.Abs(axisZ.z));
            return new Bounds(center, worldExtents * 2.0f);
        }
    }
}
