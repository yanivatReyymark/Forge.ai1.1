Shader "LiDAR/DistancesSuperSampling"
{
    Properties
    {
        _MainDepthmap("DepthMap", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        LOD 100

        Pass
        {
            ZTest  Off
            ZWrite Off
            Blend  Off

            CGPROGRAM
            #pragma vertex   vert
            #pragma fragment frag

            /************************Vertex Shader***************************/
            struct VsOutput
            {
                float4 position : SV_Position;
                float2 texcoord : TEXCOORD;
            };

            VsOutput vert(float4 position : POSITION)
            {
                VsOutput output;
                output.position = UnityObjectToClipPos(position);
                output.texcoord = position.xy;
                return output;
            }


            /************************Pixel Shader***************************/
            
            uniform sampler2D _DistancesMap;
            uniform float4x4  _SensorViewProjection;

            uniform float4 _SphericalRegion;

           

            float frag(VsOutput input) : SV_Target
            {
                float phi   = lerp(_SphericalRegion.x, _SphericalRegion.y, input.texcoord.x);
                float theta = lerp(_SphericalRegion.z, _SphericalRegion.w, input.texcoord.y);

                float cosPhi, sinPhi, cosTheta, sinTheta;
                sincos(phi, sinPhi, cosPhi);
                sincos(theta, sinTheta, cosTheta);

                float4 dir = float4(sinPhi * cosTheta, sinTheta, cosPhi * cosTheta, 1.0f);
                float4 proj = mul(_SensorViewProjection, dir);
                proj /= -proj.w;

                return tex2D(_DistancesMap, 0.5 * proj.xy + 0.5).r;
            }

            ENDCG
        }
    }
}
