using UnityEngine;

/// <summary>
/// One place that decides whether sensor data is written to disk, and how often.
///
/// Without this every camera and sensor wrote a frame on every render - a 30 FPS camera
/// producing raw 1920x1080 frames fills a disk in minutes, and there was no way to turn it off
/// short of editing each component in the prefab. The choice now belongs to the operator and is
/// made once, on the entry screen, before a run starts.
///
/// Values persist between sessions via PlayerPrefs so an operator does not have to remember to
/// re-disable recording every time.
/// </summary>
public static class SensorLoggingConfig
{
    private const string EnabledKey = "SensorLogging.Enabled";
    private const string RateKey = "SensorLogging.RateHz";

    /// <summary>Rates offered on the entry screen. 0 is a valid choice meaning "every frame".</summary>
    public static readonly float[] SelectableRatesHz = { 0.2f, 0.5f, 1f, 2f, 5f, 10f, 0f };

    private static bool _enabled;
    private static float _rateHz;
    private static volatile bool _loaded;

    /// <summary>
    /// Loads the settings on the main thread before any sensor can ask for them.
    ///
    /// This matters because some sensors write from a worker thread (INSSensor streams over UDP
    /// and writes its CSV off the main thread). PlayerPrefs is main-thread only - reading it from
    /// a worker thread hangs the editor. Priming here means the worker only ever reads plain
    /// static fields.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Prime() => Load();

    /// <summary>Whether anything is written to SensorsOutput at all.</summary>
    public static bool Enabled
    {
        get { Load(); return _enabled; }
        set
        {
            Load();
            _enabled = value;
            PlayerPrefs.SetInt(EnabledKey, value ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    /// <summary>
    /// How many samples per second each sensor writes. 0 means "every frame the sensor produces",
    /// i.e. no throttling - the old behaviour.
    /// </summary>
    public static float RateHz
    {
        get { Load(); return _rateHz; }
        set
        {
            Load();
            _rateHz = Mathf.Max(0f, value);
            PlayerPrefs.SetFloat(RateKey, _rateHz);
            PlayerPrefs.Save();
        }
    }

    /// <summary>Seconds between writes, or 0 when unthrottled.</summary>
    public static float Interval => RateHz <= 0f ? 0f : 1f / RateHz;

    /// <summary>
    /// True when a sensor whose last write was at <paramref name="lastWriteTime"/> should write
    /// again now. Callers pass their own clock so replay and live runs stay consistent.
    /// </summary>
    public static bool ShouldWrite(float now, float lastWriteTime)
    {
        if (!Enabled) return false;
        float interval = Interval;
        if (interval <= 0f) return true;
        return now - lastWriteTime >= interval;
    }

    public static string DescribeRate(float hz) => hz <= 0f ? "Every frame" : $"{hz:0.##} Hz";

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        // Default to OFF: filling the disk should never be the thing that happens if nobody chose.
        _enabled = PlayerPrefs.GetInt(EnabledKey, 0) == 1;
        _rateHz = PlayerPrefs.GetFloat(RateKey, 1f);
    }
}
