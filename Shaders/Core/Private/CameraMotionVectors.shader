Shader "Hidden/VividRP/CameraMotionVectors"
{
    Properties
    {
        [NoScaleOffset] _CameraDepthTexture("Camera Depth", 2D) = "white" {}
        [HideInInspector] _StencilRef("_StencilRef", Int) = 32
        [HideInInspector] _StencilMask("_StencilMask", Int) = 32
    }

    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }

        HLSLINCLUDE
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
        #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"

        TEXTURE2D_X_FLOAT(_CameraDepthTexture);

        #define VIVIDRP_CAMERA_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD (0.01 * _ScreenSize.zw)

        struct CameraMotionAttributes
        {
            uint vertexID : SV_VertexID;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct CameraMotionVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        CameraMotionVaryings Vert(CameraMotionAttributes input)
        {
            CameraMotionVaryings output;

            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

            output.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
            output.uv = GetFullScreenTriangleTexCoord(input.vertexID);
            return output;
        }

        float2 ComputeClampedCameraMotionUV(float4 positionCSNoJitter, float4 previousPositionCSNoJitter, float maxClipMotion)
        {
            float2 positionNDC = positionCSNoJitter.xy * rcp(positionCSNoJitter.w);
            float2 previousPositionNDC = previousPositionCSNoJitter.xy * rcp(previousPositionCSNoJitter.w);
            float2 motionVector = positionNDC - previousPositionNDC;

            motionVector.x = abs(motionVector.x) < VIVIDRP_CAMERA_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD.x ? 0.0 : motionVector.x;
            motionVector.y = abs(motionVector.y) < VIVIDRP_CAMERA_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD.y ? 0.0 : motionVector.y;
            motionVector = clamp(
                motionVector,
                -maxClipMotion + VIVIDRP_CAMERA_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD,
                maxClipMotion - VIVIDRP_CAMERA_MOTION_VECTOR_MICRO_MOVEMENT_THRESHOLD);

#if UNITY_UV_STARTS_AT_TOP
            motionVector.y = -motionVector.y;
#endif

            return motionVector * 0.5;
        }
        ENDHLSL

        // Pass 0: Camera-only motion vectors (fast path when no GPU-Driven meshlets moved or forced NoMotion).
        // Writes only RT0 (R16G16_SFloat); RT1 (ObjectMotionDepth) stays at fast-cleared 0.0 via ColorMask 0 1.
        Pass
        {
            Name "Camera Motion Vectors"
            ColorMask RG 0
            ColorMask 0 1
            Cull Off
            ZWrite Off
            ZTest Less
            Stencil
            {
                WriteMask [_StencilMask]
                ReadMask [_StencilMask]
                Ref [_StencilRef]
                Comp NotEqual
            }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment FragCameraOnly

            float2 FragCameraOnly(CameraMotionVaryings input) : SV_Target0
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                uint2 pixelCoord = uint2(input.positionCS.xy);
                float depth = LOAD_TEXTURE2D_X_LOD(_CameraDepthTexture, pixelCoord, 0).x;

                float3 positionWS = ComputeWorldSpacePosition(input.uv, depth, UNITY_MATRIX_I_VP);
                float4 positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(positionWS, 1.0));
                float4 previousPositionCSNoJitter = mul(_PrevViewProjMatrix, float4(positionWS, 1.0));
                if (positionCSNoJitter.w <= 0.0 || previousPositionCSNoJitter.w <= 0.0)
                    return float2(0.0, 0.0);

                return ComputeClampedCameraMotionUV(positionCSNoJitter, previousPositionCSNoJitter, 1.0);
            }
            ENDHLSL
        }

        // Pass 1: Camera + GPU-Driven meshlet rigid motion / ForceNoMotion vectors.
        // Writes RT0 (R16G16_SFloat motionUV) and RT1 (R16_SFloat signed ObjectMotionDepth ratio / -1.0 NoMotion).
        Pass
        {
            Name "Camera And Meshlet Motion Vectors"
            ColorMask RG 0
            ColorMask R 1
            Cull Off
            ZWrite Off
            ZTest Less
            Stencil
            {
                WriteMask [_StencilMask]
                ReadMask [_StencilMask]
                Ref [_StencilRef]
                Comp NotEqual
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment FragCameraAndMeshlet

            #include "Packages/com.vivid.render-pipelines/Runtime/SubSystem/PrimitiveScene/VividPrimitiveSceneTypes.cs.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividVisibilityBuffer.hlsl"

            Texture2D<uint2> _MotionVisibility;
            StructuredBuffer<VividLegacyInstanceMappingData> _VividLegacyInstanceMappingData;
            StructuredBuffer<VividPrimitiveDrawSectionData> _VividPrimitiveDrawSectionData;
            StructuredBuffer<VividPrimitiveData> _VividPrimitiveData;
            StructuredBuffer<VividPrimitiveTransformData> _VividPrimitiveTransformData;
            StructuredBuffer<VividPrimitivePreviousTransformData> _VividPrimitivePreviousTransformData;
            uint _VividPrimitiveCount, _VividPrimitiveDrawSectionCount, _VividLegacyInstanceMappingCount, _VividPrimitiveSceneDirectEnabled;

            VividMotionVectorOutput FragCameraAndMeshlet(CameraMotionVaryings input)
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                uint2 pixelCoord = uint2(input.positionCS.xy);
                float depth = LOAD_TEXTURE2D_X_LOD(_CameraDepthTexture, pixelCoord, 0).x;

                float3 positionWS = ComputeWorldSpacePosition(input.uv, depth, UNITY_MATRIX_I_VP);
                float4 positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(positionWS, 1.0));
                float4 previousPositionCSNoJitter = mul(_PrevViewProjMatrix, float4(positionWS, 1.0));

                bool objectVelocity = false;
                uint2 packedVisibility = _MotionVisibility.Load(int3(pixelCoord, 0));
                uint primitiveIndex = 0xffffffffu;
                uint primitiveGeneration = 0u;
                if (IsPackedVisibilityBufferValueValid(packedVisibility))
                {
                    uint instanceIndex = UnpackVisibilityBufferInstanceID(packedVisibility.x);
                    if (_VividPrimitiveSceneDirectEnabled != 0u)
                    {
                        if (instanceIndex < _VividPrimitiveDrawSectionCount)
                        {
                            VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
                            if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) != 0u)
                            {
                                primitiveIndex = section.PrimitiveIndex;
                                primitiveGeneration = section.PrimitiveGeneration;
                            }
                        }
                    }
                    else if (instanceIndex < _VividLegacyInstanceMappingCount)
                    {
                        VividLegacyInstanceMappingData mapping = _VividLegacyInstanceMappingData[instanceIndex];
                        if ((mapping.Flags & 1u) != 0u)
                        {
                            primitiveIndex = mapping.PrimitiveIndex;
                            primitiveGeneration = mapping.PrimitiveGeneration;
                        }
                    }
                }

                if (primitiveIndex < _VividPrimitiveCount)
                {
                    VividPrimitiveData primitive = _VividPrimitiveData[primitiveIndex];
                    if (primitive.Generation == primitiveGeneration)
                    {
                        if ((primitive.Flags & VIVIDPRIMITIVEFLAGS_FORCE_NO_MOTION) != 0u)
                            return EncodeNoMotionVector();
                        if ((primitive.Flags & VIVIDPRIMITIVEFLAGS_OBJECT_MOTION) != 0u
                            && primitive.PreviousTransformIndex != 0xffffffffu)
                        {
                            float4 local = mul(_VividPrimitiveTransformData[primitive.TransformIndex].WorldToObjectMatrix, float4(positionWS, 1.0));
                            float4 previousWS = mul(_VividPrimitivePreviousTransformData[primitive.PreviousTransformIndex].PreviousObjectToWorldMatrix, local);
                            if (any(abs(previousWS.xyz - positionWS) > 1e-5))
                            {
                                previousPositionCSNoJitter = mul(_PrevViewProjMatrix, previousWS);
                                objectVelocity = true;
                            }
                        }
                    }
                }

                if (positionCSNoJitter.w <= 0.0 || previousPositionCSNoJitter.w <= 0.0)
                    return EncodeNoMotionVector();

                VividMotionVectorOutput output;
                output.motionUV = ComputeClampedCameraMotionUV(
                    positionCSNoJitter,
                    previousPositionCSNoJitter,
                    objectVelocity ? 2.0 : 1.0);
                output.objectMotionDepth = objectVelocity
                    ? VividEncodeObjectMotionDepthRatio(
                        positionCSNoJitter.z * rcp(positionCSNoJitter.w),
                        previousPositionCSNoJitter.z * rcp(previousPositionCSNoJitter.w))
                    : VIVIDRP_OBJECT_MOTION_DEPTH_NONE;
                return output;
            }
            ENDHLSL
        }
    }

    FallBack Off
}
