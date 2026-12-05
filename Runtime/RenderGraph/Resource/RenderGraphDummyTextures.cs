using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Persistent, zero-per-frame-allocation 1x1 dummy RTHandles for unconnected optional
    /// inputs and inactive RenderGraph resource ports. Importing these avoids transient pool
    /// allocations and per-frame GraphicsHelper.Clear calls on unused fallback textures.
    /// </summary>
    internal static class RenderGraphDummyTextures
    {
        internal const int MaxBlack2DUavSlots = 6;

        private static RTHandle s_Black2D;
        private static RTHandle s_White2D;

        private static Texture2DArray s_Black2DArrayTexture;
        private static RTHandle s_Black2DArray;

        private static Texture3D s_Black3DTexture;
        private static RTHandle s_Black3D;

        private static readonly RenderTexture[] s_Black2DUavTextures = new RenderTexture[MaxBlack2DUavSlots];
        private static readonly RTHandle[] s_Black2DUavHandles = new RTHandle[MaxBlack2DUavSlots];
        private static readonly Color[] s_ClearPixel = { Color.clear };
        private static readonly string[] s_Black2DUavNames =
        {
            "VividDummyBlack2DUav0",
            "VividDummyBlack2DUav1",
            "VividDummyBlack2DUav2",
            "VividDummyBlack2DUav3",
            "VividDummyBlack2DUav4",
            "VividDummyBlack2DUav5",
        };

        internal static RTHandle Black2D => GetOrCreateExternalTextureHandle(ref s_Black2D, Texture2D.blackTexture);

        internal static RTHandle White2D => GetOrCreateExternalTextureHandle(ref s_White2D, Texture2D.whiteTexture);

        internal static RTHandle Black2DArray
        {
            get
            {
                if (s_Black2DArrayTexture == null)
                {
                    s_Black2DArrayTexture = new Texture2DArray(1, 1, 1, GraphicsFormat.R8G8B8A8_UNorm, TextureCreationFlags.None)
                    {
                        name = "VividDummyBlack2DArray",
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp,
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                    s_Black2DArrayTexture.SetPixels(s_ClearPixel, 0);
                    s_Black2DArrayTexture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                }

                return GetOrCreateExternalTextureHandle(ref s_Black2DArray, s_Black2DArrayTexture);
            }
        }

        internal static RTHandle Black3D
        {
            get
            {
                if (s_Black3DTexture == null)
                {
                    s_Black3DTexture = new Texture3D(1, 1, 1, GraphicsFormat.R32_SFloat, TextureCreationFlags.None)
                    {
                        name = "VividDummyBlack3D",
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp,
                        hideFlags = HideFlags.HideAndDontSave,
                    };
                    s_Black3DTexture.SetPixels(s_ClearPixel);
                    s_Black3DTexture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
                }

                return GetOrCreateExternalTextureHandle(ref s_Black3D, s_Black3DTexture);
            }
        }

        /// <summary>
        /// Returns a persistent 1x1 zero-initialized R8G8B8A8_UNorm RenderTexture RTHandle with
        /// random write enabled. Use distinct slot indices when binding multiple dummy UAV ports
        /// in the same pass to prevent resource aliasing.
        /// </summary>
        internal static RTHandle GetBlack2DUav(int slot)
        {
            int index = Mathf.Clamp(slot, 0, MaxBlack2DUavSlots - 1);
            RenderTexture rt = s_Black2DUavTextures[index];
            if (rt == null || !rt.IsCreated())
            {
                if (rt != null)
                {
                    rt.Release();
                    CoreUtils.Destroy(rt);
                }

                var desc = new RenderTextureDescriptor(1, 1, GraphicsFormat.R8G8B8A8_UNorm, 0)
                {
                    dimension = TextureDimension.Tex2D,
                    enableRandomWrite = true,
                    useMipMap = false,
                    autoGenerateMips = false,
                    msaaSamples = 1,
                };
                rt = new RenderTexture(desc)
                {
                    name = s_Black2DUavNames[index],
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                rt.Create();

                // Initialize once to zero so any accidental SRV read sees deterministic black.
                var previous = RenderTexture.active;
                RenderTexture.active = rt;
                GL.Clear(false, true, Color.clear);
                RenderTexture.active = previous;

                s_Black2DUavTextures[index] = rt;
            }

            RTHandle handle = s_Black2DUavHandles[index];
            if (handle == null || !ReferenceEquals(handle.rt, rt))
            {
                handle?.Release();
                handle = RTHandles.Alloc(rt);
                s_Black2DUavHandles[index] = handle;
            }

            return handle;
        }

        internal static void Dispose()
        {
            s_Black2D?.Release();
            s_Black2D = null;

            s_White2D?.Release();
            s_White2D = null;

            s_Black2DArray?.Release();
            s_Black2DArray = null;
            if (s_Black2DArrayTexture != null)
            {
                CoreUtils.Destroy(s_Black2DArrayTexture);
                s_Black2DArrayTexture = null;
            }

            s_Black3D?.Release();
            s_Black3D = null;
            if (s_Black3DTexture != null)
            {
                CoreUtils.Destroy(s_Black3DTexture);
                s_Black3DTexture = null;
            }

            for (int i = 0; i < MaxBlack2DUavSlots; i++)
            {
                s_Black2DUavHandles[i]?.Release();
                s_Black2DUavHandles[i] = null;

                if (s_Black2DUavTextures[i] != null)
                {
                    s_Black2DUavTextures[i].Release();
                    CoreUtils.Destroy(s_Black2DUavTextures[i]);
                    s_Black2DUavTextures[i] = null;
                }
            }
        }

        private static RTHandle GetOrCreateExternalTextureHandle(ref RTHandle handle, Texture texture)
        {
            if (handle != null && ReferenceEquals(handle.externalTexture, texture))
                return handle;

            handle?.Release();
            handle = RTHandles.Alloc(texture);
            return handle;
        }
    }
}
