using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Records every teleport into the run folder, so a recording can be cut or flagged afterwards.
///
/// A teleport puts an event in the sensor data that cannot physically happen: the vehicle covers
/// hundreds of metres in one sample interval, and the heading can change discontinuously. Anything
/// consuming the INS or odometry downstream - dead reckoning, trajectory fitting, a model trained
/// on the output - will read that as a real motion unless it is told otherwise, and there is no way
/// to tell a teleport from a tracking glitch by looking at the numbers alone.
///
/// So the marker is written next to the sensor CSVs, in the same run folder and against the same
/// clocks the sensors stamp their rows with, which is what makes the rows on either side of the
/// jump identifiable. It carries both endpoints rather than just the time, so the discontinuity can
/// be measured and not only located.
///
/// The warning goes to the console whether or not recording is on: a teleport during an unrecorded
/// run still invalidates anything the operator was eyeballing at the time.
/// </summary>
public static class TeleportEventLog
{
    private const string FileName = "teleport_events.csv";

    private static StreamWriter _writer;
    private static string _path;

    public static void Record(Vector3 from, Quaternion fromRotation,
                              Vector3 to, Quaternion toRotation, string reason)
    {
        float distance = Vector3.Distance(from, to);
        float turned = Quaternion.Angle(fromRotation, toRotation);

        Debug.LogWarning(
            $"[TeleportEventLog] DISCONTINUITY at t={Time.time:F3}: vehicle moved {distance:F1} m " +
            $"and turned {turned:F0}° instantly. INS and odometry across this instant are not " +
            $"physical. ({reason})");

        if (!SensorLoggingConfig.Enabled) return;

        try
        {
            EnsureOpen();
            if (_writer == null) return;

            var c = CultureInfo.InvariantCulture;
            _writer.WriteLine(string.Join(",",
                DateTime.UtcNow.ToString("o", c),
                Time.time.ToString("F4", c),
                Time.realtimeSinceStartup.ToString("F4", c),
                from.x.ToString("F3", c), from.y.ToString("F3", c), from.z.ToString("F3", c),
                to.x.ToString("F3", c), to.y.ToString("F3", c), to.z.ToString("F3", c),
                fromRotation.eulerAngles.y.ToString("F2", c),
                toRotation.eulerAngles.y.ToString("F2", c),
                distance.ToString("F3", c),
                turned.ToString("F2", c),
                Quote(reason)));

            // Flushed per event rather than buffered: these are rare, and a run that ends in a
            // crash or a force-quit is exactly when knowing where the jumps were matters most.
            _writer.Flush();
        }
        catch (Exception e)
        {
            Debug.LogError($"[TeleportEventLog] Could not write the teleport marker: {e.Message}");
        }
    }

    private static void EnsureOpen()
    {
        if (_writer != null) return;

        string runDir = Path.Combine("SensorsOutput", SimulationRunTimestamp.Current);
        Directory.CreateDirectory(runDir);
        _path = Path.Combine(runDir, FileName);

        bool fresh = !File.Exists(_path);
        _writer = new StreamWriter(_path, true, Encoding.UTF8);

        if (fresh)
            _writer.WriteLine("timestamp,fixed_time,real_time," +
                              "from_x,from_y,from_z,to_x,to_y,to_z," +
                              "from_yaw,to_yaw,distance_m,turned_deg,reason");

        Debug.Log($"[TeleportEventLog] Markers: {_path}");
    }

    private static string Quote(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// Closed when play ends so the file is complete and the next run opens its own.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForNewRun()
    {
        _writer?.Dispose();
        _writer = null;
        _path = null;
    }
}
