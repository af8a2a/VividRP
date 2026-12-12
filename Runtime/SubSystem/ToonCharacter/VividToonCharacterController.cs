using System.Collections.Generic;
using UnityEngine;

namespace VividRP.Runtime.ToonCharacter
{
    /// <summary>
    /// Root controller for a stylized / anime character. Binds all child SkinnedMeshRenderers
    /// and MeshRenderers to <see cref="ToonCharacterPerObjectLayout"/> and pushes world-space
    /// head orientation axes (for Face SDF and bang shadow elevation clamping) plus dynamic
    /// per-character parameters with zero managed allocations per frame.
    /// </summary>
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public sealed class VividToonCharacterController : MonoBehaviour
    {
        private struct BoundRendererEntry
        {
            public Renderer Renderer;
            public VividPerObjectBlock Block;
        }

        [Header("Head Bone Basis (Face SDF & Bang Shadow)")]
        [Tooltip("Head bone transform whose orientation drives Face SDF lighting. Falls back to this transform if unset.")]
        [SerializeField]
        private Transform m_HeadBone;

        [Tooltip("Local-space forward axis of the head bone (face look direction). Adjust for DCC conventions (Maya/Blender/MMD).")]
        [SerializeField]
        private Vector3 m_HeadLocalForward = Vector3.forward;

        [Tooltip("Local-space right axis of the head bone (character's right side).")]
        [SerializeField]
        private Vector3 m_HeadLocalRight = Vector3.right;

        [Tooltip("Local-space up axis of the head bone.")]
        [SerializeField]
        private Vector3 m_HeadLocalUp = Vector3.up;

        [Header("Target Renderers")]
        [Tooltip("When true, automatically binds all MeshRenderer and SkinnedMeshRenderer components in this hierarchy.")]
        [SerializeField]
        private bool m_AutoCollectChildRenderers = true;

        [Tooltip("Explicit renderers to bind when Auto Collect Child Renderers is disabled.")]
        [SerializeField]
        private List<Renderer> m_ExplicitRenderers = new();

        [Header("Per-Character Dynamic Controls")]
        [SerializeField, Range(0, 255)]
        private int m_CharacterId;

        [SerializeField, Range(0.0f, 3.0f)]
        private float m_OutlineWidthScale = 1.0f;

        [SerializeField, Range(0.0f, 3.0f)]
        private float m_RimIntensityScale = 1.0f;

        [SerializeField, Range(0.0f, 2.0f)]
        private float m_BangShadowScale = 1.0f;

        [SerializeField, Range(0.0f, 1.0f)]
        private float m_HitFlash;

        [SerializeField, Range(0.0f, 1.0f)]
        private float m_Dissolve;

        [SerializeField]
        private Color m_OverrideTint = Color.white;

        private readonly List<BoundRendererEntry> m_BoundRenderers = new(16);
        private readonly List<Renderer> m_ScratchRenderers = new(16);

        private VividPerObjectPropertyHandle m_HeadForwardAndIdHandle;
        private VividPerObjectPropertyHandle m_HeadRightAndShadowSlotHandle;
        private VividPerObjectPropertyHandle m_HeadUpAndBangScaleHandle;
        private VividPerObjectPropertyHandle m_DynamicParamsHandle;
        private VividPerObjectPropertyHandle m_OverrideTintHandle;
        private bool m_HandlesResolved;

        public Transform HeadBone
        {
            get => m_HeadBone;
            set => m_HeadBone = value;
        }

        public int CharacterId
        {
            get => m_CharacterId;
            set => m_CharacterId = Mathf.Clamp(value, 0, 255);
        }

        public float OutlineWidthScale
        {
            get => m_OutlineWidthScale;
            set => m_OutlineWidthScale = Mathf.Max(0.0f, value);
        }

        public float RimIntensityScale
        {
            get => m_RimIntensityScale;
            set => m_RimIntensityScale = Mathf.Max(0.0f, value);
        }

        public float BangShadowScale
        {
            get => m_BangShadowScale;
            set => m_BangShadowScale = Mathf.Max(0.0f, value);
        }

        public float HitFlash
        {
            get => m_HitFlash;
            set => m_HitFlash = Mathf.Clamp01(value);
        }

        public float Dissolve
        {
            get => m_Dissolve;
            set => m_Dissolve = Mathf.Clamp01(value);
        }

        public Color OverrideTint
        {
            get => m_OverrideTint;
            set => m_OverrideTint = value;
        }

        public int BoundRendererCount => m_BoundRenderers.Count;

        private void OnEnable()
        {
            RebuildBindings();
            PushPerObjectData();
        }

        private void LateUpdate()
        {
            PushPerObjectData();
        }

        private void OnValidate()
        {
            m_CharacterId = Mathf.Clamp(m_CharacterId, 0, 255);
            m_OutlineWidthScale = Mathf.Max(0.0f, m_OutlineWidthScale);
            m_RimIntensityScale = Mathf.Max(0.0f, m_RimIntensityScale);
            m_BangShadowScale = Mathf.Max(0.0f, m_BangShadowScale);
            m_HitFlash = Mathf.Clamp01(m_HitFlash);
            m_Dissolve = Mathf.Clamp01(m_Dissolve);

            if (!isActiveAndEnabled)
                return;

            RebuildBindings();
            PushPerObjectData();
        }

        private void OnDisable()
        {
            UnbindAll();
        }

        [ContextMenu("Rebuild Toon Per-Object Bindings")]
        public void RebuildBindings()
        {
            UnbindAll();
            ResolvePropertyHandles();

            m_ScratchRenderers.Clear();
            if (m_AutoCollectChildRenderers)
            {
                GetComponentsInChildren(includeInactive: true, m_ScratchRenderers);
            }
            else if (m_ExplicitRenderers != null)
            {
                for (int i = 0; i < m_ExplicitRenderers.Count; i++)
                {
                    Renderer r = m_ExplicitRenderers[i];
                    if (r != null)
                        m_ScratchRenderers.Add(r);
                }
            }

            for (int i = 0; i < m_ScratchRenderers.Count; i++)
            {
                Renderer r = m_ScratchRenderers[i];
                if (r is not (MeshRenderer or SkinnedMeshRenderer))
                    continue;

                if (ContainsBoundRenderer(r))
                    continue;

                VividPerObjectBlock block = VividPerObjectBuffer.Bind<ToonCharacterPerObjectLayout>(r);
                if (block.IsValid)
                {
                    m_BoundRenderers.Add(new BoundRendererEntry
                    {
                        Renderer = r,
                        Block = block,
                    });
                }
            }

            m_ScratchRenderers.Clear();
        }

        public void UnbindAll()
        {
            for (int i = 0; i < m_BoundRenderers.Count; i++)
            {
                BoundRendererEntry entry = m_BoundRenderers[i];
                if (entry.Renderer != null && entry.Block.IsValid)
                    VividPerObjectBuffer.Unbind(entry.Renderer);
            }

            m_BoundRenderers.Clear();
        }

        public void PushPerObjectData()
        {
            if (m_BoundRenderers.Count == 0)
                return;

            if (!m_HandlesResolved)
                ResolvePropertyHandles();

            ComputeOrthonormalHeadBasis(out Vector3 headForwardWS, out Vector3 headRightWS, out Vector3 headUpWS);

            Vector4 forwardAndId = new(headForwardWS.x, headForwardWS.y, headForwardWS.z, m_CharacterId);
            Vector4 rightAndSlot = new(headRightWS.x, headRightWS.y, headRightWS.z, -1.0f);
            Vector4 upAndBangScale = new(headUpWS.x, headUpWS.y, headUpWS.z, m_BangShadowScale);
            Vector4 dynamicParams = new(m_OutlineWidthScale, m_RimIntensityScale, m_HitFlash, m_Dissolve);

            for (int i = 0; i < m_BoundRenderers.Count; i++)
            {
                BoundRendererEntry entry = m_BoundRenderers[i];
                if (entry.Renderer == null)
                    continue;

                if (!entry.Block.IsValid)
                {
                    entry.Block = VividPerObjectBuffer.Bind<ToonCharacterPerObjectLayout>(entry.Renderer);
                    m_BoundRenderers[i] = entry;
                    if (!entry.Block.IsValid)
                        continue;
                }

                entry.Block.SetVector(m_HeadForwardAndIdHandle, forwardAndId);
                entry.Block.SetVector(m_HeadRightAndShadowSlotHandle, rightAndSlot);
                entry.Block.SetVector(m_HeadUpAndBangScaleHandle, upAndBangScale);
                entry.Block.SetVector(m_DynamicParamsHandle, dynamicParams);
                entry.Block.SetColor(m_OverrideTintHandle, m_OverrideTint);
            }
        }

        private void ResolvePropertyHandles()
        {
            m_HeadForwardAndIdHandle = ToonCharacterPerObjectLayout.HeadForwardAndIdProperty;
            m_HeadRightAndShadowSlotHandle = ToonCharacterPerObjectLayout.HeadRightAndShadowSlotProperty;
            m_HeadUpAndBangScaleHandle = ToonCharacterPerObjectLayout.HeadUpAndBangScaleProperty;
            m_DynamicParamsHandle = ToonCharacterPerObjectLayout.DynamicParamsProperty;
            m_OverrideTintHandle = ToonCharacterPerObjectLayout.OverrideTintProperty;
            m_HandlesResolved = true;
        }

        private bool ContainsBoundRenderer(Renderer renderer)
        {
            for (int i = 0; i < m_BoundRenderers.Count; i++)
            {
                if (ReferenceEquals(m_BoundRenderers[i].Renderer, renderer))
                    return true;
            }

            return false;
        }

        private void ComputeOrthonormalHeadBasis(
            out Vector3 forwardWS,
            out Vector3 rightWS,
            out Vector3 upWS)
        {
            Transform basisTransform = m_HeadBone != null ? m_HeadBone : transform;

            Vector3 localForward = m_HeadLocalForward.sqrMagnitude > 1e-6f ? m_HeadLocalForward : Vector3.forward;
            Vector3 localRight = m_HeadLocalRight.sqrMagnitude > 1e-6f ? m_HeadLocalRight : Vector3.right;
            Vector3 localUp = m_HeadLocalUp.sqrMagnitude > 1e-6f ? m_HeadLocalUp : Vector3.up;

            forwardWS = basisTransform.TransformDirection(localForward);
            float forwardLenSq = forwardWS.sqrMagnitude;
            forwardWS = forwardLenSq > 1e-8f ? forwardWS * (1.0f / Mathf.Sqrt(forwardLenSq)) : Vector3.forward;

            upWS = basisTransform.TransformDirection(localUp);
            upWS -= forwardWS * Vector3.Dot(upWS, forwardWS);
            float upLenSq = upWS.sqrMagnitude;
            if (upLenSq > 1e-8f)
            {
                upWS *= 1.0f / Mathf.Sqrt(upLenSq);
            }
            else
            {
                Vector3 fallbackUp = Mathf.Abs(forwardWS.y) < 0.95f ? Vector3.up : Vector3.right;
                upWS = Vector3.Normalize(fallbackUp - forwardWS * Vector3.Dot(fallbackUp, forwardWS));
            }

            Vector3 candidateRight = basisTransform.TransformDirection(localRight);
            Vector3 orthoRight = Vector3.Cross(upWS, forwardWS);
            float orthoRightLenSq = orthoRight.sqrMagnitude;
            orthoRight = orthoRightLenSq > 1e-8f ? orthoRight * (1.0f / Mathf.Sqrt(orthoRightLenSq)) : Vector3.right;

            // Preserve authored handedness if the character's right axis is explicitly flipped.
            rightWS = Vector3.Dot(candidateRight, orthoRight) < 0.0f ? -orthoRight : orthoRight;
        }
    }
}
