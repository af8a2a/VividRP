Shader "Hidden/VividRP/FinalBlit"
{
    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }
        Pass
        {
            Name "Blit"
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local _ HDR_ENCODING

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #if defined(HDR_ENCODING)
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ACES.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/HDROutput.hlsl"
            #endif

            TEXTURE2D(_BlitTexture);
            SAMPLER(sampler_BlitTexture);
            float4 _BlitScaleBias;
            float4 _HDROutputParams;

            #define DYNAMIC_SCALING_APPLY_SCALEBIAS(uv)  DynamicScalingApplyScaleBias(uv, _BlitScaleBias)
            #define DYNAMIC_SCALING_REMOVE_SCALEBIAS(uv) DynamicScalingRemoveScaleBias(uv, _BlitScaleBias)

            struct Attributes
            {
                uint vertexID : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                float2 screenUV   : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                float4 pos = GetFullScreenTriangleVertexPosition(input.vertexID);
                float2 uv = GetFullScreenTriangleTexCoord(input.vertexID);

                output.positionCS = pos;
                output.uv = DYNAMIC_SCALING_APPLY_SCALEBIAS(uv);
                output.screenUV = uv;
                return output;
            }

            float4 Frag(Varyings input) : SV_Target
            {
                float4 color = SAMPLE_TEXTURE2D(_BlitTexture, sampler_BlitTexture, input.uv);
                #if defined(HDR_ENCODING)
                color.rgb = OETF(color.rgb, _HDROutputParams.y);
                #endif
                return color;
            }
            ENDHLSL
        }

        // Pass 1: Unified DebugViewPresenter composite (Fullscreen / Slider / Overlay PiP / Overview Strip)
        Pass
        {
            Name "DebugViewComposite"
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VertComposite
            #pragma fragment FragComposite
            #pragma multi_compile_local _ HDR_ENCODING

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #if defined(HDR_ENCODING)
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/ACES.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/HDROutput.hlsl"
            #endif

            #define VIVID_DEBUG_COMPOSITE_FULLSCREEN 0
            #define VIVID_DEBUG_COMPOSITE_SLIDER 1
            #define VIVID_DEBUG_COMPOSITE_OVERLAY 2
            #define VIVID_DEBUG_COMPOSITE_OVERVIEW_STRIP 3

            TEXTURE2D(_SourceTexture);
            TEXTURE2D(_DebugTexture);
            float4 _SourceScaleBias;
            float4 _DebugScaleBias;
            float4 _DebugCompositeParams; // x: mode, y: sliderSplit01, z: opacity, w: channelMode
            float4 _DebugOverlayRect;     // xy: min visualUV, zw: max visualUV
            float4 _DebugViewportParams;  // xy: viewport size, z: visualFlipY, w: unused
            float4 _ToonOutlineDebugParams; // x: ToonOutlineDebugMode, y: split, zw: jitter in visual UV
            float4 _HDROutputParams;

            struct CompositeAttributes
            {
                uint vertexID : SV_VertexID;
            };

            struct CompositeVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 screenUV   : TEXCOORD0;
            };

            CompositeVaryings VertComposite(CompositeAttributes input)
            {
                CompositeVaryings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
                output.screenUV = GetFullScreenTriangleTexCoord(input.vertexID);
                return output;
            }

            float3 ApplyDebugChannelMode(float4 sampleValue, int channelMode)
            {
                if (channelMode == 1) return sampleValue.rrr;
                if (channelMode == 2) return sampleValue.ggg;
                if (channelMode == 3) return sampleValue.bbb;
                if (channelMode == 4) return sampleValue.aaa;
                return sampleValue.rgb;
            }

            float3 SampleDebugVisual(float2 visualUV, int channelMode)
            {
                // Both sides reference the same coverage texture. In side-by-side mode
                // fit the whole frame in each half at its original aspect ratio.
                int outlineMode = (int)_ToonOutlineDebugParams.x;
                float split = _ToonOutlineDebugParams.y;
                float2 uv = visualUV;
                if (outlineMode == 2 && channelMode == 0)
                {
                    split = 0.5;
                    uv = float2(frac(visualUV.x * 2.0), visualUV.y * 2.0 - 0.5);
                    if (uv.y < 0.0 || uv.y > 1.0)
                        return float3(0.065, 0.075, 0.095);
                }

                if (outlineMode != 0)
                    uv += _ToonOutlineDebugParams.zw;
                float2 debugUV = DynamicScalingApplyScaleBias(saturate(uv), _DebugScaleBias);
                float4 rawDebug = SAMPLE_TEXTURE2D_LOD(_DebugTexture, sampler_LinearClamp, debugUV, 0);
                if (outlineMode == 0)
                    return ApplyDebugChannelMode(rawDebug, channelMode);

                // The visible hull replaces the surface stroke at the same pixel.
                // The translucent ribbon can overlap either, so composite it last.
                float hull = rawDebug.r;
                float surface = rawDebug.g;
                float ribbon = rawDebug.b;
                float total = lerp(saturate(hull + surface), 1.0, ribbon);
                if (channelMode != 0)
                    return ApplyDebugChannelMode(float4(rawDebug.rgb, total), channelMode);

                if (outlineMode == 7) // Added Ink on Scene, also inside the PiP rectangle
                {
                    float2 sceneUV = float2(visualUV.x,
                        _DebugViewportParams.z > 0.5 ? 1.0 - visualUV.y : visualUV.y);
                    sceneUV = DynamicScalingApplyScaleBias(sceneUV, _SourceScaleBias);
                    float3 scene = SAMPLE_TEXTURE2D_LOD(_SourceTexture, sampler_LinearClamp, sceneUV, 0).rgb;
                    scene = lerp(scene, float3(0.0, 0.86, 1.0), surface);
                    return lerp(scene, float3(1.0, 0.145, 0.0), ribbon);
                }

                // Map coverage to perceptual contrast on white. Keep the raw channel views linear.
                if (outlineMode == 6) // Stroke Sources
                {
                    float3 graphite = float3(0.20, 0.23, 0.28);
                    float3 blue = float3(0.04, 0.31, 0.85);
                    float3 vermilion = float3(0.91, 0.14, 0.06);
                    float3 paper = 1.0 - hull * (1.0 - graphite) - surface * (1.0 - blue);
                    paper = lerp(paper, vermilion, ribbon);
                    return paper * paper;
                }

                float coverage = total;
                if (outlineMode == 1 || outlineMode == 2) // Wipe or side by side
                {
                    if (split > 0.0 && split < 1.0 && abs(visualUV.x - split) * _DebugViewportParams.x < 0.8)
                        return float3(0.055, 0.385, 0.430);
                    coverage = visualUV.x < split ? hull : total;
                }
                else if (outlineMode == 3)
                    coverage = hull;
                else if (outlineMode == 5)
                    coverage = saturate(total - hull);
                float paper = 1.0 - coverage;
                return (paper * paper).xxx;
            }

            float4 FragComposite(CompositeVaryings input) : SV_Target
            {
                float2 sceneUV = DynamicScalingApplyScaleBias(input.screenUV, _SourceScaleBias);
                float4 sceneColor = SAMPLE_TEXTURE2D_LOD(_SourceTexture, sampler_LinearClamp, sceneUV, 0);

                // visualUV: (0,0) = visual top-left on screen, (1,1) = visual bottom-right on screen.
                float2 visualUV = float2(
                    input.screenUV.x,
                    _DebugViewportParams.z > 0.5 ? (1.0 - input.screenUV.y) : input.screenUV.y);

                // Both sides are complete post-TSR images. The split never enters a temporal history.
                if ((int)_ToonOutlineDebugParams.x == 8)
                {
                    float split = saturate(_ToonOutlineDebugParams.y);
                    float2 hullUV = DynamicScalingApplyScaleBias(visualUV, _DebugScaleBias);
                    float4 hull = SAMPLE_TEXTURE2D_LOD(_DebugTexture, sampler_LinearClamp, hullUV, 0);
                    float4 result = visualUV.x < split ? hull : sceneColor;
                    if (split > 0.0 && split < 1.0 && abs(visualUV.x - split) * _DebugViewportParams.x < 0.8)
                        result.rgb = float3(0.055, 0.385, 0.430);
                    return result;
                }

                int mode = (int)round(_DebugCompositeParams.x);
                float sliderSplit = saturate(_DebugCompositeParams.y);
                float opacity = saturate(_DebugCompositeParams.z);
                int channelMode = (int)round(_DebugCompositeParams.w);

                float3 finalRGB = sceneColor.rgb;

                if (mode == VIVID_DEBUG_COMPOSITE_FULLSCREEN)
                {
                    float3 debugRGB = SampleDebugVisual(visualUV, channelMode);
                    finalRGB = lerp(sceneColor.rgb, debugRGB, opacity);
                }
                else if (mode == VIVID_DEBUG_COMPOSITE_SLIDER)
                {
                    if (visualUV.x >= sliderSplit)
                    {
                        float3 debugRGB = SampleDebugVisual(visualUV, channelMode);
                        finalRGB = lerp(sceneColor.rgb, debugRGB, opacity);
                    }

                    if (sliderSplit > 0.001 && sliderSplit < 0.999)
                    {
                        float distPx = abs(visualUV.x - sliderSplit) * _DebugViewportParams.x;
                        if (distPx < 1.0)
                            finalRGB = float3(0.96, 0.96, 0.98);
                        else if (distPx < 2.25)
                            finalRGB = float3(0.06, 0.06, 0.08);
                    }
                }
                else if (mode == VIVID_DEBUG_COMPOSITE_OVERLAY)
                {
                    float2 rectMin = _DebugOverlayRect.xy;
                    float2 rectMax = _DebugOverlayRect.zw;
                    float2 rectSize = max(rectMax - rectMin, 1e-4);
                    bool inside = all(visualUV >= rectMin) && all(visualUV <= rectMax);
                    if (inside)
                    {
                        float2 localUV = (visualUV - rectMin) / rectSize;
                        float3 debugRGB = SampleDebugVisual(localUV, channelMode);
                        finalRGB = lerp(sceneColor.rgb, debugRGB, opacity);

                        float2 edgeDistPx = min(visualUV - rectMin, rectMax - visualUV) * _DebugViewportParams.xy;
                        float minEdgePx = min(edgeDistPx.x, edgeDistPx.y);
                        if (minEdgePx < 1.25)
                            finalRGB = float3(0.92, 0.92, 0.95);
                        else if (minEdgePx < 2.5)
                            finalRGB = float3(0.06, 0.06, 0.08);
                    }
                }
                else if (mode == VIVID_DEBUG_COMPOSITE_OVERVIEW_STRIP)
                {
                    const float stripStartY = 2.0 / 3.0;
                    if (visualUV.y >= stripStartY)
                    {
                        float2 stripUV = float2(visualUV.x, (visualUV.y - stripStartY) * 3.0);
                        float3 debugRGB = SampleDebugVisual(stripUV, channelMode);
                        finalRGB = lerp(sceneColor.rgb, debugRGB, opacity);
                    }
                }

                #if defined(HDR_ENCODING)
                finalRGB = OETF(finalRGB, _HDROutputParams.y);
                #endif

                return float4(finalRGB, sceneColor.a);
            }
            ENDHLSL
        }
    }
}
