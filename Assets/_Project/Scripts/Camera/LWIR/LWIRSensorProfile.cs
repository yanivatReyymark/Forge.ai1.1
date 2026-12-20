using UnityEngine;

/// <summary>
/// Parameters of one LWIR sensor: geometry, optics, noise, ADC and display. Defaults describe a
/// VGA uncooled VOx microbolometer (reference: SCD VOx Imager - 640x480, 17 um, NETD &lt; 35 mK).
/// Everything the sensor model does is driven from here, so a different camera is a different
/// asset, not different code.
/// </summary>
[CreateAssetMenu(menuName = "Forge/LWIR Sensor Profile", fileName = "LWIRSensorProfile")]
public class LWIRSensorProfile : ScriptableObject
{
    public enum AgcMode { Auto, Manual }

    [Header("Materials")]
    [Tooltip("Hidden/LWIRReplacement - scene stage (temperature per surface).")]
    public Material sceneMaterial;
    [Tooltip("Hidden/LWIRSensor - sensor model and display. Referenced here so the shader is included in builds.")]
    public Material sensorMaterial;

    [Header("Sensor geometry")]
    public int sensorWidth = 640;
    public int sensorHeight = 480;
    [Tooltip("Horizontal field of view of the full sensor frame, degrees (rectilinear).")]
    public float hfovDeg = 90f;
    [Tooltip("Scene is rendered at this multiple of the sensor resolution, then integrated down. 2 is plenty.")]
    [Range(1, 4)] public int supersample = 2;
    public float fps = 25f;

    [Header("Display output")]
    public int displayWidth = 1920;
    public int displayHeight = 1024;
    [Tooltip("The display window is a central crop of the sensor frame (digital zoom).")]
    public float displayHfovDeg = 70f;
    public float displayVfovDeg = 56f;

    [Header("Optics")]
    [Tooltip("Gaussian blur of the optics, in sensor pixels (sigma). Pixel integration is added on top.")]
    public float psfSigmaPx = 0.6f;

    [Header("Noise")]
    [Tooltip("Temporal noise (NETD), millikelvin, 1 sigma.")]
    public float netdMilliK = 35f;
    [Tooltip("Per-pixel fixed offset left after non-uniformity correction, millikelvin, 1 sigma.")]
    public float fpnOffsetMilliK = 30f;
    [Tooltip("Per-column fixed offset, millikelvin, 1 sigma.")]
    public float columnNoiseMilliK = 10f;
    [Tooltip("Per-pixel gain spread, as a fraction (0.003 = 0.3%).")]
    public float gainSigma = 0.003f;
    [Tooltip("Fraction of pixels stuck at full-scale or zero.")]
    public float badPixelFraction = 0.0005f;

    [Header("ADC")]
    [Range(8, 16)] public int bits = 14;
    [Tooltip("Apparent temperature that maps to count 0.")]
    public float tMinC = -50f;
    [Tooltip("Counts per kelvin. With 14 bits, 64 counts/K spans 256 K. Placeholder for the radiometric response.")]
    public float countsPerKelvin = 64f;

    [Header("Scene")]
    [Tooltip("What shows where nothing is drawn. The sky dome normally covers it.")]
    public float backgroundTemperatureC = -30f;

    [Header("Display: AGC")]
    public AgcMode agcMode = AgcMode.Auto;
    [Range(0f, 20f)] public float agcLowPercentile = 2f;
    [Range(80f, 100f)] public float agcHighPercentile = 99.8f;
    [Tooltip("The AGC window never gets narrower than this, so a flat scene does not turn into amplified noise.")]
    public float agcMinSpanK = 4f;
    [Tooltip("How fast the AGC window follows the scene (per frame).")]
    [Range(0.01f, 1f)] public float agcSmoothing = 0.15f;
    [Tooltip("Plateau histogram equalisation inside the AGC window, so a scene with a cold sky and warm ground keeps contrast in both.")]
    public bool equalization = true;
    [Range(0f, 1f)] public float equalizationStrength = 0.75f;
    [Tooltip("Largest share of the display range one histogram bin may take, in multiples of an even split.")]
    [Range(1f, 20f)] public float equalizationPlateau = 4f;
    public float manualLevelC = 25f;
    public float manualSpanK = 30f;
    public bool whiteHot = true;
    [Tooltip("Optional colour palette (left-to-right LUT). Empty = grey scale.")]
    public Texture2D palette;

    public int MaxCounts => (1 << bits) - 1;

    public float VerticalFovDeg =>
        2f * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(0.5f * hfovDeg * Mathf.Deg2Rad) * sensorHeight / sensorWidth);

    /// <summary>Fraction of the sensor frame (u, v) that the display window covers.</summary>
    public Vector2 DisplayCrop
    {
        get
        {
            float cx = Mathf.Tan(0.5f * displayHfovDeg * Mathf.Deg2Rad) / Mathf.Tan(0.5f * hfovDeg * Mathf.Deg2Rad);
            float cy = Mathf.Tan(0.5f * displayVfovDeg * Mathf.Deg2Rad) / Mathf.Tan(0.5f * VerticalFovDeg * Mathf.Deg2Rad);
            return new Vector2(Mathf.Clamp01(cx), Mathf.Clamp01(cy));
        }
    }
}
