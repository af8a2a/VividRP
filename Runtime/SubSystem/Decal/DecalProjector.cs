using UnityEngine;

namespace VividRP.Runtime.SubSystem.Decal
{
    [ExecuteAlways]
    public class DecalProjector : MonoBehaviour, IBoundProxyProvider, IBoundProxyWorldDataProvider
    {
        [SerializeField] private BoundProxyShape m_BoundProxy = CreateDefaultBoundProxy();

        [SerializeField] [Min(0.0f)] private float m_BlendDistance;

        [Header("Decal Material")]
        [SerializeField] private VividDecalMaterial m_Material;
        [SerializeField] [Range(0.0f, 1.0f)] private float m_Opacity = 1.0f;
        [SerializeField] [Range(0.0f, 0.5f)] private float m_DepthFade = 0.15f;
        [SerializeField] private bool m_OverrideLayerMask;
        [SerializeField] private byte m_DecalLayerMask = 0xFF;
        [SerializeField] private int m_DrawOrder;

        [Header("Legacy Inline Material (Fallback when Material is null)")]
        [SerializeField] private VividVirtualTextureAsset m_VirtualTextureAsset;
        [SerializeField] private Texture2D m_BaseColorTexture;
        [SerializeField] private Texture2D m_NormalTexture;
        [SerializeField] private Texture2D m_MetallicTexture;
        [SerializeField] private Texture2D m_RoughnessTexture;
        [SerializeField] private Color m_BaseColor = Color.white;
        [SerializeField] [Range(0.0f, 1.0f)] private float m_Metallic;
        [SerializeField] [Range(0.0f, 1.0f)] private float m_Roughness = 0.5f;

        public VividDecalMaterial Material
        {
            get => m_Material;
            set => m_Material = value;
        }

        public float Opacity
        {
            get => m_Opacity;
            set => m_Opacity = Mathf.Clamp01(value);
        }

        public float DepthFade
        {
            get => m_DepthFade;
            set => m_DepthFade = Mathf.Clamp(value, 0.0f, 0.5f);
        }

        public bool OverrideLayerMask
        {
            get => m_OverrideLayerMask;
            set => m_OverrideLayerMask = value;
        }

        public byte DecalLayerMask
        {
            get => m_DecalLayerMask;
            set => m_DecalLayerMask = value;
        }

        public VividVirtualTextureAsset VirtualTextureAsset
        {
            get => m_VirtualTextureAsset;
            set => m_VirtualTextureAsset = value;
        }

        public int DrawOrder
        {
            get => m_DrawOrder;
            set => m_DrawOrder = value;
        }

        public Texture2D BaseColorTexture
        {
            get => m_BaseColorTexture;
            set => m_BaseColorTexture = value;
        }

        public Texture2D NormalTexture
        {
            get => m_NormalTexture;
            set => m_NormalTexture = value;
        }

        public Texture2D MetallicTexture
        {
            get => m_MetallicTexture;
            set => m_MetallicTexture = value;
        }

        public Texture2D RoughnessTexture
        {
            get => m_RoughnessTexture;
            set => m_RoughnessTexture = value;
        }

        public Color BaseColor
        {
            get => m_BaseColor;
            set => m_BaseColor = value;
        }

        public float Metallic
        {
            get => m_Metallic;
            set => m_Metallic = Mathf.Clamp01(value);
        }

        public float Roughness
        {
            get => m_Roughness;
            set => m_Roughness = Mathf.Clamp01(value);
        }

        public float BlendDistance => m_BlendDistance;

        public Vector3 Size
        {
            get => m_BoundProxy.size;
            set
            {
                m_BoundProxy.size = new Vector3(
                    Mathf.Max(Mathf.Abs(value.x), 1e-4f),
                    Mathf.Max(Mathf.Abs(value.y), 1e-4f),
                    Mathf.Max(Mathf.Abs(value.z), 1e-4f));
            }
        }

        private void OnEnable()
        {
            DecalSystem.Register(this);
        }

        private void OnDisable()
        {
            DecalSystem.Unregister(this);
        }

        public BoundProxyFeature BoundProxyFeature => BoundProxyFeature.Decal;

        public bool IsBoundProxyActive => isActiveAndEnabled;

        public Transform BoundProxyTransform => transform;

        public BoundProxyShape BoundProxyShape
        {
            get
            {
                BoundProxyShape shape = m_BoundProxy;
                shape.Sanitize();
                shape.center = Vector3.zero;
                return shape;
            }
        }

        private static BoundProxyShape CreateDefaultBoundProxy()
        {
            return new BoundProxyShape
            {
                shape = BoundProxyShapeType.Box,
                size = new Vector3(1.0f, 1.0f, 1.0f),
            };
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
    }
}
