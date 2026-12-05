using System;
using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividLocalVolumetricFogBlendingMode
    {
        Overwrite = 0,
        Additive = 1,
        Multiply = 2,
        Min = 3,
        Max = 4
    }

    public enum VividLocalVolumetricFogFalloffMode
    {
        Linear = 0,
        Exponential = 1
    }

    public enum VividLocalVolumetricFogMaskMode
    {
        Texture = 0,
        Material = 1,
        None = 2
    }

    public enum VividLocalVolumetricFogScaleMode
    {
        Transform = 0,
        Size = 1
    }

    [Serializable]
    public struct VividLocalVolumetricFogArtistParameters
    {
        internal const float MinimumFogDistance = 0.05f;
        private const float MinimumVolumeSize = 0.00001f;

        public Color albedo;
        [Min(MinimumFogDistance)] public float meanFreePath;
        public VividLocalVolumetricFogBlendingMode blendingMode;
        public int priority;
        [Range(-1.0f, 1.0f)] public float anisotropy;
        public Texture3D volumeMask;
        public Material materialMask;
        public Vector3 textureScrollingSpeed;
        public Vector3 textureTiling;
        [Min(0.0f)] public Vector3 positiveFade;
        [Min(0.0f)] public Vector3 negativeFade;
        [SerializeField] internal float m_EditorUniformFade;
        [SerializeField] internal Vector3 m_EditorPositiveFade;
        [SerializeField] internal Vector3 m_EditorNegativeFade;
        [SerializeField] internal bool m_EditorAdvancedFade;
        public VividLocalVolumetricFogScaleMode scaleMode;
        public Vector3 size;
        public bool invertFade;
        [Min(0.0f)] public float distanceFadeStart;
        [Min(0.0f)] public float distanceFadeEnd;
        public Vector3 textureOffset;
        public VividLocalVolumetricFogFalloffMode falloffMode;
        public VividLocalVolumetricFogMaskMode maskMode;

        public static VividLocalVolumetricFogArtistParameters CreateDefault()
        {
            return new VividLocalVolumetricFogArtistParameters
            {
                albedo = Color.white,
                meanFreePath = 50.0f,
                blendingMode = VividLocalVolumetricFogBlendingMode.Additive,
                priority = 0,
                anisotropy = 0.0f,
                volumeMask = null,
                materialMask = null,
                textureScrollingSpeed = Vector3.zero,
                textureTiling = Vector3.one,
                positiveFade = Vector3.one * 0.1f,
                negativeFade = Vector3.one * 0.1f,
                m_EditorUniformFade = 0.1f,
                m_EditorPositiveFade = Vector3.one * 0.1f,
                m_EditorNegativeFade = Vector3.one * 0.1f,
                m_EditorAdvancedFade = false,
                scaleMode = VividLocalVolumetricFogScaleMode.Transform,
                size = Vector3.one,
                invertFade = false,
                distanceFadeStart = 10000.0f,
                distanceFadeEnd = 10000.0f,
                textureOffset = Vector3.zero,
                falloffMode = VividLocalVolumetricFogFalloffMode.Linear,
                maskMode = VividLocalVolumetricFogMaskMode.Texture
            };
        }

        public void Validate()
        {
            albedo.r = Mathf.Clamp01(albedo.r);
            albedo.g = Mathf.Clamp01(albedo.g);
            albedo.b = Mathf.Clamp01(albedo.b);
            albedo.a = 1.0f;
            meanFreePath = Mathf.Max(meanFreePath, MinimumFogDistance);
            anisotropy = Mathf.Clamp(anisotropy, -1.0f, 1.0f);
            positiveFade = Max(positiveFade, Vector3.zero);
            negativeFade = Max(negativeFade, Vector3.zero);
            size = Max(size, new Vector3(0.001f, 0.001f, 0.001f));
            distanceFadeStart = Mathf.Max(distanceFadeStart, 0.0f);
            distanceFadeEnd = Mathf.Max(distanceFadeStart, distanceFadeEnd);
            textureTiling = Max(textureTiling, Vector3.zero);
        }

        internal Vector3 GetScattering(float extinction)
        {
            return new Vector3(albedo.r * extinction, albedo.g * extinction, albedo.b * extinction);
        }

        internal void ApplyEditorFade(Vector3 volumeSize)
        {
            volumeSize = Max(volumeSize, Vector3.one * MinimumVolumeSize);
            m_EditorUniformFade = Mathf.Max(m_EditorUniformFade, 0.0f);

            if (m_EditorAdvancedFade)
            {
                m_EditorPositiveFade = Clamp01(m_EditorPositiveFade);
                m_EditorNegativeFade = Clamp01(m_EditorNegativeFade);
                ClampCombinedEditorFade(ref m_EditorPositiveFade, ref m_EditorNegativeFade);
                positiveFade = m_EditorPositiveFade;
                negativeFade = m_EditorNegativeFade;
            }
            else
            {
                m_EditorUniformFade = Mathf.Min(m_EditorUniformFade, MinComponent(volumeSize) * 0.5f);
                positiveFade = negativeFade = ComputeNormalizedFadeFromUniform(m_EditorUniformFade, volumeSize);
            }

            Validate();
        }

        internal void InitializeEditorFadeFromRuntime(Vector3 volumeSize)
        {
            volumeSize = Max(volumeSize, Vector3.one * MinimumVolumeSize);
            m_EditorPositiveFade = Max(positiveFade, Vector3.zero);
            m_EditorNegativeFade = Max(negativeFade, Vector3.zero);
            ClampCombinedEditorFade(ref m_EditorPositiveFade, ref m_EditorNegativeFade);

            m_EditorUniformFade = ComputeUniformFadeDistance(m_EditorPositiveFade, m_EditorNegativeFade, volumeSize);
            m_EditorAdvancedFade = !CanRepresentRuntimeFadeAsUniform(
                m_EditorPositiveFade,
                m_EditorNegativeFade,
                volumeSize,
                m_EditorUniformFade);
        }

        internal static Vector3 ComputeNormalizedFadeFromUniform(float uniformFade, Vector3 volumeSize)
        {
            return new Vector3(
                volumeSize.x > MinimumVolumeSize ? uniformFade / volumeSize.x : 0.0f,
                volumeSize.y > MinimumVolumeSize ? uniformFade / volumeSize.y : 0.0f,
                volumeSize.z > MinimumVolumeSize ? uniformFade / volumeSize.z : 0.0f);
        }

        internal static Vector3 RescaleNormalizedFade(Vector3 normalizedFade, Vector3 previousSize, Vector3 newSize)
        {
            return new Vector3(
                newSize.x > MinimumVolumeSize ? normalizedFade.x * previousSize.x / newSize.x : 0.0f,
                newSize.y > MinimumVolumeSize ? normalizedFade.y * previousSize.y / newSize.y : 0.0f,
                newSize.z > MinimumVolumeSize ? normalizedFade.z * previousSize.z / newSize.z : 0.0f);
        }

        internal static void ClampCombinedEditorFade(ref Vector3 positiveFade, ref Vector3 negativeFade)
        {
            positiveFade = Clamp01(positiveFade);
            negativeFade = Clamp01(negativeFade);

            ClampCombinedAxis(ref positiveFade.x, ref negativeFade.x);
            ClampCombinedAxis(ref positiveFade.y, ref negativeFade.y);
            ClampCombinedAxis(ref positiveFade.z, ref negativeFade.z);
        }

        private static bool CanRepresentRuntimeFadeAsUniform(
            Vector3 positiveFade,
            Vector3 negativeFade,
            Vector3 volumeSize,
            float uniformFade)
        {
            return Approximately(positiveFade.x * volumeSize.x, uniformFade)
                && Approximately(positiveFade.y * volumeSize.y, uniformFade)
                && Approximately(positiveFade.z * volumeSize.z, uniformFade)
                && Approximately(negativeFade.x * volumeSize.x, uniformFade)
                && Approximately(negativeFade.y * volumeSize.y, uniformFade)
                && Approximately(negativeFade.z * volumeSize.z, uniformFade);
        }

        private static float ComputeUniformFadeDistance(
            Vector3 positiveFade,
            Vector3 negativeFade,
            Vector3 volumeSize)
        {
            var distance = Mathf.Min(
                positiveFade.x * volumeSize.x,
                positiveFade.y * volumeSize.y,
                positiveFade.z * volumeSize.z,
                negativeFade.x * volumeSize.x,
                negativeFade.y * volumeSize.y,
                negativeFade.z * volumeSize.z);

            return Mathf.Max(distance, 0.0f);
        }

        private static void ClampCombinedAxis(ref float positive, ref float negative)
        {
            var combined = positive + negative;
            if (combined <= 1.0f)
                return;

            var overValue = (combined - 1.0f) * 0.5f;
            positive -= overValue;
            negative -= overValue;

            if (positive < 0.0f)
            {
                negative += positive;
                positive = 0.0f;
            }

            if (negative < 0.0f)
            {
                positive += negative;
                negative = 0.0f;
            }
        }

        private static Vector3 Clamp01(Vector3 value)
        {
            return new Vector3(
                Mathf.Clamp01(value.x),
                Mathf.Clamp01(value.y),
                Mathf.Clamp01(value.z));
        }

        private static float MinComponent(Vector3 value)
        {
            return Mathf.Min(value.x, value.y, value.z);
        }

        private static bool Approximately(float a, float b)
        {
            return Mathf.Abs(a - b) <= 0.0001f;
        }

        private static Vector3 Max(Vector3 value, Vector3 minimum)
        {
            return new Vector3(
                Mathf.Max(value.x, minimum.x),
                Mathf.Max(value.y, minimum.y),
                Mathf.Max(value.z, minimum.z));
        }
    }

    [ExecuteAlways]
    [AddComponentMenu("VividRP/Deprecated (Legacy HDRP)/Local Volumetric Fog")]
    [Icon("Packages/com.unity.render-pipelines.core/Editor/Icons/Processed/LocalVolumetricFog Icon.asset")]
    public sealed class VividLocalVolumetricFog : MonoBehaviour, IBoundProxyProvider, IBoundProxyWorldDataProvider, ISerializationCallbackReceiver
    {
        private const int CurrentSerializationVersion = 2;
        private const int LegacySerializationVersion = 0;
        private const int EditorFadeSerializationVersion = 2;
        private static readonly Vector3 k_MinimumBoxSize = new(0.001f, 0.001f, 0.001f);

        [SerializeField]
        private BoundProxyShape m_BoundProxy = CreateDefaultBoundProxy();

        [SerializeField]
        private int m_SerializationVersion = CurrentSerializationVersion;

        [SerializeField]
        private VividLocalVolumetricFogArtistParameters m_Parameters =
            VividLocalVolumetricFogArtistParameters.CreateDefault();

        public VividLocalVolumetricFogArtistParameters parameters
        {
            get => m_Parameters;
            set
            {
                m_Parameters = value;
                m_Parameters.Validate();
                m_Parameters.InitializeEditorFadeFromRuntime(GetFogSize(BoundProxyShape));
            }
        }

        public bool IsActive()
        {
            return isActiveAndEnabled
                && m_Parameters.meanFreePath > 0.0f
                && GetFogSize(BoundProxyShape).sqrMagnitude > 0.0f;
        }

        public Bounds GetBounds()
        {
            return transform.CalculateWorldAabb(BoundProxyShape);
        }

        public BoundProxyFeature BoundProxyFeature => BoundProxyFeature.LocalVolumetricFog;

        public bool IsBoundProxyActive => isActiveAndEnabled;

        public Transform BoundProxyTransform => transform;

        public BoundProxyShape BoundProxyShape
        {
            get
            {
                BoundProxyShape shape = m_BoundProxy;
                shape.shape = BoundProxyShapeType.Box;
                shape.Sanitize();
                shape.size = Max(shape.GetSanitizedSize(), k_MinimumBoxSize);
                shape.radius = 0.0f;
                return shape;
            }
        }

        private void OnEnable()
        {
            m_Parameters.Validate();
            ValidateBoundProxy();
        }

        private void OnValidate()
        {
            ValidateBoundProxy();
            m_Parameters.ApplyEditorFade(GetSerializedVolumeSizeForEditorFade());
        }

        public bool TryCreateBoundProxyWorldData(out BoundProxyWorldData worldData)
        {
            if (!IsBoundProxyActive)
            {
                worldData = default;
                return false;
            }

            worldData = transform.CreateWorldData(
                BoundProxyFeature,
                BoundProxyShape,
                transform.GetEntityId());
            return true;
        }

        public void OnBeforeSerialize()
        {
            m_SerializationVersion = CurrentSerializationVersion;
        }

        public void OnAfterDeserialize()
        {
            if (m_SerializationVersion <= LegacySerializationVersion)
            {
                var legacyBlendMode = (int)m_Parameters.blendingMode;
                m_Parameters.blendingMode = legacyBlendMode switch
                {
                    0 => VividLocalVolumetricFogBlendingMode.Additive,
                    1 => VividLocalVolumetricFogBlendingMode.Overwrite,
                    _ => m_Parameters.blendingMode
                };

                var legacyMaskMode = (int)m_Parameters.maskMode;
                m_Parameters.maskMode = legacyMaskMode switch
                {
                    0 => VividLocalVolumetricFogMaskMode.None,
                    1 => VividLocalVolumetricFogMaskMode.Texture,
                    _ => m_Parameters.maskMode
                };
            }

            if (m_SerializationVersion < EditorFadeSerializationVersion)
            {
                m_Parameters.InitializeEditorFadeFromRuntime(GetSerializedVolumeSizeForEditorFade());
            }

            m_SerializationVersion = CurrentSerializationVersion;
        }

        private static BoundProxyShape CreateDefaultBoundProxy()
        {
            return new BoundProxyShape
            {
                shape = BoundProxyShapeType.Box,
                size = Vector3.one,
            };
        }

        private void ValidateBoundProxy()
        {
            if (m_BoundProxy.size.sqrMagnitude <= 0.0f)
            {
                m_BoundProxy.size = GetLegacyEffectiveSize();
            }

            m_BoundProxy.shape = BoundProxyShapeType.Box;
            m_BoundProxy.Sanitize();
            m_BoundProxy.size = Max(m_BoundProxy.GetSanitizedSize(), k_MinimumBoxSize);
            m_BoundProxy.radius = 0.0f;
        }

        private Vector3 GetLegacyEffectiveSize()
        {
            if (m_Parameters.scaleMode == VividLocalVolumetricFogScaleMode.Size)
                return Max(m_Parameters.size, k_MinimumBoxSize);

            var scale = transform.lossyScale;
            return Max(new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)), k_MinimumBoxSize);
        }

        private Vector3 GetSerializedVolumeSizeForEditorFade()
        {
            BoundProxyShape shape = m_BoundProxy;
            shape.Sanitize();
            Vector3 size = shape.GetSanitizedSize();
            if (size.sqrMagnitude <= 0.0f)
                size = m_Parameters.size.sqrMagnitude > 0.0f ? m_Parameters.size : Vector3.one;

            return Max(size, k_MinimumBoxSize);
        }

        private static Vector3 GetFogSize(BoundProxyShape shape)
        {
            return Max(shape.GetSanitizedSize(), k_MinimumBoxSize);
        }

        private static Vector3 Max(Vector3 value, Vector3 minimum)
        {
            return new Vector3(
                Mathf.Max(value.x, minimum.x),
                Mathf.Max(value.y, minimum.y),
                Mathf.Max(value.z, minimum.z));
        }
    }
}
