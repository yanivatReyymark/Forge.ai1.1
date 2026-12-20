Shader "Clear/UintTexture"
{
    Properties
    {
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 100

        Pass
        {
            ZWrite Off
            ZTest Off
            Blend Off

            CGPROGRAM
            
            #pragma vertex   vert
            #pragma fragment frag

            float4 vert(float4 position : POSITION) : SV_Position
            {
                return UnityObjectToClipPos(float4(position.xyz, 1.0f));
            }

            uniform uint _ClearValue;

            uint frag(float4 position : SV_Position) : SV_Target
            {
                return _ClearValue;
            }

            ENDCG
        }
    }
}
