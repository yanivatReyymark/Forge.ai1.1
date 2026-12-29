using System;
using System.Diagnostics;
using System.Threading;
using Unity.Profiling;
using UnityEngine;

public class SimulationScheduler : MonoBehaviour
{
    static readonly ProfilerMarker profilerMarkerSenderWorking = new ProfilerMarker("Sender Thread Work");
    static readonly ProfilerMarker profilerMarkerSenderIdle = new ProfilerMarker("Sender Thread Idle");

    //Singelton

    public static SimulationScheduler Instance;

    // Sender thread
    public float sessionDuration = 5.0f; //In millsecound (this must be larger then upper bounds of single frame duration
    private Thread senderThread;
    private Stopwatch senderTimer;
    private AutoResetEvent sessionEndSignal = new AutoResetEvent(true);
    private AutoResetEvent subbmitionDataEndSignal = new AutoResetEvent(false);
    public Action OnSubmittingSendingData;
    public Action OnSendingData;

    /// <summary>
    /// Set on teardown so the sender loop can exit. Volatile because it is written on the main
    /// thread and read on the sender thread.
    /// </summary>
    private volatile bool _running;

    private void Awake()
    {
        Instance = this;
    }

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        Physics.simulationMode = UnityEngine.SimulationMode.Script;
        QualitySettings.vSyncCount = 0;
        Application.targetFrameRate = -1;

        // The timer has to exist before the thread can read it.
        senderTimer = new Stopwatch();
        senderTimer.Start();

        sessionEndSignal.Set();
        subbmitionDataEndSignal.Reset();

        _running = true;
        senderThread = new Thread(SenderEntry)
        {
            // Foreground threads outlive play mode. This one runs `while (true)` with no exit, so
            // every Play left another copy of it spinning, and since AutoResetEvent releases
            // exactly one waiter, a stale thread would consume the signal meant for the current
            // one - starving the scheduler and leaving Update blocked on WaitOne forever. That is
            // the frozen-but-still-drawn entry screen. Background + a real exit condition.
            IsBackground = true,
            Name = "SimulationScheduler.Sender"
        };
        senderThread.Start();
    }

    // Update is called once per frame
    void Update()
    {
        // Bounded wait. Blocking the main thread on a worker with no timeout means any hiccup in
        // that worker hangs the whole application with nothing in the log to say why. A timeout
        // turns that into a dropped frame and a warning.
        if (!sessionEndSignal.WaitOne(SessionTimeoutMs))
            UnityEngine.Debug.LogWarning(
                $"[SimulationScheduler] sender thread did not signal within {SessionTimeoutMs} ms " +
                $"(alive={senderThread?.IsAlive}). Continuing without it.");

        OnSubmittingSendingData?.Invoke();
        subbmitionDataEndSignal.Set();

        // An external owner (the ArduPilot bridge in hard lockstep) decides when and by how much
        // physics advances. It returns false when it is not driving the clock this frame.
        if (PhysicsOwner == null || !PhysicsOwner(Time.deltaTime))
            StepPhysics(Time.deltaTime);
    }

    /// <summary>
    /// Hands the physics clock to someone else. Return true from the callback when it has stepped
    /// physics itself (or deliberately paused it) this frame; false to let the scheduler step as usual.
    /// </summary>
    public static Func<float, bool> PhysicsOwner;

    /// <summary>Raised on the main thread after every physics substep, whoever owns the clock. For sensors faster than the frame rate (IMU).</summary>
    public static event Action<float> AfterPhysicsStep;

    /// <summary>
    /// Advances physics by exactly <paramref name="seconds"/>, in equal substeps no longer than
    /// Time.fixedDeltaTime - so an external clock gets the same per-step size the wheels are tuned for.
    /// </summary>
    public static void Simulate(double seconds, Action<float> beforeEachStep = null)
    {
        if (seconds <= 0) return;
        double fixedStep = Math.Max(Time.fixedDeltaTime, 0.001f);
        int n = Math.Max(1, (int)Math.Ceiling(seconds / fixedStep - 1e-6));
        float step = (float)(seconds / n);
        for (int i = 0; i < n; i++)
        {
            beforeEachStep?.Invoke(step);
            Physics.Simulate(step);
            SimClock.Advance(step);
            AfterPhysicsStep?.Invoke(step);
        }
    }

    /// <summary>
    /// Advances physics in fixed-size substeps instead of one step the length of the frame.
    ///
    /// Simulating a whole frame at once was making the vehicle sink into the ground. Physics is
    /// driven from Update here (simulationMode = Script), so the step is the *render* frame time,
    /// which is unbounded - Time.maximumDeltaTime allows a third of a second. At 60 km/h a 0.05 s
    /// step moves the vehicle 0.84 m, further than the 0.52 m wheel radius, so between one step and
    /// the next a wheel is already past the thin terrain collider and its suspension raycast finds
    /// nothing to push against. One hitch and the chassis is in the ground.
    ///
    /// WheelCollider is especially sensitive to this: its ground contact is resolved per step, and
    /// the Ezereal controller applies torque in FixedUpdate at 200 Hz, so a 0.05 s physics step
    /// means ten frames' worth of torque landing against one contact solve.
    ///
    /// The substep is at most Time.fixedDeltaTime, so this behaves like normal Unity physics; the cap keeps
    /// a long frame (a scene load, a stall) from turning into a hundred catch-up steps and stalling
    /// the editor further. Time is allowed to fall behind instead - correct for a simulator, where
    /// a wrong pose is worse than a slow one.
    /// </summary>
    private void StepPhysics(float deltaTime)
    {
        // Equal substeps that add up to exactly the frame time. Rounding up to whole fixed steps
        // instead ran physics faster than real time - 7 % at 71 FPS - which an IMU sees as wrong
        // accelerations and a clock that drifts away from every other sensor.
        float step = Mathf.Max(Time.fixedDeltaTime, 0.001f);
        Simulate(Mathf.Min(deltaTime, step * MaxPhysicsStepsPerFrame));
    }

    private const int SessionTimeoutMs = 1000;

    /// <summary>Catch-up budget for one frame. 16 * 0.005 s = 80 ms of physics per frame.</summary>
    private const int MaxPhysicsStepsPerFrame = 16;

    private void OnDestroy()
    {
        _running = false;

        // Release the worker if it is parked on the wait, so it can observe _running and exit.
        subbmitionDataEndSignal.Set();
        senderThread?.Join(200);

        if (Instance == this)
            Instance = null;
    }

    public long secctionId = 0;
    void SenderEntry()
    {
        while (_running)
        {
            if (!subbmitionDataEndSignal.WaitOne(SessionTimeoutMs)) continue;
            if (!_running) break;

            try
            {
                using (profilerMarkerSenderWorking.Auto())
                {
                    OnSendingData?.Invoke();
                }
            }
            catch (Exception e)
            {
                // Without this the thread dies on the first bad subscriber and never signals
                // again, which reads as a total freeze rather than as one failing sensor.
                UnityEngine.Debug.LogError($"[SimulationScheduler] sender callback threw: {e}");
            }

            using (profilerMarkerSenderIdle.Auto())
            {
                while (_running && ElapsedMs() < (secctionId + 1) * sessionDuration) // Wait until exactly sessionDuration ms before signalling the main thread to continue
                    Thread.SpinWait(5);
            }

            secctionId++;
            sessionEndSignal.Set();
        }
    }

    public double ElapsedMs()
    {
        return (double)senderTimer.ElapsedTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }
}
