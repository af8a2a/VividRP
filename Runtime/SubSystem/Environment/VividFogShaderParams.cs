using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Byte-for-byte mirror of <c>CBUFFER_START(VividFogCB)</c> in
    /// <c>Shaders/Core/Public/Environment/VividHeightFogCommon.hlsl</c>.
    /// 29 x float4 (464 B) + 3 x float4x4 (192 B) + 8 x float4 jitter offsets (128 B) = 784 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividFogConstantBuffer
    {
        public Vector4 _FogExponentialParams;
        public Vector4 _FogExponentialParams2;
        public Vector4 _FogExponentialParams3;
        public Vector4 _FogColorParameter;
        public Vector4 _FogSkyAtmosAmbientScale;
        public Vector4 _FogDirectionalInscatteringDir;
        public Vector4 _FogDirectionalInscatteringColor;
        public Vector4 _FogInscatteringTexParams;
        public Vector4 _FogCubemapRotAndFlags;
        public Vector4 _FogAtmosLight0OnGround;
        public Vector4 _FogAtmosLight1OnGround;
        public Vector4 _FogAtmosLight1Dir;

        public Vector4 _VolFogGridSize;
        public Vector4 _VolFogInvGridSize;
        public Vector4 _VolFogGridZParams;
        public Vector4 _VolFogStartAndFade;
        public Vector4 _VolFogAlbedoAndPhaseG;
        public Vector4 _VolFogEmissiveAndExtScale;
        public Vector4 _VolFogScreenToVolumeUV;
        public Vector4 _VolFogSkyLightParams;
        public Vector4 _VolFogHistoryParams;
        public Vector4 _VolFogShadowAndMisc;
        public Vector4 _VolFogViewportSize;

        public Vector4 _LfvTileParams;
        public Vector4 _LfvBehaviorParams;
        public Vector4 _LfvDirLightColor;
        public Vector4 _LfvDirLightDir;

        public Vector4 _FogCameraPositionWS;
        public Vector4 _FogCameraForwardWS;

        public Matrix4x4 _FogUnjitteredClipToRelWorld;
        public Matrix4x4 _FogUnjitteredRelWorldToClip;
        public Matrix4x4 _FogUnjitteredPrevRelWorldToClip;

        public Vector4 _VolFogJitterOffset0;
        public Vector4 _VolFogJitterOffset1;
        public Vector4 _VolFogJitterOffset2;
        public Vector4 _VolFogJitterOffset3;
        public Vector4 _VolFogJitterOffset4;
        public Vector4 _VolFogJitterOffset5;
        public Vector4 _VolFogJitterOffset6;
        public Vector4 _VolFogJitterOffset7;

        public static int Stride => Marshal.SizeOf<VividFogConstantBuffer>();
    }

    /// <summary>
    /// Low-frequency FluidSmoke volume injection descriptor for <c>VolumetricFog.compute</c> (<c>MaterialSetupCS</c>).
    /// 128 bytes (1 x float4x4 + 4 x float4), byte-for-byte mirror of <c>VividVolFogFluidSmokeData</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividVolFogFluidSmokeGpuData
    {
        public const int ExpectedStride = 128;

        public Matrix4x4 worldToLocal;
        // xyz = local half-extents (m), w = extinctionScale * volumetricFogInjectionScale
        public Vector4 localBoundsExtentAndExtScale;
        // rgb = linear smoke albedo, w = emissionTemperatureScale
        public Vector4 albedoAndTempScale;
        // rgb = linear emission color, w = emissionTemperatureThreshold
        public Vector4 emissionAndTempThreshold;
        public Vector4 reserved;

        public static int Stride => Marshal.SizeOf<VividVolFogFluidSmokeGpuData>();
    }

    /// <summary>
    /// Per-frame UE 5.7.4 HeightFog + VolumetricFog + LocalFogVolume state published into
    /// <see cref="ContextContainer"/> for dedicated RenderGraph passes and translucent/forward consumers.
    /// </summary>
    public sealed class VividFogFrameData : ContextItem
    {
        public bool isActive;
        public bool hasHeightFog;
        public bool hasVolumetricFog;
        public bool hasLocalFogVolumes;
        public bool lfvCulledThisFrame;
        public bool volumetricComputedThisFrame;
        public bool hasRenderedCompositeThisFrame;
        public int updatedFrameCount;

        public VividExponentialHeightFog heightFog;
        public int localFogVolumeCount;
        public Vector3Int volumetricGridSize;
        public Vector2Int lfvTileResolution;
        public VividFogConstantBuffer constantBuffer;

        internal RenderTexture integratedLightScatteringTex;
        internal RenderTexture lfvTileDataTex;
        internal GraphicsBuffer lfvInstancesBuffer;
        internal Cubemap inscatteringColorCubemap;

        public override void Reset()
        {
            isActive = false;
            hasHeightFog = false;
            hasVolumetricFog = false;
            hasLocalFogVolumes = false;
            lfvCulledThisFrame = false;
            volumetricComputedThisFrame = false;
            hasRenderedCompositeThisFrame = false;
            updatedFrameCount = -1;
            heightFog = null;
            localFogVolumeCount = 0;
            volumetricGridSize = Vector3Int.zero;
            lfvTileResolution = Vector2Int.zero;
            constantBuffer = default;
            integratedLightScatteringTex = null;
            lfvTileDataTex = null;
            lfvInstancesBuffer = null;
            inscatteringColorCubemap = null;
        }
    }
}
