using UnityEngine;

namespace VividRP.Runtime.ToonCharacter
{
    /// <summary>
    /// Shared ShaderTag names, Stencil bit assignments, and global shader property IDs
    /// for VividRP's Route A stylized / anime character rendering subsystem.
    /// </summary>
    public static class VividToonConstants
    {
        // Shader LightMode Tags
        public const string ForwardShaderTagName = "VividToonForward";
        public const string AlphaFringeBackShaderTagName = "VividToonAlphaFringeBack";
        public const string AlphaFringeShaderTagName = "VividToonAlphaFringe";
        public const string OutlineShaderTagName = "VividToonOutline";
        public const string BangDepthShaderTagName = "VividToonBangDepth";
        public const string HairShadowShaderTagName = "VividCharHairShadow";
        public const string FaceShadowShaderTagName = "VividCharFaceShadow";
        public const string EyeOverlayShaderTagName = "VividToonEyeOverlay";

        // Stencil Allocation:
        // Bit 4 (16) is unused during Toon passes and tags ALL exposed Eyes / Sclera / Brows / Lashes
        // so ToonBang outlines never slice across eyes or eyebrows (matching GFL2 EID 3564).
        // Bit 5 (32) is owned by MotionVectorPass (StencilUsage.ObjectMotionVector).
        // Bits 6 & 7 reuse free UserBit0/UserBit1 without interfering with Bit 5.
        // Test both bits for visible bangs. Skin uses 64 (01_0); Sclera/Iris receiving stencil bang shadow
        // use 80 (01_1 = 64|16) so VividCharHairShadow flips 80 -> 144 (10_1) while preserving Bit 4!
        public const int EyeBrowStencilBit = (int)StencilUsage.Decals;        // 16  (1 << 4)
        public const int SkinStencilRef = (int)StencilUsage.UserBit0;
        public const int BangStencilBit = (int)StencilUsage.UserBit0;         // 64  (1 << 6)
        public const int CharacterStencilBit = (int)StencilUsage.UserBit1;    // 128 (1 << 7)
        public const int ToonStencilWriteMask = BangStencilBit | CharacterStencilBit; // 192
        public const int ToonEyeStencilWriteMask = ToonStencilWriteMask | EyeBrowStencilBit; // 208
        public const int BangStencilRef = BangStencilBit | CharacterStencilBit;       // 192
        public const int NonBangStencilRef = CharacterStencilBit;                     // 128
        public const int EyeBangReceiverStencilRef = SkinStencilRef | EyeBrowStencilBit; // 80 (Sclera/Iris receiver)
        public const int EyeBrowStencilRef = CharacterStencilBit | EyeBrowStencilBit;    // 144 (Brow/Lash non-receiver)
        public const int BangOutlineStencilRef = EyeBrowStencilBit | (int)StencilUsage.ObjectMotionVector; // 48 (ReadMask 16 != 16, WriteMask 32 -> 32)

        // Global Shader Property IDs
        public static readonly int ToonScreenSizeId = Shader.PropertyToID("_ToonScreenSize");
        public static readonly int OpaqueDepthTextureId = Shader.PropertyToID("_OpaqueDepthTexture");
        public static readonly int ToonHasOpaqueDepthId = Shader.PropertyToID("_ToonHasOpaqueDepth");
        public static readonly int ToonBangDepthTextureId = Shader.PropertyToID("_ToonBangDepthTexture");
        public static readonly int ToonHasBangDepthId = Shader.PropertyToID("_ToonHasBangDepth");
        public static readonly int DirectionalShadowTextureId = Shader.PropertyToID("_DirectionalShadowTexture");
        public static readonly int ToonRealtimeDiffuseGIId = Shader.PropertyToID("_ToonRealtimeDiffuseGI");
        public static readonly int ToonRealtimeDiffuseGICoverageId = Shader.PropertyToID("_ToonRealtimeDiffuseGICoverage");
        public static readonly int ToonHasRealtimeDiffuseGIId = Shader.PropertyToID("_ToonHasRealtimeDiffuseGI");

        // _ToonGlobalParams0:
        //   x = maxDirectLuminance (hue-preserving soft clamp, 0 = disabled)
        //   y = minAmbientFloor (minimum ambient floor in linear space)
        //   z = outlineGlobalScale
        //   w = rimGlobalScale
        public static readonly int ToonGlobalParams0Id = Shader.PropertyToID("_ToonGlobalParams0");

        // _ToonGlobalParams1:
        //   x = bangShadowGlobalStrength
        //   y = eyeOverlayGlobalAlpha
        //   z = eyeOverlayMaxDepthGapMeters
        //   w = localLightMaxLuminance (soft clamp for clustered punctual/area lights)
        public static readonly int ToonGlobalParams1Id = Shader.PropertyToID("_ToonGlobalParams1");

        // _ToonOutlineDistanceParams0:
        //   x = nearDistance (FOV-normalized effective meters at 60 deg)
        //   y = midDistance  (reference distance where width scale = 1.0)
        //   z = farDistance  (end of proportional decay / far transition point)
        //   w = referenceScreenHeight (vertical pixels for resolution-independent scaling, default 1080)
        public static readonly int ToonOutlineDistanceParams0Id = Shader.PropertyToID("_ToonOutlineDistanceParams0");

        // _ToonOutlineDistanceParams1:
        //   x = nearScale         (width multiplier at <= nearDistance)
        //   y = farScale          (target width multiplier at farDistance; continues 1/d beyond)
        //   z = minRasterWidthPx  (minimum geometric pixel extrusion to prevent sub-pixel breakup)
        //   w = farSoftenStrength (sub-pixel color softening weight in FragToonOutline)
        public static readonly int ToonOutlineDistanceParams1Id = Shader.PropertyToID("_ToonOutlineDistanceParams1");

        public static readonly int ToonOverlayLightColorId = Shader.PropertyToID("_ToonOverlayLightColor");
    }
}
