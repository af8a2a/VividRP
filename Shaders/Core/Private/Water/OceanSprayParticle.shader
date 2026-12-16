Shader "Hidden/VividRP/OceanSprayParticle"
{
    Properties
    {
    }

    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }

        Pass
        {
            Name "OceanSprayRender"
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile _ VIVID_OCEAN_HULL_CUTOUT
            #pragma vertex VertSpray
            #pragma fragment FragSpray

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSkyLighting.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividOceanSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"

            struct OceanSprayParticle
            {
                float4 posAndAge;
                float4 velAndMaxAge;
                float4 sizeSeedKind;
                float4 spinAndDensity;
            };

            StructuredBuffer<OceanSprayParticle> _SprayParticles;
            StructuredBuffer<uint> _SprayAliveIndices;
            Texture2D<float> _SpraySceneDepth;
            Texture2D<float> _SprayDirShadow;
            Texture2D<float4> _SprayAtlasTex; // 512x512 (2x2 tiles): R=Sheet, G=Droplets, B=Erosion, A=Relief

            float4 _SprayRenderViewport;   // (width, height, 1/width, 1/height)
            float4 _SpraySunDirAndElev;    // (sunDirWS.xyz, sunElevation)
            float4 _SpraySunRadiance;      // (sunColor.rgb, globalOpacity)
            float4 _SprayAmbientAndTint;   // (dynamicAmbientSkyRGB, softDepthInvRange)
            float4 _SprayClimateParams;    // (storm01, hasDirShadowFallback, skyLumScale, lightningSurge)

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float4 particleInfo : TEXCOORD2; // (age01, seed01, visualLayer, opacity)
                float4 extraInfo : TEXCOORD3;    // (aspectStretch, sourceKind, flipX, viewZ)
                float3 axisRightWS : TEXCOORD4;
                float3 axisUpWS : TEXCOORD5;
            };

            static const float2 kQuadCorners[6] =
            {
                float2(-0.5f, -0.5f),
                float2( 0.5f, -0.5f),
                float2( 0.5f,  0.5f),
                float2(-0.5f, -0.5f),
                float2( 0.5f,  0.5f),
                float2(-0.5f,  0.5f)
            };

            Varyings VertSpray(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                Varyings o;
                uint pIdx = _SprayAliveIndices[instanceID];
                OceanSprayParticle p = _SprayParticles[pIdx];

                float age = p.posAndAge.w;
                float maxAge = max(p.velAndMaxAge.w, 0.05f);
                float age01 = saturate(age / maxAge);

                float baseSize = p.sizeSeedKind.x;
                float seed = p.sizeSeedKind.y;
                float packedKind = p.sizeSeedKind.z;
                float visualLayer = floor(packedKind * 0.25f + 1e-4f);
                float sourceKind = packedKind - visualLayer * 4.0f;
                float expand = p.spinAndDensity.w;

                float2 corner = kQuadCorners[vertexID % 6u];
                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 camUp = UNITY_MATRIX_V[1].xyz;
                float3 velWS = p.velAndMaxAge.xyz;

                float2 axisRight2D;
                float2 axisUp2D;
                float quadW;
                float quadH;
                float aspectStretch = 1.0f;
                float flipX = (frac(seed * 19.37f) > 0.5f) ? -1.0f : 1.0f;

                if (visualLayer > 0.5f && visualLayer < 1.5f)
                {
                    // Layer 1: High-Speed Ballistic Velocity-Stretched Droplet Streak Cluster!
                    float2 vel2D = float2(dot(velWS, camRight), dot(velWS, camUp));
                    float vel2DLen = length(vel2D);
                    axisUp2D = (vel2DLen > 0.12f) ? (vel2D / vel2DLen) : float2(0.0f, 1.0f);
                    axisRight2D = float2(axisUp2D.y, -axisUp2D.x);

                    // Generous 2D cone width + controlled stretch (1.35..2.55x) so droplets form natural spray clusters (never 1D dashed lines!)
                    quadW = baseSize * lerp(0.85f, 1.38f, pow(age01, 0.55f));
                    aspectStretch = clamp(1.30f + vel2DLen * 0.22f, 1.30f, 2.55f) * lerp(1.10f, 0.85f, age01);
                    quadH = quadW * aspectStretch;
                }
                else if (visualLayer < 0.5f)
                {
                    // Layer 0: Cohesive Directional Splash Sheet (crown fingers point along launch/upward fan!)
                    float3 fanAxisWS = velWS + float3(0.0f, 2.35f, 0.0f);
                    float2 fan2D = float2(dot(fanAxisWS, camRight), dot(fanAxisWS, camUp));
                    float fanLen = length(fan2D);
                    float2 baseUp2D = (fanLen > 0.08f) ? (fan2D / fanLen) : float2(0.0f, 1.0f);

                    // Subtle organic tilt (+-24 deg max) without pinwheel spinning
                    float sn, cs;
                    sincos(p.spinAndDensity.x, sn, cs);
                    axisUp2D = float2(baseUp2D.x * cs - baseUp2D.y * sn, baseUp2D.x * sn + baseUp2D.y * cs);
                    axisRight2D = float2(axisUp2D.y, -axisUp2D.x);

                    float baseScale = baseSize * lerp(0.50f, expand, pow(age01, 0.52f));
                    // Elongate vertically at explosive launch, broaden naturally as sheet peaks & breaks apart
                    float launchStretch = lerp(1.30f, 0.96f, smoothstep(0.0f, 0.55f, age01));
                    quadW = baseScale;
                    quadH = baseScale * launchStretch;
                    aspectStretch = launchStretch;
                }
                else
                {
                    // Layer 2: Soft Wind-Sheared Airborne Sea-Mist Veil
                    float sn, cs;
                    sincos(p.spinAndDensity.x, sn, cs);
                    axisRight2D = float2(cs, sn);
                    axisUp2D = float2(-sn, cs);

                    float mistScale = baseSize * lerp(0.68f, expand, pow(age01, 0.62f));
                    quadW = mistScale * 1.18f;
                    quadH = mistScale * 0.92f;
                }

                float3 axisRightWS = normalize(camRight * axisRight2D.x + camUp * axisRight2D.y);
                float3 axisUpWS = normalize(camRight * axisUp2D.x + camUp * axisUp2D.y);
                float3 worldPos = p.posAndAge.xyz + axisRightWS * (corner.x * quadW) + axisUpWS * (corner.y * quadH);

                o.positionCS = TransformWorldToHClip(worldPos);
                o.uv = corner + 0.5f;
                o.worldPos = worldPos;
                o.particleInfo = float4(age01, seed, visualLayer, p.sizeSeedKind.w * p.spinAndDensity.z);
                o.extraInfo = float4(aspectStretch, sourceKind, flipX, max(-TransformWorldToView(worldPos).z, 0.01f));
                o.axisRightWS = axisRightWS;
                o.axisUpWS = axisUpWS;
                return o;
            }

            float2 ComputeAtlasTileUV(float2 localUV, float seed, float flipX, out float2 tileMin, out float2 tileMax)
            {
                uint tileIdx = (uint)floor(frac(seed * 7.13f) * 4.0f) & 3u;
                tileMin = float2((float)(tileIdx & 1u) * 0.5f, (float)(tileIdx >> 1u) * 0.5f);
                tileMax = tileMin + 0.5f;

                float2 u = localUV;
                if (flipX < 0.0f)
                    u.x = 1.0f - u.x;
                // Keep slightly inside 256x256 tile bounds so trilinear mips never sample neighbor tiles
                return tileMin + clamp(u, 0.015f.xx, 0.985f.xx) * 0.5f;
            }

            // Analytical anti-aliased 2D spray-cone multi-droplet cluster (Layer 1)
            // Renders 8 power-law sized velocity-aligned water droplets in an organic scattered fan (zero straight-line dashes!)
            float EvaluateDropletClusterMask(
                float2 uv,
                float seed,
                float age01,
                float aspect,
                out float glintWeight,
                out float2 localNormal2D)
            {
                float2 p = uv * 2.0f - 1.0f; // x across velocity [-1,1], y along velocity [-1,1]
                float mask = 0.0f;
                glintWeight = 0.0f;
                localNormal2D = float2(0.0f, 0.0f);

                // Subtle aerodynamic teardrop elongation along velocity while preserving organic 2D cluster scatter
                float beadStretch = clamp(aspect * 0.62f, 1.08f, 1.95f);
                float ageShrink = lerp(1.00f, 0.58f, age01);

                [unroll]
                for (int i = 0; i < 8; i++)
                {
                    float fi = (float)i;
                    float h0 = frac(sin(seed * 91.73f + fi * 17.31f) * 43758.5453f);
                    float h1 = frac(sin(seed * 47.19f + fi * 31.17f) * 24634.6345f);
                    float h2 = frac(sin(seed * 13.87f + fi * 53.71f) * 19283.4712f);
                    float h3 = frac(sin(seed * 73.41f + fi * 23.89f) * 31415.9265f);

                    // Organic 2D polar/cone scatter (radial distance biased toward cluster interior, zero collinear dots!)
                    float ang = h0 * 6.2831853f;
                    float rad = sqrt(h1) * lerp(0.58f, 0.84f, age01);
                    float cx = cos(ang) * rad * 0.88f;
                    float cy = sin(ang) * rad * 0.85f + (h3 - 0.5f) * 0.18f;

                    // Power-law droplet size distribution: 1-2 crisp water drops + 6 fine sparkling spray pearls!
                    float sizePow = pow(h2, 2.05f);
                    float radius = lerp(0.036f, 0.092f, sizePow) * ageShrink;
                    float halfSeg = radius * (beadStretch - 1.0f) / max(aspect, 1.0f) * 1.15f;

                    float2 d = float2(p.x - cx, (p.y - clamp(p.y, cy - halfSeg, cy + halfSeg)) * (aspect * 0.62f));
                    float dist = length(d);
                    float aa = max(fwidth(dist) * 1.25f, 0.018f);
                    float bead = 1.0f - smoothstep(radius - aa, radius + aa, dist);

                    // Soft radial envelope fade near quad edge so beads never clip abruptly
                    float edgeFade = smoothstep(1.0f, 0.72f, max(abs(p.x), abs(p.y)));
                    bead *= edgeFade;

                    if (bead > mask)
                    {
                        mask = bead;
                        float invR = rcp(max(radius, 0.02f));
                        localNormal2D = clamp(d * invR, -1.0f.xx, 1.0f.xx);
                        glintWeight = saturate(1.0f - dist * invR) * (0.55f + 0.45f * sizePow);
                    }
                }

                // Brief organic mist-spray halo connecting dense droplets only at initial burst (age01 < 0.25)
                float burstLink = smoothstep(0.28f, 0.02f, age01);
                if (burstLink > 1e-3f)
                {
                    float r2 = dot(p * float2(1.15f, 0.95f), p * float2(1.15f, 0.95f));
                    float coreMist = pow(saturate(1.0f - r2), 2.4f) * burstLink * 0.22f;
                    mask = max(mask, coreMist);
                }

                return saturate(mask);
            }

            float4 FragSpray(Varyings input) : SV_Target
            {
                float age01 = input.particleInfo.x;
                float seed = input.particleInfo.y;
                float visualLayer = input.particleInfo.z;
                float particleOpacity = input.particleInfo.w;

                float aspectStretch = input.extraInfo.x;
                float flipX = input.extraInfo.z;
                float viewZ = input.extraInfo.w;

                // Pixel-exact 3D open-deck dry hull exclusion: prevents crashing bow/side spray from clipping into dry cockpits
                if (VividIsInsideOceanHullCutout(input.worldPos))
                    discard;

                // Soft near-camera distance fade so particles never pop abruptly into the lens
                float nearCamFade = smoothstep(0.75f, 2.10f, viewZ);
                if (nearCamFade <= 1e-3f)
                    discard;

                float shape = 0.0f;
                float sparkleBoost = 0.0f;
                float thickness = 0.5f;
                float3 V = SafeNormalize(_WorldSpaceCameraPos - input.worldPos);
                float3 surfaceN = SafeNormalize(V * 0.45f + float3(0.0f, 0.85f, 0.0f));

                if (visualLayer > 0.5f && visualLayer < 1.5f)
                {
                    // ---------------------------------------------------------
                    // Layer 1: High-Speed Ballistic Droplet Streak Cluster
                    // ---------------------------------------------------------
                    float glintW = 0.0f;
                    float2 dropN2 = 0.0f.xx;
                    shape = EvaluateDropletClusterMask(input.uv, seed, age01, aspectStretch, glintW, dropN2);
                    if (shape <= 1e-3f)
                        discard;

                    sparkleBoost = glintW * (0.85f - 0.35f * age01);
                    thickness = 0.32f;
                    surfaceN = SafeNormalize(
                        input.axisRightWS * (dropN2.x * 0.65f)
                        + input.axisUpWS * (dropN2.y * 0.45f)
                        + V * 0.65f
                        + float3(0.0f, 0.25f, 0.0f));
                }
                else if (visualLayer < 0.5f)
                {
                    // ---------------------------------------------------------
                    // Layer 0: Cohesive Directional Torn Splash Sheet + Alpha Erosion
                    // ---------------------------------------------------------
                    float2 tileMin, tileMax;
                    float2 atlasUV = ComputeAtlasTileUV(input.uv, seed, flipX, tileMin, tileMax);
                    float4 atlas = _SprayAtlasTex.Sample(sampler_LinearClamp, atlasUV);

                    float sheetCore = atlas.r;
                    float crownDrops = atlas.g;
                    float erosionField = atlas.b;
                    float relief = atlas.a;

                    // Soft aerated threshold erosion: frothy crashing plumes tear gracefully into lacy webs & fine droplets
                    // with ZERO cutout paint-splatter sticker edges!
                    float erodeSignal = sheetCore * (0.42f + 0.88f * erosionField);
                    float erodeLow = lerp(0.04f, 0.56f, pow(age01, 0.90f));
                    float erodeSoft = lerp(0.32f, 0.46f, age01);
                    float erodedSheet = smoothstep(erodeLow, erodeLow + erodeSoft, erodeSignal);
                    // Modulate by aerated relief so edges feather organically while frothy ridges remain bright
                    erodedSheet *= lerp(0.48f, 1.0f, saturate(relief * 1.35f));

                    // Satellite crown pearls remain crisp & sparkling even as the aerated web dissipates!
                    float pearlLife = smoothstep(0.95f, 0.12f, age01);
                    float pearls = smoothstep(0.20f, 0.75f, crownDrops) * pearlLife;

                    shape = saturate(max(erodedSheet, pearls * 0.95f));
                    if (shape <= 1e-3f)
                        discard;

                    sparkleBoost = pearls * 0.72f + saturate(erodedSheet * (1.0f - age01)) * 0.25f;
                    thickness = saturate(relief * 0.80f + erodedSheet * 0.20f);

                    // Derive crisp liquid-sheet micro-normal from atlas relief gradient (eliminates spherical puff look!)
                    float2 texelStep = float2(2.0f / 512.0f, 2.0f / 512.0f);
                    float2 padMin = tileMin + 0.008f;
                    float2 padMax = tileMax - 0.008f;
                    float hR = _SprayAtlasTex.Sample(sampler_LinearClamp, clamp(atlasUV + float2(texelStep.x, 0.0f), padMin, padMax)).a;
                    float hU = _SprayAtlasTex.Sample(sampler_LinearClamp, clamp(atlasUV + float2(0.0f, texelStep.y), padMin, padMax)).a;
                    float dX = clamp((relief - hR) * 4.5f, -1.0f, 1.0f) * flipX;
                    float dY = clamp((relief - hU) * 4.5f, -1.0f, 1.0f);

                    // Blend sculpted liquid micro-normal with macro upward/outward splash normal
                    surfaceN = SafeNormalize(
                        input.axisRightWS * (dX * 0.85f)
                        + input.axisUpWS * (dY * 0.85f + 0.35f)
                        + V * 0.55f
                        + float3(0.0f, 0.30f, 0.0f));
                }
                else
                {
                    // ---------------------------------------------------------
                    // Layer 2: Gossamer Airborne Sea-Mist Veil (atlas-driven, zero blocky value noise!)
                    // ---------------------------------------------------------
                    float2 tileMin, tileMax;
                    // Slowly drift UVs upward slightly as mist billows & disperses
                    float2 mistUV = (input.uv - 0.5f) * lerp(1.06f, 0.90f, age01) + float2(0.5f, 0.46f - age01 * 0.06f);
                    float2 atlasUV = ComputeAtlasTileUV(mistUV, seed, flipX, tileMin, tileMax);
                    float4 atlas = _SprayAtlasTex.Sample(sampler_LinearClamp, atlasUV);

                    float2 centered = input.uv * 2.0f - 1.0f;
                    float radialSoft = pow(saturate(1.0f - dot(centered, centered)), 1.65f);
                    float wisp = saturate(atlas.r * 0.65f + atlas.b * 0.45f);
                    shape = smoothstep(lerp(0.18f, 0.44f, age01), 0.92f, wisp * radialSoft * 1.45f) * radialSoft;
                    if (shape <= 1e-3f)
                        discard;

                    thickness = shape * 0.40f;
                    surfaceN = SafeNormalize(V * 0.40f + float3(0.0f, 0.85f, 0.0f));
                }

                // Layer-tuned lifetime envelope: crisp explosive birth for droplets/sheets, gentle fade-in for mist
                float birthFade = (visualLayer > 1.5f) ? smoothstep(0.0f, 0.22f, age01) : smoothstep(0.0f, 0.07f, age01);
                float deathPow = (visualLayer < 0.5f) ? 1.15f : ((visualLayer < 1.5f) ? 1.25f : 1.65f);
                float lifeAlpha = birthFade * pow(saturate(1.0f - age01), deathPow);

                // Soft depth particle intersection fade against hull, rocks & ocean surface
                float2 screenUV = input.positionCS.xy * _SprayRenderViewport.zw;
                float sceneRawDepth = _SpraySceneDepth.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                float softFade = 1.0f;
                if (sceneRawDepth != UNITY_RAW_FAR_CLIP_VALUE)
                {
                    float sceneViewZ = LinearEyeDepth(sceneRawDepth, _ZBufferParams);
                    // Tighter depth softness on sharp droplets so they stay crisp near rock faces & hulls
                    float invDepthRange = _SprayAmbientAndTint.w * ((visualLayer > 0.5f && visualLayer < 1.5f) ? 2.2f : 1.0f);
                    softFade = saturate((sceneViewZ - viewZ) * invDepthRange);
                    if (softFade <= 1e-3f)
                        discard;
                }

                // Layer-calibrated opacity scaling:
                //   Overlapping aerated sheets blend into lush frothy plumes (no cutout stamps);
                //   Droplets read crisp & sparkling; Mist stays gossamer & atmospheric!
                float layerOpacityBoost = (visualLayer < 0.5f) ? 1.28f : ((visualLayer < 1.5f) ? 1.90f : 0.62f);
                float alpha = saturate(shape * lifeAlpha * softFade * nearCamFade * particleOpacity * _SpraySunRadiance.w * layerOpacityBoost);
                if (alpha <= 1e-3f)
                    discard;

                // World-space directional VSM shadow (primary) with screen-space shadow fallback:
                // keeps spray inside dark cliff/hull shadows naturally moody while sunlit crests & arcs blaze bright!
                float directShadow = 1.0f;
                if (_VSMWorldSampleEnabled != 0)
                {
                    directShadow = VividSampleDirectionalVSMWorldSpace(input.worldPos, float3(0.0f, 1.0f, 0.0f), 1.5f);
                }
                else if (_SprayClimateParams.y > 0.5f)
                {
                    directShadow = saturate(_SprayDirShadow.SampleLevel(sampler_LinearClamp, screenUV, 0).r);
                }
                // Thin aerated spray receives modest translucent multi-scatter bleed inside shadows (never pitch-black ink)
                float shadowLit = lerp(0.12f, 1.0f, directShadow);

                // Dual-lobe Henyey-Greenstein translucent liquid scattering + dynamic sky/sunset/storm/lightning lighting
                float3 L = SafeNormalize(_SpraySunDirAndElev.xyz);
                float sunElev = _SpraySunDirAndElev.w;
                float storm01 = _SprayClimateParams.x;
                float skyLumScale = max(_SprayClimateParams.z, 0.05f);
                float lightningSurge = _SprayClimateParams.w;

                // Soft-knee HDR rolloff preserves warm sunset radiance & electric lightning surges without midday blowout
                float3 rawSun = max(_SpraySunRadiance.rgb, 0.0f.xxx);
                float3 sunRad = rawSun / (1.0f + rawSun * 0.14f);

                float cosTheta = dot(-V, L);
                const float gFwd = 0.68f;
                float gFwd2 = gFwd * gFwd;
                float hgFwd = (1.0f - gFwd2) / max(4.0f * PI * pow(max(1.0f + gFwd2 - 2.0f * gFwd * cosTheta, 0.10f), 1.5f), 0.08f);

                const float gBack = -0.22f;
                float gBack2 = gBack * gBack;
                float hgBack = (1.0f - gBack2) / max(4.0f * PI * pow(max(1.0f + gBack2 - 2.0f * gBack * cosTheta, 0.18f), 1.5f), 0.12f);

                float wrapDiffuse = saturate(dot(surfaceN, L) * 0.58f + 0.42f);

                // Climate-harmonized liquid albedo: cool marine foam at noon, subtly warmed at sunset, moody slate in storm
                float sunsetT = (1.0f - smoothstep(0.08f, 0.36f, saturate(L.y))) * (1.0f - storm01);
                float3 noonCore = float3(0.76f, 0.87f, 0.93f);
                float3 sunsetCore = float3(0.92f, 0.83f, 0.76f);
                float3 stormCore = float3(0.66f, 0.76f, 0.82f);
                float3 coreTint = lerp(lerp(noonCore, sunsetCore, sunsetT * 0.65f), stormCore, storm01);
                float3 rimTint = lerp(float3(0.97f, 0.99f, 1.00f), float3(1.00f, 0.95f, 0.88f), sunsetT * 0.55f);
                float rimFactor = saturate(wrapDiffuse * 0.70f * shadowLit + (1.0f - thickness) * 0.35f + sparkleBoost * 0.45f * directShadow);
                float3 sprayAlbedo = lerp(coreTint, rimTint, rimFactor);

                // Sharp sunlit specular sparkle strictly gated by directShadow (zero fake sparkles inside dark shadows!)
                float3 H = SafeNormalize(L + V);
                float dropletSpec = pow(saturate(dot(surfaceN, H)), 24.0f) * sparkleBoost * 0.90f * directShadow;
                float silverLining = min(hgFwd, 1.85f) * lerp(0.32f, 0.58f, 1.0f - thickness) * lerp(1.0f, 0.42f, storm01);

                float3 directLit = sunRad * ((wrapDiffuse * 0.34f + hgBack * 0.45f + silverLining) * shadowLit + dropletSpec) * sunElev;

                // Live dynamic sky/weather/lightning ambient: combine Sky IBL (when present) with live SkyAtmosphere/Fog sync
                float3 dynamicAmbient = _SprayAmbientAndTint.rgb;
                if (VividHasSkyIBL())
                {
                    float3 iblSky = max(VividSampleSkyIBL(surfaceN, 0.92f), 0.0f.xxx);
                    float3 iblSynced = iblSky * lerp(1.0f, skyLumScale, 0.65f);
                    dynamicAmbient = lerp(iblSynced, dynamicAmbient, saturate(0.35f + storm01 * 0.30f + lightningSurge * 0.55f));
                }
                float3 ambientLit = dynamicAmbient * lerp(0.52f, 0.38f, thickness);

                // Electric sky/bolt flash scatter during storm lightning strikes (even in shadowed troughs!)
                float3 lightningLit = float3(0.84f, 0.93f, 1.00f) * (lightningSurge * lerp(0.35f, 0.78f, 1.0f - thickness));

                float3 sprayPreExposed = VividApplyPreExposure(sprayAlbedo * (directLit + ambientLit + lightningLit));

                // Blend with UE5 aerial perspective so distant breaking spindrift sits naturally in atmosphere
                float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.worldPos, input.positionCS.xy);
                float3 finalRgb = sprayPreExposed * envFog.a + envFog.rgb;

                // Premultiplied alpha output
                return float4(max(finalRgb, 0.0f.xxx) * alpha, alpha);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
