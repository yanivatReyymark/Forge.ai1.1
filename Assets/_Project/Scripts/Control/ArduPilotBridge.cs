using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Ezereal;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Dedicated ArduPilot interface: Forge is the physics backend of an ArduPilot Rover SITL, over
/// ArduPilot's JSON simulator protocol (libraries/SITL/examples/JSON/readme.md).
///
///   IF-01  ArduPilot -> Forge   UDP 127.0.0.1:9002, exactly 40 bytes: uint16 magic 18458,
///                               uint16 frame_rate, uint32 frame_count, uint16 pwm[16] (little-endian, us)
///   IF-02  Forge -> ArduPilot   UDP back to the sender, "\n{json}\n": timestamp, imu.gyro, imu.accel_body,
///                               position, velocity (NED / FRD), quaternion [w,x,y,z] FRD->NED
///
/// HARD LOCKSTEP. While SITL is connected the bridge owns the physics clock
/// (SimulationScheduler.PhysicsOwner): each new valid frame applies the command, advances physics by
/// exactly 1 / ardupilotStateHz, samples the whole state at that one instant and replies. No frame,
/// no physics. ArduPilot paces itself to real time against our timestamps, so when Forge falls
/// behind it answers immediately and the bridge runs several frames in one rendered frame to catch
/// up; when Forge cannot keep up the simulation slows down instead of skipping, and the on-screen
/// monitor shows the real-time factor.
///
/// RATES (config.json, both default 60 Hz)
///   ardupilotStateHz    lockstep rate: physics step = 1/this, one reply per step. Paces both directions.
///   ardupilotCommandHz  how often (in sim time) the latest command is sampled; held in between.
///
/// DRIVE INHIBIT. The vehicle only follows ArduPilot when BOTH Forge allows it (F7) AND ArduPilot
/// reports armed, read from the throttle channel: a zero pulse means disarmed (set MOT_SAFE_DISARM=1
/// so a disarmed Rover outputs no pulse). Otherwise neutral controls with the brake on - and state
/// keeps flowing.
///
/// FAULTS - malformed packet, sequence gap, conflicting repeat, timeout - inhibit the drive, PAUSE
/// physics, and are logged. Only the operator resumes (Resume button on the monitor). A repeated
/// identical frame is not a fault: the cached reply is resent without advancing time. A frame
/// counter that goes backwards is a SITL restart: sim time and IMU history reset.
///
/// Every frame is logged to SensorsOutput/&lt;run&gt;/ardupilot_log.csv.
///
/// Frames: Unity is left-handed (x east, y up, z north); ArduPilot is NED in the world and FRD on
/// the body. Position is relative to the map's georeference origin = the SITL --home.
/// </summary>
public class ArduPilotBridge : MonoBehaviour
{
    public const int Port = 9002;

    private const ushort Magic16 = 18458;
    private const int PacketSize = 8 + 16 * 2;          // 40 bytes - the only accepted size

    // Rover defaults: SERVO1_FUNCTION = 26 (GroundSteering), SERVO3_FUNCTION = 70 (Throttle).
    private const int SteeringChannel = 0;              // channel 1
    private const int ThrottleChannel = 2;              // channel 3

    private const float ReplyTimeout = 1.0f;            // s after a reply with no next frame -> fault
    // ArduPilot sends its first frame or two and then stops for well over a second while it boots
    // (parameters, EEPROM, sensor init) - wall time, not sim time. A 1 s timeout faulted every
    // second SITL start on frame 1. The short timeout applies once the session is under way.
    private const float StartupReplyTimeout = 30.0f;
    private const double StartupSimTime = 5.0;          // s of sim time covered by the startup timeout
    private const float PeerReleaseTimeout = 3.0f;
    private const float HoldSpeed = 0.5f;               // m/s: neutral throttle below this holds the vehicle braked
    // Effort per unit of speed error, as a fraction of full throttle: 4 means a quarter of the
    // full-throttle speed short of the command is already full torque.
    private const float MotorGain = 4f;      // s of silence from the locked peer -> accept a new one
    private const int MaxFramesPerRender = 8;           // catch-up cap per rendered frame
    private const double CatchUpBudget = 0.010;         // s of wall time per rendered frame spent catching up
    private const double MaxLag = 0.5;                  // s behind real time before we stop trying to catch up

    // Pulses outside this window are not commands - "no signal", never full deflection.
    private const ushort PulseValidMin = 800, PulseValidMax = 2200;

    private const Key DriveEnableKey = Key.F7;
    private const Key DriverToggleKey = Key.F6;          // who drives: ArduPilot <-> operator (WASD)

    [Header("Calibration - ArduPilot SERVOn_MIN / TRIM / MAX (defaults 1100 / 1500 / 1900)")]
    public ushort steerMin = 1100, steerTrim = 1500, steerMax = 1900;
    public bool steerReversed;
    public ushort throttleMin = 1100, throttleTrim = 1500, throttleMax = 1900;
    public bool throttleReversed;

    private const string Pref = "Forge.ArduPilotEnabled";

    /// <summary>The lobby's choice for this session (remembered between runs).</summary>
    public static bool SessionEnabled { get; private set; }

    /// <summary>True while SITL owns the vehicle: other drivers (keyboard, /cmd_vel) must yield.</summary>
    public static bool Active { get; private set; }

    /// <summary>Lines for the F8 panel.</summary>
    public static string Status { get; private set; } = "off";

    public enum Control { Off, Listening, Driving, HoldingOperator, HoldingDisarmed, Paused, Stopping, Manual }

    /// <summary>
    /// F6: the operator drives with the keyboard while SITL stays connected. Lockstep keeps running,
    /// so ArduPilot keeps receiving state and its EKF follows the vehicle; its commands are ignored.
    /// The lobby choice is only the start state - F6 switches either way during the run.
    /// </summary>
    public static bool ManualOverride { get; private set; }

    /// <summary>Who has the vehicle, from the bridge's point of view (for the on-screen driver label).</summary>
    public static Control State { get; private set; } = Control.Off;

    /// <summary>SITL arguments matching this map, e.g. --model JSON:127.0.0.1 --home lat,lon,alt,0</summary>
    public static string SitlArguments { get; private set; } = "";

    /// <summary>SITL --home value for this map ("lat,lon,alt,heading"), or null until the vehicle and map are known / when the map has no Georeference.</summary>
    public static string HomeLocation { get; private set; }

    public static bool SavedChoice => PlayerPrefs.GetInt(Pref, 0) != 0;

    private static bool? _pendingDriveRequest;

    /// <summary>
    /// The F7 switch, for editor tooling and automated test runs (applied on the next Update and
    /// logged as a remote change). Operators use F7.
    /// </summary>
    public static void RequestDriveEnabled(bool enabled) => _pendingDriveRequest = enabled;

    /// <summary>Operator resume after a fault, for editor tooling (same as the Resume button).</summary>
    public static void RequestResume()
    {
        var bridge = FindFirstObjectByType<ArduPilotBridge>();
        if (bridge != null && bridge.Faulted) bridge.Resume();
    }

    public static void SetSessionEnabled(bool enabled)
    {
        SessionEnabled = enabled;
        PlayerPrefs.SetInt(Pref, enabled ? 1 : 0);
        PlayerPrefs.Save();
        Debug.Log($"[ArduPilot] Bridge {(enabled ? "enabled" : "disabled")} for this session.");
    }

    // ===========================================================================================
    // Receive thread <-> main thread. Everything here is guarded by _lock.
    // ===========================================================================================
    private readonly object _lock = new object();
    private IPEndPoint _peer;                       // the locked SITL peer
    private bool _pending;                          // a new frame waiting to be stepped
    private byte[] _pendingPacket;
    private uint _pendingFrame;
    private long _pendingArrivalTicks;
    private bool _haveLastFrame;
    private uint _lastFrame;
    private bool _restarted;
    private ushort _sitlRate;
    private long _lastPacketTicks = -1;
    private long _packets, _rejectedSize, _rejectedPeer, _repeats, _ignoredWhilePaused;
    private bool _haveCached;                       // last frame answered, for repeats
    private uint _cachedFrame;
    private byte[] _cachedPacket, _cachedReply;
    private string _fault;                          // null = no fault
    private readonly AutoResetEvent _packetEvent = new AutoResetEvent(false);

    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private UdpClient _udp;
    private Thread _thread;
    private volatile bool _running;

    // ===========================================================================================
    // Main thread
    // ===========================================================================================
    private EzerealCarController _car;
    private Rigidbody _body;
    private bool _engaged;                          // lockstep owns physics
    private double _simTime;                        // ArduPilot timestamp, s
    private double _engageWall, _engageSim, _sessionStartSim;         // real-time baseline
    private double _nextCommandTime;
    private double _lastReplyWall = -1;
    private bool _driveEnabled;                     // F7
    private bool _armed, _haveCommand;
    private float _heldSteer, _heldThrottle;
    private ushort _lastSteerPwm, _lastThrottlePwm;
    private uint _lastStepFrame;
    private Vector3 _accelWorld;
    private bool _faultHandled;
    private bool _haveHome;
    private double _homeLat, _homeLon, _homeAlt;

    // measured rates
    private double _rateWindowStart = -1, _simAtWindow;
    private long _rxAtWindow, _txCount, _txAtWindow, _cmdCount, _cmdAtWindow;
    private float _rxHz, _txHz, _cmdHz, _realtime;

    private StreamWriter _log;
    private double _lastFlush;

    private GUIStyle _style;
    private Action<float> _stepControls;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        SessionEnabled = false; Active = false; Status = "off"; HomeLocation = null; ManualOverride = false;
        if (FindFirstObjectByType<ArduPilotBridge>(FindObjectsInactive.Include) != null) return;
        var host = new GameObject("ArduPilotBridge");
        DontDestroyOnLoad(host);
        host.AddComponent<ArduPilotBridge>();
    }

    private void OnEnable()
    {
        SimulationScheduler.PhysicsOwner = Lockstep;
        _stepControls = dt => { if (_car != null) _car.StepControls(dt); };
    }

    private void OnDisable()
    {
        if (SimulationScheduler.PhysicsOwner == (Func<float, bool>)Lockstep)
            SimulationScheduler.PhysicsOwner = null;
    }

    private void Update()
    {
        var kbToggle = Keyboard.current;
        if (kbToggle != null && kbToggle[DriverToggleKey].wasPressedThisFrame && FindVehicleExists()) ToggleDriver();

        if (!SessionEnabled) { if (_running) Stop(); Status = "off (switch ARDUPILOT on in the lobby)"; State = Control.Off; return; }
        if (!_running) StartListening();

        var kb = Keyboard.current;
        if (kb != null && kb[DriveEnableKey].wasPressedThisFrame)
        {
            _driveEnabled = !_driveEnabled;
            LogEvent(_driveEnabled ? "drive enabled by operator (F7)" : "drive inhibited by operator (F7)");
        }
        if (_pendingDriveRequest.HasValue)
        {
            _driveEnabled = _pendingDriveRequest.Value;
            _pendingDriveRequest = null;
            LogEvent(_driveEnabled ? "drive enabled remotely (tooling)" : "drive inhibited remotely (tooling)");
        }

        if (_car == null) FindVehicle();

        // Silence: we replied and SITL never sent the next frame. That is what closing SITL looks
        // like, so it is a disconnect, not a fault: bring the vehicle to a stop, give physics back to
        // the scheduler and the vehicle back to the keyboard, and wait for the next SITL - no Resume.
        // Real protocol faults (malformed packet, sequence gap, conflicting repeat) still pause.
        float timeout = _simTime - _sessionStartSim < StartupSimTime ? StartupReplyTimeout : ReplyTimeout;
        if (_engaged && !Faulted && _lastReplyWall >= 0 && Wall - _lastReplyWall > timeout)
            Disconnect($"SITL silent for {timeout:F1} s after frame {_lastStepFrame}");

        if (_stopping) StopAfterDisconnect();

        if (Faulted && !_faultHandled) OnFault();

        UpdateRates();
        Status = BuildStatus();
        State = !_running ? Control.Off
              : Faulted ? Control.Paused
              : _stopping ? Control.Stopping
              : !_engaged ? Control.Listening
              : ManualOverride ? Control.Manual
              : !_driveEnabled ? Control.HoldingOperator
              : !_armed ? Control.HoldingDisarmed
              : Control.Driving;
        if (_log != null && Wall - _lastFlush > 1.0) { _log.Flush(); _lastFlush = Wall; }
    }

    private static bool FindVehicleExists() => VehicleTeleporter.FindDrivenVehicle() != null;

    /// <summary>
    /// F6. With ArduPilot running it swaps the driver between ArduPilot and the keyboard. Started
    /// with ArduPilot OFF in the lobby, it brings ArduPilot up for the rest of this run (SITL and the
    /// ground station last chosen in the lobby, QGroundControl if none) - the lobby setting itself
    /// is not changed, so the next run starts as the lobby says.
    /// </summary>
    private void ToggleDriver()
    {
        if (!SessionEnabled)
        {
            SessionEnabled = true;
            ManualOverride = false;
            _driveEnabled = true;
            int mode = PlayerPrefs.GetInt("Forge.ArduPilotMode", 0);
            var station = mode switch
            {
                1 => SitlLauncher.GroundStation.MissionPlanner,
                3 => SitlLauncher.GroundStation.Both,
                4 => SitlLauncher.GroundStation.Manual,
                _ => SitlLauncher.GroundStation.QGC,
            };
            if (station != SitlLauncher.GroundStation.Manual) StartCoroutine(SitlLauncher.Run(station));
            Debug.Log($"[ArduPilot] F6 - ArduPilot switched on for this run ({station}). It drives once SITL connects and arms.");
            return;
        }

        ManualOverride = !ManualOverride;
        if (_car != null)
        {
            _car.keyboardOverride = ManualOverride && _car.externalClock;
            _car.directSteering = !ManualOverride && _engaged;
            _car.SetCurrentAccelerationValue(0f);
            _car.SetCurrentBrakeValue(0f);
            _car.SetTargetSteerAngle(0f);
        }
        if (!ManualOverride) _driveEnabled = true;           // handing back means "ArduPilot, drive"
        LogEvent(ManualOverride ? "operator took the vehicle (F6) - ArduPilot commands ignored"
                                : "vehicle handed back to ArduPilot (F6) - drive enabled");
        Debug.Log(ManualOverride ? "[ArduPilot] F6 - you are driving (WASD). ArduPilot keeps receiving state."
                                 : "[ArduPilot] F6 - ArduPilot is driving again.");
    }

    private double Wall => _clock.Elapsed.TotalSeconds;
    private bool Faulted { get { lock (_lock) return _fault != null; } }
    private double Period => 1.0 / ArduPilotConfig.StateHz;

    // ===========================================================================================
    // Lockstep - called by SimulationScheduler.Update in place of its own physics step
    // ===========================================================================================

    /// <returns>true when the bridge handled physics this frame (stepped it, or paused it).</returns>
    private bool Lockstep(float deltaTime)
    {
        if (!_running || _car == null || _body == null) return false;
        if (Faulted) return true;                           // paused
        if (!_engaged)
        {
            lock (_lock) if (!_pending) return false;       // no SITL yet: normal physics
            Engage();
        }

        double budgetEnd = Wall + CatchUpBudget;
        for (int steps = 0; steps < MaxFramesPerRender;)
        {
            // Never run ahead of real time: the cameras and every other sensor run on wall-clock
            // frames, so a sim clock racing ahead would desynchronise them from the vehicle. A
            // frame left pending here is taken on the next rendered frame.
            if ((_simTime - _engageSim) - (Wall - _engageWall) >= Period) break;

            if (TryTakeFrame(out byte[] packet, out uint frame, out long arrival, out bool restarted))
            {
                StepFrame(packet, frame, arrival, restarted);
                steps++;
                if (Faulted) break;
                continue;
            }

            // No frame waiting. Wait a moment for the next one only if we are behind real time -
            // then ArduPilot answers at once. When we are on time it is pacing itself and waiting
            // here would just stall rendering.
            double lag = (Wall - _engageWall) - (_simTime - _engageSim);
            if (lag > MaxLag) { _engageWall = Wall; _engageSim = _simTime; lag = 0; }   // give up the debt
            if (lag < Period || Wall >= budgetEnd) break;
            if (!_packetEvent.WaitOne(2)) break;
        }
        return true;
    }

    private void Engage()
    {
        _engaged = true;
        _stopping = false;
        Active = true;
        _car.directSteering = true;
        _car.externalClock = true;      // the car's controls now advance with sim time (StepControls)
        _car.EnsureStarted();           // an engine left off (Alt) would silently ignore every command
        _car.SetCurrentHandbrakeValue(0f); // a handbrake held from the keyboard would stay on: input is now ignored
        _car.keyboardOverride = ManualOverride;
        if (ManualOverride) _car.directSteering = false;
        lock (_lock)                    // arming state of the frame about to be stepped, so the log is right from row one
            if (_pendingPacket != null) _armed = Valid(BitConverter.ToUInt16(_pendingPacket, 8 + ThrottleChannel * 2));
        _engageWall = Wall; _engageSim = _simTime; _sessionStartSim = _simTime;
        _nextCommandTime = _simTime;
        _accelWorld = Vector3.zero;
        OpenLog();
        LogEvent($"lockstep engaged with {_peer} at {ArduPilotConfig.StateHz} Hz");
        Debug.Log($"[ArduPilot] Lockstep engaged: physics now advances {Period * 1000:F2} ms per ArduPilot frame.");
    }

    private bool TryTakeFrame(out byte[] packet, out uint frame, out long arrival, out bool restarted)
    {
        lock (_lock)
        {
            packet = _pendingPacket; frame = _pendingFrame; arrival = _pendingArrivalTicks; restarted = _restarted;
            if (!_pending || _fault != null) return false;
            _pending = false; _restarted = false;
            return true;
        }
    }

    private void StepFrame(byte[] packet, uint frame, long arrivalTicks, bool restarted)
    {
        if (restarted)
        {
            // Spec: on reset/restart clear caches, sim time and IMU history, and realign.
            _simTime = 0; _engageWall = Wall; _engageSim = 0; _sessionStartSim = 0; _nextCommandTime = 0;
            _accelWorld = Vector3.zero; _haveCommand = false;
            LogEvent("SITL restarted (frame counter went back) - sim time and IMU history reset");
            Debug.Log("[ArduPilot] SITL restarted - sim time and IMU history reset.");
        }

        ushort steerPwm = BitConverter.ToUInt16(packet, 8 + SteeringChannel * 2);
        ushort throttlePwm = BitConverter.ToUInt16(packet, 8 + ThrottleChannel * 2);
        _lastSteerPwm = steerPwm; _lastThrottlePwm = throttlePwm; _lastStepFrame = frame;

        // Armed indication: a valid throttle pulse. Disarmed Rover with MOT_SAFE_DISARM=1 sends 0.
        bool armed = Valid(throttlePwm);
        if (armed != _armed) LogEvent(armed ? "ArduPilot armed (throttle pulse present)" : "ArduPilot disarmed (no throttle pulse)");
        _armed = armed;

        if (Due(ref _nextCommandTime, _simTime, ArduPilotConfig.CommandHz))
        {
            _heldSteer = Normalise(steerPwm, steerMin, steerTrim, steerMax, steerReversed);
            _heldThrottle = Normalise(throttlePwm, throttleMin, throttleTrim, throttleMax, throttleReversed);
            _haveCommand = true;
            _cmdCount++;
        }

        if (ManualOverride) { }                              // the keyboard drives; ArduPilot's commands are ignored
        else if (_driveEnabled && _armed && _haveCommand) ApplyActuators(_heldSteer, _heldThrottle);
        else Inhibit();

        // Advance physics by exactly one period and sample everything at that instant.
        double period = Period;
        Vector3 v0 = _body.linearVelocity;
        SimulationScheduler.Simulate(period, _stepControls);
        _simTime += period;
        _accelWorld = (_body.linearVelocity - v0) / (float)period;

        byte[] reply = BuildState(_simTime);
        IPEndPoint peer;
        lock (_lock)
        {
            peer = _peer;
            _cachedPacket = packet; _cachedReply = reply; _cachedFrame = frame; _haveCached = true;
        }
        Send(reply, peer);
        _lastReplyWall = Wall;
        _txCount++;

        WriteRow(frame, arrivalTicks, steerPwm, throttlePwm, "");
    }

    // ===========================================================================================
    // Faults
    // ===========================================================================================

    private void RaiseFault(string reason)
    {
        lock (_lock) { if (_fault == null) _fault = reason; }
    }

    private void OnFault()
    {
        _faultHandled = true;
        string reason; lock (_lock) reason = _fault;
        if (_car != null) Inhibit();
        LogEvent("FAULT - drive inhibited, physics paused: " + reason);
        _log?.Flush();
        Debug.LogWarning("[ArduPilot] FAULT - drive inhibited, physics paused: " + reason + ". Press Resume on the ArduPilot monitor.");
    }

    /// <summary>Operator resume: forget the session's frame history and wait for SITL afresh.</summary>
    private bool _stopping;     // braking to rest after a disconnect, before the keyboard gets the vehicle

    /// <summary>SITL went away (closed, or silent past the timeout). Not a fault.</summary>
    private void Disconnect(string reason)
    {
        lock (_lock)
        {
            _peer = null; _pending = false; _haveLastFrame = false; _haveCached = false; _restarted = false;
        }
        _engaged = false;            // the scheduler steps physics again from the next frame
        _lastReplyWall = -1;
        Active = false;
        if (_car != null) { _car.externalClock = false; _car.directSteering = false; _car.keyboardOverride = false; }
        // Already driving by hand: nothing to bring to rest, the keyboard simply keeps the vehicle.
        _stopping = !ManualOverride;
        ManualOverride = false;
        LogEvent("DISCONNECTED - " + reason + "; stopping, then control returns to the keyboard");
        _log?.Flush();
        Debug.Log("[ArduPilot] " + reason + " - treated as a disconnect. Braking to a stop, then the keyboard has the vehicle.");
    }

    /// <summary>
    /// Holds the brake until the vehicle is nearly still, then hands it over. A vehicle released at
    /// speed would coast on with nobody in control - the operator has to take over first.
    /// </summary>
    private void StopAfterDisconnect()
    {
        if (_car == null || _body == null) { _stopping = false; return; }
        if (_engaged) { _stopping = false; return; }    // a new SITL took over meanwhile
        if (_body.linearVelocity.magnitude > 0.3f)
        {
            _car.SetCurrentAccelerationValue(0f);
            _car.SetCurrentBrakeValue(1f);
            _car.SetTargetSteerAngle(0f);
            return;
        }
        _stopping = false;
        Release();
        LogEvent("vehicle at rest - keyboard has control");
    }

    private void Resume()
    {
        string reason;
        lock (_lock)
        {
            reason = _fault;
            _fault = null;
            _peer = null; _pending = false; _haveLastFrame = false; _haveCached = false; _restarted = false;
        }
        _faultHandled = false;
        _engaged = false; _lastReplyWall = -1;
        Release();
        LogEvent("RESUMED by operator after: " + reason);
        Debug.Log("[ArduPilot] Resumed by operator. Physics runs normally until SITL sends the next frame.");
    }

    // ===========================================================================================
    // Actuators: PWM -> vehicle
    // ===========================================================================================

    private void ApplyActuators(float steer, float throttle)
    {
        _car.directSteering = true;
        float speed = Vector3.Dot(_body.linearVelocity, _body.transform.forward);   // m/s, signed

        // Steering: higher PWM = right (ArduPilot convention; SERVO1_REVERSED flips it). Unity's
        // steer angle is also positive to the right.
        _car.SetTargetSteerAngle(steer * _car.maxSteerAngle);

        // Throttle is a SPEED command, not a pedal. ArduPilot's speed controller assumes the rover
        // behaves like an electric drive: a fixed throttle settles at a fixed speed (its feed-forward
        // is CRUISE_THROTTLE at CRUISE_SPEED). Ezereal maps input to engine torque instead, so any
        // positive throttle keeps accelerating - the first runs overshot a 2 m/s cruise to 3.6 m/s
        // and held 2 m/s on 0-2 % throttle. This emulates a motor with back-EMF: effort is
        // proportional to (throttle - speed / full-throttle speed). It pushes while slower than the
        // commanded speed, fades to zero at it, and brakes (regeneration) when faster.
        float vFull = ArduPilotConfig.FullThrottleSpeed;
        float effort = Mathf.Clamp((throttle - speed / vFull) * MotorGain, -1f, 1f);

        float accel = 0f, brake = 0f;
        if (throttle == 0f && Mathf.Abs(speed) < HoldSpeed)
        {
            // Neutral and (nearly) stopped: hold. ArduPilot brings the rover to rest and then
            // outputs zero - "stay here". A free-rolling WheelCollider has no creep or drag to keep
            // it there: the first GUIDED test stopped at its point and then rolled ~10 m downhill
            // into a building.
            brake = 1f;
        }
        else if (speed > 0.2f)                       // rolling forward
        {
            if (effort >= 0f) { _car.SetGear(AutomaticGears.Drive); accel = effort; }
            else brake = -effort;
        }
        else if (speed < -0.2f)                      // rolling backward
        {
            if (effort <= 0f) { _car.SetGear(AutomaticGears.Reverse); accel = -effort; }
            else brake = effort;
        }
        else                                         // about stopped: the sign of the command picks the gear
        {
            if (throttle > 0f) { _car.SetGear(AutomaticGears.Drive); accel = Mathf.Max(effort, 0f); }
            else if (throttle < 0f) { _car.SetGear(AutomaticGears.Reverse); accel = Mathf.Max(-effort, 0f); }
        }

        _car.SetCurrentAccelerationValue(accel);
        _car.SetCurrentBrakeValue(brake);
    }

    /// <summary>Neutral controls with the brake held: the vehicle stays where it is.</summary>
    private void Inhibit()
    {
        _car.directSteering = true;
        _car.SetTargetSteerAngle(0f);
        _car.SetCurrentAccelerationValue(0f);
        _car.SetCurrentBrakeValue(1f);
    }

    private static bool Valid(ushort pwm) => pwm >= PulseValidMin && pwm <= PulseValidMax;

    /// <summary>
    /// PWM -> [-1, 1] around the servo's own trim, each side scaled to its own end point, so the
    /// full ArduPilot output range reaches full deflection. A zero or out-of-range pulse is a
    /// disabled input and maps to neutral - never to full reverse.
    /// </summary>
    private static float Normalise(ushort pwm, ushort min, ushort trim, ushort max, bool reversed)
    {
        if (!Valid(pwm)) return 0f;
        float v = pwm >= trim
            ? (pwm - trim) / (float)Mathf.Max(1, max - trim)
            : (pwm - trim) / (float)Mathf.Max(1, trim - min);
        v = Mathf.Clamp(v, -1f, 1f);
        if (reversed) v = -v;
        return Mathf.Abs(v) < 0.02f ? 0f : v;            // trim deadband
    }

    /// <summary>Hands the vehicle back to the keyboard.</summary>
    private void Release()
    {
        Active = false;
        if (_car == null) return;
        _car.directSteering = false;
        _car.externalClock = false;
        _car.keyboardOverride = false;
        _car.SetCurrentAccelerationValue(0f);
        _car.SetCurrentBrakeValue(0f);
        _car.SetTargetSteerAngle(0f);
        _car.SetGear(AutomaticGears.Drive);
    }

    /// <summary>Fixed-rate gate: advances by whole periods so the average rate is exact.</summary>
    private static bool Due(ref double next, double now, float hz)
    {
        if (now + 1e-9 < next) return false;
        double period = 1.0 / hz;
        next = Math.Max(next + period, now);
        return true;
    }

    // ===========================================================================================
    // State: vehicle -> JSON
    // ===========================================================================================

    // Unity world (x east, y up, z north) -> NED.
    private static Vector3 WorldToNed(Vector3 u) => new Vector3(u.z, u.x, -u.y);

    // Unity body (x right, y up, z forward) -> FRD, for ordinary vectors.
    private static Vector3 LocalToFrd(Vector3 u) => new Vector3(u.z, u.x, -u.y);

    /// <summary>All fields are sampled here, at one instant (right after the physics step).</summary>
    private byte[] BuildState(double timestamp)
    {
        Transform t = _body.transform;

        Vector3 posNed = WorldToNed(_body.position);
        Vector3 velNed = WorldToNed(_body.linearVelocity);

        // Gyro: angular velocity is a pseudo-vector, so the handedness change flips roll and pitch:
        // Unity +z (roll) lifts the right side, FRD +p lowers it; Unity +x (pitch) lowers the nose,
        // FRD +q raises it; Unity +y (yaw) turns right, as does FRD +r.
        Vector3 w = t.InverseTransformDirection(_body.angularVelocity);
        Vector3 gyro = new Vector3(-w.z, -w.x, w.y);

        // Accelerometer: specific force (acceleration minus gravity), in the body frame. At rest on
        // level ground this is (0, 0, -9.81) in FRD - an accelerometer reads "up", not zero.
        Vector3 accelBody = LocalToFrd(t.InverseTransformDirection(_accelWorld - Physics.gravity));

        // Attitude as a quaternion [w, x, y, z] rotating FRD into NED. The DCM's columns are the
        // body axes expressed in NED. Level and facing north gives exactly [1, 0, 0, 0].
        double[] q = DcmToQuaternion(WorldToNed(t.forward), WorldToNed(t.right), WorldToNed(-t.up));

        var sb = new StringBuilder(360);
        sb.Append("\n{\"timestamp\":").Append(N(timestamp))
          .Append(",\"imu\":{\"gyro\":").Append(V(gyro)).Append(",\"accel_body\":").Append(V(accelBody)).Append('}')
          .Append(",\"position\":").Append(V(posNed))
          .Append(",\"quaternion\":[").Append(N(q[0])).Append(',').Append(N(q[1])).Append(',').Append(N(q[2])).Append(',').Append(N(q[3])).Append(']')
          .Append(",\"velocity\":").Append(V(velNed))
          .Append("}\n");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    /// <summary>Shepperd's method. c0, c1, c2 are the DCM columns (body F, R, D axes in NED).</summary>
    private static double[] DcmToQuaternion(Vector3 c0, Vector3 c1, Vector3 c2)
    {
        double m00 = c0.x, m10 = c0.y, m20 = c0.z;
        double m01 = c1.x, m11 = c1.y, m21 = c1.z;
        double m02 = c2.x, m12 = c2.y, m22 = c2.z;
        double tr = m00 + m11 + m22, qw, qx, qy, qz;
        if (tr > 0)
        {
            double s = Math.Sqrt(tr + 1.0) * 2;
            qw = 0.25 * s; qx = (m21 - m12) / s; qy = (m02 - m20) / s; qz = (m10 - m01) / s;
        }
        else if (m00 > m11 && m00 > m22)
        {
            double s = Math.Sqrt(1.0 + m00 - m11 - m22) * 2;
            qw = (m21 - m12) / s; qx = 0.25 * s; qy = (m01 + m10) / s; qz = (m02 + m20) / s;
        }
        else if (m11 > m22)
        {
            double s = Math.Sqrt(1.0 + m11 - m00 - m22) * 2;
            qw = (m02 - m20) / s; qx = (m01 + m10) / s; qy = 0.25 * s; qz = (m12 + m21) / s;
        }
        else
        {
            double s = Math.Sqrt(1.0 + m22 - m00 - m11) * 2;
            qw = (m10 - m01) / s; qx = (m02 + m20) / s; qy = (m12 + m21) / s; qz = 0.25 * s;
        }
        if (qw < 0) { qw = -qw; qx = -qx; qy = -qy; qz = -qz; }   // one canonical sign
        double n = Math.Sqrt(qw * qw + qx * qx + qy * qy + qz * qz);
        return new[] { qw / n, qx / n, qy / n, qz / n };
    }

    private static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    private static string V(Vector3 v) => "[" + N(v.x) + "," + N(v.y) + "," + N(v.z) + "]";

    private void Send(byte[] bytes, IPEndPoint to)
    {
        if (to == null) return;
        try { _udp?.Send(bytes, bytes.Length, to); }
        catch (Exception e) { Debug.LogWarning("[ArduPilot] send failed: " + e.Message); }
    }

    // ===========================================================================================
    // Log: SensorsOutput/<run>/ardupilot_log.csv
    // ===========================================================================================

    private void OpenLog()
    {
        if (_log != null) return;
        try
        {
            string dir = Path.Combine("SensorsOutput", SimulationRunTimestamp.Current);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "ardupilot_log.csv");
            bool exists = File.Exists(path);
            _log = new StreamWriter(path, true, new UTF8Encoding(false));
            if (!exists)
                _log.WriteLine("wall_s,arrival_s,sim_s,peer,frame,sitl_rate_hz,steer_pwm,throttle_pwm,steer_cmd,throttle_cmd,speed_mps,heading_deg,north_m,east_m,gear,engine,drive,event");
            Debug.Log("[ArduPilot] Logging to " + Path.GetFullPath(path));
        }
        catch (Exception e) { Debug.LogWarning("[ArduPilot] cannot open log: " + e.Message); }
    }

    private string DriveState =>
        Faulted ? "paused" : !_engaged ? "not_connected" : !_driveEnabled ? "inhibited_operator" : !_armed ? "inhibited_disarmed" : "driving";

    private void WriteRow(uint frame, long arrivalTicks, ushort steerPwm, ushort throttlePwm, string evt)
    {
        if (_log == null) return;
        var c = CultureInfo.InvariantCulture;
        float speed = _body != null ? Vector3.Dot(_body.linearVelocity, _body.transform.forward) : 0f;
        double arrival = arrivalTicks / (double)System.Diagnostics.Stopwatch.Frequency;
        IPEndPoint peer; ushort rate; lock (_lock) { peer = _peer; rate = _sitlRate; }
        // Heading: degrees clockwise from north, from the body's forward axis (Unity x east, z north).
        Vector3 fwd = _body != null ? _body.transform.forward : Vector3.forward;
        double heading = (Math.Atan2(fwd.x, fwd.z) * 180.0 / Math.PI + 360.0) % 360.0;
        Vector3 pos = _body != null ? _body.position : Vector3.zero;
        _log.WriteLine(string.Format(c, "{0:F6},{1:F6},{2:F6},{3},{4},{5},{6},{7},{8:F3},{9:F3},{10:F3},{11:F2},{12:F3},{13:F3},{14},{15},{16},{17}",
            Wall, arrival, _simTime, peer, frame, rate, steerPwm, throttlePwm, _heldSteer, _heldThrottle, speed,
            heading, pos.z, pos.x, _car != null ? _car.currentGear.ToString() : "", _car != null && _car.isStarted ? "on" : "off", DriveState,
            evt.Length == 0 ? "" : "\"" + evt.Replace("\"", "'") + "\""));
    }

    private void LogEvent(string evt)
    {
        if (_log == null) OpenLog();
        if (_log == null) return;
        var c = CultureInfo.InvariantCulture;
        _log.WriteLine(string.Format(c, "{0:F6},,{1:F6},,,,,,,,,,,,,,{2},\"{3}\"", Wall, _simTime, DriveState, evt.Replace("\"", "'")));
        _log.Flush();
    }

    // ===========================================================================================
    // Monitor: always-on panel (top left; hidden while F8 is open) + F8 lines
    // ===========================================================================================

    private void UpdateRates()
    {
        long packets; lock (_lock) packets = _packets;
        double t = Wall;
        if (_rateWindowStart < 0) { _rateWindowStart = t; _rxAtWindow = packets; _txAtWindow = _txCount; _cmdAtWindow = _cmdCount; _simAtWindow = _simTime; return; }
        double dt = t - _rateWindowStart;
        if (dt < 1.0) return;
        _rxHz = (float)((packets - _rxAtWindow) / dt);
        _txHz = (float)((_txCount - _txAtWindow) / dt);
        _cmdHz = (float)((_cmdCount - _cmdAtWindow) / dt);
        _realtime = (float)((_simTime - _simAtWindow) / dt);
        _rateWindowStart = t; _rxAtWindow = packets; _txAtWindow = _txCount; _cmdAtWindow = _cmdCount; _simAtWindow = _simTime;
    }

    private string BuildStatus()
    {
        if (!_running) return "not listening";
        string fault; IPEndPoint peer; long packets, badSize, badPeer, repeats, ignored; ushort rate;
        lock (_lock)
        {
            fault = _fault; peer = _peer; packets = _packets; badSize = _rejectedSize; badPeer = _rejectedPeer;
            repeats = _repeats; ignored = _ignoredWhilePaused; rate = _sitlRate;
        }

        string head;
        if (fault != null) head = $"<color=#ff5050><b>PAUSED - FAULT</b></color>  {fault}";
        else if (_car == null) head = $"listening on 127.0.0.1:{Port} - waiting for the vehicle";
        else if (!_engaged) head = packets == 0
            ? $"listening on 127.0.0.1:{Port} - start SITL with:\n  {SitlArguments}"
            : "waiting for SITL";
        else if (ManualOverride) head = "<color=#5aa6ff><b>LOCKSTEP - OPERATOR DRIVING (F6)</b></color>  ArduPilot's commands ignored; press F6 to hand back";
        else if (!_driveEnabled) head = "<color=#ffb040><b>LOCKSTEP - DRIVE INHIBITED</b></color>  press F7 to allow ArduPilot to drive";
        else if (!_armed) head = "<color=#ffb040><b>LOCKSTEP - DRIVE INHIBITED</b></color>  ArduPilot disarmed (no throttle pulse)";
        else head = "<color=#60ff60><b>LOCKSTEP - ARDUPILOT DRIVING</b></color>";

        var sb = new StringBuilder(head);
        if (_engaged || fault != null)
        {
            Color rtColour = _realtime >= 0.95f ? new Color(0.4f, 1f, 0.4f) : _realtime >= 0.7f ? new Color(1f, 0.7f, 0.25f) : new Color(1f, 0.35f, 0.35f);
            sb.Append($"\n  peer {peer}   frame {_lastStepFrame}   sim {_simTime:F2} s   ")
              .Append($"<color=#{ColorUtility.ToHtmlStringRGB(rtColour)}>real-time x{_realtime:F2}</color>");
            sb.Append($"\n  rates  in {_rxHz:F0} Hz   state out {_txHz:F0}/{ArduPilotConfig.StateHz:F0} Hz   commands applied {_cmdHz:F0}/{ArduPilotConfig.CommandHz:F0} Hz")
              .Append(rate > 0 ? $"   (SITL loop {rate} Hz)" : "");
            sb.Append($"\n  steer {Pwm(_lastSteerPwm)} ({_heldSteer:+0.00;-0.00})   throttle {Pwm(_lastThrottlePwm)} ({_heldThrottle:+0.00;-0.00})   ")
              .Append($"F7 drive: {(_driveEnabled ? "<color=#60ff60>ALLOWED</color>" : "OFF")}   armed: {(_armed ? "yes" : "no")}");
        }
        if (badSize + badPeer + repeats + ignored > 0)
            sb.Append($"\n  rejected {badSize} malformed, {badPeer} foreign peer   repeats answered from cache {repeats}   ignored while paused {ignored}");
        return sb.ToString();
    }

    private static string Pwm(ushort v) => v == 0 ? "-" : v.ToString();

    private void OnGUI()
    {
        UiScale.Apply();
        if (!SessionEnabled || !_running) return;
        // F8 owns the top-left corner and already shows these lines - except a fault, whose Resume
        // button exists only here, so a fault always shows.
        if (Ros2Monitor.Visible && !Faulted) return;
        if (_style == null)
            _style = new GUIStyle(GUI.skin.box)
            {
                alignment = TextAnchor.UpperLeft, fontSize = 13, richText = true, wordWrap = false,
                padding = new RectOffset(10, 10, 8, 8),
            };

        var content = new GUIContent("<b>ArduPilot</b>\n" + Status);
        Vector2 size = _style.CalcSize(content);
        float w = Mathf.Max(size.x, 360f);
        bool faulted = Faulted;
        float h = size.y + (faulted ? 36f : 0f);
        // Top-left, under the driver label: the right side of the screen is the camera tiles.
        var rect = new Rect(10f, DriverLabel.Bottom + 6f, w, h);
        GUI.Box(rect, content, _style);

        if (faulted && GUI.Button(new Rect(rect.x + 10f, rect.yMax - 32f, 160f, 26f), "Resume"))
            Resume();
    }

    // ===========================================================================================
    // Vehicle, home, socket
    // ===========================================================================================

    private bool FindVehicle()
    {
        var vehicle = VehicleTeleporter.FindDrivenVehicle();
        if (vehicle == null) return false;
        _car = vehicle.GetComponentInChildren<EzerealCarController>();
        _body = _car != null ? _car.vehicleRB : null;
        if (_car == null || _body == null) { _car = null; return false; }

        FindHome();
        Debug.Log($"[ArduPilot] Physics backend for '{vehicle.name}'. Lockstep {ArduPilotConfig.StateHz} Hz, " +
                  $"commands {ArduPilotConfig.CommandHz} Hz. Start SITL with: {SitlArguments}");
        return true;
    }

    /// <summary>
    /// The map's georeference origin (Realscape's Georeference component). Read by reflection:
    /// Realscape's scripts travel with the map, not with git, so naming the type here would stop a
    /// clean clone from compiling.
    /// </summary>
    private void FindHome()
    {
        _haveHome = false;
        foreach (var mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (mb == null || mb.GetType().Name != "Georeference") continue;
            var type = mb.GetType();
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var lat = type.GetField("originLat", F); var lon = type.GetField("originLon", F); var alt = type.GetField("originAlt", F);
            if (lat == null || lon == null || alt == null) continue;
            _homeLat = (double)lat.GetValue(mb); _homeLon = (double)lon.GetValue(mb); _homeAlt = (double)alt.GetValue(mb);
            _haveHome = true;
            break;
        }

        HomeLocation = _haveHome
            ? string.Format(CultureInfo.InvariantCulture, "{0:0.0000000},{1:0.0000000},{2:0.0},0", _homeLat, _homeLon, _homeAlt)
            : null;
        SitlArguments = _haveHome
            ? string.Format(CultureInfo.InvariantCulture, "--model JSON:127.0.0.1 --home {0:0.0000000},{1:0.0000000},{2:0.0},0", _homeLat, _homeLon, _homeAlt)
            : "--model JSON:127.0.0.1   (this map has no Georeference - positions are relative to an arbitrary home)";
    }

    private void StartListening()
    {
        try
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, Port));
            _udp.Client.ReceiveTimeout = 500;
        }
        catch (Exception e)
        {
            Status = $"<color=#ff6060>cannot open UDP {Port}</color>: {e.Message}";
            Debug.LogError("[ArduPilot] " + Status);
            SessionEnabled = false;
            return;
        }

        lock (_lock)
        {
            _peer = null; _pending = false; _haveLastFrame = false; _haveCached = false; _restarted = false; _fault = null;
            _packets = _rejectedSize = _rejectedPeer = _repeats = _ignoredWhilePaused = 0; _lastPacketTicks = -1;
        }
        _engaged = false; _faultHandled = false; _simTime = 0; _lastReplyWall = -1;
        _rateWindowStart = -1; _txCount = _cmdCount = 0;

        _running = true;
        _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "ArduPilot JSON receive" };
        _thread.Start();
        Debug.Log($"[ArduPilot] Listening on 127.0.0.1:{Port}.");
    }

    // Background thread: no Unity API in here.
    private void ReceiveLoop()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        double ticksPerSecond = System.Diagnostics.Stopwatch.Frequency;
        while (_running)
        {
            byte[] data;
            try { data = _udp.Receive(ref from); }
            catch (SocketException) { continue; }          // timeout - check _running again
            catch (ObjectDisposedException) { break; }

            long nowTicks = _clock.ElapsedTicks;
            byte[] resend = null; IPEndPoint resendTo = null; bool signal = false;

            lock (_lock)
            {
                // First peer wins for the session; released only after it has gone silent.
                if (_peer != null && !_peer.Equals(from))
                {
                    bool peerSilent = _lastPacketTicks >= 0 && (nowTicks - _lastPacketTicks) / ticksPerSecond > PeerReleaseTimeout;
                    if (!peerSilent) { _rejectedPeer++; continue; }
                    _peer = null; _haveLastFrame = false; _haveCached = false;
                }

                // IF-01: the 16-channel, 40-byte packet only. The 32-channel variant is rejected.
                if (data.Length != PacketSize || BitConverter.ToUInt16(data, 0) != Magic16)
                {
                    _rejectedSize++;
                    if (_peer != null && _fault == null) _fault = $"malformed packet from {from} ({data.Length} bytes)";
                    continue;
                }

                if (_peer == null) _peer = new IPEndPoint(from.Address, from.Port);
                _lastPacketTicks = nowTicks;
                _packets++;

                if (_fault != null) { _ignoredWhilePaused++; continue; }

                uint frame = BitConverter.ToUInt32(data, 4);
                _sitlRate = BitConverter.ToUInt16(data, 2);

                if (_haveCached && frame == _cachedFrame)
                {
                    // Already answered: ArduPilot missed our reply. Resend it unchanged, no time advance.
                    if (SameBytes(data, _cachedPacket)) { _repeats++; resend = _cachedReply; resendTo = _peer; }
                    else _fault = $"conflicting repeat of frame {frame} (same number, different content)";
                }
                else if (_pending && frame == _pendingFrame)
                {
                    if (!SameBytes(data, _pendingPacket)) _fault = $"conflicting repeat of frame {frame} (same number, different content)";
                    // identical and not yet answered: nothing to do, the answer is on its way
                }
                else if (_haveLastFrame && frame < _lastFrame)
                {
                    _restarted = true; _haveCached = false;
                    Accept(data, frame, nowTicks); signal = true;
                }
                else if (_haveLastFrame && frame != _lastFrame + 1)
                {
                    _fault = $"sequence gap: frame {_lastFrame} -> {frame}";
                }
                else
                {
                    Accept(data, frame, nowTicks); signal = true;
                }
            }

            if (resend != null)
            {
                try { _udp.Send(resend, resend.Length, resendTo); } catch (Exception) { /* the next repeat will tell */ }
            }
            if (signal) _packetEvent.Set();
        }
    }

    // Caller holds _lock.
    private void Accept(byte[] data, uint frame, long nowTicks)
    {
        _pendingPacket = data; _pendingFrame = frame; _pendingArrivalTicks = nowTicks; _pending = true;
        _lastFrame = frame; _haveLastFrame = true;
    }

    private static bool SameBytes(byte[] a, byte[] b)
    {
        if (a == null || b == null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private void Stop()
    {
        _running = false;
        try { _udp?.Close(); } catch (Exception) { }
        _udp = null;
        _thread = null;
        _engaged = false;
        if (Active) Release();
        try { _log?.Flush(); _log?.Dispose(); } catch (Exception) { }
        _log = null;
    }

    private void OnDestroy()
    {
        Stop();
        OnDisable();
    }
}

/// <summary>
/// The bridge's rates, from the same runtime config.json as PhysicsConfig and Ros2Config:
/// <code>{ "ardupilotStateHz": 60, "ardupilotCommandHz": 60 }</code>
/// Missing keys or file -> 60 Hz. Values are clamped to 1..1000.
/// </summary>
public static class ArduPilotConfig
{
    public const float DefaultHz = 60f;

    private static bool _loaded;
    private static float _stateHz = DefaultHz, _commandHz = DefaultHz;
    public const float DefaultFullThrottleSpeed = 10f;
    private static float _fullThrottleSpeed = DefaultFullThrottleSpeed;

    public static float StateHz { get { Load(); return _stateHz; } }
    public static float CommandHz { get { Load(); return _commandHz; } }

    /// <summary>Steady speed at full throttle, m/s ("ardupilotFullThrottleSpeed"). Set ArduPilot's
    /// CRUISE_THROTTLE to 100 x CRUISE_SPEED / this.</summary>
    public static float FullThrottleSpeed { get { Load(); return _fullThrottleSpeed; } }

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;

#if UNITY_EDITOR
        string path = Path.Combine(Application.dataPath, "..", "Build", "Win64", "config.json");
#else
        string path = Path.Combine(Application.dataPath, "..", "config.json");
#endif
        if (File.Exists(path))
        {
            try
            {
                var data = JsonUtility.FromJson<Data>(File.ReadAllText(path));
                if (data != null)
                {
                    if (data.ardupilotStateHz > 0) _stateHz = Mathf.Clamp(data.ardupilotStateHz, 1f, 1000f);
                    if (data.ardupilotCommandHz > 0) _commandHz = Mathf.Clamp(data.ardupilotCommandHz, 1f, 1000f);
                    if (data.ardupilotFullThrottleSpeed > 0) _fullThrottleSpeed = Mathf.Clamp(data.ardupilotFullThrottleSpeed, 0.5f, 50f);
                }
            }
            catch (Exception e) { Debug.LogWarning($"[ArduPilotConfig] Failed to parse {path}: {e.Message}"); }
        }
        Debug.Log($"[ArduPilotConfig] lockstep {_stateHz} Hz, commands {_commandHz} Hz, full throttle = {_fullThrottleSpeed} m/s ({(File.Exists(path) ? path : "defaults")}).");
    }

    [Serializable]
    private class Data
    {
        // -1 = key absent (JsonUtility keeps the initialiser).
        public float ardupilotStateHz = -1;
        public float ardupilotCommandHz = -1;
        public float ardupilotFullThrottleSpeed = -1;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Reset() { _loaded = false; _stateHz = DefaultHz; _commandHz = DefaultHz; _fullThrottleSpeed = DefaultFullThrottleSpeed; }
}
