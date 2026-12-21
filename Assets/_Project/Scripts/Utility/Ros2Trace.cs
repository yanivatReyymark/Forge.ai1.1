using System;
using System.IO;
using System.Threading;
using UnityEngine;

/// <summary>
/// Breadcrumbs around every native ROS 2 call, written straight to disk.
///
/// A crash inside rcl / Fast DDS kills the process without Unity's crash handler (no Crashes
/// folder, no dump), and the tail of Editor.log is lost with it - and the next Editor start can
/// overwrite that log anyway. Each Mark opens, appends and closes Logs/ros2_trace.log, so the last
/// line in that file is the last ROS 2 step that *started*; if it has no matching "done", that
/// step is what crashed. Logs/ is outside Assets and ignored by git.
///
/// Only one-off steps are marked (node, publisher, first publish), never every message.
/// </summary>
public static class Ros2Trace
{
    private static readonly object Gate = new object();
    private static string _path;

    public static void Mark(string what)
    {
        try
        {
            lock (Gate)
            {
                if (_path == null)
                {
                    _path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "ros2_trace.log"));
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    File.AppendAllText(_path, $"{Environment.NewLine}==== session {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===={Environment.NewLine}");
                }
                File.AppendAllText(_path, $"{DateTime.Now:HH:mm:ss.fff}  thread {Thread.CurrentThread.ManagedThreadId,3}  {what}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Tracing must never be the thing that fails.
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void Reset() => _path = null;
}
