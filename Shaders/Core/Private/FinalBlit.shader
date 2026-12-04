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
                float2 debugUV = DynamicScalingApplyScaleBias(saturate(visualUV), _DebugScaleBias);
                float4 rawDebug = SAMPLE_TEXTURE2D_LOD(_DebugTexture, sampler_LinearClamp, debugUV, 0);
                return ApplyDebugChannelMode(rawDebug, channelMode);
            }

            float4 FragComposite(CompositeVaryings input) : SV_Target
            {
                float2 sceneUV = DynamicScalingApplyScaleBias(input.screenUV, _SourceScaleBias);
                float4 sceneColor = SAMPLE_TEXTURE2D_LOD(_SourceTexture, sampler_LinearClamp, sceneUV, 0);

                // visualUV: (0,0) = visual top-left on screen, (1,1) = visual bottom-right on screen.
                float2 visualUV = float2(
                    input.screenUV.x,
                    _DebugViewportParams.z > 0.5 ? (1.0 - input.screenUV.y) : input.screenUV.y);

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
