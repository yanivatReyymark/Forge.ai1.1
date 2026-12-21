
using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using ROS2;

public class INSSensor : MonoBehaviour, ISensor
{
    static readonly ProfilerMarker profilerMarkerWriteImu = new ProfilerMarker("Write IMU to file");
    static readonly ProfilerMarker profilerMarkerSendImuUdp = new ProfilerMarker("Send IMU UDP");
    static readonly ProfilerMarker profilerMarkerRos2PublishImu= new ProfilerMarker("ROS2 Publish IMU");
    public enum TransmitionProtocol
    {
        UDP,
        ROS2
    }


    [Header("Sensor Settings")]
    [SerializeField] private float _frequencyHz = 400f;


    [Header("Transmition Settings")]
    [SerializeField] private TransmitionProtocol transmitionProtocol;
    [SerializeField] private string _udpHost = "127.0.0.1";
    [SerializeField] private int _udpPort = 5000;



    private UdpClient _udpClient;
    private IPEndPoint _endPoint;
    private StreamWriter _fileWriter;
    private volatile bool _isRunning;

    // Thread-safe position/rotation access
    private readonly object _positionLock = new object();
    private Vector3 _currentPosition;
    private Vector3 _currentRotation; // Euler angles (x=pitch, y=yaw, z=roll)
    private float _currentFixedTime;
    private float _currentRealtimeSinceStartup;

    // ROS2
    private ROS2Node _ros2Node;
    private bool _tracedFirstPublish;
    private IPublisher<geometry_msgs.msg.PoseStamped> _posePublisher;


    private void OnEnable()
    {
        InitializeUdp();
        InitializeFile();

        _isRunning = true;

        Debug.Log($"[INSSensor] Started at {_frequencyHz}Hz");


        SimulationScheduler.Instance.OnSubmittingSendingData += OnSubmittingSendingData;
        SimulationScheduler.Instance.OnSendingData += SendSensorData;
        SimulationScheduler.Instance.OnSendingData += WriteCsvLine;
    }

    private void Start()
    {
        _ros2Node = Ros2Config.TryCreateNode("imu_sensor");
        if (_ros2Node == null)
            return;

        var qos = new QualityOfServiceProfile(QosPresetProfile.SENSOR_DATA);
        Ros2Trace.Mark("CreatePublisher /imu/pose ...");
        _posePublisher = _ros2Node.CreatePublisher<geometry_msgs.msg.PoseStamped>("/imu/pose", qos);
        Ros2Trace.Mark("CreatePublisher /imu/pose done");
    }

    private void InitializeUdp()
    {
        try
        {
            _udpClient = new UdpClient();
            _endPoint = new IPEndPoint(IPAddress.Parse(_udpHost), _udpPort);
            Debug.Log($"[INSSensor] UDP initialized: {_udpHost}:{_udpPort}");
        }
        catch (Exception e)
        {
            Debug.LogError($"[INSSensor] Failed to initialize UDP: {e.Message}");
        }
    }

    private void InitializeFile()
    {
        // No file at all when recording is off - avoids leaving empty run folders behind.
        if (!SensorLoggingConfig.Enabled)
        {
            Debug.Log("[INSSensor] Recording disabled for this run; no CSV will be written.");
            return;
        }

        try
        {
            string runDir = Path.Combine("SensorsOutput", SimulationRunTimestamp.Current);
            Directory.CreateDirectory(runDir);
            string path = Path.Combine(runDir, $"{gameObject.name}_data.csv");

            _fileWriter = new StreamWriter(path, false, Encoding.UTF8);
            _fileWriter.WriteLine("timestamp,fixed_time,real_time,x,y,z,yaw,pitch,roll");
            Debug.Log($"[INSSensor] File output: {path}");
        }
        catch (Exception e)
        {
            Debug.LogError($"[INSSensor] Failed to initialize file: {e.Message}");
        }
    }

    private void OnSubmittingSendingData()
    {
        lock (_positionLock)
        {
            _currentPosition = transform.position;
            _currentRotation = transform.rotation.eulerAngles;
            _currentFixedTime = Time.fixedTime;
            _currentRealtimeSinceStartup = Time.realtimeSinceStartup;
        }
    }

    private float _lastCsvWriteTime = float.NegativeInfinity;

    /// <summary>Thread-safe clock. Unity's Time.* is main-thread only; this method is not.</summary>
    private static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    private void WriteCsvLine()
    {
        if (_fileWriter == null)
            return;

        // Honour the operator's recording choice from the entry screen. The sensor keeps
        // streaming over UDP regardless - this only governs what reaches the disk.
        //
        // This method runs on the UDP worker thread, so it must not touch the Unity API:
        // Time.realtimeSinceStartup and PlayerPrefs are main-thread only and reading them here
        // hangs the editor. Hence a plain Stopwatch clock, and a config that was primed on the
        // main thread before the scene loaded.
        float now = (float)_clock.Elapsed.TotalSeconds;
        if (!SensorLoggingConfig.ShouldWrite(now, _lastCsvWriteTime))
            return;
        _lastCsvWriteTime = now;

        using (profilerMarkerWriteImu.Auto())
        {
            try
            {
                double timestamp = DateTime.UtcNow.Subtract(DateTime.UnixEpoch).TotalSeconds;

                lock (_fileWriter)
                {
                    _fileWriter.WriteLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F6},{1:F6},{2:F6},{3:F6},{4:F6},{5:F6},{6:F6},{7:F6},{8:F6}",
                        timestamp, _currentFixedTime, _currentRealtimeSinceStartup,
                        _currentPosition.x, _currentPosition.y, _currentPosition.z,
                        _currentRotation.y, _currentRotation.x, _currentRotation.z
                    ));
                    _fileWriter.Flush();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[INSSensor] CSV write failed: {e.Message}");
            }
        }
    }

    private void SendSensorData()
    {
        Vector3 position;
        Vector3 rotation;
        lock (_positionLock)
        {
            position = _currentPosition;
            rotation = _currentRotation;
        }

        double timestamp = DateTime.UtcNow.Subtract(DateTime.UnixEpoch).TotalSeconds;

        // Aerospace order: yaw (Y), pitch (X), roll (Z)
        string data = string.Format(
            CultureInfo.InvariantCulture,
            "{0:F6},{1:F6},{2:F6},{3:F6},{4:F6},{5:F6},{6:F6}",
            timestamp, position.x, position.y, position.z,
            rotation.y, rotation.x, rotation.z
        );

        switch (transmitionProtocol)
        {
            case TransmitionProtocol.UDP:
                SendUdpPacket(data);
                break;
            case TransmitionProtocol.ROS2:
                SendRos2Massage(timestamp, position, rotation);
                break;
        }
    }

    private void SendUdpPacket(string data)
    {
        if (_udpClient == null) return;

        using (profilerMarkerSendImuUdp.Auto())
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(data);
                _udpClient.Send(bytes, bytes.Length, _endPoint);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[INSSensor] UDP send failed: {e.Message}");
            }
        }
    }

    private void SendRos2Massage(double timestemp, Vector3 position, Vector3 rotationEuler)
    {
        if (_posePublisher == null) return;

        using (profilerMarkerRos2PublishImu.Auto())
        {
            // Convert Unity Euler → Quaternion
            Quaternion qUnity = Quaternion.Euler(rotationEuler);

            var msg = new geometry_msgs.msg.PoseStamped();

            // Header
            msg.Header = new std_msgs.msg.Header();
            msg.Header.Frame_id = "map";
            msg.Header.Stamp = new builtin_interfaces.msg.Time
            {
                Sec = (int)timestemp,
                Nanosec = (uint)((timestemp - (int)timestemp) * 1e9)
            };

            // Position
            msg.Pose.Position.X = position.z;
            msg.Pose.Position.Y = -position.x;
            msg.Pose.Position.Z = position.y;

            // Orientation
            msg.Pose.Orientation.X = -qUnity.z;
            msg.Pose.Orientation.Y = qUnity.x;
            msg.Pose.Orientation.Z = -qUnity.y;
            msg.Pose.Orientation.W = qUnity.w;

            if (!_tracedFirstPublish) Ros2Trace.Mark("Publish /imu/pose (first) ...");
            _posePublisher.Publish(msg);
            if (!_tracedFirstPublish) { Ros2Trace.Mark("Publish /imu/pose (first) done"); _tracedFirstPublish = true; }
        }
    }

    private void OnDisable()
    {
        // Unsubscribe before anything else. The scheduler holds these delegates for as long as it
        // lives, so on shutdown it kept calling OnSubmittingSendingData on a destroyed sensor -
        // one of the MissingReferenceExceptions in the teardown path. A null guard inside the
        // handler would have hidden it rather than fixed it.
        if (SimulationScheduler.Instance != null)
        {
            SimulationScheduler.Instance.OnSubmittingSendingData -= OnSubmittingSendingData;
            SimulationScheduler.Instance.OnSendingData -= SendSensorData;
            SimulationScheduler.Instance.OnSendingData -= WriteCsvLine;
        }

        _isRunning = false;

        if (_fileWriter != null)
        {
            lock (_fileWriter)
            {
                _fileWriter.Close();
                _fileWriter.Dispose();
            }
            _fileWriter = null;
        }

        _udpClient?.Close();
        _udpClient?.Dispose();
        _udpClient = null;

        Debug.Log("[INSSensor] Sensor stopped and resources released.");
    }

    #region ISensor

    public string SensorType => "INS";
    public string SensorName => gameObject.name;
    public bool IsActive => _isRunning && isActiveAndEnabled;

    public string GetStateDisplay()
    {
        Vector3 pos;
        Vector3 rot;
        lock (_positionLock)
        {
            pos = _currentPosition;
            rot = _currentRotation;
        }
        return $"Pos: ({pos.x:F2}, {pos.y:F2}, {pos.z:F2})\nRot: ({rot.y:F1}, {rot.x:F1}, {rot.z:F1})";
    }

    #endregion
}
