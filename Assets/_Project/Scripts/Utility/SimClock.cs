using System;
using UnityEngine;

/// <summary>
/// One clock for everything Ros2SensorPublisher sends: UTC at the moment it was anchored, plus the
/// physics time simulated since. It advances only when physics does, so a stamp always matches the
/// vehicle state it is attached to - when a frame is slow, when ArduPilot lockstep runs below
/// real time, or while physics is paused. The price is that it can fall behind wall time.
/// </summary>
public static class SimClock
{
    private static long _anchorNs;
    private static double _seconds;

    public static long NowNs => _anchorNs + (long)(_seconds * 1e9);

    public static void Advance(double seconds) => _seconds += seconds;

    /// <summary>Restart from the current UTC time (a map load stalls physics for seconds).</summary>
    public static void Anchor()
    {
        _anchorNs = (DateTime.UtcNow - DateTime.UnixEpoch).Ticks * 100L;
        _seconds = 0;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => Anchor();
}
