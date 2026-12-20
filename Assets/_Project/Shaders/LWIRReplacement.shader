Shader "Hidden/LWIRReplacement"
{
    // Scene stage of the LWIR sensor. Writes, into a FLOAT render target (see LWIRScenePass):
    //   R = apparent temperature in degrees C (absolute - not normalised, not clamped)
    //   G = emissivity
    //   B = distance to the surface in metres (unused until the radiometry stage)
    //
    // Everything that makes the picture look like a sensor - optics, noise, quantisation, AGC,
    // palette - happens afterwards in LWIRSensor.shader. This stage only answers "what
    // temperature does each surface appear to have", so it is free of per-pixel noise.
    Properties
    {
        _ThermalTemperatureC ("Temperature (C)", Float) = 35
        _ThermalEmissivity ("Thermal Emissivity", Range(0, 1)) = 0.92
        _AmbientTemperatureC ("Ambient Temperature (C)", Float) = 20
        _EdgeCoolStrength ("Edge Cooling Strength", Range(0, 1)) = 0.3
        _AtmosphereStrength ("Atmosphere Attenuation", Range(0, 1)) = 0.15
        _AtmosphereMaxDist ("Atmosphere Max Distance", Range(10, 500)) = 100
        _MainTex ("Texture (for alpha)", 2D) = "white" {}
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
            Name "LWIR"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float _Cutoff;
                float _AmbientTemperatureC;
                float _EdgeCoolStrength;
                float _AtmosphereStrength;
                float _AtmosphereMaxDist;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            // Per-object values, written by MaterialTag through a MaterialPropertyBlock.
            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float, _ThermalTemperatureC)
                UNITY_DEFINE_INSTANCED_PROP(float, _ThermalEmissivity)
                UNITY_DEFINE_INSTANCED_PROP(float, _LWIRAlphaClip)      // MaterialTag sets 0 for materials that are not alpha tested
                UNITY_DEFINE_INSTANCED_PROP(float4, _ThermalHotSpotA)   // xyz centre (object space), w radius (0 = off)
                UNITY_DEFINE_INSTANCED_PROP(float, _ThermalHotSpotADelta)
                UNITY_DEFINE_INSTANCED_PROP(float4, _ThermalHotSpotB)
                UNITY_DEFINE_INSTANCED_PROP(float, _ThermalHotSpotBDelta)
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
                float3 positionOS : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            // Smooth warm patch: full delta at the centre, none at the radius.
            float HotSpot(float3 posOS, float4 spot, float delta)
            {
                float on = step(1e-4, spot.w);
                float d = length(posOS - spot.xyz) / max(spot.w, 1e-4);
                return on * delta * (1.0 - smoothstep(0.0, 1.0, d));
            }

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
                output.positionOS = input.positionOS.xyz;
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                float4 texColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                // The texture here is the source material's albedo (MaterialTag copies it into the block).
                // Opaque HDRP/Lit materials do not use its alpha, and it can be 0, which would discard the
                // whole mesh - so MaterialTag turns clipping off for them.
                float clipOn = step(0.5, UNITY_ACCESS_INSTANCED_PROP(Props, _LWIRAlphaClip));
                clip(lerp(1.0, texColor.a - _Cutoff, clipOn));

                float temp = UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalTemperatureC);
                float emissivity = UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalEmissivity);
                temp += HotSpot(input.positionOS, UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalHotSpotA), UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalHotSpotADelta));
                temp += HotSpot(input.positionOS, UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalHotSpotB), UNITY_ACCESS_INSTANCED_PROP(Props, _ThermalHotSpotBDelta));

                // Edge cooling: at grazing angles a low-emissivity surface reflects more of the
                // (cooler) environment than it emits.
                float3 normalWS = normalize(input.normalWS);
                float3 viewDirWS = normalize(input.viewDirWS);
                float NdotV = saturate(dot(normalWS, viewDirWS));
                float edgeFactor = pow(1.0 - NdotV, 1.5);
                float edgeCool = edgeFactor * (1.0 - emissivity) * _EdgeCoolStrength;
                float finalTemp = lerp(temp, _AmbientTemperatureC, edgeCool);

                // Atmosphere, as a crude fade toward ambient with range. HDRP renders camera
                // relative, so GetCurrentViewPosition() (0 in that case) keeps this distance right
                // either way; _WorldSpaceCameraPos would subtract the offset twice.
                float dist = length(input.positionWS - GetCurrentViewPosition());
                float atmosFade = saturate(dist / _AtmosphereMaxDist) * _AtmosphereStrength;
                finalTemp = lerp(finalTemp, _AmbientTemperatureC, atmosFade);

                return float4(finalTemp, emissivity, dist, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
