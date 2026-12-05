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

        private struct SliceSlot
        {
            public Texture2D Texture;
            public uint LastUpdateCount;
            public int LastLoadedMipmapLevel;
            public bool IsNormalMap;
            public bool PendingUpload;
        }

        private sealed class ArrayBucket : IDisposable
        {
            public readonly GraphicsFormat Format;
            public readonly int Resolution;
            public readonly Dictionary<EntityId, uint> EntityToSlice = new();
            public readonly List<SliceSlot> Slots = new();
            public RenderTexture TextureArray;
            public int Capacity;
            public int PendingUploadCount;
            public bool MipsDirty;

            public int AllocatedSlices => Slots.Count;

            public ArrayBucket(GraphicsFormat format, int resolution)
            {
                Format = format;
                Resolution = resolution;
            }

            public void EnsureCapacity(int requiredSlices)
            {
                if (TextureArray != null && TextureArray.IsCreated() && Capacity >= requiredSlices)
                    return;

                bool hadValidBacking = TextureArray != null && TextureArray.IsCreated();
                int nextCapacity = Capacity > 0 ? Capacity : InitialSliceCapacity;
                while (nextCapacity < requiredSlices && nextCapacity < MaxSliceCapacity)
                    nextCapacity = Mathf.Min(nextCapacity * 2, MaxSliceCapacity);
                nextCapacity = Mathf.Clamp(Mathf.Max(nextCapacity, requiredSlices), InitialSliceCapacity, MaxSliceCapacity);

                var nextRt = CreateTextureArray(Resolution, nextCapacity, Format);
                if (hadValidBacking)
                {
                    int copySlices = Mathf.Min(AllocatedSlices, nextCapacity);
                    for (int s = 0; s < copySlices; ++s)
                    {
                        Graphics.CopyTexture(TextureArray, s, 0, nextRt, s, 0);
                    }
                    ReleaseRenderTexture(ref TextureArray);
                    if (copySlices > 0)
                        MipsDirty = true;
                }
                else
                {
                    if (TextureArray != null)
                        ReleaseRenderTexture(ref TextureArray);

                    // Backing GPU texture was lost/recreated (e.g. Editor cold boot, device reset,
                    // layout/DPI change). Mark all previously registered slices for re-upload.
                    for (int s = 0; s < Slots.Count; ++s)
                    {
                        SliceSlot slot = Slots[s];
                        if (!slot.PendingUpload && slot.Texture != null)
                        {
                            slot.PendingUpload = true;
                            Slots[s] = slot;
                            PendingUploadCount++;
                        }
                    }
                }

                TextureArray = nextRt;
                Capacity = nextCapacity;
            }

            public void Dispose()
            {
                ReleaseRenderTexture(ref TextureArray);
                EntityToSlice.Clear();
                Slots.Clear();
                Capacity = 0;
                PendingUploadCount = 0;
                MipsDirty = false;
            }
        }

        private readonly ArrayBucket m_ColorBucket;
        private readonly ArrayBucket m_LinearBucket;
        private RenderTexture m_DummyColorArray;
        private RenderTexture m_DummyLinearArray;
        private Material m_CopyMaterial;
        private MaterialPropertyBlock m_UploadPropertyBlock;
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
        /// Validates RenderTexture array backing (recovering automatically from GPU RT loss),
        /// uploads any pending or updated texture slices (retrying safely if Editor async shader
        /// compilation had not finished on startup), and regenerates mipmaps once per dirty bucket.
        /// Zero managed allocation on steady-state frames.
        /// </summary>
        public void SyncAndFlushUploads()
        {
            if (m_Disposed)
                return;

            SyncBucketUploads(m_ColorBucket);
            SyncBucketUploads(m_LinearBucket);
        }

        /// <summary>
        /// Regenerates mipmaps once for any bucket that received new or updated texture slices.
        /// Zero work on steady frames.
        /// </summary>
        public void FlushPendingMipGeneration()
        {
            SyncAndFlushUploads();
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

            m_UploadPropertyBlock = null;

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
            int loadedMip = texture.loadedMipmapLevel;

            if (bucket.EntityToSlice.TryGetValue(id, out uint existingSlice))
            {
                int idx = (int)existingSlice;
                SliceSlot slot = bucket.Slots[idx];
                bool needsUpload = slot.PendingUpload
                    || !ReferenceEquals(slot.Texture, texture)
                    || slot.LastUpdateCount != updateCount
                    || slot.LastLoadedMipmapLevel != loadedMip
                    || slot.IsNormalMap != isNormalMap;

                if (needsUpload)
                {
                    if (!slot.PendingUpload)
                        bucket.PendingUploadCount++;

                    slot.Texture = texture;
                    slot.IsNormalMap = isNormalMap;
                    slot.PendingUpload = true;
                    bucket.Slots[idx] = slot;
                }

                return existingSlice;
            }

            if (bucket.AllocatedSlices >= MaxSliceCapacity)
            {
                return VividDecalMaterialGpuData.InvalidTextureIndex;
            }

            uint newSlice = (uint)bucket.AllocatedSlices;
            bucket.EnsureCapacity(bucket.AllocatedSlices + 1);
            bucket.Slots.Add(new SliceSlot
            {
                Texture = texture,
                LastUpdateCount = updateCount,
                LastLoadedMipmapLevel = loadedMip,
                IsNormalMap = isNormalMap,
                PendingUpload = true,
            });
            bucket.PendingUploadCount++;
            bucket.EntityToSlice[id] = newSlice;
            return newSlice;
        }

        private void SyncBucketUploads(ArrayBucket bucket)
        {
            int count = bucket.AllocatedSlices;
            if (count == 0)
                return;

            // Recover automatically if Unity released the backing RenderTexture (cold startup,
            // graphics device reset, DPI/layout change, UnloadUnusedAssets).
            if (bucket.TextureArray == null || !bucket.TextureArray.IsCreated())
            {
                bucket.EnsureCapacity(count);
            }

            // Detect source texture reimports or mip-streaming upgrades without requiring material version bumps.
            for (int i = 0; i < count; ++i)
            {
                SliceSlot slot = bucket.Slots[i];
                Texture2D tex = slot.Texture;
                if (tex == null)
                    continue;

                if (!slot.PendingUpload
                    && (tex.updateCount != slot.LastUpdateCount || tex.loadedMipmapLevel != slot.LastLoadedMipmapLevel))
                {
                    slot.PendingUpload = true;
                    bucket.Slots[i] = slot;
                    bucket.PendingUploadCount++;
                }
            }

            if (bucket.PendingUploadCount > 0)
            {
                for (int i = 0; i < count; ++i)
                {
                    SliceSlot slot = bucket.Slots[i];
                    if (!slot.PendingUpload)
                        continue;

                    Texture2D tex = slot.Texture;
                    if (tex == null)
                    {
                        slot.PendingUpload = false;
                        bucket.Slots[i] = slot;
                        bucket.PendingUploadCount = Mathf.Max(0, bucket.PendingUploadCount - 1);
                        continue;
                    }

                    if (UploadSliceToGpu(bucket, tex, (uint)i, slot.IsNormalMap))
                    {
                        slot.LastUpdateCount = tex.updateCount;
                        slot.LastLoadedMipmapLevel = tex.loadedMipmapLevel;
                        slot.PendingUpload = false;
                        bucket.Slots[i] = slot;
                        bucket.PendingUploadCount = Mathf.Max(0, bucket.PendingUploadCount - 1);
                    }
                }
            }

            if (bucket.MipsDirty && bucket.TextureArray != null && bucket.TextureArray.IsCreated())
            {
                bucket.TextureArray.GenerateMips();
                bucket.MipsDirty = false;
            }
        }

        private bool UploadSliceToGpu(ArrayBucket bucket, Texture2D source, uint sliceIndex, bool isNormalMap)
        {
            if (bucket.TextureArray == null || !bucket.TextureArray.IsCreated() || source == null)
                return false;

            Material copyMat = GetOrCreateCopyMaterial();
            if (copyMat == null)
                return false;

            int passIndex = isNormalMap ? PassCopyNormal : PassCopyColorOrLinear;

#if UNITY_EDITOR
            // On cold Editor startup, EditorSettings.asyncShaderCompilation can cause DrawProcedural
            // to skip or render an empty dummy pass into our persistent RenderTexture array.
            // Force synchronous compilation of this tiny hidden copy shader and verify readiness
            // before marking the slice as uploaded.
            bool prevAsyncCompilation = UnityEditor.ShaderUtil.allowAsyncCompilation;
            UnityEditor.ShaderUtil.allowAsyncCompilation = false;
            try
            {
                if (!UnityEditor.ShaderUtil.IsPassCompiled(copyMat, passIndex))
                    UnityEditor.ShaderUtil.CompilePass(copyMat, passIndex);

                if (!UnityEditor.ShaderUtil.IsPassCompiled(copyMat, passIndex))
                    return false;

                ExecuteSliceBlit(bucket, source, sliceIndex, copyMat, passIndex);
            }
            finally
            {
                UnityEditor.ShaderUtil.allowAsyncCompilation = prevAsyncCompilation;
            }
#else
            ExecuteSliceBlit(bucket, source, sliceIndex, copyMat, passIndex);
#endif

            bucket.MipsDirty = true;
            return true;
        }

        private void ExecuteSliceBlit(ArrayBucket bucket, Texture2D source, uint sliceIndex, Material copyMat, int passIndex)
        {
            m_UploadCmd ??= new CommandBuffer { name = "VividDecalTextureArrayUpload" };
            m_UploadPropertyBlock ??= new MaterialPropertyBlock();
            m_UploadCmd.Clear();
            m_UploadPropertyBlock.Clear();
            m_UploadPropertyBlock.SetTexture(CopySourceTexId, source);

            RenderTexture prevActive = RenderTexture.active;
            m_UploadCmd.SetRenderTarget(bucket.TextureArray, 0, CubemapFace.Unknown, (int)sliceIndex);
            m_UploadCmd.SetViewport(new Rect(0.0f, 0.0f, bucket.Resolution, bucket.Resolution));
            m_UploadCmd.DrawProcedural(
                Matrix4x4.identity,
                copyMat,
                passIndex,
                MeshTopology.Triangles,
                3,
                1,
                m_UploadPropertyBlock);

            Graphics.ExecuteCommandBuffer(m_UploadCmd);
            RenderTexture.active = prevActive;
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
