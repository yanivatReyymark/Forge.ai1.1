using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using System.Timers;
using System.Diagnostics;

namespace LiDAR
{
    //Structure that contian the GPU readback requset with some more extra necceserly parameters
    public class ReadbackRequest
    {
        public AsyncGPUReadbackRequest request;
        public RenderTexture source;
        public uint timestamp;
        public int frameIdOnCreation;

        public float horizontalAngle;
        public Stopwatch stopwatch;

        // Where the sensor was, and the simulation time, when this section was rendered. The readback
        // arrives a few frames later, when the vehicle has already moved on.
        public Pose capturePose;
        public long captureTimeNs;


        public ReadbackRequest(RenderTexture renderTexture, float horizontalAngle, System.Action<ReadbackRequest> callback)
        {
            this.source = renderTexture;
            this.request = UnityEngine.Rendering.AsyncGPUReadback.Request(renderTexture, 0, 0, renderTexture.width, 0, renderTexture.height, 0, 1, callback : req =>
            {
                callback.Invoke(this);
            });

            this.request.forcePlayerLoopUpdate = false;
            this.timestamp = (uint)(Time.realtimeSinceStartupAsDouble * 1000000.0);
            this.horizontalAngle = horizontalAngle;

            this.stopwatch = Stopwatch.StartNew();
            this.frameIdOnCreation = Time.frameCount;
        }
    }
}
