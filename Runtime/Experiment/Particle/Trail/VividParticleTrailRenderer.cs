using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.Particle.Trail
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct VividParticleTrailVertex
    {
        public float3 Position;
        public float3 Normal;
        public float4 Color;
        public float2 UV;
    }

    internal unsafe struct VividParticleTrailRenderSource
    {
        public int SystemId;
        public int ConfigSlot;
        public int ActiveCount;
        public int SimulationSpace;
        public float SizeScale;
        public float4 RendererColor;
        public float4x4 LocalToWorld;
        public float3 EmitterPositionWS;

        [NativeDisableUnsafePtrRestriction]
        public float3* Positions;
        [NativeDisableUnsafePtrRestriction]
        public float* StartLifetimes;
        [NativeDisableUnsafePtrRestriction]
        public float* RemainingLifetimes;
        [NativeDisableUnsafePtrRestriction]
        public float4* Colors;
        [NativeDisableUnsafePtrRestriction]
        public float* Sizes;
        [NativeDisableUnsafePtrRestriction]
        public int* TrailHandleIndices;
        [NativeDisableUnsafePtrRestriction]
        public int* TrailHandleGenerations;
    }

    internal sealed class VividParticleTrailRenderer : IDisposable
    {
        private static readonly VertexAttributeDescriptor[] s_VertexAttributes =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Color, VertexAttributeFormat.Float32, 4),
            new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2),
        };

        private const MeshUpdateFlags k_DynamicMeshFlags =
            MeshUpdateFlags.DontValidateIndices
            | MeshUpdateFlags.DontNotifyMeshUsers
            | MeshUpdateFlags.DontRecalculateBounds;

        private sealed class TrailMeshSlot : IDisposable
        {
            public Mesh Mesh;
            public NativeList<VividParticleTrailVertex> Vertices;
            public NativeList<uint> Indices;
            public NativeArray<float3> BoundsMinMax;
            public NativeList<int> RibbonOrderScratch;
            public int LastVertexCount;
            public int LastIndexCount;
            public int LastRenderedFrame = -1;

            public TrailMeshSlot()
            {
                Mesh = new Mesh
                {
                    name = "Vivid Particle Trail Mesh",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                Mesh.MarkDynamic();
                Vertices = new NativeList<VividParticleTrailVertex>(256, Allocator.Persistent);
                Indices = new NativeList<uint>(384, Allocator.Persistent);
                BoundsMinMax = new NativeArray<float3>(2, Allocator.Persistent);
                RibbonOrderScratch = new NativeList<int>(128, Allocator.Persistent);
            }

            public void Dispose()
            {
                if (Mesh != null)
                {
                    if (Application.isPlaying)
                        UnityEngine.Object.Destroy(Mesh);
                    else
                        UnityEngine.Object.DestroyImmediate(Mesh);
                    Mesh = null;
                }

                if (Vertices.IsCreated)
                    Vertices.Dispose();
                if (Indices.IsCreated)
                    Indices.Dispose();
                if (BoundsMinMax.IsCreated)
                    BoundsMinMax.Dispose();
                if (RibbonOrderScratch.IsCreated)
                    RibbonOrderScratch.Dispose();
            }
        }

        private readonly Dictionary<int, TrailMeshSlot> m_Slots = new(16);
        private readonly List<int> m_StaleSlotIds = new(16);
        private Material m_DefaultTrailMaterial;
        private int m_RenderGeneration;
        private int m_LastRenderedMeshCount;
        private int m_LastRenderedVertexCount;
        private int m_LastRenderedTriangleCount;

        public int lastRenderedMeshCount => m_LastRenderedMeshCount;
        public int lastRenderedVertexCount => m_LastRenderedVertexCount;
        public int lastRenderedTriangleCount => m_LastRenderedTriangleCount;

        public void BeginCameraRender()
        {
            m_RenderGeneration = m_RenderGeneration == int.MaxValue ? 1 : m_RenderGeneration + 1;
            m_LastRenderedMeshCount = 0;
            m_LastRenderedVertexCount = 0;
            m_LastRenderedTriangleCount = 0;
        }

        public unsafe void RenderSystemTrails(
            Camera camera,
            in VividParticleTrailRenderSource source,
            NativeArray<VividParticleNativeRenderModuleConfig> configs,
            VividParticleTrailTableView tableView,
            Material materialOverride,
            int layer,
            uint renderingLayerMask,
            ShadowCastingMode shadowCastingMode,
            bool receiveShadows)
        {
            if (camera == null
                || source.ActiveCount <= 0
                || !configs.IsCreated
                || (uint)source.ConfigSlot >= (uint)configs.Length)
            {
                return;
            }

            Material material = materialOverride != null ? materialOverride : GetOrCreateDefaultTrailMaterial();
            if (material == null)
                return;

            TrailMeshSlot slot = GetOrCreateSlot(source.SystemId);
            slot.LastRenderedFrame = m_RenderGeneration;
            slot.Vertices.Clear();
            slot.Indices.Clear();
            slot.BoundsMinMax[0] = new float3(float.MaxValue);
            slot.BoundsMinMax[1] = new float3(float.MinValue);

            float3 cameraPos = camera.transform.position;
            VividParticleNativeRenderModuleConfig config = configs[source.ConfigSlot];

            if (config.TrailsMode == (int)VividParticleTrailMode.Ribbon)
            {
                var ribbonJob = new VividParticleBuildRibbonTrailMeshJob
                {
                    Source = source,
                    Configs = configs,
                    CameraPositionWS = cameraPos,
                    RibbonOrderScratch = slot.RibbonOrderScratch,
                    Vertices = slot.Vertices,
                    Indices = slot.Indices,
                    BoundsMinMax = slot.BoundsMinMax,
                };
                ribbonJob.Run();
            }
            else if (tableView.IsCreated)
            {
                var perParticleJob = new VividParticleBuildPerParticleTrailMeshJob
                {
                    Source = source,
                    Configs = configs,
                    Table = tableView,
                    CameraPositionWS = cameraPos,
                    Vertices = slot.Vertices,
                    Indices = slot.Indices,
                    BoundsMinMax = slot.BoundsMinMax,
                };
                perParticleJob.Run();
            }

            int vertexCount = slot.Vertices.Length;
            int indexCount = slot.Indices.Length;
            slot.LastVertexCount = vertexCount;
            slot.LastIndexCount = indexCount;
            if (vertexCount < 4 || indexCount < 6)
                return;

            Mesh mesh = slot.Mesh;
            mesh.SetVertexBufferParams(vertexCount, s_VertexAttributes);
            mesh.SetVertexBufferData(slot.Vertices.AsArray(), 0, 0, vertexCount, 0, k_DynamicMeshFlags);
            mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt32);
            mesh.SetIndexBufferData(slot.Indices.AsArray(), 0, 0, indexCount, k_DynamicMeshFlags);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount, MeshTopology.Triangles), k_DynamicMeshFlags);

            float3 minBounds = slot.BoundsMinMax[0];
            float3 maxBounds = slot.BoundsMinMax[1];
            float3 center = (minBounds + maxBounds) * 0.5f;
            float3 size = math.max(maxBounds - minBounds, new float3(0.01f));
            mesh.bounds = new Bounds(new Vector3(center.x, center.y, center.z), new Vector3(size.x, size.y, size.z));

            var renderParams = new RenderParams(material)
            {
                camera = camera,
                layer = math.clamp(layer, 0, 31),
                renderingLayerMask = renderingLayerMask,
                shadowCastingMode = shadowCastingMode,
                receiveShadows = receiveShadows,
                worldBounds = mesh.bounds,
            };
            Graphics.RenderMesh(in renderParams, mesh, 0, Matrix4x4.identity);

            m_LastRenderedMeshCount++;
            m_LastRenderedVertexCount += vertexCount;
            m_LastRenderedTriangleCount += indexCount / 3;
        }

        public void PruneUnusedSlots()
        {
            if (m_Slots.Count == 0)
                return;

            m_StaleSlotIds.Clear();
            foreach (KeyValuePair<int, TrailMeshSlot> pair in m_Slots)
            {
                if (pair.Value.LastRenderedFrame != m_RenderGeneration)
                    m_StaleSlotIds.Add(pair.Key);
            }

            for (int i = 0; i < m_StaleSlotIds.Count; i++)
            {
                int id = m_StaleSlotIds[i];
                if (m_Slots.TryGetValue(id, out TrailMeshSlot slot))
                {
                    slot.Dispose();
                    m_Slots.Remove(id);
                }
            }
            m_StaleSlotIds.Clear();
        }

        public void Clear()
        {
            foreach (KeyValuePair<int, TrailMeshSlot> pair in m_Slots)
                pair.Value.Dispose();
            m_Slots.Clear();
            m_StaleSlotIds.Clear();
            m_LastRenderedMeshCount = 0;
            m_LastRenderedVertexCount = 0;
            m_LastRenderedTriangleCount = 0;
        }

        public void Dispose()
        {
            Clear();
            if (m_DefaultTrailMaterial != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(m_DefaultTrailMaterial);
                else
                    UnityEngine.Object.DestroyImmediate(m_DefaultTrailMaterial);
                m_DefaultTrailMaterial = null;
            }
        }

        private TrailMeshSlot GetOrCreateSlot(int systemId)
        {
            if (!m_Slots.TryGetValue(systemId, out TrailMeshSlot slot))
            {
                slot = new TrailMeshSlot();
                m_Slots.Add(systemId, slot);
            }

            return slot;
        }

        private Material GetOrCreateDefaultTrailMaterial()
        {
            if (m_DefaultTrailMaterial != null)
                return m_DefaultTrailMaterial;

            Shader shader = VividParticleResources.ResolveParticleTrailUnlitShader();
            if (shader == null)
                return null;

            m_DefaultTrailMaterial = new Material(shader)
            {
                name = "Vivid Particle Default Trail Material",
                hideFlags = HideFlags.HideAndDontSave,
            };
            m_DefaultTrailMaterial.SetFloat("_SurfaceType", 1.0f);
            m_DefaultTrailMaterial.SetFloat("_BlendMode", 0.0f);
            m_DefaultTrailMaterial.SetFloat("_CullMode", (float)CullMode.Off);
            m_DefaultTrailMaterial.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m_DefaultTrailMaterial.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m_DefaultTrailMaterial.SetFloat("_AlphaSrcBlend", (float)BlendMode.One);
            m_DefaultTrailMaterial.SetFloat("_AlphaDstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m_DefaultTrailMaterial.SetFloat("_ZWrite", 0.0f);
            m_DefaultTrailMaterial.SetOverrideTag("RenderType", "Transparent");
            m_DefaultTrailMaterial.renderQueue = (int)RenderQueue.Transparent;
            return m_DefaultTrailMaterial;
        }

        internal static unsafe float SampleScalarLut(float* lut, float t)
        {
            float scaled = math.saturate(t) * (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
            int low = (int)math.floor(scaled);
            int high = math.min(VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1, low + 1);
            return math.lerp(lut[low], lut[high], scaled - low);
        }

        internal static unsafe float4 SampleColorLut(float* lut, float t)
        {
            float scaled = math.saturate(t) * (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
            int low = (int)math.floor(scaled);
            int high = math.min(VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1, low + 1);
            float frac = scaled - low;
            int lowOffset = low * 4;
            int highOffset = high * 4;
            float4 c0 = new(lut[lowOffset], lut[lowOffset + 1], lut[lowOffset + 2], lut[lowOffset + 3]);
            float4 c1 = new(lut[highOffset], lut[highOffset + 1], lut[highOffset + 2], lut[highOffset + 3]);
            return math.lerp(c0, c1, frac);
        }

        internal static float ComputeTrailU(
            int textureMode,
            int pointOrdinal,
            int pointCount,
            float lengthFromTail,
            float totalLength,
            float scaleX)
        {
            float u = textureMode switch
            {
                (int)VividParticleTrailTextureMode.Tile => lengthFromTail,
                (int)VividParticleTrailTextureMode.DistributePerSegment => pointCount > 1
                    ? pointOrdinal / (float)(pointCount - 1)
                    : 0.0f,
                (int)VividParticleTrailTextureMode.RepeatPerSegment => pointOrdinal,
                _ => totalLength > 1e-5f
                    ? lengthFromTail / totalLength
                    : (pointCount > 1 ? pointOrdinal / (float)(pointCount - 1) : 0.0f),
            };
            return u * scaleX;
        }
    }

    [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
    internal unsafe struct VividParticleBuildPerParticleTrailMeshJob : IJob
    {
        public VividParticleTrailRenderSource Source;
        [ReadOnly]
        public NativeArray<VividParticleNativeRenderModuleConfig> Configs;
        [ReadOnly]
        public VividParticleTrailTableView Table;
        public float3 CameraPositionWS;
        public NativeList<VividParticleTrailVertex> Vertices;
        public NativeList<uint> Indices;
        public NativeArray<float3> BoundsMinMax;

        public void Execute()
        {
            if (Source.ActiveCount <= 0
                || Source.TrailHandleIndices == null
                || Source.TrailHandleGenerations == null)
            {
                return;
            }

            VividParticleNativeRenderModuleConfig config = Configs[Source.ConfigSlot];
            float* widthLut = config.TrailsWidthLut;
            float* colorOverLifetimeLut = config.TrailsColorOverLifetimeLut;
            float* colorOverTrailLut = config.TrailsColorOverTrailLut;

            float3 boundsMin = BoundsMinMax[0];
            float3 boundsMax = BoundsMinMax[1];
            bool transformLocalToWorld = config.TrailsWorldSpace == 0;
            float2 uvScale = config.TrailsTextureScale;

            for (int particleIndex = 0; particleIndex < Source.ActiveCount; particleIndex++)
            {
                VividParticleTrailHandle handle = new(
                    Source.TrailHandleIndices[particleIndex],
                    Source.TrailHandleGenerations[particleIndex]);
                if (!Table.IsValid(handle))
                    continue;

                VividParticleTrailTileHeader header = Table.Headers[handle.Index];
                int pointCount = header.PointCount;
                if (pointCount < 2)
                    continue;

                float startLifetime = math.max(0.0001f, Source.StartLifetimes[particleIndex]);
                float remainingLifetime = math.clamp(Source.RemainingLifetimes[particleIndex], 0.0f, startLifetime);
                float normalizedLifetime = math.saturate(1.0f - remainingLifetime / startLifetime);

                float4 baseColor = Source.RendererColor;
                if (config.TrailsInheritParticleColor != 0 && Source.Colors != null)
                    baseColor *= Source.Colors[particleIndex];
                baseColor *= VividParticleTrailRenderer.SampleColorLut(colorOverLifetimeLut, normalizedLifetime);

                float baseWidth = config.TrailsSizeAffectsWidth != 0 && Source.Sizes != null
                    ? math.max(0.0001f, Source.Sizes[particleIndex] * Source.SizeScale)
                    : 1.0f;

                int baseVertex = Vertices.Length;
                float totalLength = math.max(header.TotalLength, 0.0f);

                for (int ordinal = 0; ordinal < pointCount; ordinal++)
                {
                    if (!Table.TryGetControlPoint(handle, ordinal, out float3 pos, out _, out float lengthFromTail))
                        continue;

                    float3 posWS = transformLocalToWorld ? math.transform(Source.LocalToWorld, pos) : pos;

                    int prevOrdinal = math.max(0, ordinal - 1);
                    int nextOrdinal = math.min(pointCount - 1, ordinal + 1);
                    Table.TryGetControlPoint(handle, prevOrdinal, out float3 prevPos, out _, out _);
                    Table.TryGetControlPoint(handle, nextOrdinal, out float3 nextPos, out _, out _);
                    if (transformLocalToWorld)
                    {
                        prevPos = math.transform(Source.LocalToWorld, prevPos);
                        nextPos = math.transform(Source.LocalToWorld, nextPos);
                    }

                    float3 tangent = math.normalizesafe(nextPos - prevPos, new float3(0.0f, 1.0f, 0.0f));
                    float3 toCam = math.normalizesafe(CameraPositionWS - posWS, new float3(0.0f, 0.0f, -1.0f));
                    float3 side = math.normalizesafe(math.cross(tangent, toCam), new float3(1.0f, 0.0f, 0.0f));
                    float3 normal = math.normalizesafe(math.cross(side, tangent), toCam);

                    // Head is ordinal == pointCount - 1 (t = 0 at head, 1 at tail to match Unity ParticleSystem trails)
                    float trailT = pointCount > 1 ? 1.0f - (ordinal / (float)(pointCount - 1)) : 0.0f;
                    float width = math.max(0.0001f, baseWidth * VividParticleTrailRenderer.SampleScalarLut(widthLut, trailT));
                    float halfWidth = width * 0.5f;
                    float4 vertexColor = baseColor * VividParticleTrailRenderer.SampleColorLut(colorOverTrailLut, trailT);
                    float u = VividParticleTrailRenderer.ComputeTrailU(
                        config.TrailsTextureMode,
                        ordinal,
                        pointCount,
                        lengthFromTail,
                        totalLength,
                        uvScale.x);

                    float3 leftPos = posWS - side * halfWidth;
                    float3 rightPos = posWS + side * halfWidth;

                    Vertices.Add(new VividParticleTrailVertex
                    {
                        Position = leftPos,
                        Normal = normal,
                        Color = vertexColor,
                        UV = new float2(u, 0.0f),
                    });
                    Vertices.Add(new VividParticleTrailVertex
                    {
                        Position = rightPos,
                        Normal = normal,
                        Color = vertexColor,
                        UV = new float2(u, uvScale.y),
                    });

                    boundsMin = math.min(boundsMin, math.min(leftPos, rightPos));
                    boundsMax = math.max(boundsMax, math.max(leftPos, rightPos));

                    if (ordinal > 0)
                    {
                        uint v0 = (uint)(baseVertex + (ordinal - 1) * 2);
                        uint v1 = v0 + 1u;
                        uint v2 = v0 + 2u;
                        uint v3 = v0 + 3u;
                        Indices.Add(v0);
                        Indices.Add(v2);
                        Indices.Add(v1);
                        Indices.Add(v1);
                        Indices.Add(v2);
                        Indices.Add(v3);
                    }
                }
            }

            BoundsMinMax[0] = boundsMin;
            BoundsMinMax[1] = boundsMax;
        }
    }

    [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
    internal unsafe struct VividParticleBuildRibbonTrailMeshJob : IJob
    {
        public VividParticleTrailRenderSource Source;
        [ReadOnly]
        public NativeArray<VividParticleNativeRenderModuleConfig> Configs;
        public float3 CameraPositionWS;
        public NativeList<int> RibbonOrderScratch;
        public NativeList<VividParticleTrailVertex> Vertices;
        public NativeList<uint> Indices;
        public NativeArray<float3> BoundsMinMax;

        public void Execute()
        {
            if (Source.ActiveCount <= 0 || Source.Positions == null)
                return;

            VividParticleNativeRenderModuleConfig config = Configs[Source.ConfigSlot];
            int ribbonCount = math.max(1, config.TrailsRibbonCount);
            bool attachToTransform = config.TrailsAttachRibbonsToTransform != 0;
            bool isLocalSim = Source.SimulationSpace == (int)VividParticleSystemSimulationSpace.Local;
            float* widthLut = config.TrailsWidthLut;
            float* colorOverLifetimeLut = config.TrailsColorOverLifetimeLut;
            float* colorOverTrailLut = config.TrailsColorOverTrailLut;
            float2 uvScale = config.TrailsTextureScale;

            float3 boundsMin = BoundsMinMax[0];
            float3 boundsMax = BoundsMinMax[1];

            for (int ribbon = 0; ribbon < ribbonCount; ribbon++)
            {
                RibbonOrderScratch.Clear();
                for (int p = ribbon; p < Source.ActiveCount; p += ribbonCount)
                    RibbonOrderScratch.Add(p);

                int particleCount = RibbonOrderScratch.Length;
                int totalPoints = particleCount + (attachToTransform ? 1 : 0);
                if (totalPoints < 2)
                    continue;

                // Sort particles in this ribbon from oldest (largest age) to youngest (smallest age)
                for (int i = 1; i < particleCount; i++)
                {
                    int key = RibbonOrderScratch[i];
                    float keyAge = GetAge(key);
                    int j = i - 1;
                    while (j >= 0 && GetAge(RibbonOrderScratch[j]) < keyAge)
                    {
                        RibbonOrderScratch[j + 1] = RibbonOrderScratch[j];
                        j--;
                    }
                    RibbonOrderScratch[j + 1] = key;
                }

                float totalLength = 0.0f;
                float3 prevPoint = GetRibbonPointWS(0, particleCount, attachToTransform, isLocalSim);
                for (int ordinal = 1; ordinal < totalPoints; ordinal++)
                {
                    float3 curPoint = GetRibbonPointWS(ordinal, particleCount, attachToTransform, isLocalSim);
                    totalLength += math.distance(prevPoint, curPoint);
                    prevPoint = curPoint;
                }

                int baseVertex = Vertices.Length;
                float accumulatedLength = 0.0f;
                prevPoint = GetRibbonPointWS(0, particleCount, attachToTransform, isLocalSim);

                for (int ordinal = 0; ordinal < totalPoints; ordinal++)
                {
                    float3 posWS = GetRibbonPointWS(ordinal, particleCount, attachToTransform, isLocalSim);
                    if (ordinal > 0)
                    {
                        accumulatedLength += math.distance(prevPoint, posWS);
                        prevPoint = posWS;
                    }

                    int prevOrdinal = math.max(0, ordinal - 1);
                    int nextOrdinal = math.min(totalPoints - 1, ordinal + 1);
                    float3 prevPos = GetRibbonPointWS(prevOrdinal, particleCount, attachToTransform, isLocalSim);
                    float3 nextPos = GetRibbonPointWS(nextOrdinal, particleCount, attachToTransform, isLocalSim);

                    float3 tangent = math.normalizesafe(nextPos - prevPos, new float3(0.0f, 1.0f, 0.0f));
                    float3 toCam = math.normalizesafe(CameraPositionWS - posWS, new float3(0.0f, 0.0f, -1.0f));
                    float3 side = math.normalizesafe(math.cross(tangent, toCam), new float3(1.0f, 0.0f, 0.0f));
                    float3 normal = math.normalizesafe(math.cross(side, tangent), toCam);

                    int sampleParticle = RibbonOrderScratch[math.min(ordinal, particleCount - 1)];
                    float startLifetime = math.max(0.0001f, Source.StartLifetimes[sampleParticle]);
                    float remainingLifetime = math.clamp(Source.RemainingLifetimes[sampleParticle], 0.0f, startLifetime);
                    float normalizedLifetime = math.saturate(1.0f - remainingLifetime / startLifetime);

                    float trailT = totalPoints > 1 ? 1.0f - (ordinal / (float)(totalPoints - 1)) : 0.0f;
                    float baseWidth = config.TrailsSizeAffectsWidth != 0 && Source.Sizes != null
                        ? math.max(0.0001f, Source.Sizes[sampleParticle] * Source.SizeScale)
                        : 1.0f;
                    float width = math.max(0.0001f, baseWidth * VividParticleTrailRenderer.SampleScalarLut(widthLut, trailT));
                    float halfWidth = width * 0.5f;

                    float4 vertexColor = Source.RendererColor;
                    if (config.TrailsInheritParticleColor != 0 && Source.Colors != null)
                        vertexColor *= Source.Colors[sampleParticle];
                    vertexColor *= VividParticleTrailRenderer.SampleColorLut(colorOverLifetimeLut, normalizedLifetime);
                    vertexColor *= VividParticleTrailRenderer.SampleColorLut(colorOverTrailLut, trailT);

                    float u = VividParticleTrailRenderer.ComputeTrailU(
                        config.TrailsTextureMode,
                        ordinal,
                        totalPoints,
                        accumulatedLength,
                        totalLength,
                        uvScale.x);

                    float3 leftPos = posWS - side * halfWidth;
                    float3 rightPos = posWS + side * halfWidth;

                    Vertices.Add(new VividParticleTrailVertex
                    {
                        Position = leftPos,
                        Normal = normal,
                        Color = vertexColor,
                        UV = new float2(u, 0.0f),
                    });
                    Vertices.Add(new VividParticleTrailVertex
                    {
                        Position = rightPos,
                        Normal = normal,
                        Color = vertexColor,
                        UV = new float2(u, uvScale.y),
                    });

                    boundsMin = math.min(boundsMin, math.min(leftPos, rightPos));
                    boundsMax = math.max(boundsMax, math.max(leftPos, rightPos));

                    if (ordinal > 0)
                    {
                        uint v0 = (uint)(baseVertex + (ordinal - 1) * 2);
                        uint v1 = v0 + 1u;
                        uint v2 = v0 + 2u;
                        uint v3 = v0 + 3u;
                        Indices.Add(v0);
                        Indices.Add(v2);
                        Indices.Add(v1);
                        Indices.Add(v1);
                        Indices.Add(v2);
                        Indices.Add(v3);
                    }
                }
            }

            BoundsMinMax[0] = boundsMin;
            BoundsMinMax[1] = boundsMax;
        }

        private float GetAge(int particleIndex)
        {
            return Source.StartLifetimes[particleIndex] - Source.RemainingLifetimes[particleIndex];
        }

        private float3 GetRibbonPointWS(int ordinal, int particleCount, bool attachToTransform, bool isLocalSim)
        {
            if (attachToTransform && ordinal == particleCount)
                return Source.EmitterPositionWS;

            int particleIndex = RibbonOrderScratch[math.clamp(ordinal, 0, particleCount - 1)];
            float3 pos = Source.Positions[particleIndex];
            return isLocalSim ? math.transform(Source.LocalToWorld, pos) : pos;
        }
    }
}
