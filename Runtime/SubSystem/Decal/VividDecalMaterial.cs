using UnityEngine;
using Unity.Mathematics;

namespace VividRP.Runtime.SubSystem.Decal
{
    [CreateAssetMenu(fileName = "NewDecalMaterial", menuName = "VividRP/Decal Material")]
    public sealed class VividDecalMaterial : ScriptableObject
    {
        [Header("Blending & Channels")]
        [SerializeField] private VividDecalBlendMode m_BlendMode = VividDecalBlendMode.Standard;
        [SerializeField] private VividDecalChannelWriteMask m_ChannelWriteMask = VividDecalChannelWriteMask.DefaultPBR;
        [SerializeField] private byte m_DefaultDecalLayerMask = 0xFF;

        [Header("Surface Maps (ORM: R=AO, G=Roughness, B=Metallic)")]
        [SerializeField] private Color m_BaseColor = Color.white;
        [SerializeField] private Texture2D m_BaseColorMap;
        [SerializeField] private Texture2D m_NormalMap;
        [SerializeField, Range(0.0f, 4.0f)] private float m_NormalScale = 1.0f;
        [SerializeField] private Texture2D m_ORMMap;
        [SerializeField, Range(0.0f, 1.0f)] private float m_Metallic;
        [SerializeField, Range(0.0f, 1.0f)] private float m_Roughness = 0.5f;
        [SerializeField, Range(0.0f, 1.0f)] private float m_AOStrength = 1.0f;

        [Header("Emission & Wetness Coat")]
        [SerializeField, ColorUsage(false, true)] private Color m_EmissiveColor = Color.black;
        [SerializeField] private Texture2D m_EmissiveMap;
        [SerializeField, Min(0.0f)] private float m_EmissiveIntensity = 1.0f;
        [SerializeField, Range(0.0f, 1.0f)] private float m_WetnessCoatWeight;
        [SerializeField, Range(0.0f, 1.0f)] private float m_CoatRoughness = 0.05f;

        [Header("Projection & Attenuation")]
        [SerializeField] private Vector4 m_UVScaleBias = new(1.0f, 1.0f, 0.0f, 0.0f);
        [SerializeField, Range(0.0f, 0.5f)] private float m_EdgeBlendDistance;
        [SerializeField, Range(0.0f, 0.5f)] private float m_DepthFade = 0.15f;
        [SerializeField, Range(0.0f, 90.0f)] private float m_AngleFadeStartDegrees = 70.0f;
        [SerializeField, Range(0.0f, 90.0f)] private float m_AngleFadeEndDegrees = 88.0f;
        [SerializeField, Min(0.0f)] private float m_FadeStartDistance;
        [SerializeField, Min(0.0f)] private float m_FadeEndDistance;

        [System.NonSerialized] private uint m_ContentVersion = 1u;

        public uint ContentVersion => m_ContentVersion;

        public VividDecalBlendMode BlendMode
        {
            get => m_BlendMode;
            set { m_BlendMode = value; BumpVersion(); }
        }

        public VividDecalChannelWriteMask ChannelWriteMask
        {
            get => m_ChannelWriteMask;
            set { m_ChannelWriteMask = value; BumpVersion(); }
        }

        public byte DefaultDecalLayerMask
        {
            get => m_DefaultDecalLayerMask;
            set { m_DefaultDecalLayerMask = value; BumpVersion(); }
        }

        public Color BaseColor
        {
            get => m_BaseColor;
            set { m_BaseColor = value; BumpVersion(); }
        }

        public Texture2D BaseColorMap
        {
            get => m_BaseColorMap;
            set { m_BaseColorMap = value; BumpVersion(); }
        }

        public Texture2D NormalMap
        {
            get => m_NormalMap;
            set { m_NormalMap = value; BumpVersion(); }
        }

        public float NormalScale
        {
            get => m_NormalScale;
            set { m_NormalScale = Mathf.Clamp(value, 0.0f, 4.0f); BumpVersion(); }
        }

        public Texture2D ORMMap
        {
            get => m_ORMMap;
            set { m_ORMMap = value; BumpVersion(); }
        }

        public float Metallic
        {
            get => m_Metallic;
            set { m_Metallic = Mathf.Clamp01(value); BumpVersion(); }
        }

        public float Roughness
        {
            get => m_Roughness;
            set { m_Roughness = Mathf.Clamp01(value); BumpVersion(); }
        }

        public float AOStrength
        {
            get => m_AOStrength;
            set { m_AOStrength = Mathf.Clamp01(value); BumpVersion(); }
        }

        public Color EmissiveColor
        {
            get => m_EmissiveColor;
            set { m_EmissiveColor = value; BumpVersion(); }
        }

        public Texture2D EmissiveMap
        {
            get => m_EmissiveMap;
            set { m_EmissiveMap = value; BumpVersion(); }
        }

        public float EmissiveIntensity
        {
            get => m_EmissiveIntensity;
            set { m_EmissiveIntensity = Mathf.Max(0.0f, value); BumpVersion(); }
        }

        public float WetnessCoatWeight
        {
            get => m_WetnessCoatWeight;
            set { m_WetnessCoatWeight = Mathf.Clamp01(value); BumpVersion(); }
        }

        public float CoatRoughness
        {
            get => m_CoatRoughness;
            set { m_CoatRoughness = Mathf.Clamp01(value); BumpVersion(); }
        }

        public Vector4 UVScaleBias
        {
            get => m_UVScaleBias;
            set { m_UVScaleBias = value; BumpVersion(); }
        }

        public float EdgeBlendDistance
        {
            get => m_EdgeBlendDistance;
            set { m_EdgeBlendDistance = Mathf.Clamp(value, 0.0f, 0.5f); BumpVersion(); }
        }

        public float DepthFade
        {
            get => m_DepthFade;
            set { m_DepthFade = Mathf.Clamp(value, 0.0f, 0.5f); BumpVersion(); }
        }

        public float AngleFadeStartDegrees
        {
            get => m_AngleFadeStartDegrees;
            set { m_AngleFadeStartDegrees = Mathf.Clamp(value, 0.0f, 90.0f); BumpVersion(); }
        }

        public float AngleFadeEndDegrees
        {
            get => m_AngleFadeEndDegrees;
            set { m_AngleFadeEndDegrees = Mathf.Clamp(value, 0.0f, 90.0f); BumpVersion(); }
        }

        public float FadeStartDistance
        {
            get => m_FadeStartDistance;
            set { m_FadeStartDistance = Mathf.Max(0.0f, value); BumpVersion(); }
        }

        public float FadeEndDistance
        {
            get => m_FadeEndDistance;
            set { m_FadeEndDistance = Mathf.Max(0.0f, value); BumpVersion(); }
        }

        public VividDecalMaterialGpuData BuildGpuData(
            uint baseColorTexIndex,
            uint normalTexIndex,
            uint ormTexIndex,
            uint emissiveTexIndex)
        {
            Color linearBase = m_BaseColor.linear;
            Color linearEmissive = m_EmissiveColor.linear;
            float emissiveScale = Mathf.Max(0.0f, m_EmissiveIntensity);

            // Angle fade: dot(surfaceNormal, decalUp) = cos(angle).
            // At angleFadeEndDegrees (grazing), cos is smaller (fade = 0).
            // At angleFadeStartDegrees (facing), cos is larger (fade = 1).
            float startDeg = Mathf.Clamp(m_AngleFadeStartDegrees, 0.0f, 89.9f);
            float endDeg = Mathf.Clamp(Mathf.Max(m_AngleFadeEndDegrees, startDeg + 0.1f), 0.1f, 90.0f);
            float cosEnd = Mathf.Cos(endDeg * Mathf.Deg2Rad);
            float cosStart = Mathf.Cos(startDeg * Mathf.Deg2Rad);
            float invCosRange = 1.0f / Mathf.Max(cosStart - cosEnd, 1e-4f);

            float fadeStart = Mathf.Max(0.0f, m_FadeStartDistance);
            float fadeEnd = Mathf.Max(0.0f, m_FadeEndDistance);
            float invDistRange = fadeEnd > fadeStart + 1e-3f ? 1.0f / (fadeEnd - fadeStart) : 0.0f;

            return new VividDecalMaterialGpuData
            {
                baseColor = new float4(linearBase.r, linearBase.g, linearBase.b, Mathf.Clamp01(m_BaseColor.a)),
                emissiveAndAo = new float4(
                    linearEmissive.r * emissiveScale,
                    linearEmissive.g * emissiveScale,
                    linearEmissive.b * emissiveScale,
                    Mathf.Clamp01(m_AOStrength)),
                materialParams = new float4(
                    Mathf.Clamp01(m_Metallic),
                    Mathf.Clamp01(m_Roughness),
                    Mathf.Clamp(m_NormalScale, 0.0f, 4.0f),
                    Mathf.Clamp01(m_WetnessCoatWeight)),
                fadeAndCoatParams = new float4(
                    Mathf.Clamp01(m_CoatRoughness),
                    cosEnd,
                    invCosRange,
                    Mathf.Clamp(m_DepthFade, 0.0f, 0.5f)),
                textureIndices = new uint4(
                    baseColorTexIndex,
                    normalTexIndex,
                    ormTexIndex,
                    emissiveTexIndex),
                uvScaleBias = new float4(m_UVScaleBias.x, m_UVScaleBias.y, m_UVScaleBias.z, m_UVScaleBias.w),
                flagsAndWriteMask = VividDecalMaterialGpuData.PackFlagsAndWriteMask(
                    m_BlendMode,
                    m_ChannelWriteMask,
                    m_DefaultDecalLayerMask),
                edgeBlendDistance = Mathf.Clamp(m_EdgeBlendDistance, 0.0f, 0.5f),
                fadeDistanceParams = new float2(fadeStart, invDistRange),
            };
        }

        private void OnValidate()
        {
            if (m_AngleFadeEndDegrees < m_AngleFadeStartDegrees)
                m_AngleFadeEndDegrees = m_AngleFadeStartDegrees;
            if (m_FadeEndDistance > 0.0f && m_FadeEndDistance < m_FadeStartDistance)
                m_FadeEndDistance = m_FadeStartDistance;
            BumpVersion();
        }

        private void BumpVersion()
        {
            m_ContentVersion++;
            if (m_ContentVersion == 0u)
                m_ContentVersion = 1u;
        }
    }
}
