using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using LiDAR;
using ROS2;
using Unity.Collections;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// The vehicle's sensors as standard ROS 2 messages, for Foxglove, RViz or any ROS 2 node:
///
///   /imu/data      sensor_msgs/Imu          100 Hz, specific force and gyro in imu_link
///   /lidar/points  sensor_msgs/PointCloud2  one message per full revolution, in lidar_link
///   /gps/fix       sensor_msgs/NavSatFix    10 Hz, through the map's Georeference
///   /tf            map -> base_link -> imu_link, lidar_link
///
/// Frames follow REP 103/105: map is ENU metres with its origin at the map's Georeference (Unity
/// x = east, z = north, y = up); the vehicle frames are x forward, y left, z up. All stamps come
/// from <see cref="SimClock"/>. Values are ideal: no noise or bias is added, covariances are left
/// at zero, which in ROS means "unknown".
///
/// Only runs when ROS 2 is switched on in the lobby. Installs itself; nothing to add to a scene.
/// The older /imu/pose (x north, y west) and the LiDAR's UDP stream to VeloView are untouched.
/// </summary>
public class Ros2SensorPublisher : MonoBehaviour
{
    public const string ImuTopic = "/imu/data";
    public const string CloudTopic = "/lidar/points";
    public const string FixTopic = "/gps/fix";

    private const string MapFrame = "map", BaseFrame = "base_link", ImuFrame = "imu_link", LidarFrame = "lidar_link";

    private const double ImuPeriod = 0.01;       // s
    private const double FixPeriod = 0.1;        // s
    private const float MetresPerCount = 0.002f; // WriteDistanceShader stores distance / 0.002, the Velodyne unit
    private const int NoReturn = 10000000;       // the shader's cleared value is far above this
    private const int ColumnsPerRound = 2083;    // upper bound, a real HDL-32E at 10 Hz; denser scans are thinned to it
    private const float JumpMetres = 5f;         // further than this in one IMU sample is a teleport

    private ROS2Node _node;
    private IPublisher<sensor_msgs.msg.Imu> _imuPub;
    private IPublisher<sensor_msgs.msg.PointCloud2> _cloudPub;
    private IPublisher<sensor_msgs.msg.NavSatFix> _fixPub;
    private IPublisher<tf2_msgs.msg.TFMessage> _tfPub;
    private float _nextAttempt;

    private GameObject _vehicle;
    private Rigidbody _body;
    private Transform _imu;
    private LidarSensor _lidar;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<Ros2SensorPublisher>(FindObjectsInactive.Include) != null) return;
        var host = new GameObject("Ros2SensorPublisher");
        DontDestroyOnLoad(host);
        host.AddComponent<Ros2SensorPublisher>();
    }

    private void OnEnable() => SimulationScheduler.AfterPhysicsStep += OnPhysicsStep;

    private void OnDisable()
    {
        SimulationScheduler.AfterPhysicsStep -= OnPhysicsStep;
        SetLidar(null);
    }

    // LateUpdate: after SimulationScheduler.Update has stepped physics, so transforms and clock agree.
    private void LateUpdate()
    {
        if (_vehicle == null && Time.unscaledTime >= _nextAttempt)
        {
            _nextAttempt = Time.unscaledTime + 1f;
            TryBind();
        }
        if (_vehicle == null || IsReplay) return;

        FollowActiveLidar();
        PublishTransforms();
        PublishFix();
    }

    private static bool IsReplay => SimulationMode.Instance != null && SimulationMode.Instance.IsReplayMode;

    private void TryBind()
    {
        if (!Ros2Config.Enabled) return;
        var vehicle = VehicleTeleporter.FindDrivenVehicle();
        if (vehicle == null) return;
        var body = vehicle.GetComponentInChildren<Rigidbody>();
        var ins = vehicle.GetComponentInChildren<INSSensor>(true);
        if (body == null) return;
        if (_node == null && !CreatePublishers()) return;

        _vehicle = vehicle;
        _body = body;
        _imu = ins != null ? ins.transform : body.transform;
        _imuOffset = Quaternion.Inverse(body.transform.rotation) * (_imu.position - body.transform.position);
        _imuTurn = Quaternion.Inverse(body.transform.rotation) * _imu.rotation;
        _haveImuStart = false;

        SimClock.Anchor();
        LidarSensor.ClockNs = () => SimClock.NowNs;
        _lastTfNs = 0; _nextFixNs = 0;
        _haveOrigin = TryGetOrigin(out _lat0, out _lon0, out _alt0);

        Debug.Log($"[Ros2SensorPublisher] Publishing {ImuTopic}, {CloudTopic}, /tf" +
                  (_haveOrigin ? $", {FixTopic}" : $". No {FixTopic}: this map has no Georeference") + $" for '{vehicle.name}'.");
    }

    private bool CreatePublishers()
    {
        _node = Ros2Config.TryCreateNode("forge_sensors");
        if (_node == null) return false;

        var sensorQos = new QualityOfServiceProfile(QosPresetProfile.SENSOR_DATA);
        // Reliable: a cloud is about 1 MB, many UDP fragments, and losing one loses the cloud. A
        // reliable publisher still serves best-effort subscribers.
        var reliable = new QualityOfServiceProfile();
        reliable.SetReliability(ReliabilityPolicy.QOS_POLICY_RELIABILITY_RELIABLE);
        reliable.SetDurability(DurabilityPolicy.QOS_POLICY_DURABILITY_VOLATILE);
        reliable.SetHistory(HistoryPolicy.QOS_POLICY_HISTORY_KEEP_LAST, 2);
        var tfQos = new QualityOfServiceProfile();
        tfQos.SetReliability(ReliabilityPolicy.QOS_POLICY_RELIABILITY_RELIABLE);
        tfQos.SetDurability(DurabilityPolicy.QOS_POLICY_DURABILITY_VOLATILE);
        tfQos.SetHistory(HistoryPolicy.QOS_POLICY_HISTORY_KEEP_LAST, 100);

        Ros2Trace.Mark("Ros2SensorPublisher CreatePublisher x4 ...");
        _imuPub = _node.CreatePublisher<sensor_msgs.msg.Imu>(ImuTopic, sensorQos);
        _cloudPub = _node.CreatePublisher<sensor_msgs.msg.PointCloud2>(CloudTopic, reliable);
        _fixPub = _node.CreatePublisher<sensor_msgs.msg.NavSatFix>(FixTopic, sensorQos);
        _tfPub = _node.CreatePublisher<tf2_msgs.msg.TFMessage>("/tf", tfQos);
        Ros2Trace.Mark("Ros2SensorPublisher CreatePublisher x4 done");
        return true;
    }

    // ===========================================================================================
    // IMU - sampled on physics substeps, so it is not tied to the frame rate
    // ===========================================================================================

    private Vector3 _imuOffset;          // IMU position in the body frame
    private Quaternion _imuTurn;         // IMU rotation relative to the body
    private bool _haveImuStart;
    private Vector3 _startVelocity, _startPosition;
    private double _imuElapsed;

    private void OnPhysicsStep(float dt)
    {
        if (_vehicle == null || _body == null || _imuPub == null || IsReplay) return;

        Quaternion bodyTurn = _body.rotation;
        Vector3 position = _body.position + bodyTurn * _imuOffset;
        Vector3 velocity = _body.GetPointVelocity(position);

        if (!_haveImuStart || (position - _startPosition).sqrMagnitude > JumpMetres * JumpMetres)
        {
            _haveImuStart = true;        // first sample, or a teleport: no physical acceleration to report
            _startVelocity = velocity; _startPosition = position; _imuElapsed = 0;
            return;
        }

        _imuElapsed += dt;
        if (_imuElapsed < ImuPeriod - 1e-4) return;

        // Mean over the sample: wheel contacts make single substeps noisy.
        Vector3 acceleration = (velocity - _startVelocity) / (float)_imuElapsed;
        _startVelocity = velocity; _startPosition = position; _imuElapsed = 0;

        Quaternion turn = bodyTurn * _imuTurn;
        Quaternion toImu = Quaternion.Inverse(turn);
        // An accelerometer measures specific force: at rest it reads +9.81 upwards, not zero.
        Vector3 force = toImu * (acceleration - Physics.gravity);
        // Angular velocity is a pseudo-vector, so changing handedness also flips its sign.
        Vector3 gyro = -Flu(toImu * _body.angularVelocity);

        var msg = new sensor_msgs.msg.Imu();
        Stamp(msg.Header, ImuFrame, SimClock.NowNs);
        Set(msg.Orientation, EnuTurn(turn));
        Set(msg.Angular_velocity, gyro);
        Set(msg.Linear_acceleration, Flu(force));
        _imuPub.Publish(msg);
    }

    // ===========================================================================================
    // LiDAR - sections are collected into one cloud per revolution
    // ===========================================================================================

    private readonly List<Vector3> _points = new List<Vector3>(100000);   // Unity world space
    private readonly List<ushort> _rings = new List<ushort>(100000);
    private float _lastSectionStart = float.NegativeInfinity;
    private bool _roundStarted;
    private Pose _cloudPose;
    private long _cloudNs;
    private float[] _cosRing, _sinRing;

    /// <summary>The vehicle has a forward and a reverse LiDAR mount and only one is on at a time.</summary>
    private void FollowActiveLidar()
    {
        if (_lidar != null && _lidar.isActiveAndEnabled) return;
        SetLidar(_vehicle.GetComponentInChildren<LidarSensor>(false));
    }

    private void SetLidar(LidarSensor lidar)
    {
        if (_lidar == lidar) return;
        if (_lidar != null) _lidar.OnNewSectionReady -= OnSection;
        _lidar = lidar;
        _points.Clear(); _rings.Clear();
        _lastSectionStart = float.NegativeInfinity; _roundStarted = false;
        if (_lidar == null) return;

        int rings = SensorModelsInfo.sensorsInfo[_lidar.model].firesCount;
        _cosRing = new float[rings]; _sinRing = new float[rings];
        for (int i = 0; i < rings; i++)
        {
            float v = Mathf.Lerp(_lidar.sectionVerticalMinAngle, _lidar.sectionVerticalMaxAngle, (i + 0.5f) / rings) * Mathf.Deg2Rad;
            _cosRing[i] = Mathf.Cos(v); _sinRing[i] = Mathf.Sin(v);
        }
        _lidar.OnNewSectionReady += OnSection;
    }

    private void OnSection(NativeArray<int> distances, int columns, float startDeg, float endDeg, uint _, Stopwatch __)
    {
        if (_cloudPub == null || _vehicle == null || columns <= 0 || IsReplay) return;

        if (startDeg < _lastSectionStart)            // wrapped: the revolution is complete
        {
            if (_roundStarted) PublishCloud();       // the first, partial one is dropped
            _roundStarted = true;
            _points.Clear(); _rings.Clear();
        }
        _lastSectionStart = startDeg;

        _cloudPose = _lidar.SectionPose;
        _cloudNs = _lidar.SectionTimeNs;

        int rings = _cosRing.Length;
        float stepDeg = (endDeg - startDeg) / columns;
        int stride = Mathf.Max(1, Mathf.RoundToInt(360f / stepDeg / ColumnsPerRound));

        for (int c = 0; c < columns; c += stride)
        {
            // LidarSensor points its camera at azimuth + 180, clockwise from the vehicle's forward.
            float yaw = (startDeg + (c + 0.5f) * stepDeg + 180f) * Mathf.Deg2Rad;
            float sin = Mathf.Sin(yaw), cos = Mathf.Cos(yaw);
            int row = c * rings;
            for (int i = 0; i < rings; i++)
            {
                int d = distances[row + i];
                if (d <= 0 || d >= NoReturn) continue;
                float r = d * MetresPerCount, flat = r * _cosRing[i];
                // Kept in world space with the pose the section was seen from, so a cloud gathered
                // over a third of a second is not smeared by the vehicle's own motion.
                _points.Add(_cloudPose.position + _cloudPose.rotation * new Vector3(flat * sin, r * _sinRing[i], flat * cos));
                _rings.Add((ushort)i);
            }
        }
    }

    private void PublishCloud()
    {
        const int pointStep = 16;                    // x, y, z float32, ring uint16, 2 bytes padding
        int n = _points.Count;
        var data = new byte[n * pointStep];
        Span<float> floats = MemoryMarshal.Cast<byte, float>(data);
        Span<ushort> shorts = MemoryMarshal.Cast<byte, ushort>(data);
        Quaternion toSensor = Quaternion.Inverse(_cloudPose.rotation);
        for (int i = 0; i < n; i++)
        {
            Vector3 p = toSensor * (_points[i] - _cloudPose.position);
            floats[i * 4] = p.z; floats[i * 4 + 1] = -p.x; floats[i * 4 + 2] = p.y;
            shorts[i * 8 + 6] = _rings[i];
        }

        var msg = new sensor_msgs.msg.PointCloud2();
        Stamp(msg.Header, LidarFrame, _cloudNs);
        msg.Height = 1;
        msg.Width = (uint)n;
        msg.Fields = new[]
        {
            Field("x", 0, sensor_msgs.msg.PointField.FLOAT32), Field("y", 4, sensor_msgs.msg.PointField.FLOAT32),
            Field("z", 8, sensor_msgs.msg.PointField.FLOAT32), Field("ring", 12, sensor_msgs.msg.PointField.UINT16),
        };
        msg.Is_bigendian = false;
        msg.Point_step = pointStep;
        msg.Row_step = (uint)data.Length;
        msg.Data = data;
        msg.Is_dense = true;
        _cloudPub.Publish(msg);
    }

    private static sensor_msgs.msg.PointField Field(string name, uint offset, byte type) =>
        new sensor_msgs.msg.PointField { Name = name, Offset = offset, Datatype = type, Count = 1 };

    // ===========================================================================================
    // Transforms and position
    // ===========================================================================================

    private long _lastTfNs, _nextFixNs;
    private bool _haveOrigin;
    private double _lat0, _lon0, _alt0;

    private void PublishTransforms()
    {
        long now = SimClock.NowNs;
        if (now == _lastTfNs) return;                // physics paused: the same stamp twice is an error to tf2
        _lastTfNs = now;

        Transform b = _body.transform;
        var list = new List<geometry_msgs.msg.TransformStamped>(3)
        {
            Tf(now, MapFrame, BaseFrame, Enu(b.position), EnuTurn(b.rotation)),
            Relative(now, b, _imu, ImuFrame),
        };
        if (_lidar != null) list.Add(Relative(now, b, _lidar.transform, LidarFrame));

        var msg = new tf2_msgs.msg.TFMessage();
        msg.Transforms = list.ToArray();
        _tfPub.Publish(msg);
    }

    private static geometry_msgs.msg.TransformStamped Relative(long ns, Transform parent, Transform child, string frame)
    {
        Quaternion inverse = Quaternion.Inverse(parent.rotation);
        Quaternion turn = inverse * child.rotation;
        return Tf(ns, BaseFrame, frame, Flu(inverse * (child.position - parent.position)),
                  FromAxes(Flu(turn * Vector3.forward), Flu(turn * Vector3.left), Flu(turn * Vector3.up)));
    }

    private static geometry_msgs.msg.TransformStamped Tf(long ns, string parent, string child, Vector3 position, Quaternion turn)
    {
        var t = new geometry_msgs.msg.TransformStamped();
        Stamp(t.Header, parent, ns);
        t.Child_frame_id = child;
        Set(t.Transform.Translation, position);
        Set(t.Transform.Rotation, turn);
        return t;
    }

    private void PublishFix()
    {
        long now = SimClock.NowNs;
        if (!_haveOrigin || now < _nextFixNs) return;
        _nextFixNs = now + (long)(FixPeriod * 1e9);

        Vector3 p = _imu.position;
        var lla = Realscape.Utils.GeoUtils.ENUtoLLA(new Realscape.Utils.Vector3d(p.x, p.z, p.y), _lat0, _lon0, _alt0);
        var msg = new sensor_msgs.msg.NavSatFix();
        Stamp(msg.Header, ImuFrame, now);
        msg.Status.Status = 0;                       // STATUS_FIX
        msg.Status.Service = 1;                      // SERVICE_GPS
        msg.Latitude = lla.x; msg.Longitude = lla.y; msg.Altitude = lla.z;
        _fixPub.Publish(msg);
    }

    /// <summary>The map's Georeference, by reflection: Realscape's script travels with the map, not with git.</summary>
    private static bool TryGetOrigin(out double lat, out double lon, out double alt)
    {
        lat = lon = alt = 0;
        const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mb == null || mb.GetType().Name != "Georeference") continue;
            var t = mb.GetType();
            FieldInfo a = t.GetField("originLat", F), b = t.GetField("originLon", F), c = t.GetField("originAlt", F);
            if (a == null || b == null || c == null) continue;
            lat = (double)a.GetValue(mb); lon = (double)b.GetValue(mb); alt = (double)c.GetValue(mb);
            return true;
        }
        return false;
    }

    // ===========================================================================================
    // Unity (left-handed, y up) to ROS (right-handed, z up)
    // ===========================================================================================

    private static Vector3 Enu(Vector3 v) => new Vector3(v.x, v.z, v.y);      // world: east, north, up
    private static Vector3 Flu(Vector3 v) => new Vector3(v.z, -v.x, v.y);     // body: forward, left, up

    private static Quaternion EnuTurn(Quaternion q) =>
        FromAxes(Enu(q * Vector3.forward), Enu(q * Vector3.left), Enu(q * Vector3.up));

    /// <summary>
    /// Quaternion of the rotation matrix whose columns are the child's x, y, z axes in the parent
    /// frame. Written out because Unity's own helpers assume left-handed axes. Used only as a
    /// four-number container: never multiply the result with a Unity quaternion.
    /// </summary>
    private static Quaternion FromAxes(Vector3 x, Vector3 y, Vector3 z)
    {
        float trace = x.x + y.y + z.z, s;
        Quaternion q;
        if (trace > 0f)
        {
            s = Mathf.Sqrt(trace + 1f) * 2f;
            q = new Quaternion((y.z - z.y) / s, (z.x - x.z) / s, (x.y - y.x) / s, 0.25f * s);
        }
        else if (x.x > y.y && x.x > z.z)
        {
            s = Mathf.Sqrt(1f + x.x - y.y - z.z) * 2f;
            q = new Quaternion(0.25f * s, (y.x + x.y) / s, (z.x + x.z) / s, (y.z - z.y) / s);
        }
        else if (y.y > z.z)
        {
            s = Mathf.Sqrt(1f + y.y - x.x - z.z) * 2f;
            q = new Quaternion((y.x + x.y) / s, 0.25f * s, (z.y + y.z) / s, (z.x - x.z) / s);
        }
        else
        {
            s = Mathf.Sqrt(1f + z.z - x.x - y.y) * 2f;
            q = new Quaternion((z.x + x.z) / s, (z.y + y.z) / s, 0.25f * s, (x.y - y.x) / s);
        }
        return q.normalized;
    }

    private static void Stamp(std_msgs.msg.Header header, string frame, long ns)
    {
        header.Frame_id = frame;
        header.Stamp.Sec = (int)(ns / 1000000000L);
        header.Stamp.Nanosec = (uint)(ns % 1000000000L);
    }

    private static void Set(geometry_msgs.msg.Vector3 m, Vector3 v) { m.X = v.x; m.Y = v.y; m.Z = v.z; }
    private static void Set(geometry_msgs.msg.Quaternion m, Quaternion q) { m.X = q.x; m.Y = q.y; m.Z = q.z; m.W = q.w; }
}
