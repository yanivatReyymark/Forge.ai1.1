using UnityEngine;
using TMPro;

public class FPSCounter : MonoBehaviour
{
    [Header("UI References")]
    [SerializeField] private TextMeshProUGUI _fpsText;

    [Header("Settings")]
    [SerializeField] private float _updateInterval = 0.5f;

    private float _updateFPS;
    private float _fixedUpdateFPS;

    private int _updateFrameCount;
    private int _fixedUpdateFrameCount;
    private float _updateTimer;
    private float _fixedUpdateTimer;

    private void Update()
    {
        _updateFrameCount++;
        _updateTimer += Time.unscaledDeltaTime;

        if (_updateTimer >= _updateInterval)
        {
            _updateFPS = _updateFrameCount / _updateTimer;
            _updateFrameCount = 0;
            _updateTimer = 0f;
            UpdateText();
        }
    }

    private void FixedUpdate()
    {
        _fixedUpdateFrameCount++;
        _fixedUpdateTimer += Time.fixedUnscaledDeltaTime;

        if (_fixedUpdateTimer >= _updateInterval)
        {
            _fixedUpdateFPS = _fixedUpdateFrameCount / _fixedUpdateTimer;
            _fixedUpdateFrameCount = 0;
            _fixedUpdateTimer = 0f;
            UpdateText();
        }
    }

    private void UpdateText()
    {
        _fpsText.text = $"Update FPS: {_updateFPS:F1}\nFixedUpdate FPS: {_fixedUpdateFPS:F1}";
    }
}
