using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

/// <summary>
/// LWIR camera with a sensor model, replacing <see cref="ThermalCamera"/> on the vehicle.
///
/// Pipeline, per frame:
///   1. Scene: <see cref="LWIRScenePass"/> draws apparent temperature (C) into a float target at
///      <c>supersample</c> x the sensor resolution.
///   2. Sensor (LWIRSensor.shader pass 0): optics/pixel integration, noise, quantisation -> RAW counts.
///   3. Bad-pixel correction (pass 2, optional - <see cref="CorrectBadPixels"/>): stuck pixels are
///      replaced by their neighbours, as the camera's own processing does. Feeds AGC and display.
///   4. Display (pass 1): central crop, AGC, polarity/palette -> 8-bit output.
///
/// What the rest of the project sees is unchanged: <see cref="SimulationCamera.RenderTexture"/> is the
/// 8-bit display image (what the UI shows). Logging writes the RAW counts (always uncorrected) instead - see
/// <see cref="LogTexture"/>. The camera's own render target is a small sink; its real output never
/// goes through the HDRP colour buffer (see LWIRScenePass for why).
///
/// All sensor parameters live in an <see cref="LWIRSensorProfile"/>. No radiometry yet: counts are
/// linear in apparent temperature.
/// </summary>
[RequireComponent(typeof(HDAdditionalCameraData))]
public class LWIRCamera : SimulationCamera
{
    [SerializeField] private LWIRSensorProfile _profile;
    [SerializeField] private LayerMask _layerMask = ~0;
    [Tooltip("Replace the sensor's stuck (bad) pixels in the displayed image, as a real camera does. " +
             "Off shows the raw image with its stuck pixels. Logged RAW counts are never corrected.")]
    [SerializeField] private bool _correctBadPixels = true;

    private const int SinkWidth = 64;
    private const int SinkHeight = 48;
    private const int AgcWidth = 80;
    private const int AgcHeight = 60;
    private const float ReferenceTempC = 20f;

    private RenderTexture _sceneRT;
    private RenderTexture _rawRT;
    private RenderTexture _correctedRT;
    private RenderTexture _agcRT;
    private RenderTexture _sink;
    private Material _sensorMat;

    private int _frameSeed;
    private float _agcLow;
    private float _agcHigh;
    private bool _agcInitialised;
    private Texture2D _eqLut;
    private readonly float[] _eqCur = CreateIdentityLut();
    private readonly float[] _eqTarget = new float[256];
    private readonly float[] _eqHist = new float[256];

    private static float[] CreateIdentityLut()
    {
        var l = new float[256];
        for (int i = 0; i < 256; i++) l[i] = i / 255f;
        return l;
    }
    private bool _agcPending;

    protected override string RenderTextureName => "LWIRDisplayRenderTexture";
    protected override RenderTextureFormat RenderTextureFormat => RenderTextureFormat.ARGB32;

    /// <summary>RAW sensor image: ADC counts as float, sensor resolution.</summary>
    public RenderTexture RawRenderTexture => _rawRT;

    /// <summary>
    /// Bad-pixel correction for the displayed image (and the AGC that drives it). Can be switched
    /// at runtime, e.g. from the camera tile's checkbox.
    /// </summary>
    public bool CorrectBadPixels
    {
        get => _correctBadPixels;
        set => _correctBadPixels = value;
    }

    /// <summary>Current AGC window in ADC counts.</summary>
    public Vector2 AgcWindowCounts => new Vector2(_agcLow, _agcHigh);

    protected override RenderTexture LogTexture => _rawRT != null ? _rawRT : _renderTexture;

    protected override void Awake()
    {
        // Output size and rate come from the profile; set them before the base class builds its texture.
        if (_profile != null)
        {
            _fps = _profile.fps;
            _width = _profile.displayWidth;
            _height = _profile.displayHeight;
        }
        base.Awake();
    }

    protected override void ConfigureCamera()
    {
        if (_profile == null || _profile.sceneMaterial == null || _profile.sensorMaterial == null)
        {
            Debug.LogError($"[LWIRCamera] {name}: profile or its materials are not assigned.", this);
            enabled = false;
            return;
        }

        LWIRSensorProfile p = _profile;
        int sceneW = p.sensorWidth * p.supersample;
        int sceneH = p.sensorHeight * p.supersample;

        _sceneRT = new RenderTexture(sceneW, sceneH, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
        {
            name = "LWIRScene",
            filterMode = FilterMode.Point,   // the sensor shader taps exact texel centres
            wrapMode = TextureWrapMode.Clamp,
            useMipMap = false,
        };
        _sceneRT.Create();

        _rawRT = new RenderTexture(p.sensorWidth, p.sensorHeight, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
        {
            name = "LWIRRaw",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };
        _rawRT.Create();

        _correctedRT = new RenderTexture(p.sensorWidth, p.sensorHeight, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
        {
            name = "LWIRRawCorrected",
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };
        _correctedRT.Create();

        _agcRT = new RenderTexture(AgcWidth, AgcHeight, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear)
        {
            name = "LWIRAgc",
            filterMode = FilterMode.Bilinear,
        };
        _agcRT.Create();

        // The camera has to render *something*; keep it tiny. Its aspect must match the sensor's.
        _sink = new RenderTexture(SinkWidth, SinkHeight, 24, RenderTextureFormat.ARGB32) { name = "LWIRSink" };
        _camera.targetTexture = _sink;
        _camera.aspect = (float)p.sensorWidth / p.sensorHeight;
        _camera.fieldOfView = p.VerticalFovDeg;
        _camera.clearFlags = CameraClearFlags.SolidColor;
        _camera.backgroundColor = Color.black;

        // Per-camera copy, so these parameters never leak into the shared asset.
        _sensorMat = new Material(p.sensorMaterial) { hideFlags = HideFlags.HideAndDontSave };

        SensorCustomPassSetup.ConfigureFrameSettings(_camera, Color.black);
        SensorCustomPassSetup.PushTerrainClassValues();

        int terrainLayer = LayerMask.NameToLayer("Terrain");
        int terrainBit = terrainLayer >= 0 ? 1 << terrainLayer : 0;

        var volume = gameObject.AddComponent<CustomPassVolume>();
        volume.targetCamera = _camera;
        volume.injectionPoint = CustomPassInjectionPoint.BeforeTransparent;
        volume.isGlobal = true;
        volume.customPasses.Add(new LWIRScenePass
        {
            name = $"{name} LWIR",
            target = _sceneRT,
            sceneMaterial = p.sceneMaterial,
            geometryMask = (int)_layerMask & ~terrainBit,
            terrainMask = (int)_layerMask & terrainBit,
            terrainShader = Shader.Find("Hidden/TerrainSensorReplacement"),
            clearTemperatureC = p.backgroundTemperatureC,
        });

        // Start the AGC on a plausible outdoor window until the first readback lands.
        _agcLow = (10f - p.tMinC) * p.countsPerKelvin;
        _agcHigh = (40f - p.tMinC) * p.countsPerKelvin;
    }

    protected override void OnFrameRendered()
    {
        if (_sensorMat == null || _sceneRT == null)
            return;

        LWIRSensorProfile p = _profile;
        _frameSeed = (_frameSeed + 1) & 0xFFFFFF;

        _sensorMat.SetVector("_SensorRes", new Vector4(p.sensorWidth, p.sensorHeight, 0, 0));
        _sensorMat.SetFloat("_Supersample", p.supersample);
        _sensorMat.SetFloat("_PsfSigmaPx", p.psfSigmaPx);
        _sensorMat.SetFloat("_NetdK", p.netdMilliK * 0.001f);
        _sensorMat.SetFloat("_FpnOffsetK", p.fpnOffsetMilliK * 0.001f);
        _sensorMat.SetFloat("_ColumnNoiseK", p.columnNoiseMilliK * 0.001f);
        _sensorMat.SetFloat("_GainSigma", p.gainSigma);
        _sensorMat.SetFloat("_BadPixelFraction", p.badPixelFraction);
        _sensorMat.SetFloat("_FrameSeed", _frameSeed);
        _sensorMat.SetFloat("_TminC", p.tMinC);
        _sensorMat.SetFloat("_CountsPerK", p.countsPerKelvin);
        _sensorMat.SetFloat("_MaxCounts", p.MaxCounts);
        _sensorMat.SetFloat("_RefTempC", ReferenceTempC);
        _sensorMat.SetFloat("_FlipY", 0f);

        Graphics.Blit(_sceneRT, _rawRT, _sensorMat, 0);

        // Bad-pixel replacement, before AGC as in the camera's own processing chain.
        RenderTexture source = _rawRT;
        if (_correctBadPixels && p.badPixelFraction > 0f && _correctedRT != null)
        {
            Graphics.Blit(_rawRT, _correctedRT, _sensorMat, 2);
            source = _correctedRT;
        }

        UpdateAgc(source);

        Vector2 crop = p.DisplayCrop;
        _sensorMat.SetVector("_DisplayCrop", new Vector4(crop.x, crop.y, 0, 0));
        _sensorMat.SetFloat("_AgcLow", _agcLow);
        _sensorMat.SetFloat("_AgcHigh", _agcHigh);
        if (_eqLut == null)
        {
            _eqLut = new Texture2D(256, 1, TextureFormat.RFloat, false, true)
            { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        }
        _eqLut.SetPixelData(_eqCur, 0);
        _eqLut.Apply(false);
        _sensorMat.SetTexture("_EqLut", _eqLut);
        _sensorMat.SetFloat("_EqStrength", p.equalization ? p.equalizationStrength : 0f);
        _sensorMat.SetFloat("_WhiteHot", p.whiteHot ? 1f : 0f);
        _sensorMat.SetFloat("_UsePalette", p.palette != null ? 1f : 0f);
        if (p.palette != null)
            _sensorMat.SetTexture("_PaletteLUT", p.palette);
        _sensorMat.SetFloat("_EncodeSRGB",
            QualitySettings.activeColorSpace == ColorSpace.Linear && _renderTexture.sRGB ? 1f : 0f);

        Graphics.Blit(source, _renderTexture, _sensorMat, 1);
    }

    private void UpdateAgc(RenderTexture source)
    {
        LWIRSensorProfile p = _profile;
        float perK = p.countsPerKelvin;

        if (p.agcMode == LWIRSensorProfile.AgcMode.Manual)
        {
            float centre = (p.manualLevelC - p.tMinC) * perK;
            float half = 0.5f * p.manualSpanK * perK;
            _agcLow = centre - half;
            _agcHigh = centre + half;
            return;
        }

        if (_agcPending || !SystemInfo.supportsAsyncGPUReadback)
            return;

        // A small copy of the RAW frame is read back and its percentiles set the window. One or two
        // frames of latency, as in a real camera's AGC.
        Graphics.Blit(source, _agcRT);
        _agcPending = true;
        AsyncGPUReadback.Request(_agcRT, 0, OnAgcReadback);
    }

    private void OnAgcReadback(AsyncGPUReadbackRequest request)
    {
        _agcPending = false;
        if (this == null || request.hasError || _profile == null)
            return;

        float[] values = request.GetData<float>().ToArray();
        if (values.Length == 0)
            return;
        Array.Sort(values);

        LWIRSensorProfile p = _profile;
        int last = values.Length - 1;
        float lo = values[Mathf.Clamp((int)(values.Length * p.agcLowPercentile / 100f), 0, last)];
        float hi = values[Mathf.Clamp((int)(values.Length * p.agcHighPercentile / 100f), 0, last)];

        float minSpan = p.agcMinSpanK * p.countsPerKelvin;
        if (hi - lo < minSpan)
        {
            float mid = 0.5f * (hi + lo);
            lo = mid - 0.5f * minSpan;
            hi = mid + 0.5f * minSpan;
        }

        if (!_agcInitialised)
        {
            _agcLow = lo;
            _agcHigh = hi;
            _agcInitialised = true;
        }
        else
        {
            _agcLow = Mathf.Lerp(_agcLow, lo, p.agcSmoothing);
            _agcHigh = Mathf.Lerp(_agcHigh, hi, p.agcSmoothing);
        }

        UpdateEqualization(values, p);
    }

    // Plateau histogram equalisation over the current AGC window (the usual LWIR contrast stretch).
    private void UpdateEqualization(float[] values, LWIRSensorProfile p)
    {
        float span = Mathf.Max(_agcHigh - _agcLow, 1f);
        Array.Clear(_eqHist, 0, 256);
        int inside = 0;
        for (int i = 0; i < values.Length; i++)
        {
            float t = (values[i] - _agcLow) / span;
            if (t < 0f || t > 1f) continue;
            _eqHist[Mathf.Min((int)(t * 256f), 255)] += 1f;
            inside++;
        }
        if (inside < 16) return;

        float plateau = p.equalizationPlateau * inside / 256f;
        float total = 0f;
        for (int i = 0; i < 256; i++)
        {
            _eqHist[i] = Mathf.Min(_eqHist[i], plateau);
            total += _eqHist[i];
        }
        if (total <= 0f) return;

        float acc = 0f;
        for (int i = 0; i < 256; i++)
        {
            acc += _eqHist[i];
            _eqTarget[i] = (acc - 0.5f * _eqHist[i]) / total;
        }
        for (int i = 0; i < 256; i++)
            _eqCur[i] = Mathf.Lerp(_eqCur[i], _eqTarget[i], p.agcSmoothing);
    }

    protected override void OnDestroy()
    {
        if (_eqLut != null) Destroy(_eqLut);
        Release(ref _sceneRT);
        Release(ref _rawRT);
        Release(ref _correctedRT);
        Release(ref _agcRT);
        Release(ref _sink);
        if (_sensorMat != null)
            Destroy(_sensorMat);
        base.OnDestroy();
    }

    private static void Release(ref RenderTexture rt)
    {
        if (rt == null) return;
        rt.Release();
        Destroy(rt);
        rt = null;
    }
}
