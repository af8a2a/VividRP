using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Packed GPU instance payload matching UE 5.7.4 <c>FLocalFogVolumeGPUInstanceData</c>
    /// (<c>LocalFogVolumeRendering.cpp:463-480</c>, <c>LocalFogVolumeCommon.ush:84-134</c>).
    /// 48 bytes (3 x uint4):
    /// - Data0: TranslatedWorldPos.xyz (fp32), UniformScaleMeters (fp32)
    /// - Data1: Packed half2(XVec.xy), half2(XVec.z, YVec.x), half2(YVec.yz), 0
    /// - Data2: R11G11B10F(RadialExt, HeightExt, SafeFalloff), R11G11B10F(Emissive.rgb), UNorm8888(Albedo.rgb, PhaseG), HeightFogOffset (fp32)
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividLocalFogVolumeGpuInstance
    {
        public const int Stride = 48;

        public uint data0X;
        public uint data0Y;
        public uint data0Z;
        public uint data0W;

        public uint data1X;
        public uint data1Y;
        public uint data1Z;
        public uint data1W;

        public uint data2X;
        public uint data2Y;
        public uint data2Z;
        public uint data2W;
    }

    /// <summary>
    /// UE 5.7.4 <c>ULocalFogVolumeComponent</c>-aligned spherical local fog volume.
    /// Supports dual-path rendering: voxelized into VolumetricFog within VolumetricFogViewDistanceMeters
    /// (receiving full VSM shadows and local lights) and analytically integrated in HeightFog beyond.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Environment/Local Fog Volume")]
    public sealed class VividLocalFogVolume : MonoBehaviour
    {
        /// <summary>Matches UE <c>ULocalFogVolumeComponent::GetBaseVolumeSize()</c> (500 cm = 5.0 m).</summary>
        public const float BaseVolumeRadiusMeters = 5.0f;

        private const float SafeFalloffThreshold = 1.0f;
        private const float FalloffScaleUI = 0.01f;

        [Header("Radial Fog Distribution")]
        [Min(0.0f)]
        [Tooltip("Extinction coefficient at the center of the unit sphere (radial falloff 1 - r^2).")]
        public float radialFogExtinction = 1.0f;

        [Header("Height Fog Distribution")]
        [Min(0.0f)]
        [Tooltip("Extinction coefficient at local height 0 inside the unit sphere.")]
        public float heightFogExtinction = 1.0f;

        [Min(1.0f)]
        [Tooltip("Controls how quickly local height fog decays upward (minimum 1.0 to avoid horizon artifacts).")]
        public float heightFogFalloff = 1000.0f;

        [Range(-2.0f, 2.0f)]
        [Tooltip("Local vertical offset relative to the volume center in unit sphere space (-1..1 spans the sphere).")]
        public float heightFogOffset = 0.0f;

        [Header("Shading")]
        [Range(0.0f, 0.999f)]
        [Tooltip("Henyey-Greenstein scattering phase g.")]
        public float fogPhaseG = 0.2f;

        [ColorUsage(false, false)]
        [Tooltip("Single-scattering albedo of the local fog volume.")]
        public Color fogAlbedo = Color.white;

        [ColorUsage(false, true)]
        [Tooltip("Emissive color modulated by the local fog density.")]
        public Color fogEmissive = Color.black;

        [Header("Sorting")]
        [Range(-127, 127)]
        [Tooltip("Priority override for back-to-front sorting. Lower values draw behind higher values.")]
        public int fogSortPriority = 0;

        public bool IsContributing()
        {
            return (radialFogExtinction > 0.0f || heightFogExtinction > 0.0f)
                && GetUniformScaleMeters() > 1e-4f;
        }

        public float GetUniformScaleMeters()
        {
            var scale = transform.lossyScale;
            var maxAbsScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            return Mathf.Max(maxAbsScale * BaseVolumeRadiusMeters, 0.0f);
        }

        public Vector4 GetCullingSphereRelativeToCamera(Vector3 cameraPositionWS)
        {
            var centerRelCam = transform.position - cameraPositionWS;
            return new Vector4(centerRelCam.x, centerRelCam.y, centerRelCam.z, GetUniformScaleMeters());
        }

        /// <summary>
        /// Packs this instance into UE 5.7.4's 48-byte <c>FLocalFogVolumeGPUInstanceData</c> layout
        /// in camera-relative translated world space (meters).
        /// </summary>
        public VividLocalFogVolumeGpuInstance PackGpuInstance(Vector3 cameraPositionWS)
        {
            var uniformScaleMeters = Mathf.Max(GetUniformScaleMeters(), 1e-4f);
            var safeFalloff = Mathf.Max(heightFogFalloff, SafeFalloffThreshold) * FalloffScaleUI;

            var translatedPos = transform.position - cameraPositionWS;
            var invRot = Quaternion.Inverse(transform.rotation);
            var rotMatrix = Matrix4x4.Rotate(invRot);

            // Rows 0 and 1 of inverse rotation matrix (normalized); row 2 recovered via cross(XVec, YVec) in shader.
            var xVec = new Vector3(rotMatrix.m00, rotMatrix.m01, rotMatrix.m02);
            var yVec = new Vector3(rotMatrix.m10, rotMatrix.m11, rotMatrix.m12);
            if (xVec.sqrMagnitude > 1e-32f) xVec.Normalize();
            if (yVec.sqrMagnitude > 1e-32f) yVec.Normalize();

            var albedoLin = fogAlbedo.linear;
            var emissiveLin = fogEmissive.linear;

            return new VividLocalFogVolumeGpuInstance
            {
                data0X = FloatAsUInt(translatedPos.x),
                data0Y = FloatAsUInt(translatedPos.y),
                data0Z = FloatAsUInt(translatedPos.z),
                data0W = FloatAsUInt(uniformScaleMeters),

                data1X = PackHalf2(xVec.x, xVec.y),
                data1Y = PackHalf2(xVec.z, yVec.x),
                data1Z = PackHalf2(yVec.y, yVec.z),
                data1W = 0u,

                data2X = PackR11G11B10F(Mathf.Max(0.0f, radialFogExtinction), Mathf.Max(0.0f, heightFogExtinction), safeFalloff),
                data2Y = PackR11G11B10F(Mathf.Max(0.0f, emissiveLin.r), Mathf.Max(0.0f, emissiveLin.g), Mathf.Max(0.0f, emissiveLin.b)),
                data2Z = PackUNorm8888(albedoLin.r, albedoLin.g, albedoLin.b, Mathf.Clamp(fogPhaseG, 0.0f, 0.999f)),
                data2W = FloatAsUInt(heightFogOffset)
            };
        }

        private void OnEnable()
        {
            VividEnvironmentSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividEnvironmentSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            radialFogExtinction = Mathf.Max(0.0f, radialFogExtinction);
            heightFogExtinction = Mathf.Max(0.0f, heightFogExtinction);
            heightFogFalloff = Mathf.Max(SafeFalloffThreshold, heightFogFalloff);
            heightFogOffset = Mathf.Clamp(heightFogOffset, -2.0f, 2.0f);
            fogPhaseG = Mathf.Clamp(fogPhaseG, 0.0f, 0.999f);
            fogSortPriority = Mathf.Clamp(fogSortPriority, -127, 127);
        }

        private void OnDrawGizmosSelected()
        {
            var radius = GetUniformScaleMeters();
            if (radius <= 0.0f)
                return;

            Gizmos.color = new Color(0.55f, 0.85f, 1.0f, 0.45f);
            Gizmos.DrawWireSphere(transform.position, radius);
        }

        private static uint FloatAsUInt(float value)
        {
            return unchecked((uint)BitConverter.SingleToInt32Bits(value));
        }

        private static uint PackHalf2(float x, float y)
        {
            uint hx = Mathf.FloatToHalf(x);
            uint hy = Mathf.FloatToHalf(y);
            return (hx & 0xFFFFu) | ((hy & 0xFFFFu) << 16);
        }

        /// <summary>
        /// Exact match for UE <c>AsFloat111110</c> in <c>LocalFogVolumeRendering.cpp:443-452</c>.
        /// </summary>
        private static uint PackR11G11B10F(float x, float y, float z)
        {
            uint hx = Mathf.FloatToHalf(Mathf.Max(0.0f, x));
            uint hy = Mathf.FloatToHalf(Mathf.Max(0.0f, y));
            uint hz = Mathf.FloatToHalf(Mathf.Max(0.0f, z));

            uint r = (hx << 17) & 0xFFE00000u;
            uint g = (hy << 6) & 0x001FFC00u;
            uint b = (hz >> 5) & 0x000003FFu;
            return r | g | b;
        }

        private static uint PackUNorm8888(float x, float y, float z, float w)
        {
            uint r = (uint)Mathf.Clamp(x * 255.0f, 0.0f, 255.0f) & 0xFFu;
            uint g = ((uint)Mathf.Clamp(y * 255.0f, 0.0f, 255.0f) & 0xFFu) << 8;
            uint b = ((uint)Mathf.Clamp(z * 255.0f, 0.0f, 255.0f) & 0xFFu) << 16;
            uint a = ((uint)Mathf.Clamp(w * 255.0f, 0.0f, 255.0f) & 0xFFu) << 24;
            return r | g | b | a;
        }
    }
}
