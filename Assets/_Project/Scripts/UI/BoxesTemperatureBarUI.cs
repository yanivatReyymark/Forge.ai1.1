using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Slider that raises/lowers the temperature of all thermal test boxes relative to their
/// authored temperature: -30..+30 C in 5 C steps (centre = unchanged).
/// </summary>
public class BoxesTemperatureBarUI : MonoBehaviour
{
    [SerializeField] private Slider _slider;
    [SerializeField] private TextMeshProUGUI _label;
    [SerializeField] private string _boxesRootName = "ThermalBoxes";
    [SerializeField] private float _spanC = 30f;
    [SerializeField] private float _stepC = 5f;

    private struct Box
    {
        public MaterialTag Tag;
        public float BaseC;
    }

    private readonly List<Box> _boxes = new();

    private void Start()
    {
        int steps = Mathf.RoundToInt(_spanC / _stepC);
        _slider.wholeNumbers = true;
        _slider.minValue = -steps;
        _slider.maxValue = steps;
        _slider.SetValueWithoutNotify(0f);
        _slider.onValueChanged.AddListener(OnChanged);
        Collect();
        UpdateLabel(0f);
    }

    private void OnDestroy()
    {
        if (_slider != null)
            _slider.onValueChanged.RemoveListener(OnChanged);
    }

    private void Collect()
    {
        _boxes.Clear();
        var root = GameObject.Find(_boxesRootName);
        if (root == null)
            return;
        foreach (var tag in root.GetComponentsInChildren<MaterialTag>(true))
            _boxes.Add(new Box { Tag = tag, BaseC = tag.ThermalTemperatureC });
    }

    private void OnChanged(float value)
    {
        // The slider lives in the lobby and outlives maps: collect lazily (no map at Start) and again
        // once a map switch has destroyed the boxes it held.
        if (_boxes.Count == 0 || _boxes[0].Tag == null)
            Collect();

        float offset = Mathf.Round(value) * _stepC;
        foreach (var b in _boxes)
            if (b.Tag != null)
                b.Tag.SetThermalTemperature(b.BaseC + offset);
        UpdateLabel(offset);
    }

    private void UpdateLabel(float offset)
    {
        if (_label == null)
            return;
        string sign = offset > 0f ? "+" : "";
        _label.text = $"Boxes temperature: {sign}{offset:0} °C vs. original";
    }
}
