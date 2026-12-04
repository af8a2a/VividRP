using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime.SubSystem.Decal
{
    /// <summary>
    /// Zero-DLL GPU Texture2DArray pool for Clustered Decals (default texture backend in VirtualTexture mode).
    /// Maintains two mipmapped RenderTexture arrays:
    /// - ColorArray (R8G8B8A8_SRGB): BaseColor &amp; Emissive maps with hardware sRGB decode.
    /// - LinearArray (R8G8B8A8_UNorm): Normal maps (normalized into .wy = n.xy*0.5+0.5 across BC5/DXT5nm/RGB),
    ///   ORM maps, and legacy Metallic/Roughness maps.
    /// Uploads happen on the GPU only when a texture is first referenced or its updateCount changes (0 B steady GC).
    /// </summary>
    public sealed class VividDecalTextureArrayPool : IDisposable
    {
        public const int DefaultSliceResolution = 1024;
        public const int InitialSliceCapacity = 8;
        public const int MaxSliceCapacity = 128;

        private const int PassCopyColorOrLinear = 0;
        private const int PassCopyNormal = 1;

        private static readonly int CopySourceTexId = Shader.PropertyToID("_DecalCopySourceTex");

        private readonly struct SliceEntry
        {
            public readonly uint SliceIndex;
            public readonly uint LastUpdateCount;
            public readonly bool IsNormalMap;

            public SliceEntry(uint sliceIndex, uint lastUpdateCount, bool isNormalMap)
            {
                SliceIndex = sliceIndex;
                LastUpdateCount = lastUpdateCount;
                IsNormalMap = isNormalMap;
            }
        }

        private sealed class ArrayBucket : IDisposable
        {
            public readonly GraphicsFormat Format;
            public readonly int Resolution;
            public readonly Dictionary<EntityId, SliceEntry> Entries = new();
            public RenderTexture TextureArray;
            public int AllocatedSlices;
            public int Capacity;
            public bool MipsDirty;

            public ArrayBucket(GraphicsFormat format, int resolution)
            {
                Format = format;
                Resolution = resolution;
            }

            public void EnsureCapacity(int requiredSlices)
            {
                if (TextureArray != null && TextureArray.IsCreated() && Capacity >= requiredSlices)
                    return;

                int nextCapacity = Capacity > 0 ? Capacity : InitialSliceCapacity;
                while (nextCapacity < requiredSlices && nextCapacity < MaxSliceCapacity)
                    nextCapacity = Mathf.Min(nextCapacity * 2, MaxSliceCapacity);
                nextCapacity = Mathf.Clamp(Mathf.Max(nextCapacity, requiredSlices), InitialSliceCapacity, MaxSliceCapacity);

                var nextRt = CreateTextureArray(Resolution, nextCapacity, Format);
                if (TextureArray != null && TextureArray.IsCreated())
                {
                    int copySlices = Mathf.Min(AllocatedSlices, nextCapacity);
                    for (int s = 0; s < copySlices; ++s)
                    {
                        Graphics.CopyTexture(TextureArray, s, nextRt, s);
                    }
                    ReleaseRenderTexture(ref TextureArray);
                }

                TextureArray = nextRt;
                Capacity = nextCapacity;
            }

            public void Dispose()
            {
                ReleaseRenderTexture(ref TextureArray);
                Entries.Clear();
                AllocatedSlices = 0;
                Capacity = 0;
                MipsDirty = false;
            }
        }

        private readonly ArrayBucket m_ColorBucket;
        private readonly ArrayBucket m_LinearBucket;
        private RenderTexture m_DummyColorArray;
        private RenderTexture m_DummyLinearArray;
        private Material m_CopyMaterial;
        private CommandBuffer m_UploadCmd;
        private bool m_Disposed;

        public VividDecalTextureArrayPool(int sliceResolution = DefaultSliceResolution)
        {
            int res = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(sliceResolution, 64)), 64, 2048);
            m_ColorBucket = new ArrayBucket(GraphicsFormat.R8G8B8A8_SRGB, res);
            m_LinearBucket = new ArrayBucket(GraphicsFormat.R8G8B8A8_UNorm, res);
        }

        public RenderTexture ColorTextureArray
        {
            get
            {
                EnsureDummyArrays();
                return m_ColorBucket.TextureArray != null && m_ColorBucket.TextureArray.IsCreated()
                    ? m_ColorBucket.TextureArray
                    : m_DummyColorArray;
            }
        }

        public RenderTexture LinearTextureArray
        {
            get
            {
                EnsureDummyArrays();
                return m_LinearBucket.TextureArray != null && m_LinearBucket.TextureArray.IsCreated()
                    ? m_LinearBucket.TextureArray
                    : m_DummyLinearArray;
            }
        }

        public int ColorSliceCount => m_ColorBucket.AllocatedSlices;
        public int LinearSliceCount => m_LinearBucket.AllocatedSlices;

        public uint GetOrRegisterColorTexture(Texture2D texture)
        {
            return GetOrRegisterTexture(m_ColorBucket, texture, isNormalMap: false);
        }

        public uint GetOrRegisterLinearTexture(Texture2D texture, bool isNormalMap)
        {
            return GetOrRegisterTexture(m_LinearBucket, texture, isNormalMap);
        }

        /// <summary>
        /// Regenerates mipmaps once for any bucket that received new or updated texture slices.
        /// Zero work on steady frames.
        /// </summary>
        public void FlushPendingMipGeneration()
        {
            if (m_Disposed)
                return;

            if (m_ColorBucket.MipsDirty && m_ColorBucket.TextureArray != null && m_ColorBucket.TextureArray.IsCreated())
            {
                m_ColorBucket.TextureArray.GenerateMips();
                m_ColorBucket.MipsDirty = false;
            }

            if (m_LinearBucket.MipsDirty && m_LinearBucket.TextureArray != null && m_LinearBucket.TextureArray.IsCreated())
            {
                m_LinearBucket.TextureArray.GenerateMips();
                m_LinearBucket.MipsDirty = false;
            }
        }

        public void Dispose()
        {
            if (m_Disposed)
                return;

            m_ColorBucket.Dispose();
            m_LinearBucket.Dispose();
            ReleaseRenderTexture(ref m_DummyColorArray);
            ReleaseRenderTexture(ref m_DummyLinearArray);

            if (m_CopyMaterial != null)
            {
                CoreUtils.Destroy(m_CopyMaterial);
                m_CopyMaterial = null;
            }

            if (m_UploadCmd != null)
            {
                m_UploadCmd.Dispose();
                m_UploadCmd = null;
            }

            m_Disposed = true;
        }

        private uint GetOrRegisterTexture(ArrayBucket bucket, Texture2D texture, bool isNormalMap)
        {
            if (m_Disposed || texture == null)
                return VividDecalMaterialGpuData.InvalidTextureIndex;

            EntityId id = texture.GetEntityId();
            uint updateCount = texture.updateCount;

            if (bucket.Entries.TryGetValue(id, out SliceEntry existing))
            {
                if (existing.LastUpdateCount == updateCount && existing.IsNormalMap == isNormalMap)
                    return existing.SliceIndex;

                UploadSliceToGpu(bucket, texture, existing.SliceIndex, isNormalMap);
                bucket.Entries[id] = new SliceEntry(existing.SliceIndex, updateCount, isNormalMap);
                return existing.SliceIndex;
            }

            if (bucket.AllocatedSlices >= MaxSliceCapacity)
            {
                return VividDecalMaterialGpuData.InvalidTextureIndex;
            }

            uint newSlice = (uint)bucket.AllocatedSlices;
            bucket.EnsureCapacity(bucket.AllocatedSlices + 1);
            bucket.AllocatedSlices++;

            UploadSliceToGpu(bucket, texture, newSlice, isNormalMap);
            bucket.Entries[id] = new SliceEntry(newSlice, updateCount, isNormalMap);
            return newSlice;
        }

        private void UploadSliceToGpu(ArrayBucket bucket, Texture2D source, uint sliceIndex, bool isNormalMap)
        {
            if (bucket.TextureArray == null || !bucket.TextureArray.IsCreated() || source == null)
                return;

            Material copyMat = GetOrCreateCopyMaterial();
            if (copyMat == null)
                return;

            m_UploadCmd ??= new CommandBuffer { name = "VividDecalTextureArrayUpload" };
            m_UploadCmd.Clear();

            RenderTexture prevActive = RenderTexture.active;
            m_UploadCmd.SetGlobalTexture(CopySourceTexId, source);
            m_UploadCmd.SetRenderTarget(bucket.TextureArray, 0, CubemapFace.Unknown, (int)sliceIndex);
            m_UploadCmd.SetViewport(new Rect(0.0f, 0.0f, bucket.Resolution, bucket.Resolution));
            m_UploadCmd.DrawProcedural(
                Matrix4x4.identity,
                copyMat,
                isNormalMap ? PassCopyNormal : PassCopyColorOrLinear,
                MeshTopology.Triangles,
                3,
                1);

            Graphics.ExecuteCommandBuffer(m_UploadCmd);
            RenderTexture.active = prevActive;
            bucket.MipsDirty = true;
        }

        private Material GetOrCreateCopyMaterial()
        {
            if (m_CopyMaterial != null)
                return m_CopyMaterial;

            Shader shader = PipelineResourceManager.Get<VividRPCoreResources>()?.DecalTextureArrayCopyShader;
            if (shader == null)
                shader = Shader.Find("Hidden/VividRP/DecalTextureArrayCopy");

            if (shader == null)
                return null;

            m_CopyMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return m_CopyMaterial;
        }

        private void EnsureDummyArrays()
        {
            if (m_DummyColorArray == null || !m_DummyColorArray.IsCreated())
            {
                m_DummyColorArray = CreateTextureArray(4, 1, GraphicsFormat.R8G8B8A8_SRGB);
                ClearDummySlice(m_DummyColorArray, Color.white);
            }

            if (m_DummyLinearArray == null || !m_DummyLinearArray.IsCreated())
            {
                m_DummyLinearArray = CreateTextureArray(4, 1, GraphicsFormat.R8G8B8A8_UNorm);
                ClearDummySlice(m_DummyLinearArray, new Color(0.5f, 0.5f, 1.0f, 0.5f));
            }
        }

        private void ClearDummySlice(RenderTexture rt, Color clearColor)
        {
            if (rt == null || !rt.IsCreated())
                return;

            m_UploadCmd ??= new CommandBuffer { name = "VividDecalTextureArrayUpload" };
            m_UploadCmd.Clear();
            RenderTexture prevActive = RenderTexture.active;
            m_UploadCmd.SetRenderTarget(rt, 0, CubemapFace.Unknown, 0);
            m_UploadCmd.ClearRenderTarget(false, true, clearColor);
            Graphics.ExecuteCommandBuffer(m_UploadCmd);
            RenderTexture.active = prevActive;
            rt.GenerateMips();
        }

        private static RenderTexture CreateTextureArray(int resolution, int slices, GraphicsFormat format)
        {
            var desc = new RenderTextureDescriptor(resolution, resolution, format, 0)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = Mathf.Max(1, slices),
                useMipMap = true,
                autoGenerateMips = false,
                enableRandomWrite = false,
                msaaSamples = 1,
                mipCount = -1,
            };

            var rt = new RenderTexture(desc)
            {
                name = format == GraphicsFormat.R8G8B8A8_SRGB ? "VividDecalColorTextureArray" : "VividDecalLinearTextureArray",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 8,
                hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        private static void ReleaseRenderTexture(ref RenderTexture rt)
        {
            if (rt == null)
                return;

            if (ReferenceEquals(RenderTexture.active, rt))
                RenderTexture.active = null;

            rt.Release();
            CoreUtils.Destroy(rt);
            rt = null;
        }
    }
}
