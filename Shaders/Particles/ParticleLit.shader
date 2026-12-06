Shader "VividRP/Particles/Lit"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Opaque, 0, Transparent, 1)] _SurfaceType("Surface Type", Float) = 1.0
        [SubEnum(SurfaceOptions, Alpha, 0, Premultiply, 1, Additive, 2, Multiply, 3)] _BlendMode("Blend Mode", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _AlphaCutoffEnable("Alpha Clipping", Float) = 0.0
        [Sub(SurfaceOptions)] _AlphaCutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _CullMode("Cull", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _TransparentZWrite("Transparent ZWrite", Float) = 0.0
        [Sub(SurfaceOptions)] _QueueOffset("Queue Offset", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _ReceiveShadows("Receive Shadows (VSM)", Float) = 1.0
        [Sub(SurfaceOptions)] _ShadowOpacityScale("Shadow Opacity Scale", Range(0.0, 2.0)) = 1.0
        [SubToggle(SurfaceOptions, _)] _FogEnabled("Receive Fog", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ApplyPreExposure("Apply Pre-Exposure", Float) = 1.0
        [HideInInspector] _TransparentSortPriority("Transparent Sort Priority", Float) = 0.0
        [HideInInspector] _DoubleSidedEnable("Double Sided Enable", Float) = 1.0

        [Main(SoftParticles, _, off, off)] _SoftParticlesGroup("Soft Particles", Float) = 0
        [SubToggle(SoftParticles, _)] _SoftParticlesEnabled("Enable Soft Particles", Float) = 0.0
        [Sub(SoftParticles)] _SoftParticlesNearFadeDistance("Near Fade Distance", Float) = 0.0
        [Sub(SoftParticles)] _SoftParticlesFarFadeDistance("Far Fade Distance", Float) = 1.0

        [Main(SurfaceInputs, _, on, off)] _SurfaceInputs("Surface Inputs", Float) = 1
        [MainTexture] [Tex(SurfaceInputs, _UnlitColor)] _UnlitColorMap("Albedo Map", 2D) = "white" {}
        [HideInInspector] [MainColor] _UnlitColor("Color", Color) = (1, 1, 1, 1)
        [Tex(SurfaceInputs, _BumpScale)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Float) = 1.0
        [Sub(SurfaceInputs)] _Metallic("Metallic", Range(0.0, 1.0)) = 0.0
        [Sub(SurfaceInputs)] _Smoothness("Smoothness", Range(0.0, 1.0)) = 0.25
        [Sub(SurfaceInputs)] _BillboardNormalBlend("Billboard Spherical Normal", Range(0.0, 1.0)) = 0.65
        [HideInInspector] _AlphaRemapMin("Alpha Remap Min", Float) = 0.0
        [HideInInspector] _AlphaRemapMax("Alpha Remap Max", Float) = 1.0

        [Main(Translucency, _, on, off)] _TranslucencyGroup("Scattering & Emission", Float) = 1
        [Sub(Translucency)] _BacklitTranslucency("Backlit Translucency", Range(0.0, 2.0)) = 0.45
        [Sub(Translucency)] _BacklitColor("Backlit Tint", Color) = (1, 1, 1, 1)
        [Sub(Translucency)] _BacklitWrap("Diffuse Wrap", Range(0.0, 1.0)) = 0.35
        [Sub(Translucency)] [HDR] _EmissionColor("Emission Color", Color) = (0, 0, 0, 0)
        [Sub(Translucency)] _EmissionMap("Emission Map", 2D) = "white" {}

        [HideInInspector] _SrcBlend("__src", Float) = 5.0
        [HideInInspector] _DstBlend("__dst", Float) = 10.0
        [HideInInspector] _AlphaSrcBlend("__alphaSrc", Float) = 1.0
        [HideInInspector] _AlphaDstBlend("__alphaDst", Float) = 10.0
        [HideInInspector] _ZWrite("__zw", Float) = 0.0

        [HideInInspector] _MainTex("Albedo Map", 2D) = "white" {}
        [HideInInspector] _Color("Color", Color) = (1, 1, 1, 1)
        [HideInInspector] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [HideInInspector] _BaseMap("Base Map", 2D) = "white" {}
        [HideInInspector] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        [HideInInspector] _VividParticleRenderMode("Vivid Particle Render Mode", Float) = 0.0
        [HideInInspector] _VividParticleSharedData("Vivid Particle Shared Data", Vector) = (0, 0, 0, 0)
        [HideInInspector] _VividParticleSpanSharedData("Vivid Particle Span Shared Data", Vector) = (0, 0, 0, 0)
        [HideInInspector] _VividParticlePositionSize("Vivid Particle Position Size", Vector) = (0, 0, 0, 1)
        [HideInInspector] _VividParticleRotation("Vivid Particle Rotation", Vector) = (0, 0, 0, 1)
        [HideInInspector] _VividParticleVelocityStretch("Vivid Particle Velocity Stretch", Vector) = (0, 1, 0, 1)
        [HideInInspector] _VividParticleScale("Vivid Particle Scale", Vector) = (1, 1, 1, 1)
        [HideInInspector] _VividParticleUV("Vivid Particle UV", Vector) = (0, 0, 1, 1)
        [HideInInspector] _VividParticleCustomData1("Vivid Particle Custom Data 1", Vector) = (0, 0, 0, 0)
        [HideInInspector] _VividParticleCustomData2("Vivid Particle Custom Data 2", Vector) = (0, 0, 0, 0)
        [HideInInspector] _VividParticleMeshIndex("Vivid Particle Mesh Index", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "VividRenderPipeline"
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" "VividVSMCaster" = "2" "VividVSMConservativeBounds" = "1" }

            ZWrite On
            ZTest LEqual
            Cull [_CullMode]
            ColorMask 0

            HLSLPROGRAM
                #define VIVIDRP_SHADERPASS_SHADOW_CASTER 1
                #pragma target 5.0
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma multi_compile _ DOTS_INSTANCING_ON
                #pragma multi_compile_vertex _ VIVID_GPU_PARTICLES
                #pragma multi_compile_fragment _ VIVID_VSM_CASTER
                #pragma require randomwrite : VIVID_VSM_CASTER
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex Vert
                #pragma fragment FragShadow
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividForward"
            Tags { "LightMode" = "VividForward" }

            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            ZWrite [_ZWrite]
            ZTest LEqual
            Cull [_CullMode]

            HLSLPROGRAM
                #pragma target 5.0
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma multi_compile _ DOTS_INSTANCING_ON
                #pragma multi_compile_vertex _ VIVID_GPU_PARTICLES
                #pragma multi_compile _ PROBE_VOLUMES_L1 PROBE_VOLUMES_L2
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _NORMALMAP
                #pragma vertex Vert
                #pragma fragment FragLit
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitPass.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitForward.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "SRPDefaultUnlit"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            ZWrite [_ZWrite]
            ZTest LEqual
            Cull [_CullMode]

            HLSLPROGRAM
                #pragma target 5.0
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma multi_compile _ DOTS_INSTANCING_ON
                #pragma multi_compile_vertex _ VIVID_GPU_PARTICLES
                #pragma multi_compile _ PROBE_VOLUMES_L1 PROBE_VOLUMES_L2
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _NORMALMAP
                #pragma vertex Vert
                #pragma fragment FragLit
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitPass.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitForward.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            ColorMask RGBA
            ZWrite On
            ZTest LEqual
            Cull [_CullMode]
            Stencil
            {
                WriteMask 32
                Ref 32
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
                #define VIVID_PARTICLE_MOTION_VECTORS_PASS 1
                #pragma target 4.5
                #pragma multi_compile_instancing
                #pragma multi_compile _ DOTS_INSTANCING_ON
                #pragma multi_compile_vertex _ VIVID_GPU_PARTICLES
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex Vert
                #pragma fragment FragMotionVectors
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ScenePickingPass"
            Tags { "LightMode" = "Picking" }

            ZWrite On
            ZTest LEqual
            Cull [_CullMode]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma editor_sync_compilation
                #pragma multi_compile_instancing
                #pragma multi_compile _ DOTS_INSTANCING_ON
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex Vert
                #pragma fragment FragPicking
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "SceneSelectionPass"
            Tags { "LightMode" = "SceneSelectionPass" }

            ZWrite On
            ZTest LEqual
            Cull [_CullMode]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma editor_sync_compilation
                #pragma multi_compile_instancing
                #pragma multi_compile _ DOTS_INSTANCING_ON
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex Vert
                #pragma fragment FragSceneSelection
                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleLitPass.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ParticleLitShaderGUI"

    FallBack Off
}
