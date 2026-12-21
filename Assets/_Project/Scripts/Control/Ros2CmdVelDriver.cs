using System;
using System.Diagnostics;
using Ezereal;
using ROS2;
using UnityEngine;
using Debug = UnityEngine.Debug;

/// <summary>
/// Drives the vehicle from ROS 2 <c>/cmd_vel</c> (geometry_msgs/Twist): the standard command that
/// teleop_twist_keyboard, Nav2 and most ROS planners publish.
///
///   linear.x   wanted forward speed, m/s (negative = reverse)
///   angular.z  wanted yaw rate, rad/s, ROS convention: positive = turn LEFT (counter-clockwise)
///
/// Twist asks for a *speed*, not a pedal position, so a small PI loop turns the speed error into
/// Ezereal throttle / brake, and the yaw rate becomes a steer angle through the bicycle model
/// delta = atan(L * omega / v). Gear (Drive / Reverse) follows the sign of linear.x, stopping first.
///
/// Arbitration with the keyboard: while commands arrive, ROS wins - the values are re-applied
/// every frame, overwriting whatever a key press set. If no command arrives for
/// <see cref="TimeoutSeconds"/>, the vehicle is braked to a stop and control is handed back.
/// That watchdog is the safety net for a crashed or disconnected publisher: without it the
/// vehicle would keep driving on the last command it heard.
///
/// Runs only on the node that drives (the owner of the vehicle), only with ROS 2 on for the
/// session, never in replay. Installs itself; nothing to add to any scene.
///
/// Note for precise autonomy: Ezereal smooths steering (steeringSpeed) and reduces the steer
/// angle above 20 km/h. Fine for teleop; an autopilot (ArduPilot) should eventually bypass it
/// and write WheelColliders directly.
/// </summary>
public class Ros2CmdVelDriver : MonoBehaviour
{
    public const string Topic = "/cmd_vel";
    private const float TimeoutSeconds = 0.5f;

    // Speed loop. Throttle is 0..1 in Ezereal; brake 0..1.
    private const float Kp = 0.35f, Ki = 0.15f, BrakeGain = 0.4f;
    private const float StopSpeed = 0.15f;       // m/s - "stopped" for gear changes and hand-back
    private const float HoldBrake = 0.3f;        // brake while commanded to stand still

    /// <summary>One line for the ROS 2 monitor (F8).</summary>
    public static string Status { get; private set; } = "not started";

    // Latest command, written on the ROS executor thread, read in Update.
    private readonly object _lock = new object();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _cmdV, _cmdW;
    private long _cmdTicks = -1;
    private long _cmdCount;

    private ROS2UnityComponent _unity;
    private ROS2Node _node;
    private Action _setup;
    private volatile bool _setupDone;
    private float _nextAttempt;

    private EzerealCarController _car;
    private Rigidbody _body;
    private float _wheelbase = 3f;
    private float _integral;
    private bool _inControl;
    private static Ros2CmdVelDriver s_instance;

    /// <summary>True while /cmd_vel is driving the vehicle (for the on-screen driver label).</summary>
    public static bool InControl => s_instance != null && s_instance._inControl;

    private void OnEnable() => s_instance = this;


    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindFirstObjectByType<Ros2CmdVelDriver>(FindObjectsInactive.Include) != null) return;
        var host = new GameObject("Ros2CmdVelDriver");
        DontDestroyOnLoad(host);
        host.AddComponent<Ros2CmdVelDriver>();
    }

    private void Update()
    {
        if (!Ros2Config.Enabled) { Status = "off (ROS 2 is off for this session)"; return; }
        if (SimulationMode.Instance != null && SimulationMode.Instance.IsReplayMode) { Release(); Status = "paused (replay)"; return; }

        EnsureSubscribed();
        if (_node == null) return;

        if (_car == null && !FindVehicle()) { Status = $"listening on {Topic} - no vehicle driven by this node"; return; }

        // ArduPilot outranks /cmd_vel: an autopilot in the middle of a mission must not be overridden.
        if (ArduPilotBridge.Active)
        {
            _inControl = false; _integral = 0f;
            Status = "yielding - ArduPilot has the vehicle";
            return;
        }

        double v, w; long ticks, count;
        lock (_lock) { v = _cmdV; w = _cmdW; ticks = _cmdTicks; count = _cmdCount; }

        double age = ticks < 0 ? double.MaxValue : (_clock.ElapsedTicks - ticks) / (double)Stopwatch.Frequency;
        float speed = Vector3.Dot(_body.linearVelocity, _body.transform.forward);   // m/s, signed

        if (age <= TimeoutSeconds)
        {
            _inControl = true;
            Apply((float)v, (float)w, speed, Time.deltaTime);
            Status = $"<color=#60ff60>DRIVING</color>  v={v:F2} m/s  w={w:F2} rad/s   speed {speed:F2} m/s   ({count} cmds)";
        }
        else if (_inControl)
        {
            // Watchdog: no fresh command - brake to a stop, then give the keyboard its vehicle back.
            Apply(0f, 0f, speed, Time.deltaTime);
            Status = $"<color=#ffb040>TIMEOUT</color> - no {Topic} for {TimeoutSeconds:F1} s, braking";
            if (Mathf.Abs(speed) < StopSpeed) Release();
        }
        else
        {
            Status = count == 0 ? $"listening on {Topic} - no commands yet" : $"idle - last command {age:F0} s ago (keyboard has control)";
        }
    }

    private void Apply(float vWanted, float wWanted, float speed, float dt)
    {
        float vMax = _car.maxForwardSpeed / 3.6f, vMaxRev = _car.maxReverseSpeed / 3.6f;
        vWanted = Mathf.Clamp(vWanted, -vMaxRev, vMax);

        float throttle = 0f, brake = 0f;

        if (Mathf.Abs(vWanted) < 0.05f)
        {
            // Stand still: brake whatever is left, then hold.
            _integral = 0f;
            brake = Mathf.Abs(speed) > StopSpeed ? Mathf.Clamp01(BrakeGain * Mathf.Abs(speed)) : HoldBrake;
        }
        else
        {
            bool forward = vWanted > 0f;

            // Moving the wrong way: brake to a stop before changing gear.
            if ((forward && speed < -StopSpeed) || (!forward && speed > StopSpeed))
            {
                _integral = 0f;
                brake = Mathf.Clamp01(BrakeGain * Mathf.Abs(speed) + 0.2f);
            }
            else
            {
                _car.SetGear(forward ? AutomaticGears.Drive : AutomaticGears.Reverse);

                // Work in magnitudes along the chosen direction.
                float err = Mathf.Abs(vWanted) - Mathf.Abs(speed);
                _integral = Mathf.Clamp(_integral + err * dt, -2f, 2f);
                float u = Kp * err + Ki * _integral;

                if (u >= 0f) throttle = Mathf.Clamp01(u);
                else if (err < -0.3f) brake = Mathf.Clamp01(-BrakeGain * err);   // clearly too fast
                // Ezereal's reverse is on/off: any positive throttle means full reverse torque.
            }
        }

        // Steering: bicycle model. Unity's steer angle is positive to the RIGHT, ROS's yaw rate is
        // positive to the LEFT - hence the minus. Below walking pace use a nominal speed so the
        // angle stays finite and the wheels already point where the vehicle is about to go.
        float vRef = Mathf.Abs(vWanted) > 0.3f ? vWanted : (Mathf.Abs(speed) > 0.3f ? speed : (vWanted < 0f ? -0.3f : 0.3f));
        float steerDeg = -Mathf.Atan(_wheelbase * wWanted / vRef) * Mathf.Rad2Deg;
        steerDeg = Mathf.Clamp(steerDeg, -_car.maxSteerAngle, _car.maxSteerAngle);

        _car.SetCurrentAccelerationValue(throttle);
        _car.SetCurrentBrakeValue(brake);
        _car.SetTargetSteerAngle(steerDeg);
    }

    private void Release()
    {
        if (!_inControl) return;
        _inControl = false;
        _integral = 0f;
        if (_car == null) return;
        _car.SetCurrentAccelerationValue(0f);
        _car.SetCurrentBrakeValue(0f);
        _car.SetTargetSteerAngle(0f);
        _car.SetGear(AutomaticGears.Drive);   // hand back in Drive, not in a Reverse the operator never chose
    }

    private bool FindVehicle()
    {
        var vehicle = VehicleTeleporter.FindDrivenVehicle();
        if (vehicle == null) return false;

        _car = vehicle.GetComponentInChildren<EzerealCarController>();
        _body = _car != null ? _car.vehicleRB : null;
        if (_car == null || _body == null) { _car = null; return false; }

        // Wheelbase from the wheel colliders, in the vehicle's own frame.
        var t = _body.transform;
        float front = (t.InverseTransformPoint(_car.frontLeftWheelCollider.transform.position).z +
                       t.InverseTransformPoint(_car.frontRightWheelCollider.transform.position).z) * 0.5f;
        float rear = (t.InverseTransformPoint(_car.rearLeftWheelCollider.transform.position).z +
                      t.InverseTransformPoint(_car.rearRightWheelCollider.transform.position).z) * 0.5f;
        if (front - rear > 0.5f) _wheelbase = front - rear;

        Debug.Log($"[Ros2CmdVelDriver] Driving '{vehicle.name}' from {Topic}, wheelbase {_wheelbase:F2} m.");
        return true;
    }

    /// <summary>Same pattern as Ros2Monitor: the subscription is created on the ROS executor thread.</summary>
    private void EnsureSubscribed()
    {
        if (_setup != null && _setupDone)
        {
            _unity.UnregisterExecutable(_setup);
            _setup = null;
        }
        if (_node != null || _setup != null || Time.unscaledTime < _nextAttempt) return;
        _nextAttempt = Time.unscaledTime + 1f;

        _unity = FindAnyObjectByType<ROS2UnityComponent>();
        if (_unity == null || !_unity.Ok()) { Status = "waiting for ROS 2..."; return; }

        var unity = _unity;
        _setupDone = false;
        _setup = () =>
        {
            if (_setupDone) return;
            _setupDone = true;
            try
            {
                Ros2Trace.Mark($"CmdVel CreateNode + subscription {Topic} ...");
                var node = unity.CreateNode("forge_cmd_vel");
                var qos = new QualityOfServiceProfile(QosPresetProfile.SENSOR_DATA);   // best effort: matches any publisher
                node.CreateSubscription<geometry_msgs.msg.Twist>(Topic, OnTwist, qos);
                Ros2Trace.Mark($"CmdVel CreateNode + subscription {Topic} done");
                _node = node;
            }
            catch (Exception e)
            {
                Status = "could not subscribe: " + e.Message;
            }
        };
        _unity.RegisterExecutable(_setup);
    }

    // ROS executor thread: no Unity API.
    private void OnTwist(geometry_msgs.msg.Twist msg)
    {
        long now = _clock.ElapsedTicks;
        lock (_lock)
        {
            _cmdV = msg.Linear.X;
            _cmdW = msg.Angular.Z;
            _cmdTicks = now;
            _cmdCount++;
        }
    }

    private void OnDestroy()
    {
        if (_node != null && _unity != null)
        {
            try { _unity.RemoveNode(_node); } catch (Exception) { /* shutting down */ }
        }
    }
}
