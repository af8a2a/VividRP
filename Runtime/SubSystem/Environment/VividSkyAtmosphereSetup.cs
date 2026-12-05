using System;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Matches UE 5.7.4 <c>ESkyAtmosphereTransformMode</c>.
    /// </summary>
    public enum VividSkyAtmosphereTransformMode
    {
        PlanetTopAtAbsoluteWorldOrigin = 0,
        PlanetTopAtComponentTransform = 1,
        PlanetCenterAtComponentTransform = 2
    }

    /// <summary>
    /// Matches UE 5.7.4 <c>FTentDistribution</c> (altitude and width in kilometers).
    /// </summary>
    [Serializable]
    public struct VividAtmosphereTentDistribution : IEquatable<VividAtmosphereTentDistribution>
    {
        [Min(0.0f)]
        [Tooltip("Altitude in kilometers where the tent reaches TipValue (Earth ozone default: 25 km).")]
        public float tipAltitudeKm;

        [Range(0.0f, 1.0f)]
        [Tooltip("Peak density multiplier at TipAltitudeKm (Earth ozone default: 1.0).")]
        public float tipValue;

        [Min(0.0f)]
        [Tooltip("Half-width of the tent in kilometers (Earth ozone default: 15 km -> spans 10..40 km).")]
        public float widthKm;

        public static VividAtmosphereTentDistribution EarthOzoneDefault => new()
        {
            tipAltitudeKm = 25.0f,
            tipValue = 1.0f,
            widthKm = 15.0f
        };

        public bool Equals(VividAtmosphereTentDistribution other)
        {
            return tipAltitudeKm.Equals(other.tipAltitudeKm)
                && tipValue.Equals(other.tipValue)
                && widthKm.Equals(other.widthKm);
        }

        public override bool Equals(object obj)
        {
            return obj is VividAtmosphereTentDistribution other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = tipAltitudeKm.GetHashCode();
                hash = (hash * 397) ^ tipValue.GetHashCode();
                hash = (hash * 397) ^ widthKm.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Verbatim logic port of UE 5.7.4 <c>FAtmosphereSetup</c> (<c>SkyAtmosphereCommonData.cpp</c>)
    /// with thin Unity Y-up / meter-to-kilometer adapter layer.
    ///
    /// Deviation Log vs UE 5.7.4 <c>FAtmosphereSetup</c>:
    /// - World unit is meters (<see cref="MetersToSkyUnit"/> = 0.001) instead of UE centimeters (0.00001).
    /// - World up axis is +Y instead of UE +Z:
    ///   - <see cref="VividSkyAtmosphereTransformMode.PlanetTopAtAbsoluteWorldOrigin"/> places
    ///     planet center at (0, -BottomRadiusKm, 0).
    ///   - <see cref="GetTransmittanceAtGroundLevel"/> measures elevation against Unity +Y up.
    ///   - <see cref="ComputeViewData"/> still maps local planet-up to local +Z in
    ///     <c>skyViewLutReferential</c>, so UE SkyViewLUT UV equations remain verbatim.
    /// </summary>
    public struct VividAtmosphereSetup
    {
        public const float MetersToSkyUnit = 0.001f;
        public const float SkyUnitToMeters = 1000.0f;
        public const float PlanetRadiusOffsetKm = 0.001f;
        public const float ViewSnapPlanetRadiusOffsetKm = 0.005f;

        public float bottomRadiusKm;
        public float topRadiusKm;
        public float multiScatteringFactor;
        public Vector3 groundAlbedo;

        public Vector3 rayleighScattering;
        public float rayleighDensityExpScale;

        public Vector3 mieScattering;
        public Vector3 mieAbsorption;
        public Vector3 mieExtinction;
        public float mieDensityExpScale;
        public float miePhaseG;

        public Vector3 absorptionExtinction;
        public float absorptionDensity0LayerWidth;
        public float absorptionDensity0ConstantTerm;
        public float absorptionDensity0LinearTerm;
        public float absorptionDensity1ConstantTerm;
        public float absorptionDensity1LinearTerm;

        public float transmittanceMinLightElevationAngle;
        public Vector3 planetCenterKm;
        public uint transmittanceAndMultiScatteringVersion;

        public Vector3 PlanetCenterMeters => planetCenterKm * SkyUnitToMeters;

        public static VividAtmosphereSetup BuildFrom(VividSkyAtmosphere component)
        {
            if (component == null)
                return BuildEarthDefault();

            var setup = new VividAtmosphereSetup
            {
                bottomRadiusKm = Mathf.Max(0.1f, component.bottomRadiusKm),
                multiScatteringFactor = Mathf.Clamp(component.multiScatteringFactor, 0.0f, 100.0f),
                groundAlbedo = ClampNonNegative(ToLinearVector3(component.groundAlbedo)),
                transmittanceMinLightElevationAngle = Mathf.Clamp(component.transmittanceMinLightElevationAngle, -90.0f, 90.0f)
            };
            setup.topRadiusKm = setup.bottomRadiusKm + Mathf.Max(0.1f, component.atmosphereHeightKm);

            // Rayleigh
            var rayleighScale = Mathf.Max(0.0f, component.rayleighScatteringScale);
            setup.rayleighScattering = ClampNonNegative(ToVector3(component.rayleighScattering) * rayleighScale);
            setup.rayleighDensityExpScale = -1.0f / Mathf.Max(0.001f, component.rayleighExponentialDistributionKm);

            // Mie
            var mieScatScale = Mathf.Max(0.0f, component.mieScatteringScale);
            var mieAbsScale = Mathf.Max(0.0f, component.mieAbsorptionScale);
            setup.mieScattering = ClampNonNegative(ToVector3(component.mieScattering) * mieScatScale);
            setup.mieAbsorption = ClampNonNegative(ToVector3(component.mieAbsorption) * mieAbsScale);
            setup.mieExtinction = setup.mieScattering + setup.mieAbsorption;
            setup.miePhaseG = Mathf.Clamp(component.mieAnisotropy, 0.0f, 0.999f);
            setup.mieDensityExpScale = -1.0f / Mathf.Max(0.001f, component.mieExponentialDistributionKm);

            // Ozone / Other Absorption
            var otherAbsScale = Mathf.Max(0.0f, component.otherAbsorptionScale);
            setup.absorptionExtinction = ClampNonNegative(ToVector3(component.otherAbsorption) * otherAbsScale);
            TentToCoefficients(
                component.otherTentDistribution,
                out setup.absorptionDensity0LayerWidth,
                out setup.absorptionDensity0LinearTerm,
                out setup.absorptionDensity1LinearTerm,
                out setup.absorptionDensity0ConstantTerm,
                out setup.absorptionDensity1ConstantTerm);

            setup.UpdateTransform(component.transform.position, component.transformMode);
            setup.ComputeAtmosphereVersion();
            return setup;
        }

        public static VividAtmosphereSetup BuildEarthDefault()
        {
            var setup = new VividAtmosphereSetup
            {
                bottomRadiusKm = VividSkyAtmosphere.EarthBottomRadiusKm,
                topRadiusKm = VividSkyAtmosphere.EarthBottomRadiusKm + VividSkyAtmosphere.EarthAtmosphereHeightKm,
                multiScatteringFactor = 1.0f,
                groundAlbedo = new Vector3(0.4f, 0.4f, 0.4f),
                rayleighScattering = new Vector3(0.005802f, 0.013558f, 0.033100f),
                rayleighDensityExpScale = -1.0f / VividSkyAtmosphere.EarthRayleighScaleHeightKm,
                mieScattering = new Vector3(0.003996f, 0.003996f, 0.003996f),
                mieAbsorption = new Vector3(0.000444f, 0.000444f, 0.000444f),
                mieExtinction = new Vector3(0.004440f, 0.004440f, 0.004440f),
                mieDensityExpScale = -1.0f / VividSkyAtmosphere.EarthMieScaleHeightKm,
                miePhaseG = 0.8f,
                absorptionExtinction = new Vector3(0.000650f, 0.001881f, 0.000085f),
                transmittanceMinLightElevationAngle = -90.0f
            };
            TentToCoefficients(
                VividAtmosphereTentDistribution.EarthOzoneDefault,
                out setup.absorptionDensity0LayerWidth,
                out setup.absorptionDensity0LinearTerm,
                out setup.absorptionDensity1LinearTerm,
                out setup.absorptionDensity0ConstantTerm,
                out setup.absorptionDensity1ConstantTerm);
            setup.UpdateTransform(Vector3.zero, VividSkyAtmosphereTransformMode.PlanetTopAtAbsoluteWorldOrigin);
            setup.ComputeAtmosphereVersion();
            return setup;
        }

        public void UpdateTransform(Vector3 componentWorldPositionMeters, VividSkyAtmosphereTransformMode mode)
        {
            switch (mode)
            {
                case VividSkyAtmosphereTransformMode.PlanetTopAtAbsoluteWorldOrigin:
                    planetCenterKm = new Vector3(0.0f, -bottomRadiusKm, 0.0f);
                    break;
                case VividSkyAtmosphereTransformMode.PlanetTopAtComponentTransform:
                    planetCenterKm = new Vector3(0.0f, -bottomRadiusKm, 0.0f) + componentWorldPositionMeters * MetersToSkyUnit;
                    break;
                case VividSkyAtmosphereTransformMode.PlanetCenterAtComponentTransform:
                    planetCenterKm = componentWorldPositionMeters * MetersToSkyUnit;
                    break;
                default:
                    planetCenterKm = new Vector3(0.0f, -bottomRadiusKm, 0.0f);
                    break;
            }
        }

        /// <summary>
        /// Verbatim port of <c>FAtmosphereSetup::GetTransmittanceAtGroundLevel</c>
        /// (<c>SkyAtmosphereCommonData.cpp:182-269</c>), adapted for Unity Y-up sun direction.
        /// <paramref name="sunDirectionWS"/> points FROM surface TOWARD the sun.
        /// </summary>
        public readonly Color GetTransmittanceAtGroundLevel(Vector3 sunDirectionWS)
        {
            var dirLenSq = sunDirectionWS.sqrMagnitude;
            if (dirLenSq <= 1e-12f)
                return Color.white;

            var dirNorm = sunDirectionWS / Mathf.Sqrt(dirLenSq);
            var elevationRad = Mathf.Asin(Mathf.Clamp(dirNorm.y, -1.0f, 1.0f));
            var minElevationRad = transmittanceMinLightElevationAngle * Mathf.Deg2Rad;
            elevationRad = Mathf.Max(minElevationRad, elevationRad);

            // Evaluate in canonical local planet space (Z-up, +500m above planet surface, exact UE match).
            var worldPosKm = new Vector3(0.0f, 0.0f, bottomRadiusKm + 0.5f);
            var worldDir = new Vector3(Mathf.Cos(elevationRad), 0.0f, Mathf.Sin(elevationRad));

            var tMax = RaySphereIntersectNearest(worldPosKm, worldDir, Vector3.zero, topRadiusKm);
            var opticalDepth = Vector3.zero;
            if (tMax > 0.0f)
            {
                const float sampleCount = 15.0f;
                const float sampleStep = 1.0f / sampleCount;
                var sampleLength = sampleStep * tMax;

                for (int i = 0; i < 15; i++)
                {
                    var sampleT = i * sampleStep;
                    var pos = worldPosKm + worldDir * (tMax * sampleT);
                    var viewHeight = pos.magnitude - bottomRadiusKm;

                    var densityMie = Mathf.Max(0.0f, Mathf.Exp(mieDensityExpScale * viewHeight));
                    var densityRay = Mathf.Max(0.0f, Mathf.Exp(rayleighDensityExpScale * viewHeight));
                    var densityOzo = Mathf.Clamp01(
                        viewHeight < absorptionDensity0LayerWidth
                            ? absorptionDensity0LinearTerm * viewHeight + absorptionDensity0ConstantTerm
                            : absorptionDensity1LinearTerm * viewHeight + absorptionDensity1ConstantTerm);

                    var sampleExtinction = densityMie * mieExtinction
                        + densityRay * rayleighScattering
                        + densityOzo * absorptionExtinction;
                    opticalDepth += sampleLength * sampleExtinction;
                }
            }

            return new Color(
                Mathf.Exp(-opticalDepth.x),
                Mathf.Exp(-opticalDepth.y),
                Mathf.Exp(-opticalDepth.z),
                1.0f);
        }

        /// <summary>
        /// Port of <c>FAtmosphereSetup::ComputeViewData</c> (<c>SkyAtmosphereCommonData.cpp:271-330</c>)
        /// in camera-relative translated world space (meters, Unity Y-up).
        /// Outputs <paramref name="skyViewLutReferential"/> whose rows map world directions
        /// into the local Z-up SkyViewLUT frame (Forward->+X, Left->+Y, PlanetUp->+Z).
        /// </summary>
        public readonly void ComputeViewData(
            Vector3 worldCameraOriginMeters,
            Vector3 viewForwardWS,
            out Vector3 skyCameraOffsetFromCameraMeters,
            out Vector4 skyPlanetCenterRelativeToCameraAndViewHeightMeters,
            out Matrix4x4 skyViewLutReferential)
        {
            var offsetMeters = ViewSnapPlanetRadiusOffsetKm * SkyUnitToMeters;
            var bottomRadiusMeters = bottomRadiusKm * SkyUnitToMeters;
            var planetCenterMeters = planetCenterKm * SkyUnitToMeters;

            // Camera-relative translated world space (PreViewTranslation = -worldCameraOriginMeters).
            var planetCenterRelCam = planetCenterMeters - worldCameraOriginMeters;
            var planetCenterToCam = -planetCenterRelCam;
            var distanceToPlanetCenter = planetCenterToCam.magnitude;

            Vector3 snappedCamRelCam;
            Vector3 planetUp;
            if (distanceToPlanetCenter < bottomRadiusMeters + offsetMeters)
            {
                planetUp = distanceToPlanetCenter > 1e-4f
                    ? planetCenterToCam / distanceToPlanetCenter
                    : Vector3.up;
                snappedCamRelCam = planetCenterRelCam + (bottomRadiusMeters + offsetMeters) * planetUp;
            }
            else
            {
                planetUp = planetCenterToCam / distanceToPlanetCenter;
                snappedCamRelCam = Vector3.zero;
            }

            var snappedViewHeightMeters = (snappedCamRelCam - planetCenterRelCam).magnitude;
            skyCameraOffsetFromCameraMeters = snappedCamRelCam;
            skyPlanetCenterRelativeToCameraAndViewHeightMeters = new Vector4(
                planetCenterRelCam.x,
                planetCenterRelCam.y,
                planetCenterRelCam.z,
                snappedViewHeightMeters);

            // Build orthonormal basis (Forward -> +X, Left -> +Y, PlanetUp -> +Z) matching UE SkyViewLutReferential.
            var forward = viewForwardWS.sqrMagnitude > 1e-8f ? viewForwardWS.normalized : Vector3.forward;
            var dotMainDir = Mathf.Abs(Vector3.Dot(planetUp, forward));
            Vector3 left;
            if (dotMainDir > 0.999f)
            {
                // [Duff et al. 2017, "Building an Orthonormal Basis, Revisited"]
                var sign = planetUp.z >= 0.0f ? 1.0f : -1.0f;
                var a = -1.0f / (sign + planetUp.z);
                var b = planetUp.x * planetUp.y * a;
                forward = new Vector3(1.0f + sign * a * planetUp.x * planetUp.x, sign * b, -sign * planetUp.x);
                left = new Vector3(b, sign + a * planetUp.y * planetUp.y, -planetUp.y);
            }
            else
            {
                left = Vector3.Cross(forward, planetUp).normalized;
                forward = Vector3.Cross(planetUp, left).normalized;
            }

            // Rows = Forward, Left, PlanetUp so mul((float3x3)skyViewLutReferential, worldDir) yields (dot(F,d), dot(L,d), dot(U,d)).
            skyViewLutReferential = Matrix4x4.identity;
            skyViewLutReferential.SetRow(0, new Vector4(forward.x, forward.y, forward.z, 0.0f));
            skyViewLutReferential.SetRow(1, new Vector4(left.x, left.y, left.z, 0.0f));
            skyViewLutReferential.SetRow(2, new Vector4(planetUp.x, planetUp.y, planetUp.z, 0.0f));
            skyViewLutReferential.SetRow(3, new Vector4(0.0f, 0.0f, 0.0f, 1.0f));
        }

        public static void TentToCoefficients(
            in VividAtmosphereTentDistribution tent,
            out float layerWidth,
            out float linearTerm0,
            out float linearTerm1,
            out float constantTerm0,
            out float constantTerm1)
        {
            if (tent.widthKm > 0.0f && tent.tipValue > 0.0f)
            {
                var px = tent.tipAltitudeKm;
                var py = tent.tipValue;
                var slope = tent.tipValue / tent.widthKm;
                layerWidth = px;
                linearTerm0 = slope;
                linearTerm1 = -slope;
                constantTerm0 = py - px * linearTerm0;
                constantTerm1 = py - px * linearTerm1;
            }
            else
            {
                layerWidth = 0.0f;
                linearTerm0 = 0.0f;
                linearTerm1 = 0.0f;
                constantTerm0 = 0.0f;
                constantTerm1 = 0.0f;
            }
        }

        private void ComputeAtmosphereVersion()
        {
            unchecked
            {
                uint hash = 2166136261u;
                hash = HashFloat(hash, bottomRadiusKm);
                hash = HashFloat(hash, topRadiusKm);
                hash = HashFloat(hash, multiScatteringFactor);
                hash = HashVector3(hash, rayleighScattering);
                hash = HashFloat(hash, rayleighDensityExpScale);
                hash = HashVector3(hash, mieScattering);
                hash = HashVector3(hash, mieExtinction);
                hash = HashVector3(hash, mieAbsorption);
                hash = HashFloat(hash, mieDensityExpScale);
                hash = HashFloat(hash, miePhaseG);
                hash = HashVector3(hash, absorptionExtinction);
                hash = HashFloat(hash, absorptionDensity0LayerWidth);
                hash = HashFloat(hash, absorptionDensity0ConstantTerm);
                hash = HashFloat(hash, absorptionDensity0LinearTerm);
                hash = HashFloat(hash, absorptionDensity1ConstantTerm);
                hash = HashFloat(hash, absorptionDensity1LinearTerm);
                hash = HashVector3(hash, groundAlbedo);
                transmittanceAndMultiScatteringVersion = hash;
            }
        }

        private static float RaySphereIntersectNearest(Vector3 rayOrigin, Vector3 rayDirection, Vector3 sphereOrigin, float sphereRadius)
        {
            var localPos = rayOrigin - sphereOrigin;
            var a = Vector3.Dot(rayDirection, rayDirection);
            var b = 2.0f * Vector3.Dot(rayDirection, localPos);
            var c = Vector3.Dot(localPos, localPos) - sphereRadius * sphereRadius;
            var discriminant = b * b - 4.0f * a * c;
            if (discriminant < 0.0f)
                return -1.0f;

            var sqrtDisc = Mathf.Sqrt(discriminant);
            var sol0 = (-b - sqrtDisc) / (2.0f * a);
            var sol1 = (-b + sqrtDisc) / (2.0f * a);
            if (sol0 < 0.0f && sol1 < 0.0f)
                return -1.0f;
            if (sol0 < 0.0f)
                return Mathf.Max(0.0f, sol1);
            if (sol1 < 0.0f)
                return Mathf.Max(0.0f, sol0);
            return Mathf.Max(0.0f, Mathf.Min(sol0, sol1));
        }

        private static uint HashFloat(uint hash, float value)
        {
            unchecked
            {
                var bits = (uint)BitConverter.SingleToInt32Bits(value);
                hash ^= bits;
                return hash * 16777619u;
            }
        }

        private static uint HashVector3(uint hash, Vector3 v)
        {
            hash = HashFloat(hash, v.x);
            hash = HashFloat(hash, v.y);
            return HashFloat(hash, v.z);
        }

        private static Vector3 ToVector3(Color c)
        {
            return new Vector3(c.r, c.g, c.b);
        }

        private static Vector3 ToLinearVector3(Color c)
        {
            var lin = c.linear;
            return new Vector3(lin.r, lin.g, lin.b);
        }

        private static Vector3 ClampNonNegative(Vector3 v)
        {
            return new Vector3(
                Mathf.Clamp(v.x, 0.0f, 1e38f),
                Mathf.Clamp(v.y, 0.0f, 1e38f),
                Mathf.Clamp(v.z, 0.0f, 1e38f));
        }
    }
}
