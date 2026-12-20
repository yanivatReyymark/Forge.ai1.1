using UnityEngine;

public class LidarPixelsMapping
{
    public static Texture2D GenerateMapping(float[] verticalsAngles, int sequencesCount, Camera camera)
    {
        int framePixelsWidth = camera.targetTexture.width;
        int framePixelsHeight = camera.targetTexture.height;

        
        short[] inverseMappingData = new short[sequencesCount * verticalsAngles.Length * 2];
        float[] rayErrors = new float[sequencesCount * verticalsAngles.Length];

        for (int i = 0; i < sequencesCount * verticalsAngles.Length; i++)
        {
            inverseMappingData[2 * i + 0] = -1;
            inverseMappingData[2 * i + 1] = -1;
            
            rayErrors[i] = float.PositiveInfinity;
        }

        // --- Camera geometry ---
        float tanHalfV = Mathf.Tan(0.5f * camera.fieldOfView * Mathf.Deg2Rad);
        float tanHalfH = camera.aspect * tanHalfV;

        float cameraHalfHorizontalAngle =
            Mathf.Rad2Deg * Mathf.Atan(tanHalfH);

        float pitch = camera.transform.localEulerAngles.x;
        Quaternion pitchRot = Quaternion.Euler(pitch, 0f, 0f);

        // --- Main loop ---
        for (int i = 0; i < framePixelsWidth; i++)
        {
            for (int j = 0; j < framePixelsHeight; j++)
            {
                // --- Ray in camera local basis (NO rotation) ---
                float u = 2.0f * ((i + 0.5f) / (float)framePixelsWidth)  - 1.0f;
                float v = 2.0f * ((j + 0.5f) / (float)framePixelsHeight) - 1.0f;
                Vector3 dir = new Vector3(u * tanHalfH, v * tanHalfV, 1.0f).normalized;

                // --- Apply ONLY local pitch ---
                dir = pitchRot * dir;

                // --- Angles ---
                float theta = Mathf.Rad2Deg * Mathf.Atan2(dir.y, Mathf.Sqrt(dir.x * dir.x + dir.z * dir.z));
                float phi = Mathf.Rad2Deg * Mathf.Atan2(dir.x, dir.z);

                // --- Horizontal FOV clip ---
                if (Mathf.Abs(phi) > cameraHalfHorizontalAngle)
                    continue;

                // --- Find closest vertical LiDAR channel ---
                int verticalIndex = -1;
                float smallestRayError = float.PositiveInfinity;

                for (int vId = 0; vId < verticalsAngles.Length; vId++)
                {
                    float err = Mathf.Abs(theta - verticalsAngles[vId]);
                    if (err < smallestRayError)
                    {
                        smallestRayError = err;
                        verticalIndex = vId;
                    }
                }

                if (verticalIndex < 0)
                    continue;

                // --- Horizontal LiDAR index ---
                int horizontalIndex = Mathf.FloorToInt((0.5f * (phi / cameraHalfHorizontalAngle) + 0.5f) * sequencesCount);

                if (horizontalIndex < 0 || horizontalIndex >= sequencesCount)
                    continue;

                int dataIndex = verticalIndex * sequencesCount + horizontalIndex;

                if (smallestRayError < rayErrors[dataIndex])
                {
                    rayErrors[dataIndex] = smallestRayError;
                    inverseMappingData[2 * dataIndex + 0] = (short)i;
                    inverseMappingData[2 * dataIndex + 1] = (short)j;
                }
            }
        }

        //Step 2 : create inverse mapper resource

        Texture2D mapper = new Texture2D(framePixelsWidth, framePixelsHeight, TextureFormat.RG32, false);
        short[] mapperData = new short[framePixelsWidth * framePixelsHeight * 2];

        for(int i = 0; i < sequencesCount; i ++)
        {
            for(int j = 0; j < verticalsAngles.Length; j ++)
            {
                short px = inverseMappingData[2 * (j * sequencesCount + i) + 0];
                short py = inverseMappingData[2 * (j * sequencesCount + i) + 1];

                if (px == -1)
                    continue;

                mapperData[2 * (py * mapper.width + px) + 0] = (short)i;
                mapperData[2 * (py * mapper.width + px) + 1] = (short)j;
            }
        }

        mapper.SetPixelData(mapperData, 0);
        mapper.Apply();

        return mapper;
    }
}


