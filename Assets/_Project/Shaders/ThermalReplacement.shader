Shader "Hidden/ThermalReplacement"
{
    Properties
    {
        _ThermalTemperature ("Thermal Temperature (Normalized)", Range(0, 1)) = 0.5
        _ThermalEmissivity ("Thermal Emissivity", Range(0, 1)) = 0.9
        _PaletteLUT ("Palette LUT", 2D) = "white" {}
        _AmbientTemperature ("Ambient Temperature (Normalized)", Range(0, 1)) = 0.5
        _EdgeCoolStrength ("Edge Cooling Strength", Range(0, 1)) = 0.3
        [Toggle(_ALPHA_TEST)] _AlphaTest ("Alpha Test", Float) = 0
        _MainTex ("Texture (for alpha)", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

        [Header(Sensor Realism)]
        _NoiseStrength ("Sensor Noise (NETD)", Range(0, 0.1)) = 0.02
        _VignetteStrength ("Vignette Strength", Range(0, 1)) = 0.3
        _AtmosphereStrength ("Atmosphere Attenuation", Range(0, 1)) = 0.15
        _AtmosphereMaxDist ("Atmosphere Max Distance", Range(10, 500)) = 100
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
            Name "Thermal"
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
                float _Cutoff;
                float _AmbientTemperature;
                float _EdgeCoolStrength;
                float _NoiseStrength;
                float _VignetteStrength;
                float _AtmosphereStrength;
                float _AtmosphereMaxDist;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            // Global palette LUT (set by ThermalCamera)
            TEXTURE2D(_PaletteLUT);
            SAMPLER(sampler_PaletteLUT);

            // Hash function for noise generation
            float hash(float2 p)
            {
                return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453);
            }

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float, _ThermalTemperature)
                UNITY_DEFINE_INSTANCED_PROP(float, _ThermalEmissivity)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 viewDirWS : TEXCOORD2;
                float3 positionWS : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.viewDirWS = GetWorldSpaceNormalizeViewDir(positionWS);
                output.positionWS = positionWS;
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                //#if defined(_ALPHA_TEST)
                    float4 texColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                    clip(texColor.a - _Cutoff);
                //#endif

                float temp = UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalTemperature);
                float emissivity = UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalEmissivity);

                // Edge cooling: at grazing angles, surfaces reflect more ambient temperature
                // This effect is stronger for low-emissivity materials (like metals)
                float3 normalWS = normalize(input.normalWS);
                float3 viewDirWS = normalize(input.viewDirWS);
                float NdotV = saturate(dot(normalWS, viewDirWS));
                float edgeFactor = pow(1.0 - NdotV, 1.5);

                // Low emissivity = more reflection of ambient, enhanced at edges
                float reflectivity = 1.0 - emissivity;
                float edgeCool = edgeFactor * reflectivity * _EdgeCoolStrength;

                // Blend toward ambient temperature at edges based on reflectivity
                float finalTemp = lerp(temp, _AmbientTemperature, edgeCool);

                // Atmospheric attenuation: distant objects fade toward ambient.
                // HDRP uses camera-relative rendering, so positionWS is already relative to
                // the camera. GetCurrentViewPosition() returns 0 in that case (and the real
                // camera position when camera-relative rendering is off), which keeps this
                // distance correct either way. Using _WorldSpaceCameraPos here would
                // subtract the camera offset twice.
                float dist = length(input.positionWS - GetCurrentViewPosition());
                float atmosFade = saturate(dist / _AtmosphereMaxDist) * _AtmosphereStrength;
                finalTemp = lerp(finalTemp, _AmbientTemperature, atmosFade);

                finalTemp = saturate(finalTemp);

                // Sensor noise (simulates NETD - Noise Equivalent Temperature Difference).
                // HDRP has no ComputeScreenPos; in the fragment stage positionCS holds pixel
                // coordinates, and _ScreenSize.zw is (1/width, 1/height).
                float2 screenUV = input.positionCS.xy * _ScreenSize.zw;
                float noise = hash(screenUV * 1000.0 + _Time.y * 60.0);
                finalTemp += (noise - 0.5) * _NoiseStrength;
                finalTemp = saturate(finalTemp);

                // Sample the palette LUT using final temperature
                float3 thermalColor = SAMPLE_TEXTURE2D(_PaletteLUT, sampler_PaletteLUT, float2(finalTemp, 0.5)).rgb;

                // Vignette: darken edges to simulate lens characteristics
                float2 vignetteUV = screenUV - 0.5;
                float vignette = 1.0 - dot(vignetteUV, vignetteUV) * _VignetteStrength * 2.0;
                thermalColor *= saturate(vignette);

                return float4(thermalColor, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
