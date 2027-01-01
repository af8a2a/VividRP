using System;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.MaterialLookDev
{
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(Volume))]
    public sealed class MaterialLookDev : MonoBehaviour
    {
        public enum Environment { Daylight, Overcast, Interior, Threshold }
        public enum View { Receiver, Materials, Calibration, Detail, Walkthrough }
        public enum Metering { PerEnvironment, Locked, Histogram }

        [Serializable]
        public struct Lighting
        {
            public GameObject lights;
            public float ev100;
            [Range(-100, 100)] public float temperature;
        }

        [Serializable]
        public struct Framing
        {
            public Vector3 position;
            public Vector3 target;
            [Range(10f, 90f)] public float fieldOfView;
        }

        public Environment environment;
        public View view;
        [Range(0f, 1f)] public float travel;
        public bool playWalkthrough;
        [Min(1f)] public float duration = 8f;
        [Tooltip("Show the four test pieces and the calibration kit in the presentation shots.")]
        public bool showReferences;
        [Tooltip("Follow the receiver in the presentation shots. Keep material and calibration views sharp.")]
        public bool focusOnReceiver = true;

        [Header("Exposure and color")]
        public Metering metering;
        public float lockedEV100 = 10f;
        [Range(-3f, 3f)] public float compensation;
        public bool balancePerEnvironment = true;
        [Range(-100, 100)] public float temperature;
        [Range(-100, 100)] public float tint;
        public TonemappingMode toneMapping = TonemappingMode.ACES;

        [Header("Lighting contributions")]
        [Tooltip("Screen Probe Gather and Lumen reflections. When disabled VividRP falls back to sky lighting.")]
        public bool indirectDiffuse = true;
        [Tooltip("Dedicated Lumen reflections. Sky specular remains available.")]
        public bool reflections = true;
        [Tooltip("Bent normal AO and screen probe near occlusion at contact edges.")]
        public bool nearOcclusion = true;
        [Tooltip("Use scene triangles for contact occlusion, including tilted, overlapping and off-screen objects. Requires inline ray tracing.")]
        public bool geometryContacts = true;
        [Tooltip("Short Range AO radius in metres when geometry contacts are off or unsupported. Set to zero for the original screen-space search.")]
        [Range(0f, 0.3f)] public float screenSpaceContactRadius = 0.115f;
        public bool shadows = true;
        [Tooltip("Trace the angular extent of the sun and the radius of the studio lights in the virtual shadow maps.")]
        public bool softShadows = true;

        [Header("Stage")]
        public Camera stageCamera;
        public GameObject samples, referenceKit, ceramics, stillLife;
        public Lighting daylight, overcast, interior, threshold;
        public Framing receiver, materials, calibration, detail, terrace;

        private Volume volume;
        private VolumeProfile profile;
        private AutoExposure exposure;
        private WhiteBalance balance;
        private Tonemapping curve;
        private DepthOfField lens;
        private LumenIndirectDiffuse gi;
        private VirtualShadowMapVolume shadowSettings;
        private bool pending;
        private View lastView;
        private Environment lastEnvironment;
        private Metering lastMetering;

        public Lighting CurrentLighting => environment switch
        {
            Environment.Overcast => overcast,
            Environment.Interior => interior,
            Environment.Threshold => threshold,
            _ => daylight
        };

        public float ManualEV100 => metering == Metering.Locked ? lockedEV100 : CurrentLighting.ev100;
        public float WhiteBalanceOffset => balancePerEnvironment ? CurrentLighting.temperature : temperature;
        public bool IsConfigured => stageCamera && daylight.lights && overcast.lights && interior.lights && threshold.lights;

        private void OnEnable()
        {
            // This stage owns its Volume. Keep preview settings out of project-wide profiles.
            volume = GetComponent<Volume>();
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            profile.hideFlags = HideFlags.HideAndDontSave;
            exposure = profile.Add<AutoExposure>(true);
            exposure.enabled.value = true;
            exposure.applyPhysicalCameraExposure.value = false;
            exposure.exposureCompensationCurve.value = null;
            balance = profile.Add<WhiteBalance>(true);
            curve = profile.Add<Tonemapping>(true);
            lens = profile.Add<DepthOfField>(true);
            lens.physicallyBased = true;
            lens.farSampleCount = 12;
            lens.highQualityFiltering = true;
            profile.Add<ColorAdjustments>(true);
            profile.Add<LocalExposure>().enabled.Override(false);
            profile.Add<Bloom>().intensity.Override(0f);
            gi = profile.Add<LumenIndirectDiffuse>();
            shadowSettings = profile.Add<VirtualShadowMapVolume>();
            // Keep the first directional clipmap small enough for the dial and the sample feet.
            shadowSettings.virtualShadowMapClipmapFirstLevel.Override(0);
            shadowSettings.virtualShadowMapSMRTRayCount.Override(12);
            shadowSettings.virtualShadowMapSMRTSamplesPerRay.Override(12);
            shadowSettings.virtualShadowMapSMRTRayCountLocal.Override(10);
            shadowSettings.virtualShadowMapSMRTSamplesPerRayLocal.Override(8);
            volume.profile = profile;
            Apply();
        }

        private void OnDisable()
        {
            if (profile == null)
                return;
            if (volume != null && volume.HasInstantiatedProfile() && volume.profile == profile)
                volume.profile = null;
            foreach (var component in profile.components)
                CoreUtils.Destroy(component);
            CoreUtils.Destroy(profile);
        }

        private void OnValidate() => pending = true;

        private void Update()
        {
            if (pending)
                Apply();
            if (view == View.Walkthrough && playWalkthrough && IsConfigured && Application.IsPlaying(gameObject))
            {
                travel = Mathf.Min(1f, travel + Time.deltaTime / Mathf.Max(1f, duration));
                ApplyCamera();
                if (travel >= 1f)
                    playWalkthrough = false;
            }
        }

        [ContextMenu("Apply stage settings")]
        public void Apply()
        {
            pending = false;
            if (profile == null || !IsConfigured)
                return;

            daylight.lights.SetActive(environment == Environment.Daylight);
            overcast.lights.SetActive(environment == Environment.Overcast);
            interior.lights.SetActive(environment == Environment.Interior);
            threshold.lights.SetActive(environment == Environment.Threshold);

            bool study = showReferences || view == View.Materials;
            bool calibration = showReferences || view == View.Calibration;
            if (samples) samples.SetActive(study);
            if (referenceKit) referenceKit.SetActive(calibration);
            if (ceramics) ceramics.SetActive(!study);
            if (stillLife) stillLife.SetActive(!calibration);
            lens.focusMode.value = focusOnReceiver && !study && !calibration
                ? DepthOfFieldMode.Manual : DepthOfFieldMode.Off;

            exposure.mode.value = metering == Metering.Histogram ? AutoExposureMode.Histogram : AutoExposureMode.Manual;
            exposure.manualEV100.value = ManualEV100;
            exposure.exposureCompensation.value = compensation;
            balance.temperature.value = WhiteBalanceOffset;
            balance.tint.value = tint;
            curve.mode.value = toneMapping;
            gi.enabled.Override(indirectDiffuse);
            gi.lumenReflections.Override(reflections);
            gi.screenProbeBentNormalAO.Override(nearOcclusion);
            gi.geometryContactAO.Override(nearOcclusion && geometryContacts);
            gi.screenSpaceContactRadius.Override(screenSpaceContactRadius);
            gi.nearOcclusionRadius.Override(geometryContacts ? 0.115f : 0.35f);
            gi.nearOcclusionStrength.Override(nearOcclusion ? 1f : 0f);
            shadowSettings.enableDirectionalShadows.Override(shadows);
            shadowSettings.virtualShadowMapLocalLights.Override(shadows);
            shadowSettings.virtualShadowMapSMRT.Override(shadows && softShadows);
            shadowSettings.screenSpaceShadowDenoise.Override(shadows && softShadows);
            ApplyCamera();
            if (view != lastView || environment != lastEnvironment || metering != lastMetering)
                stageCamera.GetVividAdditionalCameraData().ResetPostProcessingHistory();
            lastView = view;
            lastEnvironment = environment;
            lastMetering = metering;
        }

        private void ApplyCamera()
        {
            var shot = view switch
            {
                View.Materials => materials,
                View.Calibration => calibration,
                View.Detail => detail,
                _ => receiver
            };
            if (view == View.Walkthrough)
            {
                float t = Mathf.SmoothStep(0f, 1f, travel);
                shot.position = Vector3.Lerp(terrace.position, receiver.position, t);
                shot.target = Vector3.Lerp(terrace.target, receiver.target, t);
                shot.fieldOfView = Mathf.Lerp(terrace.fieldOfView, receiver.fieldOfView, t);
            }
            stageCamera.transform.SetPositionAndRotation(shot.position,
                Quaternion.LookRotation(shot.target - shot.position, Vector3.up));
            stageCamera.fieldOfView = shot.fieldOfView;
            if (lens.focusMode.value == DepthOfFieldMode.Manual)
            {
                float distance = Vector3.Distance(shot.position, shot.target);
                // Keep the terrace leg readable and open up the lens as the camera closes in.
                float terraceWeight = Mathf.InverseLerp(3f, 10f, distance);
                lens.nearMaxBlur = Mathf.Lerp(2f, .5f, terraceWeight);
                lens.farMaxBlur = Mathf.Lerp(10f, 2.5f, terraceWeight);
                lens.nearFocusStart.value = Mathf.Max(0f, distance - 1.3f);
                lens.nearFocusEnd.value = Mathf.Max(0f, distance - .5f);
                lens.farFocusStart.value = distance + (view == View.Detail ? .12f : .34f);
                lens.farFocusEnd.value = distance + (view == View.Detail ? .85f : 2f);
            }
        }
    }
}
