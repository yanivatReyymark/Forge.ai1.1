using Drawing;
using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Random = UnityEngine.Random;

[RequireComponent(typeof(Camera))]
public abstract class SimulationCamera : MonoBehaviour
{
    [Header("Output")]
    [SerializeField] protected float _fps = 30f;
    [SerializeField] protected int _width = 1920;
    [SerializeField] protected int _height = 1080;

    [Header("Logging")]
    [Tooltip("Allows this camera to log at all. The operator's choice on the entry screen " +
             "(SensorLoggingConfig) still has to agree - this is a per-camera opt-in, not an override.")]
    [SerializeField] private bool _loggingEnabled = false;

    private float _lastLogTime = float.NegativeInfinity;

    /// <summary>
    /// Logging happens only when this camera opts in AND the operator enabled recording for the
    /// run. The rate is decoupled from the render rate: a 30 FPS camera can be sampled at 1 Hz.
    /// </summary>
    private bool LoggingActive => _loggingEnabled && SensorLoggingConfig.Enabled;

    /// <summary>
    /// This camera's own opt-in, before the operator's run-wide choice is applied.
    /// TruckNetworkSetup reads it to decide whether the camera is worth keeping switched on for a
    /// driving node, which otherwise runs with its sensor cameras off.
    /// </summary>
    public bool LoggingEnabled => _loggingEnabled;

    public static bool DrawDebug { get; set; } = false;

    protected Camera _camera;
    protected RenderTexture _renderTexture;
    private float _lastFrameTimestamp;
    private int _frameCount;
    private int _actualFps;
    private StreamWriter _csvWriter;
    private string _framesDirectory;

    public Camera Camera => _camera;
    public float LastFrameTimestamp => _lastFrameTimestamp;
    public RenderTexture RenderTexture => _renderTexture;
    public int ActualFps => _actualFps;

    protected abstract string RenderTextureName { get; }
    protected abstract RenderTextureFormat RenderTextureFormat { get; }
    protected virtual FilterMode RenderTextureFilterMode => FilterMode.Bilinear;

    protected virtual void Awake()
    {
        _camera = GetComponent<Camera>();
        _renderTexture = new RenderTexture(_width, _height, 24, RenderTextureFormat)
        {
            name = RenderTextureName,
            filterMode = RenderTextureFilterMode
        };
        _camera.targetTexture = _renderTexture;
        _camera.enabled = false;
        ConfigureCamera();
    }

    protected virtual void OnEnable()
    {
        if (LoggingActive)
            InitializeCsv();

        StartCoroutine(RenderLoop());
        StartCoroutine(FpsCounterLoop());
    }

    protected virtual void OnDisable()
    {
        StopAllCoroutines();
        _frameCount = 0;
        _actualFps = 0;

        if (_csvWriter != null)
        {
            _csvWriter.Close();
            _csvWriter.Dispose();
            _csvWriter = null;
        }
    }

    protected virtual void ConfigureCamera() { }

    /// <summary>Called right after _camera.Render(). Sensors that post-process the render (e.g. LWIR) hook in here.</summary>
    protected virtual void OnFrameRendered() { }

    /// <summary>The texture written to disk when logging. Defaults to the camera's output.</summary>
    protected virtual RenderTexture LogTexture => _renderTexture;

    private IEnumerator RenderLoop()
    {
        var interval = 1f / _fps;
        yield return new WaitForSeconds(interval * Random.value);

        while (true)
        {
            _camera.Render();
            OnFrameRendered();
            _lastFrameTimestamp = SimulationMode.Instance.IsReplayMode
                ? RecordingPlayer.Instance.PlaybackTime
                : Time.time;
            _frameCount++;

            // Throttled independently of the render rate: the camera keeps producing frames for
            // the UI and for downstream consumers, but only some of them reach the disk.
            if (LoggingActive && SensorLoggingConfig.ShouldWrite(_lastFrameTimestamp, _lastLogTime))
            {
                _lastLogTime = _lastFrameTimestamp;
                double renderTimestamp = DateTime.UtcNow.Subtract(DateTime.UnixEpoch).TotalSeconds;
                RequestFrameReadback(renderTimestamp);
            }

            yield return new WaitForSeconds(interval);
        }
    }

    private void InitializeCsv()
    {
        try
        {
            string runDir = Path.Combine("SensorsOutput", SimulationRunTimestamp.Current);
            string csvPath = Path.Combine(runDir, $"{gameObject.name}_data.csv");
            _framesDirectory = Path.Combine(runDir, $"{gameObject.name}_frames");
            Directory.CreateDirectory(runDir);
            Directory.CreateDirectory(_framesDirectory);

            _csvWriter = new StreamWriter(csvPath, false, Encoding.UTF8);
            _csvWriter.WriteLine("frameRenderTimestamp,frameSaveTimestamp");
            Debug.Log($"[{gameObject.name}] CSV output: {csvPath}");
            Debug.Log($"[{gameObject.name}] Frames output: {_framesDirectory}");
        }
        catch (Exception e)
        {
            Debug.LogError($"[{gameObject.name}] Failed to initialize logging: {e.Message}");
        }
    }

    private void RequestFrameReadback(double renderTimestamp)
    {
        if (_framesDirectory == null) return;

        string fileName = string.Format(CultureInfo.InvariantCulture, "{0:F6}.raw", renderTimestamp);
        string path = Path.Combine(_framesDirectory, fileName);

        AsyncGPUReadback.Request(LogTexture, 0, request =>
        {
            if (request.hasError)
            {
                Debug.LogWarning($"[{gameObject.name}] GPU readback error");
                return;
            }

            double saveTimestamp = DateTime.UtcNow.Subtract(DateTime.UnixEpoch).TotalSeconds;

            if (_csvWriter != null)
            {
                try
                {
                    _csvWriter.WriteLine(string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:F6},{1:F6}",
                        renderTimestamp, saveTimestamp
                    ));
                    _csvWriter.Flush();
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[{gameObject.name}] CSV write failed: {e.Message}");
                }
            }

            NativeArray<byte> data = request.GetData<byte>();
            byte[] bytes = data.ToArray();
            _ = File.WriteAllBytesAsync(path, bytes);
        });
    }

    private IEnumerator FpsCounterLoop()
    {
        while (true)
        {
            _frameCount = 0;
            yield return new WaitForSecondsRealtime(1f);
            _actualFps = _frameCount;
        }
    }

    protected virtual void Update()
    {
        if (DrawDebug)
            DrawFrustum(_camera, gameObject.name);
    }

    public static void DrawFrustum(Camera camera, string label)
    {
        var corners = new Vector3[4];
        camera.CalculateFrustumCorners(new Rect(0, 0, 1, 1), 5, Camera.MonoOrStereoscopicEye.Mono, corners);
        for (int i = 0; i < 4; i++)
            corners[i] = camera.transform.TransformPoint(corners[i]);

        var origin = camera.transform.position;
        var draw = DrawingManager.GetBuilder(true);
        draw.Label2D(origin, label);
        draw.Line(origin, corners[0]);
        draw.Line(origin, corners[1]);
        draw.Line(origin, corners[2]);
        draw.Line(origin, corners[3]);
        draw.Line(corners[0], corners[1]);
        draw.Line(corners[1], corners[2]);
        draw.Line(corners[2], corners[3]);
        draw.Line(corners[3], corners[0]);
        draw.Dispose();
    }

    protected virtual void OnDestroy()
    {
        if (_renderTexture != null)
        {
            _renderTexture.Release();
            DestroyImmediate(_renderTexture);
        }
    }
}
