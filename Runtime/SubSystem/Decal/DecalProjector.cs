using UnityEngine;
using UnityEngine.Serialization;

namespace VividRP.Runtime.SubSystem.Decal
{
    [ExecuteAlways]
    public class DecalProjector : MonoBehaviour, IBoundProxyProvider, IBoundProxyWorldDataProvider
    {
        [SerializeField] private BoundProxyShape m_BoundProxy = CreateDefaultBoundProxy();

        [SerializeField] private VividDecalMaterial m_Material;
        [SerializeField] private int m_DrawOrder;
        [FormerlySerializedAs("m_BaseColor")]
        [SerializeField] [ColorUsage(false, false)] private Color m_TintColor = Color.white;
        [SerializeField] [Range(0.0f, 1.0f)] private float m_Opacity = 1.0f;
        [SerializeField] private bool m_OverrideLayerMask;
        [SerializeField] private byte m_DecalLayerMask = 0xFF;

        public VividDecalMaterial Material
        {
            get => m_Material;
            set
            {
                if (m_Material == value) return;
                m_Material = value;
                DecalSystem.MarkDirty(this);
            }
        }

        public int DrawOrder
        {
            get => m_DrawOrder;
            set
            {
                if (m_DrawOrder == value) return;
                m_DrawOrder = value;
                DecalSystem.MarkDirty(this);
            }
        }

        public Color TintColor
        {
            get => m_TintColor;
            set
            {
                if (m_TintColor == value) return;
                m_TintColor = value;
                DecalSystem.MarkDirty(this);
            }
        }

        public float Opacity
        {
            get => m_Opacity;
            set
            {
                float clamped = Mathf.Clamp01(value);
                if (m_Opacity.Equals(clamped)) return;
                m_Opacity = clamped;
                DecalSystem.MarkDirty(this);
            }
        }

        public bool OverrideLayerMask
        {
            get => m_OverrideLayerMask;
            set
            {
                if (m_OverrideLayerMask == value) return;
                m_OverrideLayerMask = value;
                DecalSystem.MarkDirty(this);
            }
        }

        public byte DecalLayerMask
        {
            get => m_DecalLayerMask;
            set
            {
                if (m_DecalLayerMask == value) return;
                m_DecalLayerMask = value;
                DecalSystem.MarkDirty(this);
            }
        }

        public Vector3 Size
        {
            get => m_BoundProxy.size;
            set
            {
                var sanitized = new Vector3(
                    Mathf.Max(Mathf.Abs(value.x), 1e-4f),
                    Mathf.Max(Mathf.Abs(value.y), 1e-4f),
                    Mathf.Max(Mathf.Abs(value.z), 1e-4f));
                if (m_BoundProxy.size == sanitized) return;
                m_BoundProxy.size = sanitized;
                DecalSystem.MarkDirty(this);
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

        private void OnValidate()
        {
            if (isActiveAndEnabled)
                DecalSystem.MarkDirty(this);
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
