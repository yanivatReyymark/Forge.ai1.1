using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using ROS2;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

/// <summary>
/// On-screen proof that the ROS 2 topics are really being published, and what is in them.
///
/// F8 shows the panel. On first show it creates its own node and subscribes to the topics the
/// simulator publishes, so what it displays has gone out through the middleware and come back -
/// not a value read off the sensor component. It proves the publishers work and shows the content;
/// it does NOT prove the messages leave the machine (firewall, ROS_DOMAIN_ID, multicast). For that,
/// run `ros2 topic echo` on a second machine.
///
/// Subscriptions are best effort: a best-effort subscriber matches both reliable and best-effort
/// publishers, whereas a reliable one silently receives nothing from /imu/pose (SENSOR_DATA).
///
/// Installs itself like TeleportOverlay - nothing to add to any scene.
/// </summary>
public class Ros2Monitor : MonoBehaviour
{
    private const Key ToggleKey = Key.F8;   // not F10: Windows uses F10 to open the window menu bar

    private sealed class TopicStats
    {
        public readonly string Topic;
        public readonly string Type;
        public long Count;
        public readonly Queue<long> Recent = new Queue<long>();   // Stopwatch ticks, last 2 s
        public string Last = "-";
        public long LastTicks = -1;

        public TopicStats(string topic, string type) { Topic = topic; Type = type; }
    }

    private readonly object _lock = new object();
    private readonly List<TopicStats> _topics = new List<TopicStats>();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private ROS2UnityComponent _unity;
    private ROS2Node _node;
    private bool _visible;

    /// <summary>True while the F8 panel is on screen (it occupies the top-left corner).</summary>
    public static bool Visible { get; private set; }

    /// <summary>Screen y just below the F8 panel, for whatever stacks under it.</summary>
    public static float PanelBottom { get; private set; } = 10f;
    private float _nextAttempt;
    private string _status = "";
    private GUIStyle _style;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<Ros2Monitor>(FindObjectsInactive.Include) != null) return;
        var host = new GameObject("Ros2Monitor");
        DontDestroyOnLoad(host);
        host.AddComponent<Ros2Monitor>();
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard[ToggleKey].wasPressedThisFrame) _visible = !_visible;
        Visible = _visible;

        if (_visible && _setup == null && _node == null && Time.unscaledTime >= _nextAttempt)
        {
            _nextAttempt = Time.unscaledTime + 1f;
            TrySubscribe();
        }

        // The setup action has run on the executor thread; take it off the executor from here.
        // Unregistering from inside the action would modify the list Tick() is iterating.
        if (_setup != null && _setupDone)
        {
            _unity.UnregisterExecutable(_setup);
            _setup = null;
            Debug.Log("[Ros2Monitor] " + _status);
        }
    }

    private Action _setup;
    private volatile bool _setupDone;

    /// <summary>
    /// Subscriptions are created ON the ROS 2 executor thread, not here.
    ///
    /// ROS2UnityComponent spins every node from its own thread, under its private lock. A
    /// subscription added from the main thread mid-spin changes the very set that thread is
    /// waiting on - a native race with no managed guard. RegisterExecutable runs our action
    /// inside Tick, under that lock and just before SpinOnce, so creation and spinning can never
    /// overlap. (Publishers are not part of the wait set, which is why the sensors' main-thread
    /// CreatePublisher calls are safe.)
    /// </summary>
    private void TrySubscribe()
    {
        if (!Ros2Config.Enabled)
        {
            _status = "ROS 2 is OFF for this session - switch 'ROS 2 OUTPUT' on in the lobby before Launch.";
            return;
        }

        _unity = FindAnyObjectByType<ROS2UnityComponent>();
        if (_unity == null) { _status = "No ROS2UnityComponent in the scene (it lives on the lobby's NetworkManager)."; return; }
        if (!_unity.Ok()) { _status = "ROS 2 context not ready yet..."; return; }

        string domain = Environment.GetEnvironmentVariable("ROS_DOMAIN_ID") ?? "0 (default)";
        var unity = _unity;
        _status = "Subscribing...";
        _setupDone = false;

        _setup = () =>
        {
            if (_setupDone) return;
            _setupDone = true;   // first, so a failure below is not retried every 2 ms
            try
            {
                Ros2Trace.Mark("Monitor CreateNode + subscriptions ...");
                _node = unity.CreateNode("forge_ros2_monitor");

                var qos = new QualityOfServiceProfile(QosPresetProfile.SENSOR_DATA);   // best effort, volatile

                var imu = Add("/imu/pose", "geometry_msgs/PoseStamped");
                _node.CreateSubscription<geometry_msgs.msg.PoseStamped>(imu.Topic, m => Record(imu, DescribePose(m)), qos);

                var imuData = Add(Ros2SensorPublisher.ImuTopic, "sensor_msgs/Imu");
                _node.CreateSubscription<sensor_msgs.msg.Imu>(imuData.Topic, m => Record(imuData, DescribeImu(m)), qos);

                var fix = Add(Ros2SensorPublisher.FixTopic, "sensor_msgs/NavSatFix");
                _node.CreateSubscription<sensor_msgs.msg.NavSatFix>(fix.Topic, m => Record(fix, DescribeFix(m)), qos);

                var odom = Add("/wheel_odom", "wheel_msgs/WheelOdom");
                _node.CreateSubscription<wheel_msgs.msg.WheelOdom>(odom.Topic, m => Record(odom, DescribeOdom(m)), qos);

                var lidar = Add(Ros2SensorPublisher.CloudTopic, "sensor_msgs/PointCloud2");
                _node.CreateSubscription<sensor_msgs.msg.PointCloud2>(lidar.Topic, m => Record(lidar, DescribeCloud(m)), qos);

                Ros2Trace.Mark("Monitor CreateNode + subscriptions done");
                _status = $"Subscribed as node /forge_ros2_monitor, ROS_DOMAIN_ID={domain}";
            }
            catch (Exception e)
            {
                _status = "Could not subscribe: " + e.Message;
            }
        };
        _unity.RegisterExecutable(_setup);
    }

    private TopicStats Add(string topic, string type)
    {
        var t = new TopicStats(topic, type);
        lock (_lock) _topics.Add(t);
        return t;
    }

    // Runs on the ROS 2 executor thread: no Unity API in here.
    private void Record(TopicStats t, string description)
    {
        long now = _clock.ElapsedTicks;
        lock (_lock)
        {
            t.Count++;
            t.LastTicks = now;
            t.Last = description;
            t.Recent.Enqueue(now);
            // Trimmed here too, not only when drawn - the panel can be hidden for hours.
            while (now - t.Recent.Peek() > Stopwatch.Frequency * 2) t.Recent.Dequeue();
        }
    }

    private static string DescribePose(geometry_msgs.msg.PoseStamped m)
    {
        var p = m.Pose.Position; var q = m.Pose.Orientation;
        // Heading about the message's own Z axis, for a quick sanity check while driving.
        double yaw = Math.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z)) * 180 / Math.PI;
        return F("frame '{0}'  stamp {1}.{2:D9}\n  position  x {3:F2}  y {4:F2}  z {5:F2}\n  orient    x {6:F3}  y {7:F3}  z {8:F3}  w {9:F3}   (yaw {10:F1} deg)",
                 m.Header.Frame_id, m.Header.Stamp.Sec, m.Header.Stamp.Nanosec, p.X, p.Y, p.Z, q.X, q.Y, q.Z, q.W, yaw);
    }

    private static string DescribeImu(sensor_msgs.msg.Imu m)
    {
        var a = m.Linear_acceleration; var w = m.Angular_velocity;
        return F("frame '{0}'  stamp {1}.{2:D9}\n  accel  x {3:F2}  y {4:F2}  z {5:F2} m/s2\n  gyro   x {6:F3}  y {7:F3}  z {8:F3} rad/s",
                 m.Header.Frame_id, m.Header.Stamp.Sec, m.Header.Stamp.Nanosec, a.X, a.Y, a.Z, w.X, w.Y, w.Z);
    }

    private static string DescribeFix(sensor_msgs.msg.NavSatFix m) =>
        F("frame '{0}'  stamp {1}.{2:D9}\n  lat {3:F7}  lon {4:F7}  alt {5:F1} m",
          m.Header.Frame_id, m.Header.Stamp.Sec, m.Header.Stamp.Nanosec, m.Latitude, m.Longitude, m.Altitude);

    private static string DescribeOdom(wheel_msgs.msg.WheelOdom m)
    {
        return F("frame '{0}'  stamp {1}.{2:D9}\n  velocity  [{3}]  m/s\n  distance  [{4}]  m   (FL, FR, RL, RR)",
                 m.Header.Frame_id, m.Header.Stamp.Sec, m.Header.Stamp.Nanosec, Join(m.Velocity), Join(m.Position));
    }

    private static string DescribeCloud(sensor_msgs.msg.PointCloud2 m)
    {
        return F("frame '{0}'  stamp {1}.{2:D9}\n  {3} x {4} points, {5} B/point, {6:N0} bytes{7}",
                 m.Header.Frame_id, m.Header.Stamp.Sec, m.Header.Stamp.Nanosec, m.Width, m.Height, m.Point_step,
                 m.Data != null ? m.Data.Length : 0, m.Is_dense ? ", dense" : "");
    }

    // float[] or double[] - whichever the generated message uses.
    private static string Join(System.Collections.IEnumerable values) =>
        values == null ? "" : string.Join(", ", values.Cast<object>().Select(v => Convert.ToDouble(v).ToString("F2", CultureInfo.InvariantCulture)));

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    private void OnGUI()
    {
        UiScale.Apply();
        if (!_visible) return;

        if (_style == null)
            _style = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft, fontSize = 14, richText = true, wordWrap = false,
                padding = new RectOffset(10, 10, 8, 8),
            };

        var text = new System.Text.StringBuilder("<b>ROS 2 monitor</b>   (F8 to hide)\n" + _status + "\n");
        long now = _clock.ElapsedTicks;
        long window = Stopwatch.Frequency * 2;

        lock (_lock)
        {
            foreach (var t in _topics)
            {
                while (t.Recent.Count > 0 && now - t.Recent.Peek() > window) t.Recent.Dequeue();
                double hz = t.Recent.Count / 2.0;
                double age = t.LastTicks < 0 ? -1 : (now - t.LastTicks) / (double)Stopwatch.Frequency;

                string state = t.Count == 0 ? "<color=#ff6060>NO MESSAGES</color>"
                             : age > 2 ? $"<color=#ffb040>stale {age:F0} s</color>"
                             : $"<color=#60ff60>{hz:F1} Hz</color>";

                text.Append($"\n<b>{t.Topic}</b>  <i>{t.Type}</i>   {state}   total {t.Count}\n  {t.Last}\n");
            }
        }

        // The command path, inbound: what the vehicle is doing with /cmd_vel.
        text.Append($"\n<b>{Ros2CmdVelDriver.Topic}</b>  <i>geometry_msgs/Twist, subscribed - drives the vehicle</i>\n  {Ros2CmdVelDriver.Status}\n");

        text.Append($"\n<b>ArduPilot</b>  <i>JSON over UDP {ArduPilotBridge.Port}</i>\n  {ArduPilotBridge.Status}\n");

        var content = new GUIContent(text.ToString());
        Vector2 size = _style.CalcSize(content);
        GUI.Box(new Rect(10, 10, Mathf.Max(size.x, 420), size.y), content, _style);
        PanelBottom = 10 + size.y;
    }

    private void OnDestroy()
    {
        if (_node != null && _unity != null)
        {
            try { _unity.RemoveNode(_node); } catch (Exception) { /* shutting down */ }
        }
    }
}
