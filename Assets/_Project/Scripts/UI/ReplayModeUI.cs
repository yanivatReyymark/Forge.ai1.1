using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class ReplayModeUI : MonoBehaviour
{
    [Header("Controls")]
    [SerializeField] private Button _toggleButton;
    [SerializeField] private TextMeshProUGUI _toggleButtonText;
    [SerializeField] private Slider _progressSlider;

    [Header("Display")]
    [SerializeField] private GameObject _replayIndicator;
    [SerializeField] private TextMeshProUGUI _timeText;

    private bool _isDraggingSlider;

    private void Start()
    {
        _toggleButton.onClick.AddListener(OnToggleClicked);
        _progressSlider.onValueChanged.AddListener(OnSliderChanged);

        // The Givat Nili scene has no SimulationMode - the replay rig was left behind when the
        // simulation objects were moved over. Without this the component threw from Update on
        // every single frame, and the resulting exception flood is enough to make the Editor stop
        // responding, which reads as a hang rather than as a bug in this file.
        if (SimulationMode.Instance == null)
        {
            Debug.LogWarning("[ReplayModeUI] No SimulationMode in this scene; replay controls disabled.");
            enabled = false;
            gameObject.SetActive(false);
            return;
        }

        SimulationMode.Instance.OnModeChanged += OnModeChanged;

        UpdateUI(SimulationMode.Instance.CurrentMode);
    }

    private void OnDestroy()
    {
        if (SimulationMode.Instance != null)
            SimulationMode.Instance.OnModeChanged -= OnModeChanged;
    }

    private void Update()
    {
        if (SimulationMode.Instance == null || !SimulationMode.Instance.IsReplayMode)
            return;

        UpdateProgressDisplay();
    }

    private void OnToggleClicked()
    {
        SimulationMode.Instance.ToggleMode();
    }

    private void OnModeChanged(Mode mode)
    {
        UpdateUI(mode);
    }

    private void UpdateUI(Mode mode)
    {
        bool isReplay = mode == Mode.Replay;

        _replayIndicator.SetActive(isReplay);
        _progressSlider.gameObject.SetActive(isReplay);
        _timeText.gameObject.SetActive(isReplay);

        _toggleButtonText.text = isReplay ? "STOP REPLAY" : "START REPLAY";
    }

    private void UpdateProgressDisplay()
    {
        var player = RecordingPlayer.Instance;
        float duration = player.TotalDuration;

        if (duration > 0f && !_isDraggingSlider)
            _progressSlider.value = player.PlaybackTime / duration;

        _timeText.text = $"{FormatTime(player.PlaybackTime)} / {FormatTime(duration)}";
    }

    private void OnSliderChanged(float value)
    {
        if (!SimulationMode.Instance.IsReplayMode)
            return;

        RecordingPlayer.Instance.SetPlaybackTime(value * RecordingPlayer.Instance.TotalDuration);
    }

    public void OnSliderDragBegin()
    {
        _isDraggingSlider = true;
        RecordingPlayer.Instance.IsPaused = true;
    }

    public void OnSliderDragEnd()
    {
        _isDraggingSlider = false;
        RecordingPlayer.Instance.IsPaused = false;
    }

    private static string FormatTime(float seconds)
    {
        int mins = (int)(seconds / 60f);
        int secs = (int)(seconds % 60f);
        return $"{mins}:{secs:D2}";
    }
}
