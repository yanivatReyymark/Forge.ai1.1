Shader "Hidden/TerrainSensorReplacement"
{
    // Sensor output for Unity Terrain, for all three sensors.
    //
    // WHY THIS EXISTS
    // Terrain has no Renderer component, so it cannot carry a MaterialTag and there is no
    // MaterialPropertyBlock to write per-object class values into. The class is therefore derived
    // from the terrain's own splatmap, which the terrain system binds as _Control0:
    //   R = weight of terrain layer 0 ("Base", the photogrammetry basemap) -> ground class
    //   G = weight of terrain layer 1 ("VegGrass", painted vegetation)     -> vegetation class
    //
    // TWO THINGS THAT MUST NOT CHANGE
    //
    // 1. This must be applied with DrawRenderersCustomPass.overrideMode = Shader, never Material.
    //    Overriding the material throws away the per-chunk textures the terrain system binds, and
    //    _Control0 comes back empty - the whole terrain then collapses to a single class.
    //
    // 2. The class values below must NOT sit in a UnityPerMaterial cbuffer. In shader-override
    //    mode the object keeps its own material (HDRP/TerrainLit), which knows nothing about
    //    these names, so per-material values read back as zero. The first working attempt
    //    rendered the terrain solid black for exactly this reason: the colour was 0 and the
    //    cutoff was 0, so every pixel matched the vegetation branch and returned black.
    //    As plain uniforms they can be supplied with Shader.SetGlobal*, which binds regardless
    //    of material. SensorCustomPassSetup.PushTerrainClassValues() does that.
    Properties { }

    SubShader
    {
        Tags
        {
            "RenderType"     = "Opaque"
            "RenderPipeline" = "HDRenderPipeline"
            "Queue"          = "Geometry"
        }

        HLSLINCLUDE
        #pragma vertex vert
        #pragma multi_compile_instancing

        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"

        // Fed globally - see the note above.
        float4 _SensorGroundSeg;
        float4 _SensorVegSeg;
        float  _SensorGroundNIR;
        float  _SensorVegNIR;
        float  _SensorGroundTemp;   // already normalised to MaterialTag's 0-36 C range
        float  _SensorVegTemp;
        float  _SensorGroundTempC;  // absolute, for the LWIR pass
        float  _SensorVegTempC;
        float  _SensorVegCutoff;

        TEXTURE2D(_Control0);
        SAMPLER(sampler_Control0);

        TEXTURE2D(_PaletteLUT);
        SAMPLER(sampler_PaletteLUT);

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv         : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv         : TEXCOORD0;
            float3 positionAWS : TEXCOORD1;   // absolute world position (stable noise, no camera-relative swim)
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        Varyings vert(Attributes input)
        {
            Varyings output;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
            // Terrain UV0 already spans 0..1 across the chunk, matching the splatmap exactly.
            output.uv = input.uv;
            output.positionAWS = GetAbsolutePositionWS(TransformObjectToWorld(input.positionOS.xyz));
            return output;
        }

        float Hash21(float2 p)
        {
            p = frac(p * float2(123.34, 456.21));
            p += dot(p, p + 45.32);
            return frac(p.x * p.y);
        }

        // Smooth value noise in -1..1.
        float ValueNoise(float2 p)
        {
            float2 i = floor(p);
            float2 f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = Hash21(i);
            float b = Hash21(i + float2(1, 0));
            float c = Hash21(i + float2(0, 1));
            float d = Hash21(i + float2(1, 1));
            return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y) * 2.0 - 1.0;
        }

        // Thermal texture of the ground: patches of sun-warmed / shaded / damp soil at a few scales
        // (about +-4 K in total). Placeholder until real soil / time-of-day heating is modelled.
        float GroundThermalVariation(float2 xz)
        {
            return 2.2 * ValueNoise(xz / 18.0)
                 + 1.3 * ValueNoise(xz / 4.5 + 17.0)
                 + 0.6 * ValueNoise(xz / 0.9 + 41.0);
        }

        // 1 where the pixel is vegetation. Deliberately a hard classification, never a blend:
        // a segmentation image must only ever contain exact class values.
        float IsVegetation(float2 uv)
        {
            float4 control = SAMPLE_TEXTURE2D(_Control0, sampler_Control0, uv);
            return step(_SensorVegCutoff, control.g);
        }
        ENDHLSL

        Pass
        {
            Name "Segmentation"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On ZTest LEqual Cull Back

            HLSLPROGRAM
            #pragma fragment frag
            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                return lerp(_SensorGroundSeg, _SensorVegSeg, IsVegetation(input.uv));
            }
            ENDHLSL
        }

        Pass
        {
            Name "NIR"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On ZTest LEqual Cull Back

            HLSLPROGRAM
            #pragma fragment frag
            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                // No albedo modulation here: the terrain's own basemap is not bound under
                // shader override, so reflectance alone carries the signal. Vegetation is
                // strongly reflective in NIR, bare soil much less so.
                float r = lerp(_SensorGroundNIR, _SensorVegNIR, IsVegetation(input.uv));
                return float4(r, r, r, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Thermal"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On ZTest LEqual Cull Back

            HLSLPROGRAM
            #pragma fragment frag
            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float temp = lerp(_SensorGroundTemp, _SensorVegTemp, IsVegetation(input.uv));
                float3 c = SAMPLE_TEXTURE2D(_PaletteLUT, sampler_PaletteLUT, float2(saturate(temp), 0.5)).rgb;
                return float4(c, 1);
            }
            ENDHLSL
        }

        Pass
        {
            // LWIR sensor: writes absolute temperature in C (R), emissivity (G) and range (B) into a
            // float target - see LWIRScenePass. Not a colour.
            Name "LWIR"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZWrite On ZTest LEqual Cull Back

            HLSLPROGRAM
            #pragma fragment frag
            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                float veg = IsVegetation(input.uv);
                float temp = lerp(_SensorGroundTempC, _SensorVegTempC, veg);
                temp += GroundThermalVariation(input.positionAWS.xz) * lerp(1.0, 0.5, veg);
                return float4(temp, 0.95, 0, 1);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
