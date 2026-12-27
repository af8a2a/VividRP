Shader "Hidden/VividRP/ToonLookDev/JawContour"
{
    Properties
    {
        _InkColor("Jaw Ink", Color) = (0.22, 0.074, 0.119, 0.98)
        _InkWidth("Peak Width (px)", Range(0, 6)) = 2.4
        _InkVertexWidth("Face Vertex R Width Influence", Range(0, 1)) = 0
        _InkDistanceFalloff("Distance Falloff", Range(0, 1.5)) = 0
        _InkFrontRelief("Front Close-up Opacity Reduction", Range(0, 1)) = 0
        [NoScaleOffset] _InkProfile("Pressure and Flow", 2D) = "white" {}
        _InkOutward("Outward Fraction", Range(0, 1)) = 0
        _DepthBias("Depth Bias (m)", Range(0, 0.006)) = 0.0015
    }
    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" "Queue" = "Geometry+40" "RenderType" = "Opaque" "DisableBatching" = "True" }

        HLSLINCLUDE

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLine.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _InkColor;
                float _InkWidth;
                float _DepthBias;
                float _InkDistanceFalloff;
                float _InkOutward;
                float _InkFrontRelief;
                float _InkVertexWidth;
            CBUFFER_END
            TEXTURE2D(_InkProfile);
            SAMPLER(sampler_InkProfile);
            StructuredBuffer<float4> _JawCurve;
            StructuredBuffer<float4> _JawEdges;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                noperspective float4 stroke : TEXCOORD1;
                noperspective float2 filterWeight : TEXCOORD2;
            };

            Varyings Vert(float2 ribbon : TEXCOORD0)
            {
                Varyings o = (Varyings)0;
                // Explicit sample/side survives vertex reordering in mesh optimization.
                uint i = (uint)ribbon.x;
                float side = ribbon.y;
                float4 current = _JawCurve[i];
                if (current.w < 0)
                {
                    o.positionCS = float4(2, 2, 0, 1);
                    return o;
                }
                o.positionWS = TransformObjectToWorld(current.xyz);
                float4 p = TransformWorldToHClip(o.positionWS);
                float4 a = TransformObjectToHClip(_JawCurve[max(i, 1u) - 1].xyz);
                float4 b = TransformObjectToHClip(_JawCurve[min(i + 1, 127u)].xyz);
                float2 tangent = (b.xy / b.w - a.xy / a.w) * VividToonGetScreenDimensions();
                float2 normal = float2(-tangent.y, tangent.x) * rsqrt(max(dot(tangent, tangent), 1e-10f));
                float effectiveDistance, resolution, minRaster;
                float scale = VividToonLineDistanceScale(max(abs(p.w), 0.05f), abs(_ProjMatrix[1][1]),
                    0.75f, effectiveDistance, resolution, minRaster);
                float width = _InkWidth * _ToonGlobalParams0.z * resolution * scale;
                width *= VividToonInkDistanceScale(effectiveDistance, _InkDistanceFalloff);
                float widthMask = 1.0f;
                if (_InkVertexWidth > 0.0f)
                {
                    // Follow the actual silhouette hit, including perspective correction. Old bakes
                    // have zero in w, equivalent to an unpainted (white) vertex.
                    float4 hit = _JawCurve[i + 128u];
                    uint edge = (uint)hit.x * 4u;
                    float red = 1.0f + lerp(_JawEdges[edge].w, _JawEdges[edge + 1u].w, hit.w);
                    widthMask = VividToonInkWidthMask(red, _InkVertexWidth);
                    width *= widthMask;
                }
                // The samples run left to right along the lower silhouette. Account for the
                // render target flip when choosing the side facing away from the face.
                float outward = -sign(_ProjMatrix[0][0] * _ProjMatrix[1][1]);
                float offset = side * (width * 0.5f + 1.0f) + outward * _InkOutward * width * 0.5f;
                p.xy += normal * (offset * 2.0f) * VividToonGetInvScreenSize() * p.w;
                // Move only the depth towards the camera. Keep the projected centreline fixed.
                p.z += unity_OrthoParams.w > 0.5f ? _ProjMatrix[2][2] * _DepthBias
                    : _ProjMatrix[2][3] * _DepthBias / max(p.w - _DepthBias, 1e-5f);
                o.positionCS = p;
                // Kuro's local +Z faces forward. Near a supporting edge change,
                // the face hull can uncover another sample of the ribbon.
                float facing = dot(TransformObjectToWorldDir(float3(0, 0, 1)),
                    GetWorldSpaceNormalizeViewDir(o.positionWS));
                float nearDist = VividToonInkNearDistance();
                float closeup = 1.0f - smoothstep(0.35f * nearDist, 0.65f * nearDist, effectiveDistance);
                float nearWeight = VividToonInkCloseupWeight(effectiveDistance);
                float blend = 0.0f;
                float painted = 0.0f;
                if (any(_JitterParams.xy != 0.0f))
                {
                    float frontal = smoothstep(0.91f, 0.967f, facing) * VividToonInkUpscaleWeight()
                                  * saturate(_InkFrontRelief / 0.18f);
                    blend = frontal * closeup;
                    // Outside the extreme close-up, the face can hide a different fraction
                    // of a narrow painted ribbon at each jitter phase. Keep white bakes neutral.
                    painted = frontal * (1.0f - closeup) * nearWeight * saturate(_InkOutward)
                            * (1.0f - smoothstep(0.85f, 1.0f, widthMask));
                }

                // Spread the opacity change over a wider angle. Once the ribbon
                // is fully visible, retain the original head-on coverage.
                float front = lerp(smoothstep(0.97f, 0.99f, facing), smoothstep(0.96f, 0.99f, facing), blend);
                front *= nearWeight;
                float baseFilter = blend * (1.0f - smoothstep(0.98f, 0.99f, facing));
                o.filterWeight = float2(lerp(baseFilter, 1.0f, painted), painted);
                // Compensate the extra ink exposed by shifting the footprint off the hull.
                float opacity = (1.0f - saturate(_InkFrontRelief) * front) * (1.0f - 0.05f * painted);
                o.stroke = float4(current.w, offset, width * (1.0f - 0.03f * painted), opacity);
                return o;
            }

            float JawOpacity(Varyings input)
            {
                float2 brush = SAMPLE_TEXTURE2D(_InkProfile, sampler_InkProfile, float2(input.stroke.x, 0.5f)).rg;
                // Bias coverage toward the outer half. Scale the displacement by actual
                // pressure so a dry, tapered tip stays in contact with its source edge.
                float width = input.stroke.z * brush.r;
                float outward = -sign(_ProjMatrix[0][0] * _ProjMatrix[1][1]);
                float d = input.stroke.y - outward * _InkOutward * width * 0.5f;
                float coverage = VividToonStripeCoverage(d, width);
                // A 0.25 px outward shift plus the 0.75 px tent fits the ribbon's 1 px pad.
                // Taper with pressure to keep both tips attached to the supporting edge.
                float inset = lerp(0.04f, -0.25f, input.filterWeight.y) * saturate(width) * _InkOutward;
                float filtered = VividToonInkTentCoverage(d + outward * inset, width, 1.0f / 0.75f);
                filtered += 0.105f * (1.0f - input.filterWeight.y) * filtered * (1.0f - filtered);
                coverage = lerp(coverage, filtered, input.filterWeight.x);
                return coverage * brush.g * _InkColor.a * input.stroke.w;
            }
        ENDHLSL

        Pass
        {
            Name "VividToonOutline"
            Tags { "LightMode" = "VividToonOutline" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend 0 SrcAlpha OneMinusSrcAlpha
            ColorMask RGB 0
            ColorMask 0 1
            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma vertex Vert
            #pragma fragment Frag

            float4 Frag(Varyings input) : SV_Target0
            {
                float opacity = JawOpacity(input) * (1.0f - _VividToonHullOnly);
                float3 color = VividApplyPreExposure(_InkColor.rgb);
                float4 fog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
                return float4(color * fog.a + fog.rgb, opacity);
            }
            ENDHLSL
        }

        Pass
        {
            Name "VividToonOutlineDebug"
            Tags { "LightMode" = "VividToonOutlineDebug" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            // Preserve the underlying hull and surface ink even where the ribbon overlaps.
            ColorMask B
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma vertex Vert
            #pragma fragment FragDebug

            float4 FragDebug(Varyings input) : SV_Target0
            {
                float opacity = saturate(JawOpacity(input));
                return float4(0.0f, 0.0f, opacity, opacity);
            }
            ENDHLSL
        }
    }
}
