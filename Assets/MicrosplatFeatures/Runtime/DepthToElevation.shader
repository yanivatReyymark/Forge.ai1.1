// HDRP full-screen pass : converts the capture camera's (orthographic) depth buffer into
// world-space elevation (metres), same convention as ExtructionTools/Elevation.
// _Params = (cameraY, near, far, 0). Used by ProximityColliderStreamer.
Shader "Hidden/Realscape/DepthToElevation"
{
    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" }
        Pass
        {
            Name "DepthToElevation"
            ZWrite Off ZTest Always Cull Off Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            #include "Packages/com.unity.render-pipelines.high-definition/Runtime/ShaderLibrary/ShaderVariables.hlsl"

            TEXTURE2D_X(_SourceDepth);
            float4 _Params;

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings o;
                o.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                return o;
            }

            float Frag(Varyings i) : SV_Target
            {
                float d = LOAD_TEXTURE2D_X(_SourceDepth, uint2(i.positionCS.xy)).r;
                #if UNITY_REVERSED_Z
                    d = 1.0 - d;
                #endif
                float eye = _Params.y + d * (_Params.z - _Params.y);   // orthographic : linear
                return _Params.x - eye;                                 // world Y
            }
            ENDHLSL
        }
    }
    Fallback Off
}
