Shader "Hidden/VividRP/Editor/FurShellPicking"
{
    Properties
    {
        _Cull("Cull", Float) = 2.0
        _FurLength("Fur Length", Float) = 0.0
        _PickingShellHeight("Picking Shell Height", Range(0.0, 1.0)) = 0.55
        _UseUv7SmoothNormal("Use UV7 Smooth Normal", Float) = 0.0
        _UseUv2CombFlow("Use UV2 Comb Flow", Float) = 0.0
        _VertexLengthMaskWeight("Vertex Length Mask Weight", Float) = 0.0
        _CombDirWS("Comb Dir WS", Vector) = (0.0, -1.0, 0.0, 0.0)
        _CombBendStrength("Comb Bend Strength", Float) = 0.0
        _GravityWS("Gravity WS", Vector) = (0.0, -1.0, 0.0, 0.0)
        _GravityStrength("Gravity Strength", Float) = 0.0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" }

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            float4x4 unity_ObjectToWorld;
            float4x4 unity_WorldToObject;
            float4x4 unity_MatrixVP;

            float _FurLength;
            float _PickingShellHeight;
            float _UseUv7SmoothNormal;
            float _UseUv2CombFlow;
            float _VertexLengthMaskWeight;
            float4 _CombDirWS;
            float _CombBendStrength;
            float4 _GravityWS;
            float _GravityStrength;

            float4 _SelectionID;
            int _ObjectId;
            int _PassValue;

            struct FurPickingAttributes
            {
                float3 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float3 uv2CombOS  : TEXCOORD2;
                float4 uv7Smooth  : TEXCOORD7;
                float4 color      : COLOR;
            };

            struct FurPickingVaryings
            {
                float4 positionCS : SV_POSITION;
            };

            float3 SafeNormalizePicking(float3 v)
            {
                float lenSq = dot(v, v);
                return lenSq > 1e-8f ? v * rsqrt(lenSq) : float3(0.0f, 1.0f, 0.0f);
            }

            FurPickingVaryings VertFurEditorPicking(FurPickingAttributes input)
            {
                FurPickingVaryings o;

                float3 nOS = SafeNormalizePicking(input.normalOS);
                if (_UseUv7SmoothNormal > 0.5f && dot(input.uv7Smooth.xyz, input.uv7Smooth.xyz) > 0.01f)
                {
                    float3 tOS = input.tangentOS.xyz - nOS * dot(input.tangentOS.xyz, nOS);
                    float tLenSq = dot(tOS, tOS);
                    if (tLenSq > 1e-6f)
                    {
                        tOS *= rsqrt(tLenSq);
                        float3 bOS = SafeNormalizePicking(cross(nOS, tOS) * (input.tangentOS.w < 0.0f ? -1.0f : 1.0f));
                        float3 smoothTS = SafeNormalizePicking(input.uv7Smooth.xyz);
                        nOS = SafeNormalizePicking(tOS * smoothTS.x + bOS * smoothTS.y + nOS * smoothTS.z);
                    }
                }

                float3 posWS = mul(unity_ObjectToWorld, float4(input.positionOS, 1.0f)).xyz;
                float h = saturate(_PickingShellHeight);
                float effLen = max(_FurLength, 0.0f) * lerp(1.0f, saturate(input.color.r), saturate(_VertexLengthMaskWeight));
                if (h > 1e-5f && effLen > 1e-5f)
                {
                    float3 normalWS = SafeNormalizePicking(mul(nOS, (float3x3)unity_WorldToObject));
                    float3 combWS = _CombDirWS.xyz;
                    if (_UseUv2CombFlow > 0.5f && dot(input.uv2CombOS, input.uv2CombOS) > 0.01f)
                        combWS = mul((float3x3)unity_ObjectToWorld, input.uv2CombOS);

                    float3 projComb = combWS - normalWS * dot(combWS, normalWS);
                    combWS = dot(projComb, projComb) > 1e-6f ? SafeNormalizePicking(projComb) : SafeNormalizePicking(combWS);

                    float h2 = h * h;
                    posWS += normalWS * (h * effLen)
                           + combWS * (h2 * effLen * max(_CombBendStrength, 0.0f))
                           + _GravityWS.xyz * (h2 * effLen * max(_GravityStrength, 0.0f));
                }

                o.positionCS = mul(unity_MatrixVP, float4(posWS, 1.0f));
                return o;
            }
        ENDHLSL

        Pass
        {
            Name "ScenePickingPass"
            Tags { "LightMode" = "Picking" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma editor_sync_compilation
                #pragma vertex VertFurEditorPicking
                #pragma fragment FragFurEditorPicking

                float4 FragFurEditorPicking(FurPickingVaryings input) : SV_Target
                {
                    return _SelectionID;
                }
            ENDHLSL
        }

        Pass
        {
            Name "SceneSelectionPass"
            Tags { "LightMode" = "SceneSelectionPass" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma editor_sync_compilation
                #pragma vertex VertFurEditorPicking
                #pragma fragment FragFurEditorSelection

                float4 FragFurEditorSelection(FurPickingVaryings input) : SV_Target
                {
                    return float4(_ObjectId, _PassValue, 1.0f, 1.0f);
                }
            ENDHLSL
        }
    }

    FallBack Off
}
