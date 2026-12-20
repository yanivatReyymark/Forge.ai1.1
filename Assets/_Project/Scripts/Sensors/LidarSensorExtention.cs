using LiDAR;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Unity.Collections;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.UIElements;
using Debug = UnityEngine.Debug;

[RequireComponent(typeof(LidarSensor))]
public class LidarSensorExtention : MonoBehaviour, ISensor
{
    public float reportRate = 1.0f;

    private LidarSensor sensor;
    Stopwatch stopWatch = new Stopwatch();

    private void Awake()
    {
        sensor = GetComponent<LidarSensor>();
    }

    private void OnEnable()
    {
        sensor.OnNewSectionReady += ReciveDistances;
        stopWatch.Start();
        Debug.Log($"[LidarSensor] Started");
    }

    private void OnDisable()
    {
        sensor.OnNewSectionReady -= ReciveDistances;
        stopWatch.Stop();
        Debug.Log($"[LidarSensor] Stopped");
    }

    private long lastTicks = 0;
    private int sentPackagesCount = 0;
    private int sentPackagesToDisplay = 0;
    private int sentRaysCountsToDisplay = 0;

    private float previusAsimuntalStart = 0.0f;
    private long lastWrapTicksAsimuntalStart = 0;
    public void ReciveDistances(NativeArray<int> distances, int sequencesCount, float sectionAzimuteStart, float sectionAzimuteEnd, uint requestTime, Stopwatch stopwatch)
    {
        long currentTicks = stopWatch.ElapsedTicks;

        if (sectionAzimuteStart < previusAsimuntalStart)
        {
            // Compute elapsed system clock time in milliseconds
            if (lastWrapTicksAsimuntalStart != 0)
            {
                long elapsedTicksAsimuntalStart = currentTicks - lastWrapTicksAsimuntalStart;
                double elapsedMilliseconds = (double)elapsedTicksAsimuntalStart * 1000.0 / Stopwatch.Frequency;

                Debug.Log($"Azimuth wrap elapsed time: {elapsedMilliseconds:F3} ms");
            }

            lastWrapTicksAsimuntalStart = currentTicks;
        }

        previusAsimuntalStart = sectionAzimuteStart;

        SensorModelsInfo modelInfo = SensorModelsInfo.sensorsInfo[sensor.model];
        int sequencesPerPacket = SensorTransmiter.blocksPerPacket / modelInfo.blocksPerSequences;
        int packetsCount = (int)(sequencesCount / sequencesPerPacket);

        sentPackagesCount += packetsCount;
        //Fun fact - this clock can work only 29 years with long precision!
        currentTicks = stopWatch.ElapsedTicks;
        long elapsedTicks = currentTicks - lastTicks;

        double elapsedSeconds = (double)elapsedTicks / Stopwatch.Frequency;
        if (elapsedSeconds > (1.0f / reportRate))
        {
            sentPackagesToDisplay = sentPackagesCount;
            sentRaysCountsToDisplay = sentPackagesCount * (32 * SensorTransmiter.blocksPerPacket);

            lastTicks = currentTicks;
            sentPackagesCount = 0;
        }
    }


    private void Update()
    {
        sensor.sectionSwitchingRate = Mathf.FloorToInt(1000.0f / SimulationScheduler.Instance.sessionDuration);

        if (SimulationCamera.DrawDebug && sensor.SensorCamera != null)
            SimulationCamera.DrawFrustum(sensor.SensorCamera, gameObject.name);
    }

    #region ISensor

    public string SensorType => "Lidar";
    public string SensorName => gameObject.name;
    public bool IsActive => isActiveAndEnabled;

    public string GetStateDisplay()
    {
        return $"{sentRaysCountsToDisplay} Rays = {sentPackagesToDisplay} packages in {1.0f / reportRate} secounds";
    }

    #endregion
}
