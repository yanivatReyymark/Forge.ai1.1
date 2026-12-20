Shader "Sensor/WriteDistanceShader"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        LOD 100

        Pass
        {
            ZTest  Off
            ZWrite Off
            Blend  Off
            Cull   Back
            Conservative True


            CGPROGRAM
            #pragma target 5.0
            #pragma vertex   vert
            #pragma fragment frag
            #pragma geometry geom


            //Structures...
            struct VsOutput
            {
                float4 viewPos  : VIEW_POS;
            };

            struct GsOutput
            {
                float4 position : SV_POSITION;
                float3 p0       : _P0;
                float3 p1       : _P1;
                float3 p2       : _P2;
            };


            /***************************Vertex Shader********************************/

            VsOutput vert(float4 position : POSITION)
            {
                VsOutput output;
                output.viewPos = mul(UNITY_MATRIX_MV, position);
                return output;
            }


            /***************************Geometry Shader********************************/

            [maxvertexcount(3)]
            void geom(triangle VsOutput input[3], inout TriangleStream<GsOutput> triStream)
            {
                GsOutput vertex;
                vertex.p0 = float3(input[0].viewPos.xy, -input[0].viewPos.z);
                vertex.p1 = float3(input[1].viewPos.xy, -input[1].viewPos.z);
                vertex.p2 = float3(input[2].viewPos.xy, -input[2].viewPos.z);

                for (int i = 0; i < 3; i++)
                {
                    vertex.position = mul(UNITY_MATRIX_P, input[i].viewPos);
                    triStream.Append(vertex);
                }

                triStream.RestartStrip();
            }


            /***************************Pixel Shader********************************/

            uniform RWTexture2D<int> _DistancesMap : register(u1);
            uniform float4           _SphericalRegion;


            //The Möller–Trumbore' Algoritum for Ray-Triangle Intersection
            bool RayTriangleIntersection(float3 rayOrigin, float3 rayDirection, float3 p0, float3 p1, float3 p2, out float distance)
            {
                const float3 e0 = p1 - p0;
                const float3 e1 = p0 - p2;
                float3 triangleNormal = cross(e1, e0);

                const float3 e2 = (1.0f / dot(triangleNormal, rayDirection)) * (p0 - rayOrigin);
                const float3 i = cross(rayDirection, e2);

                float3 barycentricCoord;
                barycentricCoord.y = dot(i, e1);
                barycentricCoord.z = dot(i, e0);
                barycentricCoord.x = 1.0 - (barycentricCoord.z + barycentricCoord.y);
                distance = dot(triangleNormal, e2);

                return (distance > 0.00001f) && (0.0f <= barycentricCoord.x) && (0.0f <= barycentricCoord.y) && (0.0f <= barycentricCoord.z);
            }

            float frag(GsOutput input) : SV_Target
            {
                //Compute phi and theta...
                float2 pixelCoord = 2.0f * (input.position.xy / _ScreenParams.xy) - 1.0f;
                float3 dir = float3(pixelCoord.x / abs(UNITY_MATRIX_P[0][0]), pixelCoord.y / abs(UNITY_MATRIX_P[1][1]), 1.0f);

                float centerTheta = -0.5f * (_SphericalRegion.z + _SphericalRegion.w);
                float cosCenter, sinCenter;
                sincos(centerTheta, sinCenter, cosCenter);
                dir.zy = float2(cosCenter * dir.z + sinCenter * dir.y, -sinCenter * dir.z + cosCenter * dir.y);//Preform global vertical rotation

                float phi   = atan(dir.x / dir.z);
                float theta = atan(dir.y / length(dir.xz));

                
                //Round Phi and Theta to its closest leagal value...
                float width, height;
                _DistancesMap.GetDimensions(width, height);

                float deltaPhi   = (_SphericalRegion.y - _SphericalRegion.x) / height;
                float deltaTheta = (_SphericalRegion.w - _SphericalRegion.z) / width;

                int i = (int)((phi - _SphericalRegion.x) / deltaPhi);
                int j = (int)((theta - _SphericalRegion.z) / deltaTheta);

                phi   = _SphericalRegion.x + (i + 0.5f) * deltaPhi;
                theta = _SphericalRegion.z + (j + 0.5f) * deltaTheta;

                //Compute the ray direction and preform ray-triangle intersection...
                float cosClosestPhi, sinClosestPhi, cosClosestTheta, sinClosestTheta;
                sincos(phi, sinClosestPhi, cosClosestPhi);
                sincos(theta, sinClosestTheta, cosClosestTheta);
                dir = float3(sinClosestPhi * cosClosestTheta, sinClosestTheta, cosClosestPhi * cosClosestTheta);
                dir.zy = float2(cosCenter * dir.z - sinCenter * dir.y, sinCenter * dir.z + cosCenter * dir.y);//Reverse vertical rotation of the direction

                float distance;
                if (RayTriangleIntersection(float3(0.0f, 0.0f, 0.0f), normalize(dir), input.p0, input.p1, input.p2, distance))
                {
                    InterlockedMin(_DistancesMap[int2(j, i)], (distance / 0.002f)); // Flip i and j for catch frendly
                    return 1.0f;
                }
                
                return 0.0f;
            }

            ENDCG
        }
    }
}
