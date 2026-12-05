using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Byte-for-byte mirror of <c>CBUFFER_START(VividSkyAtmosphereCB)</c> in
    /// <c>Shaders/Core/Public/Environment/VividSkyAtmosphereCommon.hlsl</c>.
    /// 28 x float4 (448 B) + 2 x float4x4 (128 B) = 576 bytes.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividSkyAtmosphereConstantBuffer
    {
        public Vector4 _SkyAtmosRadiusAndMultiScat;
        public Vector4 _SkyAtmosGroundAlbedo;
        public Vector4 _SkyAtmosRayleighScattering;
        public Vector4 _SkyAtmosMieScattering;
        public Vector4 _SkyAtmosMieAbsorption;
        public Vector4 _SkyAtmosMieExtinction;
        public Vector4 _SkyAtmosAbsorptionExtinction;
        public Vector4 _SkyAtmosAbsorptionExtra;
        public Vector4 _SkyAtmosSkyLuminanceFactor;
        public Vector4 _SkyAtmosSkyAndAPLuminanceFactor;
        public Vector4 _SkyAtmosTransmittanceLutSize;
        public Vector4 _SkyAtmosMultiScatLutSize;
        public Vector4 _SkyAtmosSkyViewLutSize;
        public Vector4 _SkyAtmosAerialVolumeSize;
        public Vector4 _SkyAtmosAerialVolumeDepthParams;
        public Vector4 _SkyAtmosSampleCounts0;
        public Vector4 _SkyAtmosSampleCounts1;
        public Vector4 _SkyAtmosSampleCounts2;
        public Vector4 _SkyAtmosCameraOffsetAndFlags;
        public Vector4 _SkyAtmosPlanetCenterRelCamAndViewHeight;
        public Vector4 _SkyAtmosLight0DirAndCosHalfApex;
        public Vector4 _SkyAtmosLight0OuterSpaceIllum;
        public Vector4 _SkyAtmosLight0DiscLuminance;
        public Vector4 _SkyAtmosLight1DirAndCosHalfApex;
        public Vector4 _SkyAtmosLight1OuterSpaceIllum;
        public Vector4 _SkyAtmosLight1DiscLuminance;
        public Vector4 _SkyAtmosLowerHemisphere;
        public Vector4 _SkyAtmosViewportSize;
        public Matrix4x4 _SkyAtmosSkyViewLutReferential;
        public Matrix4x4 _SkyAtmosPixelCoordToViewDirWS;

        public static int Stride => Marshal.SizeOf<VividSkyAtmosphereConstantBuffer>();
    }

    /// <summary>
    /// Per-frame SkyAtmosphere state published into <see cref="ContextContainer"/>
    /// for <see cref="VividSkyAtmosphereSystem"/>, <c>SkyAtmosphereCompositePass</c>,
    /// Phase 2 <c>HeightFogCompositePass</c>, and translucent/forward consumers.
    /// </summary>
    public sealed class VividSkyAtmosphereFrameData : ContextItem
    {
        public bool isActive;
        public bool lutsReady;
        public bool hasRenderedCompositeThisFrame;
        public int updatedFrameCount;

        public VividSkyAtmosphere component;
        public VividSkyLight skyLight;
        public VividAtmosphereSetup setup;
        public VividSkyAtmosphereConstantBuffer constantBuffer;

        public Vector3 light0DirectionWS;
        public Vector3 light0OuterSpaceIlluminance;
        public Vector3 light0GroundPostTransmittance;
        public bool light0Enabled;

        public Vector3 light1DirectionWS;
        public Vector3 light1OuterSpaceIlluminance;
        public Vector3 light1GroundPostTransmittance;
        public bool light1Enabled;

        internal RTHandle transmittanceLut;
        internal RTHandle multiScatteredLuminanceLut;
        internal RTHandle skyViewLut;
        internal RTHandle cameraAerialPerspectiveVolume;
        internal GraphicsBuffer distantSkyLightLutBuffer;

        public override void Reset()
        {
            isActive = false;
            lutsReady = false;
            hasRenderedCompositeThisFrame = false;
            updatedFrameCount = -1;
            component = null;
            skyLight = null;
            setup = default;
            constantBuffer = default;
            light0DirectionWS = Vector3.up;
            light0OuterSpaceIlluminance = Vector3.zero;
            light0GroundPostTransmittance = Vector3.zero;
            light0Enabled = false;
            light1DirectionWS = Vector3.up;
            light1OuterSpaceIlluminance = Vector3.zero;
            light1GroundPostTransmittance = Vector3.zero;
            light1Enabled = false;
            transmittanceLut = null;
            multiScatteredLuminanceLut = null;
            skyViewLut = null;
            cameraAerialPerspectiveVolume = null;
            distantSkyLightLutBuffer = null;
        }
    }
}
