using VividRP.Runtime.VirtualShadowMap;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using VividRP.Runtime;
using VividRP.Runtime.RenderPass.Core;

namespace VividRP.Editor
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(VirtualShadowMapVolume))]
    internal sealed class VirtualShadowMapVolumeEditor : VolumeComponentEditor
    {
        private enum WorkingUnit
        {
            Metric,
            Percent
        }

        private static readonly GUIContent s_StateLabel =
            EditorGUIUtility.TrTextContent("Directional Shadows", "When enabled, VividRP renders directional Virtual Shadow Maps for the main directional light.");
        private static readonly GUIContent s_EnableVirtualShadowMapPrototypeLabel =
            EditorGUIUtility.TrTextContent(
                "Enable Virtual Shadow Map Prototype",
                "Experimental directional-light virtual shadows. Unity Renderer casters require a VSM-compatible ShadowCaster pass; incompatible content and unsupported platforms fail closed to CSM.");
        private static readonly GUIContent s_MaxShadowDistanceLabel =
            EditorGUIUtility.TrTextContent("Max Distance", "Maximum distance from the camera that receives cascaded directional shadows.");
        private static readonly GUIContent s_ScreenSpaceShadowDenoiseLabel =
            EditorGUIUtility.TrTextContent("Screen Space Denoise (No Temporal AA)", "Applies edge-preserving bilateral shadow filtering when the camera has no temporal AA (None/CMAA2). Ignored when TAA/TSR/DLSS/FSR3/STP is active.");
        private static readonly GUIContent s_VirtualShadowMapPCFLabel =
            EditorGUIUtility.TrTextContent("Hard Shadow 3x3 PCF", "When SMRT is disabled, filters directional VSM with 3x3 area-weighted receiver-plane PCF instead of a single point sample.");
        private static readonly GUIContent s_VirtualShadowMapTemporalDenoiseLabel =
            EditorGUIUtility.TrTextContent("Temporal Shadow History", "When Screen Space Denoise is active without temporal AA, accumulates up to 4 frames of depth/normal-validated SMRT history.");
        private static readonly GUIContent s_WorkingUnitLabel =
            EditorGUIUtility.TrTextContent("Working Unit", "Controls whether cascade splits are edited in meters or as a percentage of Max Distance.");
        private static readonly GUIContent s_CascadeCountLabel =
            EditorGUIUtility.TrTextContent("Cascade Count", "Number of directional shadow cascades.");
        private readonly GUIContent[] m_SplitLabels =
        {
            EditorGUIUtility.TrTextContent("Split 1"),
            EditorGUIUtility.TrTextContent("Split 2"),
            EditorGUIUtility.TrTextContent("Split 3")
        };
        private readonly GUIContent[] m_BorderLabels =
        {
            EditorGUIUtility.TrTextContent("Border 1"),
            EditorGUIUtility.TrTextContent("Border 2"),
            EditorGUIUtility.TrTextContent("Border 3"),
            EditorGUIUtility.TrTextContent("Border 4")
        };

        private readonly string[] m_CascadeOrder =
        {
            "first",
            "second",
            "third",
            "fourth"
        };

        private SerializedDataParameter m_EnableCSM;
        private SerializedDataParameter m_EnableVirtualShadowMapPrototype;
        private SerializedDataParameter m_VirtualShadowMapLocalLights;
        private SerializedDataParameter m_VirtualShadowMapLocalResolution;
        private SerializedDataParameter m_VirtualShadowMapResolutionLodBiasLocal;
        private SerializedDataParameter m_VirtualShadowMapDistantLightPixelThreshold;
        private SerializedDataParameter m_VirtualShadowMapDistantLightRefreshBudget;
        private SerializedDataParameter m_VirtualShadowMapLocalFinePageQuotaRatio;
        private SerializedDataParameter m_VirtualShadowMapLocalFullFaceBudget;
        private SerializedDataParameter m_VirtualShadowMapResolution;
        private SerializedDataParameter m_VirtualShadowMapPhysicalPageBudget;
        private SerializedDataParameter m_VirtualShadowMapLastLevel;
        private SerializedDataParameter m_VirtualShadowMapFirstLevel;
        private SerializedDataParameter m_VirtualShadowMapZRangeScale;
        private SerializedDataParameter m_VirtualShadowMapThrottleLoadBudget;
        private SerializedDataParameter m_VirtualShadowMapThrottleHistoryWeight;
        private SerializedDataParameter m_VirtualShadowMapThrottleMaxBias;
        private SerializedDataParameter m_VirtualShadowMapResolutionLodBias;
        private SerializedDataParameter m_VirtualShadowMapSMRTRayLengthScale;
        private SerializedDataParameter m_VirtualShadowMapSMRTExtrapolateMaxSlope;
        private SerializedDataParameter m_VirtualShadowMapSMRTTexelDitherScale;
        private SerializedDataParameter m_VirtualShadowMapSMRTAdaptiveRayCount;
        private SerializedDataParameter m_VirtualShadowMapSMRT;
        private SerializedDataParameter m_VirtualShadowMapPCF;
        private SerializedDataParameter m_VirtualShadowMapSMRTTemporalDenoise;
        private SerializedDataParameter m_VirtualShadowMapSMRTJointSampling;
        private SerializedDataParameter m_VirtualShadowMapSMRTAdaptiveRays;
        private SerializedDataParameter m_VirtualShadowMapSMRTRayCount;
        private SerializedDataParameter m_VirtualShadowMapSMRTSamplesPerRay;
        private SerializedDataParameter m_VirtualShadowMapSMRTRayCountLocal;
        private SerializedDataParameter m_VirtualShadowMapSMRTSamplesPerRayLocal;
        private SerializedDataParameter m_VirtualShadowMapSMRTMaxRayLength;
        private SerializedDataParameter m_CascadeCount;
        private SerializedDataParameter m_MaxShadowDistance;
        private SerializedDataParameter m_ScreenSpaceShadowDenoise;
        private SerializedDataParameter m_CascadeSplit1;
        private SerializedDataParameter m_CascadeSplit2;
        private SerializedDataParameter m_CascadeSplit3;
        private SerializedDataParameter m_CascadeBorder1;
        private SerializedDataParameter m_CascadeBorder2;
        private SerializedDataParameter m_CascadeBorder3;
        private SerializedDataParameter m_CascadeBorder4;

        private EditorPrefBoolFlags<WorkingUnit> m_WorkingUnitState;

        public VirtualShadowMapVolumeEditor()
        {
            const string key = "VividRP:VirtualShadowMapVolumeEditor:WorkingUnit";
            m_WorkingUnitState = new EditorPrefBoolFlags<WorkingUnit>(key);
        }

        public override void OnEnable()
        {
            var fetcher = new PropertyFetcher<VirtualShadowMapVolume>(serializedObject);
            m_EnableCSM = Unpack(fetcher.Find(x => x.enableCSM));
            m_EnableVirtualShadowMapPrototype = Unpack(fetcher.Find(x => x.enableVirtualShadowMapPrototype));
            m_VirtualShadowMapLocalLights = Unpack(fetcher.Find(x => x.virtualShadowMapLocalLights));
            m_VirtualShadowMapLocalResolution = Unpack(fetcher.Find(x => x.virtualShadowMapLocalResolution));
            m_VirtualShadowMapResolutionLodBiasLocal = Unpack(fetcher.Find(x => x.virtualShadowMapResolutionLodBiasLocal));
            m_VirtualShadowMapDistantLightPixelThreshold = Unpack(fetcher.Find(x => x.virtualShadowMapDistantLightPixelThreshold));
            m_VirtualShadowMapDistantLightRefreshBudget = Unpack(fetcher.Find(x => x.virtualShadowMapDistantLightRefreshBudget));
            m_VirtualShadowMapLocalFinePageQuotaRatio = Unpack(fetcher.Find(x => x.virtualShadowMapLocalFinePageQuotaRatio));
            m_VirtualShadowMapLocalFullFaceBudget = Unpack(fetcher.Find(x => x.virtualShadowMapLocalFullFaceBudget));
            m_VirtualShadowMapResolution = Unpack(fetcher.Find(x => x.virtualShadowMapResolution));
            m_VirtualShadowMapPhysicalPageBudget = Unpack(fetcher.Find(x => x.virtualShadowMapPhysicalPageBudget));
            m_VirtualShadowMapLastLevel = Unpack(fetcher.Find(x => x.virtualShadowMapClipmapLastLevel));
            m_VirtualShadowMapZRangeScale = Unpack(fetcher.Find(x => x.virtualShadowMapClipmapZRangeScale));
            m_VirtualShadowMapFirstLevel = Unpack(fetcher.Find(x => x.virtualShadowMapClipmapFirstLevel));
            m_VirtualShadowMapThrottleLoadBudget = Unpack(fetcher.Find(x => x.virtualShadowMapThrottleLoadBudget));
            m_VirtualShadowMapThrottleHistoryWeight = Unpack(fetcher.Find(x => x.virtualShadowMapThrottleHistoryWeight));
            m_VirtualShadowMapThrottleMaxBias = Unpack(fetcher.Find(x => x.virtualShadowMapThrottleMaxBias));
            m_VirtualShadowMapResolutionLodBias = Unpack(fetcher.Find(x => x.virtualShadowMapResolutionLodBias));
            m_VirtualShadowMapSMRTRayLengthScale = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTRayLengthScale));
            m_VirtualShadowMapSMRTExtrapolateMaxSlope = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTExtrapolateMaxSlope));
            m_VirtualShadowMapSMRTTexelDitherScale = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTTexelDitherScale));
            m_VirtualShadowMapSMRTAdaptiveRayCount = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTAdaptiveRayCount));
            m_VirtualShadowMapSMRT = Unpack(fetcher.Find(x => x.virtualShadowMapSMRT));
            m_VirtualShadowMapPCF = Unpack(fetcher.Find(x => x.virtualShadowMapPCF));
            m_VirtualShadowMapSMRTTemporalDenoise = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTTemporalDenoise));
            m_VirtualShadowMapSMRTJointSampling = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTJointSampling));
            m_VirtualShadowMapSMRTAdaptiveRays = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTAdaptiveRays));
            m_VirtualShadowMapSMRTRayCount = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTRayCount));
            m_VirtualShadowMapSMRTSamplesPerRay = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTSamplesPerRay));
            m_VirtualShadowMapSMRTRayCountLocal = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTRayCountLocal));
            m_VirtualShadowMapSMRTSamplesPerRayLocal = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTSamplesPerRayLocal));
            m_VirtualShadowMapSMRTMaxRayLength = Unpack(fetcher.Find(x => x.virtualShadowMapSMRTMaxRayLength));
            m_CascadeCount = Unpack(fetcher.Find(x => x.cascadeCount));
            m_MaxShadowDistance = Unpack(fetcher.Find(x => x.maxShadowDistance));
            m_ScreenSpaceShadowDenoise = Unpack(fetcher.Find(x => x.screenSpaceShadowDenoise));
            m_CascadeSplit1 = Unpack(fetcher.Find(x => x.cascadeSplit1));
            m_CascadeSplit2 = Unpack(fetcher.Find(x => x.cascadeSplit2));
            m_CascadeSplit3 = Unpack(fetcher.Find(x => x.cascadeSplit3));
            m_CascadeBorder1 = Unpack(fetcher.Find(x => x.cascadeBorder1));
            m_CascadeBorder2 = Unpack(fetcher.Find(x => x.cascadeBorder2));
            m_CascadeBorder3 = Unpack(fetcher.Find(x => x.cascadeBorder3));
            m_CascadeBorder4 = Unpack(fetcher.Find(x => x.cascadeBorder4));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_EnableCSM, s_StateLabel);
            PropertyField(m_VirtualShadowMapLocalLights);
            PropertyField(m_VirtualShadowMapLocalResolution);
            PropertyField(m_VirtualShadowMapResolutionLodBiasLocal);
            PropertyField(m_VirtualShadowMapDistantLightPixelThreshold);
            PropertyField(m_VirtualShadowMapDistantLightRefreshBudget);
            PropertyField(m_VirtualShadowMapLocalFinePageQuotaRatio);
            PropertyField(m_VirtualShadowMapLocalFullFaceBudget);
            PropertyField(m_VirtualShadowMapResolution);
            PropertyField(m_VirtualShadowMapPhysicalPageBudget);
            PropertyField(m_VirtualShadowMapFirstLevel);
            PropertyField(m_VirtualShadowMapLastLevel);
            PropertyField(m_VirtualShadowMapZRangeScale);
            PropertyField(m_VirtualShadowMapResolutionLodBias);
            PropertyField(m_VirtualShadowMapThrottleLoadBudget);
            PropertyField(m_VirtualShadowMapThrottleHistoryWeight);
            PropertyField(m_VirtualShadowMapThrottleMaxBias);
            PropertyField(m_VirtualShadowMapSMRT);
            PropertyField(m_VirtualShadowMapPCF, s_VirtualShadowMapPCFLabel);
            PropertyField(m_VirtualShadowMapSMRTAdaptiveRays);
            PropertyField(m_VirtualShadowMapSMRTRayCount);
            PropertyField(m_VirtualShadowMapSMRTSamplesPerRay);
            PropertyField(m_VirtualShadowMapSMRTRayCountLocal);
            PropertyField(m_VirtualShadowMapSMRTSamplesPerRayLocal);
            PropertyField(m_VirtualShadowMapSMRTAdaptiveRayCount);
            PropertyField(m_VirtualShadowMapSMRTTexelDitherScale);
            PropertyField(m_VirtualShadowMapSMRTExtrapolateMaxSlope);
            PropertyField(m_VirtualShadowMapSMRTRayLengthScale);
            PropertyField(m_MaxShadowDistance, s_MaxShadowDistanceLabel);
            PropertyField(m_ScreenSpaceShadowDenoise, s_ScreenSpaceShadowDenoiseLabel);
            PropertyField(m_VirtualShadowMapSMRTTemporalDenoise, s_VirtualShadowMapTemporalDenoiseLabel);

            DrawSectionHeader("Per Light");
            EditorGUILayout.HelpBox(
                "Virtual Shadow Maps (VSM) is VividRP's unified shadow path for Directional, Point, Spot, and Area lights. Shadow resolution, angular diameter, depth bias, normal bias, and slope bias are configured on each shadow-casting light.",
                MessageType.Info);
        }

        private void DrawWorkingUnitField()
        {
            var rect = EditorGUILayout.GetControlRect();
            EditorGUI.BeginChangeCheck();
            var selected = (WorkingUnit)EditorGUI.EnumPopup(rect, s_WorkingUnitLabel, m_WorkingUnitState.value);
            if (EditorGUI.EndChangeCheck())
                m_WorkingUnitState.value = selected;
        }

        private void DrawCascadeSplitField(SerializedDataParameter[] splitParameters, int splitIndex, int activeSplitCount)
        {
            var parameter = splitParameters[splitIndex];
            var label = m_SplitLabels[splitIndex];
            var title = EditorGUIUtility.TrTextContent(label.text, BuildSplitTooltip(splitIndex));

            using (var scope = new OverridablePropertyScope(parameter, title, this))
            {
                if (!scope.displayed)
                    return;

                var maxDisplayValue = GetSplitDisplayMaximum();
                var previousSplit = splitIndex == 0 ? 0.0f : splitParameters[splitIndex - 1].value.floatValue;
                var nextSplit = splitIndex + 1 < activeSplitCount
                    ? splitParameters[splitIndex + 1].value.floatValue
                    : 1.0f;

                var minDisplayValue = previousSplit * maxDisplayValue;
                var currentDisplayValue = parameter.value.floatValue * maxDisplayValue;
                var maxAllowedDisplayValue = nextSplit * maxDisplayValue;

                var oldMixedValue = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = parameter.value.hasMultipleDifferentValues;

                var rect = EditorGUILayout.GetControlRect();
                EditorGUI.BeginProperty(rect, title, parameter.value);
                EditorGUI.BeginChangeCheck();
                var displayValue = EditorGUI.Slider(rect, title, currentDisplayValue, minDisplayValue, maxAllowedDisplayValue);
                if (EditorGUI.EndChangeCheck())
                {
                    parameter.value.floatValue = Mathf.Clamp01(displayValue / Mathf.Max(maxDisplayValue, 1e-5f));
                    NormalizeCascadeSplitOrdering();
                }
                EditorGUI.EndProperty();

                EditorGUI.showMixedValue = oldMixedValue;
            }
        }

        private void DrawCascadeBorderField(
            SerializedDataParameter[] borderParameters,
            SerializedDataParameter[] splitParameters,
            int borderIndex,
            int cascadeCount)
        {
            var parameter = borderParameters[borderIndex];
            var label = m_BorderLabels[borderIndex];
            var title = EditorGUIUtility.TrTextContent(label.text, BuildBorderTooltip(borderIndex, cascadeCount));

            using (var scope = new OverridablePropertyScope(parameter, title, this))
            {
                if (!scope.displayed)
                    return;

                var maxDisplayValue = GetBorderDisplayMaximum(splitParameters, borderIndex, cascadeCount);
                var currentDisplayValue = parameter.value.floatValue * maxDisplayValue;

                var oldMixedValue = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = parameter.value.hasMultipleDifferentValues;

                var rect = EditorGUILayout.GetControlRect();
                EditorGUI.BeginProperty(rect, title, parameter.value);
                EditorGUI.BeginChangeCheck();
                var displayValue = EditorGUI.Slider(rect, title, currentDisplayValue, 0.0f, maxDisplayValue);
                if (EditorGUI.EndChangeCheck())
                    parameter.value.floatValue = Mathf.Clamp01(displayValue / Mathf.Max(maxDisplayValue, 1e-5f));
                EditorGUI.EndProperty();

                EditorGUI.showMixedValue = oldMixedValue;
            }
        }

        private void DrawCascadePreview()
        {
            if (m_CascadeCount.value.hasMultipleDifferentValues || m_MaxShadowDistance.value.hasMultipleDifferentValues)
            {
                EditorGUILayout.HelpBox(
                    "Cascade preview is hidden while editing multiple volumes with different cascade settings.",
                    MessageType.Info);
                return;
            }

            EditorGUILayout.Space();
            GUILayout.Label("Cascade splits", GUILayout.Height(EditorGUIUtility.singleLineHeight + 4));

            DrawShadowCascades(GetCascadeCount(), m_WorkingUnitState.value == WorkingUnit.Metric, GetMaxShadowDistance());
        }

        private void DrawShadowCascades(int cascadeCount, bool useMetric, float baseMetric)
        {
            var cascades = new ShadowCascadeGUI.Cascade[cascadeCount];
            var splitParameters = GetCascadeSplitParameters();
            var borderParameters = GetCascadeBorderParameters();

            float lastCascadePartitionSplit = 0.0f;
            for (var i = 0; i < cascadeCount - 1; ++i)
            {
                cascades[i] = new ShadowCascadeGUI.Cascade
                {
                    size = i == 0
                        ? splitParameters[i].value.floatValue
                        : splitParameters[i].value.floatValue - lastCascadePartitionSplit,
                    borderSize = borderParameters[i].value.floatValue,
                    cascadeHandleState = splitParameters[i].overrideState.boolValue
                        ? ShadowCascadeGUI.HandleState.Enabled
                        : ShadowCascadeGUI.HandleState.Disabled,
                    borderHandleState = borderParameters[i].overrideState.boolValue
                        ? ShadowCascadeGUI.HandleState.Enabled
                        : ShadowCascadeGUI.HandleState.Disabled,
                };

                lastCascadePartitionSplit = splitParameters[i].value.floatValue;
            }

            var lastCascade = cascadeCount - 1;
            cascades[lastCascade] = new ShadowCascadeGUI.Cascade
            {
                size = lastCascade == 0 ? 1.0f : 1.0f - splitParameters[lastCascade - 1].value.floatValue,
                borderSize = borderParameters[lastCascade].value.floatValue,
                cascadeHandleState = ShadowCascadeGUI.HandleState.Hidden,
                borderHandleState = borderParameters[lastCascade].overrideState.boolValue
                    ? ShadowCascadeGUI.HandleState.Enabled
                    : ShadowCascadeGUI.HandleState.Disabled,
            };

            EditorGUI.BeginChangeCheck();
            ShadowCascadeGUI.DrawCascades(ref cascades, useMetric, baseMetric);
            if (EditorGUI.EndChangeCheck())
            {
                float accumulatedSplit = 0.0f;
                for (var i = 0; i < cascadeCount - 1; ++i)
                {
                    accumulatedSplit += cascades[i].size;
                    splitParameters[i].value.floatValue = Mathf.Clamp01(accumulatedSplit);
                }

                for (var i = 0; i < cascadeCount; ++i)
                    borderParameters[i].value.floatValue = Mathf.Clamp01(cascades[i].borderSize);

                NormalizeCascadeSplitOrdering();
            }
        }

        private void NormalizeCascadeSplitOrdering()
        {
            m_CascadeSplit1.value.floatValue = Mathf.Clamp01(m_CascadeSplit1.value.floatValue);
            m_CascadeSplit2.value.floatValue = Mathf.Max(m_CascadeSplit1.value.floatValue, Mathf.Clamp01(m_CascadeSplit2.value.floatValue));
            m_CascadeSplit3.value.floatValue = Mathf.Max(m_CascadeSplit2.value.floatValue, Mathf.Clamp01(m_CascadeSplit3.value.floatValue));
        }

        private int GetCascadeCount()
        {
            return Mathf.Clamp(m_CascadeCount.value.intValue, 1, VirtualShadowMapVolume.DefaultCascadeCount);
        }

        private float GetMaxShadowDistance()
        {
            return Mathf.Max(0.01f, m_MaxShadowDistance.value.floatValue);
        }

        private float GetSplitDisplayMaximum()
        {
            return m_WorkingUnitState.value == WorkingUnit.Metric ? GetMaxShadowDistance() : 100.0f;
        }

        private SerializedDataParameter[] GetCascadeSplitParameters()
        {
            return new[]
            {
                m_CascadeSplit1,
                m_CascadeSplit2,
                m_CascadeSplit3
            };
        }

        private SerializedDataParameter[] GetCascadeBorderParameters()
        {
            return new[]
            {
                m_CascadeBorder1,
                m_CascadeBorder2,
                m_CascadeBorder3,
                m_CascadeBorder4
            };
        }

        private string BuildSplitTooltip(int splitIndex)
        {
            var useMetric = m_WorkingUnitState.value == WorkingUnit.Metric;
            return useMetric
                ? $"Distance from the camera (in meters) to the {m_CascadeOrder[splitIndex]} cascade split."
                : $"Distance from the camera (as a percentage of Max Distance) to the {m_CascadeOrder[splitIndex]} cascade split.";
        }

        private string BuildBorderTooltip(int borderIndex, int cascadeCount)
        {
            var useMetric = m_WorkingUnitState.value == WorkingUnit.Metric;
            var cascadeName = borderIndex == cascadeCount - 1 ? "last" : m_CascadeOrder[borderIndex];
            return useMetric
                ? $"Border size at the end of the {cascadeName} cascade (in meters)."
                : $"Border size at the end of the {cascadeName} cascade (as a percentage of that cascade range).";
        }

        private float GetBorderDisplayMaximum(SerializedDataParameter[] splitParameters, int borderIndex, int cascadeCount)
        {
            if (m_WorkingUnitState.value != WorkingUnit.Metric)
                return 100.0f;

            float previousSplit = borderIndex == 0 ? 0.0f : splitParameters[borderIndex - 1].value.floatValue;
            float nextSplit = borderIndex < cascadeCount - 1
                ? splitParameters[borderIndex].value.floatValue
                : 1.0f;
            return Mathf.Max((nextSplit - previousSplit) * GetMaxShadowDistance(), 1e-5f);
        }

        private static void DrawSectionHeader(string title)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }
    }

    internal sealed class VirtualShadowMapSceneBuildValidator
        : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null || !IsVirtualShadowMapConfigured(scene))
                return;

            if (TryValidateScene(scene, out VirtualShadowMapUnityCasterFailure failure))
                return;

            string scenePath = string.IsNullOrEmpty(scene.path)
                ? scene.name
                : scene.path;
            throw new BuildFailedException(
                $"VSM Unity caster validation failed in scene '{scenePath}'. {VirtualShadowMapUnityCasterCompatibility.FormatFailure(failure)}");
        }

        internal static bool TryValidateScene(
            Scene scene,
            out VirtualShadowMapUnityCasterFailure failure)
        {
            failure = default;
            if (!scene.IsValid() || !scene.isLoaded)
                return true;

            GameObject[] roots = scene.GetRootGameObjects();
            for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
            {
                Renderer[] renderers = roots[rootIndex]
                    .GetComponentsInChildren<Renderer>(includeInactive: true);
                for (int rendererIndex = 0;
                     rendererIndex < renderers.Length;
                     rendererIndex++)
                {
                    if (!VirtualShadowMapUnityCasterCompatibility.TryValidateRenderer(
                            renderers[rendererIndex],
                            activeOnly: false,
                            out failure))
                    {
                        return false;
                    }
                }

                Terrain[] terrains = roots[rootIndex]
                    .GetComponentsInChildren<Terrain>(includeInactive: true);
                for (int terrainIndex = 0;
                     terrainIndex < terrains.Length;
                     terrainIndex++)
                {
                    if (!VirtualShadowMapUnityCasterCompatibility.TryValidateTerrain(
                            terrains[terrainIndex],
                            activeOnly: false,
                            out failure))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        internal static bool IsVirtualShadowMapConfigured(Scene scene)
        {
            if (ProfileEnablesVirtualShadowMap(
                    VividVolumeManagerUtility.GetDefaultVolumeProfile(),
                    requireOverride: false))
            {
                return true;
            }

            if (!scene.IsValid() || !scene.isLoaded)
                return false;

            GameObject[] roots = scene.GetRootGameObjects();
            for (int rootIndex = 0; rootIndex < roots.Length; rootIndex++)
            {
                Volume[] volumes = roots[rootIndex]
                    .GetComponentsInChildren<Volume>(includeInactive: true);
                for (int volumeIndex = 0;
                     volumeIndex < volumes.Length;
                     volumeIndex++)
                {
                    Volume volume = volumes[volumeIndex];
                    if (volume == null
                        || !volume.enabled
                        || volume.gameObject == null
                        || !volume.gameObject.activeInHierarchy)
                    {
                        continue;
                    }

                    if (ProfileEnablesVirtualShadowMap(
                            volume.sharedProfile,
                            requireOverride: true))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static bool ProfileEnablesVirtualShadowMap(
            VolumeProfile profile,
            bool requireOverride)
        {
            if (profile == null
                || !profile.TryGet(out VirtualShadowMapVolume settings)
                || settings == null
                || !settings.active)
            {
                return false;
            }

            bool directionalOn = settings.enableCSM.value && (!requireOverride || settings.enableCSM.overrideState);
            bool localOn = settings.virtualShadowMapLocalLights.value && (!requireOverride || settings.virtualShadowMapLocalLights.overrideState);
            bool legacyVsmOn = settings.enableVirtualShadowMapPrototype.value && (!requireOverride || settings.enableVirtualShadowMapPrototype.overrideState);
            return directionalOn || localOn || legacyVsmOn;
        }
    }
}
