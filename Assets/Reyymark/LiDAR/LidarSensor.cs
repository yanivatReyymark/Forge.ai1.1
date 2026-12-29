using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiDAR
{
    /*LidarSensor - The main MonoBehaviour of this project!
      This represent the operation of LiDAR Sensor, and preform distances computation on the GPU insted with a significant 
      amount of "RayCasting" that can stall the CPU. 
      You should put this MonoBehaviour on the GameObject which represent the LiDAR Sensor*/
    public class LidarSensor : MonoBehaviour
    {
        static readonly ProfilerMarker profilerMarkerLidarRendering = new ProfilerMarker("LIDAR Rendering");
        static readonly ProfilerMarker profilerMarkerStartPackageSending = new ProfilerMarker("LIDAR Start Sending");
        //static readonly ProfilerMarker readbackMarker = new ProfilerMarker("LIDAR Readback Latency");

        public enum Model
        {
            HDL32,
            VLS128
        }


        [Header("LiDAR Sensor Properties")]
        [SerializeField] public Model model = Model.HDL32;  //The number of diffrent laser vertical masurments
        [SerializeField][Range(-60.0f, 60.0f)] public float sectionVerticalMinAngle = -30.6f;  //The minimal vertical angle that covered by the laser masurments 
        [SerializeField][Range(-60.0f, 60.0f)] public float sectionVerticalMaxAngle = 10.6f;   //The maximal vertical angle that covered by the laser masurments
        [SerializeField][Range(0.0f, 360.0f)] public float operationAngle = 360.0f;
        [SerializeField] public int samplesPerRound = 6250;    //The count of diffrents horizontal masurments per single sensors' round
        [SerializeField] public int RoundsPerSec = 10;      //The number of times the sensor rotates per second [Frequncy in Hz]
        [SerializeField] public int sectionSwitchingRate = 200;     //The rate at which the sensor switch the section it is looking at

        [Header("Spherical Projection Settings")]
        [Range(1.0f, 8.0f)] public float inverseSamplingScaleFactor = 4.0f; //The resulotion factor taht used for the "inverse super sampling"

        //Hidden members...
        [HideInInspector] public Action<NativeArray<int>, int, float, float, uint, Stopwatch> OnNewSectionReady;
        [HideInInspector]
        public float sectionVerticalAngle
        {
            get { return sectionVerticalMaxAngle - sectionVerticalMinAngle; }
        }
        [HideInInspector]
        public float sectionHorizontalAngle
        {
            get { return (360.0f * RoundsPerSec) / sectionSwitchingRate; }
        }

        /// <summary>Simulation clock in nanoseconds, supplied by the application (this assembly cannot see it).</summary>
        public static Func<long> ClockNs;

        /// <summary>Sensor pose and time at which the section now being reported was rendered. Valid inside OnNewSectionReady.</summary>
        public Pose SectionPose { get; private set; }
        public long SectionTimeNs { get; private set; }

        //Private members...
        private float sensorAngle = 0.0f;
        private Camera sensorCamera;

        public static int MaximumRequstsInFlight = 16;
        private List<RenderTexture> distancesMaps;
        private Queue<RenderTexture> avalibleDistancesMaps;
        private int requestsInFlight = 0;


        private bool _isInitialized;

        private void Start()
        {
            Initialize();
        }
        private void OnEnable()
        {
            Initialize();
        }

        private void Initialize()
        {
            if (_isInitialized) return;

            int samplesPerSecound = samplesPerRound * RoundsPerSec;
            int samplesPerSection = samplesPerSecound / sectionSwitchingRate;


            //Create graphics resources...
            distancesMaps = new List<RenderTexture>();
            avalibleDistancesMaps = new Queue<RenderTexture>();

            for (int i = 0; i < MaximumRequstsInFlight; i++)
            {
                RenderTexture distancesMap = new RenderTexture(SensorModelsInfo.sensorsInfo[model].firesCount, samplesPerSection, 32, RenderTextureFormat.RInt);
                distancesMap.enableRandomWrite = true;
                distancesMap.filterMode = FilterMode.Point;
                distancesMap.Create();

                distancesMaps.Add(distancesMap);
                avalibleDistancesMaps.Enqueue(distancesMap);
            }


            RenderTexture sensorCameraRT = new RenderTexture(Mathf.CeilToInt(distancesMaps[0].height * inverseSamplingScaleFactor),
                                                             Mathf.CeilToInt(distancesMaps[0].width * inverseSamplingScaleFactor), 32, RenderTextureFormat.RFloat);
            sensorCameraRT.filterMode = FilterMode.Point;
            sensorCameraRT.Create();


            //Create sensor camera...
            sensorCamera = (new GameObject("Sensor Camera|$|Sensor/WriteDistanceShader")).AddComponent<Camera>();
            sensorCamera.transform.SetParent(transform);
            sensorCamera.transform.localPosition = Vector3.zero;
            sensorCamera.enabled = false;
            sensorCamera.clearFlags = CameraClearFlags.Color;
            sensorCamera.backgroundColor = Color.clear;
            sensorCamera.targetTexture = sensorCameraRT;
            sensorCamera.nearClipPlane = 0.1f;
            sensorCamera.farClipPlane = 100.0f;
            sensorCamera.fieldOfView = sectionVerticalAngle;
            sensorCamera.targetTexture = sensorCameraRT;
            sensorCamera.SetReplacementShader(Shader.Find("Sensor/WriteDistanceShader"), "");//This works on Buildin-Render-Pipeline only for URP,HDRP i need do another adjustments later

            _isInitialized = true;
        }


        public void Update()
        {
            using (profilerMarkerLidarRendering.Auto())
            {
                if (avalibleDistancesMaps.Count == 0 || requestsInFlight >= MaximumRequstsInFlight)
                    return;

                RenderTexture distanceMap = avalibleDistancesMaps.Dequeue();

                if ((180.0f - 0.5f * operationAngle <= sensorAngle) && (sensorAngle <= 180.0f + 0.5f * operationAngle)) //Check if sensor is inside the operation angle
                {
                    sensorCamera.transform.localEulerAngles = new Vector3(-0.5f * (sectionVerticalMinAngle + sectionVerticalMaxAngle), (sensorAngle + 180) % 360, 0.0f);
                    UpdateDistancecs(distanceMap);
                }
                else
                {
                    ClearIntTexture(distanceMap);
                }

                ReadbackRequest request = new ReadbackRequest(distanceMap, sensorAngle, OnReadbackComplited);
                request.capturePose = new Pose(transform.position, transform.rotation);
                request.captureTimeNs = ClockNs != null ? ClockNs() : 0;
                requestsInFlight++;
                
                sensorAngle = (sensorAngle + sectionHorizontalAngle) % 360;
            }
        }

        private void OnReadbackComplited(ReadbackRequest request)
        {
            requestsInFlight--;

            long elapsedTicks = request.stopwatch.ElapsedTicks;
            request.stopwatch.Stop();

            int elapsedFrames = Time.frameCount - request.frameIdOnCreation;
            double elapsedMs = (double)request.stopwatch.ElapsedTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            using (new ProfilerMarker($"LIDAR Readback [Latency: {elapsedFrames} frames]").Auto())
            {
                ReportSectionOutput(request);
            }

            avalibleDistancesMaps.Enqueue(request.source);
        }

        //A Meshod that used for clear the distances maps(Semilar to GL.Clear but for Int-Render-Textures)
        static Material clearIntTextureMaterial;
        private void ClearIntTexture(RenderTexture renderTexture)
        {
            if (clearIntTextureMaterial == null)
                clearIntTextureMaterial = new Material(Shader.Find("Clear/UintTexture"));

            clearIntTextureMaterial.SetInt("_ClearValue", 100000000);
            Graphics.Blit(null, renderTexture, clearIntTextureMaterial);
        }

        //The next function is the core of this project(On the CPU side)! Its preform the distances computation for the current section
        //The function modify/update the content(On the GPU side) of the given distancesTable/distanceMap
        public void UpdateDistancecs(RenderTexture distancesMap)
        {
            float orginalTanVerticalAngle = Mathf.Tan(Mathf.Deg2Rad * 0.5f * sectionVerticalAngle);
            float horizontalOpenAngle = Mathf.Deg2Rad * 0.5f * sectionHorizontalAngle;//In Rads
            float correctedTanVerticalAngle = orginalTanVerticalAngle / Mathf.Cos(horizontalOpenAngle);
            float correctedVerticalAngle = Mathf.Atan(correctedTanVerticalAngle);//In Rads

            sensorCamera.fieldOfView = Mathf.Rad2Deg * 2.0f * correctedVerticalAngle;
            sensorCamera.aspect = 1.05f * Mathf.Tan(horizontalOpenAngle) / correctedTanVerticalAngle;

            ClearIntTexture(distancesMap);

            Shader.SetGlobalVector("_SphericalRegion", new Vector4(-horizontalOpenAngle, horizontalOpenAngle, Mathf.Deg2Rad * sectionVerticalMinAngle, Mathf.Deg2Rad * sectionVerticalMaxAngle));
            Graphics.SetRandomWriteTarget(1, distancesMap);
            sensorCamera.Render();
            Graphics.ClearRandomWriteTargets();
        }

        public Camera SensorCamera => sensorCamera;

        //Get the distances data from the requst intermidiate buffer and invoke the OnNewSectionReady action
        private void ReportSectionOutput(ReadbackRequest readbackRequest)
        {
            // An async GPU readback can complete after its source RenderTexture has been released -
            // which is exactly what happens on shutdown, and was one of the teardown exceptions.
            if (readbackRequest.source == null)
                return;

            if (!readbackRequest.request.hasError)
            {
                float halfSectionHorizontalAngle = 0.5f * sectionHorizontalAngle;
                var distances = readbackRequest.request.GetData<int>();
                SectionPose = readbackRequest.capturePose;
                SectionTimeNs = readbackRequest.captureTimeNs;

                OnNewSectionReady?.Invoke(distances, readbackRequest.source.height, readbackRequest.horizontalAngle - halfSectionHorizontalAngle, readbackRequest.horizontalAngle + halfSectionHorizontalAngle, 0, readbackRequest.stopwatch);
            }
        }
    }
}
