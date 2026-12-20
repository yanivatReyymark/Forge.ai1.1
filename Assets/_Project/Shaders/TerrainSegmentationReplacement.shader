Shader "Hidden/TerrainSegmentationReplacement"
{
    // Segmentation for Unity Terrain.
    //
    // Terrain cannot carry a MaterialTag: it has no Renderer, so there is no
    // MaterialPropertyBlock to write per-object class values into. Instead this shader derives
    // the class from the terrain's own splatmap, which the terrain system binds as _Control0.
    //
    // IMPORTANT: this only works when the custom pass overrides the *shader* rather than the
    // *material* (DrawRenderersCustomPass.overrideMode = Shader). Overriding the material
    // discards the terrain's per-chunk texture bindings, and _Control0 comes back empty.
    //
    // Layer mapping for the Givat Nili terrain (see TerrainData.terrainLayers):
    //   layer 0 "Base"     -> the photogrammetry basemap  -> ground class
    //   layer 1 "VegGrass" -> painted vegetation          -> vegetation class
    Properties
    {
        _GroundColor     ("Ground Class Colour",     Color) = (0.55, 0.35, 0.15, 1)
        _VegetationColor ("Vegetation Class Colour", Color) = (0.05, 0.58, 0.0, 1)
        _VegetationCutoff("Vegetation Weight Cutoff", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderType"     = "Opaque"
            "RenderPipeline" = "HDRenderPipeline"
            "Queue"          = "Geometry"
        }

        Pass
        {
            Name "Segmentation"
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

            // Deliberately NOT in a UnityPerMaterial cbuffer.
            //
            // This shader is applied through DrawRenderersCustomPass in *shader* override mode,
            // which keeps the object's existing material - here HDRP/TerrainLit, which has no
            // idea about these properties. Anything declared per-material therefore reads back
            // as zero (the first attempt rendered the whole terrain black, because
            // _VegetationColor was 0 and the cutoff of 0 matched every pixel).
            //
            // Declared as plain uniforms they can be fed with Shader.SetGlobal*, which binds
            // regardless of which material the object carries.
            float4 _GroundColor;
            float4 _VegetationColor;
            float  _VegetationCutoff;

            // Bound per-terrain by Unity's terrain system.
            TEXTURE2D(_Control0);
            SAMPLER(sampler_Control0);
            float4 _Control0_ST;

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
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);

                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                // Terrain UV0 already spans 0..1 across the chunk, which is exactly the
                // splatmap's parameterisation - no _ST scaling needed.
                output.uv = input.uv;
                return output;
            }

            float4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                // R = weight of layer 0 (Base / ground), G = weight of layer 1 (VegGrass).
                float4 control = SAMPLE_TEXTURE2D(_Control0, sampler_Control0, input.uv);

                // Hard classification rather than a blend: segmentation output must be a flat
                // class colour, never an interpolated value that matches no class.
                return (control.g >= _VegetationCutoff) ? _VegetationColor : _GroundColor;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
