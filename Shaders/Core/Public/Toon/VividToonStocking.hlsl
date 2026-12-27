#ifndef VIVIDRP_TOON_STOCKING_INCLUDED
#define VIVIDRP_TOON_STOCKING_INCLUDED

// Shared physically-informed, anime-stylized sheer nylon/silk stocking model for VividRP Route A:
//   - Used by ToonSkin (_TOONSKINMODE_BODY, masked by RMO.A) and ToonLit (_TOONMATERIALTYPE_STOCKING).
//   - Creamy Beer-Lambert optical thickening: warm peach-apricot skin center -> smoky cocoa mid -> velvety warm espresso silhouette.
//   - Analytical derivative-antialiased (ddx_fine/ddy_fine) gossamer horizontal micro-knit courses + Specular AA.
//   - Sleek velvety dual-lobe satin nylon sheen (broad fabric envelope + luminous champagne-silver core along thighs & shins).
//   - Energy-conserving 3-layer highlight-localized micro-glint dust with Nyquist LOD fade.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"

struct VividToonStockingParams
{
    float3 baseAlbedo;          // Authored _BaseMap * _BaseColor (linear)
    float3 skinColor;           // Underlying pale golden-peach skin color (linear)
    float3 fiberColor;          // Velvety warm espresso-charcoal nylon dye floor (linear)
    float3 sheenColor;          // Warm champagne/silver-peach silky sheen tint (linear)

    float  localOpenness;       // [0..1]: local sheerness mask (0 = opaque cuff/heel, 1 = sheerest thigh)
    float  denier;              // [0..1]: overall nylon thickness (0 = ultra-sheer, ~0.33 = 25D-30D sheer, 1 = opaque)
    float  grazingPower;        // [0.5..4.0]: shapes Beer-Lambert view-angle darkening wrap
    float  sssLift;             // [0..1]: subtle warm underlying-skin translucency in sheer zones

    float  sheenIntensity;      // [0..3]: dual-lobe velvety satin nylon highlight intensity
    float  sheenRoughness;      // [0.12..0.85]: core satin roughness along circumferential tangent T
    float  sheenAnisotropy;     // [0..1]: vertical stretch along leg bitangent B (horizontal knit fibers)

    float  knitScale;           // Horizontal knit courses per V unit (e.g. 1800..2500 for gossamer macro ribs)
    float  knitAspect;          // U/V stitch aspect multiplier (e.g. 0.50 for 2:1 leg UV scale)
    float  knitStrength;        // [0..1]: micro-knit luminance/pore + subtle normal relief strength

    float  glintIntensity;      // [0..3]: highlight-localized micro-glint sparkle dust intensity
    float  glintDensity;        // Micro-glint facet grid density per V unit (e.g. 2400..4200)
    float  glintSharpness;      // [2..20]: sparkle pinpoint selectivity

    float2 uv;
    float2 uvDdx;               // Pre-branch uniform ddx_fine(uv) for quad-safe analytical AA
    float2 uvDdy;               // Pre-branch uniform ddy_fine(uv) for quad-safe analytical AA
    float3 geomN;               // Smooth geometric normal WS
    float3 shadedN;             // Base bump-mapped macro normal WS
    float3 T;                   // Circumferential tangent WS (horizontal around leg)
    float3 B;                   // Longitudinal bitangent WS (vertical along leg)
    float3 V;                   // View direction WS
    float3 mainL;               // Main directional light dir WS
    float3 mainLCol;            // Soft-clamped main directional light color
};

struct VividToonStockingResult
{
    float3 albedo;
    float3 normalWS;
    float3 directSpecular;
    float  sheerTransmission;
    float  fabricCoverage;
    float  roughnessOverride;
};

// Integer-free PCG-style 2D -> 3D hash (stable at high UV tiling without sin() precision banding).
float3 VividToonStockingHash32(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031f, 0.1030f, 0.0973f));
    p3 += dot(p3, p3.yxz + 33.33f);
    return frac((p3.xxy + p3.yzz) * p3.zyx);
}

// Energy-normalized anisotropic GGX specular lobe for knitted cylindrical fibers.
float VividToonEvalStockingAnisoGGX(
    float3 N,
    float3 T,
    float3 B,
    float3 V,
    float3 L,
    float roughnessT,
    float roughnessB)
{
    float NdotL = saturate(dot(N, L));
    float NdotV = max(dot(N, V), 1e-4f);
    if (NdotL <= 1e-4f)
        return 0.0f;

    float3 H = SafeNormalize(L + V);
    float TdotH = dot(T, H);
    float BdotH = dot(B, H);
    float NdotH = max(dot(N, H), 0.0f);

    float at = max(roughnessT * roughnessT, 0.022f);
    float ab = max(roughnessB * roughnessB, 0.022f);

    float termT = TdotH * rcp(at);
    float termB = BdotH * rcp(ab);
    float denom = termT * termT + termB * termB + NdotH * NdotH;
    float D = rcp(PI * at * ab * max(denom * denom, 1e-5f));

    float aEff = sqrt(at * ab);
    float k = (aEff + 1.0f);
    k = (k * k) * 0.125f;
    float gV = NdotV * rcp(NdotV * (1.0f - k) + k);
    float gL = NdotL * rcp(NdotL * (1.0f - k) + k);
    float vis = (gV * gL) * rcp(max(4.0f * NdotV * NdotL, 1e-4f));

    return D * vis * NdotL;
}

// Single stochastic jittered micro-facet glint layer in scaled UV space.
float VividToonEvalStockingGlintLayer(float2 uvScaled, float3 H_ts, float sharpness, float dotTightness, float baseFloor)
{
    float2 cell = floor(uvScaled);
    float2 local = frac(uvScaled);
    float3 rnd = VividToonStockingHash32(cell);

    // Jittered sub-cell fiber crest center eliminates regular lattice patterns.
    float2 center = lerp(0.16f.xx, 0.84f.xx, rnd.xy);
    float2 d = local - center;
    float distSq = dot(d, d);

    // Smoothly anti-aliased pinpoint micro-glint dot inside each cell.
    float dotProfile = exp(-distSq * dotTightness) * smoothstep(0.28f, 0.03f, distSq);

    // Micro-facet normal tilt in tangent space for subtle view-reactive shimmer across the highlight band.
    float2 tilt = (rnd.xy * 2.0f - 1.0f) * float2(0.54f, 0.70f);
    float3 facetN = SafeNormalize(float3(tilt.x, tilt.y, 1.0f));
    float align = saturate(dot(facetN, H_ts));

    // Blend dense velvety micro-sparkle carpet with crisper pinpoint pearl grains.
    float sparkle = pow(align, sharpness) * lerp(baseFloor, 1.0f, rnd.z * rnd.z);
    return dotProfile * sparkle;
}

VividToonStockingResult VividToonEvaluateStocking(VividToonStockingParams p)
{
    VividToonStockingResult r = (VividToonStockingResult)0;

    // Orthonormalize frame around macro normal so anisotropic specular and knit ribs stay clean.
    float3 N_macro = SafeNormalize(p.shadedN);
    float3 T = p.T - N_macro * dot(p.T, N_macro);
    float tLenSq = dot(T, T);
    T = tLenSq > 1e-6f ? T * rsqrt(tLenSq) : float3(1.0f, 0.0f, 0.0f);
    float3 B = SafeNormalize(cross(N_macro, T));
    if (dot(B, p.B) < 0.0f)
        B = -B;

    float3 V = SafeNormalize(p.V);
    float3 L = SafeNormalize(p.mainL);

    // Smooth macro NdotV prevents noisy bump breakup along curved silhouettes.
    float3 N_sil = SafeNormalize(lerp(SafeNormalize(p.geomN), N_macro, 0.55f));
    float NdotV = saturate(dot(N_sil, V));

    // Use pre-branch fine per-pixel UV derivatives for analytical moire-free band-limiting.
    float2 uvDdx = p.uvDdx;
    float2 uvDdy = p.uvDdy;

    // -------------------------------------------------------------------------
    // 1. Analytical Derivative-Antialiased Gossamer Horizontal Micro-Knit Courses
    // -------------------------------------------------------------------------
    float d = saturate(p.denier);
    // High-denier plush velvet regime (60D-80D+): strictly 0 for sheer <= 50D (zero change to 25D look).
    float highD = saturate((d - 0.50f) * 2.0f);

    float knitStr = saturate(p.knitStrength);
    float knitTransMod = 1.0f;
    float knitCrest = 0.5f;
    float lostKnitVar = 0.0f;
    float3 N_knit = N_macro;

    if (knitStr > 1e-4f)
    {
        float courseFreq = max(p.knitScale, 32.0f);
        float waleFreq = courseFreq * clamp(p.knitAspect, 0.15f, 2.0f);

        float fwV = max(length(float2(uvDdx.y, uvDdy.y)) * courseFreq, 1e-4f);
        float fwU = max(length(float2(uvDdx.x, uvDdy.x)) * waleFreq, 1e-4f);

        // Exact Gaussian low-pass attenuation + Nyquist cutoff guarantees crisp macro ribs & zero far moire.
        float sigmaV = 0.45f * fwV;
        float sigmaU = 0.52f * fwU;
        float attenV = exp(-2.0f * (PI * sigmaV) * (PI * sigmaV)) * (1.0f - smoothstep(0.45f, 0.80f, fwV));
        float attenU = exp(-2.0f * (PI * sigmaU) * (PI * sigmaU)) * (1.0f - smoothstep(0.36f, 0.70f, fwU));

        float phaseV = p.uv.y * courseFreq * TWO_PI;
        float phaseU = p.uv.x * waleFreq * TWO_PI;

        // Clean tactile gossamer horizontal courses (93%) with whisper-subtle stitch interlock (7%).
        float courseWave = sin(phaseV) * attenV;
        float waleWave = sin(phaseU + 0.25f * sin(phaseV)) * attenU;
        float knitWave = courseWave * 0.93f + waleWave * 0.07f;
        knitCrest = saturate(0.5f + 0.5f * knitWave);

        // Tactile silky pore/rib contrast (tighter/softer plush pore modulation at high denier).
        knitTransMod = 1.0f - knitWave * (lerp(0.082f, 0.042f, highD) * knitStr);

        // Subtle tangent-space course normal relief + Specular AA variance conservation.
        float ribSlopeAmp = lerp(0.095f, 0.165f, highD) * knitStr;
        float waleSlopeAmp = 0.025f * knitStr;
        float slopeB = cos(phaseV) * attenV * ribSlopeAmp;
        float slopeT = cos(phaseU + 0.25f * sin(phaseV)) * attenU * waleSlopeAmp;
        N_knit = SafeNormalize(N_macro - T * slopeT - B * slopeB);

        lostKnitVar = (1.0f - attenV * attenV) * (0.5f * ribSlopeAmp * ribSlopeAmp)
                    + (1.0f - attenU * attenU) * (0.5f * waleSlopeAmp * waleSlopeAmp);
    }

    // -------------------------------------------------------------------------
    // 2. Creamy Beer-Lambert Sheer Nylon Transmission (Inward Wrap + High-D Velvet Curve)
    // -------------------------------------------------------------------------
    float baseSigma = lerp(0.10f, 1.45f, d * d * 0.65f + d * 0.35f) + highD * highD * 2.45f;
    // Gentle local openness modulation: keeps thighs luminously rosy-peach sheer while knees,
    // shins, and ankles deepen smoothly; opaque cuffs/garters (openness -> 0) stay 100% opaque.
    float openness = saturate(p.localOpenness);
    float opennessFactor = lerp(1.70f, 0.84f, smoothstep(0.0f, 0.85f, openness));
    float sigma = baseSigma * opennessFactor;

    // Creamy continuous grazing curve wrapping ~25-30% inward from silhouette edges into velvety espresso:
    //   - Low-D (25D): luminous warm pale-peach center -> smoky cocoa mid -> velvety charcoal edge
    //   - High-D (60D-80D): plush obsidian velvet-black overall -> tight warm smoky skin blush ONLY on front tension peaks
    float rimPow = clamp(p.grazingPower, 0.5f, 4.0f);
    float cosPow = max(pow(max(NdotV, 1e-4f), rimPow), 0.055f);
    float frontDepth = sigma * 1.02f;
    // At high denier (60D-80D+), sigma is already much larger; soften the grazing excess multiplier
    // so transmission melts smoothly into deep velvet-black without an abrupt mid-flank cliff/step.
    // Strictly 1.18 when highD == 0 (bit-for-bit identical for 25D sheer stockings).
    float grazingMul = lerp(1.18f, 0.76f, highD);
    float grazingExcess = sigma * grazingMul * (rcp(cosPow) - 1.0f);
    float rawTransmission = exp(-(frontDepth + grazingExcess)) * smoothstep(0.01f, 0.14f, openness);

    // Preserve authored albedo macro details (darker thigh-high welt band) while preventing bilinear
    // bare-skin/welt border pixels (high baseLum > 0.18) from over-brightening into a welt seam halo.
    // At high denier, soften baseLum swing so baked cuff smudges stay smooth on opaque velvet tights.
    float baseLum = dot(max(p.baseAlbedo, 0.0f.xxx), float3(0.2126f, 0.7152f, 0.0722f));
    float detailMod = clamp(lerp(0.56f, 1.04f, smoothstep(0.015f, 0.115f, baseLum)), 0.52f, 1.06f);
    detailMod = lerp(detailMod, 0.66f, smoothstep(0.18f, 0.42f, baseLum));
    detailMod = lerp(detailMod, lerp(0.84f, 1.0f, saturate((detailMod - 0.52f) * 1.85f)), highD * 0.65f);

    float sheerTransmission = saturate(rawTransmission * detailMod * knitTransMod);
    float fabricCoverage = saturate(1.0f - sheerTransmission);

    // Charcoal dye filtering: 25D keeps rosy-peach sheen, while high-D (60D-80D) applies deeper cool-obsidian
    // dye absorption so midtones stay smoky velvet-black rather than chocolate-brown.
    float3 skinCol = saturate(p.skinColor);
    float skinLuma = dot(skinCol, float3(0.2126f, 0.7152f, 0.0722f));
    float3 dyeNeutralTint = lerp(float3(0.99f, 0.99f, 1.01f), float3(0.94f, 0.96f, 1.04f), highD);
    float3 filteredSkin = lerp(skinCol, skinLuma.xxx * dyeNeutralTint, fabricCoverage * lerp(0.34f, 0.56f, highD));
    // Tactile plush horizontal microfiber rib luminance modulation on high-D opaque velvet body (strictly 1.0 at low-D).
    float fiberKnitMod = 1.0f + (knitCrest * 2.0f - 1.0f) * (0.28f * highD * knitStr);
    float3 fiberAlbedo = saturate(p.fiberColor) * lerp(0.84f, 1.08f, detailMod) * fiberKnitMod;
    float3 compositeAlbedo = saturate(lerp(fiberAlbedo, filteredSkin, sheerTransmission));

    // -------------------------------------------------------------------------
    // 3. Sleek Velvety Dual-Lobe Satin Nylon Sheen (Broad Wrap + Luminous Core)
    // -------------------------------------------------------------------------
    // Smooth grazing self-occlusion keeps outer silhouettes velvety dark espresso.
    float edgeMask = smoothstep(0.06f, 0.40f, NdotV);

    float baseRoughT = clamp(p.sheenRoughness, 0.20f, 0.88f);
    float aaRoughT = sqrt(saturate(baseRoughT * baseRoughT + 2.0f * lostKnitVar));
    float aniso = saturate(p.sheenAnisotropy);

    // Soft-edged satin core + broad velvety fabric sheen (sleek gleam down thighs & shins, zero vinyl glare).
    float coreRoughT = clamp(aaRoughT * 0.86f, 0.32f, 0.76f);
    float coreRoughB = clamp(lerp(coreRoughT, 0.88f, aniso), coreRoughT, 0.94f);
    float broadRoughT = clamp(aaRoughT * 1.44f, 0.48f, 0.92f);
    float broadRoughB = clamp(lerp(broadRoughT, 0.96f, aniso * 0.85f), broadRoughT, 0.98f);

    float coreGGX = VividToonEvalStockingAnisoGGX(N_knit, T, B, V, L, coreRoughT, coreRoughB);
    float broadGGX = VividToonEvalStockingAnisoGGX(N_knit, T, B, V, L, broadRoughT, broadRoughB);

    // Soft studio-dome frontal satin luster for continuous sleek sheen down both thighs and shins.
    float3 L_studio = SafeNormalize(lerp(V, L, 0.34f) + float3(0.0f, 0.16f, 0.0f));
    float studioWrapVis = smoothstep(-0.30f, 0.58f, dot(N_macro, L));
    float studioCore = VividToonEvalStockingAnisoGGX(N_knit, T, B, V, L_studio, coreRoughT * 1.15f, coreRoughB) * studioWrapVis;
    float studioBroad = VividToonEvalStockingAnisoGGX(N_knit, T, B, V, L_studio, broadRoughT * 1.05f, broadRoughB) * studioWrapVis;

    // -------------------------------------------------------------------------
    // 4. Energy-Conserving Highlight-Localized Micro-Glint Sparkle Dust (3-Layer)
    //    Compiled out completely when _STOCKING_GLINT is disabled (e.g. matte/velvet tights).
    // -------------------------------------------------------------------------
    float3 glintSpec = 0.0f.xxx;
#if defined(_STOCKING_GLINT)
    float glintInt = max(p.glintIntensity, 0.0f);
    if (glintInt > 1e-4f)
    {
        float glintFreqV = max(p.glintDensity, 128.0f);
        float glintFreqU = glintFreqV * clamp(p.knitAspect, 0.15f, 2.0f);
        float2 uvGlint = float2(p.uv.x * glintFreqU, p.uv.y * glintFreqV);

        float2 gDdx = float2(uvDdx.x * glintFreqU, uvDdx.y * glintFreqV);
        float2 gDdy = float2(uvDdy.x * glintFreqU, uvDdy.y * glintFreqV);
        float fwGlint = max(length(gDdx), length(gDdy));

        // Continuous LOD fade: ultra-fine micro-glints resolve cleanly in macro View B,
        // and fade completely to 0 before Nyquist at full-leg View A/C distance (zero static/fizz).
        float glintVis = 1.0f - smoothstep(0.46f, 1.02f, fwGlint);

        // Tighter, cleaner highlight-lobe envelope so non-highlight areas show pure horizontal weave
        // while the luminous highlight band is richly packed with pearl-champagne sparkles.
        float3 H_main = SafeNormalize(L + V);
        float tH = dot(T, H_main);
        float bH = dot(B, H_main);
        float nH = saturate(dot(N_macro, H_main));
        float envT = tH * rcp(max(aaRoughT * 0.92f, 0.34f));
        float envB = bH * rcp(max(coreRoughB * 1.12f, 0.72f));
        float mainHighlightAlign = rcp(1.0f + envT * envT + envB * envB) * (nH * nH);

        float3 H_studio = SafeNormalize(L_studio + V);
        float tHs = dot(T, H_studio) * rcp(max(aaRoughT * 1.06f, 0.40f));
        float bHs = dot(B, H_studio) * rcp(max(coreRoughB * 1.18f, 0.76f));
        float studioAlign = rcp(1.0f + tHs * tHs + bHs * bHs) * studioWrapVis * 0.40f;

        float combinedAlign = max(mainHighlightAlign, studioAlign);
        float litGate = smoothstep(-0.04f, 0.36f, dot(N_macro, L));
        float glintEnvelope = pow(saturate(smoothstep(0.24f, 0.80f, combinedAlign)), 1.45f) * litGate * edgeMask;

        if (glintEnvelope > 1e-4f)
        {
            float sparkleSum = 0.0f;
            if (glintVis > 1e-4f)
            {
                float3 H_ts = SafeNormalize(float3(dot(H_main, T), dot(H_main, B), max(dot(H_main, N_macro), 0.08f)));
                float sharp = clamp(p.glintSharpness, 2.0f, 20.0f);

                // Layer 0: Dense fine velvety shimmer carpet filling the satin highlight organically.
                float g0 = VividToonEvalStockingGlintLayer(uvGlint, H_ts, sharp * 0.56f, 13.5f, 0.42f);

                // Layer 1: Rotated 24 deg dense fine micro-glint layer (eliminates grid alignment).
                float2 uvRot1 = float2(
                    uvGlint.x * 0.9135455f - uvGlint.y * 0.4067366f,
                    uvGlint.x * 0.4067366f + uvGlint.y * 0.9135455f) * 1.23f + float2(37.13f, 71.79f);
                float g1 = VividToonEvalStockingGlintLayer(uvRot1, H_ts, sharp * 0.74f, 16.0f, 0.32f);

                // Layer 2: Rotated -37 deg crisper pearl-champagne pinpoint twinkle peaks inside core.
                float2 uvRot2 = float2(
                    uvGlint.x * 0.7986355f + uvGlint.y * 0.6018150f,
                   -uvGlint.x * 0.6018150f + uvGlint.y * 0.7986355f) * 0.86f + float2(91.47f, 19.63f);
                float g2 = VividToonEvalStockingGlintLayer(uvRot2, H_ts, sharp * 1.18f, 23.0f, 0.16f);

                float crestBoost = lerp(0.84f, 1.16f, knitCrest);
                sparkleSum = (g0 * 0.48f + g1 * 0.46f + g2 * 0.78f) * crestBoost * glintVis;
            }

            // Subtle distance-filtered silk veil compensation (zero tubular spike on distant shins/knees;
            // at macro range glintVis=1.0 so crisp 3-layer micro-glints contribute at full strength).
            float farSheenLift = (1.0f - glintVis) * 0.045f;
            // Pale neutral pearl-silver-champagne sparkle tint harmonized with sheer charcoal nylon.
            float3 glintTint = lerp(p.sheenColor, lerp(1.0f.xxx, filteredSkin * 1.18f + 0.30f, 0.30f), 0.42f);
            glintSpec = glintTint * ((sparkleSum * 0.85f + farSheenLift) * glintEnvelope * glintInt) * p.mainLCol;
        }
    }
#endif

    // Keep smooth core consistently velvety across both macro and full-leg distances (prevents distance-view
    // tubular specular buildup on shins/kneecaps/ankles while preserving View B macro sheen identically).
    // At high denier (60D-80D+), gently taper broad GGX sheen with NdotV so lit flanks decay monotonically
    // from the front-crown peak into deep obsidian velvet with zero grazing bounce band or double highlight.
    // Strictly equals edgeMask when highD == 0 (bit-for-bit identical for 25D sheer stockings).
    float localSpecSoften = lerp(0.70f, 1.0f, smoothstep(0.15f, 0.85f, openness));
    float coreWeight = lerp(0.105f, 0.045f, highD);
    float broadWeight = lerp(0.26f, 0.25f, highD);
    float studioCoreWeight = lerp(0.045f, 0.018f, highD);
    float studioBroadWeight = lerp(0.16f, 0.14f, highD);
    float sheenEdge = edgeMask * lerp(1.0f, pow(max(NdotV, 1e-4f), 0.60f), highD);
    float sheenKnitMod = 1.0f + (knitCrest * 2.0f - 1.0f) * (0.28f * highD * knitStr);
    float rawSheen = (coreGGX * coreWeight + broadGGX * broadWeight + studioCore * studioCoreWeight + studioBroad * studioBroadWeight)
                   * sheenEdge * localSpecSoften * sheenKnitMod * max(p.sheenIntensity, 0.0f);
    // Soft highlight compression keeps satin silk diffused across oblique angles and kneecap curvature.
    float sheenScalar = rawSheen * rcp(1.0f + rawSheen * 0.52f);

    // Pale neutral pearl-silver-champagne satin tint; retain subtle filtered-skin harmony at high denier
    // so front-crown sheen melts seamlessly into obsidian velvet without a warm-to-cold discontinuity.
    float3 silkTint = p.sheenColor * lerp(1.0f.xxx, filteredSkin * 1.12f + 0.26f, lerp(0.24f, 0.18f, highD));
    float3 directSpec = silkTint * sheenScalar * p.mainLCol + glintSpec;

    // -------------------------------------------------------------------------
    // 5. Subtle Warm Underlying-Skin Translucency Lift
    // -------------------------------------------------------------------------
    if (p.sssLift > 1e-4f)
    {
        float term = dot(N_macro, L) * 0.5f + 0.5f;
        float sssBand = saturate(1.0f - abs(term - 0.55f) * 3.5f);
        directSpec += filteredSkin * float3(1.0f, 0.80f, 0.78f)
            * (sssBand * sheerTransmission * edgeMask * p.sssLift * 0.18f) * p.mainLCol;
    }

    r.albedo = compositeAlbedo;
    r.normalWS = N_knit;
    r.directSpecular = directSpec;
    r.sheerTransmission = sheerTransmission;
    r.fabricCoverage = fabricCoverage;
    r.roughnessOverride = clamp(lerp(lerp(0.42f, 0.58f, fabricCoverage), 0.72f, highD), 0.34f, 0.82f);
    return r;
}

#endif // VIVIDRP_TOON_STOCKING_INCLUDED
