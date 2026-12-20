Shader "LiDAR/ShowDistancesMap"
{
    Properties
    {
        _DistancesMap("Texture", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 100

        Pass
        {
            ZWrite Off
            ZTest  Off
            Blend  Off

            CGPROGRAM
            
            #pragma vertex   vert
            #pragma fragment frag


            struct VsOutput
            {
                float4 position : SV_POSITION;
                float2 texcoord : TEXCOORD;
            };

            VsOutput vert(float4 position : POSITION)
            {
                VsOutput output;

                output.position = UnityObjectToClipPos(float4(position.xyz, 1.0f));
                output.texcoord = position.xy;

                return output;
            }

            uniform Texture2D<int> _DistancesMap;

            fixed4 frag(VsOutput input) : SV_Target
            {
                float width, height;
                _DistancesMap.GetDimensions(width, height);

                float f = (float)_DistancesMap[int2(input.texcoord.x * width, input.texcoord.y * height)] * 0.002f;
                return fixed4(f, f, f, 1.0f);
            }

            ENDCG
        }
    }
}
