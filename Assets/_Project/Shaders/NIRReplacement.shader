Shader "Hidden/NIRReplacement"
{
    Properties
    {
        _MainTex ("Albedo Texture", 2D) = "white" {}
        _Color ("Base Color", Color) = (1, 1, 1, 1)
        _NIRReflectance ("NIR Reflectance", Range(0, 1)) = 0.5
        [Toggle(_ALPHA_TEST)] _AlphaTest ("Alpha Test", Float) = 0
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _LWIRAlphaClip ("Alpha clip (1 = on)", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "HDRenderPipeline"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "NIR"
            Tags
            {
                "LightMode" = "SRPDefaultUnlit"
            }

            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma shader_feature_local _ALPHA_TEST

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _Color;
                float _NIRReflectance;
                float _Cutoff;
                float _LWIRAlphaClip;   // from MaterialTag: 0 for materials that are not alpha tested
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                // Sample the material's albedo texture
                float4 albedo = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _Color;

                // Opaque HDRP/Lit materials ignore their texture alpha, which can be anything: clipping
                // on it punched holes in kerbs and walls (same rule as LWIRReplacement).
                clip(lerp(1.0, albedo.a - _Cutoff, step(0.5, _LWIRAlphaClip)));

                // Convert albedo to grayscale using luminance formula
                float albedoGray = dot(albedo.rgb, float3(0.299, 0.587, 0.114));

                // Final NIR intensity = texture detail × material reflectance
                float nirIntensity = albedoGray * _NIRReflectance;

                return float4(nirIntensity, nirIntensity, nirIntensity, albedo.a);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
