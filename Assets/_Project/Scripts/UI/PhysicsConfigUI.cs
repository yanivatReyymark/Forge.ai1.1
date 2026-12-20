using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class PhysicsConfigUI : MonoBehaviour
{
    [SerializeField] private PhysicsConfig _physicsConfig;
    [SerializeField] private TMP_InputField _fpsInput;
    [SerializeField] private Button _applyButton;
    [SerializeField] private TextMeshProUGUI _currentFpsText;

    private void Start()
    {
        _fpsInput.text = _physicsConfig.PhysicsFps.ToString();
        UpdateDisplay();
        _applyButton.onClick.AddListener(OnApplyClicked);
    }

    private void OnDestroy()
    {
        _applyButton.onClick.RemoveListener(OnApplyClicked);
    }

    private void OnApplyClicked()
    {
        if (int.TryParse(_fpsInput.text, out int fps))
        {
            _physicsConfig.SetPhysicsFps(fps);
            UpdateDisplay();
        }
    }

    private void UpdateDisplay()
    {
        _currentFpsText.text = $"Set Physics FPS ({_physicsConfig.PhysicsFps})";
    }
}
