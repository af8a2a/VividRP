using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Samples.EyeLookDev
{
    public enum EyeLookDevCameraPreset
    {
        Overview = 0,
        MacroHeroCloseUp = 1,
        ObliqueParallaxProfile = 2,
        FourIrisPresetsRow = 3,
    }

    public enum EyeLookDevDebugMode
    {
        Composite = 0,
        CorneaNormal = 1,
        IrisNormal = 2,
        IrisMask = 3,
        CorneaCausticsOnly = 4,
        ScleraSssWeight = 5,
    }

    [ExecuteAlways]
    public sealed class VividEyeLookDevController : MonoBehaviour
    {
        private static readonly int EyeDebugModeId = Shader.PropertyToID("_VividEyeDebugMode");

        [Header("Studio References")]
        public Camera StudioCamera;
        public Volume StudioVolume;
        public GameObject StudioLabelsRoot;
        public TMP_Text StatusTelemetryText;

        [Header("Substrate Eye Controls")]
        public EyeLookDevDebugMode DebugMode = EyeLookDevDebugMode.Composite;
        public bool EnableScleraSss = true;
        public bool ShowStudioLabels = true;

        [Header("Camera Presets")]
        public EyeLookDevCameraPreset ActiveCameraPreset = EyeLookDevCameraPreset.Overview;
        public Transform OverviewRig;
        public Transform MacroHeroCloseUpRig;
        public Transform ObliqueParallaxProfileRig;
        public Transform FourIrisPresetsRowRig;

        private void OnEnable()
        {
            ApplySettings();
        }

        private void OnDisable()
        {
            Shader.SetGlobalInt(EyeDebugModeId, 0);
        }

        private void OnValidate()
        {
            ApplySettings();
        }

        public void SetCameraPreset(EyeLookDevCameraPreset preset)
        {
            ActiveCameraPreset = preset;
            ApplyCameraPreset();
            UpdateTelemetryText();
        }

        public void ApplyCameraPreset()
        {
            if (StudioCamera == null)
                return;

            Transform target = ActiveCameraPreset switch
            {
                EyeLookDevCameraPreset.MacroHeroCloseUp => MacroHeroCloseUpRig,
                EyeLookDevCameraPreset.ObliqueParallaxProfile => ObliqueParallaxProfileRig,
                EyeLookDevCameraPreset.FourIrisPresetsRow => FourIrisPresetsRowRig,
                _ => OverviewRig,
            };

            if (target != null)
                StudioCamera.transform.SetPositionAndRotation(target.position, target.rotation);
        }

        [ContextMenu("Apply Eye LookDev Settings")]
        public void ApplySettings()
        {
            Shader.SetGlobalInt(EyeDebugModeId, (int)DebugMode);
            SubsurfaceScatteringPass.EnableSubsurfaceScattering = EnableScleraSss;

            if (StudioLabelsRoot != null)
                StudioLabelsRoot.SetActive(ShowStudioLabels);

            ApplyCameraPreset();
            UpdateTelemetryText();
        }

        public void UpdateTelemetryText()
        {
            if (StatusTelemetryText == null)
                return;

            string debugLabel = DebugMode switch
            {
                EyeLookDevDebugMode.CorneaNormal => "DEBUG: CORNEA NORMAL",
                EyeLookDevDebugMode.IrisNormal => "DEBUG: CONCAVE IRIS NORMAL",
                EyeLookDevDebugMode.IrisMask => "DEBUG: IRIS MASK & LIMBUS",
                EyeLookDevDebugMode.CorneaCausticsOnly => "DEBUG: CORNEA-TO-IRIS CAUSTICS",
                EyeLookDevDebugMode.ScleraSssWeight => "DEBUG: SCLERA BURLEY SSS",
                _ => "COMPOSITE",
            };

            StatusTelemetryText.text =
                $"SUBSTRATE EYE CLOSURE (36 B/PX)  |  SCLERA BURLEY SSS: {(EnableScleraSss ? "ON" : "OFF")}  |  {debugLabel}\n" +
                "HERO: OCEANIC BLUE-AMBER (CORNEA REFRACTION + CAUSTICS + LTC CATCHLIGHT)  |  01 HAZEL  |  02 EMERALD (DILATED)  |  03 BROWN (CONTRACTED)  |  04 ICE BLUE";
        }
    }
}
