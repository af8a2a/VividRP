using UnityEngine;

namespace VividRP.Runtime.ToonCharacter
{
    /// <summary>
    /// Code-declared Per-Object Buffer layout for stylized / anime character renderers
    /// (SkinnedMeshRenderer and MeshRenderer). Avoids MaterialPropertyBlock overhead
    /// while remaining 100% compatible with SRP Batcher across all Toon passes.
    /// </summary>
    public sealed class ToonCharacterPerObjectLayout
        : VividPerObjectLayout<ToonCharacterPerObjectLayout>
    {
        public const string HeadForwardAndIdName = "_ToonHeadForwardAndId";
        public const string HeadRightAndShadowSlotName = "_ToonHeadRightAndShadowSlot";
        public const string HeadUpAndBangScaleName = "_ToonHeadUpAndBangScale";
        public const string DynamicParamsName = "_ToonDynamicParams";
        public const string OverrideTintName = "_ToonOverrideTint";

        public static readonly int HeadForwardAndIdId = Shader.PropertyToID(HeadForwardAndIdName);
        public static readonly int HeadRightAndShadowSlotId = Shader.PropertyToID(HeadRightAndShadowSlotName);
        public static readonly int HeadUpAndBangScaleId = Shader.PropertyToID(HeadUpAndBangScaleName);
        public static readonly int DynamicParamsId = Shader.PropertyToID(DynamicParamsName);
        public static readonly int OverrideTintId = Shader.PropertyToID(OverrideTintName);

        public ToonCharacterPerObjectLayout()
        {
        }

        public override string ShaderIdentifier => "ToonCharacter";

        public static VividPerObjectPropertyHandle HeadForwardAndIdProperty =>
            Instance.GetProperty(HeadForwardAndIdId);

        public static VividPerObjectPropertyHandle HeadRightAndShadowSlotProperty =>
            Instance.GetProperty(HeadRightAndShadowSlotId);

        public static VividPerObjectPropertyHandle HeadUpAndBangScaleProperty =>
            Instance.GetProperty(HeadUpAndBangScaleId);

        public static VividPerObjectPropertyHandle DynamicParamsProperty =>
            Instance.GetProperty(DynamicParamsId);

        public static VividPerObjectPropertyHandle OverrideTintProperty =>
            Instance.GetProperty(OverrideTintId);

        protected override void Define(VividPerObjectLayoutBuilder builder)
        {
            // Offset 4:  xyz = HeadForwardWS, w = CharacterId (0..255)
            builder.AddVector(HeadForwardAndIdName, new Vector4(0.0f, 0.0f, 1.0f, 0.0f));
            // Offset 20: xyz = HeadRightWS,   w = reserved (-1), retained for the existing per-object ABI
            builder.AddVector(HeadRightAndShadowSlotName, new Vector4(1.0f, 0.0f, 0.0f, -1.0f));
            // Offset 36: xyz = HeadUpWS,      w = BangShadowScale (1.0 default)
            builder.AddVector(HeadUpAndBangScaleName, new Vector4(0.0f, 1.0f, 0.0f, 1.0f));
            // Offset 52: x = OutlineWidthScale, y = RimIntensityScale, z = HitFlash, w = Dissolve
            builder.AddVector(DynamicParamsName, new Vector4(1.0f, 1.0f, 0.0f, 0.0f));
            // Offset 68: RGBA character atmosphere / hit tint override
            builder.AddColor(OverrideTintName, Color.white);
            // Total record: 4 (signature) + 80 = 84 B -> aligned to 96 B.
        }
    }
}
