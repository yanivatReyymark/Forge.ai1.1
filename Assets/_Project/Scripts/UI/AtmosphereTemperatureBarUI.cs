using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Slider for the LWIR scene's ambient/atmosphere temperature: the temperature that distant
/// surfaces dissolve toward (and that grazing-angle edges cool toward). 5..40 C in 5 C steps.
/// Writes to the LWIR scene material and restores the original value when destroyed.
/// </summary>
public class AtmosphereTemperatureBarUI : MonoBehaviour
{
    private static readonly int AmbientId = Shader.PropertyToID("_AmbientTemperatureC");

    [SerializeField] private Slider _slider;
    [SerializeField] private TextMeshProUGUI _label;
    [Tooltip("Material using the LWIRReplacement shader (Settings/LWIR/LWIRSceneMaterial).")]
    [SerializeField] private Material _sceneMaterial;
    [SerializeField] private float _minC = 5f;
    [SerializeField] private float _maxC = 40f;
    [SerializeField] private float _stepC = 5f;

    private float _originalC;
    private bool _hasOriginal;

    private void Start()
    {
        if (_sceneMaterial != null)
        {
            _originalC = _sceneMaterial.GetFloat(AmbientId);
            _hasOriginal = true;
        }

        int min = Mathf.RoundToInt(_minC / _stepC);
        int max = Mathf.RoundToInt(_maxC / _stepC);
        _slider.wholeNumbers = true;
        _slider.minValue = min;
        _slider.maxValue = max;
        float start = Mathf.Clamp(Mathf.Round((_hasOriginal ? _originalC : 20f) / _stepC), min, max);
        _slider.SetValueWithoutNotify(start);
        _slider.onValueChanged.AddListener(OnChanged);
        UpdateLabel(start * _stepC);
    }

    private void OnDestroy()
    {
        if (_slider != null)
            _slider.onValueChanged.RemoveListener(OnChanged);
        if (_hasOriginal && _sceneMaterial != null)
            _sceneMaterial.SetFloat(AmbientId, _originalC);
    }

    private void OnChanged(float value)
    {
        float c = Mathf.Round(value) * _stepC;
        if (_sceneMaterial != null)
            _sceneMaterial.SetFloat(AmbientId, c);
        UpdateLabel(c);
    }

    private void UpdateLabel(float c)
    {
        if (_label != null)
            _label.text = $"Atmosphere temperature: {c:0} °C";
    }
}
